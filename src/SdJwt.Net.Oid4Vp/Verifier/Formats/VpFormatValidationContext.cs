using Microsoft.IdentityModel.Tokens;

namespace SdJwt.Net.Oid4Vp.Verifier.Formats;

/// <summary>
/// Context shared by OID4VP format-specific presentation validators.
/// </summary>
public sealed class VpFormatValidationContext
{
    /// <summary>
    /// Gets or sets the nonce from the Authorization Request.
    /// </summary>
    public string ExpectedNonce { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the expected verifier client identifier.
    /// </summary>
    public string? ExpectedClientId
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets the <c>response_uri</c> from the Authorization Request.
    /// An <c>mso_mdoc</c> presentation is bound to it. Not used with <see cref="ExpectedOrigin"/>.
    /// </summary>
    public string? ExpectedResponseUri
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets the verifier's origin if the request was made with the Digital Credentials API.
    /// An <c>mso_mdoc</c> presentation is bound to it instead of to <see cref="ExpectedResponseUri"/>.
    /// </summary>
    public string? ExpectedOrigin
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets the nonce that the wallet generated for an <c>mso_mdoc</c> presentation and sent with its response.
    /// Leave <c>null</c> if the wallet sent none. Not used with <see cref="ExpectedOrigin"/>.
    /// </summary>
    public string? MdocGeneratedNonce
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets issuer token validation parameters for JWT-based credentials.
    /// </summary>
    public TokenValidationParameters? ValidationParameters
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets key-binding JWT validation parameters for SD-JWT VC.
    /// </summary>
    public TokenValidationParameters? KeyBindingValidationParameters
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets whether holder binding is required for the presentation.
    /// For <c>mso_mdoc</c>, <c>false</c> has an effect only if the <c>MdocVerifier</c> does not verify device signatures.
    /// </summary>
    public bool RequireCryptographicHolderBinding { get; set; } = true;

    /// <summary>
    /// Gets or sets whether SD-JWT VCs with the legacy <c>vc+sd-jwt</c> typ value are accepted.
    /// Default: false.
    /// </summary>
    public bool AcceptLegacySdJwtVcTyp { get; set; } = false;
}
