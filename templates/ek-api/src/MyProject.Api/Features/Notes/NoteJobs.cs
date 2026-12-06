using System.ComponentModel.DataAnnotations;

namespace MyProject.Api.Features.Notes;

/// <summary>Notes to create in the background. Each one is checked like a single create.</summary>
public sealed record ImportNotesRequest
{
    public const int MaxNotes = 100;

    [Required]
    [MinLength(1)]
    [MaxLength(MaxNotes)]
    public IReadOnlyList<CreateNoteRequest> Notes { get; init; } = [];
}

/// <param name="ImportId">Names this import in the logs.</param>
/// <param name="JobId">The background job that creates the notes.</param>
public sealed record ImportNotesResponse(Guid ImportId, string JobId);

/// <summary>
/// What <see cref="ImportNotesJob"/> needs, as plain values: a durable queue stores it as JSON. Use
/// arrays rather than interfaces such as IReadOnlyList, so the stored JSON names no concrete list type.
/// </summary>
#if (UseTenancy)
internal sealed record NoteImport(Guid ImportId, Guid OrganizationId, string OwnerId, CreateNoteRequest[] Notes);
#elif (UseAuth)
internal sealed record NoteImport(Guid ImportId, string OwnerId, CreateNoteRequest[] Notes);
#else
internal sealed record NoteImport(Guid ImportId, CreateNoteRequest[] Notes);
#endif

/// <summary>
/// Creates the notes of an import, once: a second run of the same import (a retry or a second
/// delivery) changes nothing, even when a note it created was deleted since. A title the owner
/// already uses is skipped, as a single create would refuse it.
/// </summary>
internal sealed partial class ImportNotesJob(
    INoteStore store,
#if (UseTenancy)
    TenantContext tenant,
#endif
#if (UseAppEvents)
    AppEvents events,
#endif
    JobIdempotency idempotency,
    TimeProvider time,
    ILogger<ImportNotesJob> logger) : IJob<NoteImport>
{
    public async Task RunAsync(NoteImport import, CancellationToken cancellationToken)
    {
#if (UseTenancy)
        // A job has no request to name its organization, so it names the one it was queued for.
        tenant.Enter(import.OrganizationId);
#endif
        var created = new List<Note>();
        if (!await idempotency.RunOnceAsync(nameof(ImportNotesJob), import.ImportId.ToString(), token => ImportAsync(import, created, token), cancellationToken))
        {
            LogAlreadyDone(logger, import.ImportId);
        }
#if (UseAppEvents)

        // Only once the import's transaction is committed: listeners with a connection of their own
        // (webhooks, search) must see the notes, and a database with one writer would make them wait for it.
        foreach (var note in created)
        {
#if (UseAuth)
            await events.PublishAsync(new AppEvent(AppEventTypes.NoteCreated, note.OwnerId, NoteResponse.From(note)), cancellationToken);
#else
            await events.PublishAsync(new AppEvent(AppEventTypes.NoteCreated, UserId: null, NoteResponse.From(note)), cancellationToken);
#endif
        }
#endif
    }

    private async Task ImportAsync(NoteImport import, List<Note> created, CancellationToken cancellationToken)
    {
        foreach (var item in import.Notes)
        {
            var note = new Note
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
#if (UseAuth)
                OwnerId = import.OwnerId,
                // No one is signed in while a job runs, so the import says who created the note.
                CreatedBy = import.OwnerId,
#endif
                Title = item.Title.Trim(),
                Content = item.Content,
            };
            if (await store.TryAddAsync(note, cancellationToken))
            {
                created.Add(note);
            }
        }

        LogImported(logger, import.ImportId, created.Count, import.Notes.Length - created.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Note import {ImportId} created {Created} notes and skipped {Skipped} duplicate titles")]
    private static partial void LogImported(ILogger logger, Guid importId, int created, int skipped);

    [LoggerMessage(Level = LogLevel.Information, Message = "Note import {ImportId} already ran; nothing to do")]
    private static partial void LogAlreadyDone(ILogger logger, Guid importId);
}

#if (UseDatabase)
/// <summary>Removes notes for good <see cref="RetentionPeriod"/> after they were deleted. Their audit history stays.</summary>
#else
/// <summary>Removes notes for good <see cref="RetentionPeriod"/> after they were deleted.</summary>
#endif
#if (UseTenantDatabases)
internal sealed partial class PurgeDeletedNotesJob(TenantDatabases databases, TimeProvider time, ILogger<PurgeDeletedNotesJob> logger) : IRecurringJob
#else
internal sealed partial class PurgeDeletedNotesJob(INoteStore store, TimeProvider time, ILogger<PurgeDeletedNotesJob> logger) : IRecurringJob
#endif
{
    public const string Name = "purge-deleted-notes";

    /// <summary>Every day at 03:00 UTC.</summary>
    public const string Cron = "0 3 * * *";

    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
#if (UseTenantDatabases)
        // The main database and every organization's own, each with a store of its own.
        var deletedBefore = time.GetUtcNow() - RetentionPeriod;
        var purged = (await databases.ForEachDatabaseAsync(
            (services, token) => services.GetRequiredService<INoteStore>().PurgeDeletedAsync(deletedBefore, token),
            cancellationToken)).Sum();
#else
        var purged = await store.PurgeDeletedAsync(time.GetUtcNow() - RetentionPeriod, cancellationToken);
#endif
        LogPurged(logger, purged);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} notes deleted more than 30 days ago")]
    private static partial void LogPurged(ILogger logger, int count);
}
