using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Data;

internal static class DatabaseSetup
{
    public static WebApplicationBuilder AddDatabase(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .Configure<IConfiguration>((options, configuration) =>
                options.ConnectionString ??= configuration.GetConnectionString("Default"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddSingleton<AuditableEntityInterceptor>();
#if (UseTenancy)
        // Here rather than with the organization endpoints, so the worker's contexts get it too.
        builder.Services.AddScoped<TenantContext>();
        builder.Services.AddScoped<ITenantContext>(services => services.GetRequiredService<TenantContext>());
#endif
        builder.Services.AddDbContext<AppDbContext>((services, options) => options
            .UseAppDatabase(services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)
            .AddInterceptors(services.GetRequiredService<AuditableEntityInterceptor>()));

        builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>(tags: [Observability.ReadyTag]);
        builder.Services.AddScoped<AuditLog>();
        builder.Services.AddScoped<DevelopmentSeeder>();

        return builder;
    }

    /// <summary>The database provider, in one place for the app and <see cref="AppDbContextFactory"/>.</summary>
#if (UseNotifications || UseWebhooks)
    /// <param name="options">The context's options.</param>
    /// <param name="connectionString">The app's database.</param>
    /// <param name="migrationsHistoryTable">A feature context's own history table; null for the app's.</param>
    public static TBuilder UseAppDatabase<TBuilder>(this TBuilder options, string? connectionString, string? migrationsHistoryTable = null)
        where TBuilder : DbContextOptionsBuilder
    {
#if (UsePostgres)
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(migrationsHistoryTable ?? "__EFMigrationsHistory"));
#elif (UseSqlServer)
        options.UseSqlServer(connectionString, sqlServer => sqlServer.MigrationsHistoryTable(migrationsHistoryTable ?? "__EFMigrationsHistory"));
#else
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsHistoryTable(migrationsHistoryTable ?? "__EFMigrationsHistory"));
#endif
        return options;
    }
#else
    public static TBuilder UseAppDatabase<TBuilder>(this TBuilder options, string? connectionString)
        where TBuilder : DbContextOptionsBuilder
    {
#if (UsePostgres)
        options.UseNpgsql(connectionString);
#elif (UseSqlServer)
        options.UseSqlServer(connectionString);
#else
        options.UseSqlite(connectionString);
#endif
        return options;
    }
#endif

    /// <summary>Applies migrations and development seed data when the settings ask for it.</summary>
    public static async Task PrepareDatabaseAsync(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.MigrateOnStartup && !options.SeedDevelopmentData)
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        if (options.MigrateOnStartup)
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
#if (UseNotifications || UseWebhooks)
            foreach (var module in scope.ServiceProvider.GetServices<ModuleDatabase>())
            {
                await ((DbContext)scope.ServiceProvider.GetRequiredService(module.ContextType)).Database.MigrateAsync();
            }
#endif
        }

        if (options.SeedDevelopmentData && app.Environment.IsDevelopment())
        {
            await scope.ServiceProvider.GetRequiredService<DevelopmentSeeder>().SeedAsync(CancellationToken.None);
        }
    }
}
