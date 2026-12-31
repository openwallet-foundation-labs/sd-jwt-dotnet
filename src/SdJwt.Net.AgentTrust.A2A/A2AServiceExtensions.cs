using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Extension methods for registering A2A agent trust services.
/// </summary>
public static class A2AServiceExtensions
{
    /// <summary>
    /// Registers A2A delegation issuer and chain validator services. The host registers
    /// <see cref="CapabilityTokenVerifier"/>, and <see cref="CapabilityTokenIssuer"/> and
    /// <see cref="IPolicyEngine"/> when it delegates.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="maxDelegationDepth">Maximum delegation chain depth (default 3).</param>
    /// <param name="trustedRoots">Issuers that may start a chain. Null permits every trusted issuer.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddAgentTrustA2A(
        this IServiceCollection services,
        int maxDelegationDepth = 3,
        IReadOnlyCollection<string>? trustedRoots = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new DelegationChainValidator(
            sp.GetRequiredService<CapabilityTokenVerifier>(),
            maxDelegationDepth,
            sp.GetService<ILogger<DelegationChainValidator>>(),
            trustedRoots));
        services.TryAddSingleton(sp => new A2ADelegationIssuer(
            sp.GetRequiredService<CapabilityTokenIssuer>(),
            sp.GetRequiredService<IPolicyEngine>(),
            sp.GetRequiredService<DelegationChainValidator>(),
            sp.GetService<IReceiptWriter>(),
            sp.GetService<ILogger<A2ADelegationIssuer>>()));
        return services;
    }
}
