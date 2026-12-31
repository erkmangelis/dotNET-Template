using Microsoft.AspNetCore.SignalR;

namespace MyProject.Api.Features.Realtime;

/// <summary>
/// The SignalR hub at <see cref="RealtimeSetup.HubPath"/>. The server calls <see cref="EventMethod"/>
/// on clients with a <see cref="RealtimeMessage"/>; SignalR handles transports (WebSockets, then
/// server-sent events, then long polling), reconnects and its own keep-alives.
/// </summary>
#if (UseAuth)
/// <remarks>
/// Only signed-in users connect, and <c>Clients.User(id)</c> reaches every connection of that user,
/// matched on the <c>NameIdentifier</c> claim.
/// </remarks>
#endif
internal sealed class RealtimeHub(TimeProvider time) : Hub
{
    public const string EventMethod = "event";
#if (UseAuth)

    /// <summary>
    /// Joins the groups for the organization the client names in the query string (see
    /// <see cref="RealtimeListeners"/>) and the permissions it holds now. Refuses a stranger to the organization.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext() ?? throw new HubException("Real-time connections need an HTTP request.");
        var (listener, refusal) = await RealtimeListeners.ForAsync(http, Context.User!, Context.ConnectionAborted);
        if (listener is null)
        {
            throw new HubException(refusal!.Detail);
        }

        foreach (var group in listener.Groups())
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }
#endif

    /// <summary>A round trip clients can use to check the connection: returns the server's time.</summary>
    public DateTimeOffset Ping() => time.GetUtcNow();
}
