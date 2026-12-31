using System.Security.Cryptography;
using PeterO.Cbor;

namespace SdJwt.Net.Mdoc.Cose;

/// <summary>
/// Default implementation of ICoseCryptoProvider using .NET cryptographic primitives.
/// </summary>
public class DefaultCoseCryptoProvider : ICoseCryptoProvider
{
    /// <inheritdoc/>
    public byte[] Sign(CoseSign1 coseSign1, ECDsa privateKey)
    {
        if (coseSign1 == null)
            throw new ArgumentNullException(nameof(coseSign1));
        if (privateKey == null)
            throw new ArgumentNullException(nameof(privateKey));

        // Use any protected header bytes already set on the structure so callers can carry
        // additional protected parameters; otherwise build the minimal {alg} header.
        var protectedBytes = coseSign1.ProtectedHeaders is { Length: > 0 }
            ? coseSign1.ProtectedHeaders
            : BuildAlgProtectedHeader(coseSign1.Algorithm);

        // Build Sig_structure: ["Signature1", protected, external_aad, payload]
        var sigStructure = CBORObject.NewArray();
        sigStructure.Add("Signature1");
        sigStructure.Add(protectedBytes);
        sigStructure.Add(Array.Empty<byte>()); // external_aad
        sigStructure.Add(coseSign1.Payload ?? Array.Empty<byte>());
        var toBeSigned = sigStructure.EncodeToBytes();

        // Sign
        var hashAlgorithm = GetHashAlgorithm(coseSign1.Algorithm);
        var signature = SignDataP1363(privateKey, toBeSigned, hashAlgorithm);

        // Build COSE_Sign1 structure
        var result = CBORObject.NewArray();
        result.Add(protectedBytes);

        // Build unprotected header
        var unprotected = CBORObject.NewMap();
        foreach (var (key, value) in coseSign1.UnprotectedHeaders)
        {
            if (key == "x5chain")
            {
                if (value is byte[][] certChain)
                {
                    var arr = CBORObject.NewArray();
                    foreach (var cert in certChain)
                        arr.Add(cert);
                    unprotected.Add(33, arr);
                }
                else if (value is byte[] certBytes)
                {
                    unprotected.Add(33, certBytes);
                }
            }
        }
        result.Add(unprotected);

        result.Add(coseSign1.Payload);
        result.Add(signature);

        return result.EncodeToBytes();
    }

    /// <inheritdoc/>
    public bool Verify(CoseSign1 coseSign1, ECDsa publicKey, byte[]? externalAad = null)
    {
        if (coseSign1 == null)
            throw new ArgumentNullException(nameof(coseSign1));
        if (publicKey == null)
            throw new ArgumentNullException(nameof(publicKey));

        if (coseSign1.Signature == null || coseSign1.Signature.Length == 0)
        {
            return false;
        }

        // Verify against the protected header bytes exactly as received, so the header is
        // genuinely integrity-protected and externally-produced COSE_Sign1 structures (which
        // may carry extra protected parameters or a different encoding) verify correctly.
        // Only reconstruct from the algorithm when no protected header is present.
        var protectedBytes = coseSign1.ProtectedHeaders is { Length: > 0 }
            ? coseSign1.ProtectedHeaders
            : BuildAlgProtectedHeader(coseSign1.Algorithm);

        // Build Sig_structure
        var sigStructure = CBORObject.NewArray();
        sigStructure.Add("Signature1");
        sigStructure.Add(protectedBytes);
        sigStructure.Add(externalAad ?? Array.Empty<byte>());
        sigStructure.Add(coseSign1.Payload ?? Array.Empty<byte>());
        var toBeSigned = sigStructure.EncodeToBytes();

        var hashAlgorithm = GetHashAlgorithm(coseSign1.Algorithm);

        try
        {
            return VerifyDataP1363(publicKey, toBeSigned, coseSign1.Signature, hashAlgorithm);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public Task<byte[]> SignAsync(
        byte[] payload,
        CoseKey privateKey,
        CoseAlgorithm algorithm,
        byte[]? protectedHeaders = null,
        byte[]? externalAad = null)
    {
        if (payload == null)
            throw new ArgumentNullException(nameof(payload));
        if (privateKey == null)
            throw new ArgumentNullException(nameof(privateKey));

        if (!privateKey.HasPrivateKey)
        {
            throw new InvalidOperationException("Private key is required for signing.");
        }

        using var ecDsa = privateKey.ToECDsa();
        var hashAlgorithm = GetHashAlgorithm(algorithm);

        var signature = SignDataP1363(ecDsa, payload, hashAlgorithm);

        return Task.FromResult(signature);
    }

    /// <inheritdoc/>
    public Task<bool> VerifyAsync(
        byte[] signatureStructure,
        byte[] signature,
        CoseKey publicKey,
        CoseAlgorithm algorithm)
    {
        if (signatureStructure == null)
            throw new ArgumentNullException(nameof(signatureStructure));
        if (signature == null)
            throw new ArgumentNullException(nameof(signature));
        if (publicKey == null)
            throw new ArgumentNullException(nameof(publicKey));

        using var ecDsa = publicKey.ToECDsa();
        var hashAlgorithm = GetHashAlgorithm(algorithm);

        try
        {
            var isValid = VerifyDataP1363(ecDsa, signatureStructure, signature, hashAlgorithm);
            return Task.FromResult(isValid);
        }
        catch (CryptographicException)
        {
            return Task.FromResult(false);
        }
    }

    /// <inheritdoc/>
    public Task<byte[]> MacAsync(
        byte[] payload,
        byte[] key,
        CoseAlgorithm algorithm,
        byte[]? externalAad = null)
    {
        if (payload == null)
            throw new ArgumentNullException(nameof(payload));
        if (key == null)
            throw new ArgumentNullException(nameof(key));

        using var hmac = new HMACSHA256(key);
        var mac = hmac.ComputeHash(payload);

        return Task.FromResult(mac);
    }

    /// <inheritdoc/>
    public Task<bool> VerifyMacAsync(
        byte[] macStructure,
        byte[] mac,
        byte[] key)
    {
        if (macStructure == null)
            throw new ArgumentNullException(nameof(macStructure));
        if (mac == null)
            throw new ArgumentNullException(nameof(mac));
        if (key == null)
            throw new ArgumentNullException(nameof(key));

        using var hmac = new HMACSHA256(key);
        var computedMac = hmac.ComputeHash(macStructure);

        // Use constant-time comparison
        var isValid = CryptographicOperations.FixedTimeEquals(computedMac, mac);

        return Task.FromResult(isValid);
    }

    private static byte[] BuildAlgProtectedHeader(CoseAlgorithm algorithm)
    {
        var protectedHeader = CBORObject.NewMap();
        protectedHeader.Add(1, (int)algorithm); // alg
        return protectedHeader.EncodeToBytes();
    }

    private static HashAlgorithmName GetHashAlgorithm(CoseAlgorithm algorithm)
    {
        return algorithm switch
        {
            CoseAlgorithm.ES256 => HashAlgorithmName.SHA256,
            CoseAlgorithm.ES384 => HashAlgorithmName.SHA384,
            CoseAlgorithm.ES512 => HashAlgorithmName.SHA512,
            _ => throw new NotSupportedException($"Algorithm {algorithm} is not supported.")
        };
    }

    // ECDsa uses the IEEE P1363 format that COSE requires unless another format is requested.
    private static byte[] SignDataP1363(ECDsa ecdsa, byte[] data, HashAlgorithmName hashAlgorithm) =>
        ecdsa.SignData(data, hashAlgorithm);

    private static bool VerifyDataP1363(ECDsa ecdsa, byte[] data, byte[] signature, HashAlgorithmName hashAlgorithm) =>
        ecdsa.VerifyData(data, signature, hashAlgorithm);
}
