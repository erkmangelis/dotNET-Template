#if (UseLayered)
namespace MyProject.Domain.Notes;
#elif (UseModular)
namespace MyProject.Modules.Notes;
#else
namespace MyProject.Api.Features.Notes;
#endif

/// <summary>The example feature: a short text note.</summary>
#if (UseTenancy)
internal sealed class Note : IRecordMetadata, ISoftDeletable, IAudited, ITenantOwned
#elif (UseDatabase)
internal sealed class Note : IRecordMetadata, ISoftDeletable, IAudited
#else
internal sealed class Note : IRecordMetadata, ISoftDeletable
#endif
{
    public const int TitleMaxLength = 200;
    public const int ContentMaxLength = 10_000;

    public Guid Id { get; init; }

#if (UseTenancy)
    /// <summary>The organization the note belongs to. Filled in on save from the request's organization.</summary>
    public Guid OrganizationId { get; set; }

#endif
#if (UseAuth)
    /// <summary>The signed-in user who created the note. Only they can read it.</summary>
    public required string OwnerId { get; init; }

#endif
#if (UseTenancy)
    /// <summary>Unique per owner within an organization.</summary>
#else
    /// <summary>Unique per owner.</summary>
#endif
    public required string Title { get; set; }

    public string? Content { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
#if (UseAuth)

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
#endif

    public DateTimeOffset? DeletedAt { get; set; }

#if (UsePostgres)
    /// <summary>Changes on every save: PostgreSQL's <c>xmin</c> row version. A save that expects an older one fails.</summary>
    public uint Version { get; set; }
#elif (UseSqlServer)
    /// <summary>Changes on every save: SQL Server's <c>rowversion</c>. A save that expects an older one fails.</summary>
    public ulong Version { get; set; }
#elif (UseSqlite)
    /// <summary>Changes on every save: <c>EfNoteStore</c> increments it. A save that expects an older one fails.</summary>
    public ulong Version { get; set; }
#else
    /// <summary>Changes on every save. A save that expects an older one fails.</summary>
    public uint Version { get; set; }
#endif
#if (UseAuth)

    public string? DeletedBy { get; set; }
#endif

    /// <summary>A copy, so a caller can change it without touching the stored one.</summary>
    public Note Clone() => (Note)MemberwiseClone();
}
