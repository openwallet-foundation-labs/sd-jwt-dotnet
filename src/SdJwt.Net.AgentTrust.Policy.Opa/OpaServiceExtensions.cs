using Microsoft.Extensions.DependencyInjection;

namespace SdJwt.Net.AgentTrust.Policy.Opa;

/// <summary>
/// DI extensions for registering OPA policy engine.
/// </summary>
public static class OpaServiceExtensions
{
    /// <summary>
    /// Registers the OPA HTTP policy engine as the <see cref="IPolicyEngine"/> implementation.
    /// Configure the HTTP client named <see cref="OpaHttpPolicyEngine.HttpClientName"/> to add credentials.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configuration action for <see cref="OpaOptions"/>.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddAgentTrustOpaPolicy(
        this IServiceCollection services,
        Action<OpaOptions> configure)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configure == null)
        {
            throw new ArgumentNullException(nameof(configure));
        }

        services.AddOptions<OpaOptions>()
            .Configure(configure)
            .Validate(
                o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps ||
                        (uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || o.AllowInsecureHttp))) &&
                    o.PolicyPath?.StartsWith('/') == true &&
                    o.Timeout > TimeSpan.Zero,
                "BaseUrl must be an absolute HTTPS URL, or HTTP on loopback or with AllowInsecureHttp. PolicyPath must start with '/', and Timeout must be positive.")
            .ValidateOnStart();
        services.AddHttpClient(OpaHttpPolicyEngine.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IPolicyEngine, OpaHttpPolicyEngine>();

        return services;
    }
}
