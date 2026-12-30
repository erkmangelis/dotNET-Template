#if (UseLayered)
namespace MyProject.Domain.Common;
#elif (UseModular)
namespace MyProject.SharedKernel;
#else
namespace MyProject.Api.Common;
#endif

#if (UseAuth)
/// <summary>
/// When an entity was created and last changed, and by whom. Filled in when it is saved, never from a
/// request; the actor is the signed-in user's id, or null for changes outside a request.
/// </summary>
#else
/// <summary>When an entity was created and last changed. Filled in when it is saved, never from a request.</summary>
#endif
internal interface IRecordMetadata
{
    DateTimeOffset CreatedAt { get; set; }

    DateTimeOffset UpdatedAt { get; set; }
#if (UseAuth)

    string? CreatedBy { get; set; }

    string? UpdatedBy { get; set; }
#endif
}

internal static class RecordMetadata
{
    private static readonly AsyncLocal<DateTimeOffset?> _asOf = new();

    /// <summary>
    /// The current time in whole microseconds, the precision databases usually store, so responses
    /// match later reads. Inside <see cref="AsOf"/> it is the time given there.
    /// </summary>
    public static DateTimeOffset Now(TimeProvider time)
    {
        var now = _asOf.Value ?? time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    /// <summary>
    /// For seed data and imports only: saves inside the returned scope are stamped with
    /// <paramref name="at"/> instead of the clock: <c>CreatedAt</c>, <c>UpdatedAt</c>, <c>DeletedAt</c>
    /// and the audit entry's time. So sample data can have a history a month long without setting
    /// those properties by hand. Never use it for a request's own changes.
    /// </summary>
    /// <example><code>
    /// using (RecordMetadata.AsOf(now.AddDays(-30))) { db.Add(order); await db.SaveChangesAsync(); }
    /// using (RecordMetadata.AsOf(now.AddDays(-28))) { order.Status = Shipped; await db.SaveChangesAsync(); }
    /// </code></example>
    public static IDisposable AsOf(DateTimeOffset at)
    {
        var previous = _asOf.Value;
        _asOf.Value = at.ToUniversalTime();
        return new Restore(previous);
    }

    private sealed class Restore(DateTimeOffset? previous) : IDisposable
    {
        public void Dispose() => _asOf.Value = previous;
    }

#if (UseAuth)
    public static void Stamp(IRecordMetadata entity, bool added, DateTimeOffset now, string? actorId)
#else
    public static void Stamp(IRecordMetadata entity, bool added, DateTimeOffset now)
#endif
    {
        if (added)
        {
            // Seed data and imports may bring their own creation time.
            if (entity.CreatedAt == default)
            {
                entity.CreatedAt = now;
            }

            entity.UpdatedAt = entity.CreatedAt;
#if (UseAuth)
            entity.CreatedBy ??= actorId;
            entity.UpdatedBy = entity.CreatedBy;
#endif
        }
        else
        {
            entity.UpdatedAt = now;
#if (UseAuth)
            entity.UpdatedBy = actorId;
#endif
        }
    }
}
