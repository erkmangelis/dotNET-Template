using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;

namespace MyProject.Api.Features.Ai;

/// <summary>
/// A note as retrieval knows it: its text and who may find it, copied by <see cref="RetrievalIndexer"/>
/// whenever the note changes, and waiting (<see cref="Status"/>) until the indexing loop has cut it into
/// chunks and embedded them. Embedding calls a model, which is slow and can fail, so it never runs
/// inside the request that saved the note.
/// </summary>
internal sealed class RetrievalSource : IOutboxItem
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 100_000;

    /// <summary>The note's id.</summary>
    public Guid Id { get; init; }

    /// <summary>The organization that owns the note, or null without organizations.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>The only user who may find it, or null when notes have no owner.</summary>
    public string? OwnerId { get; set; }

    public required string Title { get; set; }

    public string? Body { get; set; }

    /// <summary>New on every change. The loop saves its chunks only if it is still the one it embedded.</summary>
    public Guid ChangeId { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public OutboxStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public string? LastError { get; set; }
}

/// <summary>A piece of a note and its embedding: what a question is compared with.</summary>
internal sealed class RetrievalChunk
{
    public Guid Id { get; init; }

    public Guid SourceId { get; init; }

    /// <summary>Copied from the note, so a search filters chunks without a join.</summary>
    public Guid? OrganizationId { get; init; }

    /// <summary>Copied from the note, so a search filters chunks without a join.</summary>
    public string? OwnerId { get; init; }

    /// <summary>Its place in the note, from 0.</summary>
    public int Index { get; init; }

    public required string Text { get; init; }

    public required Vector Embedding { get; init; }
}

/// <summary>The retrieval tables. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>).</summary>
internal sealed class RetrievalDbContext(DbContextOptions<RetrievalDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Retrieval";

    /// <summary>
    /// The numbers in each embedding. The column is <c>vector(768)</c>, so every embedding model the
    /// app uses must give this many: the default models do, or are asked for it. Changing it needs a
    /// migration and a rebuild of the index.
    /// </summary>
    public const int Dimensions = 768;

    public DbSet<RetrievalSource> Sources => Set<RetrievalSource>();

    public DbSet<RetrievalChunk> Chunks => Set<RetrievalChunk>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Migrations run CREATE EXTENSION vector; the database image must ship pgvector.
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<RetrievalSource>(source =>
        {
            source.ToTable("RetrievalSources");
            source.Property(item => item.Id).ValueGeneratedNever();
            source.Property(item => item.OwnerId).HasMaxLength(450);
            source.Property(item => item.Title).HasMaxLength(RetrievalSource.TitleMaxLength);
            source.Property(item => item.Body).HasMaxLength(RetrievalSource.BodyMaxLength);
            source.Property(item => item.ChangeId).IsConcurrencyToken();
            source.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            source.Property(item => item.LastError).HasMaxLength(Outbox.ErrorMaxLength);
            source.HasIndex(item => new { item.Status, item.NextAttemptAt });
            source.HasIndex(item => item.OrganizationId);
            source.HasMany<RetrievalChunk>().WithOne().HasForeignKey(chunk => chunk.SourceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RetrievalChunk>(chunk =>
        {
            chunk.ToTable("RetrievalChunks");
            chunk.Property(item => item.Id).ValueGeneratedNever();
            chunk.Property(item => item.OwnerId).HasMaxLength(450);
            chunk.Property(item => item.Embedding).HasColumnType($"vector({Dimensions})");
            // HNSW: an approximate nearest-neighbour graph, so a search reads a few hundred chunks
            // instead of all of them. vector_cosine_ops matches the <=> (cosine distance) the queries use.
            chunk.HasIndex(item => item.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
            chunk.HasIndex(item => new { item.OrganizationId, item.OwnerId });
            chunk.HasIndex(item => item.SourceId);
        });
    }
}

/// <summary>Vectors with the pgvector plugin, in one place for the app and <c>dotnet ef</c>.</summary>
internal static class RetrievalDatabase
{
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string? connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql
            .MigrationsHistoryTable(RetrievalDbContext.HistoryTable)
            // Maps Pgvector's Vector to the vector type and translates CosineDistance to <=>.
            .UseVector());
}

internal sealed class RetrievalDbContextFactory : IDesignTimeDbContextFactory<RetrievalDbContext>
{
    public RetrievalDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RetrievalDbContext>();
        RetrievalDatabase.Use(options, AppDbContextFactory.ConnectionString);
        return new RetrievalDbContext(options.Options);
    }
}

/// <summary>What retrieval keeps of one note.</summary>
internal sealed record RetrievalEntry(Guid Id, Guid? OrganizationId, string? OwnerId, string Title, string? Body);

/// <summary>
/// Keeps the sources in step with the notes: every note change the app publishes (see
/// <see cref="AppEvents"/>) queues the note to be embedded again, and a deleted note's chunks go at once.
/// </summary>
#if (UseTenancy)
internal sealed class RetrievalIndexer(RetrievalProjection projection, ITenantContext tenant) : IAppEventSink
#else
internal sealed class RetrievalIndexer(RetrievalProjection projection) : IAppEventSink
#endif
{
    public Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken) => appEvent switch
    {
#if (UseTenancy)
        { Type: AppEventTypes.NoteCreated or AppEventTypes.NoteUpdated, Data: NoteResponse note } =>
            projection.UpsertAsync([new RetrievalEntry(note.Id, tenant.OrganizationId, appEvent.UserId, note.Title, note.Content)], cancellationToken),
#else
        { Type: AppEventTypes.NoteCreated or AppEventTypes.NoteUpdated, Data: NoteResponse note } =>
            projection.UpsertAsync([new RetrievalEntry(note.Id, null, appEvent.UserId, note.Title, note.Content)], cancellationToken),
#endif
        { Type: AppEventTypes.NoteDeleted, Data: NoteDeletedEvent deleted } => projection.RemoveAsync([deleted.Id], cancellationToken),
        _ => Task.CompletedTask,
    };
}

/// <summary>Writes the sources. The one place that changes them, for the indexer and the rebuild alike.</summary>
internal sealed class RetrievalProjection(RetrievalDbContext db, TimeProvider time)
{
    /// <summary>Adds or replaces the sources of <paramref name="entries"/>, each queued to be embedded.</summary>
    public async Task UpsertAsync(IReadOnlyCollection<RetrievalEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var ids = entries.Select(entry => entry.Id).ToList();
        var existing = await db.Sources.Where(source => ids.Contains(source.Id)).ToDictionaryAsync(source => source.Id, cancellationToken);
        foreach (var entry in entries)
        {
            if (!existing.TryGetValue(entry.Id, out var source))
            {
                source = new RetrievalSource { Id = entry.Id, Title = "" };
                db.Sources.Add(source);
            }

            source.OrganizationId = entry.OrganizationId;
            source.OwnerId = entry.OwnerId;
            source.Title = Truncate(entry.Title, RetrievalSource.TitleMaxLength)!;
            source.Body = Truncate(entry.Body, RetrievalSource.BodyMaxLength);
            source.UpdatedAt = now;
            // Queued, and released from a claim in progress: the loop sees the new change id and drops its work.
            source.ChangeId = Guid.NewGuid();
            source.Status = OutboxStatus.Pending;
            source.Attempts = 0;
            source.NextAttemptAt = now;
            source.LockedUntil = null;
            source.LastError = null;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException || DatabaseErrors.IsUniqueViolation(exception))
        {
            // Another request wrote one of the rows first. Start over from what is there now, without
            // the rows that went meanwhile: their notes were deleted and must not come back.
            db.ChangeTracker.Clear();
            var known = existing.Keys.ToList();
            var stillThere = await db.Sources.Where(source => known.Contains(source.Id)).Select(source => source.Id).ToListAsync(cancellationToken);
            await UpsertAsync([.. entries.Where(entry => !existing.ContainsKey(entry.Id) || stillThere.Contains(entry.Id))], cancellationToken);
        }
    }

    /// <summary>Removes the sources of notes that are gone, and their chunks with them.</summary>
    public Task RemoveAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Sources.Where(source => ids.Contains(source.Id)).ExecuteDeleteAsync(cancellationToken);

    private static string? Truncate(string? text, int maxLength) => text is { Length: var length } && length > maxLength ? text[..maxLength] : text;
}

/// <summary>
/// Embeds what the indexer queued: claims due sources, cuts each into chunks, embeds them in one call
/// and replaces the source's chunks, all or nothing. A failed source is retried after
/// <see cref="RetrievalOptions.RetryDelaysSeconds"/>; one held back by an AI limit waits until it resets.
/// </summary>
internal sealed partial class RetrievalIndexing(
    RetrievalDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    AiCaller caller,
    IOptions<AiOptions> options,
    TimeProvider time,
    ILogger<RetrievalIndexing> logger)
{
    private static readonly TimeSpan _lease = TimeSpan.FromMinutes(5);

    /// <summary>One batch. Returns how many sources it claimed; a full batch means there may be more.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value.Retrieval;
        var claimed = await Outbox.ClaimDueAsync(db.Sources, time.GetUtcNow(), _lease, settings.BatchSize, cancellationToken);
        foreach (var source in claimed)
        {
            try
            {
                await IndexAsync(source, settings, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // One note's failure must not strand the rest of the batch until the lease runs out.
                LogIndexingFailed(logger, source.Id, exception);
                foreach (var entry in db.ChangeTracker.Entries().Where(entry => entry.Entity == source || entry.Entity is RetrievalChunk).ToList())
                {
                    entry.State = EntityState.Detached;
                }

                var retryAt = time.GetUtcNow().AddSeconds(settings.RetryDelaysSeconds.FirstOrDefault());
                await db.Sources.Where(item => item.Id == source.Id && item.ChangeId == source.ChangeId)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.LockedUntil, (DateTimeOffset?)null).SetProperty(item => item.NextAttemptAt, retryAt), cancellationToken);
            }
        }

        return claimed.Count;
    }

    private async Task IndexAsync(RetrievalSource source, RetrievalOptions settings, CancellationToken cancellationToken)
    {
        // The note's owner pays for its embeddings, so the limits and the usage report see them.
        caller.Use(source.OwnerId, source.OrganizationId);
        var parts = TextChunker.Split(string.IsNullOrWhiteSpace(source.Body) ? source.Title : source.Body, settings.ChunkCharacters, settings.ChunkOverlap);
        GeneratedEmbeddings<Embedding<float>> vectors;
        try
        {
            // The title goes with every chunk: "it was cheaper" means little without "Office printers".
            vectors = await embeddings.GenerateAsync([.. parts.Select(part => $"{source.Title}\n\n{part}")], cancellationToken: cancellationToken);
            if (vectors.Count != parts.Count || vectors.Any(vector => vector.Vector.Length != RetrievalDbContext.Dimensions))
            {
                throw new InvalidOperationException($"The embedding model must return one vector of {RetrievalDbContext.Dimensions} numbers per text (see RetrievalDbContext.Dimensions).");
            }
        }
        catch (AiLimitExceededException exception)
        {
            // Not the note's fault: try again once the limit resets, without using up its attempts.
            source.LockedUntil = null;
            source.NextAttemptAt = exception.ResetsAt;
            source.LastError = exception.Message;
            await SaveAsync(cancellationToken);
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogEmbeddingFailed(logger, source.Id, exception);
            Outbox.Failed(source, exception.Message, time.GetUtcNow(), settings.RetryDelaysSeconds);
            await SaveAsync(cancellationToken);
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Lock the note's row until the chunks are written: a change or deletion that arrives now waits
        // for this transaction, and one that came during the embedding call is seen here.
        var current = await db.Sources
            .FromSql($"SELECT * FROM \"RetrievalSources\" WHERE \"Id\" = {source.Id} FOR UPDATE")
            .AsNoTracking()
            .Select(item => (Guid?)item.ChangeId)
            .SingleOrDefaultAsync(cancellationToken);
        if (current != source.ChangeId)
        {
            // Changed or gone: the newer change is embedded in a later run, a deleted note never.
            db.Entry(source).State = EntityState.Detached;
            return;
        }

        await db.Chunks.Where(chunk => chunk.SourceId == source.Id).ExecuteDeleteAsync(cancellationToken);
        for (var index = 0; index < parts.Count; index++)
        {
            db.Chunks.Add(new RetrievalChunk
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
                SourceId = source.Id,
                OrganizationId = source.OrganizationId,
                OwnerId = source.OwnerId,
                Index = index,
                Text = parts[index],
                Embedding = new Vector(vectors[index].Vector),
            });
        }

        Outbox.Succeeded(source);
        if (await SaveAsync(cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Saves, unless the note changed (or went) while its embeddings were made: then nothing of this
    /// note is saved, and the newer change is embedded in a later run.
    /// </summary>
    private async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // Forget only this note's work: the rest of the batch is still tracked and saved later.
            foreach (var entry in exception.Entries.Concat(db.ChangeTracker.Entries<RetrievalChunk>()).ToList())
            {
                entry.State = EntityState.Detached;
            }

            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Indexing note {NoteId} failed; it is retried later")]
    private static partial void LogIndexingFailed(ILogger logger, Guid noteId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Embedding note {NoteId} failed; it is retried later")]
    private static partial void LogEmbeddingFailed(ILogger logger, Guid noteId, Exception exception);
}

/// <summary>Runs <see cref="RetrievalIndexing"/> every <see cref="RetrievalOptions.IndexIntervalSeconds"/>, a batch at a time.</summary>
internal sealed class RetrievalIndexLoop(IServiceScopeFactory scopes, IOptions<AiOptions> options, TimeProvider time, ILogger<RetrievalIndexLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    protected override string Name => "retrieval indexing";

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.Retrieval.IndexIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var indexing = services.GetRequiredService<RetrievalIndexing>();
        while (await indexing.RunAsync(cancellationToken) == options.Value.Retrieval.BatchSize)
        {
            // A full batch: there may be more.
        }
    }
}

/// <summary>
/// Cuts text into chunks of at most a given length, at the last paragraph break, sentence end or
/// space before the limit, each repeating the end of the one before. Small enough that a chunk is
/// about one thing, which is what makes its embedding a good match for a question about that thing.
/// </summary>
internal static class TextChunker
{
    private static readonly string[] _sentenceEnds = [". ", "! ", "? ", ".\n", "!\n", "?\n"];

    public static List<string> Split(string text, int maxCharacters, int overlap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        overlap = Math.Min(overlap, maxCharacters / 2);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        List<string> chunks = [];
        var start = 0;
        while (start < text.Length)
        {
            if (text.Length - start <= maxCharacters)
            {
                chunks.Add(text[start..].Trim());
                break;
            }

            var end = CutAt(text, start, start + maxCharacters);
            chunks.Add(text[start..end].Trim());

            // Back up by the overlap, to the start of a word, but always move forward.
            var next = end - overlap;
            if (next > start && overlap > 0)
            {
                var space = text.IndexOf(' ', next, end - next);
                next = space >= 0 ? space + 1 : end;
            }

            start = Math.Max(next, start + 1);
            while (start < text.Length && char.IsWhiteSpace(text[start]))
            {
                start++;
            }
        }

        return chunks.Where(chunk => chunk.Length > 0).ToList();
    }

    /// <summary>The best place to end a chunk before <paramref name="limit"/>: never in its first half.</summary>
    private static int CutAt(string text, int start, int limit)
    {
        var earliest = start + ((limit - start) / 2);
        var window = text[earliest..limit];
        var paragraph = window.LastIndexOf("\n\n", StringComparison.Ordinal);
        if (paragraph >= 0)
        {
            return earliest + paragraph;
        }

        var sentence = _sentenceEnds.Max(end => window.LastIndexOf(end, StringComparison.Ordinal) is var at and >= 0 ? at + 1 : -1);
        if (sentence >= 0)
        {
            return earliest + sentence;
        }

        var space = window.LastIndexOf(' ');
        return space >= 0 ? earliest + space : limit;
    }
}
