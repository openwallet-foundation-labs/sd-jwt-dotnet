using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Internal;
using SdJwt.Net.Models;
using SdJwt.Net.Utils;
using SdJwt.Net.Vc.Models;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SdJwt.Net.Vc.Verifier;

/// <summary>
/// Validates a presented SD-JWT VC against claim metadata as defined in SD-JWT VC draft-28, Section 5.6.
/// </summary>
/// <remarks>
/// Paths are evaluated against the issuer-signed payload and its Disclosures, not the processed payload, because
/// array positions and selective disclosability cannot be recovered once undisclosed elements are removed.
/// </remarks>
internal sealed class ClaimMetadataValidator
{
    private const string ArrayDigestKey = "...";

    private readonly JsonObject _issuerPayload;
    private readonly Dictionary<string, Disclosure> _disclosuresByDigest = new(StringComparer.Ordinal);

    private ClaimMetadataValidator(string presentation)
    {
        var parsed = SdJwtParser.ParsePresentation(presentation);
        _issuerPayload = JsonNode.Parse(Base64UrlEncoder.Decode(parsed.RawSdJwt.Split('.')[1]))!.AsObject();
        var hashAlgorithm = _issuerPayload[SdJwtConstants.SdAlgorithmClaim]?.GetValue<string>()
            ?? SdJwtConstants.DefaultHashAlgorithm;
        foreach (var disclosure in parsed.Disclosures)
        {
            _disclosuresByDigest[SdJwtUtils.CreateDigest(hashAlgorithm, disclosure.EncodedValue)] = disclosure;
        }
    }

    /// <summary>
    /// Validates a presentation whose signature and Disclosures have already been verified.
    /// </summary>
    /// <param name="presentation">Compact SD-JWT presentation.</param>
    /// <param name="claims">Effective claim metadata after extensions are applied.</param>
    /// <exception cref="SecurityTokenException">Thrown when the credential does not conform to the metadata.</exception>
    public static void Validate(string presentation, IReadOnlyCollection<ClaimMetadata> claims)
    {
        if (claims.Count == 0)
        {
            return;
        }

        var validator = new ClaimMetadataValidator(presentation);
        foreach (var claim in claims)
        {
            validator.ValidateClaim(claim);
        }
    }

    private void ValidateClaim(ClaimMetadata claim)
    {
        var path = claim.Path ?? Array.Empty<object>();
        var pathText = JsonSerializer.Serialize(path);
        var selection = new List<SelectedElement> { new(_issuerPayload, false, true) };

        foreach (var component in path)
        {
            var next = new List<SelectedElement>();
            foreach (var element in selection)
            {
                // The contents of an undisclosed array element are unknown, so deeper components select nothing.
                if (!element.IsDisclosed)
                {
                    continue;
                }

                if (component is string key)
                {
                    SelectProperty(element, key, claim.Mandatory == true, pathText, next);
                }
                else
                {
                    SelectArrayElements(element, component, claim.Mandatory == true, pathText, next);
                }
            }

            selection = next;
        }

        foreach (var element in selection)
        {
            if (claim.SelectiveDisclosure == "always" && !element.IsSelectivelyDisclosable)
            {
                throw new SecurityTokenException($"Claim {pathText} must be selectively disclosable according to its type metadata.");
            }

            if (claim.SelectiveDisclosure == "never" && element.IsSelectivelyDisclosable)
            {
                throw new SecurityTokenException($"Claim {pathText} must not be selectively disclosable according to its type metadata.");
            }
        }
    }

    private void SelectProperty(
        SelectedElement element,
        string key,
        bool mandatory,
        string pathText,
        List<SelectedElement> selection)
    {
        if (element.Value is not JsonObject obj)
        {
            throw new SecurityTokenException($"Claim metadata path {pathText} selects a property of a value that is not an object.");
        }

        if (obj.TryGetPropertyValue(key, out var value))
        {
            selection.Add(new SelectedElement(value, false, true));
            return;
        }

        var hasUndisclosedDigest = false;
        if (obj[SdJwtConstants.SdClaim] is JsonArray digests)
        {
            foreach (var digest in digests)
            {
                if (!_disclosuresByDigest.TryGetValue(digest!.GetValue<string>(), out var disclosure))
                {
                    hasUndisclosedDigest = true;
                }
                else if (string.Equals(disclosure.ClaimName, key, StringComparison.Ordinal))
                {
                    selection.Add(new SelectedElement(ReadDisclosedValue(disclosure), true, true));
                    return;
                }
            }
        }

        // An undisclosed digest may be the missing claim, so its absence proves nothing about the issued credential.
        if (mandatory && !hasUndisclosedDigest)
        {
            throw new SecurityTokenException($"Mandatory claim {pathText} is missing from the credential.");
        }
    }

    private void SelectArrayElements(
        SelectedElement element,
        object? component,
        bool mandatory,
        string pathText,
        List<SelectedElement> selection)
    {
        if (element.Value is not JsonArray array)
        {
            throw new SecurityTokenException($"Claim metadata path {pathText} selects an element of a value that is not an array.");
        }

        if (component is null)
        {
            selection.AddRange(array.Select(ReadArrayElement));
            return;
        }

        var index = Convert.ToInt64(component, System.Globalization.CultureInfo.InvariantCulture);
        if (index < array.Count)
        {
            selection.Add(ReadArrayElement(array[(int)index]));
        }
        else if (mandatory)
        {
            throw new SecurityTokenException($"Mandatory claim {pathText} is missing from the credential.");
        }
    }

    private SelectedElement ReadArrayElement(JsonNode? node)
    {
        if (node is not JsonObject obj || obj.Count != 1 || !obj.TryGetPropertyValue(ArrayDigestKey, out var digest))
        {
            return new SelectedElement(node, false, true);
        }

        return _disclosuresByDigest.TryGetValue(digest!.GetValue<string>(), out var disclosure)
            ? new SelectedElement(ReadDisclosedValue(disclosure), true, true)
            : new SelectedElement(null, true, false);
    }

    private static JsonNode? ReadDisclosedValue(Disclosure disclosure)
    {
        // The value is always the last element of a Disclosure. Reading the encoded form avoids type conversions.
        return JsonNode.Parse(Base64UrlEncoder.Decode(disclosure.EncodedValue))!.AsArray()[^1];
    }

    private readonly record struct SelectedElement(JsonNode? Value, bool IsSelectivelyDisclosable, bool IsDisclosed);
}
