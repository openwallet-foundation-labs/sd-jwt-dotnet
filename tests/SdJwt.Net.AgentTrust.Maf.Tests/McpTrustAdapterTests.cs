using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Maf;
using SdJwt.Net.AgentTrust.Policy;
using System.Security.Cryptography;
using Xunit;

namespace SdJwt.Net.AgentTrust.Maf.Tests;

public class McpTrustAdapterTests
{
    private static readonly ECDsaSecurityKey SharedKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    private static CapabilityTokenIssuer CreateIssuer() =>
        new(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());

    [Fact]
    public async Task MintForToolCallAsync_WithPermittedPolicy_ShouldReturnToken()
    {
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("agent://alpha", "Weather", "Read").Build());
        var adapter = new McpTrustAdapter(
            CreateIssuer(),
            policy,
            "agent://alpha",
            new Dictionary<string, string> { ["Weather"] = "tool://weather" },
            new Dictionary<string, string> { ["Weather"] = "Read" });

        var result = await adapter.MintForToolCallAsync(
            "Weather",
            new CapabilityContext { CorrelationId = "corr-maf" });

        result.Token.Should().NotBeNullOrWhiteSpace();
        result.TokenId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task MintForToolCallAsync_WithDeniedPolicy_ShouldThrow()
    {
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Deny("*", "*", "*").Build());
        var adapter = new McpTrustAdapter(
            CreateIssuer(),
            policy,
            "agent://alpha",
            new Dictionary<string, string> { ["Weather"] = "tool://weather" },
            new Dictionary<string, string> { ["Weather"] = "Read" });

        var act = async () => await adapter.MintForToolCallAsync(
            "Weather",
            new CapabilityContext { CorrelationId = "corr-denied" });

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task MintForToolCallAsync_WithUnmappedTool_ShouldThrow()
    {
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build());
        var adapter = new McpTrustAdapter(
            CreateIssuer(),
            policy,
            "agent://alpha",
            new Dictionary<string, string>(),
            new Dictionary<string, string>());

        var act = async () => await adapter.MintForToolCallAsync(
            "UnknownTool",
            new CapabilityContext());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*audience*");
    }

    [Fact]
    public async Task MintForToolCallAsync_TokenShouldHaveExpectedTool()
    {
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("agent://alpha", "Weather", "*").Build());
        var adapter = new McpTrustAdapter(
            CreateIssuer(),
            policy,
            "agent://alpha",
            new Dictionary<string, string> { ["Weather"] = "tool://weather" },
            new Dictionary<string, string> { ["Weather"] = "Read" });

        var result = await adapter.MintForToolCallAsync(
            "Weather",
            new CapabilityContext { CorrelationId = "check-tool" });

        result.Token.Should().NotBeNullOrWhiteSpace();
    }
}

public class AgentTrustMiddlewareTests
{
    private static readonly ECDsaSecurityKey SharedKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    private static AgentTrustMiddleware CreateMiddleware(bool denyAll = false)
    {
        var issuer = new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());
        var policy = denyAll
            ? (IPolicyEngine)new DefaultPolicyEngine(new PolicyBuilder().Deny("*", "*", "*").Build())
            : new DefaultPolicyEngine(new PolicyBuilder().Allow("agent://alpha", "Weather", "*").Build());

        return new AgentTrustMiddleware(
            issuer,
            policy,
            new LoggingReceiptWriter(),
            new AgentTrustMiddlewareOptions
            {
                AgentId = "agent://alpha",
                ToolAudienceMapping = new Dictionary<string, string> { ["Weather"] = "tool://weather" }
            });
    }

    private static FunctionCallContext CreateContext(string tool = "Weather", string action = "Read") =>
        new()
        {
            ToolName = tool,
            ActionName = action,
            Context = new CapabilityContext { CorrelationId = "test" }
        };

    [Fact]
    public async Task InvokeAsync_WithPermittedTool_ShouldSetTokenInMetadata()
    {
        var middleware = CreateMiddleware();
        FunctionCallContext? captured = null;

        await middleware.InvokeAsync(CreateContext(), ctx =>
        {
            captured = ctx;
            return Task.CompletedTask;
        });

        captured.Should().NotBeNull();
        captured!.Metadata.Should().ContainKey("Authorization");
        captured.Metadata["Authorization"].ToString().Should().StartWith("Bearer ");
    }

    [Fact]
    public async Task InvokeAsync_WithPolicyDenied_ShouldThrow()
    {
        var middleware = CreateMiddleware(denyAll: true);

        var act = async () => await middleware.InvokeAsync(CreateContext(), _ => Task.CompletedTask);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task InvokeAsync_WithPolicyDenied_NeverRunsTheTool()
    {
        var context = CreateContext();
        context.Metadata["Authorization"] = "Bearer from-an-earlier-call";
        var reached = false;

        var act = () => CreateMiddleware(denyAll: true).InvokeAsync(context, _ =>
        {
            reached = true;
            return Task.CompletedTask;
        });

        await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>();
        reached.Should().BeFalse();
        context.Metadata.Should().NotContainKey("Authorization");
    }

    [Fact]
    public async Task InvokeAsync_WhenTheToolThrows_RunsItOnce()
    {
        var calls = 0;
        var act = () => CreateMiddleware().InvokeAsync(CreateContext(), _ =>
        {
            calls++;
            throw new TimeoutException();
        });

        await act.Should().ThrowAsync<TimeoutException>();
        calls.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_WithUnmappedTool_NeverRunsTheTool()
    {
        var act = () => CreateMiddleware().InvokeAsync(CreateContext("Other"), _ => throw new TimeoutException());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*audience*");
    }

    [Fact]
    public void Constructor_WithoutAgentId_Throws()
    {
        var act = () => new AgentTrustMiddleware(
            new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()),
            new DefaultPolicyEngine([]),
            new LoggingReceiptWriter(),
            new AgentTrustMiddlewareOptions());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task InvokeAsync_WithNullContext_ShouldThrow()
    {
        var middleware = CreateMiddleware();
        var act = async () => await middleware.InvokeAsync(null!, _ => Task.CompletedTask);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task InvokeAsync_WithNullNext_ShouldThrow()
    {
        var middleware = CreateMiddleware();
        var act = async () => await middleware.InvokeAsync(CreateContext(), null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}

public class AgentTrustExtensionsTests
{
    private static readonly ECDsaSecurityKey SharedKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    [Fact]
    public async Task UseAgentTrust_WithExplicitDependencies_ShouldInvokeMiddleware()
    {
        var issuer = new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("agent://alpha", "Weather", "*").Build());
        var builder = new TestAgentBuilder();

        builder.UseAgentTrust(issuer, policy, new LoggingReceiptWriter(), options =>
        {
            options.AgentId = "agent://alpha";
            options.ToolAudienceMapping = new Dictionary<string, string> { ["Weather"] = "tool://weather" };
        });

        var context = new FunctionCallContext
        {
            ToolName = "Weather",
            ActionName = "Read",
            Context = new CapabilityContext { CorrelationId = "ext-test" }
        };

        await builder.RunAsync(context);

        context.Metadata.Should().ContainKey("Authorization");
    }

    [Fact]
    public async Task AddAgentTrust_KeepsHostServicesAndDeniesWithoutAPolicy()
    {
        var logging = LoggerFactory.Create(_ => { });
        var services = new ServiceCollection();
        services.AddSingleton(logging);
        services.AddSingleton(new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()));
        services.AddAgentTrust(_ => { });
        var provider = services.BuildServiceProvider();
        var builder = new TestAgentBuilder();
        builder.UseAgentTrust(provider, options =>
        {
            options.AgentId = "agent://alpha";
            options.ToolAudienceMapping = new Dictionary<string, string> { ["Weather"] = "tool://weather" };
        });

        provider.GetRequiredService<ILoggerFactory>().Should().BeSameAs(logging);
        var act = () => builder.RunAsync(new FunctionCallContext
        {
            ToolName = "Weather",
            ActionName = "Read",
            Context = new CapabilityContext { CorrelationId = "corr" }
        });
        await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>();
    }

    [Fact]
    public void AddAgentTrust_WithExplicitTypes_ReplacesEarlierRegistrations()
    {
        var services = new ServiceCollection();
        services.AddSingleton<INonceStore, MemoryNonceStore>();
        services.AddSingleton<IReceiptWriter, LoggingReceiptWriter>();
        services.AddSingleton<IPolicyEngine>(new DefaultPolicyEngine([]));

        services.AddAgentTrust(o =>
        {
            o.NonceStoreType = typeof(HostStore);
            o.ReceiptWriterType = typeof(HostWriter);
            o.PolicyEngineType = typeof(HostPolicy);
        });

        var provider = services.BuildServiceProvider();
        provider.GetServices<INonceStore>().Should().ContainSingle().Which.Should().BeOfType<HostStore>();
        provider.GetServices<IReceiptWriter>().Should().ContainSingle().Which.Should().BeOfType<HostWriter>();
        provider.GetServices<IPolicyEngine>().Should().ContainSingle().Which.Should().BeOfType<HostPolicy>();
    }

    [Fact]
    public async Task UseAgentTrust_WithActionMapping_UsesItInsteadOfTheCallersAction()
    {
        var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "Weather", "Read").Build());
        var builder = new TestAgentBuilder();
        builder.UseAgentTrust(
            new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()),
            policy, new LoggingReceiptWriter(), options =>
        {
            options.AgentId = "agent://alpha";
            options.ToolAudienceMapping = new Dictionary<string, string> { ["Weather"] = "tool://weather" };
            options.ToolActionMapping = new Dictionary<string, string> { ["Weather"] = "Delete" };
        });

        var act = () => builder.RunAsync(new FunctionCallContext
        {
            ToolName = "Weather",
            ActionName = "Read",
            Context = new CapabilityContext { CorrelationId = "corr" }
        });

        await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>();
    }

    private sealed class HostStore : MemoryNonceStore;

    private sealed class HostWriter : LoggingReceiptWriter;

    private sealed class HostPolicy : IPolicyEngine
    {
        public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(PolicyDecision.Permit());
    }

    [Fact]
    public void UseAgentTrust_WithNullBuilder_ShouldThrow()
    {
        IAgentBuilder? nullBuilder = null;
        var act = () => AgentTrustExtensions.UseAgentTrust(
            nullBuilder!,
            new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()),
            new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build()),
            new LoggingReceiptWriter(),
            _ => { });

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void UseAgentTrust_WithNullIssuer_ShouldThrow()
    {
        var builder = new TestAgentBuilder();
        var act = () => builder.UseAgentTrust(
            null!,
            new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build()),
            new LoggingReceiptWriter(),
            _ => { });

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void UseAgentTrust_WithNullConfigure_ShouldThrow()
    {
        var builder = new TestAgentBuilder();
        var issuer = new CapabilityTokenIssuer(SharedKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());
        var act = () => builder.UseAgentTrust(
            issuer,
            new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build()),
            new LoggingReceiptWriter(),
            null!);

        act.Should().Throw<ArgumentNullException>();
    }
}

/// <summary>
/// Test IAgentBuilder implementation that runs the registered middleware pipeline.
/// </summary>
internal sealed class TestAgentBuilder : IAgentBuilder
{
    private readonly List<Func<FunctionCallContext, Func<FunctionCallContext, Task>, Task>> _stack = new();

    public IAgentBuilder Use(Func<FunctionCallContext, Func<FunctionCallContext, Task>, Task> middleware)
    {
        _stack.Add(middleware);
        return this;
    }

    public Task RunAsync(FunctionCallContext context)
    {
        Func<FunctionCallContext, Task> end = _ => Task.CompletedTask;
        for (var i = _stack.Count - 1; i >= 0; i--)
        {
            var current = _stack[i];
            var next = end;
            end = ctx => current(ctx, next);
        }

        return end(context);
    }
}
