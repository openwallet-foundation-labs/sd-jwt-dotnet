using Microsoft.IdentityModel.Tokens;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Key resolver over a fixed set of trusted issuers. Each issuer can have several keys, so a new key
/// can be trusted before the old one is retired.
/// </summary>
public sealed class StaticIssuerKeyResolver : IJwksKeyResolver
{
    private readonly Dictionary<string, IReadOnlyList<SecurityKey>> _keys;

    /// <summary>
    /// Initializes a new instance of the <see cref="StaticIssuerKeyResolver"/> class.
    /// </summary>
    /// <param name="keys">Verification keys by issuer.</param>
    public StaticIssuerKeyResolver(IReadOnlyDictionary<string, IReadOnlyList<SecurityKey>> keys)
    {
        if (keys == null)
        {
            throw new ArgumentNullException(nameof(keys));
        }

        _keys = keys.ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<SecurityKey>> ResolveKeysAsync(string issuer, CancellationToken cancellationToken = default)
        => Task.FromResult(_keys.TryGetValue(issuer, out var keys) ? keys : Array.Empty<SecurityKey>());

    /// <inheritdoc/>
    public Task<SecurityKey?> ResolveKeyAsync(string issuer, string keyId, CancellationToken cancellationToken = default)
        => Task.FromResult(_keys.TryGetValue(issuer, out var keys)
            ? keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal))
            : null);
}
