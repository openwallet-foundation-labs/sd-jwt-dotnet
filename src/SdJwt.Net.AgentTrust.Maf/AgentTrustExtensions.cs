using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Maf;

/// <summary>
/// Extensions for MAF integration.
/// </summary>
public static class AgentTrustExtensions
{
    /// <summary>
    /// Adds the agent trust middleware to the pipeline.
    /// The middleware evaluates policy and mints capability tokens for each function call.
    /// </summary>
    /// <param name="builder">The agent builder.</param>
    /// <param name="issuer">The capability token issuer.</param>
    /// <param name="policyEngine">The policy engine.</param>
    /// <param name="receiptWriter">The receipt writer.</param>
    /// <param name="configure">A delegate to configure middleware options.</param>
    /// <returns>The builder for chaining.</returns>
    public static IAgentBuilder UseAgentTrust(
        this IAgentBuilder builder,
        CapabilityTokenIssuer issuer,
        IPolicyEngine policyEngine,
        IReceiptWriter receiptWriter,
        Action<AgentTrustMiddlewareOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(policyEngine);
        ArgumentNullException.ThrowIfNull(receiptWriter);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AgentTrustMiddlewareOptions();
        configure(options);

        var middleware = new AgentTrustMiddleware(issuer, policyEngine, receiptWriter, options);

        return builder.Use(middleware.InvokeAsync);
    }

    /// <summary>
    /// Adds the agent trust middleware to the pipeline using services resolved from the provided service provider.
    /// </summary>
    /// <param name="builder">The agent builder.</param>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="configure">A delegate to configure middleware options.</param>
    /// <returns>The builder for chaining.</returns>
    public static IAgentBuilder UseAgentTrust(
        this IAgentBuilder builder,
        IServiceProvider services,
        Action<AgentTrustMiddlewareOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var issuer = services.GetRequiredService<CapabilityTokenIssuer>();
        var policyEngine = services.GetRequiredService<IPolicyEngine>();
        var receiptWriter = services.GetRequiredService<IReceiptWriter>();

        return builder.UseAgentTrust(issuer, policyEngine, receiptWriter, configure);
    }

    /// <summary>
    /// Registers core agent trust services into an <see cref="IServiceCollection"/>.
    /// A type set in <paramref name="configure"/> replaces an earlier registration. Services the host
    /// registered are kept otherwise. The host also registers the <see cref="CapabilityTokenIssuer"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">A delegate to configure service registration options.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddAgentTrust(
        this IServiceCollection services,
        Action<AgentTrustServiceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AgentTrustServiceOptions();
        configure(options);

        ReplaceIfSet(services, typeof(INonceStore), options.NonceStoreType);
        ReplaceIfSet(services, typeof(IReceiptWriter), options.ReceiptWriterType);
        ReplaceIfSet(services, typeof(IPolicyEngine), options.PolicyEngineType);
        services.TryAddSingleton<INonceStore, MemoryNonceStore>();
        services.TryAddSingleton<IReceiptWriter, LoggingReceiptWriter>();
        services.TryAddSingleton<IPolicyEngine>(_ => new DefaultPolicyEngine([]));

        return services;
    }

    private static void ReplaceIfSet(IServiceCollection services, Type service, Type? implementation)
    {
        if (implementation != null)
        {
            services.RemoveAll(service);
            services.AddSingleton(service, implementation);
        }
    }
}
