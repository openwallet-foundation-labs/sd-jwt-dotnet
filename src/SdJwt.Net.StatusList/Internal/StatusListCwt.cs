using Microsoft.IdentityModel.Tokens;
using PeterO.Cbor;
using SdJwt.Net.Internal;
using SdJwt.Net.StatusList.Models;
using StatusListModel = SdJwt.Net.StatusList.Models.StatusList;

namespace SdJwt.Net.StatusList.Internal;

/// <summary>
/// Encodes and decodes Status List Tokens in CWT format (RFC 10100 Section 5.2).
/// </summary>
internal sealed class StatusListCwt
{
    private const int IssuerClaim = 1;
    private const int SubjectClaim = 2;
    private const int ExpirationClaim = 4;
    private const int NotBeforeClaim = 5;
    private const int IssuedAtClaim = 6;
    private const int StatusListClaim = 65533;
    private const int TimeToLiveClaim = 65534;

    private static readonly long MaxUnixTime = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private readonly CoseMessage _message;

    private StatusListCwt(CoseMessage message, StatusListTokenPayload payload, string? issuer, long? notBefore)
    {
        _message = message;
        Payload = payload;
        Issuer = issuer;
        NotBefore = notBefore;
    }

    public StatusListTokenPayload Payload
    {
        get;
    }

    public string? Issuer
    {
        get;
    }

    public long? NotBefore
    {
        get;
    }

    public static byte[] Encode(StatusListTokenPayload payload, string? issuer, SecurityKey signingKey, string signingAlgorithm, IReadOnlyList<byte[]>? certificateChain)
    {
        var claims = CBORObject.NewMap();
        if (!string.IsNullOrWhiteSpace(issuer))
            claims.Add(IssuerClaim, issuer);
        claims.Add(SubjectClaim, payload.Subject);
        if (payload.ExpiresAt.HasValue)
            claims.Add(ExpirationClaim, payload.ExpiresAt.Value);
        claims.Add(IssuedAtClaim, payload.IssuedAt);
        if (payload.TimeToLive.HasValue)
            claims.Add(TimeToLiveClaim, payload.TimeToLive.Value);

        var statusList = CBORObject.NewMap()
            .Add("bits", payload.StatusList.Bits)
            .Add("lst", Base64UrlEncoder.DecodeBytes(payload.StatusList.List));
        if (payload.StatusList.AggregationUri != null)
            statusList.Add("aggregation_uri", payload.StatusList.AggregationUri);
        claims.Add(StatusListClaim, statusList);

        var unprotectedHeader = CBORObject.NewMap();
        if (!string.IsNullOrEmpty(signingKey.KeyId))
            unprotectedHeader.Add(CoseMessage.KeyIdLabel, System.Text.Encoding.UTF8.GetBytes(signingKey.KeyId));
        if (certificateChain != null)
            unprotectedHeader.Add(CoseMessage.X5ChainLabel, EncodeX5Chain(certificateChain));

        return CoseMessage.Sign(
            CBORObject.NewMap().Add(CoseMessage.TypeLabel, StatusListConstants.CwtMediaType),
            unprotectedHeader,
            claims.EncodeToBytes(),
            signingKey,
            signingAlgorithm);
    }

    /// <summary>
    /// Parses a token and checks its structure. The signature and the time claims are not checked.
    /// </summary>
    /// <exception cref="SecurityTokenException">The token does not follow RFC 10100.</exception>
    public static StatusListCwt Decode(byte[] token)
    {
        var message = CoseMessage.Decode(token);

        var type = message.ProtectedHeader.GetOrDefault(CoseMessage.TypeLabel, null);
        if (!CBORObject.FromObject(StatusListConstants.CwtMediaType).Equals(type) &&
            !CBORObject.FromObject(StatusListConstants.CwtContentFormatId).Equals(type))
        {
            throw new SecurityTokenException($"Invalid token type: expected '{StatusListConstants.CwtMediaType}', found '{type}'");
        }

        var claims = CoseMessage.DecodeCbor(message.Payload, "CWT claims set");
        if (!CoseMessage.IsUntagged(claims, CBORType.Map))
            throw new SecurityTokenException("CWT claims set must be a map");

        var statusList = claims.GetOrDefault(StatusListClaim, null);
        if (!CoseMessage.IsUntagged(statusList, CBORType.Map))
            throw new SecurityTokenException("Status List Token must have a status_list map");

        var list = statusList!.GetOrDefault("lst", null);
        if (!CoseMessage.IsUntagged(list, CBORType.ByteString))
            throw new SecurityTokenException("Status List lst field must be a byte string");

        var payload = new StatusListTokenPayload
        {
            Subject = ReadText(claims, SubjectClaim, "subject")
                ?? throw new SecurityTokenException("Status List Token must have a subject claim"),
            IssuedAt = ReadTime(claims, IssuedAtClaim, "issued at")
                ?? throw new SecurityTokenException("Status List Token must have an issued at claim"),
            ExpiresAt = ReadTime(claims, ExpirationClaim, "expiration time"),
            TimeToLive = ReadPositiveInteger(claims, CBORObject.FromObject(TimeToLiveClaim), "time to live"),
            StatusList = new StatusListModel
            {
                Bits = ReadPositiveInteger(statusList, CBORObject.FromObject("bits"), "bits") ?? 0,
                List = Base64UrlEncoder.Encode(list!.GetByteString()),
                AggregationUri = ReadText(statusList, "aggregation_uri", "aggregation_uri")
            }
        };

        return new StatusListCwt(message, payload, ReadText(claims, IssuerClaim, "issuer"), ReadTime(claims, NotBeforeClaim, "not before"));
    }

    public void VerifySignature(SecurityKey key) => _message.Verify(key);

    /// <summary>
    /// Describes the token for key resolution.
    /// </summary>
    public StatusListCwtKeyContext CreateKeyContext()
    {
        var keyId = _message.GetHeader(CoseMessage.KeyIdLabel);
        if (keyId is not null && !CoseMessage.IsUntagged(keyId, CBORType.ByteString))
            throw new SecurityTokenException("COSE kid header must be a byte string");

        return new StatusListCwtKeyContext
        {
            Subject = Payload.Subject,
            Issuer = Issuer,
            KeyId = keyId?.GetByteString(),
            CertificateChain = DecodeX5Chain(_message.GetHeader(CoseMessage.X5ChainLabel))
                .Select(SigningCertificates.Load).ToArray()
        };
    }

    // RFC 9360: one certificate is a byte string, more are an array of byte strings
    private static CBORObject EncodeX5Chain(IReadOnlyList<byte[]> certificates)
    {
        if (certificates.Count == 1)
            return CBORObject.FromObject(certificates[0]);

        var chain = CBORObject.NewArray();
        foreach (var certificate in certificates)
            chain.Add(certificate);
        return chain;
    }

    private static IEnumerable<byte[]> DecodeX5Chain(CBORObject? header)
    {
        if (header is null)
            return Array.Empty<byte[]>();
        if (CoseMessage.IsUntagged(header, CBORType.ByteString))
            return new[] { header.GetByteString() };
        if (CoseMessage.IsUntagged(header, CBORType.Array) && header.Count > 0 &&
            header.Values.All(c => CoseMessage.IsUntagged(c, CBORType.ByteString)))
        {
            return header.Values.Select(c => c.GetByteString());
        }

        throw new SecurityTokenException("COSE x5chain header must contain certificates as byte strings");
    }

    private static string? ReadText(CBORObject map, object key, string name)
    {
        var value = map.GetOrDefault(key, null);
        if (value is null)
            return null;
        return CoseMessage.IsUntagged(value, CBORType.TextString)
            ? value.AsString()
            : throw new SecurityTokenException($"Status List Token {name} must be a text string");
    }

    private static long? ReadTime(CBORObject claims, int label, string name)
    {
        var value = claims.GetOrDefault(label, null);
        if (value is null)
            return null;

        if (CoseMessage.IsUntagged(value, CBORType.Integer) || CoseMessage.IsUntagged(value, CBORType.FloatingPoint))
        {
            var seconds = Math.Floor(value.AsDouble());
            if (seconds >= 0 && seconds <= MaxUnixTime)
                return (long)seconds;
        }

        throw new SecurityTokenException($"Status List Token {name} must be a valid number of seconds");
    }

    private static int? ReadPositiveInteger(CBORObject map, CBORObject key, string name)
    {
        var value = map.GetOrDefault(key, null);
        if (value is null)
            return null;
        if (!CoseMessage.IsUntagged(value, CBORType.Integer) || value.AsNumber().Sign <= 0)
            throw new SecurityTokenException($"Status List Token {name} must be a positive integer");
        return value.CanValueFitInInt32() ? value.AsInt32() : int.MaxValue;
    }
}
