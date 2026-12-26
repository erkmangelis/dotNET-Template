using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Data;

internal static class DatabaseSetup
{
    /// <summary>PostgreSQL through EF Core, the background archive, and a readiness check on the database.</summary>
    public static WebApplicationBuilder AddDatabase(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        var connectionString = builder.Configuration.GetConnectionString("Database")
            ?? throw new InvalidOperationException("Set ConnectionStrings:Database (see .env.example).");
        builder.Services.AddDbContextFactory<ServerDbContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddSingleton<RoomArchive>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<RoomArchive>());
        builder.Services.AddHealthChecks().AddDbContextCheck<ServerDbContext>("database", tags: [Observability.ReadyTag]);
        return builder;
    }

    /// <summary>Applies pending migrations when <c>Database:MigrateOnStartup</c> is on.</summary>
    public static async Task MigrateDatabaseAsync(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value.MigrateOnStartup)
        {
            return;
        }

        await using var db = await app.Services.GetRequiredService<IDbContextFactory<ServerDbContext>>().CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }
}

/// <summary>Lets <c>dotnet ef</c> build the context without starting the server. The connection string is never used to connect.</summary>
internal sealed class ServerDbContextFactory : IDesignTimeDbContextFactory<ServerDbContext>
{
    public ServerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ServerDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
