using System.ComponentModel.DataAnnotations;

namespace MyProject.Server.Data;

/// <summary>Database settings, bound from the <c>Database</c> section. The connection string is <c>ConnectionStrings:Database</c>.</summary>
internal sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Applies pending migrations when the server starts. Fine for one server; with several, migrate from your pipeline.</summary>
    public bool MigrateOnStartup { get; set; } = true;

    /// <summary>Chat lines a member gets when joining a room.</summary>
    [Range(0, 1000)]
    public int ChatHistoryLength { get; set; } = 50;

    /// <summary>Chat lines older than this are deleted. 0 keeps them forever; think about what your users expect first.</summary>
    [Range(0, 36_500)]
    public int ChatRetentionDays { get; set; } = 30;

    /// <summary>Records waiting to be written. When the database falls this far behind, new ones are dropped and counted.</summary>
    [Range(100, 1_000_000)]
    public int WriteQueueLength { get; set; } = 10_000;
}
