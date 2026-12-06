using Microsoft.EntityFrameworkCore;
#if (UsePostgresSearch)
using NpgsqlTypes;
#endif

namespace MyProject.Api.Features.Search;

/// <summary>
/// One searchable record: a copy of what search needs from a note (its text, and who may see it),
/// kept up to date by <see cref="SearchIndexer"/> as notes change. Search reads this table, never the
/// notes, so another kind of record joins search by writing rows here with its own
/// <see cref="Kind"/>, and the notes table needs no search columns or indexes.
/// </summary>
#if (UseMeilisearch)
internal sealed class SearchDocument : IOutboxItem
#else
internal sealed class SearchDocument
#endif
{
    public const int KindMaxLength = 50;
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 10_000;

    /// <summary>The record's own id.</summary>
    public Guid Id { get; init; }

    /// <summary>What kind of record it is, from <see cref="SearchKinds"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>The organization that owns the record, or null without organizations.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>The only user who may find it, or null when everyone who may search the organization may.</summary>
    public string? OwnerId { get; set; }

    public required string Title { get; set; }

    public string? Body { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
#if (UsePostgresSearch)

    /// <summary>
    /// The title (weight A) and body (weight B) as PostgreSQL search terms, computed by the database on
    /// every write and indexed with GIN. Never set it: see <see cref="SearchDbContext"/>.
    /// </summary>
    public NpgsqlTsVector SearchVector { get; private set; } = null!;
#endif
#if (UseMeilisearch)

    /// <summary>New on every change, so the sync loop can tell whether the row changed while it was sending it.</summary>
    public Guid ChangeId { get; set; }

    /// <summary>The record is gone: the row stays until Meilisearch has dropped it too.</summary>
    public bool Deleted { get; set; }

    /// <summary>Pending while Meilisearch has an older copy (or none); Succeeded once it has this one.</summary>
    public OutboxStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public string? LastError { get; set; }
#endif
}

/// <summary>The kinds of record in the search table. Add one when another feature joins search.</summary>
internal static class SearchKinds
{
    public const string Note = "note";
}

/// <summary>The search table. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>).</summary>
internal sealed class SearchDbContext(DbContextOptions<SearchDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Search";
#if (UsePostgresSearch)

    /// <summary>
    /// The text search configuration: how text becomes search terms. 'simple' lowercases words and
    /// keeps them as they are, so it works for any language but does not match "running" to "run".
    /// A language's own configuration ('english', 'turkish', ...) stems words and drops stop words.
    /// The computed column and every query must name the same one; changing it needs a migration.
    /// </summary>
    public const string TextSearchConfig = "simple";
#endif

    public DbSet<SearchDocument> Documents => Set<SearchDocument>();
#if (UseSqlite)

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SearchDocument>(document =>
        {
            document.ToTable("SearchDocuments");
            document.Property(item => item.Id).ValueGeneratedNever();
            document.Property(item => item.Kind).HasMaxLength(SearchDocument.KindMaxLength);
            document.Property(item => item.OwnerId).HasMaxLength(450);
            document.Property(item => item.Title).HasMaxLength(SearchDocument.TitleMaxLength);
            document.Property(item => item.Body).HasMaxLength(SearchDocument.BodyMaxLength);
#if (UsePostgresSearch)
            // A stored generated column: PostgreSQL computes it on every insert and update, so it can
            // never fall behind the text. setweight ranks a match in the title above one in the body.
            document.Property(item => item.SearchVector).HasComputedColumnSql(
                $"setweight(to_tsvector('{TextSearchConfig}', coalesce(\"Title\", '')), 'A') || setweight(to_tsvector('{TextSearchConfig}', coalesce(\"Body\", '')), 'B')",
                stored: true);
            // GIN indexes every term of every row, so a search reads only the rows that hold its terms.
            document.HasIndex(item => item.SearchVector).HasMethod("GIN");
#endif
            // Every search filters by organization and owner first.
            document.HasIndex(item => new { item.OrganizationId, item.OwnerId, item.Kind });
#if (UseMeilisearch)
            document.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            document.Property(item => item.LastError).HasMaxLength(Outbox.ErrorMaxLength);
            document.HasIndex(item => new { item.Status, item.NextAttemptAt });
#endif
        });
    }
}

internal sealed class SearchDbContextFactory()
    : ModuleDbContextFactory<SearchDbContext>(SearchDbContext.HistoryTable, options => new SearchDbContext(options));
