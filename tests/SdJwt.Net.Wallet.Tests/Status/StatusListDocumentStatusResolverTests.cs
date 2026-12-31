using FluentAssertions;
using SdJwt.Net.Wallet.Core;
using SdJwt.Net.Wallet.Status;
using Xunit;

namespace SdJwt.Net.Wallet.Tests.Status;

/// <summary>
/// Unit tests for <see cref="StatusListDocumentStatusResolver"/>.
/// </summary>
public class StatusListDocumentStatusResolverTests
{
    [Fact]
    public void Constructor_WithNullIssuerKeyResolver_ThrowsArgumentNullException()
    {
        // Act
        var act = () => new StatusListDocumentStatusResolver(null!, httpClient: new HttpClient());

        // Assert
        act.Should().Throw<ArgumentNullException>().WithParameterName("issuerKeyResolver");
    }

    [Fact]
    public async Task ResolveStatusAsync_WithNullCredential_ThrowsArgumentNullException()
    {
        // Arrange
        using var resolver = new StatusListDocumentStatusResolver(
            _ => throw new NotSupportedException());

        // Act
        var act = () => resolver.ResolveStatusAsync(null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ResolveStatusAsync_WithEmptyRawCredential_ReturnsValid()
    {
        // Arrange
        using var resolver = new StatusListDocumentStatusResolver(
            _ => throw new NotSupportedException());
        var credential = new StoredCredential
        {
            Id = "cred-1",
            Format = "vc+sd-jwt",
            RawCredential = string.Empty
        };

        // Act
        var result = await resolver.ResolveStatusAsync(credential);

        // Assert
        result.Status.Should().Be(DocumentStatus.Valid);
        result.Reason.Should().Contain("No status claim");
    }

    [Fact]
    public async Task ResolveStatusAsync_WithNoStatusClaim_ReturnsValid()
    {
        // Arrange - create a minimal JWT without a "status" claim
        using var resolver = new StatusListDocumentStatusResolver(
            _ => throw new NotSupportedException());
        var credential = new StoredCredential
        {
            Id = "cred-2",
            Format = "vc+sd-jwt",
            RawCredential = CreateMinimalJwt()
        };

        // Act
        var result = await resolver.ResolveStatusAsync(credential);

        // Assert
        result.Status.Should().Be(DocumentStatus.Valid);
        result.Reason.Should().Contain("No status claim");
    }

    [Fact]
    public async Task ResolveStatusAsync_WithInvalidJwt_ReturnsValid()
    {
        // Arrange
        using var resolver = new StatusListDocumentStatusResolver(
            _ => throw new NotSupportedException());
        var credential = new StoredCredential
        {
            Id = "cred-3",
            Format = "vc+sd-jwt",
            RawCredential = "not-a-jwt"
        };

        // Act
        var result = await resolver.ResolveStatusAsync(credential);

        // Assert
        result.Status.Should().Be(DocumentStatus.Valid);
    }

    [Fact]
    public async Task ResolveStatusAsync_CancelledDuringRequest_ThrowsOperationCanceled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var handler = new HangingHandler();
        using var httpClient = new HttpClient(handler);
        using var resolver = new StatusListDocumentStatusResolver(_ => throw new NotSupportedException(), httpClient);

        // Act
        var resolution = resolver.ResolveStatusAsync(CreateCredentialWithStatus(), cts.Token);
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var act = () => resolution.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        var exception = (await act.Should().ThrowAsync<OperationCanceledException>()).Which;
        exception.CancellationToken.Should().Be(cts.Token);
    }

    [Fact]
    public async Task ResolveStatusAsync_WithFailedCheckAndActiveToken_ReturnsReserved()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        using var resolver = new StatusListDocumentStatusResolver(_ => throw new NotSupportedException());
        var credential = CreateCredentialWithStatus();
        credential.Issuer = string.Empty;

        // Act
        var result = await resolver.ResolveStatusAsync(credential, cts.Token);

        // Assert
        result.Status.Should().Be(DocumentStatus.Reserved);
    }

    [Fact]
    public void Dispose_WithOwnedVerifier_DoesNotThrow()
    {
        // Arrange
        var resolver = new StatusListDocumentStatusResolver(
            _ => throw new NotSupportedException());

        // Act & Assert
        resolver.Invoking(r => r.Dispose()).Should().NotThrow();
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable");
        }
    }

    private static StoredCredential CreateCredentialWithStatus() => new()
    {
        Id = "cred-status",
        Format = "dc+sd-jwt",
        Issuer = "https://issuer.example.com",
        RawCredential = Base64UrlEncode("{\"alg\":\"none\",\"typ\":\"JWT\"}") + "."
            + Base64UrlEncode("{\"iss\":\"https://issuer.example.com\",\"status\":{\"status_list\":{\"idx\":0,\"uri\":\"https://status.example.com/lists/1\"}}}") + "."
    };

    /// <summary>
    /// Creates a minimal unsigned JWT for testing (header.payload.signature).
    /// The payload has no "status" claim.
    /// </summary>
    private static string CreateMinimalJwt()
    {
        var header = Base64UrlEncode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = Base64UrlEncode("{\"sub\":\"test\",\"iss\":\"https://issuer.example.com\",\"iat\":1700000000}");
        return $"{header}.{payload}.";
    }

    private static string Base64UrlEncode(string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
