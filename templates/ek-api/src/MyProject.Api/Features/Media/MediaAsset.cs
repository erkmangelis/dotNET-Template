using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Media;

internal enum MediaKind
{
    Video,
    Audio,
}

internal enum MediaStatus
{
    /// <summary>Waiting for a worker.</summary>
    Queued,

    /// <summary>ffmpeg is running; <see cref="MediaAsset.Progress"/> says how far it got.</summary>
    Processing,

    /// <summary>Converted: the outputs are in storage under <see cref="MediaKeys.Prefix"/>.</summary>
    Ready,

    /// <summary>Refused or failed: <see cref="MediaAsset.Error"/> says why. Nothing is retried.</summary>
    Failed,
}

/// <summary>
/// The conversion of one uploaded file. The file stays in Files; this row holds what ffprobe read
/// and what was made from it. Access is checked through the file (its owner and organization), so
/// <see cref="OwnerId"/> and <see cref="OrganizationId"/> are only for the job and its events.
/// </summary>
internal sealed class MediaAsset
{
    public const int ErrorMaxLength = 500;

    public Guid Id { get; init; }

    /// <summary>The uploaded file in Files.</summary>
    public Guid FileId { get; init; }

    /// <summary>Who asked for it, when the app has sign-in.</summary>
    public string? OwnerId { get; init; }

    /// <summary>The organization it was asked for in, when the app has organizations.</summary>
    public Guid? OrganizationId { get; init; }

    /// <summary>Set once ffprobe has read the file.</summary>
    public MediaKind? Kind { get; set; }

    public MediaStatus Status { get; set; }

    /// <summary>0 to 100, from ffmpeg's progress output.</summary>
    public int Progress { get; set; }

    public string? Error { get; set; }

    public double? DurationSeconds { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary>The HLS heights made, smallest first, such as <c>360,720</c>.</summary>
    public string? Renditions { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public int[] RenditionHeights => string.IsNullOrEmpty(Renditions) ? [] : [.. Renditions.Split(',').Select(int.Parse)];
}

/// <summary>Storage keys for a media's outputs, built from its id alone.</summary>
internal static class MediaKeys
{
    public const string Root = "media/";
    public const string Master = "hls/master.m3u8";
    public const string Mp4 = "video.mp4";
    public const string Poster = "poster.jpg";
    public const string Audio = "audio.m4a";

    public static string Prefix(Guid id) => $"{Root}{id:N}/";

    public static string For(Guid id, string name) => Prefix(id) + name;

    /// <summary>The content type of an output, by its extension.</summary>
    public static string ContentType(string name) => Path.GetExtension(name) switch
    {
        ".m3u8" => "application/vnd.apple.mpegurl",
        ".ts" => "video/mp2t",
        ".mp4" => "video/mp4",
        ".m4a" => "audio/mp4",
        ".jpg" => "image/jpeg",
        _ => "application/octet-stream",
    };
}

/// <summary>The media table. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>).</summary>
internal sealed class MediaDbContext(DbContextOptions<MediaDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Media";

    public DbSet<MediaAsset> Assets => Set<MediaAsset>();
#if (UseSqlite)

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaAsset>(asset =>
        {
            asset.ToTable("MediaAssets");
            asset.Property(item => item.Id).ValueGeneratedNever();
            asset.Property(item => item.OwnerId).HasMaxLength(450);
            asset.Property(item => item.Kind).HasConversion<string>().HasMaxLength(20);
            asset.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            asset.Property(item => item.Error).HasMaxLength(MediaAsset.ErrorMaxLength);
            asset.Property(item => item.Renditions).HasMaxLength(100);
            asset.Ignore(item => item.RenditionHeights);
            asset.HasIndex(item => item.FileId);
            asset.HasIndex(item => item.OrganizationId);
        });
    }
}

internal sealed class MediaDbContextFactory()
    : ModuleDbContextFactory<MediaDbContext>(MediaDbContext.HistoryTable, options => new MediaDbContext(options));
