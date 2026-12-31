using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using System.Net;
using System.Text;
using Xunit;

namespace SdJwt.Net.StatusList.Tests.Verifier;

/// <summary>
/// Tests that a caller can cancel <see cref="StatusListVerifier"/>, and that an HTTP timeout is not treated as cancellation.
/// </summary>
public class StatusListVerifierCancellationTests : TestBase
{
    private const string ListUri = "https://example.com/statuslists/1";
    private const string AggregationUri = "https://example.com/statuslists";
    private const string AggregationJson = "{\"status_lists\":[\"https://example.com/statuslists/1\"]}";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_CancelledBeforeRequest_ThrowsWithoutSendingRequest(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok("unused")));

        await AssertCancelledAsync(CheckAsync(handler, CreateOptions(failOnError), cts.Token), cts.Token);

        handler.Requests.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_CancelledDuringRequest_ThrowsWithoutRetrying(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        var started = NewSignal();
        var handler = new StubHandler((_, token) => HangAsync(started, token));

        var check = CheckAsync(handler, CreateOptions(failOnError), cts.Token);
        await CancelAfterAsync(started, cts);

        await AssertCancelledAsync(check, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_WhenHandlerReportsCancellationAsNetworkError_ThrowsOperationCanceled(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler((_, _) =>
        {
            cts.Cancel();
            throw new HttpRequestException("connection aborted");
        });

        await AssertCancelledAsync(CheckAsync(handler, CreateOptions(failOnError), cts.Token), cts.Token);

        handler.Requests.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_CancelledDuringBodyRead_ThrowsAndLeavesNoCacheEntry(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var token = await CreateTokenAsync();
        var started = NewSignal();
        var handler = new StubHandler((attempt, _) => Task.FromResult(attempt == 1 ? Stalled(token, started) : Ok(token)));
        var options = CreateOptions(failOnError);
        options.CacheStatusLists = true;

        var check = CheckAsync(handler, options, cts.Token, cache: cache);
        await CancelAfterAsync(started, cts);

        await AssertCancelledAsync(check, cts.Token);
        cache.Count.Should().Be(0);
        var next = await CheckAsync(handler, options, CancellationToken.None, cache: cache);
        next.Status.Should().Be(StatusType.Valid);
        handler.Requests.Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_CancelledDuringRetryDelay_ThrowsWithoutRetrying(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        var failed = NewSignal();
        var handler = new StubHandler((_, _) => FailAsync(failed));

        var check = CheckAsync(handler, CreateOptions(failOnError, TimeSpan.FromHours(1)), cts.Token);
        await CancelInRetryDelayAsync(failed, check, cts);

        await AssertCancelledAsync(check, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckStatusAsync_CancelledDuringKeyResolution_Throws(bool failOnError)
    {
        using var cts = new CancellationTokenSource();
        var token = await CreateTokenAsync();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok(token)));

        var check = CheckAsync(handler, CreateOptions(failOnError), cts.Token, _ =>
        {
            cts.Cancel();
            return Task.FromResult(IssuerSigningKey);
        });

        await AssertCancelledAsync(check, cts.Token);
    }

    [Fact]
    public async Task CheckStatusAsync_CancelledWithCachedToken_Throws()
    {
        using var cts = new CancellationTokenSource();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var token = await CreateTokenAsync();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok(token)));
        var options = CreateOptions(failOnError: false);
        options.CacheStatusLists = true;
        await CheckAsync(handler, options, cts.Token, cache: cache);
        cts.Cancel();

        await AssertCancelledAsync(CheckAsync(handler, options, cts.Token, cache: cache), cts.Token);
    }

    [Fact]
    public async Task CheckStatusAsync_WithActiveToken_ReturnsStatus()
    {
        using var cts = new CancellationTokenSource();
        var token = await CreateTokenAsync();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok(token)));

        var result = await CheckAsync(handler, CreateOptions(failOnError: true), cts.Token);

        result.Status.Should().Be(StatusType.Valid);
    }

    [Fact]
    public async Task CheckStatusAsync_WithHttpTimeout_RetriesAndThrowsRetryFailure()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler((_, token) => HangAsync(NewSignal(), token));

        var act = () => CheckAsync(handler, CreateOptions(failOnError: true), cts.Token, httpTimeout: TimeSpan.FromMilliseconds(50));

        var exception = (await act.Should().ThrowAsync<Exception>()).Which;
        exception.Should().NotBeAssignableTo<OperationCanceledException>();
        exception.Message.Should().Be("Operation failed after 2 attempts");
        exception.InnerException.Should().BeOfType<TaskCanceledException>();
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task CheckStatusAsync_WithHttpTimeoutAndErrorsAllowed_ReturnsInvalid()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler((_, token) => HangAsync(NewSignal(), token));

        var result = await CheckAsync(handler, CreateOptions(failOnError: false), cts.Token, httpTimeout: TimeSpan.FromMilliseconds(50));

        result.Status.Should().Be(StatusType.Invalid);
        result.StatusValue.Should().Be(-1);
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task CheckStatusAsync_WithBodyReadTimeoutAndErrorsAllowed_ReturnsInvalid()
    {
        using var cts = new CancellationTokenSource();
        var token = await CreateTokenAsync();
        var handler = new StubHandler((_, _) => Task.FromResult(Stalled(token, NewSignal())));

        var result = await CheckAsync(handler, CreateOptions(failOnError: false), cts.Token, httpTimeout: TimeSpan.FromMilliseconds(50));

        result.Status.Should().Be(StatusType.Invalid);
        result.StatusValue.Should().Be(-1);
    }

    [Fact]
    public async Task CheckStatusAsync_WithCallShapesFromBeforeCancellation_StillCompiles()
    {
        using var verifier = new StatusListVerifier();
        var claim = CreateClaim();
        Task<SecurityKey> KeyProvider(string issuer) => Task.FromResult(IssuerSigningKey);

        var results = new[]
        {
            await verifier.CheckStatusAsync(claim, KeyProvider),
            await verifier.CheckStatusAsync(claim, KeyProvider, null),
            await verifier.CheckStatusAsync(claim, KeyProvider, default),
            await verifier.CheckStatusAsync(claim, KeyProvider, null, null),
            await verifier.CheckStatusAsync(claim, KeyProvider, default, default),
            await verifier.CheckStatusAsync(claim, KeyProvider, options: null, credentialIssuer: null)
        };

        results.Should().OnlyContain(r => r.Status == StatusType.NotChecked);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_CancelledBeforeRequest_ThrowsWithoutSendingRequest()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok(AggregationJson)));

        await AssertCancelledAsync(GetAggregationAsync(handler, TimeSpan.Zero, cts.Token), cts.Token);

        handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_CancelledDuringRequest_ThrowsWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var started = NewSignal();
        var handler = new StubHandler((_, token) => HangAsync(started, token));

        var fetch = GetAggregationAsync(handler, TimeSpan.Zero, cts.Token);
        await CancelAfterAsync(started, cts);

        await AssertCancelledAsync(fetch, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_CancelledDuringBodyRead_Throws()
    {
        using var cts = new CancellationTokenSource();
        var started = NewSignal();
        var handler = new StubHandler((_, _) => Task.FromResult(Stalled(AggregationJson, started)));

        var fetch = GetAggregationAsync(handler, TimeSpan.Zero, cts.Token);
        await CancelAfterAsync(started, cts);

        await AssertCancelledAsync(fetch, cts.Token);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_CancelledDuringRetryDelay_ThrowsWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var failed = NewSignal();
        var handler = new StubHandler((_, _) => FailAsync(failed));

        var fetch = GetAggregationAsync(handler, TimeSpan.FromHours(1), cts.Token);
        await CancelInRetryDelayAsync(failed, fetch, cts);

        await AssertCancelledAsync(fetch, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_WithHttpTimeout_RetriesAndThrowsRetryFailure()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler((_, token) => HangAsync(NewSignal(), token));

        var act = () => GetAggregationAsync(handler, TimeSpan.Zero, cts.Token, TimeSpan.FromMilliseconds(50));

        var exception = (await act.Should().ThrowAsync<Exception>()).Which;
        exception.Message.Should().Be("Operation failed after 2 attempts");
        exception.InnerException.Should().BeOfType<TaskCanceledException>();
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task GetStatusListAggregationAsync_WithActiveToken_ReturnsLists()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler((_, _) => Task.FromResult(Ok(AggregationJson)));

        var aggregation = await GetAggregationAsync(handler, TimeSpan.Zero, cts.Token);

        aggregation.StatusLists.Should().Equal(ListUri);
    }

    private async Task<StatusCheckResult> CheckAsync(
        HttpMessageHandler handler,
        StatusListOptions options,
        CancellationToken cancellationToken,
        Func<string, Task<SecurityKey>>? keyProvider = null,
        IMemoryCache? cache = null,
        TimeSpan? httpTimeout = null)
    {
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = httpTimeout ?? Timeout.InfiniteTimeSpan };
        using var verifier = new StatusListVerifier(httpClient, cache);
        return await verifier.CheckStatusAsync(
            CreateClaim(), keyProvider ?? (_ => Task.FromResult(IssuerSigningKey)), options, null, cancellationToken)
            .WaitAsync(TestTimeout);
    }

    private static async Task<StatusListAggregation> GetAggregationAsync(
        HttpMessageHandler handler, TimeSpan retryDelay, CancellationToken cancellationToken, TimeSpan? httpTimeout = null)
    {
        using var httpClient = new HttpClient(handler, disposeHandler: false) { Timeout = httpTimeout ?? Timeout.InfiniteTimeSpan };
        using var verifier = new StatusListVerifier(httpClient);
        return await verifier.GetStatusListAggregationAsync(
            AggregationUri, CreateOptions(failOnError: true, retryDelay), cancellationToken)
            .WaitAsync(TestTimeout);
    }

    private static async Task AssertCancelledAsync(Task operation, CancellationToken expectedToken)
    {
        var act = () => operation;
        var exception = (await act.Should().ThrowAsync<OperationCanceledException>()).Which;
        exception.CancellationToken.Should().Be(expectedToken);
    }

    private static async Task CancelAfterAsync(TaskCompletionSource signal, CancellationTokenSource cts)
    {
        await signal.Task.WaitAsync(TestTimeout);
        cts.Cancel();
    }

    private static async Task CancelInRetryDelayAsync(TaskCompletionSource failed, Task operation, CancellationTokenSource cts)
    {
        await failed.Task.WaitAsync(TestTimeout);
        await Task.Delay(100);
        operation.IsCompleted.Should().BeFalse();
        cts.Cancel();
    }

    private Task<string> CreateTokenAsync() =>
        new StatusListManager(IssuerSigningKey, IssuerSigningAlgorithm).CreateStatusListTokenAsync(ListUri, new byte[8]);

    private static StatusClaim CreateClaim() =>
        new()
        {
            StatusList = new StatusListReference { Index = 0, Uri = ListUri }
        };

    private static StatusListOptions CreateOptions(bool failOnError, TimeSpan? retryDelay = null) => new()
    {
        EnableStatusChecking = true,
        ValidateStatusListIssuer = false,
        CacheStatusLists = false,
        FailOnStatusCheckError = failOnError,
        RetryPolicy = new RetryPolicy
        {
            MaxRetries = 1,
            BaseDelay = retryDelay ?? TimeSpan.Zero,
            MaxDelay = retryDelay ?? TimeSpan.Zero
        }
    };

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<HttpResponseMessage> HangAsync(TaskCompletionSource started, CancellationToken cancellationToken)
    {
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Unreachable");
    }

    private static Task<HttpResponseMessage> FailAsync(TaskCompletionSource failed)
    {
        failed.TrySetResult();
        throw new HttpRequestException("connection reset");
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Stalled(string body, TaskCompletionSource stalled) =>
        new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream(body[..(body.Length / 2)], stalled))
        };

    private sealed class StubHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Requests
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(++Requests, cancellationToken);
    }

    /// <summary>
    /// Returns the first part of a body and then waits until the read is cancelled.
    /// </summary>
    private sealed class StallingStream(string firstPart, TaskCompletionSource stalled) : MemoryStream(Encoding.ASCII.GetBytes(firstPart))
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = Read(buffer, offset, count);
            if (read == 0)
            {
                stalled.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return read;
        }
    }
}
