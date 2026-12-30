using Microsoft.Extensions.DependencyInjection;

namespace Acme.Notes.Api.IntegrationTests.Tenancy;

internal static class TenantScopes
{
    /// <summary>Makes a test's scope work for <paramref name="organizationId"/>, as a request naming it would.</summary>
    public static IServiceProvider ForOrganization(this IServiceProvider services, Guid organizationId)
    {
        services.GetRequiredService<TenantContext>().Enter(organizationId);
        return services;
    }
}
