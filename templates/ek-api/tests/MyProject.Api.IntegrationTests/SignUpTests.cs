using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity.Data;

namespace MyProject.Api.IntegrationTests;

/// <summary><c>SignUp:Mode</c>, and admins adding people by email whatever the mode.</summary>
public sealed class SignUpTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Closed_sign_up_refuses_registration()
    {
        await using var closed = api.WithWebHostBuilder(builder => builder.UseSetting("SignUp:Mode", "Closed"));
        using var client = closed.CreateClient();

        var response = await client.PostAsJsonAsync("/v1/auth/register", new RegisterRequest { Email = NewEmail(), Password = TestUsers.Password }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("sign_up_closed", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_admin_adds_a_person_who_chooses_a_password_with_the_emailed_code_and_signs_in()
    {
        await using var closed = api.WithWebHostBuilder(builder => builder.UseSetting("SignUp:Mode", "Closed"));
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        using var adminClient = closed.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = admin.Client.DefaultRequestHeaders.Authorization;
        using var client = closed.CreateClient();
        var email = NewEmail();

        var added = await adminClient.PostAsJsonAsync("/v1/admin/users", new { email, roles = new[] { Roles.Auditor } }, Token);
        var again = await adminClient.PostAsJsonAsync("/v1/admin/users", new { email }, Token);
        var reset = await client.PostAsJsonAsync("/v1/auth/resetPassword", new ResetPasswordRequest { Email = email, ResetCode = api.Emails.ResetCodeFor(email), NewPassword = TestUsers.Password }, Token);
        var tokens = await TestUsers.LoginAsync(client, email, TestUsers.Password, Token);

        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal([Roles.Auditor], (await added.Content.ReadFromJsonAsync<AdminUserResponse>(Token))!.Roles);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken));
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Only_admins_add_people()
    {
        var user = await TestUsers.SignInNewUserAsync(api);

        var response = await user.Client.PostAsJsonAsync("/v1/admin/users", new { email = NewEmail() }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        user.Client.Dispose();
    }
#if (UseTenancy)

    [Fact]
    public async Task Invite_only_sign_up_takes_an_invited_email_and_refuses_others()
    {
        await using var inviteOnly = api.WithWebHostBuilder(builder => builder.UseSetting("SignUp:Mode", "InviteOnly"));
        var owner = await TestUsers.SignInNewUserAsync(api);
        var organization = await owner.Client.CreateOrganizationAsync();
        var invited = NewEmail();
        await owner.Client.InviteAsync(organization.Id, invited);
        using var client = inviteOnly.CreateClient();

        var accepted = await client.PostAsJsonAsync("/v1/auth/register", new RegisterRequest { Email = invited, Password = TestUsers.Password }, Token);
        var refused = await client.PostAsJsonAsync("/v1/auth/register", new RegisterRequest { Email = NewEmail(), Password = TestUsers.Password }, Token);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        owner.Client.Dispose();
    }
#endif
}
