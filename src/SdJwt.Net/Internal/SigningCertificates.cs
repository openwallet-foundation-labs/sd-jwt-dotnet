using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SdJwt.Net.Internal;

/// <summary>
/// Reads and writes signing certificates carried in the <c>x5c</c> header.
/// </summary>
internal static class SigningCertificates
{
    /// <summary>
    /// Loads a DER-encoded certificate received from another party. Other formats, such as PKCS #12, are rejected.
    /// </summary>
    /// <exception cref="SecurityTokenException">The value is not a certificate.</exception>
    public static X509Certificate2 Load(byte[] der)
    {
        try
        {
#if NET9_0_OR_GREATER
            return X509CertificateLoader.LoadCertificate(der);
#else
            return X509Certificate2.GetCertContentType(der) == X509ContentType.Cert
                ? new X509Certificate2(der)
                : throw new SecurityTokenException("Token header does not contain a valid X.509 certificate.");
#endif
        }
        catch (CryptographicException ex)
        {
            throw new SecurityTokenException("Token header does not contain a valid X.509 certificate.", ex);
        }
    }

    /// <summary>
    /// Gets a key that can verify signatures made with the certificate's private key.
    /// <see cref="X509SecurityKey"/> only verifies RSA signatures, so EC certificates need an <see cref="ECDsaSecurityKey"/>.
    /// </summary>
    public static SecurityKey GetVerificationKey(X509Certificate2 certificate)
    {
        var ecdsa = certificate.GetECDsaPublicKey();
        return ecdsa != null
            ? new ECDsaSecurityKey(ecdsa) { KeyId = certificate.Thumbprint }
            : new X509SecurityKey(certificate);
    }

    /// <summary>
    /// Encodes a certificate chain for the <c>x5c</c> header, applying the HAIP rules: the first certificate must match
    /// the signing key, and neither self-signed certificates nor the trust anchor may be included.
    /// </summary>
    public static string[] EncodeChain(SecurityKey signingKey, IReadOnlyList<X509Certificate2> certificateChain, string parameterName)
    {
        if (certificateChain.Count == 0)
        {
            throw new ArgumentException("Certificate chain must contain the signing certificate", parameterName);
        }

        if (certificateChain.Any(c => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData)))
        {
            throw new ArgumentException("Certificate chain must not contain self-signed certificates or the trust anchor", parameterName);
        }

        var certificateKey = GetVerificationKey(certificateChain[0]);
        if (signingKey.CanComputeJwkThumbprint() && certificateKey.CanComputeJwkThumbprint() &&
            !signingKey.ComputeJwkThumbprint().AsSpan().SequenceEqual(certificateKey.ComputeJwkThumbprint()))
        {
            throw new ArgumentException("The first certificate must contain the public key of the signing key", parameterName);
        }

        return certificateChain.Select(c => Convert.ToBase64String(c.RawData)).ToArray();
    }
}
