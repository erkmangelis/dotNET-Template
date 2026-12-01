#if (UseLayered)
namespace MyProject.Domain.Common;
#elif (UseModular)
namespace MyProject.SharedKernel;
#else
namespace MyProject.Api.Common;
#endif

/// <summary>
/// Rows that belong to one organization. Saving one fills in the current organization, and the
/// <see cref="TenantFilter.Name"/> query filter leaves out every other organization's rows, so no
/// query has to remember to filter by tenant. Implement it on every entity a tenant owns.
/// </summary>
internal interface ITenantOwned
{
    Guid OrganizationId { get; set; }
}

internal static class TenantFilter
{
    /// <summary>
    /// The name of the query filter that keeps other organizations' rows out. Only work that serves
    /// every tenant at once (cleanup, platform admin) turns it off, with
    /// <c>IgnoreQueryFilters([TenantFilter.Name])</c>, so each place that crosses tenants is easy to find.
    /// </summary>
    public const string Name = "Tenant";
}
