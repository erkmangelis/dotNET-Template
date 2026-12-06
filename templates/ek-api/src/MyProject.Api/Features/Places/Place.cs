using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using NetTopologySuite.Geometries;

namespace MyProject.Api.Features.Places;

/// <summary>The geospatial example: a named point on the map, such as a depot, a customer or a charging station.</summary>
#if (UseTenancy)
internal sealed class Place : IRecordMetadata, ITenantOwned
#else
internal sealed class Place : IRecordMetadata
#endif
{
    public const int NameMaxLength = 200;

    public Guid Id { get; init; }
#if (UseTenancy)

    public Guid OrganizationId { get; set; }
#endif

    public required string Name { get; set; }

    /// <summary>
    /// Where it is: longitude as X, latitude as Y, in WGS 84 (SRID 4326, the GPS coordinate system).
    /// Stored as PostGIS <c>geography</c>, so distances come out in metres on the curved earth.
    /// </summary>
    public required Point Location { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
#if (UseAuth)

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
#endif
}

/// <summary>The places table. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>).</summary>
#if (UseTenancy)
internal sealed class PlacesDbContext(DbContextOptions<PlacesDbContext> options, ITenantContext tenant) : DbContext(options), ITenantDbContext
#else
internal sealed class PlacesDbContext(DbContextOptions<PlacesDbContext> options) : DbContext(options)
#endif
{
    public const string HistoryTable = "__EFMigrationsHistory_Places";

    /// <summary>WGS 84, the coordinate system of GPS and of every latitude and longitude in the API.</summary>
    public const int Srid = 4326;

    public DbSet<Place> Places => Set<Place>();
#if (UseTenancy)

    public Guid? OrganizationId => tenant.OrganizationId;
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Migrations run CREATE EXTENSION postgis; the database image must ship PostGIS.
        modelBuilder.HasPostgresExtension("postgis");
        modelBuilder.Entity<Place>(place =>
        {
            place.ToTable("Places");
            place.Property(item => item.Id).ValueGeneratedNever();
            place.Property(item => item.Name).HasMaxLength(Place.NameMaxLength);
            place.Property(item => item.Location).HasColumnType($"geography (point, {Srid})");
#if (UseAuth)
            place.Property(item => item.CreatedBy).HasMaxLength(450);
            place.Property(item => item.UpdatedBy).HasMaxLength(450);
#endif
            // GiST is the spatial index: "within this distance" and "inside this area" read only nearby rows.
            place.HasIndex(item => item.Location).HasMethod("GIST");
#if (UseTenancy)
            place.HasIndex(item => item.OrganizationId);

            // Like every tenant-owned table (see AppDbContext): no organization named, no rows.
            place.HasQueryFilter(TenantFilter.Name, item => item.OrganizationId == OrganizationId);
#endif
        });
    }
}

/// <summary>Points with the PostGIS plugin, in one place for the app and <c>dotnet ef</c>.</summary>
internal static class PlacesDatabase
{
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string? connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql
            .MigrationsHistoryTable(PlacesDbContext.HistoryTable)
            // Maps NetTopologySuite's Point to PostGIS and translates its methods (Distance, IsWithinDistance, Intersects) to SQL.
            .UseNetTopologySuite());
}

internal sealed class PlacesDbContextFactory : IDesignTimeDbContextFactory<PlacesDbContext>
{
    public PlacesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PlacesDbContext>();
        PlacesDatabase.Use(options, AppDbContextFactory.ConnectionString);
#if (UseTenancy)
        return new PlacesDbContext(options.Options, new TenantContext());
#else
        return new PlacesDbContext(options.Options);
#endif
    }
}
