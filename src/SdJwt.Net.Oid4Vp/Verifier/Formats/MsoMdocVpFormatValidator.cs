using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Mdoc.Handover;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using SdJwt.Net.Oid4Vp.Models;
using SdJwt.Net.Oid4Vp.Models.Dcql;
using SdJwt.Net.Oid4Vp.Models.Dcql.Formats;

namespace SdJwt.Net.Oid4Vp.Verifier.Formats;

/// <summary>
/// Validates <c>mso_mdoc</c> VP Token entries containing base64url-encoded mdoc <see cref="DeviceResponse"/> CBOR.
/// </summary>
public sealed class MsoMdocVpFormatValidator : IVpFormatValidator
{
    private readonly MdocVerifier _verifier;

    /// <summary>
    /// Initializes a new instance of the validator.
    /// </summary>
    /// <param name="verifier">The mdoc verifier.</param>
    public MsoMdocVpFormatValidator(MdocVerifier verifier)
    {
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    }

    /// <inheritdoc/>
    public string Format => Oid4VpConstants.MsoMdocFormat;

    /// <inheritdoc/>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<VpFormatValidationResult> ValidateAsync(
        object presentation,
        DcqlCredentialQuery query,
        VpFormatValidationContext context,
        CancellationToken cancellationToken = default)
    {
        if (presentation is not string encodedDeviceResponse || string.IsNullOrWhiteSpace(encodedDeviceResponse))
        {
            return VpFormatValidationResult.Failed("mso_mdoc presentation must be a non-empty base64url string.");
        }

        DeviceResponse response;
        try
        {
            response = DeviceResponse.FromCbor(Base64UrlEncoder.DecodeBytes(encodedDeviceResponse));
        }
        catch (Exception ex)
        {
            return VpFormatValidationResult.Failed($"mso_mdoc presentation is not a valid DeviceResponse: {ex.Message}");
        }

        var expectedDoctype = (query.Meta as MsoMdocMeta)?.DoctypeValue;
        if (!string.IsNullOrWhiteSpace(expectedDoctype) &&
            !response.Documents.Any(document => string.Equals(document.DocType, expectedDoctype, StringComparison.Ordinal)))
        {
            return VpFormatValidationResult.Failed($"mso_mdoc DeviceResponse does not contain doctype '{expectedDoctype}'.");
        }

        var sessionTranscript = CreateSessionTranscript(context, out var contextError);
        if (sessionTranscript == null && context.RequireCryptographicHolderBinding)
        {
            return VpFormatValidationResult.Failed(contextError);
        }

        var results = await _verifier.VerifyAsync(response, sessionTranscript, cancellationToken).ConfigureAwait(false);
        if (results.Count == 0 || results.Any(result => !result.IsValid))
        {
            var error = results.FirstOrDefault(result => !result.IsValid)?.Errors.FirstOrDefault() ?? "mdoc verification failed.";
            return VpFormatValidationResult.Failed(error);
        }

        // The verifier can be configured to skip device authentication
        if (context.RequireCryptographicHolderBinding && results.Any(result => !result.DeviceSignatureValid))
        {
            return VpFormatValidationResult.Failed(
                "mso_mdoc presentation requires cryptographic holder binding, but the MdocVerifier does not verify device signatures.");
        }

        return VpFormatValidationResult.Success();
    }

    /// <summary>
    /// Builds the session transcript of the expected request, or returns <c>null</c> and an error if the context is incomplete.
    /// </summary>
    private static SessionTranscript? CreateSessionTranscript(VpFormatValidationContext context, out string error)
    {
        var hasOrigin = !string.IsNullOrWhiteSpace(context.ExpectedOrigin);
        var hasResponseUri = !string.IsNullOrWhiteSpace(context.ExpectedResponseUri);
        var hasClientId = !string.IsNullOrWhiteSpace(context.ExpectedClientId);
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(context.ExpectedNonce))
        {
            error = "ExpectedNonce is required to validate an mso_mdoc presentation.";
        }
        else if (hasOrigin && hasResponseUri)
        {
            error = "Set either ExpectedOrigin or ExpectedResponseUri to validate an mso_mdoc presentation, not both.";
        }
        else if (hasOrigin)
        {
            return SessionTranscript.ForOpenId4VpDcApi(
                context.ExpectedOrigin!,
                context.ExpectedNonce,
                hasClientId ? context.ExpectedClientId : null);
        }
        else if (!hasResponseUri)
        {
            error = "ExpectedResponseUri, or ExpectedOrigin for the Digital Credentials API, is required to validate an mso_mdoc presentation.";
        }
        else if (!hasClientId)
        {
            error = "ExpectedClientId is required to validate an mso_mdoc presentation.";
        }
        else
        {
            return SessionTranscript.ForOpenId4Vp(
                context.ExpectedClientId!,
                context.ExpectedNonce,
                context.MdocGeneratedNonce,
                context.ExpectedResponseUri!);
        }

        return null;
    }
}
