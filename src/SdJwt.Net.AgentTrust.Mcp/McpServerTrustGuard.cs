using Microsoft.Extensions.Logging;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// Server-side guard that verifies capability tokens on inbound MCP tool calls.
/// </summary>
public class McpServerTrustGuard
{
    private readonly PolicyEnforcedVerifier _verifier;
    private readonly McpServerTrustOptions _options;

    /// <summary>
    /// Initializes a new MCP server trust guard.
    /// </summary>
    /// <param name="verifier">Capability token verifier.</param>
    /// <param name="policyEngine">Policy engine for post-verification evaluation.</param>
    /// <param name="options">Server trust options.</param>
    /// <param name="receiptWriter">Audit receipt writer.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="keyResolver">Optional key resolver, used when the options have none.</param>
    /// <exception cref="ArgumentException">The options are not usable.</exception>
    public McpServerTrustGuard(
        CapabilityTokenVerifier verifier,
        IPolicyEngine policyEngine,
        McpServerTrustOptions options,
        IReceiptWriter? receiptWriter = null,
        ILogger<PolicyEnforcedVerifier>? logger = null,
        IJwksKeyResolver? keyResolver = null)
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        _verifier = new PolicyEnforcedVerifier(verifier, policyEngine, receiptWriter ?? new LoggingReceiptWriter(), logger);
        _options = options with
        {
            KeyResolver = options.KeyResolver ?? keyResolver
        };

        var errors = _options.GetConfigurationErrors();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(options));
        }
    }

    /// <summary>
    /// Verifies a capability token for an inbound MCP tool call whose arguments are not checked. Tokens that
    /// are bound to arguments, limited to a resource or payload size, or need a proof are rejected.
    /// </summary>
    /// <param name="toolName">The tool being called.</param>
    /// <param name="token">The capability token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification result.</returns>
    public Task<CapabilityVerificationResult> VerifyToolCallAsync(
        string toolName,
        string token,
        CancellationToken cancellationToken = default)
        => VerifyAsync(
            new McpToolCallRequest { ToolName = toolName, Token = token }, new McpCallBinding { ToolName = toolName }, cancellationToken);

    /// <summary>
    /// Verifies a capability token against the inbound MCP tool call it came with.
    /// </summary>
    /// <param name="request">The received call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification result. Run the tool only when it is valid, and apply its limits.</returns>
    public Task<CapabilityVerificationResult> VerifyToolCallAsync(
        McpToolCallRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        string canonical;
        try
        {
            canonical = JsonCanonicalizer.Canonicalize(RequestBinding.ToArguments(request.Arguments));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or NotSupportedException)
        {
            return RejectAsync(request, "The tool arguments are not valid JSON.", "invalid_arguments", cancellationToken);
        }

        var bytes = Encoding.UTF8.GetBytes(canonical);
        return VerifyAsync(
            request,
            new McpCallBinding
            {
                ToolName = request.ToolName,
                ArgumentsHash = RequestBinding.ComputeHash(bytes),
                PayloadBytes = bytes.Length,
                SchemaHash = request.SchemaHash
            },
            cancellationToken);
    }

    private Task<CapabilityVerificationResult> VerifyAsync(
        McpToolCallRequest request,
        McpCallBinding call,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ToolName))
        {
            return RejectAsync(request, "Tool name is required.", "invalid_tool", cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return RejectAsync(request, "Token is required.", "missing_token", cancellationToken);
        }

        var action = request.Action;
        if (string.IsNullOrWhiteSpace(action))
        {
            _options.ToolActionMapping.TryGetValue(request.ToolName, out action);
        }

        return _verifier.VerifyAsync(
            request.Token,
            _options.CreateContext() with
            {
                ExpectedToolId = request.ToolName,
                ExpectedAction = action,
                ExpectedResource = request.Resource,
                Authorize = (verified, _) => Task.FromResult(
                    string.IsNullOrWhiteSpace(request.Resource) && !ResourceScope.Covers(verified.Capability!.Resource, "*")
                        ? CapabilityVerificationResult.Failure(
                            "The token is limited to a resource, but the call names none.",
                            "resource_unknown",
                            CapabilityFailureKind.InsufficientScope)
                        : verified),
                McpCall = call,
                ActualRequest = request.HttpRequest,
                ProofMaterial = request.Proof
            },
            policyRequest => _options.ConfigurePolicyRequest?.Invoke(request, policyRequest),
            cancellationToken);
    }

    // Goes through the shared verifier so that the rejection is recorded.
    private Task<CapabilityVerificationResult> RejectAsync(
        McpToolCallRequest request,
        string error,
        string code,
        CancellationToken cancellationToken)
        => _verifier.VerifyAsync(
            (_, _) => Task.FromResult(CapabilityVerificationResult.Failure(error, code)),
            _options.CreateContext() with
            {
                ExpectedToolId = request.ToolName
            },
            configureRequest: null,
            cancellationToken);
}
