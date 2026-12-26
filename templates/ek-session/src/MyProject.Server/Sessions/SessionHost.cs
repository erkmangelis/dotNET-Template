using System.Net.WebSockets;
using Microsoft.Extensions.Options;

namespace MyProject.Server.Sessions;

/// <summary>
/// Runs one connection: the hello handshake, then reading messages until the client goes away. The
/// handshake picks the highest protocol version both sides speak and starts or resumes a session.
/// </summary>
internal sealed partial class SessionHost(
    SessionRegistry sessions,
#if (UseTokenAuth)
    TokenValidator tokens,
#endif
    RoomRegistry rooms,
    MessageDispatcher dispatcher,
    IOptions<ServerOptions> options,
    ServerMetrics metrics,
    ILogger<SessionHost> logger)
{
    public async Task RunAsync(IClientConnection connection, CancellationToken cancellationToken)
    {
        Session? session = null;
        try
        {
            var hello = await ReceiveHelloAsync(connection, cancellationToken);
            if (hello is null)
            {
                return;
            }

#if (UseTokenAuth)
            if (await tokens.ValidateAsync(hello.AccessToken) is not { } identity)
            {
                Refuse(connection, CloseCodes.Unauthorized, ErrorCodes.Unauthorized, "Send a valid access token in hello.accessToken.", hello.Id);
                return;
            }

            session = Start(connection, hello, identity);
#else
            session = Start(connection, hello);
#endif
            if (session is null)
            {
                return;
            }

            while (await connection.ReceiveAsync(cancellationToken) is { } message)
            {
                metrics.Received(TypeOf(message));
                if (!session.Limiter.TryTake())
                {
                    metrics.Dropped("rate-limited");
                    if (session.ShouldNoticeRateLimit())
                    {
                        session.Reply(new ErrorMessage(ErrorCodes.RateLimited, "Too many messages. Some were dropped.", message.Id));
                    }

                    continue;
                }

                dispatcher.Handle(session, message);
            }
        }
        catch (InvalidMessageException exception)
        {
            Refuse(connection, CloseCodes.InvalidData, ErrorCodes.BadMessage, $"Not a protocol message: {exception.Message}");
        }
        catch (MessageTooBigException)
        {
            connection.Close(CloseCodes.TooBig, "message too big", flush: false);
        }
        catch (UnsupportedMessageTypeException)
        {
            connection.Close(CloseCodes.UnsupportedData, connection.Codec.MessageType == WebSocketMessageType.Text ? "send text frames" : "send binary frames", flush: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is WebSocketException or IOException)
        {
            LogDropped(logger, session?.Id, exception.Message);
        }
        finally
        {
            // A client that closed normally is done: its rooms see it leave now. Any other end keeps
            // the session for Server:ResumeSeconds, so a dropped client can come back to its rooms.
            if (session is not null && session.Detach(connection) && connection.ClientSaidGoodbye && sessions.Remove(session))
            {
                rooms.LeaveAll(session);
            }

            await connection.CompleteAsync();
        }
    }

    private async Task<Hello?> ReceiveHelloAsync(IClientConnection connection, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.HandshakeTimeoutSeconds));
        ClientMessage? first;
        try
        {
            first = await connection.ReceiveAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            connection.Close(CloseCodes.HandshakeTimeout, "no hello", flush: false);
            return null;
        }

        if (first is null)
        {
            return null;
        }

        metrics.Received(TypeOf(first));
        if (first is not Hello hello)
        {
            Refuse(connection, CloseCodes.PolicyViolation, ErrorCodes.HandshakeFirst, "Send hello first.", first.Id);
            return null;
        }

        return hello;
    }

#if (UseTokenAuth)
    private Session? Start(IClientConnection connection, Hello hello, ClientIdentity identity)
#else
    private Session? Start(IClientConnection connection, Hello hello)
#endif
    {
        if (ProtocolVersions.Negotiate(hello.Versions ?? []) is not { } version)
        {
            Refuse(connection, CloseCodes.PolicyViolation, ErrorCodes.UnsupportedVersion,
                $"This server speaks protocol versions {string.Join(", ", ProtocolVersions.Supported)}.", hello.Id);
            return null;
        }

#if (UseTokenAuth)
        // The token's name wins over the one in hello, so nobody can pose as someone else.
        var name = (identity.Name ?? hello.Name ?? "").Trim();
        if (name.Length > 32)
        {
            name = name[..32];
        }
#else
        var name = (hello.Name ?? "").Trim();
#endif
        if (name.Length > 32 || name.Any(char.IsControl))
        {
            Refuse(connection, CloseCodes.PolicyViolation, ErrorCodes.InvalidName, "A name is up to 32 characters, with no control characters.", hello.Id);
            return null;
        }

#if (UseTokenAuth)
        var found = sessions.Find(hello, name.Length == 0 ? "Guest" : name, version, connection.Codec, identity.UserId);
#else
        var found = sessions.Find(hello, name.Length == 0 ? "Guest" : name, version, connection.Codec);
#endif
        if (found is not var (session, resumed))
        {
            Refuse(connection, CloseCodes.TryAgainLater, ErrorCodes.ServerFull, "The server is full. Try again later.", hello.Id);
            return null;
        }

        var (previous, complete) = session.Attach(
            connection,
            current => new Welcome(version, current.Id, current.Token, resumed, options.Value.ResumeSeconds, current.Rooms),
            resumed ? hello.Resume!.LastSeq : null);
        previous?.Close(CloseCodes.Replaced, "resumed elsewhere");
        if (!complete)
        {
            // Some missed messages are gone: send each room again from fresh state instead.
            foreach (var room in session.Rooms)
            {
                dispatcher.Handle(session, new Join(room));
            }
        }

        LogStarted(logger, session.Id, version, resumed);
        return session;
    }

    private static void Refuse(IClientConnection connection, int closeCode, string errorCode, string message, int? replyTo = null)
    {
        connection.TrySend(new OutboundMessage(connection.Codec.Encode(new ErrorMessage(errorCode, message, replyTo)), Reliable: false));
        connection.Close(closeCode, errorCode);
    }

    private static string TypeOf(ClientMessage message) => message switch
    {
        Hello => "hello",
        Join => "join",
        Leave => "leave",
        Input => "input",
        Chat => "chat",
        Ping => "ping",
        _ => "other",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId} connected with protocol {Version} (resumed: {Resumed})")]
    private static partial void LogStarted(ILogger logger, string sessionId, int version, bool resumed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection of session {SessionId} dropped: {Reason}")]
    private static partial void LogDropped(ILogger logger, string? sessionId, string reason);
}
