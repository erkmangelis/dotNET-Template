using System.Net;
using System.Net.Http.Json;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>Each organization's own settings, who may change them, and what they change.</summary>
public sealed class OrganizationSettingsTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_organization_has_the_default_settings()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var settings = await alice.Client.GetFromJsonAsync<OrganizationSettingsResponse>($"/v1/organizations/{organization.Id}/settings", Token);

        Assert.Null(settings!.Language);
        Assert.Null(settings.TimeZone);
#if (UseImpersonation)
        Assert.True(settings.AllowSupportAccess);
#endif
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Owners_change_the_settings_and_members_only_read_them()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();

        var changed = await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { language = "tr", timeZone = "Europe/Istanbul" }, Token);
        var byMember = await bob.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { language = "en" }, Token);
        var read = await bob.Client.GetFromJsonAsync<OrganizationSettingsResponse>($"/v1/organizations/{organization.Id}/settings", Token);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal(("tr", "Europe/Istanbul"), (read!.Language, read.TimeZone));
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Another_organizations_settings_are_not_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var mallory = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var read = await mallory.Client.GetAsync($"/v1/organizations/{organization.Id}/settings", Token);
        var changed = await mallory.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { language = "tr" }, Token);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, changed.StatusCode);
        alice.Client.Dispose();
        mallory.Client.Dispose();
    }

    [Theory]
    [InlineData("xx", null)]
    [InlineData(null, "Mars/Olympus")]
    [InlineData(null, "Turkey Standard Time")]
    public async Task A_language_the_api_does_not_speak_or_an_unknown_time_zone_is_refused(string? language, string? timeZone)
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var changed = await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { language, timeZone }, Token);

        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task The_organizations_language_answers_callers_who_ask_for_none()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { language = "tr" }, Token)).EnsureSuccessStatusCode();

        var unasked = await alice.Client.GetInAsync(organization.Id, "/v1/organizations/current");
        using var asked = new HttpRequestMessage(HttpMethod.Get, "/v1/organizations/current");
        asked.Headers.Add(TenantResolution.HeaderName, organization.Id.ToString());
        asked.Headers.AcceptLanguage.ParseAdd("en");
        var askedResponse = await alice.Client.SendAsync(asked, Token);

        Assert.Equal("tr", Assert.Single(unasked.Content.Headers.ContentLanguage));
        Assert.Equal("en", Assert.Single(askedResponse.Content.Headers.ContentLanguage));
        alice.Client.Dispose();
    }
}
