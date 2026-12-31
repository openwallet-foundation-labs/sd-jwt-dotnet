#if NET6_0_OR_GREATER
using System.Net.Sockets;

namespace SdJwt.Net.Vc.Metadata;

/// <summary>
/// Creates HTTP clients for retrieving issuer and type metadata named by untrusted credentials.
/// </summary>
public static class MetadataHttpClientFactory
{
    private const int MaxRedirects = 3;

    /// <summary>
    /// Creates a client that checks every address it connects to, including redirect targets, after DNS resolution.
    /// This closes the gap left by URL checks, which cannot see that a public name resolves to an internal address.
    /// </summary>
    /// <param name="timeout">Optional request timeout. Default is 10 seconds.</param>
    /// <returns>A client that refuses connections to addresses that are not globally reachable.</returns>
    /// <remarks>The client does not use a proxy, because the proxy would resolve names outside this check.</remarks>
    public static HttpClient Create(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            MaxAutomaticRedirections = MaxRedirects,
            UseProxy = false,
            UseCookies = false,
            ConnectCallback = ConnectAsync
        };

        return new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(RemoteDocumentClient.IsInternalAddress))
        {
            throw new HttpRequestException($"Host '{context.DnsEndPoint.Host}' resolves to an address that is not allowed for metadata retrieval.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Connect to the checked addresses, not the name, so a second DNS lookup cannot return a different answer
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
#endif
