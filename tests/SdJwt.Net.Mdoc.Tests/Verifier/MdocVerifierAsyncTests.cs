using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using PeterO.Cbor;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Handover;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using Xunit;

namespace SdJwt.Net.Mdoc.Tests.Verifier;

/// <summary>
/// Tests for the asynchronous verification methods of <see cref="MdocVerifier"/>.
/// </summary>
public class MdocVerifierAsyncTests : TestBase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static TheoryData<string, bool> RevocationOutcomes => new()
    {
        { "valid", true },
        { "revoked", false },
        { "provider throws", false },
        { "provider times out", false },
        { "provider implements no check", false },
        { "no provider", false }
    };

    [Theory]
    [MemberData(nameof(RevocationOutcomes))]
    public async Task VerifyDocumentAsync_ForEachRevocationOutcome_MatchesVerifyDocument(string outcome, bool expectedValid)
    {
        var document = await CreateDocumentAsync();
        var verifier = CreateVerifier(CreateProvider(outcome));

        var syncResult = verifier.VerifyDocument(document);
        var asyncResult = await verifier.VerifyDocumentAsync(document);

        asyncResult.IsValid.Should().Be(expectedValid);
        asyncResult.RevocationCheckPassed.Should().Be(expectedValid);
        asyncResult.Should().BeEquivalentTo(syncResult);
    }

    [Theory]
    [MemberData(nameof(RevocationOutcomes))]
    public async Task VerifyAsync_ForEachRevocationOutcome_MatchesVerify(string outcome, bool expectedValid)
    {
        var document = await CreateDocumentAsync();
        var response = new DeviceResponse { Documents = { document, document } };
        var verifier = CreateVerifier(CreateProvider(outcome));

        var syncResults = verifier.Verify(response);
        var asyncResults = await verifier.VerifyAsync(response);

        asyncResults.Should().HaveCount(2).And.OnlyContain(result => result.IsValid == expectedValid);
        asyncResults.Should().BeEquivalentTo(syncResults, options => options.WithStrictOrdering());
    }

    [Fact]
    public async Task VerifyDocumentAsync_WithInvalidDocument_DoesNotCallProvider()
    {
        var document = await CreateDocumentAsync();
        document.DocType = "org.example.other";
        var called = false;
        var verifier = CreateVerifier(new DelegateRevocationProvider((_, _) =>
        {
            called = true;
            return Task.FromResult(false);
        }));

        var result = await verifier.VerifyDocumentAsync(document);

        called.Should().BeFalse();
        result.IsValid.Should().BeFalse();
        result.Should().BeEquivalentTo(verifier.VerifyDocument(document));
    }

    [Fact]
    public async Task VerifyAsync_WithCancellationToken_PassesItToProvider()
    {
        var response = new DeviceResponse { Documents = { await CreateDocumentAsync() } };
        using var source = new CancellationTokenSource();
        var received = CancellationToken.None;
        var verifier = CreateVerifier(new DelegateRevocationProvider((_, token) =>
        {
            received = token;
            return Task.FromResult(false);
        }));

        await verifier.VerifyAsync(response, cancellationToken: source.Token);

        received.Should().Be(source.Token);
    }

    [Fact]
    public async Task VerifyDocumentAsync_WhenCallerCancelsDuringCheck_ThrowsOperationCanceled()
    {
        var document = await CreateDocumentAsync();
        using var source = new CancellationTokenSource();
        var verifier = CreateVerifier(new DelegateRevocationProvider(async (_, token) =>
        {
            source.Cancel();
            await Task.Delay(Timeout, token);
            return false;
        }));

        var act = () => verifier.VerifyDocumentAsync(document, cancellationToken: source.Token);

        (await act.Should().ThrowAsync<OperationCanceledException>())
            .Which.CancellationToken.Should().Be(source.Token);
    }

    [Fact]
    public async Task VerifyDocumentAsync_WhenProviderWrapsCallerCancellation_ThrowsOperationCanceled()
    {
        var document = await CreateDocumentAsync();
        using var source = new CancellationTokenSource();
        var providerError = new HttpRequestException("aborted");
        var verifier = CreateVerifier(new DelegateRevocationProvider((_, _) =>
        {
            source.Cancel();
            throw providerError;
        }));

        var act = () => verifier.VerifyDocumentAsync(document, cancellationToken: source.Token);

        (await act.Should().ThrowAsync<OperationCanceledException>())
            .Which.InnerException.Should().BeSameAs(providerError);
    }

    [Fact]
    public async Task VerifyDocumentAsync_WhenProviderTimesOutWithCancelableCaller_ReturnsInvalid()
    {
        var document = await CreateDocumentAsync();
        using var source = new CancellationTokenSource();
        var verifier = CreateVerifier(CreateProvider("provider times out"));

        var result = await verifier.VerifyDocumentAsync(document, cancellationToken: source.Token);

        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("could not be completed");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task VerifyAsync_WithCanceledToken_ThrowsWithoutCallingProvider(int documentCount)
    {
        var document = await CreateDocumentAsync();
        var response = new DeviceResponse { Documents = Enumerable.Repeat(document, documentCount).ToList() };
        var called = false;
        var verifier = CreateVerifier(new DelegateRevocationProvider((_, _) =>
        {
            called = true;
            return Task.FromResult(false);
        }));

        var act = () => verifier.VerifyAsync(response, cancellationToken: new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
        called.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyAsync_WhenCallerCancelsBetweenDocuments_Throws()
    {
        var document = await CreateDocumentAsync();
        var response = new DeviceResponse { Documents = { document, document } };
        using var source = new CancellationTokenSource();
        var calls = 0;
        var verifier = CreateVerifier(new DelegateRevocationProvider((_, _) =>
        {
            calls++;
            source.Cancel();
            return Task.FromResult(false);
        }));

        var act = () => verifier.VerifyAsync(response, cancellationToken: source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        calls.Should().Be(1);
    }

    [Fact]
    public async Task VerifyDocumentAsync_OnSingleThreadedContext_DoesNotBlockDuringRevocationCheck()
    {
        var document = await CreateDocumentAsync();
        var verifier = CreateVerifier(new DelegateRevocationProvider(async (_, _) =>
        {
            // Resumes on the captured context, so it never completes if the verifier blocks that thread
            await Task.Yield();
            return false;
        }));

        var result = await SingleThreadedContext.RunAsync(() => verifier.VerifyDocumentAsync(document)).WaitAsync(Timeout);

        result.IsValid.Should().BeTrue(string.Join("; ", result.Errors));
    }

    [Fact]
    public async Task VerifyDocumentAsync_OnSingleThreadedContext_DoesNotBlockDuringDeviceMacCheck()
    {
        using var readerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var transcript = SessionTranscript.ForOpenId4Vp(
            "https://verifier.example.com", "nonce", null, "https://verifier.example.com/callback");
        var document = await CreateDocumentAsync();
        document.DeviceSigned = new DeviceSigned
        {
            DeviceAuth = new DeviceAuth
            {
                DeviceMac = CBORObject.NewArray()
                    .Add(Array.Empty<byte>()).Add(CBORObject.NewMap()).Add(CBORObject.Null).Add(new byte[32])
                    .EncodeToBytes()
            }
        };
        var cryptoProvider = new YieldingMacCryptoProvider();
        var verifier = new MdocVerifier(
            new MdocVerificationOptions
            {
                VerifyCertificateChain = false,
                VerifyDeviceSignature = true,
                ReaderEphemeralKey = CoseKey.FromECDsa(readerKey)
            },
            cryptoProvider);

        var result = await SingleThreadedContext.RunAsync(() => verifier.VerifyDocumentAsync(document, transcript)).WaitAsync(Timeout);

        cryptoProvider.Called.Should().BeTrue();
        result.IsValid.Should().BeTrue(string.Join("; ", result.Errors));
    }

    private static IMdocRevocationProvider? CreateProvider(string outcome) => outcome switch
    {
        "valid" => new DelegateRevocationProvider((_, _) => Task.FromResult(false)),
        "revoked" => new DelegateRevocationProvider((_, _) => Task.FromResult(true)),
        "provider throws" => new DelegateRevocationProvider((_, _) => throw new HttpRequestException("offline")),
        "provider times out" => new DelegateRevocationProvider(async (_, _) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
            await Task.Delay(System.Threading.Timeout.Infinite, timeout.Token);
            return false;
        }),
        "provider implements no check" => new EmptyRevocationProvider(),
        "no provider" => null,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    private static MdocVerifier CreateVerifier(IMdocRevocationProvider? provider) => new(new MdocVerificationOptions
    {
        VerifyCertificateChain = false,
        VerifyDeviceSignature = false,
        VerifyRevocation = true,
        RevocationProvider = provider
    });

    private async Task<Document> CreateDocumentAsync()
    {
        using var certificate = new CertificateRequest("CN=Test Issuer", IssuerSigningKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        return await new MdocIssuerBuilder()
            .WithDocType(MdlDocType)
            .WithIssuerKey(IssuerSigningKey)
            .WithIssuerCertificate(certificate.RawData)
            .WithDeviceKey(CoseKey.FromECDsa(DeviceKey))
            .AddClaim(MdlNamespace, "family_name", "Doe")
            .BuildAsync(new DefaultCoseCryptoProvider());
    }

    private sealed class EmptyRevocationProvider : IMdocRevocationProvider
    {
    }

    private sealed class DelegateRevocationProvider(Func<MdocRevocationContext, CancellationToken, Task<bool>> check)
        : IMdocRevocationProvider
    {
        public Task<bool> IsRevokedAsync(MdocRevocationContext context, CancellationToken cancellationToken = default) =>
            check(context, cancellationToken);
    }

    /// <summary>
    /// Accepts any MAC, but only after resuming on the captured synchronization context.
    /// </summary>
    private sealed class YieldingMacCryptoProvider : DefaultCoseCryptoProvider, ICoseCryptoProvider
    {
        public bool Called
        {
            get; private set;
        }

        async Task<bool> ICoseCryptoProvider.VerifyMacAsync(byte[] macStructure, byte[] mac, byte[] key)
        {
            await Task.Yield();
            Called = true;
            return true;
        }
    }

    /// <summary>
    /// Runs all posted work on one thread, as a UI framework does.
    /// </summary>
    private sealed class SingleThreadedContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<Action> _work = new();

        public override void Post(SendOrPostCallback d, object? state) => _work.Add(() => d(state));

        public void Dispose() => _work.Dispose();

        public static Task<T> RunAsync<T>(Func<Task<T>> action)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = new SingleThreadedContext();
            context.Post(async _ =>
            {
                try
                {
                    completion.SetResult(await action());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
                finally
                {
                    context._work.CompleteAdding();
                }
            }, null);

            // A background thread, so a deadlock fails the test and does not hang the test run
            var thread = new Thread(() =>
            {
                using var ownedContext = context;
                SetSynchronizationContext(context);
                foreach (var work in context._work.GetConsumingEnumerable())
                {
                    work();
                }
            });
            thread.IsBackground = true;
            thread.Start();

            return completion.Task;
        }
    }
}
