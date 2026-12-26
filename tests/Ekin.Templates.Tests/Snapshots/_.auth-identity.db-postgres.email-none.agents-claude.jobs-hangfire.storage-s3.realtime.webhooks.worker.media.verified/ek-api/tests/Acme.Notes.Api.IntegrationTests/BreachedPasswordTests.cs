using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity.Data;

namespace Acme.Notes.Api.IntegrationTests;

public sealed class BreachedPasswordTests(ApiFactory api)
{
    [Fact]
    public async Task Registration_refuses_a_breached_password()
    {
        using var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/v1/auth/register",
            new RegisterRequest { Email = $"user-{Guid.NewGuid():N}@example.com", Password = FakePwnedPasswords.Breached },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.True(problem.GetProperty("errors").TryGetProperty(BreachedPasswordValidator.ErrorCode, out _));
    }

    [Fact]
    public async Task A_password_change_refuses_a_breached_password()
    {
        var user = await TestUsers.SignInNewUserAsync(api);

        var response = await user.Client.PostAsJsonAsync(
            "/v1/auth/manage/info",
            new InfoRequest { OldPassword = user.Password, NewPassword = FakePwnedPasswords.Breached },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        user.Client.Dispose();
    }
}
