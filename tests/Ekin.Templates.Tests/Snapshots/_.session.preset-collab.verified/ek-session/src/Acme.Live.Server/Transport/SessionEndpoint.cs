using System.Globalization;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Transport;

internal static partial class SessionEndpoint
{
    /// <summary>
    /// The WebSocket endpoint. Before a connection is accepted it must be a WebSocket request, the
    /// server must not be stopping, a browser's Origin must be allowed, and its IP address must have
    /// a free connection slot. Pings keep idle connections alive and find dead ones.
    /// </summary>
    public static WebApplication MapSessionEndpoint(this WebApplication app, string path)
    {
        app.Map(path, HandleAsync).DisableRequestTimeout();
        return app;
    }

    private static async Task HandleAsync(
        HttpContext context,
        SessionHost host,
        ConnectionLimiter limiter,
        DrainState drain,
        MessageCodecs codecs,
        IOptions<ServerOptions> options,
        ServerMetrics metrics,
        IHostEnvironment environment,
        ILoggerFactory loggers)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            context.Response.Headers.Upgrade = "websocket";
            return;
        }

        if (drain.IsDraining)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = options.Value.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return;
        }

        if (!IsAllowedOrigin(context.Request.Headers.Origin.ToString(), options.Value, environment))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var address = context.Connection.RemoteIpAddress;
        if (!limiter.TryAcquire(address))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        if (codecs.Negotiate(context.WebSockets.WebSocketRequestedProtocols) is not { } codec)
        {
            limiter.Release(address);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync($"Ask for one of these subprotocols: {string.Join(", ", codecs.All.Select(c => c.Subprotocol))}.");
            return;
        }

        metrics.ConnectionOpened();
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
            {
                SubProtocol = context.WebSockets.WebSocketRequestedProtocols.Count == 0 ? null : codec.Subprotocol,
                KeepAliveInterval = TimeSpan.FromSeconds(15),
                KeepAliveTimeout = TimeSpan.FromSeconds(15),
            });
            using var connection = new WebSocketConnection(socket, address, codec, options.Value, metrics, loggers.CreateLogger<WebSocketConnection>());
            connection.StartSending(context.RequestAborted);
            await host.RunAsync(connection, context.RequestAborted);
        }
        finally
        {
            metrics.ConnectionClosed();
            limiter.Release(address);
        }
    }

    /// <summary>
    /// Requests without an Origin header come from game engines, apps and servers, not browsers, and
    /// pass. A browser's origin must be listed in <c>Server:AllowedOrigins</c>; with an empty list,
    /// any browser may connect in Development and none elsewhere. This stops another web site from
    /// opening connections with your users' browsers (cross-site WebSocket hijacking).
    /// </summary>
    internal static bool IsAllowedOrigin(string origin, ServerOptions options, IHostEnvironment environment) =>
        string.IsNullOrEmpty(origin)
        || (options.AllowedOrigins.Length == 0 && environment.IsDevelopment())
        || options.AllowedOrigins.Any(allowed => string.Equals(allowed.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
}
