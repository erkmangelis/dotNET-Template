using System.ComponentModel.DataAnnotations;

namespace Acme.Notes.Api.Features.Compliance;

/// <summary>How long deleted data waits and how long history is kept, bound from the <c>Compliance</c> section.</summary>
internal sealed class ComplianceOptions
{
    public const string SectionName = "Compliance";

    /// <summary>
    /// Days between asking to delete an organization or an account and erasing it, so a mistake or a
    /// hijacked account can be undone. 0 erases at the next cleanup run.
    /// </summary>
    [Range(0, 365)]
    public int DeletionGraceDays { get; set; } = 30;

    /// <summary>
    /// Days audit entries are kept; older ones are removed by the cleanup run. 0 keeps them forever.
    /// Check what your laws and contracts require before you shorten it.
    /// </summary>
    [Range(0, 36_500)]
    public int AuditRetentionDays { get; set; }

    /// <summary>Days an approval request waits for a second admin before it expires.</summary>
    [Range(1, 90)]
    public int ApprovalLifetimeDays { get; set; } = 7;

    /// <summary>How often the cleanup run erases what is due, expires approvals and trims the audit history.</summary>
    [Range(1, 24 * 60)]
    public int CleanupIntervalMinutes { get; set; } = 60;
}
