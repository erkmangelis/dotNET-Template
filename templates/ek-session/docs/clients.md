# Clients

Any client that speaks the protocol in [docs/protocol.md](protocol.md) can play: open the
connection, send `hello`, keep the resume token, reconnect with it after a drop.
<!--#if (UseWeb) -->
The web app (`web/src/main.ts`) does all of it in a browser. Below are the same
<!--#else -->
The Development test page (`src/MyProject.Server/wwwroot/client.js`) does all of it in a browser. Below are the same
<!--#endif -->
steps for Godot and Unity. They are starting points to copy into your game, not libraries.

Every client should:

- send `hello` first and wait for `welcome`;
- remember `welcome.token` and the highest `seq` seen, and send both in `hello.resume` when it
  reconnects after a drop (1006, 1012, 1013, 4002), waiting 1 s, 2 s, 4 s up to 10 s between tries;
- not reconnect after 1008, 4001 or a close it asked for;
- treat `state` as droppable: show the newest `tick`, ignore older ones;
- show chat and names as plain text, never as markup.
<!--#if (UseTokenAuth) -->
- put an access token from your identity provider in `hello.accessToken` (in Development,
  `POST /dev/token?name=Ana` gives one), and get a new one after a 4004 close.
<!--#endif -->

## Godot 4 (GDScript, WebSocket)

Godot's `WebSocketPeer` is polled from `_process`, so messages arrive on the main thread.

```gdscript
extends Node

const URL := "ws://localhost:5090/ws"

var socket := WebSocketPeer.new()
var said_hello := false
var session_token := ""
var last_seq := 0
var retry := 0
<!--#if (UseTokenAuth) -->
var access_token := ""  # from your identity provider; set it before connecting
<!--#endif -->

func _ready() -> void:
	socket.connect_to_url(URL)

func _process(_delta: float) -> void:
	socket.poll()
	match socket.get_ready_state():
		WebSocketPeer.STATE_OPEN:
			if not said_hello:
				_hello()
			while socket.get_available_packet_count() > 0:
				_receive(JSON.parse_string(socket.get_packet().get_string_from_utf8()))
		WebSocketPeer.STATE_CLOSED:
			var code := socket.get_close_code()
			if code in [1000, 1008, 4001]:
				set_process(false)
				return
			# Dropped: try again with the same token after a growing delay.
			set_process(false)
			await get_tree().create_timer(min(pow(2, retry), 10)).timeout
			retry += 1
			said_hello = false
			socket = WebSocketPeer.new()
			socket.connect_to_url(URL)
			set_process(true)

func _hello() -> void:
	said_hello = true
	var hello := {"type": "hello", "versions": [1], "name": "Player"}
<!--#if (UseTokenAuth) -->
	hello["accessToken"] = access_token
<!--#endif -->
	if session_token != "":
		hello["resume"] = {"token": session_token, "lastSeq": last_seq}
	send(hello)

func send(message: Dictionary) -> void:
	socket.send_text(JSON.stringify(message))

func _receive(message: Dictionary) -> void:
	if message.has("seq"):
		last_seq = int(message["seq"])
	match message["type"]:
		"welcome":
			retry = 0
			session_token = message["token"]
			if not message["resumed"]:
				send({"type": "join", "room": "lobby"})
		"joined":
			print("in ", message["room"], " with ", message["members"].size(), " members")
		"state":
			pass  # draw message["data"]; ignore a tick older than the last one drawn
		"chat":
			print(message["from"]["name"], ": ", message["text"])
		"error":
			push_warning(message["code"] + ": " + message["message"])

# An input for the room's game, for example: send({"type": "input", "room": "lobby", "data": {"dx": 1, "dy": 0}})
```

## Unity (C#, WebSocket)

`System.Net.WebSockets.ClientWebSocket` works in desktop, mobile and console builds; WebGL builds
need a JavaScript-backed WebSocket package instead. Messages arrive on a background task, so they
go through a queue and are handled in `Update`. JSON here uses Unity's `JsonUtility` to read the
`type`; use `Newtonsoft.Json` (the `com.unity.nuget.newtonsoft-json` package) for the rest of each
message.

```csharp
using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public sealed class SessionClient : MonoBehaviour
{
    [Serializable] private sealed class Envelope { public string type; public long seq; public string token; public bool resumed; }

    private readonly ConcurrentQueue<string> _inbox = new();
    private readonly CancellationTokenSource _quit = new();
    private ClientWebSocket _socket;
    private string _sessionToken = "";
    private long _lastSeq;
<!--#if (UseTokenAuth) -->
    public string AccessToken = ""; // from your identity provider
<!--#endif -->

    private async void Start() => await ConnectAsync();

    private async Task ConnectAsync()
    {
        for (var retry = 0; !_quit.IsCancellationRequested; retry++)
        {
            _socket = new ClientWebSocket();
<!--#if (UseMessagePack) -->
            // For MessagePack frames: _socket.Options.AddSubProtocol("ek-msgpack"), and read and
            // write binary frames with MessagePack-CSharp (MessagePackSerializer.ConvertToJson).
<!--#endif -->
            try
            {
                await _socket.ConnectAsync(new Uri("ws://localhost:5090/ws"), _quit.Token);
                var resume = _sessionToken.Length > 0 ? $",\"resume\":{{\"token\":\"{_sessionToken}\",\"lastSeq\":{_lastSeq}}}" : "";
<!--#if (UseTokenAuth) -->
                await SendAsync($"{{\"type\":\"hello\",\"versions\":[1],\"accessToken\":\"{AccessToken}\"{resume}}}");
<!--#else -->
                await SendAsync($"{{\"type\":\"hello\",\"versions\":[1],\"name\":\"Player\"{resume}}}");
<!--#endif -->
                retry = 0;
                await ReceiveLoopAsync();
            }
            catch (WebSocketException)
            {
            }

            var code = (int?)_socket.CloseStatus;
            if (code is 1000 or 1008 or 4001)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(Math.Pow(2, retry), 10)));
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        while (_socket.State == WebSocketState.Open)
        {
            var count = 0;
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), _quit.Token);
                count += result.Count;
            }
            while (!result.EndOfMessage);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            _inbox.Enqueue(Encoding.UTF8.GetString(buffer, 0, count));
        }
    }

    public Task SendAsync(string json) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, _quit.Token);

    private void Update()
    {
        while (_inbox.TryDequeue(out var json))
        {
            var message = JsonUtility.FromJson<Envelope>(json);
            if (message.seq > 0) _lastSeq = message.seq;
            switch (message.type)
            {
                case "welcome":
                    _sessionToken = message.token;
                    if (!message.resumed) _ = SendAsync("{\"type\":\"join\",\"room\":\"lobby\"}");
                    break;
                case "state":
                    // Parse the game's state and draw it; skip a tick older than the last one drawn.
                    break;
            }
        }
    }

    private void OnDestroy()
    {
        _quit.Cancel();
        _socket?.Abort();
    }
}
```
<!--#if (UseUdp) -->

## UDP with LiteNetLib

Besides WebSocket, the server listens for UDP on `Udp:Port` (5091) with
[LiteNetLib](https://github.com/RevenantX/LiteNetLib), which runs in Unity and in Godot's .NET
build. It suits fast-paced games: room state goes out unreliable, so a lost packet is never resent
and never holds up newer ones, while everything else is reliable and ordered.

1. Connect with the connection key (`Udp:ConnectionKey`, `ek-app-slug/1`) and, optionally, the
   encoding name (`ek-json` or `ek-msgpack`) written after it.
2. Wait for LiteNetLib's connected event: anything sent before it is lost.
3. Send the same protocol messages as over WebSocket, one per packet, reliable and ordered: `hello`
   first. The server answers on channel 0 (reliable) and channel 1 (room state).
4. A disconnect from the server carries the close code (an int) and a reason (a string).

```csharp
using System.Net;
using System.Text;
using LiteNetLib;
using LiteNetLib.Utils;

var listener = new EventBasedNetListener();
var client = new NetManager(listener) { ChannelsCount = 2, UnsyncedEvents = false };
client.Start();
var request = new NetDataWriter();
request.Put("ek-app-slug/1");
request.Put("ek-json");
listener.PeerConnectedEvent += server =>
    server.Send(Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"versions\":[1],\"name\":\"Player\"}"), 0, DeliveryMethod.ReliableOrdered);
listener.NetworkReceiveEvent += (server, reader, channel, method) =>
    Debug.Log(Encoding.UTF8.GetString(reader.GetRemainingBytes())); // a protocol message
listener.PeerDisconnectedEvent += (server, info) =>
{
    if (info.AdditionalData.AvailableBytes >= 4)
    {
        Debug.Log($"closed {info.AdditionalData.GetInt()}: {info.AdditionalData.GetString()}");
    }
};
client.Connect(new IPEndPoint(IPAddress.Loopback, 5091), request);
// In Update: client.PollEvents();
```

UDP packets are not encrypted. Anyone on the path can read them and, while a session lives, could
send packets as that client. That is fine for game state on the public internet, but keep secrets
off UDP:
<!--#if (UseTokenAuth) -->
the access token in `hello` travels in the clear here, so give UDP clients short-lived tokens meant
only for this server, or have them say hello over WebSocket (TLS) when the token matters.
<!--#else -->
send nothing over it that you would not show other players.
<!--#endif -->
<!--#endif -->
