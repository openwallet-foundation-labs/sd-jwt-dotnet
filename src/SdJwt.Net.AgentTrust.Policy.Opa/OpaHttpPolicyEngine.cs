using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SdJwt.Net.AgentTrust.Core;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SdJwt.Net.AgentTrust.Policy.Opa;

/// <summary>
/// Policy engine that delegates evaluation to an Open Policy Agent (OPA) server via HTTP. Only an explicit
/// permit from OPA permits the request. An error, an undefined result, or an answer that cannot be read
/// completely denies it.
/// </summary>
public class OpaHttpPolicyEngine : IPolicyEngine
{
    /// <summary>
    /// Name of the HTTP client this engine requests from the factory.
    /// </summary>
    public const string HttpClientName = "AgentTrustOpa";

    private const int MaxResponseBytes = 1024 * 1024;

    // The adapters report this code as a temporary failure (HTTP 503), not as a refusal.
    private const string EngineErrorCode = "policy_engine_error";

    private static readonly JsonSerializerOptions RequestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // A misspelled constraint must not be dropped, because the permit would then be wider than intended.
    private static readonly JsonSerializerOptions StrictOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static readonly string[] KnownMembers =
        ["allow", "denialReason", "denialCode", "constraints", "obligations", "policyId", "policyVersion"];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly OpaOptions _options;
    private readonly ILogger<OpaHttpPolicyEngine> _logger;

    /// <summary>
    /// Initializes a new OPA policy engine.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="options">OPA configuration options.</param>
    /// <param name="logger">Optional logger.</param>
    public OpaHttpPolicyEngine(
        IHttpClientFactory httpClientFactory,
        IOptions<OpaOptions> options,
        ILogger<OpaHttpPolicyEngine>? logger = null)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<OpaHttpPolicyEngine>.Instance;
    }

    /// <inheritdoc/>
    public async Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            using var client = _httpClientFactory.CreateClient(HttpClientName);
            client.Timeout = _options.Timeout;
            client.MaxResponseContentBufferSize = MaxResponseBytes;

            using var response = await client.PostAsJsonAsync(
                $"{_options.BaseUrl.TrimEnd('/')}{_options.PolicyPath}",
                new
                {
                    Input = CreateInput(request)
                },
                RequestOptions,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            return ReadDecision(document.RootElement);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "OPA could not evaluate the policy for tool {Tool}, action {Action}.", request.Tool, request.Action);
            return PolicyDecision.Deny("The policy could not be evaluated.", EngineErrorCode);
        }
    }

    private static object CreateInput(PolicyRequest request) => new
    {
        request.AgentId,
        request.UserId,
        TenantId = request.TenantId ?? request.Context?.TenantId,
        request.Tool,
        request.ToolId,
        request.Action,
        request.Resource,
        request.DataClassification,
        request.Context?.CorrelationId,
        request.Context?.WorkflowId,
        request.Context?.StepId,
        DelegatedBy = request.DelegationChain?.DelegatedBy,
        RootIssuer = request.DelegationChain?.RootIssuer,
        DelegationDepth = request.DelegationChain?.Depth,
        DelegationMaxDepth = request.DelegationChain?.MaxDepth,
        request.RequestBinding,
        request.Approval,
        Attributes = request.Attributes is { Count: > 0 } ? request.Attributes : null
    };

    private static PolicyDecision ReadDecision(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var result))
        {
            // OPA answers 200 without a result when the rule is undefined or the path is wrong.
            return PolicyDecision.Deny("The OPA policy has no decision for this request.", "opa_undefined");
        }

        PolicyDecision decision;
        if (result.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            decision = result.GetBoolean() ? PolicyDecision.Permit() : Denied(null, null);
        }
        else if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("allow", out var allow) &&
            allow.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            if (allow.GetBoolean() && result.EnumerateObject().FirstOrDefault(m => !KnownMembers.Contains(m.Name)) is
                {
                    Value.ValueKind: not JsonValueKind.Undefined
                } unknown)
            {
                throw new JsonException($"The OPA permit has an unknown member '{unknown.Name}'.");
            }

            decision = allow.GetBoolean()
                ? PolicyDecision.Permit(ReadMember<PolicyConstraints>(result, "constraints"))
                : Denied(ReadMember<string>(result, "denialReason"), ReadMember<string>(result, "denialCode"));
            decision.Obligations = ReadMember<PolicyObligation[]>(result, "obligations") ?? [];
            decision.PolicyId = ReadMember<string>(result, "policyId");
            decision.PolicyVersion = ReadMember<string>(result, "policyVersion");
        }
        else
        {
            throw new JsonException("The OPA result is neither a boolean nor an object with a boolean 'allow' member.");
        }

        // Present only when OPA decision logging is on.
        decision.DecisionId = ReadMember<string>(root, "decision_id");
        return decision;
    }

    private static PolicyDecision Denied(string? reason, string? code)
        => PolicyDecision.Deny(reason ?? "Policy denied by OPA.", code ?? "opa_denied");

    private static T? ReadMember<T>(JsonElement element, string name)
        where T : class
        => element.TryGetProperty(name, out var member) ? member.Deserialize<T>(StrictOptions) : null;
}
