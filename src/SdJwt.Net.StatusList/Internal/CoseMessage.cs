using Microsoft.IdentityModel.Tokens;
using PeterO.Cbor;
using SdJwt.Net.Internal;

namespace SdJwt.Net.StatusList.Internal;

/// <summary>
/// A tagged COSE_Sign1 or COSE_Mac0 message (RFC 9052) with an attached payload.
/// </summary>
internal sealed class CoseMessage
{
    internal const int AlgorithmLabel = 1;
    internal const int CriticalLabel = 2;
    internal const int KeyIdLabel = 4;
    internal const int TypeLabel = 16;
    internal const int X5ChainLabel = 33;

    private const int Mac0Tag = 17;
    private const int Sign1Tag = 18;

    private static readonly int[] UnderstoodLabels = { AlgorithmLabel, KeyIdLabel, TypeLabel, X5ChainLabel };

    // The first entry of each JOSE name is used for signing.
    private static readonly Algorithm[] Algorithms =
    {
        new(-7, SecurityAlgorithms.EcdsaSha256, Sign1Tag, 64),
        new(-35, SecurityAlgorithms.EcdsaSha384, Sign1Tag, 96),
        new(-36, SecurityAlgorithms.EcdsaSha512, Sign1Tag, 132),
        new(-9, SecurityAlgorithms.EcdsaSha256, Sign1Tag, 64),
        new(-51, SecurityAlgorithms.EcdsaSha384, Sign1Tag, 96),
        new(-52, SecurityAlgorithms.EcdsaSha512, Sign1Tag, 132),
        new(-37, SecurityAlgorithms.RsaSsaPssSha256, Sign1Tag, null),
        new(-38, SecurityAlgorithms.RsaSsaPssSha384, Sign1Tag, null),
        new(-39, SecurityAlgorithms.RsaSsaPssSha512, Sign1Tag, null),
        new(5, SecurityAlgorithms.HmacSha256, Mac0Tag, 32),
        new(6, SecurityAlgorithms.HmacSha384, Mac0Tag, 48),
        new(7, SecurityAlgorithms.HmacSha512, Mac0Tag, 64)
    };

    private readonly Algorithm _algorithm;
    private readonly byte[] _protectedBytes;
    private readonly CBORObject _unprotectedHeader;
    private readonly byte[] _signature;

    private CoseMessage(Algorithm algorithm, byte[] protectedBytes, CBORObject protectedHeader, CBORObject unprotectedHeader, byte[] payload, byte[] signature)
    {
        _algorithm = algorithm;
        _protectedBytes = protectedBytes;
        _unprotectedHeader = unprotectedHeader;
        _signature = signature;
        ProtectedHeader = protectedHeader;
        Payload = payload;
    }

    /// <summary>Gets the header parameters covered by the signature.</summary>
    public CBORObject ProtectedHeader
    {
        get;
    }

    /// <summary>Gets the payload. It is untrusted until <see cref="Verify"/> succeeds.</summary>
    public byte[] Payload
    {
        get;
    }

    /// <summary>
    /// Gets a header parameter from the protected or unprotected header, or null when absent.
    /// </summary>
    public CBORObject? GetHeader(int label) => ProtectedHeader.GetOrDefault(label, null) ?? _unprotectedHeader.GetOrDefault(label, null);

    /// <summary>
    /// Signs a payload. The algorithm identifier is added to the protected header.
    /// </summary>
    public static byte[] Sign(CBORObject protectedHeader, CBORObject unprotectedHeader, byte[] payload, SecurityKey key, string joseAlgorithm)
    {
        var algorithm = Array.Find(Algorithms, a => a.JoseName == joseAlgorithm)
            ?? throw new NotSupportedException($"Algorithm '{joseAlgorithm}' is not supported for COSE. Use ES256, ES384, ES512, PS256, PS384, PS512, HS256, HS384, or HS512.");
        var protectedBytes = protectedHeader.Set(AlgorithmLabel, algorithm.Id).EncodeToBytes();

        var provider = key.CryptoProviderFactory.CreateForSigning(key, algorithm.JoseName);
        try
        {
            var signature = provider.Sign(CreateSignatureInput(algorithm, protectedBytes, payload));
            return CBORObject.NewArray().Add(protectedBytes).Add(unprotectedHeader).Add(payload).Add(signature)
                .WithTag(algorithm.Tag).EncodeToBytes();
        }
        finally
        {
            key.CryptoProviderFactory.ReleaseSignatureProvider(provider);
        }
    }

    /// <summary>
    /// Parses a message without verifying its signature.
    /// </summary>
    /// <exception cref="SecurityTokenException">The message is malformed or uses an unsupported feature.</exception>
    public static CoseMessage Decode(byte[] encoded)
    {
        var message = DecodeCbor(encoded, "COSE message");
        if (message.TagCount != 1 || !(message.HasMostOuterTag(Sign1Tag) || message.HasMostOuterTag(Mac0Tag)))
        {
            throw new SecurityTokenException("Status List Token must be a tagged COSE_Sign1 or COSE_Mac0 message without a CWT tag");
        }

        var tag = message.HasMostOuterTag(Sign1Tag) ? Sign1Tag : Mac0Tag;
        message = message.Untag();
        if (message.Type != CBORType.Array || message.Count != 4 ||
            !IsUntagged(message[0], CBORType.ByteString) || !IsUntagged(message[1], CBORType.Map) ||
            !IsUntagged(message[2], CBORType.ByteString) || !IsUntagged(message[3], CBORType.ByteString))
        {
            throw new SecurityTokenException("COSE message must contain a protected header, an unprotected header, an attached payload, and a signature");
        }

        var protectedBytes = message[0].GetByteString();
        var protectedHeader = DecodeCbor(protectedBytes, "COSE protected header");
        if (!IsUntagged(protectedHeader, CBORType.Map))
        {
            throw new SecurityTokenException("COSE protected header must be a map");
        }

        if (message[1].Keys.Any(protectedHeader.ContainsKey))
        {
            throw new SecurityTokenException("COSE header parameters must not be repeated in the unprotected header");
        }

        ValidateCriticalHeaders(protectedHeader, message[1]);

        var algorithmId = protectedHeader.GetOrDefault(AlgorithmLabel, null);
        var algorithm = Array.Find(Algorithms, a => a.Tag == tag && CBORObject.FromObject(a.Id).Equals(algorithmId))
            ?? throw new SecurityTokenException($"COSE algorithm '{algorithmId}' is missing, not supported, or does not match the message type");

        return new CoseMessage(algorithm, protectedBytes, protectedHeader, message[1], message[2].GetByteString(), message[3].GetByteString());
    }

    /// <summary>
    /// Verifies the signature or MAC.
    /// </summary>
    /// <exception cref="SecurityTokenException">The signature is invalid or the key does not suit the algorithm.</exception>
    public void Verify(SecurityKey key)
    {
        if (key is X509SecurityKey certificateKey)
        {
            key = SigningCertificates.GetVerificationKey(certificateKey.Certificate);
        }

        // An ECDSA signature length depends on the curve, so this also rejects keys on another curve
        if (_algorithm.SignatureLength is int length && _signature.Length != length)
        {
            throw new SecurityTokenInvalidSignatureException("Status List Token signature has an invalid length");
        }

        bool isValid;
        try
        {
            var provider = key.CryptoProviderFactory.CreateForVerifying(key, _algorithm.JoseName);
            try
            {
                isValid = provider.Verify(CreateSignatureInput(_algorithm, _protectedBytes, Payload), _signature);
            }
            finally
            {
                key.CryptoProviderFactory.ReleaseSignatureProvider(provider);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            throw new SecurityTokenInvalidSignatureException("The key cannot verify the Status List Token signature", ex);
        }

        if (!isValid)
        {
            throw new SecurityTokenInvalidSignatureException("Status List Token signature is invalid");
        }
    }

    /// <summary>
    /// Decodes one CBOR data item. Duplicate map keys and trailing bytes are errors.
    /// </summary>
    internal static CBORObject DecodeCbor(byte[] encoded, string description)
    {
        try
        {
            return CBORObject.DecodeFromBytes(encoded);
        }
        catch (CBORException ex)
        {
            throw new SecurityTokenException($"{description} is not valid CBOR", ex);
        }
    }

    internal static bool IsUntagged(CBORObject? value, CBORType type) => value is { IsTagged: false } && value.Type == type;

    private static void ValidateCriticalHeaders(CBORObject protectedHeader, CBORObject unprotectedHeader)
    {
        if (unprotectedHeader.ContainsKey(CriticalLabel))
        {
            throw new SecurityTokenException("COSE crit header must be protected");
        }

        var critical = protectedHeader.GetOrDefault(CriticalLabel, null);
        if (critical is null)
        {
            return;
        }

        if (!IsUntagged(critical, CBORType.Array) || critical.Count == 0 ||
            critical.Values.Any(label => !protectedHeader.ContainsKey(label) ||
                !UnderstoodLabels.Any(understood => CBORObject.FromObject(understood).Equals(label))))
        {
            throw new SecurityTokenException("COSE message has critical header parameters that are not supported");
        }
    }

    private static byte[] CreateSignatureInput(Algorithm algorithm, byte[] protectedBytes, byte[] payload)
    {
        return CBORObject.NewArray()
            .Add(algorithm.Tag == Sign1Tag ? "Signature1" : "MAC0")
            .Add(protectedBytes)
            .Add(Array.Empty<byte>())
            .Add(payload)
            .EncodeToBytes();
    }

    private sealed record Algorithm(int Id, string JoseName, int Tag, int? SignatureLength);
}
