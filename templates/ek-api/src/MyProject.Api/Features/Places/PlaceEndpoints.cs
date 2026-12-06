using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;

namespace MyProject.Api.Features.Places;

public sealed record CreatePlaceRequest
{
    [Required]
    [StringLength(Place.NameMaxLength, MinimumLength = 1)]
    public string Name { get; init; } = "";

    [Range(-90, 90)]
    public double Latitude { get; init; }

    [Range(-180, 180)]
    public double Longitude { get; init; }
}

/// <summary>Places within <see cref="RadiusMeters"/> of a point, nearest first.</summary>
public sealed record NearbyPlacesQuery
{
    [Required]
    [Range(-90, 90)]
    public double? Latitude { get; init; }

    [Required]
    [Range(-180, 180)]
    public double? Longitude { get; init; }

    /// <summary>How far to look, in metres. Nullable only so the query string may leave it out.</summary>
    [Range(1, PlaceEndpoints.MaxRadiusMeters)]
    public int? RadiusMeters { get; init; }

    [Range(1, Paging.MaxPageSize)]
    public int? Limit { get; init; }
}

/// <summary>A map's visible area: everything between two latitudes and two longitudes.</summary>
public sealed record PlacesInAreaQuery : IValidatableObject
{
    [Required]
    [Range(-90, 90)]
    public double? South { get; init; }

    [Required]
    [Range(-180, 180)]
    public double? West { get; init; }

    [Required]
    [Range(-90, 90)]
    public double? North { get; init; }

    [Required]
    [Range(-180, 180)]
    public double? East { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (South >= North)
        {
            yield return new ValidationResult("South must be below north.", [nameof(South), nameof(North)]);
        }

        // An area across the 180th meridian would be two boxes; ask for each side separately.
        if (West >= East)
        {
            yield return new ValidationResult("West must be left of east.", [nameof(West), nameof(East)]);
        }
    }
}

public sealed record PlaceResponse(Guid Id, string Name, double Latitude, double Longitude, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static PlaceResponse From(Place place) => new(place.Id, place.Name, place.Location.Y, place.Location.X, place.CreatedAt, place.UpdatedAt);
}

/// <param name="Place">The place.</param>
/// <param name="DistanceMeters">How far it is from the point asked about, along the earth's surface.</param>
public sealed record NearbyPlace(PlaceResponse Place, double DistanceMeters);

/// <summary>A GeoJSON FeatureCollection (RFC 7946) of places, which map libraries draw as they are.</summary>
public sealed record PlaceGeoJson(IReadOnlyList<PlaceFeature> Features)
{
    public string Type => "FeatureCollection";
}

public sealed record PlaceFeature(Guid Id, PointGeometry Geometry, PlaceProperties Properties)
{
    public string Type => "Feature";
}

/// <summary>A GeoJSON point. Coordinates are longitude first, then latitude.</summary>
public sealed record PointGeometry(double[] Coordinates)
{
    public string Type => "Point";
}

public sealed record PlaceProperties(string Name);

internal static class PlaceEndpoints
{
    public const int MaxRadiusMeters = 50_000;
    public const int DefaultRadiusMeters = 1_000;

    /// <summary>The most places an area answer holds. Zoom in for more.</summary>
    public const int MaxPlacesInArea = 1_000;

    // Every point the API builds is in WGS 84, the same SRID as the column; PostGIS refuses to compare others.
    private static readonly GeometryFactory _geometry = NetTopologySuite.NtsGeometryServices.Instance.CreateGeometryFactory(PlacesDbContext.Srid);

    public static WebApplicationBuilder AddPlaces(this WebApplicationBuilder builder)
    {
        builder.Services.AddDbContext<PlacesDbContext>((provider, options) => PlacesDatabase
            .Use(options, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)
            .AddInterceptors(provider.GetRequiredService<AuditableEntityInterceptor>()));
        builder.Services.AddSingleton(new ModuleDatabase(typeof(PlacesDbContext)));
#if (UseTenancy)
        builder.Services.AddScoped<IOrganizationData, PlaceData>();
#endif
        return builder;
    }

    public static IEndpointRouteBuilder MapPlaceEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseTenancy && UseAuth)
        var places = routes.MapGroup("/places").WithTags("Places").RequireOrganization().RequireAuthorization();
#elif (UseAuth)
        var places = routes.MapGroup("/places").WithTags("Places").RequireAuthorization();
#else
        var places = routes.MapGroup("/places").WithTags("Places");
#endif
        places.MapPost("/", CreateAsync).WithName("CreatePlace").WithSummary("Add a place at a latitude and longitude");
        places.MapGet("/{id:guid}", GetAsync).WithName("GetPlace").WithSummary("Get a place");
        places.MapPut("/{id:guid}", UpdateAsync).WithName("UpdatePlace").WithSummary("Rename or move a place");
        places.MapDelete("/{id:guid}", DeleteAsync).WithName("DeletePlace").WithSummary("Delete a place");
        places.MapGet("/nearby", NearbyAsync).WithName("ListNearbyPlaces").WithSummary("Places within a radius of a point, nearest first, with their distance in metres");
        places.MapGet("/area", InAreaAsync).Produces<PlaceGeoJson>(StatusCodes.Status200OK, "application/geo+json").WithName("ListPlacesInArea").WithSummary("Places inside a map area, as GeoJSON");
        return routes;
    }

    /// <summary>A point from a latitude and a longitude. Note the order: GeoJSON and PostGIS put longitude (X) first.</summary>
    internal static Point PointAt(double latitude, double longitude) => _geometry.CreatePoint(new Coordinate(longitude, latitude));

    private static async Task<Created<PlaceResponse>> CreateAsync(CreatePlaceRequest request, PlacesDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var place = new Place { Id = Guid.CreateVersion7(time.GetUtcNow()), Name = request.Name.Trim(), Location = PointAt(request.Latitude, request.Longitude) };
        db.Places.Add(place);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/places/{place.Id}", PlaceResponse.From(place));
    }

    private static async Task<Results<Ok<PlaceResponse>, NotFound>> GetAsync(Guid id, PlacesDbContext db, CancellationToken cancellationToken) =>
        await db.Places.AsNoTracking().FirstOrDefaultAsync(place => place.Id == id, cancellationToken) is { } place
            ? TypedResults.Ok(PlaceResponse.From(place))
            : TypedResults.NotFound();

    private static async Task<Results<Ok<PlaceResponse>, NotFound>> UpdateAsync(Guid id, CreatePlaceRequest request, PlacesDbContext db, CancellationToken cancellationToken)
    {
        if (await db.Places.FirstOrDefaultAsync(place => place.Id == id, cancellationToken) is not { } place)
        {
            return TypedResults.NotFound();
        }

        place.Name = request.Name.Trim();
        place.Location = PointAt(request.Latitude, request.Longitude);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(PlaceResponse.From(place));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, PlacesDbContext db, CancellationToken cancellationToken) =>
        await db.Places.Where(place => place.Id == id).ExecuteDeleteAsync(cancellationToken) == 0 ? TypedResults.NotFound() : TypedResults.NoContent();

    private static async Task<Ok<List<NearbyPlace>>> NearbyAsync([AsParameters] NearbyPlacesQuery query, PlacesDbContext db, CancellationToken cancellationToken)
    {
        var point = PointAt(query.Latitude!.Value, query.Longitude!.Value);
        double radius = query.RadiusMeters ?? DefaultRadiusMeters;

        // ST_DWithin uses the GiST index to find candidates; ST_Distance then orders the few it found.
        // On geography both measure in metres along the earth, not in degrees.
        var nearby = await db.Places.AsNoTracking()
            .Where(place => place.Location.IsWithinDistance(point, radius))
            .Select(place => new { Place = place, Distance = place.Location.Distance(point) })
            .OrderBy(row => row.Distance).ThenBy(row => row.Place.Id)
            .Take(query.Limit ?? Paging.DefaultPageSize)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(nearby.Select(row => new NearbyPlace(PlaceResponse.From(row.Place), Math.Round(row.Distance, 1))).ToList());
    }

    private static async Task<JsonHttpResult<PlaceGeoJson>> InAreaAsync([AsParameters] PlacesInAreaQuery query, PlacesDbContext db, CancellationToken cancellationToken)
    {
        var area = _geometry.ToGeometry(new Envelope(query.West!.Value, query.East!.Value, query.South!.Value, query.North!.Value));
        var places = await db.Places.AsNoTracking()
            .Where(place => place.Location.Intersects(area))
            .OrderBy(place => place.Id)
            .Take(MaxPlacesInArea)
            .ToListAsync(cancellationToken);

        // Served as GeoJSON's own media type, so map libraries recognise it.
        return TypedResults.Json(
            new PlaceGeoJson([.. places.Select(place => new PlaceFeature(place.Id, new PointGeometry([place.Location.X, place.Location.Y]), new PlaceProperties(place.Name)))]),
            contentType: "application/geo+json");
    }
}
#if (UseTenancy)

/// <summary>Places live in their own context, so an organization's export and deletion reach them here.</summary>
internal sealed class PlaceData(PlacesDbContext db) : IOrganizationData
{
    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var places = await db.Places.AsNoTracking()
            .IgnoreQueryFilters([TenantFilter.Name])
            .Where(place => place.OrganizationId == organizationId)
            .OrderBy(place => place.CreatedAt)
            .ToListAsync(cancellationToken);
        await archive.WriteJsonAsync("places.json", places.Select(PlaceResponse.From).ToList(), cancellationToken);
    }

    public Task EraseAsync(Guid organizationId, CancellationToken cancellationToken) =>
        db.Places.IgnoreQueryFilters([TenantFilter.Name]).Where(place => place.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
}
#endif
