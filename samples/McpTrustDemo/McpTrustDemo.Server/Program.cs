using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using SdJwt.Net.AgentTrust.A2A;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Mcp;
using SdJwt.Net.AgentTrust.OpenTelemetry;
using SdJwt.Net.AgentTrust.Policy;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// -------------------------------------------------------------------
// Shared signing key, for the demo only. Every party that holds it can sign as any
// agent. In production, give each agent its own ES256 key and resolve the public
// keys with an IJwksKeyResolver.
// -------------------------------------------------------------------
var sharedKeyBytes = Encoding.UTF8.GetBytes(
    builder.Configuration["AgentTrust:SigningKey"] ?? "McpTrustDemoSigningKey-32Bytes!!");
var signingKey = new SymmetricSecurityKey(sharedKeyBytes);

// -------------------------------------------------------------------
// Policy engine: define what agents can do with each tool
// -------------------------------------------------------------------
var policyRules = new PolicyBuilder()
    // Data Analyst can query and summarize, but not modify
    .Allow("agent://data-analyst", "sql_query", "Read", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(120));
        c.Limits(new CapabilityLimits { MaxResults = 1000 });
    })
    .Allow("agent://data-analyst", "file_browser", "Read")
    // Customer Support can read customer data and send emails
    .Allow("agent://customer-support", "customer_lookup", "Read")
    .Allow("agent://customer-support", "email_sender", "Send", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(30));
        c.Limits(new CapabilityLimits { MaxInvocations = 5 });
    })
    // Code Assistant can read files and execute code in sandbox
    .Allow("agent://code-assistant", "file_browser", "Read")
    .Allow("agent://code-assistant", "code_executor", "Execute", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(60));
        c.Limits(new CapabilityLimits { MaxPayloadBytes = 10240 });
    })
    // Data Analyst can read with authority the orchestrator delegated to it
    .AllowDelegation("agent://orchestrator", "agent://data-analyst", 1, c => c.AllowAction("Read"))
    // Enterprise LLM assistant: read-only access to safe tools
    .Allow("agent://enterprise-assistant", "sql_query", "Read")
    .Allow("agent://enterprise-assistant", "customer_lookup", "Read")
    .Allow("agent://enterprise-assistant", "file_browser", "Read")
    // Global deny: no agent can delete anything
    .Deny("*", "*", "Delete")
    // Global deny: no agent can access secrets
    .Deny("*", "secrets_vault", "*")
    .Build();

var policyEngine = new DefaultPolicyEngine(policyRules);

// -------------------------------------------------------------------
// Register Agent Trust services
// -------------------------------------------------------------------
builder.Services.AddSingleton<IPolicyEngine>(policyEngine);
builder.Services.AddSingleton<IReceiptWriter>(new TelemetryReceiptWriter(new LoggingReceiptWriter()));

builder.Services.AddMcpServerTrust(options =>
{
    options.Audience = "https://mcp-tools.enterprise.local";
    options.TrustedIssuers = new Dictionary<string, SecurityKey>
    {
        ["agent://data-analyst"] = signingKey,
        ["agent://customer-support"] = signingKey,
        ["agent://code-assistant"] = signingKey,
        ["agent://orchestrator"] = signingKey,
        ["agent://enterprise-assistant"] = signingKey
    };
    // The default list has only asymmetric algorithms.
    options.AllowedAlgorithms = [SecurityAlgorithms.HmacSha256];
    options.RequireRequestBinding = true;
    options.ToolActionMapping = new Dictionary<string, string>
    {
        ["sql_query"] = "Read",
        ["file_browser"] = "Read",
        ["customer_lookup"] = "Read",
        ["email_sender"] = "Send",
        ["code_executor"] = "Execute",
        ["secrets_vault"] = "Read"
    };
});
builder.Services.AddAgentTrustA2A(maxDelegationDepth: 1);
builder.Services.AddSingleton<PolicyEnforcedVerifier>();

// -------------------------------------------------------------------
// OpenTelemetry observability
// -------------------------------------------------------------------
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddAgentTrustInstrumentation()
        .AddConsoleExporter())
    .WithMetrics(metrics => metrics
        .AddAgentTrustInstrumentation()
        .AddConsoleExporter());

var app = builder.Build();

// -------------------------------------------------------------------
// Middleware pipeline
// Each tool endpoint calls McpServerTrustGuard. Do not add the ASP.NET Core
// middleware as well: a token is accepted once, so the second check would fail.
// -------------------------------------------------------------------

// -------------------------------------------------------------------
// Health check (excluded from trust verification)
// -------------------------------------------------------------------
app.MapGet("/health", () => Results.Ok(new { status = "healthy", timestamp = DateTimeOffset.UtcNow }));

// -------------------------------------------------------------------
// Tool manifest endpoint (excluded from trust verification)
// -------------------------------------------------------------------
app.MapGet("/tools/manifest", () => Results.Ok(new McpToolTrustManifest[]
{
    new()
    {
        Name = "sql_query",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Read" },
        RequiresCapabilityToken = true,
        MaxTokenLifetime = TimeSpan.FromSeconds(120)
    },
    new()
    {
        Name = "file_browser",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Read" },
        RequiresCapabilityToken = true,
        MaxTokenLifetime = TimeSpan.FromSeconds(60)
    },
    new()
    {
        Name = "customer_lookup",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Read" },
        RequiresCapabilityToken = true
    },
    new()
    {
        Name = "email_sender",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Send" },
        RequiresCapabilityToken = true,
        MaxTokenLifetime = TimeSpan.FromSeconds(30)
    },
    new()
    {
        Name = "code_executor",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Execute" },
        RequiresCapabilityToken = true,
        MaxTokenLifetime = TimeSpan.FromSeconds(60)
    },
    new()
    {
        Name = "secrets_vault",
        Audience = "https://mcp-tools.enterprise.local",
        Actions = new[] { "Read" },
        RequiresCapabilityToken = true
    }
}));

// -------------------------------------------------------------------
// MCP Tool Endpoints (protected by capability tokens)
// -------------------------------------------------------------------
app.MapPost("/tools/sql_query", async (
    HttpContext context,
    McpServerTrustGuard guard,
    McpServerTrustOptions options,
    PolicyEnforcedVerifier verifier,
    DelegationChainValidator chainValidator) =>
{
    // Without a region the tool reads all customers, so that is the resource the token must cover.
    var arguments = await ReadArgumentsAsync(context);
    var region = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("region", out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    var resource = $"customers/{region ?? "*"}";

    // A delegated token comes with the tokens it was delegated from.
    var parents = context.Request.Headers["X-Agent-Trust-Parents"].ToString();
    var result = parents.Length == 0
        ? await VerifyAsync(context, guard, "sql_query", arguments, resource)
        : await VerifyDelegatedAsync(
            context, options, verifier, chainValidator, parents, "sql_query", "Read", arguments, resource);
    if (!result.IsValid)
    {
        return Reject(result);
    }

    // Simulated SQL query execution
    var rows = new[]
    {
        new { id = 1, name = "Alice Johnson", email = "alice@example.com", department = "Engineering", region = "emea" },
        new { id = 2, name = "Bob Smith", email = "bob@example.com", department = "Sales", region = "apac" },
        new { id = 3, name = "Carol Williams", email = "carol@example.com", department = "Marketing", region = "amer" }
    }.Where(row => region == null || row.region == region).ToArray();
    return Results.Ok(new
    {
        tool = "sql_query",
        action = result.Capability?.Action,
        result = rows,
        metadata = new
        {
            rowsReturned = rows.Length,
            executionTimeMs = 42,
            correlationId = result.Context?.CorrelationId
        }
    });
});

app.MapPost("/tools/file_browser", async (HttpContext context, McpServerTrustGuard guard) =>
{
    var result = await VerifyAsync(context, guard, "file_browser");
    if (!result.IsValid)
    {
        return Reject(result);
    }

    return Results.Ok(new
    {
        tool = "file_browser",
        action = result.Capability?.Action,
        files = new[]
        {
            new { path = "/reports/q4-summary.csv", size = 24576, modified = "2026-04-28T10:30:00Z" },
            new { path = "/reports/annual-review.pdf", size = 1048576, modified = "2026-04-15T14:00:00Z" },
            new { path = "/data/customers.json", size = 51200, modified = "2026-04-30T08:00:00Z" }
        },
        correlationId = result.Context?.CorrelationId
    });
});

app.MapPost("/tools/customer_lookup", async (HttpContext context, McpServerTrustGuard guard) =>
{
    var result = await VerifyAsync(context, guard, "customer_lookup");
    if (!result.IsValid)
    {
        return Reject(result);
    }

    return Results.Ok(new
    {
        tool = "customer_lookup",
        customer = new
        {
            id = "cust-9281",
            name = "Acme Corporation",
            tier = "Enterprise",
            lastContact = "2026-04-25T09:15:00Z",
            openTickets = 2
        },
        correlationId = result.Context?.CorrelationId
    });
});

app.MapPost("/tools/email_sender", async (HttpContext context, McpServerTrustGuard guard) =>
{
    var result = await VerifyAsync(context, guard, "email_sender");
    if (!result.IsValid)
    {
        return Reject(result);
    }

    return Results.Ok(new
    {
        tool = "email_sender",
        status = "sent",
        messageId = Guid.NewGuid().ToString("N"),
        correlationId = result.Context?.CorrelationId
    });
});

app.MapPost("/tools/code_executor", async (HttpContext context, McpServerTrustGuard guard) =>
{
    var result = await VerifyAsync(context, guard, "code_executor");
    if (!result.IsValid)
    {
        return Reject(result);
    }

    return Results.Ok(new
    {
        tool = "code_executor",
        action = result.Capability?.Action,
        output = "Hello, World!\nExecution completed in 120ms.",
        exitCode = 0,
        correlationId = result.Context?.CorrelationId
    });
});

app.MapPost("/tools/secrets_vault", async (HttpContext context, McpServerTrustGuard guard) =>
{
    var result = await VerifyAsync(context, guard, "secrets_vault");
    if (!result.IsValid)
    {
        return Reject(result);
    }

    // This should never be reached because policy denies all agents
    return Results.Ok(new { tool = "secrets_vault", secret = "SHOULD_NOT_BE_VISIBLE" });
});

app.Run();

static string ReadToken(HttpContext context)
{
    // MCP uses the Authorization header for the OAuth access token, so the capability token has its own.
    return context.Request.Headers["X-Agent-Trust-Token"].ToString().Trim();
}

static async Task<JsonElement> ReadArgumentsAsync(HttpContext context)
    => await context.Request.ReadFromJsonAsync<JsonElement>(context.RequestAborted);

static async Task<CapabilityVerificationResult> VerifyAsync(
    HttpContext context, McpServerTrustGuard guard, string tool, JsonElement? arguments = null, string? resource = null)
    => await guard.VerifyToolCallAsync(
        new McpToolCallRequest
        {
            ToolName = tool,
            Token = ReadToken(context),
            Arguments = arguments ?? await ReadArgumentsAsync(context),
            Resource = resource
        },
        context.RequestAborted);

static async Task<CapabilityVerificationResult> VerifyDelegatedAsync(
    HttpContext context,
    McpServerTrustOptions options,
    PolicyEnforcedVerifier verifier,
    DelegationChainValidator chainValidator,
    string parents,
    string tool,
    string action,
    JsonElement arguments,
    string resource)
{
    string[] chain = [.. parents.Split(',', StringSplitOptions.TrimEntries), ReadToken(context)];
    var expected = options.CreateContext() with
    {
        ExpectedToolId = tool,
        ExpectedAction = action,
        ExpectedResource = resource,
        McpCall = new McpCallBinding
        {
            ToolName = tool,
            ArgumentsHash = RequestBinding.ComputeArgumentsHash(arguments)
        }
    };
    return await verifier.VerifyAsync(
        async (enforced, ct) => (await chainValidator.ValidateChainAsync(chain, enforced, ct)).Verification!,
        expected,
        cancellationToken: context.RequestAborted);
}

static IResult Reject(CapabilityVerificationResult result)
    => Results.Json(new { error = result.Error, code = result.ErrorCode }, statusCode: result.FailureKind switch
    {
        CapabilityFailureKind.InsufficientScope => StatusCodes.Status403Forbidden,
        CapabilityFailureKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        CapabilityFailureKind.Configuration => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status401Unauthorized
    });
