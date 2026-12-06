using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MyProject.Api.IntegrationTests.Places;

/// <summary>
/// Places through the HTTP API, against PostGIS. Tests share the database, so each one works around
/// a random point of its own, far enough from the others' that their places never meet.
/// </summary>
public sealed class PlaceTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_place_keeps_its_latitude_and_longitude()
    {
        using var client = await ClientAsync();
        var (latitude, longitude) = Somewhere();

        var created = await CreateAsync(client, "Harbour", latitude, longitude);
        var read = await client.GetFromJsonAsync<PlaceResponse>($"/v1/places/{created.Id}", Token);

        Assert.Equal(latitude, read!.Latitude, 6);
        Assert.Equal(longitude, read.Longitude, 6);
    }

    [Fact]
    public async Task Nearby_finds_places_within_the_radius_nearest_first_with_distances_in_metres()
    {
        using var client = await ClientAsync();
        var (latitude, longitude) = Somewhere();
        // A thousandth of a degree of latitude is about 111 metres anywhere on earth.
        var near = await CreateAsync(client, "Near", latitude + 0.001, longitude);
        var nearer = await CreateAsync(client, "Nearer", latitude + 0.0005, longitude);
        await CreateAsync(client, "Far", latitude + 0.05, longitude);

        var nearby = (await client.GetFromJsonAsync<List<NearbyPlace>>(
            Url($"/v1/places/nearby?latitude={latitude}&longitude={longitude}&radiusMeters=500"), Token))!;

        Assert.Equal([nearer.Id, near.Id], nearby.Select(item => item.Place.Id));
        Assert.InRange(nearby[0].DistanceMeters, 50, 60);
        Assert.InRange(nearby[1].DistanceMeters, 105, 115);
    }

    [Fact]
    public async Task The_area_answers_geojson_with_longitude_first()
    {
        using var client = await ClientAsync();
        var (latitude, longitude) = Somewhere();
        var inside = await CreateAsync(client, "Inside", latitude, longitude);
        await CreateAsync(client, "Outside", latitude + 0.2, longitude);

        var response = await client.GetAsync(
            Url($"/v1/places/area?south={latitude - 0.1}&west={longitude - 0.1}&north={latitude + 0.1}&east={longitude + 0.1}"), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/geo+json", response.Content.Headers.ContentType?.MediaType);
        using var geoJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal("FeatureCollection", geoJson.RootElement.GetProperty("type").GetString());
        var feature = Assert.Single(geoJson.RootElement.GetProperty("features").EnumerateArray());
        Assert.Equal(inside.Id, feature.GetProperty("id").GetGuid());
        var coordinates = feature.GetProperty("geometry").GetProperty("coordinates");
        Assert.Equal(longitude, coordinates[0].GetDouble(), 6);
        Assert.Equal(latitude, coordinates[1].GetDouble(), 6);
    }

    [Fact]
    public async Task A_moved_place_is_found_at_its_new_spot_and_a_deleted_one_nowhere()
    {
        using var client = await ClientAsync();
        var (latitude, longitude) = Somewhere();
        var place = await CreateAsync(client, "Food truck", latitude, longitude);

        var moved = await client.PutAsJsonAsync($"/v1/places/{place.Id}", new { name = "Food truck", latitude = latitude + 0.1, longitude }, Token);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Empty((await NearbyAsync(client, latitude, longitude))!);
        Assert.Single((await NearbyAsync(client, latitude + 0.1, longitude))!);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/v1/places/{place.Id}", Token)).StatusCode);
        Assert.Empty((await NearbyAsync(client, latitude + 0.1, longitude))!);
    }

    [Theory]
    [InlineData("/v1/places/nearby?latitude=91&longitude=0")]
    [InlineData("/v1/places/nearby?latitude=0&longitude=0&radiusMeters=50001")]
    [InlineData("/v1/places/area?south=10&west=0&north=5&east=1")]
    [InlineData("/v1/places/area?south=0&west=170&north=1&east=-170")]
    public async Task Coordinates_off_the_map_or_a_backwards_area_are_refused(string url)
    {
        using var client = await ClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url, Token)).StatusCode);
    }
#if (UseTenancy)

    [Fact]
    public async Task Places_of_another_organization_are_never_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var (latitude, longitude) = Somewhere();
        var created = await alice.Client.PostInAsync(first.Id, "/v1/places", new { name = "First", latitude, longitude });
        var place = (await created.Content.ReadFromJsonAsync<PlaceResponse>(Token))!;

        var nearby = await alice.Client.GetInAsync(second.Id, Url($"/v1/places/nearby?latitude={latitude}&longitude={longitude}"));
        var direct = await alice.Client.GetInAsync(second.Id, $"/v1/places/{place.Id}");

        Assert.Empty((await nearby.Content.ReadFromJsonAsync<List<NearbyPlace>>(Token))!);
        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
        alice.Client.Dispose();
    }
#endif

    /// <summary>A random point between 60° south and 60° north, away from the poles and the 180th meridian.</summary>
    private static (double Latitude, double Longitude) Somewhere() =>
        (Math.Round((Random.Shared.NextDouble() * 120) - 60, 6), Math.Round((Random.Shared.NextDouble() * 340) - 170, 6));

    /// <summary>Numbers in URLs always with a dot, whatever the machine's culture (Turkish writes 1,5).</summary>
    private static string Url(FormattableString url) => FormattableString.Invariant(url);

    private static async Task<PlaceResponse> CreateAsync(HttpClient client, string name, double latitude, double longitude)
    {
        var response = await client.PostAsJsonAsync("/v1/places", new { name, latitude, longitude }, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlaceResponse>(Token))!;
    }

    private static Task<List<NearbyPlace>?> NearbyAsync(HttpClient client, double latitude, double longitude) =>
        client.GetFromJsonAsync<List<NearbyPlace>>(Url($"/v1/places/nearby?latitude={latitude}&longitude={longitude}&radiusMeters=100"), Token);

#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif
}
