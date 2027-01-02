using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Npgsql;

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
/// A PostgreSQL session advisory lock on a connection of its own, so every instance of the app
/// waits for the same lock. If the app dies, the database ends the session and the lock goes with it.
/// </summary>
internal sealed class PostgresMeterLocks(IOptions<DatabaseOptions> options) : IMeterLocks
{
    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken)
    {
        // Advisory locks take a 64-bit key: the first 8 bytes of the name's SHA-256.
        var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var connection = new NpgsqlConnection(options.Value.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", key);
            command.CommandTimeout = (int)MeterLocks.Wait.TotalSeconds;
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (NpgsqlException exception) when (exception.InnerException is TimeoutException)
            {
                throw new TimeoutException($"The lock {name} stayed held for {MeterLocks.Wait.TotalSeconds} seconds.", exception);
            }

            return new Held(connection, key);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Held(NpgsqlConnection connection, long key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
                    command.Parameters.AddWithValue("key", key);
                    await command.ExecuteScalarAsync();
                }
            }
            finally
            {
                // Closing the session releases the lock even if the unlock above failed.
                await connection.DisposeAsync();
            }
        }
    }
}
