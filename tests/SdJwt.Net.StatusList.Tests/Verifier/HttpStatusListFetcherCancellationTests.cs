using FluentAssertions;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using System.Net;
using Xunit;

namespace SdJwt.Net.StatusList.Tests.Verifier;

/// <summary>
/// Tests that <see cref="HttpStatusListFetcher"/> reports caller cancellation as such, and an HTTP timeout as a fetch failure.
/// </summary>
public class HttpStatusListFetcherCancellationTests
{
    private const string ListUri = "https://example.com/statuslists/1";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task FetchStatusListAsync_CancelledBeforeRequest_ThrowsWithoutSendingRequest()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        await AssertCancelledAsync(FetchAsync(handler, cts.Token), cts.Token);

        handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task FetchStatusListAsync_CancelledDuringRequest_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(HangAsync);

        var fetch = FetchAsync(handler, cts.Token);
        await CancelWhenReachedAsync(cts);

        await AssertCancelledAsync(fetch, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Fact]
    public async Task FetchStatusListCwtAsync_CancelledDuringRequest_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        using var httpClient = new HttpClient(new StubHandler(HangAsync));
        using var fetcher = new HttpStatusListFetcher(httpClient);

        var fetch = fetcher.FetchStatusListCwtAsync(ListUri, CreateOptions(), cts.Token);
        await CancelWhenReachedAsync(cts);

        await AssertCancelledAsync(fetch, cts.Token);
    }

    [Fact]
    public async Task FetchStatusListAsync_CancelledDuringBodyRead_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream(_reached))
        }));

        var fetch = FetchAsync(handler, cts.Token);
        await CancelWhenReachedAsync(cts);

        await AssertCancelledAsync(fetch, cts.Token);
    }

    [Fact]
    public async Task FetchStatusListAsync_CancelledDuringRetryDelay_ThrowsWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ =>
        {
            _reached.TrySetResult();
            throw new HttpRequestException("connection reset");
        });

        var fetch = FetchAsync(handler, cts.Token, retryDelay: TimeSpan.FromHours(1));
        await _reached.Task.WaitAsync(TestTimeout);
        await Task.Delay(100);
        fetch.IsCompleted.Should().BeFalse();
        cts.Cancel();

        await AssertCancelledAsync(fetch, cts.Token);
        handler.Requests.Should().Be(1);
    }

    [Theory]
    [InlineData("connection aborted")]
    [InlineData("request aborted")]
    public async Task FetchStatusListAsync_WhenHandlerReportsCancellationAsNetworkError_ThrowsOperationCanceled(string message)
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ =>
        {
            cts.Cancel();
            throw new HttpRequestException(message);
        });

        await AssertCancelledAsync(FetchAsync(handler, cts.Token), cts.Token);

        handler.Requests.Should().Be(1);
    }

    [Fact]
    public async Task FetchStatusListAsync_WithHttpTimeout_ThrowsStatusListFetchException()
    {
        using var cts = new CancellationTokenSource();

        var act = () => FetchAsync(new StubHandler(HangAsync), cts.Token, httpTimeout: TimeSpan.FromMilliseconds(50));

        (await act.Should().ThrowAsync<StatusListFetchException>()).WithMessage("Timeout fetching Status List*");
    }

    [Fact]
    public async Task FetchStatusListAsync_WithBodyReadTimeout_ThrowsStatusListFetchException()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream(_reached))
        }));

        var act = () => FetchAsync(handler, cts.Token, httpTimeout: TimeSpan.FromMilliseconds(50));

        await act.Should().ThrowAsync<StatusListFetchException>();
    }

    private static async Task<string> FetchAsync(
        HttpMessageHandler handler, CancellationToken cancellationToken, TimeSpan? retryDelay = null, TimeSpan? httpTimeout = null)
    {
        using var httpClient = new HttpClient(handler)
        {
            Timeout = httpTimeout ?? Timeout.InfiniteTimeSpan
        };
        using var fetcher = new HttpStatusListFetcher(httpClient);
        return await fetcher.FetchStatusListAsync(ListUri, CreateOptions(retryDelay), cancellationToken).WaitAsync(TestTimeout);
    }

    private static StatusListOptions CreateOptions(TimeSpan? retryDelay = null) => new()
    {
        RetryPolicy = new RetryPolicy
        {
            MaxRetries = 1,
            BaseDelay = retryDelay ?? TimeSpan.Zero,
            MaxDelay = retryDelay ?? TimeSpan.Zero
        }
    };

    private async Task CancelWhenReachedAsync(CancellationTokenSource cts)
    {
        await _reached.Task.WaitAsync(TestTimeout);
        cts.Cancel();
    }

    private static async Task AssertCancelledAsync(Task operation, CancellationToken expectedToken)
    {
        var act = () => operation.WaitAsync(TestTimeout);
        var exception = (await act.Should().ThrowAsync<OperationCanceledException>()).Which;
        exception.CancellationToken.Should().Be(expectedToken);
    }

    private async Task<HttpResponseMessage> HangAsync(CancellationToken cancellationToken)
    {
        _reached.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Unreachable");
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Requests
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return respond(cancellationToken);
        }
    }

    /// <summary>
    /// Never returns data and waits until the read is cancelled.
    /// </summary>
    private sealed class StallingStream(TaskCompletionSource stalled) : MemoryStream
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            stalled.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
