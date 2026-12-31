namespace SdJwt.Net.Internal;

/// <summary>
/// Reads HTTP content without buffering more than a configured number of bytes.
/// </summary>
internal static class BoundedHttpContent
{
    /// <summary>
    /// Copies a stream to memory and fails as soon as it exceeds the limit.
    /// </summary>
    public static async Task<byte[]> ReadAsync(Stream source, int maxBytes, string description, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maxBytes)
            {
                throw new InvalidOperationException($"{description} exceeds configured size limit.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Reads the body of a response that was requested with <see cref="HttpCompletionOption.ResponseHeadersRead"/>.
    /// The timeout applies here because the <see cref="HttpClient"/> timeout stops at the headers.
    /// </summary>
    public static async Task<byte[]> ReadAsync(HttpContent content, int maxBytes, TimeSpan timeout, string description, CancellationToken cancellationToken = default)
    {
        if (content.Headers.ContentLength > maxBytes)
        {
            throw new InvalidOperationException($"{description} exceeds configured size limit.");
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        return await ReadAsync(stream, maxBytes, description, timeoutSource.Token).ConfigureAwait(false);
    }
}
