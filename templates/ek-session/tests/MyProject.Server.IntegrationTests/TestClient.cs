using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
#if (UseMessagePack)
using MessagePack;
#endif

namespace MyProject.Server.IntegrationTests;

/// <summary>
/// A test's end of a WebSocket: sends JSON and waits for a given message type. A binary client
/// (the ek-msgpack subprotocol) writes and reads the same messages as MessagePack.
/// </summary>
public sealed class TestClient(WebSocket socket, bool binary = false, string? accessToken = null) : IAsyncDisposable
{
    public static readonly int[] Versions = [1];

    private readonly byte[] _buffer = new byte[64 * 1024];

    public WebSocket Socket => socket;

    /// <summary>True for a MessagePack client (the ek-msgpack subprotocol).</summary>
    public bool Binary => binary;

    /// <summary>The token this client puts in hello; null without sign-in.</summary>
    public string? AccessToken => accessToken;

    /// <summary>Says hello: the protocol versions, a name, a resume request and, with sign-in, the access token.</summary>
    public Task HelloAsync(string? name = null, object? resume = null, int[]? versions = null) =>
        SendAsync(new Dictionary<string, object?>
        {
            ["type"] = "hello",
            ["versions"] = versions ?? Versions,
            ["name"] = name,
            ["resume"] = resume,
#if (UseTokenAuth)
            ["accessToken"] = AccessToken,
#endif
        });

    public Task SendAsync(object message) => SendTextAsync(JsonSerializer.Serialize(message, JsonSerializerOptions.Web));

    public Task SendTextAsync(string text) =>
#if (UseMessagePack)
        binary
            ? socket.SendAsync(MessagePackSerializer.ConvertFromJson(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Binary, endOfMessage: true, TestContext.Current.CancellationToken)
            : socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, TestContext.Current.CancellationToken);
#else
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, TestContext.Current.CancellationToken);
#endif

    /// <summary>The frame type of the last message read: text for JSON, binary for MessagePack.</summary>
    public WebSocketMessageType LastMessageType { get; private set; }

    /// <summary>The next message of <paramref name="type"/>, skipping others (room state ticks, mostly).</summary>
    public async Task<JsonElement> ReceiveAsync(string type)
    {
        while (true)
        {
            var message = await NextAsync() ?? throw new InvalidOperationException($"Closed ({socket.CloseStatus}) while waiting for {type}.");
            if (message.GetProperty("type").GetString() == type)
            {
                return message;
            }
        }
    }

    /// <summary>Reads until the server closes, and returns its close code.</summary>
    public async Task<int?> ClosedAsync()
    {
        while (await NextAsync() is not null)
        {
        }

        return (int?)socket.CloseStatus;
    }

    /// <summary>The next message, or null once nothing has come for <paramref name="quiet"/>.</summary>
    public async Task<JsonElement?> NextOrQuietAsync(TimeSpan quiet)
    {
        try
        {
            return await NextAsync(quiet);
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<JsonElement?> NextAsync(TimeSpan? wait = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(wait ?? TimeSpan.FromSeconds(10));
        var count = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(_buffer.AsMemory(count), timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            count += result.Count;
            if (result.EndOfMessage)
            {
                LastMessageType = result.MessageType;
#if (UseMessagePack)
                if (binary)
                {
                    return JsonDocument.Parse(MessagePackSerializer.ConvertToJson(_buffer.AsSpan(0, count))).RootElement.Clone();
                }

#endif
                return JsonDocument.Parse(_buffer.AsMemory(0, count)).RootElement.Clone();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (socket.State == WebSocketState.Open)
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }

        socket.Dispose();
    }
}
