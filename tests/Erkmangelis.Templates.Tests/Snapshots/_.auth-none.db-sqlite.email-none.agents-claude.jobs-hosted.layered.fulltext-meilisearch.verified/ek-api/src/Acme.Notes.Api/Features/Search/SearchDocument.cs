using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Search;

/// <summary>
/// One searchable record: a copy of what search needs from a note (its text, and who may see it),
/// kept up to date by <see cref="SearchIndexer"/> as notes change. Search reads this table, never the
/// notes, so another kind of record joins search by writing rows here with its own
/// <see cref="Kind"/>, and the notes table needs no search columns or indexes.
/// </summary>
internal sealed class SearchDocument : IOutboxItem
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

    public DbSet<SearchDocument> Documents => Set<SearchDocument>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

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
            // Every search filters by organization and owner first.
            document.HasIndex(item => new { item.OrganizationId, item.OwnerId, item.Kind });
            document.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            document.Property(item => item.LastError).HasMaxLength(Outbox.ErrorMaxLength);
            document.HasIndex(item => new { item.Status, item.NextAttemptAt });
        });
    }
}

internal sealed class SearchDbContextFactory()
    : ModuleDbContextFactory<SearchDbContext>(SearchDbContext.HistoryTable, options => new SearchDbContext(options));
