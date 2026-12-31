using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PeterO.Cbor;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Handover;
using SdJwt.Net.Mdoc.Models;

namespace SdJwt.Net.Mdoc.Verifier;

/// <summary>
/// Verifies mdoc credentials per ISO 18013-5.
/// </summary>
public class MdocVerifier
{
    private readonly MdocVerificationOptions _options;
    private readonly ICoseCryptoProvider _cryptoProvider;

    /// <summary>
    /// Creates a new MdocVerifier with default options.
    /// </summary>
    public MdocVerifier() : this(new MdocVerificationOptions())
    {
    }

    /// <summary>
    /// Creates a new MdocVerifier with the specified options.
    /// </summary>
    /// <param name="options">Verification options.</param>
    public MdocVerifier(MdocVerificationOptions options)
        : this(options, new DefaultCoseCryptoProvider())
    {
    }

    /// <summary>
    /// Creates a new MdocVerifier with custom crypto provider.
    /// </summary>
    /// <param name="options">Verification options.</param>
    /// <param name="cryptoProvider">COSE crypto provider.</param>
    public MdocVerifier(MdocVerificationOptions options, ICoseCryptoProvider cryptoProvider)
    {
        _options = options;
        _cryptoProvider = cryptoProvider;
    }

    /// <summary>
    /// Verifies a DeviceResponse. Blocks the calling thread while a revocation provider runs.
    /// Use <see cref="VerifyAsync"/> with a provider that performs I/O.
    /// </summary>
    /// <param name="response">The device response to verify.</param>
    /// <param name="sessionTranscript">
    /// Session transcript for device authentication. Required unless <see cref="MdocVerificationOptions.VerifyDeviceSignature"/> is disabled.
    /// </param>
    /// <returns>Verification result for each document.</returns>
    public List<MdocVerificationResult> Verify(DeviceResponse response, SessionTranscript? sessionTranscript = null) =>
        VerifyAsync(response, sessionTranscript, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Verifies a DeviceResponse without blocking the calling thread while a revocation provider runs.
    /// </summary>
    /// <param name="response">The device response to verify.</param>
    /// <param name="sessionTranscript">
    /// Session transcript for device authentication. Required unless <see cref="MdocVerificationOptions.VerifyDeviceSignature"/> is disabled.
    /// </param>
    /// <param name="cancellationToken">Cancellation token, also passed to the revocation provider.</param>
    /// <returns>Verification result for each document.</returns>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled. No results are returned, including for documents already verified.
    /// </exception>
    public async Task<List<MdocVerificationResult>> VerifyAsync(
        DeviceResponse response,
        SessionTranscript? sessionTranscript = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var results = new List<MdocVerificationResult>();

        foreach (var doc in response.Documents)
        {
            results.Add(await VerifyDocumentAsync(doc, sessionTranscript, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// Verifies a Document. Blocks the calling thread while a revocation provider runs.
    /// Use <see cref="VerifyDocumentAsync"/> with a provider that performs I/O.
    /// </summary>
    /// <param name="document">The document to verify.</param>
    /// <param name="sessionTranscript">
    /// Session transcript for device authentication. Required unless <see cref="MdocVerificationOptions.VerifyDeviceSignature"/> is disabled.
    /// </param>
    /// <returns>Verification result.</returns>
    public MdocVerificationResult VerifyDocument(Document document, SessionTranscript? sessionTranscript = null) =>
        VerifyDocumentAsync(document, sessionTranscript, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Verifies a Document without blocking the calling thread while a revocation provider runs.
    /// </summary>
    /// <param name="document">The document to verify.</param>
    /// <param name="sessionTranscript">
    /// Session transcript for device authentication. Required unless <see cref="MdocVerificationOptions.VerifyDeviceSignature"/> is disabled.
    /// </param>
    /// <param name="cancellationToken">Cancellation token, also passed to the revocation provider.</param>
    /// <returns>
    /// Verification result. It is invalid if the revocation provider fails or times out on its own.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<MdocVerificationResult> VerifyDocumentAsync(
        Document document,
        SessionTranscript? sessionTranscript = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = new MdocVerificationResult();

        // Check allowed doc types
        if (_options.AllowedDocTypes.Count > 0 &&
            !_options.AllowedDocTypes.Contains(document.DocType))
        {
            result.Errors.Add($"Document type '{document.DocType}' is not allowed.");
            return result;
        }

        // Verify IssuerAuth signature
        var issuerAuthResult = VerifyIssuerAuth(document.IssuerSigned);
        if (!issuerAuthResult.IssuerSignatureValid)
        {
            result.Errors.AddRange(issuerAuthResult.Errors);
            return result;
        }

        result.IssuerSignatureValid = true;
        result.CertificateChainValid = issuerAuthResult.CertificateChainValid;

        if (!result.CertificateChainValid)
        {
            result.Errors.AddRange(issuerAuthResult.Errors);
            return result;
        }

        result.MobileSecurityObject = issuerAuthResult.MobileSecurityObject;

        // Verify MSO docType matches Document docType
        if (result.MobileSecurityObject?.DocType != document.DocType)
        {
            result.Errors.Add("MSO docType does not match Document docType.");
            return result;
        }

        // Verify digests
        var digestsValid = VerifyDigests(document, result.MobileSecurityObject);
        result.DigestsValid = digestsValid;
        if (!digestsValid)
        {
            result.Errors.Add("One or more value digests do not match.");
            return result;
        }

        // Verify validity period
        if (_options.VerifyValidity)
        {
            var validityValid = VerifyValidity(result.MobileSecurityObject);
            result.ValidityPeriodValid = validityValid;
            if (!validityValid)
            {
                result.Errors.Add("Credential is outside its validity period.");
                return result;
            }
        }
        else
        {
            result.ValidityPeriodValid = true;
        }

        // Verify device authentication. Without it, or without a transcript to check it against,
        // nothing proves that the presenter holds the document, so fail closed.
        if (_options.VerifyDeviceSignature)
        {
            if (document.DeviceSigned?.DeviceAuth is not { } deviceAuth ||
                (deviceAuth.DeviceSignature == null && deviceAuth.DeviceMac == null))
            {
                result.Errors.Add("Device authentication is missing. To check an issued document that is not a presentation, disable VerifyDeviceSignature.");
                return result;
            }

            if (sessionTranscript == null)
            {
                result.Errors.Add("A session transcript is required to verify device authentication.");
                return result;
            }

            var deviceSigValid = await VerifyDeviceSignatureAsync(
                document,
                result.MobileSecurityObject,
                sessionTranscript).ConfigureAwait(false);
            result.DeviceSignatureValid = deviceSigValid;
            if (!deviceSigValid)
            {
                result.Errors.Add("Device signature verification failed.");
                return result;
            }
        }

        // Verify MSO revocation status if enabled
        if (_options.VerifyRevocation)
        {
            // Stays false unless the provider completes the check and reports the mdoc as not revoked
            result.RevocationCheckPassed = false;

            if (_options.RevocationProvider == null)
            {
                result.Errors.Add("Revocation checking is enabled but no RevocationProvider is configured.");
                return result;
            }

            bool isRevoked;
            try
            {
                isRevoked = await _options.RevocationProvider
                    .IsRevokedAsync(new MdocRevocationContext
                    {
                        IssuerCertificate = GetIssuerCertificateBytes(document),
                        DocType = document.DocType,
                        Status = result.MobileSecurityObject.Status
                    }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested)
            {
                // The caller gave up, so there is no result to report. Providers may wrap the cancellation
                // in another exception type. A provider's own timeout does not cancel the caller's token.
                throw new OperationCanceledException("The mdoc verification was canceled.", ex, cancellationToken);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"MSO revocation check could not be completed: {ex.Message}");
                return result;
            }

            if (isRevoked)
            {
                result.Errors.Add("MSO revocation check failed: credential has been revoked or suspended.");
                return result;
            }

            result.RevocationCheckPassed = true;
        }

        // Extract verified claims
        result.VerifiedClaims = ExtractClaims(document);
        result.IsValid = true;

        return result;
    }

    /// <summary>
    /// Verifies an IssuerSigned structure and extracts the MSO.
    /// </summary>
    /// <param name="issuerSigned">The issuer-signed data.</param>
    /// <returns>Verification result with MSO.</returns>
    public MdocVerificationResult VerifyIssuerAuth(IssuerSigned issuerSigned)
    {
        var result = new MdocVerificationResult();

        if (issuerSigned.IssuerAuth == null || issuerSigned.IssuerAuth.Length == 0)
        {
            result.Errors.Add("IssuerAuth is missing.");
            return result;
        }

        // Parse COSE_Sign1
        CoseSign1 coseSign1;
        try
        {
            coseSign1 = CoseSign1.FromCbor(issuerSigned.IssuerAuth);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to parse IssuerAuth: {ex.Message}");
            return result;
        }

        // Extract public key from x5chain (single bstr or array of bstrs per RFC 9360)
        ECDsa? publicKey = null;
        byte[]? certBytes = null;
        byte[][]? chainCerts = null;
        if (coseSign1.UnprotectedHeaders.TryGetValue("x5chain", out var x5chainObj))
        {
            if (x5chainObj is byte[][] certChain && certChain.Length > 0)
            {
                certBytes = certChain[0]; // leaf is first
                chainCerts = certChain;
            }
            else if (x5chainObj is byte[] singleCert)
            {
                certBytes = singleCert;
                chainCerts = [singleCert];
            }

            if (certBytes != null)
            {
                try
                {
                    publicKey = LoadCertificatePublicKey(certBytes);
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"Failed to extract public key from certificate: {ex.Message}");
                    return result;
                }
            }
        }

        if (publicKey == null)
        {
            result.Errors.Add("No public key available for signature verification.");
            return result;
        }

        // Verify signature
        if (!_cryptoProvider.Verify(coseSign1, publicKey))
        {
            result.Errors.Add("Issuer signature verification failed.");
            return result;
        }

        result.IssuerSignatureValid = true;

        // Verify certificate chain if enabled
        if (_options.VerifyCertificateChain && certBytes != null)
        {
            var chainValid = VerifyCertificateChain(certBytes, chainCerts);
            result.CertificateChainValid = chainValid;
            if (!chainValid)
            {
                result.Errors.Add("Issuer certificate chain validation failed.");
            }
        }

        // Parse MSO
        if (coseSign1.Payload == null || coseSign1.Payload.Length == 0)
        {
            result.Errors.Add("MSO payload is missing.");
            return result;
        }

        try
        {
            result.MobileSecurityObject = MobileSecurityObject.FromCbor(coseSign1.Payload);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to parse MSO: {ex.Message}");
            return result;
        }

        return result;
    }

    private bool VerifyDigests(Document document, MobileSecurityObject mso)
    {
        foreach (var (nameSpace, items) in document.IssuerSigned.NameSpaces)
        {
            if (!mso.ValueDigests.TryGetValue(nameSpace, out var digestMapping))
            {
                return false;
            }

            foreach (var item in items)
            {
                if (!digestMapping.Digests.TryGetValue(item.DigestId, out var expectedDigest))
                {
                    return false;
                }

                // Compute digest of tagged item using algorithm from MSO. Prefer the original
                // received bytes so a re-encoding can never cause a spurious mismatch (or, worse,
                // a mismatch masking tampering) against externally-issued credentials.
                var innerItemBytes = item.EncodedItemBytes is { Length: > 0 }
                    ? item.EncodedItemBytes
                    : item.ToCbor();
                var itemBytes = CBORObject.FromObjectAndTag(innerItemBytes, 24).EncodeToBytes();
                var actualDigest = ComputeDigest(itemBytes, mso.DigestAlgorithm);

                if (!CryptographicOperations.FixedTimeEquals(actualDigest, expectedDigest))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool VerifyValidity(MobileSecurityObject mso)
    {
        var now = _options.CurrentTime ?? DateTimeOffset.UtcNow;
        var tolerance = _options.ClockSkewTolerance;

        if (mso.ValidityInfo == null)
        {
            return false;
        }

        var validFrom = mso.ValidityInfo.ValidFrom;
        var validUntil = mso.ValidityInfo.ValidUntil;

        return now >= validFrom - tolerance && now <= validUntil + tolerance;
    }

    private async Task<bool> VerifyDeviceSignatureAsync(
        Document document,
        MobileSecurityObject mso,
        SessionTranscript sessionTranscript)
    {
        if (document.DeviceSigned?.DeviceAuth == null)
        {
            return false;
        }

        var deviceAuth = document.DeviceSigned.DeviceAuth;

        // DeviceSignature (COSE_Sign1) takes priority over DeviceMac (COSE_Mac0)
        if (deviceAuth.DeviceSignature != null)
        {
            return VerifyDeviceSign1(deviceAuth.DeviceSignature, mso, sessionTranscript);
        }

        if (deviceAuth.DeviceMac != null)
        {
            return await VerifyDeviceMac0Async(deviceAuth.DeviceMac, mso, sessionTranscript).ConfigureAwait(false);
        }

        return false;
    }

    private bool VerifyDeviceSign1(
        byte[] deviceSignatureBytes,
        MobileSecurityObject mso,
        SessionTranscript sessionTranscript)
    {
        if (mso.DeviceKeyInfo?.DeviceKey == null || mso.DeviceKeyInfo.DeviceKey.Length == 0)
        {
            return false;
        }

        // Parse device signature
        CoseSign1 deviceSig;
        try
        {
            deviceSig = CoseSign1.FromCbor(deviceSignatureBytes);
        }
        catch
        {
            return false;
        }

        // Get device public key - DeviceKey is stored as CBOR-encoded CoseKey
        ECDsa? deviceKey;
        try
        {
            var coseKey = CoseKey.FromCbor(mso.DeviceKeyInfo.DeviceKey);
            deviceKey = coseKey.ToECDsa();
        }
        catch
        {
            return false;
        }

        // Verify with external_aad = SessionTranscript
        var externalAad = sessionTranscript.ToCbor();
        return _cryptoProvider.Verify(deviceSig, deviceKey, externalAad);
    }

    private async Task<bool> VerifyDeviceMac0Async(
        byte[] deviceMacBytes,
        MobileSecurityObject mso,
        SessionTranscript sessionTranscript)
    {
        if (mso.DeviceKeyInfo?.DeviceKey == null || mso.DeviceKeyInfo.DeviceKey.Length == 0)
        {
            return false;
        }

        // ISO/IEC 18013-5 DeviceMac (COSE_Mac0) is keyed with EMacKey, derived via ECDH between
        // the reader's ephemeral private key (EReaderKey) and the mdoc's device key, run through
        // HKDF over the SessionTranscript. Without the reader's ephemeral private key we cannot
        // derive EMacKey, and verifying with the device's public key would let anyone forge a MAC,
        // so we fail closed when it is absent.
        if (_options.ReaderEphemeralKey == null || !_options.ReaderEphemeralKey.HasPrivateKey)
        {
            return false;
        }

        try
        {
            // Parse COSE_Mac0: [protected, unprotected, payload, tag]
            var macObj = CBORObject.DecodeFromBytes(deviceMacBytes);
            if (macObj.HasMostOuterTag(17))
            {
                macObj = macObj.UntagOne();
            }
            if (macObj.Type != CBORType.Array || macObj.Count < 4)
            {
                return false;
            }

            var protectedHeader = macObj[0].GetByteString();
            var payload = macObj[2].IsNull ? Array.Empty<byte>() : macObj[2].GetByteString();
            var tag = macObj[3].GetByteString();

            // Derive EMacKey: ECDH(EReaderKey.priv, EDeviceKey.pub) + HKDF over the transcript.
            var deviceKey = CoseKey.FromCbor(mso.DeviceKeyInfo.DeviceKey);
            var sessionTranscriptBytes = sessionTranscript.ToCbor();
            var eMacKey = MdocKeyDerivation.DeriveEMacKey(
                _options.ReaderEphemeralKey,
                deviceKey,
                sessionTranscriptBytes);

            // Build MAC_structure: ["MAC0", protected, external_aad, payload]. The session
            // transcript is supplied as external_aad, mirroring the DeviceSignature path.
            var macStructure = CBORObject.NewArray();
            macStructure.Add("MAC0");
            macStructure.Add(protectedHeader);
            macStructure.Add(sessionTranscriptBytes);
            macStructure.Add(payload);
            var macStructureBytes = macStructure.EncodeToBytes();

            return await _cryptoProvider.VerifyMacAsync(macStructureBytes, tag, eMacKey).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, Dictionary<string, object>> ExtractClaims(Document document)
    {
        var claims = new Dictionary<string, Dictionary<string, object>>();

        foreach (var (nameSpace, items) in document.IssuerSigned.NameSpaces)
        {
            var nsClaims = new Dictionary<string, object>();
            foreach (var item in items)
            {
                if (item.ElementValue != null)
                {
                    nsClaims[item.ElementIdentifier] = item.ElementValue;
                }
            }
            claims[nameSpace] = nsClaims;
        }

        return claims;
    }

    private static ECDsa LoadCertificatePublicKey(byte[] certBytes)
    {
#if NET9_0_OR_GREATER
        using var cert = X509CertificateLoader.LoadCertificate(certBytes);
#else
        using var cert = new X509Certificate2(certBytes);
#endif
        var publicKey = cert.GetECDsaPublicKey();
        if (publicKey == null)
        {
            throw new InvalidOperationException("Certificate does not contain an ECDsa public key.");
        }
        return publicKey;
    }

    private bool VerifyCertificateChain(byte[] certBytes, byte[][]? chainCerts = null)
    {
#if NETSTANDARD2_1
        // Limited chain validation on netstandard2.1
        try
        {
            using var cert = new X509Certificate2(certBytes);
            // Check basic validity
            if (cert.NotAfter < DateTime.UtcNow || cert.NotBefore > DateTime.UtcNow)
            {
                return false;
            }

            // Check against trusted issuers
            if (_options.TrustedIssuers.Count > 0)
            {
                return MatchesTrustedIssuer(cert);
            }

            return true;
        }
        catch
        {
            return false;
        }
#else
#if NET9_0_OR_GREATER
        using var cert = X509CertificateLoader.LoadCertificate(certBytes);
#else
        using var cert = new X509Certificate2(certBytes);
#endif
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

        var certsToDispose = new List<X509Certificate2>();
        try
        {
            // Add intermediate certs from x5chain so chain.Build() can traverse the full path.
            // Skip index 0 (the leaf, which is the cert being built). The root stays in CustomTrustStore.
            if (chainCerts != null)
            {
                foreach (var intermediateCertBytes in chainCerts.Skip(1))
                {
#if NET9_0_OR_GREATER
                    var intermediateCert = X509CertificateLoader.LoadCertificate(intermediateCertBytes);
#else
                    var intermediateCert = new X509Certificate2(intermediateCertBytes);
#endif
                    certsToDispose.Add(intermediateCert);
                    chain.ChainPolicy.ExtraStore.Add(intermediateCert);
                }
            }

            // Add trusted issuer certificates as extra store certs
            foreach (var trustedCertBytes in _options.TrustedIssuers)
            {
#if NET9_0_OR_GREATER
                var trustedCert = X509CertificateLoader.LoadCertificate(trustedCertBytes);
#else
                var trustedCert = new X509Certificate2(trustedCertBytes);
#endif
                certsToDispose.Add(trustedCert);
                chain.ChainPolicy.ExtraStore.Add(trustedCert);
            }

            if (_options.TrustedIssuers.Count > 0)
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                foreach (var trustedCertBytes in _options.TrustedIssuers)
                {
#if NET9_0_OR_GREATER
                    var trustedCert = X509CertificateLoader.LoadCertificate(trustedCertBytes);
#else
                    var trustedCert = new X509Certificate2(trustedCertBytes);
#endif
                    certsToDispose.Add(trustedCert);
                    chain.ChainPolicy.CustomTrustStore.Add(trustedCert);
                }
            }

            var isValid = chain.Build(cert);

            if (!isValid && _options.TrustedIssuers.Count > 0)
            {
                // Also try direct match against trusted issuers
                return MatchesTrustedIssuer(cert);
            }

            return isValid;
        }
        finally
        {
            foreach (var c in certsToDispose)
            {
                c.Dispose();
            }
        }
#endif
    }

    private bool MatchesTrustedIssuer(X509Certificate2 cert)
    {
        var certThumbprint = cert.GetCertHash();
        foreach (var trustedCertBytes in _options.TrustedIssuers)
        {
#if NET9_0_OR_GREATER
            using var trustedCert = X509CertificateLoader.LoadCertificate(trustedCertBytes);
#else
            using var trustedCert = new X509Certificate2(trustedCertBytes);
#endif
            if (CryptographicOperations.FixedTimeEquals(certThumbprint, trustedCert.GetCertHash()))
            {
                return true;
            }
        }
        return false;
    }

    private static byte[] GetIssuerCertificateBytes(Document document)
    {
        if (document.IssuerSigned.IssuerAuth == null || document.IssuerSigned.IssuerAuth.Length == 0)
        {
            return Array.Empty<byte>();
        }

        try
        {
            var coseSign1 = CoseSign1.FromCbor(document.IssuerSigned.IssuerAuth);
            if (coseSign1.UnprotectedHeaders.TryGetValue("x5chain", out var x5chainObj))
            {
                if (x5chainObj is byte[][] certChain && certChain.Length > 0)
                    return certChain[0];
                if (x5chainObj is byte[] rawCertBytes)
                    return rawCertBytes;
            }
        }
        catch
        {
            // Fall through and return empty
        }

        return Array.Empty<byte>();
    }

    private static byte[] ComputeDigest(byte[] data, string algorithm)
    {
#if NETSTANDARD2_1
        using var hashAlgorithm = algorithm switch
        {
            "SHA-256" => (HashAlgorithm)SHA256.Create(),
            "SHA-384" => SHA384.Create(),
            "SHA-512" => SHA512.Create(),
            _ => throw new NotSupportedException($"Digest algorithm '{algorithm}' is not supported.")
        };
        return hashAlgorithm.ComputeHash(data);
#else
        return algorithm switch
        {
            "SHA-256" => SHA256.HashData(data),
            "SHA-384" => SHA384.HashData(data),
            "SHA-512" => SHA512.HashData(data),
            _ => throw new NotSupportedException($"Digest algorithm '{algorithm}' is not supported.")
        };
#endif
    }
}
