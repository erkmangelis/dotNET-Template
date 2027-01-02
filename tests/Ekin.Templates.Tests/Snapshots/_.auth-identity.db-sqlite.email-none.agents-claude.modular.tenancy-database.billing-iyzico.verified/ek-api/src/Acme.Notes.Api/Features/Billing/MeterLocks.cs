using System.Collections.Concurrent;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>
/// One organization's lock on one meter, so checks of a counted limit run one at a time: the
/// check counts what exists, and the work it allows saves before the next check counts. Waits for
/// the lock, unlike <c>IDistributedLock</c>, because the caller is a request that must answer.
/// </summary>
internal interface IMeterLocks
{
    /// <summary>
    /// Waits for the lock named <paramref name="name"/>, up to <see cref="MeterLocks.Wait"/>; dispose
    /// the result to release it. Throws <see cref="TimeoutException"/> when it stays held that long.
    /// </summary>
    Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken);
}

internal static class MeterLocks
{
    /// <summary>How long a check waits for the lock. A holder keeps it only for a count and a save.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    public static string NameFor(Guid organizationId, string meter) => $"billing-meter:{organizationId:N}:{meter}";
}

/// <summary>
/// A lock in this process. SQLite is a file that one instance of the app writes, so the requests
/// that can race for a limit all run here. Move to a database server before running more than one
/// instance that changes counted data.
/// </summary>
internal sealed class InProcessMeterLocks : IMeterLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken)
    {
        // One semaphore per name, kept: a few bytes for each organization and meter ever checked.
        var semaphore = _locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await semaphore.WaitAsync(MeterLocks.Wait, cancellationToken))
        {
            throw new TimeoutException($"The lock {name} stayed held for {MeterLocks.Wait.TotalSeconds} seconds.");
        }

        return new Held(semaphore);
    }

    private sealed class Held(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
