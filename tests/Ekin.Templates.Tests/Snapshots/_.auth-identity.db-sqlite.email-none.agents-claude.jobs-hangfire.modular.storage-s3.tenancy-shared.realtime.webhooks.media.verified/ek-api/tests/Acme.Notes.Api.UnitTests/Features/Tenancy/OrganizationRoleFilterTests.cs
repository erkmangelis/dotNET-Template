using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Acme.Notes.Api.UnitTests.Features.Tenancy;

public sealed class OrganizationRoleFilterTests
{
    private static readonly string[] _managers = [OrganizationRoles.Owner, OrganizationRoles.Admin];

    [Theory]
    [InlineData(OrganizationRoles.Owner)]
    [InlineData(OrganizationRoles.Admin)]
    public void Owners_and_admins_go_on(string role)
    {
        var tenant = new TenantContext();
        tenant.Enter(Guid.CreateVersion7(), role);

        Assert.Null(OrganizationRoleFilter.Refusal(tenant, _managers));
    }

    [Fact]
    public void A_member_is_refused_with_403()
    {
        var tenant = new TenantContext();
        tenant.Enter(Guid.CreateVersion7(), OrganizationRoles.Member);

        var problem = Assert.IsType<ProblemHttpResult>(OrganizationRoleFilter.Refusal(tenant, _managers));
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
    }

    [Fact]
    public void Work_with_no_role_is_refused()
    {
        Assert.NotNull(OrganizationRoleFilter.Refusal(new TenantContext(), _managers));
    }
}
