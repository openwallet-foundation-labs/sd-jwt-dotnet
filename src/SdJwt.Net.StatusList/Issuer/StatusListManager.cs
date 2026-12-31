using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Internal;
using SdJwt.Net.StatusList.Internal;
using SdJwt.Net.StatusList.Models;
using System.Collections;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using StatusListModel = SdJwt.Net.StatusList.Models.StatusList;

namespace SdJwt.Net.StatusList.Issuer;

/// <summary>
/// Manages the creation and signing of Status List Tokens according to RFC 10100.
/// Provides scalable, privacy-preserving credential status management with compression and caching.
/// </summary>
public class StatusListManager
{
    private readonly SecurityKey _signingKey;
    private readonly string _signingAlgorithm;
    private readonly string[]? _x5c;

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusListManager"/> class.
    /// </summary>
    /// <param name="signingKey">The security key used to sign the Status List Token.</param>
    /// <param name="signingAlgorithm">The JWT signing algorithm.</param>
    public StatusListManager(SecurityKey signingKey, string signingAlgorithm)
    {
        if (string.IsNullOrWhiteSpace(signingAlgorithm))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(signingAlgorithm));

        _signingKey = signingKey ?? throw new ArgumentNullException(nameof(signingKey));
        _signingAlgorithm = signingAlgorithm;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusListManager"/> class that publishes the signing certificate
    /// chain in the <c>x5c</c> header, as HAIP requires for Status List Tokens.
    /// </summary>
    /// <param name="signingKey">The security key used to sign the Status List Token.</param>
    /// <param name="signingAlgorithm">The JWT signing algorithm.</param>
    /// <param name="certificateChain">The signing certificate followed by any intermediates. The trust anchor must be left out.</param>
    public StatusListManager(SecurityKey signingKey, string signingAlgorithm, IReadOnlyList<X509Certificate2> certificateChain)
        : this(signingKey, signingAlgorithm)
    {
        if (certificateChain == null)
            throw new ArgumentNullException(nameof(certificateChain));

        _x5c = SigningCertificates.EncodeChain(signingKey, certificateChain, nameof(certificateChain));
    }

    /// <summary>
    /// Creates a signed Status List Token according to RFC 10100.
    /// </summary>
    /// <param name="subject">The subject (URI) of the Status List Token. Must equal the uri in referenced tokens.</param>
    /// <param name="statusValues">Array of status values for Referenced Tokens.</param>
    /// <param name="bits">Number of bits per status value (1, 2, 4, or 8).</param>
    /// <param name="validUntil">Optional expiration time.</param>
    /// <param name="timeToLive">Optional TTL in seconds for caching.</param>
    /// <param name="aggregationUri">Optional URI for Status List Aggregation.</param>
    /// <param name="issuer">Optional issuer identifier to include in the Status List Token.</param>
    /// <returns>A signed Status List Token in JWT format.</returns>
    public async Task<string> CreateStatusListTokenAsync(
        string subject,
        byte[] statusValues,
        int bits = 1,
        DateTime? validUntil = null,
        int? timeToLive = null,
        string? aggregationUri = null,
        string? issuer = null)
    {
        var payload = await CreatePayloadAsync(subject, statusValues, bits, validUntil, timeToLive, aggregationUri);

        return CreateJwtToken(payload, issuer);
    }

    /// <summary>
    /// Creates a Status List Token from a BitArray of status values.
    /// </summary>
    /// <param name="subject">The subject (URI) of the Status List Token.</param>
    /// <param name="statusBits">BitArray representing status values.</param>
    /// <param name="bits">Number of bits per status value.</param>
    /// <param name="validUntil">Optional expiration time.</param>
    /// <param name="timeToLive">Optional TTL in seconds.</param>
    /// <param name="aggregationUri">Optional aggregation URI.</param>
    /// <param name="issuer">Optional issuer identifier to include in the Status List Token.</param>
    /// <returns>A signed Status List Token.</returns>
    public async Task<string> CreateStatusListTokenFromBitArrayAsync(
        string subject,
        BitArray statusBits,
        int bits = 1,
        DateTime? validUntil = null,
        int? timeToLive = null,
        string? aggregationUri = null,
        string? issuer = null)
    {
        if (statusBits == null)
            throw new ArgumentNullException(nameof(statusBits));

        // Convert BitArray to byte array based on bit size
        var statusValues = ConvertBitArrayToStatusValues(statusBits, bits);

        return await CreateStatusListTokenAsync(
            subject, statusValues, bits, validUntil, timeToLive, aggregationUri, issuer);
    }

    /// <summary>
    /// Updates the status of specific Referenced Tokens in an existing Status List.
    /// </summary>
    /// <param name="existingToken">The current Status List Token.</param>
    /// <param name="updates">Dictionary mapping indices to new status values.</param>
    /// <returns>A new Status List Token with updated statuses.</returns>
    public async Task<string> UpdateStatusAsync(string existingToken, Dictionary<int, StatusType> updates)
    {
        if (string.IsNullOrEmpty(existingToken))
            throw new ArgumentException("Existing token cannot be null or empty", nameof(existingToken));
        if (updates == null || updates.Count == 0)
            throw new ArgumentException("Updates cannot be null or empty", nameof(updates));

        // Parse existing token
        var tokenHandler = new JwtSecurityTokenHandler();
        var jwt = tokenHandler.ReadJwtToken(existingToken);

        // Extract status list from payload
        var statusListJson = jwt.Claims.FirstOrDefault(c => c.Type == "status_list")?.Value
            ?? throw new InvalidOperationException("Status list claim not found in token");

        var statusList = JsonSerializer.Deserialize<StatusListModel>(statusListJson, SdJwtConstants.DefaultJsonSerializerOptions)
            ?? throw new InvalidOperationException("Failed to deserialize status list");

        var currentValues = await ApplyUpdatesAsync(statusList, updates);

        // Create new token with updated values
        var subject = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sub)?.Value
            ?? throw new InvalidOperationException("Subject claim not found in token");

        var exp = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Exp)?.Value;
        DateTime? validUntil = null;
        if (!string.IsNullOrEmpty(exp) && long.TryParse(exp, out var expValue))
        {
            validUntil = DateTimeOffset.FromUnixTimeSeconds(expValue).UtcDateTime;
        }

        var ttl = jwt.Claims.FirstOrDefault(c => c.Type == "ttl")?.Value;
        int? timeToLive = null;
        if (!string.IsNullOrEmpty(ttl) && int.TryParse(ttl, out var ttlValue))
        {
            timeToLive = ttlValue;
        }

        return await CreateStatusListTokenAsync(
            subject, currentValues, statusList.Bits, validUntil, timeToLive, statusList.AggregationUri, jwt.Issuer);
    }

    /// <summary>
    /// Revokes Referenced Tokens by setting their status to INVALID.
    /// </summary>
    /// <param name="existingToken">The current Status List Token.</param>
    /// <param name="indices">Indices of tokens to revoke.</param>
    /// <returns>Updated Status List Token.</returns>
    public async Task<string> RevokeTokensAsync(string existingToken, int[] indices)
    {
        var updates = indices.ToDictionary(i => i, _ => StatusType.Invalid);
        return await UpdateStatusAsync(existingToken, updates);
    }

    /// <summary>
    /// Suspends Referenced Tokens by setting their status to SUSPENDED.
    /// </summary>
    /// <param name="existingToken">The current Status List Token.</param>
    /// <param name="indices">Indices of tokens to suspend.</param>
    /// <returns>Updated Status List Token.</returns>
    public async Task<string> SuspendTokensAsync(string existingToken, int[] indices)
    {
        var updates = indices.ToDictionary(i => i, _ => StatusType.Suspended);
        return await UpdateStatusAsync(existingToken, updates);
    }

    /// <summary>
    /// Reinstates Referenced Tokens by setting their status to VALID.
    /// </summary>
    /// <param name="existingToken">The current Status List Token.</param>
    /// <param name="indices">Indices of tokens to reinstate.</param>
    /// <returns>Updated Status List Token.</returns>
    public async Task<string> ReinstateTokensAsync(string existingToken, int[] indices)
    {
        var updates = indices.ToDictionary(i => i, _ => StatusType.Valid);
        return await UpdateStatusAsync(existingToken, updates);
    }

    /// <summary>
    /// Creates a Status List Aggregation document.
    /// </summary>
    /// <param name="statusListUris">Array of Status List Token URIs.</param>
    /// <returns>JSON representation of Status List Aggregation.</returns>
    public string CreateStatusListAggregation(string[] statusListUris)
    {
        if (statusListUris == null || statusListUris.Length == 0)
            throw new ArgumentException("Status list URIs cannot be null or empty", nameof(statusListUris));

        var aggregation = new StatusListAggregation
        {
            StatusLists = statusListUris
        };

        return JsonSerializer.Serialize(aggregation, SdJwtConstants.DefaultJsonSerializerOptions);
    }

    /// <summary>
    /// Creates a JWT token from the Status List Token payload.
    /// </summary>
    private string CreateJwtToken(StatusListTokenPayload payload, string? issuer)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var header = new JwtHeader(new SigningCredentials(_signingKey, _signingAlgorithm))
        {
            [JwtHeaderParameterNames.Typ] = StatusListConstants.JwtType
        };
        if (_x5c != null)
            header[JwtHeaderParameterNames.X5c] = _x5c;

        var claims = new List<Claim>
                {
            new(JwtRegisteredClaimNames.Sub, payload.Subject),
            new(JwtRegisteredClaimNames.Iat, payload.IssuedAt.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("status_list", JsonSerializer.Serialize(payload.StatusList, SdJwtConstants.DefaultJsonSerializerOptions), JsonClaimValueTypes.Json)
        };

        if (!string.IsNullOrWhiteSpace(issuer))
            claims.Add(new(JwtRegisteredClaimNames.Iss, issuer));

        if (payload.ExpiresAt.HasValue)
            claims.Add(new(JwtRegisteredClaimNames.Exp, payload.ExpiresAt.Value.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        if (payload.TimeToLive.HasValue)
            claims.Add(new("ttl", payload.TimeToLive.Value.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        var jwtPayload = new JwtPayload(claims);
        var token = new JwtSecurityToken(header, jwtPayload);

        return tokenHandler.WriteToken(token);
    }

    /// <summary>
    /// Creates a Status List Token in CWT format (RFC 10100 Section 5.2).
    /// Asymmetric keys produce a COSE_Sign1 message and symmetric keys a COSE_Mac0 message.
    /// </summary>
    /// <param name="subject">The URI of the Status List Token. It must equal the uri in the Referenced Tokens.</param>
    /// <param name="statusValues">The status values, one per Referenced Token.</param>
    /// <param name="bits">The number of bits per status: 1, 2, 4, or 8.</param>
    /// <param name="validUntil">Optional expiration time.</param>
    /// <param name="timeToLive">Optional maximum cache time in seconds.</param>
    /// <param name="aggregationUri">Optional URI of the Status List Aggregation.</param>
    /// <param name="issuer">Optional issuer identifier.</param>
    /// <returns>The binary token. Serve it as <c>application/statuslist+cwt</c>.</returns>
    /// <exception cref="NotSupportedException">The signing algorithm has no supported COSE equivalent.</exception>
    public async Task<byte[]> CreateStatusListCwtAsync(
        string subject,
        byte[] statusValues,
        int bits = 1,
        DateTime? validUntil = null,
        int? timeToLive = null,
        string? aggregationUri = null,
        string? issuer = null)
    {
        var payload = await CreatePayloadAsync(subject, statusValues, bits, validUntil, timeToLive, aggregationUri);
        var certificateChain = _x5c?.Select(Convert.FromBase64String).ToArray();

        return StatusListCwt.Encode(payload, issuer, _signingKey, _signingAlgorithm, certificateChain);
    }

    /// <summary>
    /// Updates statuses in a Status List Token in CWT format and signs it again with a new issue time.
    /// </summary>
    /// <param name="existingToken">The token to update. Its signature is not verified.</param>
    /// <param name="updates">The new status for each index.</param>
    /// <returns>The updated binary token.</returns>
    public async Task<byte[]> UpdateStatusListCwtAsync(byte[] existingToken, Dictionary<int, StatusType> updates)
    {
        if (existingToken == null || existingToken.Length == 0)
            throw new ArgumentException("Existing token cannot be null or empty", nameof(existingToken));
        if (updates == null || updates.Count == 0)
            throw new ArgumentException("Updates cannot be null or empty", nameof(updates));

        var token = StatusListCwt.Decode(existingToken);
        var payload = token.Payload;
        var statusValues = await ApplyUpdatesAsync(payload.StatusList, updates);
        DateTime? validUntil = payload.ExpiresAt.HasValue
            ? DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt.Value).UtcDateTime
            : null;

        return await CreateStatusListCwtAsync(
            payload.Subject, statusValues, payload.StatusList.Bits, validUntil, payload.TimeToLive, payload.StatusList.AggregationUri, token.Issuer);
    }

    private static async Task<StatusListTokenPayload> CreatePayloadAsync(
        string subject,
        byte[] statusValues,
        int bits,
        DateTime? validUntil,
        int? timeToLive,
        string? aggregationUri)
    {
        if (string.IsNullOrWhiteSpace(subject))
            throw new ArgumentException("Subject cannot be null or empty", nameof(subject));
        if (statusValues == null)
            throw new ArgumentNullException(nameof(statusValues));
        if (bits != 1 && bits != 2 && bits != 4 && bits != 8)
            throw new ArgumentException("Bits must be 1, 2, 4, or 8", nameof(bits));
        if (timeToLive <= 0)
            throw new ArgumentException("Time to live must be a positive number of seconds", nameof(timeToLive));
        foreach (var statusValue in statusValues)
            EnsureStatusFits(statusValue, bits, nameof(statusValues));

        // Create compressed byte array according to specification
        var encodedBits = await StatusListCodec.EncodeAsync(statusValues, bits);

        // Create Status List structure
        var statusList = new StatusListModel
        {
            Bits = bits,
            List = encodedBits,
            AggregationUri = aggregationUri
        };

        return new StatusListTokenPayload
        {
            Subject = subject,
            IssuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ExpiresAt = validUntil.HasValue ? ((DateTimeOffset)validUntil.Value).ToUnixTimeSeconds() : null,
            TimeToLive = timeToLive,
            StatusList = statusList
        };
    }

    private static async Task<byte[]> ApplyUpdatesAsync(StatusListModel statusList, Dictionary<int, StatusType> updates)
    {
        var statusValues = await StatusListCodec.DecodeAsync(statusList.List, statusList.Bits);

        foreach (var update in updates)
        {
            var index = update.Key;
            EnsureStatusFits((int)update.Value, statusList.Bits, nameof(updates));

            if (index < 0 || index >= statusValues.Length)
                throw new ArgumentOutOfRangeException(nameof(updates), $"Index {index} is out of range");

            statusValues[index] = (byte)update.Value;
        }

        return statusValues;
    }

    #region Safe API Methods for Production Use

    /// <summary>
    /// Safely extracts status bits from a Status List Token using proper parsing.
    /// Provides safe alternative to manual bit manipulation.
    /// </summary>
    /// <param name="statusListToken">The Status List Token to parse.</param>
    /// <returns>BitArray containing the status bits.</returns>
    public static BitArray GetBitsFromToken(string statusListToken)
    {
        if (string.IsNullOrEmpty(statusListToken))
            throw new ArgumentException("Status list token cannot be null or empty", nameof(statusListToken));

        var tokenHandler = new JwtSecurityTokenHandler();
        var jwt = tokenHandler.ReadJwtToken(statusListToken);

        var statusListClaim = jwt.Claims.FirstOrDefault(c => c.Type == "status_list")?.Value
            ?? throw new InvalidOperationException("Status list claim not found in token");

        var statusList = JsonSerializer.Deserialize<StatusListModel>(statusListClaim, SdJwtConstants.DefaultJsonSerializerOptions)
            ?? throw new InvalidOperationException("Failed to deserialize status list");

        // Decompress and convert to BitArray
        var statusValues = StatusListCodec.DecodeAsync(statusList.List, statusList.Bits).GetAwaiter().GetResult();

        // Convert status values to bit array
        var totalBits = statusValues.Length * statusList.Bits;
        var bitArray = new BitArray(totalBits);

        for (int i = 0; i < statusValues.Length; i++)
        {
            var statusValue = statusValues[i];
            var bitIndex = i * statusList.Bits;

            for (int bit = 0; bit < statusList.Bits; bit++)
            {
                var globalBitIndex = bitIndex + bit;
                bitArray[globalBitIndex] = (statusValue & (1 << bit)) != 0;
            }
        }

        return bitArray;
    }

    /// <summary>
    /// Creates a properly initialized BitArray for status list with specified number of credentials and bits per credential.
    /// Provides safe initialization avoiding manual bit calculation errors.
    /// </summary>
    /// <param name="credentialCount">Number of credentials the status list will track.</param>
    /// <param name="bitsPerCredential">Number of bits per credential (1, 2, 4, or 8).</param>
    /// <returns>Initialized BitArray ready for use.</returns>
    public BitArray CreateStatusBits(int credentialCount, int bitsPerCredential = 1)
    {
        if (credentialCount <= 0)
            throw new ArgumentException("Credential count must be positive", nameof(credentialCount));

        if (bitsPerCredential != 1 && bitsPerCredential != 2 && bitsPerCredential != 4 && bitsPerCredential != 8)
            throw new ArgumentException("Bits per credential must be 1, 2, 4, or 8", nameof(bitsPerCredential));

        var totalBits = credentialCount * bitsPerCredential;
        return new BitArray(totalBits); // All bits default to false (Valid status)
    }

    /// <summary>
    /// Safely sets the status of a credential in a status bits array.
    /// Prevents manual bit manipulation errors and ensures correct encoding.
    /// </summary>
    /// <param name="statusBits">The BitArray containing status bits.</param>
    /// <param name="credentialIndex">The index of the credential to update.</param>
    /// <param name="status">The new status to set.</param>
    /// <param name="bitsPerCredential">Number of bits per credential (defaults to 1).</param>
    public void SetCredentialStatus(BitArray statusBits, int credentialIndex, StatusType status, int bitsPerCredential = 1)
    {
        if (statusBits == null)
            throw new ArgumentNullException(nameof(statusBits));

        if (credentialIndex < 0)
            throw new ArgumentException("Credential index must be non-negative", nameof(credentialIndex));

        if (bitsPerCredential != 1 && bitsPerCredential != 2 && bitsPerCredential != 4 && bitsPerCredential != 8)
            throw new ArgumentException("Bits per credential must be 1, 2, 4, or 8", nameof(bitsPerCredential));

        var startBitIndex = credentialIndex * bitsPerCredential;

        if (startBitIndex + bitsPerCredential > statusBits.Length)
            throw new ArgumentOutOfRangeException(nameof(credentialIndex),
                $"Credential index {credentialIndex} with {bitsPerCredential} bits would exceed BitArray length {statusBits.Length}");

        var statusValue = (int)status;
        EnsureStatusFits(statusValue, bitsPerCredential, nameof(status));

        // Set bits for this credential (little-endian format)
        for (int bit = 0; bit < bitsPerCredential; bit++)
        {
            var bitIndex = startBitIndex + bit;
            statusBits[bitIndex] = (statusValue & (1 << bit)) != 0;
        }
    }

    /// <summary>
    /// Safely retrieves the status of a credential from a status bits array.
    /// Prevents manual bit manipulation errors and ensures correct decoding.
    /// </summary>
    /// <param name="statusBits">The BitArray containing status bits.</param>
    /// <param name="credentialIndex">The index of the credential to query.</param>
    /// <param name="bitsPerCredential">Number of bits per credential (defaults to 1).</param>
    /// <returns>The status of the specified credential.</returns>
    public StatusType GetCredentialStatus(BitArray statusBits, int credentialIndex, int bitsPerCredential = 1)
    {
        if (statusBits == null)
            throw new ArgumentNullException(nameof(statusBits));

        if (credentialIndex < 0)
            throw new ArgumentException("Credential index must be non-negative", nameof(credentialIndex));

        if (bitsPerCredential != 1 && bitsPerCredential != 2 && bitsPerCredential != 4 && bitsPerCredential != 8)
            throw new ArgumentException("Bits per credential must be 1, 2, 4, or 8", nameof(bitsPerCredential));

        var startBitIndex = credentialIndex * bitsPerCredential;

        if (startBitIndex + bitsPerCredential > statusBits.Length)
            throw new ArgumentOutOfRangeException(nameof(credentialIndex),
                $"Credential index {credentialIndex} with {bitsPerCredential} bits would exceed BitArray length {statusBits.Length}");

        var statusValue = 0;

        // Extract bits for this credential (little-endian format)
        for (int bit = 0; bit < bitsPerCredential; bit++)
        {
            var bitIndex = startBitIndex + bit;
            if (statusBits[bitIndex])
            {
                statusValue |= (1 << bit);
            }
        }

        return StatusTypeExtensions.FromValue((byte)statusValue);
    }

    #endregion

    /// <summary>
    /// Rejects status values that the list cannot represent. Truncating them would change their meaning,
    /// for example SUSPENDED (0x02) would be stored as VALID (0x00) in a 1-bit list.
    /// </summary>
    private static void EnsureStatusFits(int statusValue, int bits, string parameterName)
    {
        if (statusValue < 0 || statusValue >= 1 << bits)
            throw new ArgumentException($"Status value {statusValue} cannot be represented with {bits} bit(s) per token", parameterName);
    }

    /// <summary>
    /// Converts BitArray to status values based on bit size.
    /// </summary>
    private static byte[] ConvertBitArrayToStatusValues(BitArray bitArray, int bits)
    {
        var statusCount = bitArray.Length / bits;
        var statusValues = new byte[statusCount];

        for (int i = 0; i < statusCount; i++)
        {
            byte statusValue = 0;
            for (int bit = 0; bit < bits; bit++)
            {
                var bitIndex = i * bits + bit;
                if (bitIndex < bitArray.Length && bitArray[bitIndex])
                {
                    statusValue |= (byte)(1 << bit);
                }
            }
            statusValues[i] = statusValue;
        }

        return statusValues;
    }
}
