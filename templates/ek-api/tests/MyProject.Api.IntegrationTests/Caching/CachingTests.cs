#if (UseNotes)
using System.Net;
using System.Net.Http.Json;
#endif
#if (!UseNotes)
using Microsoft.Extensions.Caching.Hybrid;
#endif
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Caching;

public sealed class CachingTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

#if (UseAuth)
    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    public ValueTask InitializeAsync()
    {
        _client = api.CreateClient();
        return ValueTask.CompletedTask;
    }
#endif

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

#if (UseNotes)
    [Fact]
    public async Task A_read_note_is_served_from_the_cache()
    {
        var note = await CreateAsync();
        await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);

        // Changed behind the endpoints' back, so nothing removes the cached copy.
        await using (var scope = api.Services.CreateAsyncScope())
        {
#if (UseTenancy)
            var store = scope.ServiceProvider.ForOrganization(await _client.PersonalOrganizationIdAsync()).GetRequiredService<INoteStore>();
#else
            var store = scope.ServiceProvider.GetRequiredService<INoteStore>();
#endif
            var stored = await store.FindAsync(note.Id, TestContext.Current.CancellationToken);
            stored!.Title = $"Changed {Guid.NewGuid():N}";
            Assert.Equal(NoteSaveResult.Saved, await store.TryUpdateAsync(stored, TestContext.Current.CancellationToken));
        }

        var read = await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);
        Assert.Equal(note.Title, read!.Title);
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task An_update_through_the_api_is_read_back_at_once()
    {
        var note = await CreateAsync();
        await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);
        var title = $"Updated {Guid.NewGuid():N}";

        var updated = await _client.PutAsJsonAsync($"/v1/notes/{note.Id}", new { title, version = note.Version }, TestContext.Current.CancellationToken);
        updated.EnsureSuccessStatusCode();

        var read = await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);
        Assert.Equal(title, read!.Title);
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task A_deleted_note_is_not_served_from_the_cache()
    {
        var note = await CreateAsync();
        await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);

        (await _client.DeleteAsync($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var response = await _client.GetAsync($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task A_cached_note_stays_hidden_from_other_users()
    {
        var note = await CreateAsync();
        await _client.GetFromJsonAsync<NoteResponse>($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);
        using var other = (await TestUsers.SignInNewUserAsync(api)).Client;

        var response = await other.GetAsync($"/v1/notes/{note.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
#endif
#endif

#if (!UseNotes)
    [Fact]
    public async Task A_cached_value_is_made_once_until_it_is_removed()
    {
        using var scope = api.Services.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<HybridCache>();
        var key = $"test:{Guid.NewGuid():N}";
        var made = 0;
        ValueTask<int> MakeAsync(CancellationToken _) => ValueTask.FromResult(++made);
        // In memory only: this checks the cache's contract in the app, not the timing of a shared
        // second level, which other instances fill too.
        var local = new HybridCacheEntryOptions { Flags = HybridCacheEntryFlags.DisableDistributedCache };

        await cache.GetOrCreateAsync(key, MakeAsync, local, cancellationToken: TestContext.Current.CancellationToken);
        var cached = await cache.GetOrCreateAsync(key, MakeAsync, local, cancellationToken: TestContext.Current.CancellationToken);
        await cache.RemoveAsync(key, TestContext.Current.CancellationToken);
        var remade = await cache.GetOrCreateAsync(key, MakeAsync, local, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((1, 2), (cached, remade));
    }

#endif
    [Fact]
    public async Task The_openapi_document_is_output_cached()
    {
        await using var factory = api.WithWebHostBuilder(builder => builder.UseSetting("Api:ExposeOpenApi", "true"));
        using var client = factory.CreateClient();

        var first = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        var second = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        first.EnsureSuccessStatusCode();
        Assert.Null(first.Headers.Age);
        // Age is set only on a response served from the output cache.
        Assert.NotNull(second.Headers.Age);
        Assert.Equal(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
#if (UseNotes)

    private async Task<NoteResponse> CreateAsync()
    {
        var created = await _client.PostAsJsonAsync("/v1/notes", new { title = $"Cached {Guid.NewGuid():N}" }, TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<NoteResponse>(TestContext.Current.CancellationToken))!;
    }
#endif
}
