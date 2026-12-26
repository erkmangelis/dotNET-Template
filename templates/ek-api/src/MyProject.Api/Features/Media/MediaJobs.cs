using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Media;

/// <summary>What <see cref="ProcessMediaJob"/> needs, as plain values: a durable queue stores it as JSON.</summary>
#if (UseTenancy)
internal sealed record ProcessMedia(Guid MediaId, Guid OrganizationId);
#else
internal sealed record ProcessMedia(Guid MediaId);
#endif

/// <summary>A conversion that refuses the file: it is marked failed and never retried.</summary>
internal sealed class MediaRefusedException(string reason) : Exception(reason);

/// <summary>Limits the conversions running at once in this process to <see cref="MediaOptions.MaxConcurrent"/>.</summary>
internal sealed class MediaGate(IOptions<MediaOptions> options) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(options.Value.MaxConcurrent, options.Value.MaxConcurrent);

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        return new Slot(_slots);
    }

    public void Dispose() => _slots.Dispose();

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}

/// <summary>
/// Converts one uploaded file: copies it into a folder of the job's own, reads it with ffprobe,
/// refuses it when it breaks a limit, runs ffmpeg with a time limit, and stores the outputs under
/// <see cref="MediaKeys.Prefix"/>. A refused or broken file ends as <c>failed</c> with a reason and is
/// not retried; a storage or database error is thrown, so the job's retries run it again from the start.
/// </summary>
internal sealed partial class ProcessMediaJob(
    MediaDbContext media,
    AppDbContext db,
    IObjectStorage storage,
    MediaGate gate,
#if (UseTenancy)
    TenantContext tenant,
#endif
#if (UseAppEvents)
    AppEvents events,
#endif
#if (UseRealtime)
    // Empty in the worker, which has no real-time connections: clients there read progress from GET /media/{id}.
    IEnumerable<IRealtimePublisher> realtime,
#endif
    IOptions<MediaOptions> options,
    TimeProvider time,
    ILogger<ProcessMediaJob> logger) : IJob<ProcessMedia>
{
    private static readonly TimeSpan _progressInterval = TimeSpan.FromSeconds(2);

    public async Task RunAsync(ProcessMedia args, CancellationToken cancellationToken)
    {
#if (UseTenancy)
        // A job has no request to name its organization, so it names the one it was queued for.
        tenant.Enter(args.OrganizationId);
#endif
        var asset = await media.Assets.FirstOrDefaultAsync(item => item.Id == args.MediaId, cancellationToken);
        if (asset is null or { Status: MediaStatus.Ready or MediaStatus.Failed })
        {
            // Deleted, or a second run of a job that already finished.
            return;
        }

        using var slot = await gate.EnterAsync(cancellationToken);
        var settings = options.Value;
        var work = Path.Combine(Path.GetTempPath(), $"media-{asset.Id:N}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            ResetFolder(work);
            asset.Status = MediaStatus.Processing;
            asset.Progress = 0;
            await media.SaveChangesAsync(cancellationToken);

            await ConvertAsync(asset, work, settings, limit.Token);

            asset.Status = MediaStatus.Ready;
            asset.Progress = 100;
            asset.Error = null;
            asset.CompletedAt = time.GetUtcNow();
            await media.SaveChangesAsync(cancellationToken);
            LogReady(logger, asset.Id, asset.Kind, asset.DurationSeconds);
#if (UseAppEvents)
            await events.PublishAsync(new AppEvent(AppEventTypes.MediaReady, asset.OwnerId, MediaResponse.From(asset)), cancellationToken);
#endif
        }
        catch (MediaRefusedException refused)
        {
            await FailAsync(asset, refused.Message);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await FailAsync(asset, $"The conversion took longer than {settings.TimeoutSeconds} seconds.");
        }
        catch (Exception) when (asset.Status == MediaStatus.Processing)
        {
            // A shutdown or an error outside ffmpeg (storage, database): the retry starts over.
            asset.Status = MediaStatus.Queued;
            await media.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    private async Task ConvertAsync(MediaAsset asset, string work, MediaOptions settings, CancellationToken cancellationToken)
    {
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == asset.FileId, cancellationToken)
            ?? throw new MediaRefusedException("The file is gone.");

        // A local copy under a fixed name: ffmpeg never sees the uploaded name or a storage URL.
        var input = Path.Combine(work, "input");
        await using (var content = await storage.OpenReadAsync(file.ObjectKey, cancellationToken) ?? throw new MediaRefusedException("The file's content is gone."))
        await using (var copy = File.Create(input))
        {
            await content.CopyToAsync(copy, cancellationToken);
        }

        var probed = await FfmpegRunner.RunAsync(settings.FfprobePath, FfmpegArguments.Probe(input, settings), work, onProgressLine: null, cancellationToken);
        var probe = probed.ExitCode == 0 ? MediaProbe.Parse(probed.Output) : null;
        if (probe is null)
        {
            LogUnreadable(logger, asset.Id, probed.ErrorTail);
            throw new MediaRefusedException("The file is not a video or audio file that can be read.");
        }

        if (probe.Refusal(settings) is { } reason)
        {
            throw new MediaRefusedException(reason);
        }

        asset.Kind = probe.HasVideo ? MediaKind.Video : MediaKind.Audio;
        asset.DurationSeconds = Math.Round(probe.DurationSeconds, 3);
        asset.Width = probe.Width;
        asset.Height = probe.Height;
        await media.SaveChangesAsync(cancellationToken);

        var output = Path.Combine(work, "out");
        Directory.CreateDirectory(output);
        if (probe.HasVideo)
        {
            var heights = FfmpegArguments.Heights(probe.Height!.Value, settings.Renditions);
            await RunWithProgressAsync(asset, FfmpegArguments.Video(input, output, probe, heights, settings), work, probe.DurationSeconds, settings, cancellationToken);
            await RunAsync(asset, FfmpegArguments.Poster(input, output, probe, settings), work, settings, cancellationToken);
            asset.Renditions = string.Join(',', heights);
        }
        else
        {
            await RunWithProgressAsync(asset, FfmpegArguments.Audio(input, output, settings), work, probe.DurationSeconds, settings, cancellationToken);
        }

        foreach (var path in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(output, path).Replace(Path.DirectorySeparatorChar, '/');
            await using var result = File.OpenRead(path);
            await storage.PutAsync(MediaKeys.For(asset.Id, name), result, MediaKeys.ContentType(name), cancellationToken);
        }
    }

    private async Task RunAsync(MediaAsset asset, List<string> arguments, string work, MediaOptions settings, CancellationToken cancellationToken)
    {
        var result = await FfmpegRunner.RunAsync(settings.FfmpegPath, arguments, work, onProgressLine: static _ => { }, cancellationToken);
        if (result.ExitCode != 0)
        {
            LogFfmpegFailed(logger, asset.Id, result.ExitCode, result.ErrorTail);
            throw new MediaRefusedException("The file could not be converted.");
        }
    }

    /// <summary>Runs ffmpeg while saving its progress every few seconds, and sending it to real-time clients where there are any.</summary>
    private async Task RunWithProgressAsync(MediaAsset asset, List<string> arguments, string work, double duration, MediaOptions settings, CancellationToken cancellationToken)
    {
        var latest = 0;
        var run = FfmpegRunner.RunAsync(settings.FfmpegPath, arguments, work, line =>
        {
            if (FfmpegProgress.Parse(line, duration) is { } percent)
            {
                Volatile.Write(ref latest, percent);
            }
        }, cancellationToken);

        while (await Task.WhenAny(run, Task.Delay(_progressInterval, time, cancellationToken)) != run)
        {
            var percent = Volatile.Read(ref latest);
            if (percent > asset.Progress)
            {
                asset.Progress = percent;
                await media.SaveChangesAsync(cancellationToken);
#if (UseRealtime)
                foreach (var publisher in realtime)
                {
                    await publisher.PublishAsync(asset.OwnerId, AppEventTypes.MediaProgress, new MediaProgress(asset.Id, percent), cancellationToken);
                }
#endif
            }
        }

        var result = await run;
        if (result.ExitCode != 0)
        {
            LogFfmpegFailed(logger, asset.Id, result.ExitCode, result.ErrorTail);
            throw new MediaRefusedException("The file could not be converted.");
        }
    }

    private async Task FailAsync(MediaAsset asset, string reason)
    {
        asset.Status = MediaStatus.Failed;
        asset.Error = reason.Length > MediaAsset.ErrorMaxLength ? reason[..MediaAsset.ErrorMaxLength] : reason;
        asset.CompletedAt = time.GetUtcNow();
        await media.SaveChangesAsync(CancellationToken.None);
        LogFailed(logger, asset.Id, reason);
#if (UseAppEvents)
        // The failure is saved whatever happens to the job's token, so its event goes out the same way.
        await events.PublishAsync(new AppEvent(AppEventTypes.MediaFailed, asset.OwnerId, MediaResponse.From(asset)), CancellationToken.None);
#endif
    }

    private static void ResetFolder(string path)
    {
        DeleteFolder(path);
        Directory.CreateDirectory(path);
    }

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Media {MediaId} ready: {Kind}, {DurationSeconds} s")]
    private static partial void LogReady(ILogger logger, Guid mediaId, MediaKind? kind, double? durationSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Media {MediaId} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid mediaId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe could not read media {MediaId}: {Error}")]
    private static partial void LogUnreadable(ILogger logger, Guid mediaId, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg failed on media {MediaId} with exit code {ExitCode}: {Error}")]
    private static partial void LogFfmpegFailed(ILogger logger, Guid mediaId, int exitCode, string error);
}

/// <summary>
/// Removes conversions whose file was deleted: their outputs first, then the row. Grouped by
/// organization, so each group's files are looked up in that organization's scope (and database).
/// </summary>
internal sealed partial class MediaCleanupJob(MediaDbContext media, IServiceScopeFactory scopes, IObjectStorage storage, ILogger<MediaCleanupJob> logger) : IRecurringJob
{
    public const string Name = "media-cleanup";

    /// <summary>Every hour, at minute 20.</summary>
    public const string Cron = "20 * * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var assets = await media.Assets.AsNoTracking().Select(item => new { item.Id, item.FileId, item.OrganizationId }).ToListAsync(cancellationToken);
        var removed = 0;
        foreach (var group in assets.GroupBy(item => item.OrganizationId))
        {
            await using var scope = scopes.CreateAsyncScope();
#if (UseTenancy)
            scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(group.Key ?? Guid.Empty);
#endif
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var fileIds = group.Select(item => item.FileId).Distinct().ToList();
            var existing = (await db.Files.AsNoTracking().Where(file => fileIds.Contains(file.Id)).Select(file => file.Id).ToListAsync(cancellationToken)).ToHashSet();
            foreach (var orphan in group.Where(item => !existing.Contains(item.FileId)))
            {
                await DeleteOutputsAsync(storage, orphan.Id, cancellationToken);
                await media.Assets.Where(item => item.Id == orphan.Id).ExecuteDeleteAsync(cancellationToken);
                removed++;
            }
        }

        LogRemoved(logger, removed);
    }

    /// <summary>Deletes every object under the media's prefix. Safe to repeat.</summary>
    public static async Task DeleteOutputsAsync(IObjectStorage storage, Guid id, CancellationToken cancellationToken)
    {
        var keys = new List<string>();
        await foreach (var item in storage.ListAsync(MediaKeys.Prefix(id), cancellationToken))
        {
            keys.Add(item.Key);
        }

        foreach (var key in keys)
        {
            await storage.DeleteAsync(key, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} conversions whose file was deleted")]
    private static partial void LogRemoved(ILogger logger, int count);
}
