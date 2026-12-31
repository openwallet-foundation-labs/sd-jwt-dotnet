using PeterO.Cbor;
using System.Text.Json.Serialization;

namespace SdJwt.Net.StatusList.Models;

/// <summary>
/// Represents the 'status' claim structure as defined in RFC 10100.
/// This claim is included in referenced tokens to enable status checking (revocation, suspension, etc.).
/// </summary>
public class StatusClaim
{
    /// <summary>
    /// Gets or sets the status_list object containing reference to a Status List Token.
    /// Required when using the status list mechanism.
    /// </summary>
    [JsonPropertyName("status_list")]
    public StatusListReference? StatusList
    {
        get; set;
    }

    /// <summary>
    /// Validates the status claim according to RFC 10100.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when validation fails</exception>
    public void Validate()
    {
        if (StatusList == null)
            throw new InvalidOperationException("StatusList is required");

        StatusList.Validate();
    }

    /// <summary>
    /// Reads the CBOR status structure of a COSE-based Referenced Token, such as a CWT or an mdoc (RFC 10100 Section 6.3).
    /// </summary>
    /// <param name="status">The encoded value of the status claim.</param>
    /// <returns>The status claim.</returns>
    /// <exception cref="FormatException">The value has no valid <c>status_list</c> reference.</exception>
    public static StatusClaim FromCbor(byte[] status)
    {
        if (status == null)
            throw new ArgumentNullException(nameof(status));

        const string error = "Status claim does not contain a valid status_list reference";
        try
        {
            var reference = ReadMember(CBORObject.DecodeFromBytes(status), "status_list");
            var index = ReadMember(reference, "idx");
            var uri = ReadMember(reference, "uri");
            if (index?.Type != CBORType.Integer || !index.CanValueFitInInt32() || uri?.Type != CBORType.TextString)
                throw new FormatException(error);

            var claim = new StatusClaim
            {
                StatusList = new StatusListReference { Index = index.AsInt32(), Uri = uri.AsString() }
            };
            claim.Validate();
            return claim;
        }
        catch (Exception ex) when (ex is CBORException or InvalidOperationException)
        {
            throw new FormatException(error, ex);
        }
    }

    private static CBORObject? ReadMember(CBORObject? map, string name) =>
        map?.Type == CBORType.Map ? map.GetOrDefault(name, null) : null;

    /// <summary>
    /// Encodes the claim as the CBOR status structure of a COSE-based Referenced Token (RFC 10100 Section 6.3).
    /// </summary>
    /// <returns>The encoded value of the status claim.</returns>
    public byte[] ToCbor()
    {
        Validate();
        return CBORObject.NewMap()
            .Add("status_list", CBORObject.NewMap().Add("idx", StatusList!.Index).Add("uri", StatusList.Uri))
            .EncodeToBytes();
    }
}
