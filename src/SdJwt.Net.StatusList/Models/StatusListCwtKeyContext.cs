using System.Security.Cryptography.X509Certificates;

namespace SdJwt.Net.StatusList.Models;

/// <summary>
/// Describes a Status List Token in CWT format so that its verification key can be resolved.
/// The values come from a token whose signature has not been verified yet.
/// </summary>
public class StatusListCwtKeyContext
{
    /// <summary>
    /// Gets the subject (<c>2</c>), which is the URI of the Status List Token.
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>
    /// Gets the issuer (<c>1</c>), when present.
    /// </summary>
    public string? Issuer
    {
        get; init;
    }

    /// <summary>
    /// Gets the key identifier from the <c>kid</c> (<c>4</c>) header, when present.
    /// </summary>
    public byte[]? KeyId
    {
        get; init;
    }

    /// <summary>
    /// Gets the certificates from the <c>x5chain</c> (<c>33</c>) header, starting with the signing certificate.
    /// Empty when the header is absent. The chain has not been validated.
    /// </summary>
    public IReadOnlyList<X509Certificate2> CertificateChain { get; init; } = Array.Empty<X509Certificate2>();
}
