using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Files;

// The orphan sweep counts every object as old enough, so it would delete the content and thumbnails
// of uploads that other tests have written but not yet recorded. These tests run alone.
[Collection(nameof(FileCleanupTests))]
public sealed class FileCleanupTests(ApiFactory api)
{
    [Fact]
    public async Task An_object_no_record_points_to_is_removed_and_a_recorded_one_is_kept()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
#if (UseAuth)
        using var client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
        using var client = api.CreateClient();
#endif
        var kept = await TestFiles.UploadOkAsync(client, "kept"u8.ToArray(), "kept.txt");
        var orphan = ObjectKeys.Content(Guid.CreateVersion7());
        var stranger = "files/not-a-file-id";
        await using var scope = api.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
        foreach (var key in new[] { orphan, stranger })
        {
            using var content = new MemoryStream("left behind"u8.ToArray());
            await storage.PutAsync(key, content, "text/plain", cancellationToken);
        }

        // Counts everything written so far as old enough.
        await scope.ServiceProvider.GetRequiredService<FileJanitor>().RemoveOrphansAsync(DateTimeOffset.UtcNow.AddMinutes(1), cancellationToken);

        Assert.Null(await storage.GetSizeAsync(orphan, cancellationToken));
        Assert.Null(await storage.GetSizeAsync(stranger, cancellationToken));
        Assert.NotNull(await storage.GetSizeAsync(ObjectKeys.Content(kept.Id), cancellationToken));
    }

#if (UseTenantDatabases)
    [Fact]
    public async Task A_file_recorded_in_an_organizations_own_database_is_no_orphan()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = (await TestUsers.SignInNewUserAsync(api)).Client;
        var organization = await client.CreateOrganizationAsync();
        client.DefaultRequestHeaders.Add(TenantResolution.HeaderName, organization.Id.ToString());
        var file = await TestFiles.UploadOkAsync(client, "own database"u8.ToArray(), "own.txt");

        // Its record is not in the main database: the sweep must look in every database.
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FileJanitor>().RunAsync(TimeSpan.FromMinutes(-1), cancellationToken);

        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IObjectStorage>().GetSizeAsync(ObjectKeys.Content(file.Id), cancellationToken));
    }

#endif
    [Fact]
    public async Task An_expired_file_is_removed_with_its_content()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
#if (UseAuth)
        using var client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
        using var client = api.CreateClient();
#endif
        var file = await TestFiles.UploadOkAsync(client, TestFiles.Png(), "expired.png", temporary: true);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Only this test's file is moved into the past, so other tests' files are left alone.
#if (UseTenancy)
        // This scope names no organization, so the tenant filter goes too.
        var row = await db.Files.IgnoreQueryFilters([TenantFilter.Name]).SingleAsync(stored => stored.Id == file.Id, cancellationToken);
#else
        var row = await db.Files.SingleAsync(stored => stored.Id == file.Id, cancellationToken);
#endif
        row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync(cancellationToken);

        await scope.ServiceProvider.GetRequiredService<FileJanitor>().RemoveExpiredAsync(cancellationToken);

#if (UseTenancy)
        Assert.False(await db.Files.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(stored => stored.Id == file.Id, cancellationToken));
#else
        Assert.False(await db.Files.AnyAsync(stored => stored.Id == file.Id, cancellationToken));
#endif
        var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
        Assert.Null(await storage.GetSizeAsync(ObjectKeys.Content(file.Id), cancellationToken));
        Assert.Null(await storage.GetSizeAsync(ObjectKeys.Thumbnail(file.Id), cancellationToken));
    }
}

[CollectionDefinition(nameof(FileCleanupTests), DisableParallelization = true)]
public sealed class FileCleanupRunsAlone;
