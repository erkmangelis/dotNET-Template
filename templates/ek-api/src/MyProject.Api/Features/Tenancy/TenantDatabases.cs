using System.Collections.Concurrent;
using System.Data.Common;
using System.Text;
#if (UseSqlServer)
using Microsoft.Data.SqlClient;
#elif (UseSqlite)
using Microsoft.Data.Sqlite;
#endif
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
#if (UsePostgres)
using Npgsql;
#endif

namespace MyProject.Api.Features.Tenancy;

/// <summary>One of the app's databases: the main one, or an organization's own.</summary>
/// <param name="Name">The organization's database name, or null for the main database.</param>
internal sealed record TenantDatabase(string? Name)
{
    /// <summary>The app's database: accounts, organizations, settings, and the data of organizations without one of their own.</summary>
    public static readonly TenantDatabase Main = new((string?)null);
}

/// <summary>A database of one organization and how far its migrations are.</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="Database">Its database's name.</param>
/// <param name="Applied">Migrations applied to it.</param>
/// <param name="Pending">Migrations it still needs, oldest first.</param>
/// <param name="Error">Why it could not be read or migrated, or null.</param>
public sealed record TenantDatabaseStatus(Guid OrganizationId, string Database, int Applied, string[] Pending, string? Error);

/// <summary>
/// The databases of organizations that have their own. The main database (<c>ConnectionStrings:Default</c>)
/// keeps accounts, organizations, memberships and settings, which decide where everything else goes;
/// an organization's notes, files, audit history and idempotency records live in its database. Each
/// one sits on the server of <c>ConnectionStrings:Tenants</c>, or of the main database when that is
/// not set, and has every migration the main one has. See docs/tenancy.md.
/// </summary>
internal sealed partial class TenantDatabases(
    IOptions<DatabaseOptions> options,
    IConfiguration configuration,
    IServiceScopeFactory scopes,
    ILogger<TenantDatabases> logger)
{
    /// <summary>The connection string of the server that holds organizations' databases.</summary>
    public const string ConnectionStringName = "Tenants";

    // An organization's database never changes, so a lookup stays right for the life of the process.
    private readonly ConcurrentDictionary<Guid, TenantDatabase> _byOrganization = new();

    private string MainConnectionString => options.Value.ConnectionString!;

    private string ServerConnectionString => configuration.GetConnectionString(ConnectionStringName) is { Length: > 0 } server ? server : MainConnectionString;

    /// <summary>The name of a new organization's database: the main database's name and the organization's id.</summary>
    public string NameFor(Guid organizationId) => $"{Prefix()}_{organizationId:N}";

    /// <summary>The connection string of <paramref name="database"/>.</summary>
    public string ConnectionStringFor(TenantDatabase database)
    {
        if (database.Name is not { } name)
        {
            return MainConnectionString;
        }

#if (UsePostgres)
        return new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name }.ConnectionString;
#elif (UseSqlServer)
        return new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = name }.ConnectionString;
#else
        // A file next to the server's (or main) database file.
        var server = new SqliteConnectionStringBuilder(ServerConnectionString);
        var directory = Path.GetDirectoryName(Path.GetFullPath(server.DataSource)) ?? ".";
        return new SqliteConnectionStringBuilder(ServerConnectionString) { DataSource = Path.Combine(directory, $"{name}.db") }.ConnectionString;
#endif
    }

    /// <summary>The database of <paramref name="organizationId"/>. An organization that does not exist has none of its own.</summary>
    public async ValueTask<TenantDatabase> ForOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        if (_byOrganization.TryGetValue(organizationId, out var known))
        {
            return known;
        }

        // A scope of its own, with no organization, so the lookup reads the main database.
        await using var scope = scopes.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.AsNoTracking()
            .Where(organization => organization.Id == organizationId)
            .Select(organization => new { organization.DatabaseName })
            .FirstOrDefaultAsync(cancellationToken);
        return Remember(organizationId, found?.DatabaseName, found is not null);
    }

    /// <summary>The same as <see cref="ForOrganizationAsync"/>, for code that opens a connection synchronously.</summary>
    public TenantDatabase ForOrganization(Guid organizationId)
    {
        if (_byOrganization.TryGetValue(organizationId, out var known))
        {
            return known;
        }

        using var scope = scopes.CreateScope();
        var found = scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.AsNoTracking()
            .Where(organization => organization.Id == organizationId)
            .Select(organization => new { organization.DatabaseName })
            .FirstOrDefault();
        return Remember(organizationId, found?.DatabaseName, found is not null);
    }

    /// <summary>
    /// Creates an organization's database if it does not exist, and applies every migration it lacks.
    /// Safe to repeat: the app does it for each organization at startup when <c>Database:MigrateOnStartup</c> is on.
    /// </summary>
    public async Task MigrateAsync(TenantDatabase database, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await Open(scope.ServiceProvider, database).Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// Deletes an organization's database for good, when the organization is erased. Pooled
    /// connections to it are closed first, so the server lets it go. Safe to repeat, and safe to run
    /// twice at once.
    /// </summary>
    public async Task DropAsync(Guid organizationId, TenantDatabase database, CancellationToken cancellationToken)
    {
        if (database.Name is null)
        {
            throw new InvalidOperationException("The main database is never dropped.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = Open(scope.ServiceProvider, database);
#if (UsePostgres)
        await using (var connection = new NpgsqlConnection(ConnectionStringFor(database)))
        {
            NpgsqlConnection.ClearPool(connection);
        }
#elif (UseSqlServer)
        await using (var connection = new SqlConnection(ConnectionStringFor(database)))
        {
            SqlConnection.ClearPool(connection);
        }
#else
        await using (var connection = new SqliteConnection(ConnectionStringFor(database)))
        {
            SqliteConnection.ClearPool(connection);
        }
#endif
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.EnsureDeletedAsync(cancellationToken);
                break;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Another eraser (a second instance's cleanup loop, or a manual run) can drop the database
                // between the existence check and the drop. Gone is what this wanted.
                if (!await StillThereAsync(database, cancellationToken))
                {
                    LogDroppedElsewhere(logger, database.Name, exception);
                    break;
                }

                // Two drops at once can also deadlock (SQL Server picks one as the victim) while the
                // other is still dropping: try again, and the next look finds it gone or drops it.
                if (attempt == DropAttempts)
                {
                    throw;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);
            }
        }

        _byOrganization.TryRemove(organizationId, out _);
    }

    /// <summary>
    /// Migrates every organization's database, one after another. One that fails does not stop the
    /// others. A database that is gone is never made again: an organization's database is made before
    /// its row and dropped before its row is removed, so a listed organization without one is being
    /// erased, and migrating would bring back an empty database nothing removes.
    /// </summary>
    public async Task<IReadOnlyList<TenantDatabaseStatus>> MigrateAllAsync(CancellationToken cancellationToken)
    {
        foreach (var (organizationId, name) in await DedicatedAsync(cancellationToken))
        {
            var database = new TenantDatabase(name);
            try
            {
                if (!await ExistsAsync(database, cancellationToken))
                {
                    LogSkippedMissing(logger, organizationId);
                    continue;
                }

                await MigrateAsync(database, cancellationToken);
                if (!await OrganizationExistsAsync(organizationId, cancellationToken))
                {
                    // Erased while this ran, between the check and the migration: the migration may
                    // have made its database again, so drop what it made.
                    await DropAsync(organizationId, database, cancellationToken);
                }
            }
            catch (Exception exception) when (IsDatabaseError(exception))
            {
                LogMigrationFailed(logger, organizationId, exception);
            }
        }

        return await StatusAsync(cancellationToken);
    }

    /// <summary>Every organization's database and its migrations.</summary>
    public async Task<IReadOnlyList<TenantDatabaseStatus>> StatusAsync(CancellationToken cancellationToken)
    {
        var statuses = new List<TenantDatabaseStatus>();
        foreach (var (organizationId, name) in await DedicatedAsync(cancellationToken))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = Open(scope.ServiceProvider, new TenantDatabase(name));
            try
            {
                var applied = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
                var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
                statuses.Add(new TenantDatabaseStatus(organizationId, name, applied.Count(), [.. pending], null));
            }
            catch (Exception exception) when (IsDatabaseError(exception))
            {
                LogUnreachable(logger, organizationId, exception);
                statuses.Add(new TenantDatabaseStatus(organizationId, name, 0, [], "The database could not be reached. See the logs."));
            }
        }

        return statuses;
    }

    /// <summary>
    /// Runs <paramref name="work"/> once for each database, the main one first, each in a scope of its
    /// own whose <see cref="AppDbContext"/> talks to that database. For work that serves every
    /// organization at once, such as cleanup: inside, turn the tenant filter off by name as usual.
    /// A database dropped while this runs (its organization was being erased) is skipped.
    /// </summary>
    public async Task<List<T>> ForEachDatabaseAsync<T>(Func<IServiceProvider, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        List<TenantDatabase> databases = [TenantDatabase.Main, .. (await DedicatedAsync(cancellationToken)).Select(row => new TenantDatabase(row.Name))];
        var results = new List<T>(databases.Count);
        foreach (var database in databases)
        {
            await using var scope = scopes.CreateAsyncScope();
            Open(scope.ServiceProvider, database);
            try
            {
                results.Add(await work(scope.ServiceProvider, cancellationToken));
            }
            catch (Exception exception) when (database.Name is not null && exception is not OperationCanceledException)
            {
                if (await StillThereAsync(database, cancellationToken))
                {
                    throw;
                }

                LogSkippedGone(logger, database.Name, exception);
            }
        }

        return results;
    }

    /// <summary>Whether the server has <paramref name="database"/>. Asking never creates it.</summary>
    public async Task<bool> ExistsAsync(TenantDatabase database, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Open(scope.ServiceProvider, database).GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken);
    }

    private async Task<bool> OrganizationExistsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.AsNoTracking()
            .AnyAsync(organization => organization.Id == organizationId, cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="database"/> still exists with its tables, asked on a scope of its own.
    /// A database file that opening it made anew again holds no migrations, so it counts as gone.
    /// </summary>
    private async Task<bool> StillThereAsync(TenantDatabase database, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Open(scope.ServiceProvider, database);
        return await db.GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken)
            && (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any();
    }

    /// <summary>Points the scope, and its <see cref="AppDbContext"/>, at <paramref name="database"/>.</summary>
    private AppDbContext Open(IServiceProvider services, TenantDatabase database)
    {
        services.GetRequiredService<TenantContext>().UseDatabase(database);
        var db = services.GetRequiredService<AppDbContext>();
        db.Database.SetConnectionString(ConnectionStringFor(database));
        return db;
    }

    private async Task<List<(Guid OrganizationId, string Name)>> DedicatedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.AsNoTracking()
            .Where(organization => organization.DatabaseName != null)
            .OrderBy(organization => organization.CreatedAt).ThenBy(organization => organization.Id)
            .Select(organization => new { organization.Id, organization.DatabaseName })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.Id, row.DatabaseName!))];
    }

    private TenantDatabase Remember(Guid organizationId, string? name, bool exists)
    {
        var database = name is null ? TenantDatabase.Main : new TenantDatabase(name);
        // An id no organization has yet is not remembered: it may be one that is being made.
        return exists ? _byOrganization.GetOrAdd(organizationId, database) : database;
    }

    /// <summary>The main database's name, cut to letters, digits and underscores, short enough for every server's name limit.</summary>
    private string Prefix()
    {
#if (UsePostgres)
        var main = new NpgsqlConnectionStringBuilder(MainConnectionString).Database;
#elif (UseSqlServer)
        var main = new SqlConnectionStringBuilder(MainConnectionString).InitialCatalog;
#else
        var main = Path.GetFileNameWithoutExtension(new SqliteConnectionStringBuilder(MainConnectionString).DataSource);
#endif
        var prefix = new StringBuilder();
        foreach (var character in (main ?? "app").ToLowerInvariant())
        {
            if (prefix.Length == 24)
            {
                break;
            }

            prefix.Append(char.IsAsciiLetterOrDigit(character) ? character : '_');
        }

        return prefix.Length == 0 ? "app" : prefix.ToString();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not migrate the database of organization {OrganizationId}")]
    private static partial void LogMigrationFailed(ILogger logger, Guid organizationId, Exception exception);

    // SQL Server's provider wraps a failed connection (a database that was just dropped, say) in an
    // InvalidOperationException that suggests retries, so look one level in as well.
    private static bool IsDatabaseError(Exception exception) => exception is DbException || exception.InnerException is DbException;

    [LoggerMessage(Level = LogLevel.Information, Message = "Did not migrate the database of organization {OrganizationId}: it is gone, so the organization is being erased")]
    private static partial void LogSkippedMissing(ILogger logger, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped database {Database}: it was dropped while the work ran")]
    private static partial void LogSkippedGone(ILogger logger, string database, Exception exception);

    private const int DropAttempts = 3;

    [LoggerMessage(Level = LogLevel.Information, Message = "Database {Database} was already dropped by another run")]
    private static partial void LogDroppedElsewhere(ILogger logger, string database, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the migrations of organization {OrganizationId}'s database")]
    private static partial void LogUnreachable(ILogger logger, Guid organizationId, Exception exception);
}

/// <summary>
/// Sends an <see cref="AppDbContext"/> to the database of the organization its scope works for, as
/// each connection opens. Code never picks a database: naming the organization
/// (<see cref="TenantContext.Enter"/>) is enough, in a request or a job. Until a scope names one, its
/// context talks to the main database, which is where the organization is looked up.
/// </summary>
internal sealed class TenantConnectionInterceptor(TenantDatabases databases) : DbConnectionInterceptor
{
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (eventData.Context is AppDbContext { Tenant: var tenant } context)
        {
            Route(context, tenant.Database ?? (tenant.OrganizationId is { } organizationId ? databases.ForOrganization(organizationId) : null));
        }

        return result;
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is AppDbContext { Tenant: var tenant } context)
        {
            Route(context, tenant.Database ?? (tenant.OrganizationId is { } organizationId ? await databases.ForOrganizationAsync(organizationId, cancellationToken) : null));
        }

        return result;
    }

    private void Route(AppDbContext context, TenantDatabase? database)
    {
        if (database is null)
        {
            return;
        }

        var target = databases.ConnectionStringFor(database);
        if (!string.Equals(context.Database.GetConnectionString(), target, StringComparison.Ordinal))
        {
            context.Database.SetConnectionString(target);
        }
    }
}

/// <summary>
/// Accounts, organizations, memberships, invitations, settings and support sessions live in the main
/// database only. An organization's database has the same tables (it gets every migration), but empty,
/// so reading one there after <see cref="TenantContext.Enter"/> would quietly find nothing, and writing
/// one would put it where nobody looks. This stops such a command with an error that says what to do.
/// Migrations are let through: they create the tables everywhere.
/// </summary>
internal sealed class MainDatabaseGuard(TenantDatabases databases) : DbCommandInterceptor
{
    /// <summary>The app's entity types that live in the main database only, by name.</summary>
    private static readonly HashSet<string> _mainOnly = new(StringComparer.Ordinal)
    {
        "Organization", "OrganizationSettings", "Membership", "Invitation", "AccountDeletion",
#if (UseImpersonation)
        "ImpersonationSession",
#endif
#if (UseIdentity)
        "UserSession",
#endif
    };

    // Per model (one per context type): the quoted table names to look for in a command.
    private readonly ConcurrentDictionary<IModel, string[]> _tables = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    private void Check(DbCommand command, CommandEventData eventData)
    {
        if (eventData.CommandSource is CommandSource.Migrations || eventData.Context is not AppDbContext context)
        {
            return;
        }

        // The interceptor that routes the context has run by now: any database but the main one is an
        // organization's. Compared by database, not by the whole string: an open SQL Server connection
        // leaves out its password.
        var current = context.Database.GetConnectionString();
        if (current is null || string.Equals(DatabaseOf(current), DatabaseOf(databases.ConnectionStringFor(TenantDatabase.Main)), StringComparison.Ordinal))
        {
            return;
        }

        var tables = _tables.GetOrAdd(context.Model, Tables);
        var table = tables.FirstOrDefault(name => command.CommandText.Contains(name, StringComparison.Ordinal));
        if (table is not null)
        {
            throw new InvalidOperationException(
                $"{table} lives in the main database, but this scope works in an organization's own database (TenantContext.Enter), " +
                "where that table is empty. Read it before entering the organization, or in a scope of its own. See docs/tenancy.md.");
        }
    }

    private static string DatabaseOf(string connectionString) =>
#if (UsePostgres)
        new NpgsqlConnectionStringBuilder(connectionString).Database ?? "";
#elif (UseSqlServer)
        new SqlConnectionStringBuilder(connectionString).InitialCatalog;
#else
        Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
#endif

    private static string[] Tables(IModel model) =>
        [.. model.GetEntityTypes()
#if (UseIdentity)
            .Where(type => _mainOnly.Contains(type.ClrType.Name) && type.ClrType.Assembly == typeof(AppDbContext).Assembly
                || IsIdentity(type.ClrType))
#else
            .Where(type => _mainOnly.Contains(type.ClrType.Name) && type.ClrType.Assembly == typeof(AppDbContext).Assembly)
#endif
            .Select(type => type.GetTableName())
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
#if (UseSqlServer)
            .Select(name => $"[{name}]")];
#else
            .Select(name => $"\"{name}\"")];
#endif
#if (UseIdentity)

    /// <summary>ASP.NET Core Identity's users, roles, claims, logins and tokens.</summary>
    private static bool IsIdentity(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Namespace?.StartsWith("Microsoft.AspNetCore.Identity", StringComparison.Ordinal) == true)
            {
                return true;
            }
        }

        return false;
    }
#endif
}
