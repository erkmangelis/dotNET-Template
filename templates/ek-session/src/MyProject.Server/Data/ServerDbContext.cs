using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Server.Data;

/// <summary>
/// What outlives a room: chat lines and results of finished rounds. Rooms never wait on it; the
/// <see cref="RoomArchive"/> writes in the background. Add a migration after changing it:
/// <c>dotnet ef migrations add &lt;Name&gt; --project src/MyProject.Server --output-dir Data/Migrations</c>.
/// </summary>
internal sealed class ServerDbContext(DbContextOptions<ServerDbContext> options) : DbContext(options)
{
    public DbSet<ChatRecord> ChatMessages => Set<ChatRecord>();

    public DbSet<ResultRecord> RoundResults => Set<ResultRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ChatRecord>(chat =>
        {
            chat.ToTable("chat_messages");
            chat.Property(c => c.Room).HasMaxLength(32);
            chat.Property(c => c.SenderId).HasMaxLength(32);
            chat.Property(c => c.SenderName).HasMaxLength(32);
            chat.Property(c => c.UserId).HasMaxLength(256);
            chat.Property(c => c.Text).HasMaxLength(10_000);
            // The newest lines of one room: what a joining member gets, and what clean-up walks.
            chat.HasIndex(c => new { c.Room, c.SentAt });
            chat.HasIndex(c => c.SentAt);
        });
        modelBuilder.Entity<ResultRecord>(result =>
        {
            result.ToTable("round_results");
            result.Property(r => r.Room).HasMaxLength(32);
            result.Property(r => r.Result).HasColumnType("jsonb");
            result.HasIndex(r => new { r.Room, r.EndedAt });
        });
    }
}

/// <summary>One chat line as it was sent. <c>UserId</c> is the token's subject with --auth token, else null.</summary>
internal sealed class ChatRecord
{
    public long Id { get; set; }

    public required string Room { get; set; }

    public required string SenderId { get; set; }

    public required string SenderName { get; set; }

    public string? UserId { get; set; }

    public required string Text { get; set; }

    public DateTimeOffset SentAt { get; set; }
}

/// <summary>What a game reported when a round ended (<see cref="IRoomGame.TakeResult"/>), as JSON.</summary>
internal sealed class ResultRecord
{
    public long Id { get; set; }

    public required string Room { get; set; }

    public required JsonDocument Result { get; set; }

    public DateTimeOffset EndedAt { get; set; }
}
