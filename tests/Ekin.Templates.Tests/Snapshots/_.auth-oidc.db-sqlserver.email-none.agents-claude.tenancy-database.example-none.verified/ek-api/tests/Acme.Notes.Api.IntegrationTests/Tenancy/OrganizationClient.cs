using System.Net.Http.Json;

namespace Acme.Notes.Api.IntegrationTests.Tenancy;

/// <summary>Requests made in one organization, by naming it in the organization header.</summary>
internal static class OrganizationClient
{
    public static async Task<OrganizationResponse> CreateOrganizationAsync(this HttpClient client, string? name = null)
    {
        var response = await client.PostAsJsonAsync("/v1/organizations", new { name = name ?? $"Org {Guid.NewGuid():N}" }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OrganizationResponse>(TestContext.Current.CancellationToken))!;
    }

    public static async Task<HttpResponseMessage> SendInAsync(this HttpClient client, Guid organizationId, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add(TenantResolution.HeaderName, organizationId.ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static Task<HttpResponseMessage> GetInAsync(this HttpClient client, Guid organizationId, string url) =>
        client.SendInAsync(organizationId, HttpMethod.Get, url);

    public static Task<HttpResponseMessage> PostInAsync(this HttpClient client, Guid organizationId, string url, object body) =>
        client.SendInAsync(organizationId, HttpMethod.Post, url, body);

    /// <summary>Invites <paramref name="email"/> and returns the invitation's token.</summary>
    public static async Task<string> InviteAsync(this HttpClient client, Guid organizationId, string email, string role = OrganizationRoles.Member)
    {
        var response = await client.PostAsJsonAsync($"/v1/organizations/{organizationId}/invitations", new { email, role }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedInvitationResponse>(TestContext.Current.CancellationToken))!.Token;
    }

    /// <summary>The caller's personal organization, which requests that name none work in.</summary>
    public static async Task<Guid> PersonalOrganizationIdAsync(this HttpClient client)
    {
        // The first request that needs an organization makes it.
        (await client.GetAsync("/v1/organizations/current", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var organizations = await client.GetFromJsonAsync<OrganizationResponse[]>("/v1/organizations", TestContext.Current.CancellationToken);
        return organizations!.Single(organization => organization.Personal).Id;
    }

    public static Task<HttpResponseMessage> AcceptAsync(this HttpClient client, string token) =>
        client.PostAsJsonAsync("/v1/invitations/accept", new { token }, TestContext.Current.CancellationToken);

    /// <summary>The members of an organization, as a member sees them.</summary>
    public static async Task<MemberResponse[]> MembersAsync(this HttpClient client, Guid organizationId) =>
        (await client.GetFromJsonAsync<MemberResponse[]>($"/v1/organizations/{organizationId}/members", TestContext.Current.CancellationToken))!;
}
