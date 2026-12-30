using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MyProject.Api.Data;

/// <summary>
/// Runs before every save, so no endpoint can forget it and no client can set what it sets:
/// turns deletes of <see cref="ISoftDeletable"/> entities into updates, fills in
/// <see cref="IRecordMetadata"/>, and writes an <see cref="AuditEntry"/> for each change to an
/// <see cref="IAudited"/> entity.
#if (UseTenancy)
/// It also stamps new <see cref="ITenantOwned"/> rows with the current organization, and refuses to
/// save a row of another organization.
#endif
/// </summary>
#if (UseAuth)
internal sealed class AuditableEntityInterceptor(TimeProvider time, ICurrentActor actor) : SaveChangesInterceptor
#else
internal sealed class AuditableEntityInterceptor(TimeProvider time) : SaveChangesInterceptor
#endif
{
    // Enums are recorded by name, as the API answers them, so history stays readable when members change.
    private static readonly JsonSerializerOptions _changesJson = new(JsonSerializerOptions.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // Kept out of the recorded changes: the audit entry already says when and who.
    private static readonly HashSet<string> _unaudited =
    [
        nameof(IRecordMetadata.CreatedAt),
        nameof(IRecordMetadata.UpdatedAt),
#if (UseAuth)
        nameof(IRecordMetadata.CreatedBy),
        nameof(IRecordMetadata.UpdatedBy),
        nameof(ISoftDeletable.DeletedBy),
#endif
        nameof(ISoftDeletable.DeletedAt),
    ];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var now = RecordMetadata.Now(time);
#if (UseAuth)
        var actorId = actor.Id;
#endif
        var softDeleted = new HashSet<EntityEntry>();
        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
#if (UseTenancy)
            if (entry.Entity is ITenantOwned owned && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                StampTenant(entry, owned, ((ITenantDbContext)context).OrganizationId);
            }

#endif
            if (entry is { State: EntityState.Deleted, Entity: ISoftDeletable deletable })
            {
                entry.State = EntityState.Modified;
                deletable.DeletedAt = now;
#if (UseAuth)
                deletable.DeletedBy = actorId;
#endif
                softDeleted.Add(entry);
            }

            if (entry is { State: EntityState.Added or EntityState.Modified, Entity: IRecordMetadata metadata })
            {
#if (UseAuth)
                RecordMetadata.Stamp(metadata, entry.State == EntityState.Added, now, actorId);
#else
                RecordMetadata.Stamp(metadata, entry.State == EntityState.Added, now);
#endif
            }

            if (entry.Entity is IAudited && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                var action = softDeleted.Contains(entry) || entry.State == EntityState.Deleted
                    ? AuditAction.Deleted
                    : entry.State == EntityState.Added ? AuditAction.Created : AuditAction.Updated;
                var changes = Changes(entry, action);
                if (action == AuditAction.Updated && changes.Count == 0)
                {
                    continue;
                }

                context.Add(new AuditEntry
                {
                    Id = Guid.CreateVersion7(now),
                    EntityType = entry.Metadata.ClrType.Name,
                    EntityId = string.Join(',', entry.Metadata.FindPrimaryKey()!.Properties.Select(key => entry.Property(key.Name).CurrentValue)),
                    Action = action,
                    Changes = JsonSerializer.Serialize(changes, _changesJson),
#if (UseAuth)
                    ActorId = actorId,
#endif
#if (UseImpersonation)
                    ImpersonatorId = actor.ImpersonatorId,
#endif
#if (UseTenancy)
                    OrganizationId = OrganizationOf(entry.Entity),
#endif
                    OccurredAt = now,
                    TraceId = Activity.Current?.TraceId.ToString(),
                });
            }
        }
    }

#if (UseTenancy)
    /// <summary>
    /// A new row belongs to the current organization unless the code saving it named one (a job for a
    /// given tenant, for example). A row of another organization never saves: the query filter keeps
    /// such rows out, so getting one means a bug.
    /// </summary>
    private static void StampTenant(EntityEntry entry, ITenantOwned owned, Guid? current)
    {
        if (entry.State == EntityState.Added && owned.OrganizationId == Guid.Empty)
        {
            owned.OrganizationId = current
                ?? throw new InvalidOperationException($"A new {entry.Metadata.ClrType.Name} needs an organization, and none was named for this work.");
        }

        if (current is { } organizationId && owned.OrganizationId != organizationId)
        {
            throw new InvalidOperationException($"This {entry.Metadata.ClrType.Name} belongs to another organization than the one this work is for.");
        }

        var original = entry.Property(nameof(ITenantOwned.OrganizationId));
        if (entry.State == EntityState.Modified && original.IsModified && !Equals(original.OriginalValue, original.CurrentValue))
        {
            throw new InvalidOperationException($"A {entry.Metadata.ClrType.Name} cannot move to another organization.");
        }
    }


    /// <summary>
    /// The organization a record belongs to, so its owners can read its history. Add a case for an
    /// audited entity that names its organization without being tenant-owned.
    /// </summary>
    private static Guid? OrganizationOf(object entity) => entity switch
    {
        ITenantOwned owned => owned.OrganizationId,
        Organization organization => organization.Id,
        OrganizationSettings settings => settings.OrganizationId,
        Membership membership => membership.OrganizationId,
        _ => null,
    };

#endif
    /// <summary>Each changed property's value before and after. A deletion records nothing: the row keeps its last values.</summary>
    private static Dictionary<string, AuditChange> Changes(EntityEntry entry, AuditAction action)
    {
        var changes = new Dictionary<string, AuditChange>(StringComparer.Ordinal);
        if (action == AuditAction.Deleted)
        {
            return changes;
        }

        foreach (var property in entry.Properties)
        {
            var metadata = property.Metadata;
            if (_unaudited.Contains(metadata.Name) || metadata.IsConcurrencyToken || metadata.IsShadowProperty()
                || metadata.PropertyInfo?.IsDefined(typeof(NotAuditedAttribute), inherit: true) == true)
            {
                continue;
            }

            if (action == AuditAction.Created)
            {
                changes[metadata.Name] = new AuditChange(null, Value(property.CurrentValue));
            }
            else if (property.IsModified && !Equals(property.OriginalValue, property.CurrentValue))
            {
                changes[metadata.Name] = new AuditChange(Value(property.OriginalValue), Value(property.CurrentValue));
            }
        }

        return changes;
    }

#if (UseGeo)
    /// <summary>A value as the history keeps it: a geometry as WKT text (<c>POINT (28.97 41.01)</c>), not its object graph.</summary>
    private static object? Value(object? value) => value is NetTopologySuite.Geometries.Geometry geometry ? geometry.AsText() : value;
#else
    private static object? Value(object? value) => value;
#endif
}
#if (UseTenancy)

/// <summary>
/// A context with tenant-owned tables: <see cref="AppDbContext"/>, and any feature context that keeps
/// <see cref="ITenantOwned"/> rows. Its tenant query filter and <see cref="AuditableEntityInterceptor"/>
/// both read the organization from here.
/// </summary>
internal interface ITenantDbContext
{
    /// <summary>The organization the context reads and writes for, or null when none was named.</summary>
    Guid? OrganizationId { get; }
}
#endif
