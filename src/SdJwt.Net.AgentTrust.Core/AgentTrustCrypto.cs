using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Text;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Shared hashing, comparison and algorithm rules for Agent Trust validation.
/// </summary>
internal static class AgentTrustCrypto
{
    /// <summary>
    /// Digital signature algorithms accepted when the caller does not supply a list.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> DefaultAlgorithms =
    [
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512
    ];

    /// <summary>
    /// Asymmetric algorithms accepted for proofs signed by the holder.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ProofAlgorithms =
    [
        .. DefaultAlgorithms,
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512
    ];

    internal static bool IsSymmetric(string algorithm)
        => algorithm.StartsWith("HS", StringComparison.Ordinal);

    internal static string Sha256Base64Url(byte[] value)
    {
#pragma warning disable CA1850 // SHA256.HashData is not available on netstandard2.1.
        using var sha256 = SHA256.Create();
#pragma warning restore CA1850
        return Base64UrlEncoder.Encode(sha256.ComputeHash(value));
    }

    internal static bool FixedTimeEquals(string? left, string? right)
    {
        if (left == null || right == null)
        {
            return false;
        }

        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
            CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    /// <summary>
    /// Returns true when the value has the form of a base64url-encoded SHA-256 hash.
    /// </summary>
    internal static bool IsSha256Base64Url(string value)
        => value.Length == 43 && value.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    /// <summary>
    /// Returns true when the key holds private or symmetric key material.
    /// </summary>
    internal static bool HasSecretMaterial(JsonWebKey key)
        => key.HasPrivateKey || !string.IsNullOrEmpty(key.D) || !string.IsNullOrEmpty(key.K);

    /// <summary>
    /// Returns only the public members of an EC or RSA key.
    /// </summary>
    internal static Dictionary<string, string> ToPublicJwk(JsonWebKey key)
    {
        var jwk = new Dictionary<string, string> { ["kty"] = key.Kty };
        foreach (var (name, value) in new[] { ("crv", key.Crv), ("x", key.X), ("y", key.Y), ("n", key.N), ("e", key.E) })
        {
            if (!string.IsNullOrEmpty(value))
            {
                jwk[name] = value;
            }
        }

        return jwk;
    }
}
