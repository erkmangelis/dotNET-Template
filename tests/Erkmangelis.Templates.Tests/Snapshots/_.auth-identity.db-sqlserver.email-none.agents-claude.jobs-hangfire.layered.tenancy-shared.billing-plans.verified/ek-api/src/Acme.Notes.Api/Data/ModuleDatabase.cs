using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Data;

/// <summary>
/// A feature with tables of its own: its own context, migrations and migration history table, in the
/// app's database. Turning the feature on or off adds or removes its migrations without touching the
/// app's. Keep its entity configuration inside its context: <see cref="AppDbContext"/> picks up every
/// <see cref="IEntityTypeConfiguration{TEntity}"/> class in the assembly.
/// </summary>
/// <param name="ContextType">The feature's context, migrated after <see cref="AppDbContext"/> at startup.</param>
internal sealed record ModuleDatabase(Type ContextType)
{
    public static IServiceCollection Add<TContext>(IServiceCollection services, string historyTable)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>((provider, options) => options
            .UseAppDatabase(provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString, historyTable));
        services.AddSingleton(new ModuleDatabase(typeof(TContext)));
        return services;
    }
}

/// <summary>Lets <c>dotnet ef</c> create a feature context without starting the app, like <see cref="AppDbContextFactory"/>.</summary>
internal abstract class ModuleDbContextFactory<TContext>(string historyTable, Func<DbContextOptions<TContext>, TContext> create)
    : IDesignTimeDbContextFactory<TContext>
    where TContext : DbContext
{
    public TContext CreateDbContext(string[] args) =>
        create(new DbContextOptionsBuilder<TContext>().UseAppDatabase(AppDbContextFactory.ConnectionString, historyTable).Options);
}

