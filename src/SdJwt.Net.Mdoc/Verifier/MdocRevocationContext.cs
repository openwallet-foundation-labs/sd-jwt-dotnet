namespace SdJwt.Net.Mdoc.Verifier;

/// <summary>
/// Describes the mdoc whose revocation status is checked.
/// All values come from an mdoc whose issuer signature has already been verified.
/// </summary>
public class MdocRevocationContext
{
    /// <summary>
    /// The issuer certificate bytes from x5chain.
    /// </summary>
    public byte[] IssuerCertificate { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// The document type.
    /// </summary>
    public string DocType { get; set; } = string.Empty;

    /// <summary>
    /// The CBOR-encoded <c>status</c> element of the MSO, or <c>null</c> when the issuer included none.
    /// Its structure has not been validated.
    /// </summary>
    public byte[]? Status
    {
        get; set;
    }
}
