using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Sessions;

/// <summary>
/// Acts on one client message after the handshake. Runs on the connection's receive loop, so one
/// client's messages are handled in the order they were sent. Work for a room goes into the room's
/// inbox and returns at once; nothing here waits on another client. A handler you add that needs a
/// scoped service (a DbContext, say) makes a scope for that one message with
/// <see cref="IServiceScopeFactory"/>; never resolve scoped services from the root provider.
/// </summary>
internal sealed class MessageDispatcher(RoomRegistry rooms, RoomTickets tickets, IOptions<ServerOptions> server, IOptions<RoomOptions> roomOptions)
{
    public void Handle(Session session, ClientMessage message)
    {
        switch (message)
        {
            case Ping:
                session.Reply(new Pong());
                break;
            case Join join when !RoomRegistry.IsValidName(join.Room):
                session.Reply(Error(ErrorCodes.InvalidRoom, "Room names are 1 to 32 lower-case letters, digits and dashes.", join));
                break;
            case Join join when session.RoomCount >= server.Value.MaxRoomsPerSession && !session.Rooms.Contains(join.Room):
                session.Reply(Error(ErrorCodes.TooManyRooms, $"A session can be in {server.Value.MaxRoomsPerSession} rooms at most.", join));
                break;
            case Join join:
                string? role = null;
                if (join.Ticket is { } ticket)
                {
                    if (tickets.Read(ticket, join.Room, session.UserId) is not { } granted)
                    {
                        session.Reply(Error(ErrorCodes.BadTicket, "That ticket is not for this room, or it has expired. Ask for a new one.", join));
                        break;
                    }

                    role = granted.Role;
                }

                Reply(session, rooms.PostOrStart(join.Room, new RoomWork.JoinRoom(session, role), session.Connection?.RemoteAddress), join);
                break;
            case Leave leave:
                Reply(session, rooms.Post(leave.Room, new RoomWork.LeaveRoom(session, Notify: true)), leave);
                break;
            case Input input:
                Reply(session, rooms.Post(input.Room, new RoomWork.GameInput(session, input.Data, input.Id)), input);
                break;
            case Chat chat when !roomOptions.Value.AllowChat:
                session.Reply(Error(ErrorCodes.ChatOff, "Chat is turned off on this server.", chat));
                break;
            case Chat chat when !IsValidText(chat.Text):
                session.Reply(Error(ErrorCodes.InvalidText, $"Chat is 1 to {roomOptions.Value.MaxChatLength} characters of text, with no control characters.", chat));
                break;
            case Chat chat:
                Reply(session, rooms.Post(chat.Room, new RoomWork.SendChat(session, chat.Text.Trim())), chat);
                break;
            case Hello hello:
                session.Reply(Error(ErrorCodes.BadMessage, "hello is only the first message.", hello));
                break;
        }
    }

    private bool IsValidText(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Length <= roomOptions.Value.MaxChatLength
        && !text.Any(char.IsControl);

    private static void Reply(Session session, string? error, ClientMessage message)
    {
        if (error is not null)
        {
            session.Reply(Error(error, Describe(error), message));
        }
    }

    private static ErrorMessage Error(string code, string text, ClientMessage message) => new(code, text, message.Id);

    private static string Describe(string code) => code switch
    {
        ErrorCodes.NotInRoom => "You are not in that room.",
        ErrorCodes.ServerFull => "The server runs as many rooms as it may. Try another time.",
        ErrorCodes.NoSuchRoom => "There is no room by that name.",
        ErrorCodes.TooManyRooms => "Your address has opened as many rooms as it may. Join a running room, or wait for one to close.",
        ErrorCodes.Busy => "The room is busy. Send less, or try again shortly.",
        _ => code,
    };
}
