using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.OpenTelemetry;

/// <summary>
/// Receipt writer that counts written and failed audit receipts and delegates to an inner writer. Register it with
/// <see cref="AgentTrustInstrumentationExtensions.AddAgentTrustReceiptWriter{TWriter}"/>.
/// </summary>
public class TelemetryReceiptWriter : IReceiptWriter
{
    private readonly IReceiptWriter? _inner;

    /// <summary>
    /// Initializes a new telemetry receipt writer.
    /// </summary>
    /// <param name="inner">Optional inner writer to delegate to.</param>
    public TelemetryReceiptWriter(IReceiptWriter? inner = null)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    public async Task WriteAsync(AuditReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        try
        {
            if (_inner != null)
            {
                await _inner.WriteAsync(receipt, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            AgentTrustMetrics.RecordReceiptWritten(receipt.Decision, written: false);
            throw;
        }

        AgentTrustMetrics.RecordReceiptWritten(receipt.Decision, written: true);
    }
}
