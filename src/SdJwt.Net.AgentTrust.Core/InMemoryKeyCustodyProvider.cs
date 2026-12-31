using Microsoft.IdentityModel.Tokens;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// In-memory key custody for development and tests. It creates an ES256 key for each agent on first use.
/// </summary>
public class InMemoryKeyCustodyProvider : IKeyCustodyProvider
{
    private readonly ConcurrentDictionary<string, (SecurityKey Key, string Algorithm)> _keys = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes provider.
    /// </summary>
    public InMemoryKeyCustodyProvider()
    {
    }

    /// <summary>
    /// Initializes provider with preconfigured keys.
    /// </summary>
    public InMemoryKeyCustodyProvider(IReadOnlyDictionary<string, (SecurityKey Key, string Algorithm)> keys)
    {
        if (keys == null)
        {
            throw new ArgumentNullException(nameof(keys));
        }

        foreach (var item in keys)
        {
            _keys[item.Key] = item.Value;
        }
    }

    /// <inheritdoc/>
    public Task<SecurityKey> GetSigningKeyAsync(string agentId, CancellationToken cancellationToken = default)
        => Task.FromResult(GetOrCreate(agentId).Key);

    /// <inheritdoc/>
    public Task<string> GetSigningAlgorithmAsync(string agentId, CancellationToken cancellationToken = default)
        => Task.FromResult(GetOrCreate(agentId).Algorithm);

    /// <inheritdoc/>
    public Task RotateKeyAsync(string agentId, CancellationToken cancellationToken = default)
    {
        RequireAgentId(agentId);
        _keys[agentId] = CreateKey();
        return Task.CompletedTask;
    }

    private (SecurityKey Key, string Algorithm) GetOrCreate(string agentId)
    {
        RequireAgentId(agentId);
        return _keys.GetOrAdd(agentId, _ => CreateKey());
    }

    private static void RequireAgentId(string agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            throw new ArgumentException("Agent id is required.", nameof(agentId));
        }
    }

    private static (SecurityKey Key, string Algorithm) CreateKey()
    {
        var key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        key.KeyId = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
        return (key, SecurityAlgorithms.EcdsaSha256);
    }
}
