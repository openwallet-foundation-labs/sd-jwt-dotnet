using System.Net;
using System.Net.Sockets;
using SdJwt.Net.Internal;

namespace SdJwt.Net.Vc.Metadata;

/// <summary>
/// Retrieves documents referenced by untrusted credentials according to SD-JWT VC draft-28 sections 3 and 7.1.
/// </summary>
internal static class RemoteDocumentClient
{
    private static readonly (IPAddress Network, int PrefixLength)[] InternalNetworks =
    {
        (IPAddress.Parse("0.0.0.0"), 8),
        (IPAddress.Parse("10.0.0.0"), 8),
        (IPAddress.Parse("100.64.0.0"), 10),
        (IPAddress.Parse("127.0.0.0"), 8),
        (IPAddress.Parse("169.254.0.0"), 16),
        (IPAddress.Parse("172.16.0.0"), 12),
        (IPAddress.Parse("192.0.0.0"), 24),
        (IPAddress.Parse("192.0.2.0"), 24),
        (IPAddress.Parse("192.168.0.0"), 16),
        (IPAddress.Parse("198.18.0.0"), 15),
        (IPAddress.Parse("198.51.100.0"), 24),
        (IPAddress.Parse("203.0.113.0"), 24),
        (IPAddress.Parse("224.0.0.0"), 3),
        (IPAddress.Parse("::"), 127),
        (IPAddress.Parse("100::"), 64),
        (IPAddress.Parse("2001:db8::"), 32),
        (IPAddress.Parse("fc00::"), 7),
        (IPAddress.Parse("fe80::"), 10),
        (IPAddress.Parse("fec0::"), 10),
        (IPAddress.Parse("ff00::"), 8)
    };

    /// <summary>
    /// Downloads a document. Fails for unsafe URLs, unsafe redirect targets, error responses, unexpected media types
    /// and content over the size limit.
    /// </summary>
    public static async Task<byte[]> GetAsync(
        HttpClient httpClient,
        Uri uri,
        string? expectedMediaType,
        int maxBytes,
        bool allowPrivateHosts,
        string description,
        CancellationToken cancellationToken)
    {
        ValidateUrl(uri, allowPrivateHosts);

        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { IsAbsoluteUri: true } finalUri)
        {
            ValidateUrl(finalUri, allowPrivateHosts);
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"{description} endpoint returned HTTP {(int)response.StatusCode}.");
        }

        if (expectedMediaType != null &&
            !string.Equals(response.Content.Headers.ContentType?.MediaType, expectedMediaType, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{description} endpoint must return {expectedMediaType}.");
        }

        return await BoundedHttpContent.ReadAsync(
            response.Content, maxBytes, httpClient.Timeout, $"{description} response", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requires an HTTPS URL whose host is not an internal name or address literal.
    /// </summary>
    public static void ValidateUrl(Uri uri, bool allowPrivateHosts)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Metadata retrieval requires an HTTPS URL.");
        }

        if (allowPrivateHosts)
        {
            return;
        }

        var host = uri.DnsSafeHost.TrimEnd('.');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Localhost endpoints are not allowed for metadata retrieval.");
        }

        if (IPAddress.TryParse(host, out var address) && IsInternalAddress(address))
        {
            throw new InvalidOperationException("Private IP hosts are not allowed for metadata retrieval.");
        }
    }

    /// <summary>
    /// Determines whether an address is loopback, private, link-local or otherwise not globally reachable.
    /// </summary>
    public static bool IsInternalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        return InternalNetworks.Any(n => n.Network.AddressFamily == address.AddressFamily &&
            HasPrefix(bytes, n.Network.GetAddressBytes(), n.PrefixLength));
    }

    private static bool HasPrefix(byte[] address, byte[] network, int prefixLength)
    {
        for (var bit = 0; bit < prefixLength; bit++)
        {
            var mask = 0x80 >> (bit % 8);
            if ((address[bit / 8] & mask) != (network[bit / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }
}
