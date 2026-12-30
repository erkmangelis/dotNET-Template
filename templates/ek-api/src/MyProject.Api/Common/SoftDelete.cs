#if (UseLayered)
namespace MyProject.Domain.Common;
#elif (UseModular)
namespace MyProject.SharedKernel;
#else
namespace MyProject.Api.Common;
#endif

/// <summary>
/// Entities that are marked deleted instead of removed, so they stay in the audit trail and an
/// operator can restore them. Deleting one sets these fields; queries leave it out from then on.
/// </summary>
internal interface ISoftDeletable
{
    DateTimeOffset? DeletedAt { get; set; }
#if (UseAuth)

    string? DeletedBy { get; set; }
#endif
}
#if (UseDatabase)

internal static class SoftDelete
{
    /// <summary>The name of the query filter that hides deleted rows. Turn it off with <c>IgnoreQueryFilters([SoftDelete.Filter])</c>.</summary>
    public const string Filter = "SoftDelete";
}

/// <summary>Entities whose every change is written to the audit history. Set their keys before saving, for example with <see cref="Guid.CreateVersion7()"/>.</summary>
internal interface IAudited;

/// <summary>
/// Keeps a property's values out of the audit history and out of data exports: a secret's hash, a
/// token, a position that must not be kept forever. The audit entry still says the entity changed.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class NotAuditedAttribute : Attribute;
#endif
