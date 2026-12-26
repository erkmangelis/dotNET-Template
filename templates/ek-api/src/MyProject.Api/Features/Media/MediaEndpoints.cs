#if (UseAuth)
using System.Security.Claims;
#endif
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Media;

internal static class MediaEndpoints
{
    /// <summary>The API's part: the endpoints, playback links and the cleanup schedule. Jobs run where <see cref="AddMediaProcessing"/> is called too.</summary>
    public static WebApplicationBuilder AddMedia(this WebApplicationBuilder builder)
    {
        builder.AddMediaProcessing();
        builder.Services.AddDataProtection();
        builder.Services.AddScoped<MediaPlayback>();
        builder.Services.AddRecurringJob<MediaCleanupJob>(MediaCleanupJob.Name, MediaCleanupJob.Cron);
#if (UseTenancy)
        builder.Services.AddScoped<IOrganizationData, MediaData>();
#endif
        return builder;
    }

    /// <summary>What running <see cref="ProcessMediaJob"/> needs: the settings, the media table, ffmpeg and the gate. Called by the API and the worker.</summary>
    public static WebApplicationBuilder AddMediaProcessing(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<MediaOptions>()
            .BindConfiguration(MediaOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        ModuleDatabase.Add<MediaDbContext>(builder.Services, MediaDbContext.HistoryTable);
        builder.Services.AddSingleton<MediaGate>();
        builder.Services.AddScoped<ProcessMediaJob>();
        builder.Services.AddScoped<MediaCleanupJob>();
        return builder;
    }

    public static RouteGroupBuilder MapMediaEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseTenancy)
        var group = routes.MapGroup("/media").WithTags("Media").RequireOrganization();
#else
        var group = routes.MapGroup("/media").WithTags("Media");
#endif
#if (UseAuth)
        // The same rights as the files they are made from.
        var read = group.MapGroup("").RequireAuthorization(FilePolicies.Read);
        var write = group.MapGroup("").RequireAuthorization(FilePolicies.Write);
#else
        var read = group;
        var write = group;
#endif
        write.MapPost("/", CreateAsync).WithName("CreateMedia").WithSummary("Convert an uploaded video or audio file in the background");
        read.MapGet("/{id:guid}", GetAsync).WithName("GetMedia").WithSummary("Get a conversion's status, and links to play it once it is ready");
        write.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteMedia").WithSummary("Delete a conversion's outputs (the file stays)");
        return group;
    }

    /// <summary>
    /// The HLS playlists, outside the versioned group: a player follows the links in a playlist and
    /// sends no sign-in header, so the token in the link is the check. It names one media and expires.
    /// </summary>
    public static IEndpointConventionBuilder MapMediaPlaylists(this IEndpointRouteBuilder routes)
    {
        var playlists = routes.MapGet("/media-playlists/{id:guid}/{*path}", PlaylistAsync)
            .WithTags("Media")
            .WithName("GetMediaPlaylist")
            .WithSummary("An HLS playlist of a ready video, for the link in its media response")
            .ExcludeFromDescription();
#if (UseAuth)
        playlists.AllowAnonymous();
#endif
        return playlists;
    }

    private static async Task<Results<Accepted<MediaResponse>, Ok<MediaResponse>, NotFound, ProblemHttpResult>> CreateAsync(
        CreateMediaRequest request,
        HttpContext http,
        AppDbContext db,
        MediaDbContext media,
        IJobQueue jobs,
#if (UseTenancy)
        ITenantContext tenant,
#endif
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        TimeProvider time,
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var file = await VisibleFiles(db, user).AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.FileId, cancellationToken);
#else
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.FileId, cancellationToken);
#endif
        if (file is null)
        {
            return TypedResults.NotFound();
        }

        if (file.Status != FileStatus.Available || !FileSignatures.IsMedia(file.ContentType))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Not a media file", detail: "Only an available video or audio file can be converted.");
        }

        // Asking twice for the same file gives the conversion already made or running.
        var existing = await media.Assets.AsNoTracking()
            .Where(item => item.FileId == file.Id && item.Status != MediaStatus.Failed)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return TypedResults.Ok(MediaResponse.From(existing));
        }

        var now = time.GetUtcNow();
        var asset = new MediaAsset
        {
            Id = Guid.CreateVersion7(now),
            FileId = file.Id,
#if (UseAuth)
            OwnerId = user.GetUserId(),
#endif
#if (UseTenancy)
            OrganizationId = tenant.OrganizationId!.Value,
#endif
            Status = MediaStatus.Queued,
            CreatedAt = now,
            UpdatedAt = now,
        };
        media.Assets.Add(asset);
        await media.SaveChangesAsync(cancellationToken);
#if (UseTenancy)
        await jobs.EnqueueAsync<ProcessMediaJob, ProcessMedia>(new ProcessMedia(asset.Id, tenant.OrganizationId!.Value), cancellationToken);
#else
        await jobs.EnqueueAsync<ProcessMediaJob, ProcessMedia>(new ProcessMedia(asset.Id), cancellationToken);
#endif
        return TypedResults.Accepted(ApiVersions.PathFor(http, $"media/{asset.Id}"), MediaResponse.From(asset));
    }

    private static async Task<Results<Ok<MediaResponse>, NotFound>> GetAsync(
        Guid id,
        HttpContext http,
        AppDbContext db,
        MediaDbContext media,
        MediaPlayback playback,
        IOptions<MediaOptions> options,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        TimeProvider time,
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var asset = await FindAsync(db, media, user, id, cancellationToken);
#else
        var asset = await FindAsync(db, media, id, cancellationToken);
#endif
        if (asset is null)
        {
            return TypedResults.NotFound();
        }

        if (asset.Status != MediaStatus.Ready)
        {
            return TypedResults.Ok(MediaResponse.From(asset));
        }

        var expiresAt = time.GetUtcNow().AddMinutes(options.Value.LinkMinutes);
        MediaLinks links;
        if (asset.Kind == MediaKind.Video)
        {
            var playlist = new UriBuilder(http.Request.Scheme, http.Request.Host.Host, http.Request.Host.Port ?? -1, $"{http.Request.PathBase}/media-playlists/{asset.Id}/master.m3u8")
            {
                Query = $"token={Uri.EscapeDataString(playback.CreateToken(asset.Id))}",
            };
            links = new MediaLinks(playlist.Uri, await playback.LinkAsync(asset.Id, MediaKeys.Mp4), await playback.LinkAsync(asset.Id, MediaKeys.Poster), Audio: null, expiresAt);
        }
        else
        {
            links = new MediaLinks(Hls: null, Mp4: null, Poster: null, await playback.LinkAsync(asset.Id, MediaKeys.Audio), expiresAt);
        }

        return TypedResults.Ok(MediaResponse.From(asset, links));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAsync(
        Guid id,
        AppDbContext db,
        MediaDbContext media,
        IObjectStorage storage,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var asset = await FindAsync(db, media, user, id, cancellationToken);
#else
        var asset = await FindAsync(db, media, id, cancellationToken);
#endif
        if (asset is null)
        {
            return TypedResults.NotFound();
        }

        // The outputs first: a row without outputs is harmless, outputs without a row would never be found.
        await MediaCleanupJob.DeleteOutputsAsync(storage, asset.Id, cancellationToken);
        await media.Assets.Where(item => item.Id == asset.Id).ExecuteDeleteAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<ContentHttpResult, NotFound>> PlaylistAsync(
        Guid id,
        string path,
        string? token,
        HttpContext http,
        MediaDbContext media,
        MediaPlayback playback,
        CancellationToken cancellationToken)
    {
        if (!MediaPlayback.IsPlaylist(path) || !playback.IsValid(token, id)
            || !await media.Assets.AnyAsync(item => item.Id == id && item.Status == MediaStatus.Ready, cancellationToken)
            || await playback.PlaylistAsync(id, path, token!, cancellationToken) is not { } playlist)
        {
            return TypedResults.NotFound();
        }

        // The segment links in it expire: players must ask again rather than keep a copy.
        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Text(playlist, MediaKeys.ContentType(path));
    }
#if (UseAuth)

    /// <summary>The caller's files, as Files shows them: another user's file, and its media, are not found.</summary>
    private static IQueryable<StoredFile> VisibleFiles(AppDbContext db, ClaimsPrincipal user)
    {
        var userId = user.GetUserId();
        return db.Files.Where(file => file.OwnerId == userId);
    }

    /// <summary>A media whose file the caller can see.</summary>
    private static async Task<MediaAsset?> FindAsync(AppDbContext db, MediaDbContext media, ClaimsPrincipal user, Guid id, CancellationToken cancellationToken)
    {
        var asset = await media.Assets.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return asset is not null && await VisibleFiles(db, user).AnyAsync(file => file.Id == asset.FileId, cancellationToken) ? asset : null;
    }
#else

    /// <summary>A media whose file still exists (and, with organizations, is in the caller's organization).</summary>
    private static async Task<MediaAsset?> FindAsync(AppDbContext db, MediaDbContext media, Guid id, CancellationToken cancellationToken)
    {
        var asset = await media.Assets.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return asset is not null && await db.Files.AnyAsync(file => file.Id == asset.FileId, cancellationToken) ? asset : null;
    }
#endif
}
#if (UseTenancy)

/// <summary>
/// An organization's conversions live in their own table and under their own storage prefix: the
/// export lists them (the files they came from are exported by Files), deletion removes them.
/// </summary>
internal sealed class MediaData(MediaDbContext media, IObjectStorage storage) : IOrganizationData
{
    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var assets = await media.Assets.AsNoTracking().Where(item => item.OrganizationId == organizationId).OrderBy(item => item.CreatedAt).ToListAsync(cancellationToken);
        await archive.WriteJsonAsync("data/MediaAsset.json", assets.Select(item => MediaResponse.From(item)).ToList(), cancellationToken);
    }

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var ids = await media.Assets.Where(item => item.OrganizationId == organizationId).Select(item => item.Id).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            await MediaCleanupJob.DeleteOutputsAsync(storage, id, cancellationToken);
        }

        await media.Assets.Where(item => item.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
    }
}
#endif
