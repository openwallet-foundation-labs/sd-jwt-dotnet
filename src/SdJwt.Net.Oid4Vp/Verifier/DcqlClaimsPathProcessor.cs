using System.Text.Json;

namespace SdJwt.Net.Oid4Vp.Verifier;

/// <summary>
/// Applies DCQL claims path pointers to JSON-based credentials (OpenID4VP 1.0, Section 7.1)
/// and matches the selected elements against the <c>values</c> of a claims query (Section 6.3).
/// </summary>
internal static class DcqlClaimsPathProcessor
{
    /// <summary>
    /// Selects the elements a claims path pointer refers to.
    /// </summary>
    /// <param name="credential">The processed credential payload.</param>
    /// <param name="path">The claims path pointer: strings, non-negative integers and nulls.</param>
    /// <returns>The selected elements, or an empty list when processing ends in an error.</returns>
    public static IReadOnlyList<JsonElement> Select(JsonElement credential, IReadOnlyList<object?> path)
    {
        var selected = new List<JsonElement> { credential };

        foreach (var component in path)
        {
            var next = new List<JsonElement>();
            foreach (var element in selected)
            {
                if (!TryApplyComponent(element, component, next))
                {
                    return Array.Empty<JsonElement>();
                }
            }

            selected = next;
        }

        return selected;
    }

    /// <summary>
    /// Checks whether the type and value of a selected element both match an expected DCQL value.
    /// </summary>
    /// <param name="actual">The element selected from the credential.</param>
    /// <param name="expected">An entry of the claims query <c>values</c> array.</param>
    /// <returns><see langword="true"/> when type and value match.</returns>
    public static bool ValueMatches(JsonElement actual, object? expected)
    {
        var expectedElement = expected is JsonElement json ? json : JsonSerializer.SerializeToElement(expected);
        if (actual.ValueKind != expectedElement.ValueKind)
        {
            return false;
        }

        return actual.ValueKind switch
        {
            JsonValueKind.String => string.Equals(actual.GetString(), expectedElement.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => NumbersEqual(actual, expectedElement),
            JsonValueKind.True or JsonValueKind.False => true,
            _ => false
        };
    }

    /// <summary>
    /// Applies one path component to one selected element.
    /// </summary>
    /// <returns><see langword="false"/> when the element has the wrong type for the component, which aborts processing.</returns>
    private static bool TryApplyComponent(JsonElement element, object? component, List<JsonElement> selection)
    {
        if (component is string key)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (element.TryGetProperty(key, out var property))
            {
                selection.Add(property);
            }

            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        switch (component)
        {
            case null:
                selection.AddRange(element.EnumerateArray());
                return true;
            case int index:
                AddArrayElement(element, index, selection);
                return true;
            case long index:
                AddArrayElement(element, index, selection);
                return true;
            default:
                return false;
        }
    }

    private static void AddArrayElement(JsonElement array, long index, List<JsonElement> selection)
    {
        if (index >= 0 && index < array.GetArrayLength())
        {
            selection.Add(array[(int)index]);
        }
    }

    private static bool NumbersEqual(JsonElement left, JsonElement right)
    {
        return left.TryGetDecimal(out var leftNumber) && right.TryGetDecimal(out var rightNumber)
            ? leftNumber == rightNumber
            : string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
    }
}
