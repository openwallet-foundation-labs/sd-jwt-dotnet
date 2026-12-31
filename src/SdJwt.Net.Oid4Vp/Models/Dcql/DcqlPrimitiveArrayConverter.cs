using System.Text.Json;
using System.Text.Json.Serialization;

namespace SdJwt.Net.Oid4Vp.Models.Dcql;

/// <summary>
/// Reads the <c>path</c> and <c>values</c> arrays of a DCQL claims query as .NET strings, integers,
/// booleans and nulls, so a query loaded from JSON equals the same query built in code.
/// </summary>
/// <remarks>
/// Any other entry is kept as a <see cref="JsonElement"/>, which leaves the decision to reject it to
/// <see cref="DcqlClaimsQuery.Validate"/>.
/// </remarks>
internal sealed class DcqlPrimitiveArrayConverter : JsonConverter<object?[]>
{
    /// <inheritdoc/>
    public override object?[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("DCQL claims query 'path' and 'values' must be arrays.");
        }

        var items = new List<object?>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            items.Add(ReadItem(ref reader));
        }

        return items.ToArray();
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, object?[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value)
        {
            JsonSerializer.Serialize(writer, item, item?.GetType() ?? typeof(object), options);
        }

        writer.WriteEndArray();
    }

    private static object? ReadItem(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Number when reader.TryGetInt64(out var number):
                return number;
            default:
                return JsonElement.ParseValue(ref reader);
        }
    }
}
