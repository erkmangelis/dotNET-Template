namespace MyProject.Api.Features.Checklists;

/// <summary>
/// The document-store example: a checklist with nested items and tags, stored whole as one JSON
/// document by Marten. Its shape can grow (a due date, sub-items) without a migration; Marten keeps
/// the JSON in a <c>jsonb</c> column and turns LINQ into queries on it.
/// </summary>
internal sealed class Checklist
{
    public const int TitleMaxLength = 200;
    public const int MaxItems = 500;
    public const int ItemTextMaxLength = 500;
    public const int MaxTags = 20;
    public const int TagMaxLength = 50;

    public Guid Id { get; set; }

    public string Title { get; set; } = "";

    public List<ChecklistItem> Items { get; set; } = [];

    /// <summary>Lower-case labels; queries look inside this array, served by a GIN index on the document.</summary>
    public List<string> Tags { get; set; } = [];
#if (UseAuth)

    /// <summary>The user who made it. Only they see it, like notes.</summary>
    public string OwnerId { get; set; } = "";
#endif

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Marten's own version of the document, a new Guid on every save. Saving with a version that is
    /// no longer current fails (optimistic concurrency), as with notes.
    /// </summary>
    [Marten.Schema.Version]
    public Guid Version { get; set; }
}

internal sealed class ChecklistItem
{
    public string Text { get; set; } = "";

    public bool Done { get; set; }
}
