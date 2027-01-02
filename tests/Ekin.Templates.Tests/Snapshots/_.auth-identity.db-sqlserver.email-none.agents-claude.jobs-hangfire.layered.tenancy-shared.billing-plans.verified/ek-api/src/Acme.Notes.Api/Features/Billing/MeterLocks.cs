using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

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
/// A SQL Server application lock (<c>sp_getapplock</c>) owned by a session of its own, so every
/// instance of the app waits for the same lock. If the app dies, the session ends and the lock goes with it.
/// </summary>
internal sealed class SqlServerMeterLocks(IOptions<DatabaseOptions> options) : IMeterLocks
{
    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(options.Value.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand("sp_getapplock", connection) { CommandType = CommandType.StoredProcedure };
            command.Parameters.AddWithValue("@Resource", name);
            command.Parameters.AddWithValue("@LockMode", "Exclusive");
            command.Parameters.AddWithValue("@LockOwner", "Session");
            command.Parameters.AddWithValue("@LockTimeout", (int)MeterLocks.Wait.TotalMilliseconds);
            command.CommandTimeout = (int)MeterLocks.Wait.TotalSeconds + 5;
            var result = command.Parameters.Add("@Result", SqlDbType.Int);
            result.Direction = ParameterDirection.ReturnValue;
            await command.ExecuteNonQueryAsync(cancellationToken);

            // 0: granted at once. 1: granted after waiting. -1: timed out. Below that: cancelled, deadlock or error.
            return (int)result.Value switch
            {
                >= 0 => new Held(connection, name),
                -1 => throw new TimeoutException($"The lock {name} stayed held for {MeterLocks.Wait.TotalSeconds} seconds."),
                var code => throw new InvalidOperationException($"sp_getapplock answered {code} for {name}."),
            };
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Held(SqlConnection connection, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    await using var command = new SqlCommand("sp_releaseapplock", connection) { CommandType = CommandType.StoredProcedure };
                    command.Parameters.AddWithValue("@Resource", name);
                    command.Parameters.AddWithValue("@LockOwner", "Session");
                    await command.ExecuteNonQueryAsync();
                }
            }
            finally
            {
                // Closing the session releases the lock even if the release above failed.
                await connection.DisposeAsync();
            }
        }
    }
}
