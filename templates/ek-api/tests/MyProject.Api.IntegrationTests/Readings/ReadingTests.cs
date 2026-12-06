using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MyProject.Api.IntegrationTests.Readings;

/// <summary>
/// Readings through the HTTP API, against TimescaleDB. Tests share the database, so each one uses
/// sensors of its own.
/// </summary>
public sealed class ReadingTests(ApiFactory api)
{
    /// <summary>Noon two days ago: recent, so the retention test never drops what other tests store.</summary>
    private static readonly DateTimeOffset _start = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddDays(-2).AddHours(12);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_batch_is_stored_once_even_when_it_is_sent_again()
    {
        using var client = await ClientAsync();
        var sensor = Sensor();
        var batch = new[] { Reading(sensor, 0, 20.5), Reading(sensor, 1, 21), Reading(sensor, 2, 21.5) };

        var first = await IngestAsync(client, batch);
        var again = await IngestAsync(client, batch);

        Assert.Equal(new IngestReadingsResponse(3, 3), first);
        Assert.Equal(new IngestReadingsResponse(3, 0), again);
        var stored = (await client.GetFromJsonAsync<List<ReadingResponse>>($"/v1/readings/{sensor}?{Range(0, 10)}", Token))!;
        Assert.Equal([20.5, 21, 21.5], stored.Select(reading => reading.Value));
        Assert.Equal(_start.AddMinutes(1), stored[1].Time);
    }

    [Fact]
    public async Task Buckets_hold_the_average_minimum_maximum_and_count_of_their_slice_of_time()
    {
        using var client = await ClientAsync();
        var sensor = Sensor();
        await IngestAsync(client, [Reading(sensor, 0, 1), Reading(sensor, 10, 3), Reading(sensor, 59, 8), Reading(sensor, 70, 5)]);

        var buckets = await client.GetFromJsonAsync<List<ReadingBucket>>($"/v1/readings/{sensor}/buckets?{Range(0, 120)}&bucketMinutes=60", Token);

        Assert.Equal(
            [new ReadingBucket(_start, 4, 1, 8, 3), new ReadingBucket(_start.AddHours(1), 5, 5, 5, 1)],
            buckets!.Select(bucket => bucket with { Bucket = bucket.Bucket.ToUniversalTime() }));
    }

    [Fact]
    public async Task Latest_answers_the_newest_reading_of_each_sensor()
    {
        using var client = await ClientAsync();
        var (first, second) = (Sensor(), Sensor());
        await IngestAsync(client, [Reading(first, 5, 1), Reading(first, 9, 2), Reading(second, 3, 7), Reading(first, 1, 3)]);

        var latest = await client.GetFromJsonAsync<List<ReadingResponse>>("/v1/readings/latest", Token);

        var mine = latest!.Where(reading => reading.SensorId == first || reading.SensorId == second).OrderBy(reading => reading.SensorId == second).ToList();
        Assert.Equal([2.0, 7.0], mine.Select(reading => reading.Value));
        Assert.Equal(_start.AddMinutes(9), mine[0].Time);
    }

    [Theory]
    [InlineData("from=2026-03-02T00:00:00Z&to=2026-03-01T00:00:00Z")]
    [InlineData("from=2026-01-01T00:00:00Z&to=2026-03-01T00:00:00Z")]
    [InlineData("to=2026-03-01T00:00:00Z")]
    public async Task A_backwards_too_long_or_open_range_is_refused(string range)
    {
        using var client = await ClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/v1/readings/{Sensor()}?{range}", Token)).StatusCode);
    }

    [Fact]
    public async Task An_empty_or_oversized_batch_is_refused()
    {
        using var client = await ClientAsync();
        var sensor = Sensor();
        var tooMany = Enumerable.Range(0, IngestReadingsRequest.MaxReadings + 1).Select(minute => Reading(sensor, minute, minute)).ToArray();

        var empty = await client.PostAsJsonAsync("/v1/readings", new { readings = Array.Empty<object>() }, Token);
        var oversized = await client.PostAsJsonAsync("/v1/readings", new { readings = tooMany }, Token);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
    }

    [Fact]
    public async Task Retention_drops_readings_older_than_the_retention_period()
    {
        using var client = await ClientAsync();
        var sensor = Sensor();
        var now = DateTimeOffset.UtcNow;
        await IngestAsync(client, [new { sensorId = sensor, time = now.AddDays(-200), value = 1.0 }, new { sensorId = sensor, time = now.AddMinutes(-5), value = 2.0 }]);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var retention = api.Services.GetServices<IHostedService>().OfType<ReadingsRetentionLoop>().Single();
            await retention.DropExpiredAsync(scope.ServiceProvider.GetRequiredService<ReadingsDbContext>(), Token);
        }

        await using var check = api.Services.CreateAsyncScope();
        var left = await check.ServiceProvider.GetRequiredService<ReadingsDbContext>().Readings
            .IgnoreQueryFilters().Where(reading => reading.SensorId == sensor).Select(reading => reading.Value).ToListAsync(Token);
        Assert.Equal([2.0], left);
    }
#if (UseTenancy)

    [Fact]
    public async Task Readings_of_another_organization_are_never_seen()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var sensor = Sensor();
        var stored = await alice.Client.PostInAsync(first.Id, "/v1/readings", new { readings = new[] { Reading(sensor, 0, 1) } });
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);

        var latest = await (await alice.Client.GetInAsync(second.Id, "/v1/readings/latest")).Content.ReadFromJsonAsync<List<ReadingResponse>>(Token);
        var range = await (await alice.Client.GetInAsync(second.Id, $"/v1/readings/{sensor}?{Range(0, 10)}")).Content.ReadFromJsonAsync<List<ReadingResponse>>(Token);
        var buckets = await (await alice.Client.GetInAsync(second.Id, $"/v1/readings/{sensor}/buckets?{Range(0, 10)}")).Content.ReadFromJsonAsync<List<ReadingBucket>>(Token);

        Assert.Empty(latest!);
        Assert.Empty(range!);
        Assert.Empty(buckets!);
        alice.Client.Dispose();
    }
#endif

    private static string Sensor() => $"sensor-{Guid.NewGuid():N}";

    private static object Reading(string sensor, int minute, double value) => new { sensorId = sensor, time = _start.AddMinutes(minute), value };

    /// <summary>A from/to query string, in minutes after the tests' start time.</summary>
    private static string Range(int fromMinute, int toMinute) =>
        $"from={Uri.EscapeDataString(_start.AddMinutes(fromMinute).ToString("O"))}&to={Uri.EscapeDataString(_start.AddMinutes(toMinute).ToString("O"))}";

    private static async Task<IngestReadingsResponse> IngestAsync(HttpClient client, object[] readings)
    {
        var response = await client.PostAsJsonAsync("/v1/readings", new { readings }, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IngestReadingsResponse>(Token))!;
    }

#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif
}
