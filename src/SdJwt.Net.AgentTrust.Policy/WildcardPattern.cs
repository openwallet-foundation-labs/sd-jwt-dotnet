namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Matches patterns in which <c>*</c> stands for any text. The matcher uses no regular expressions, so
/// line breaks have no special meaning and the running time is bounded by the lengths of its inputs.
/// </summary>
internal static class WildcardPattern
{
    /// <summary>
    /// Returns true when the pattern matches every value the request stands for. Case must match.
    /// </summary>
    internal static bool Covers(string pattern, string value)
    {
        int p = 0, v = 0, star = -1, resume = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                resume = v;
            }
            else if (p < pattern.Length && pattern[p] == value[v])
            {
                p++;
                v++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    /// <summary>
    /// Returns true when some value matches both arguments. Case is ignored.
    /// </summary>
    internal static bool Overlaps(string pattern, string value)
    {
        // next[v] tells whether the rest of the pattern overlaps value[v..].
        var next = new bool[value.Length + 1];
        next[value.Length] = true;
        for (var v = value.Length - 1; v >= 0; v--)
        {
            next[v] = value[v] == '*' && next[v + 1];
        }

        for (var p = pattern.Length - 1; p >= 0; p--)
        {
            var current = new bool[value.Length + 1];
            current[value.Length] = pattern[p] == '*' && next[value.Length];
            for (var v = value.Length - 1; v >= 0; v--)
            {
                current[v] = pattern[p] == '*' || value[v] == '*'
                    ? next[v] || current[v + 1]
                    : char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(value[v]) && next[v + 1];
            }

            next = current;
        }

        return next[0];
    }
}
