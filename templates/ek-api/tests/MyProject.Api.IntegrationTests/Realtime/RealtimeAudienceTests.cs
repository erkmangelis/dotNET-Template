using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Realtime;

/// <summary>Messages for a group (a permission, an organization) reach its members only.</summary>
public sealed class RealtimeAudienceTests(ApiFactory api)
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task A_permission_audience_reaches_only_those_who_hold_it()
    {
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);
        var plain = await TestUsers.SignInNewUserAsync(api);
        using var timeout = Timeout();
        await using var auditorEvents = await ListenAsync(auditor.Client, "", timeout.Token);
        await using var plainEvents = await ListenAsync(plain.Client, "", timeout.Token);
        var type = UniqueType();

        await PublishAsync(RealtimeAudience.WithPermission(Permissions.AuditRead), type);
        await PublishAsync(RealtimeAudience.User(await UserIdAsync(plain.Client)), "test.marker");

        Assert.Equal(type, (await NextAsync(auditorEvents, type)).EventType);
        // Events arrive in order: the marker comes first only if the permission's event never came.
        Assert.Equal("test.marker", (await NextAsync(plainEvents, type, "test.marker")).EventType);
    }

    [Fact]
    public async Task A_signalr_client_joins_the_groups_of_its_permissions()
    {
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);
        var type = UniqueType();
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, RealtimeSetup.HubPath), options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                options.WebSocketFactory = (context, cancellationToken) =>
                {
                    var client = api.Server.CreateWebSocketClient();
                    client.ConfigureRequest = request => request.Headers.Authorization = $"Bearer {auditor.AccessToken}";
                    return new ValueTask<System.Net.WebSockets.WebSocket>(client.ConnectAsync(context.Uri, cancellationToken));
                };
                options.AccessTokenProvider = () => Task.FromResult<string?>(auditor.AccessToken);
            })
            .Build();
        connection.On<JsonElement>(RealtimeHub.EventMethod, message =>
        {
            if (message.GetProperty("type").GetString() == type)
            {
                heard.TrySetResult();
            }
        });
        await connection.StartAsync(TestContext.Current.CancellationToken);
        // The handshake completes before OnConnectedAsync has joined the groups; the server handles a
        // call only after it, so the round trip makes sure the client is in its groups.
        await connection.InvokeAsync<DateTimeOffset>(nameof(RealtimeHub.Ping), TestContext.Current.CancellationToken);

        await PublishAsync(RealtimeAudience.WithPermission(Permissions.AuditRead), type);

        await heard.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    }
#if (UseTenancy)

    [Fact]
    public async Task An_organization_event_reaches_the_members_connected_to_it()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var outsider = await TestUsers.SignInNewUserAsync(api);
        var organization = await owner.Client.CreateOrganizationAsync();
        using var timeout = Timeout();
        await using var ownerEvents = await ListenAsync(owner.Client, $"?organization={organization.Id}", timeout.Token);
        await using var outsiderEvents = await ListenAsync(outsider.Client, "", timeout.Token);
        var type = UniqueType();

        // The way a feature publishes: the event names the organization, and real-time follows it.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppEvents>().PublishAsync(
                new AppEvent(type, UserId: null, new { organization.Id }) { OrganizationId = organization.Id }, TestContext.Current.CancellationToken);
        }

        await PublishAsync(RealtimeAudience.User(await UserIdAsync(outsider.Client)), "test.marker");

        var heard = await NextAsync(ownerEvents, type);
        Assert.Equal(organization.Id, JsonSerializer.Deserialize<JsonElement>(heard.Data).GetProperty("data").GetProperty("id").GetGuid());
        Assert.Equal("test.marker", (await NextAsync(outsiderEvents, type, "test.marker")).EventType);
    }

    [Fact]
    public async Task Naming_an_organization_you_are_not_in_is_refused()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var outsider = await TestUsers.SignInNewUserAsync(api);
        var organization = await owner.Client.CreateOrganizationAsync();

        using var refused = await outsider.Client.GetAsync(new Uri($"/v1/realtime/events?organization={organization.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        using var malformed = await outsider.Client.GetAsync(new Uri("/v1/realtime/events?organization=not-an-id", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }
#endif

    private async Task PublishAsync(RealtimeAudience audience, string type) =>
        await api.Services.GetRequiredService<IRealtimePublisher>().PublishAsync(audience, type, new { }, TestContext.Current.CancellationToken);

    private static async Task<string> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/v1/me", TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;

    /// <summary>An open event stream, past its <c>connected</c> event, so everything published from now on arrives.</summary>
    private static async Task<EventStream> ListenAsync(HttpClient client, string query, CancellationToken cancellationToken)
    {
        var response = await client.GetAsync(new Uri($"/v1/realtime/events{query}", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = SseParser.Create(await response.Content.ReadAsStreamAsync(cancellationToken)).EnumerateAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(RealtimeEndpoints.ConnectedEvent, events.Current.EventType);
        return new EventStream(response, events);
    }

    /// <summary>The next event of one of <paramref name="types"/>; other tests' events and heartbeats are skipped.</summary>
    private static async Task<SseItem<string>> NextAsync(EventStream stream, params string[] types)
    {
        while (await stream.Events.MoveNextAsync())
        {
            if (types.Contains(stream.Events.Current.EventType))
            {
                return stream.Events.Current;
            }
        }

        throw new InvalidOperationException("The event stream ended.");
    }

    private static string UniqueType() => $"test.group.{Guid.NewGuid():N}";

    private static CancellationTokenSource Timeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(_wait);
        return timeout;
    }

    private sealed class EventStream(HttpResponseMessage response, IAsyncEnumerator<SseItem<string>> events) : IAsyncDisposable
    {
        public IAsyncEnumerator<SseItem<string>> Events { get; } = events;

        public async ValueTask DisposeAsync()
        {
            await Events.DisposeAsync();
            response.Dispose();
        }
    }
}
