using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// Extension methods for registering MCP trust services. Services the host registered are kept. Without an
/// <see cref="IPolicyEngine"/> of its own, the host gets one that denies every call.
/// </summary>
public static class McpServiceExtensions
{
    /// <summary>
    /// Registers MCP client trust interceptor services. The host registers the <see cref="CapabilityTokenIssuer"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configureOptions">Options configuration delegate.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddMcpClientTrust(
        this IServiceCollection services,
        Action<McpClientTrustOptions> configureOptions)
    {
        AddShared(services, configureOptions, new McpClientTrustOptions());
        services.TryAddSingleton<McpClientTrustInterceptor>();
        return services;
    }

    /// <summary>
    /// Registers MCP server trust guard services. Resolving the guard fails when the options are not usable.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configureOptions">Options configuration delegate.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddMcpServerTrust(
        this IServiceCollection services,
        Action<McpServerTrustOptions> configureOptions)
    {
        AddShared(services, configureOptions, new McpServerTrustOptions());
        services.TryAddSingleton<CapabilityTokenVerifier>();
        services.TryAddSingleton<McpServerTrustGuard>();
        return services;
    }

    private static void AddShared<TOptions>(IServiceCollection services, Action<TOptions> configure, TOptions options)
        where TOptions : class
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configure == null)
        {
            throw new ArgumentNullException(nameof(configure));
        }

        if (services.Any(s => s.ServiceType == typeof(TOptions)))
        {
            throw new InvalidOperationException($"{typeof(TOptions).Name} is already registered. Configure it in one call.");
        }

        configure(options);
        services.AddSingleton(options);
        services.TryAddSingleton<INonceStore, MemoryNonceStore>();
        services.TryAddSingleton<IReceiptWriter, LoggingReceiptWriter>();
        services.TryAddSingleton<IPolicyEngine>(_ => new DefaultPolicyEngine([]));
    }
}
