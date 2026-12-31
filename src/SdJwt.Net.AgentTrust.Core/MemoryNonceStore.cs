using System.Collections.Concurrent;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// In-memory token replay store. Each process has its own records, so a service that runs more than one
/// instance needs an <see cref="INonceStore"/> backed by shared storage.
/// </summary>
public class MemoryNonceStore : INonceStore
{
    private static readonly long CleanupIntervalTicks = TimeSpan.FromMinutes(1).Ticks;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _entries = new(StringComparer.Ordinal);
    private long _nextCleanupTicks = DateTimeOffset.UtcNow.Ticks + CleanupIntervalTicks;

    /// <summary>
    /// Initializes store.
    /// </summary>
    public MemoryNonceStore()
    {
    }

    /// <inheritdoc/>
    public Task<bool> TryMarkAsUsedAsync(string tokenId, DateTimeOffset expiry, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        RemoveExpiredPeriodically(now);

        while (!_entries.TryAdd(tokenId, expiry))
        {
            if (!_entries.TryGetValue(tokenId, out var current))
            {
                continue;
            }

            // Only one caller can replace an expired record, so two callers never both succeed.
            return Task.FromResult(current <= now && _entries.TryUpdate(tokenId, expiry, current));
        }

        return Task.FromResult(true);
    }

    /// <inheritdoc/>
    public Task<bool> IsUsedAsync(string tokenId, CancellationToken cancellationToken = default)
        => Task.FromResult(_entries.TryGetValue(tokenId, out var expiry) && expiry > DateTimeOffset.UtcNow);

    private void RemoveExpiredPeriodically(DateTimeOffset now)
    {
        var due = Interlocked.Read(ref _nextCleanupTicks);
        if (now.Ticks < due ||
            Interlocked.CompareExchange(ref _nextCleanupTicks, now.Ticks + CleanupIntervalTicks, due) != due)
        {
            return;
        }

        foreach (var item in _entries)
        {
            if (item.Value <= now)
            {
                // Removes the pair only if the record was not replaced since it was read.
                ((ICollection<KeyValuePair<string, DateTimeOffset>>)_entries).Remove(item);
            }
        }
    }
}
