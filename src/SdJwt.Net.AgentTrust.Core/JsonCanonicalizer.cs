using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// JSON Canonicalization Scheme (RFC 8785). Two JSON values with the same content produce the same
/// bytes, whatever their member order or whitespace, so a hash made by one party can be checked by another.
/// Numbers are IEEE 754 doubles, as the RFC requires, so digits beyond that precision are rounded. Send exact
/// decimals, such as amounts of money, as strings.
/// </summary>
public static class JsonCanonicalizer
{
    private const long MaxSafeInteger = 9007199254740991;

    /// <summary>
    /// Canonicalizes a JSON value.
    /// </summary>
    /// <param name="value">JSON value.</param>
    /// <returns>Canonical JSON text.</returns>
    /// <exception cref="FormatException">
    /// The value has duplicate member names, a lone surrogate, or a number whose magnitude is above 2^53 - 1 and
    /// that a double cannot hold.
    /// </exception>
    public static string Canonicalize(JsonElement value)
    {
        var builder = new StringBuilder();
        Write(builder, value);
        return builder.ToString();
    }

    /// <summary>
    /// Computes the base64url-encoded SHA-256 hash of the canonical form of a JSON value.
    /// </summary>
    /// <param name="value">JSON value.</param>
    /// <returns>Base64url-encoded hash.</returns>
    public static string ComputeHash(JsonElement value)
        => AgentTrustCrypto.Sha256Base64Url(Encoding.UTF8.GetBytes(Canonicalize(value)));

    private static void Write(StringBuilder builder, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(builder, value);
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    Write(builder, item);
                }

                builder.Append(']');
                break;
            case JsonValueKind.String:
                WriteString(builder, ReadString(value));
                break;
            case JsonValueKind.Number:
                builder.Append(FormatNumber(value));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Null:
                builder.Append("null");
                break;
            default:
                throw new FormatException("The JSON value is undefined.");
        }
    }

    private static void WriteObject(StringBuilder builder, JsonElement value)
    {
        // Ordinal comparison orders by UTF-16 code unit, as Section 3.2.3 requires.
        var members = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in value.EnumerateObject())
        {
            if (!members.TryAdd(member.Name, member.Value))
            {
                throw new FormatException("The JSON object has duplicate member names.");
            }
        }

        builder.Append('{');
        var first = true;
        foreach (var member in members)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            WriteString(builder, member.Key);
            builder.Append(':');
            Write(builder, member.Value);
        }

        builder.Append('}');
    }

    private static string ReadString(JsonElement value)
    {
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException ex)
        {
            throw new FormatException("The JSON string is not valid Unicode.", ex);
        }
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    if (c < ' ')
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(c).Append(value[++i]);
                    }
                    else if (char.IsSurrogate(c))
                    {
                        throw new FormatException("The JSON string has a lone surrogate.");
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    private static string FormatNumber(JsonElement value)
    {
        var raw = value.GetRawText();
        var isInteger = raw.IndexOfAny(['.', 'e', 'E']) < 0;
        if (isInteger && (!value.TryGetInt64(out var integer) || integer > MaxSafeInteger || integer < -MaxSafeInteger))
        {
            // Two different integers could round to the same double and so share a hash.
            throw new FormatException("Integers outside the IEEE 754 exact range must be sent as strings.");
        }

        if (!value.TryGetDouble(out var number) || double.IsInfinity(number) || double.IsNaN(number))
        {
            throw new FormatException("The JSON number is outside the IEEE 754 double range.");
        }

        if (Math.Abs(number) > MaxSafeInteger && Digits(raw) != Digits(number.ToString("R", CultureInfo.InvariantCulture)))
        {
            throw new FormatException("Numbers outside the IEEE 754 exact range must be sent as strings.");
        }

        return FormatDouble(number);
    }

    /// <summary>
    /// Returns the significant digits of a number, without sign, decimal point and exponent.
    /// </summary>
    private static string Digits(string number)
    {
        var exponent = number.IndexOfAny(['e', 'E']);
        return (exponent < 0 ? number : number[..exponent])
            .Replace("-", string.Empty).Replace(".", string.Empty).Trim('0');
    }

    /// <summary>
    /// Formats a double as ECMAScript Number::toString does.
    /// </summary>
    private static string FormatDouble(double number)
    {
        if (number == 0)
        {
            return "0";
        }

        var sign = number < 0 ? "-" : string.Empty;
        var roundTrip = Math.Abs(number).ToString("R", CultureInfo.InvariantCulture);

        // .NET writes the shortest digits that round-trip, which are the digits ECMAScript requires.
        var exponentIndex = roundTrip.IndexOf('E');
        var mantissa = exponentIndex < 0 ? roundTrip : roundTrip[..exponentIndex];
        var digits = mantissa.Replace(".", string.Empty).TrimStart('0').TrimEnd('0');
        var exponent = GetExponent(roundTrip);

        // n is the position of the decimal point relative to the first digit (ECMA-262, Number::toString).
        var n = exponent + 1;
        var k = digits.Length;
        if (k <= n && n <= 21)
        {
            return sign + digits + new string('0', n - k);
        }

        if (n > 0 && n <= 21)
        {
            return sign + digits[..n] + "." + digits[n..];
        }

        if (n > -6 && n <= 0)
        {
            return sign + "0." + new string('0', -n) + digits;
        }

        var exponentText = (n - 1 < 0 ? "-" : "+") + Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture);
        return k == 1
            ? sign + digits + "e" + exponentText
            : sign + digits[..1] + "." + digits[1..] + "e" + exponentText;
    }

    private static int GetExponent(string roundTrip)
    {
        var marker = roundTrip.IndexOf('E');
        if (marker >= 0)
        {
            return int.Parse(roundTrip[(marker + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }

        var point = roundTrip.IndexOf('.');
        var integerPart = point < 0 ? roundTrip : roundTrip[..point];
        if (integerPart != "0")
        {
            return integerPart.Length - 1;
        }

        var leadingZeros = 0;
        while (roundTrip[point + 1 + leadingZeros] == '0')
        {
            leadingZeros++;
        }

        return -(leadingZeros + 1);
    }
}
