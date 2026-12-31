using System.Security.Cryptography.X509Certificates;

namespace SdJwt.Net.Internal;

/// <summary>
/// Builds certificate chains that must end in a configured root.
/// </summary>
internal static class CertificateChains
{
    /// <summary>
    /// Builds the chain of a certificate and checks that it is trusted.
    /// </summary>
    /// <param name="chain">The chain, with its policy and any intermediate certificates already set.</param>
    /// <param name="certificate">The certificate to check.</param>
    /// <param name="trustedRoots">The only roots to trust. When empty, the operating system decides.</param>
    /// <returns><see langword="true"/> if the chain is valid and trusted.</returns>
    public static bool Build(X509Chain chain, X509Certificate2 certificate, X509Certificate2Collection trustedRoots)
    {
        if (trustedRoots.Count == 0)
        {
            return chain.Build(certificate);
        }

#if NETSTANDARD2_1
        // CustomTrustStore is not available, so the operating system's trust decision is replaced by a comparison
        // of the chain's root with the trusted roots. Every other problem in the chain is still an error.
        chain.ChainPolicy.ExtraStore.AddRange(trustedRoots);
        if (!chain.Build(certificate) &&
            (chain.ChainStatus.Length == 0 ||
             chain.ChainStatus.Any(status => status.Status != X509ChainStatusFlags.UntrustedRoot)))
        {
            return false;
        }

        if (chain.ChainElements.Count == 0)
        {
            return false;
        }

        var root = chain.ChainElements[chain.ChainElements.Count - 1].Certificate.RawData;
        return trustedRoots.Cast<X509Certificate2>().Any(trusted => trusted.RawData.AsSpan().SequenceEqual(root));
#else
        chain.ChainPolicy.CustomTrustStore.AddRange(trustedRoots);
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        return chain.Build(certificate);
#endif
    }
}
