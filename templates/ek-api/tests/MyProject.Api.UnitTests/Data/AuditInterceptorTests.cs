using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.UnitTests.Data;

/// <summary>What the audit history keeps of a change, on a model built without a database.</summary>
public sealed class AuditInterceptorTests
{
    private static readonly DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_not_audited_property_stays_out_of_the_history()
    {
        using var db = new Context();
        db.Add(new Secretive { Id = Guid.CreateVersion7(_now), Name = "key", Hash = "secret-hash" });

        db.Stamp();

        var entry = Assert.Single(db.ChangeTracker.Entries<AuditEntry>()).Entity;
        using var changes = JsonDocument.Parse(entry.Changes);
        Assert.True(changes.RootElement.TryGetProperty("Name", out _));
        Assert.False(changes.RootElement.TryGetProperty("Hash", out _));
    }

    [Fact]
    public void Saves_inside_AsOf_take_its_time()
    {
        using var db = new Context();
        db.Add(new Secretive { Id = Guid.CreateVersion7(_now), Name = "key", Hash = "h" });

        using (RecordMetadata.AsOf(_now.AddDays(-30)))
        {
            db.Stamp();
        }

        Assert.Equal(_now.AddDays(-30), Assert.Single(db.ChangeTracker.Entries<AuditEntry>()).Entity.OccurredAt);
    }

    private sealed class Secretive : IAudited
    {
        public Guid Id { get; init; }

        public required string Name { get; set; }

        [NotAudited]
        public required string Hash { get; set; }
    }

    private sealed class Context : DbContext
    {
#if (UseAuth)
        private readonly AuditableEntityInterceptor _interceptor = new(new FixedTime(_now), new NoActor());
#else
        private readonly AuditableEntityInterceptor _interceptor = new(new FixedTime(_now));
#endif

        /// <summary>Runs the interceptor as a save would, without a database to save to.</summary>
        public void Stamp() => _interceptor.SavingChanges(new(null!, static (_, _) => "", this), default);

        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseAppDatabase(ConnectionString);

        protected override void OnModelCreating(ModelBuilder model)
        {
            model.Entity<Secretive>();
            model.ApplyConfiguration(new AuditEntryConfiguration());
        }

#if (UsePostgres)
        private const string ConnectionString = "Host=localhost;Database=unused";
#elif (UseSqlServer)
        private const string ConnectionString = "Server=localhost;Database=unused";
#else
        private const string ConnectionString = "Data Source=:memory:";
#endif
    }
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
#if (UseAuth)

    private sealed class NoActor : ICurrentActor
    {
        public string? Id => null;
#if (UseImpersonation)

        public string? ImpersonatorId => null;
#endif
    }
#endif
}
