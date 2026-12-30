using System.Net;

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>Admin endpoints check permissions, which come from roles. Everyone else is refused.</summary>
public sealed class PermissionTests(ApiFactory api)
{
    /// <summary>An admin endpoint an auditor may read.</summary>
    private const string AdminList = "/v1/admin/audit";

    [Fact]
    public async Task Signed_out_callers_get_401()
    {
        using var anonymous = api.CreateClient();

        var response = await anonymous.GetAsync(AdminList, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Users_without_the_permission_get_403()
    {
        var member = await TestUsers.SignInNewUserAsync(api);

        var response = await member.Client.GetAsync(AdminList, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        member.Client.Dispose();
    }
}
