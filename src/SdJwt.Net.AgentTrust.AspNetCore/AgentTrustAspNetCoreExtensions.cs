using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// Service and pipeline extensions for agent trust middleware.
/// </summary>
public static class AgentTrustAspNetCoreExtensions
{
    /// <summary>
    /// Adds middleware to request pipeline.
    /// </summary>
    public static IApplicationBuilder UseAgentTrustVerification(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var options = app.ApplicationServices.GetRequiredService<IOptions<AgentTrustVerificationOptions>>().Value;
        if (options.SecurityMode >= AgentTrustSecurityMode.Enterprise &&
            app.ApplicationServices.GetService<INonceStore>() is MemoryNonceStore)
        {
            app.ApplicationServices.GetService<ILoggerFactory>()?
                .CreateLogger(typeof(AgentTrustAspNetCoreExtensions).FullName!)
                .LogWarning(
                    "Used tokens are recorded in the memory of this process. With more than one instance, a token can be used once on each. Register a shared INonceStore.");
        }

        return app.UseMiddleware<AgentTrustVerificationMiddleware>();
    }

    /// <summary>
    /// Adds verification services. Services the host registered are kept. Without an <see cref="IPolicyEngine"/>
    /// of its own, the host gets one that denies every request.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Sets the options. They are validated when the host starts.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddAgentTrustVerification(
        this IServiceCollection services,
        Action<AgentTrustVerificationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<AgentTrustVerificationOptions>()
            .Configure(configure)
            .PostConfigure<IServiceProvider>((options, provider) =>
                options.KeyResolver ??= provider.GetService<IJwksKeyResolver>())
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<AgentTrustVerificationOptions>, OptionsValidator>());
        services.TryAddSingleton<INonceStore, MemoryNonceStore>();
        services.TryAddSingleton<CapabilityTokenVerifier>();
        services.TryAddSingleton<IReceiptWriter, LoggingReceiptWriter>();
        services.TryAddSingleton<IPolicyEngine>(_ => new DefaultPolicyEngine([]));
        return services;
    }

    /// <summary>
    /// Resolves the keys of trusted issuers from their JWKS endpoints.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="issuerJwksEndpoints">JWKS URL by issuer. Only these issuers are trusted.</param>
    /// <param name="options">Optional cache and transport limits.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="InvalidOperationException">A key resolver is already registered.</exception>
    public static IServiceCollection AddAgentTrustJwks(
        this IServiceCollection services,
        IReadOnlyDictionary<string, string> issuerJwksEndpoints,
        HttpJwksKeyResolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(issuerJwksEndpoints);

        if (services.Any(s => s.ServiceType == typeof(IJwksKeyResolver)))
        {
            // Only one resolver is used. The issuers of the other one would be rejected without a visible reason.
            throw new InvalidOperationException("A key resolver is already registered. List all issuers in one call.");
        }

        services.AddHttpClient(HttpJwksKeyResolver.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IJwksKeyResolver>(provider => new HttpJwksKeyResolver(
            issuerJwksEndpoints,
            provider.GetRequiredService<IHttpClientFactory>(),
            options,
            provider.GetService<ILogger<HttpJwksKeyResolver>>()));
        return services;
    }

    /// <summary>
    /// Adds an authorization policy for a required capability. Names are compared exactly. A request that does not
    /// meet it gets status 403, or 401 without a verified capability, and needs no authentication scheme.
    /// </summary>
    /// <remarks>
    /// Call <c>UseAuthorization</c> after <see cref="UseAgentTrustVerification"/>. Without an explicit call,
    /// <c>WebApplication</c> runs authorization first, when there is no verified capability yet.
    /// </remarks>
    public static AuthorizationBuilder AddAgentTrustPolicy(
        this AuthorizationBuilder builder,
        string policyName,
        string tool,
        string action)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPolicy(policyName, policy => policy.AddRequirements(new CapabilityRequirement(new(tool, action))));

        // The default handler answers a failure through an authentication scheme, which the host may not have.
        // A handler the host registered itself is kept.
        var current = builder.Services.LastOrDefault(s => s.ServiceType == typeof(IAuthorizationMiddlewareResultHandler));
        if (current == null || current.ImplementationType == typeof(AuthorizationMiddlewareResultHandler))
        {
            builder.Services.Replace(
                ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, CapabilityResultHandler>());
        }

        return builder;
    }

    private sealed class CapabilityRequirement(RequireCapabilityAttribute required)
        : AuthorizationHandler<CapabilityRequirement>, IAuthorizationRequirement
    {
        internal bool IsMetBy(HttpContext? context) => required.IsMetBy(context?.GetVerifiedCapability());

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, CapabilityRequirement requirement)
        {
            if (requirement.IsMetBy(context.Resource as HttpContext))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class CapabilityResultHandler : IAuthorizationMiddlewareResultHandler
    {
        private readonly AuthorizationMiddlewareResultHandler _default = new();

        public Task HandleAsync(
            RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Succeeded ||
                policy.Requirements.OfType<CapabilityRequirement>().All(r => r.IsMetBy(context)))
            {
                return _default.HandleAsync(next, context, policy, authorizeResult);
            }

            context.Response.StatusCode = context.GetVerifiedCapability() == null
                ? StatusCodes.Status401Unauthorized
                : StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }

    private sealed class OptionsValidator : IValidateOptions<AgentTrustVerificationOptions>
    {
        public ValidateOptionsResult Validate(string? name, AgentTrustVerificationOptions options)
        {
            var errors = options.GetConfigurationErrors().ToList();
            if (string.IsNullOrWhiteSpace(options.TokenHeaderName) || string.IsNullOrWhiteSpace(options.DpopHeaderName))
            {
                errors.Add("TokenHeaderName and DpopHeaderName are required.");
            }

            if (options.MaxVerifiedBodyBytes < 0)
            {
                errors.Add("MaxVerifiedBodyBytes must not be negative.");
            }

            if (!string.IsNullOrEmpty(options.PublicOrigin) &&
                (!Uri.TryCreate(options.PublicOrigin, UriKind.Absolute, out var origin) ||
                (origin.Scheme != Uri.UriSchemeHttps && origin.Scheme != Uri.UriSchemeHttp) ||
                origin.PathAndQuery != "/"))
            {
                errors.Add("PublicOrigin must be a scheme and host without a path.");
            }

            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
