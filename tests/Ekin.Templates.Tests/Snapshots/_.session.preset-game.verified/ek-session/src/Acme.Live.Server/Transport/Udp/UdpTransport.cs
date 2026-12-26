using System.Collections.Concurrent;
using LiteNetLib;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Transport.Udp;

/// <summary>
/// A LiteNetLib listener beside the WebSocket endpoint, for native clients (game engines) that
/// want UDP. A client connects with the connection key and, optionally, a codec name
/// (<c>ek-json</c> or <c>ek-msgpack</c>); after that it speaks the same protocol as over
/// WebSocket, starting with hello. Packets are not encrypted: see docs/transports.md.
/// </summary>
internal sealed partial class UdpTransport : BackgroundService
{
    private readonly ConcurrentDictionary<int, UdpConnection> _connections = new();

    // The codec a client asked for, from its connection request until LiteNetLib reports it connected.
    private readonly ConcurrentDictionary<string, IMessageCodec> _accepting = new(StringComparer.Ordinal);
    private readonly NetManager _manager;
    private readonly Lock _stopLock = new();
    private readonly IOptions<UdpOptions> _options;
    private readonly IOptions<ServerOptions> _server;
    private readonly MessageCodecs _codecs;
    private readonly SessionHost _host;
    private readonly ConnectionLimiter _limiter;
    private readonly DrainState _drain;
    private readonly ServerMetrics _metrics;
    private readonly ILogger<UdpTransport> _logger;
    private CancellationToken _stopping;

    public UdpTransport(
        IOptions<UdpOptions> options,
        IOptions<ServerOptions> server,
        MessageCodecs codecs,
        SessionHost host,
        ConnectionLimiter limiter,
        DrainState drain,
        ServerMetrics metrics,
        ILogger<UdpTransport> logger)
    {
        _options = options;
        _server = server;
        _codecs = codecs;
        _host = host;
        _limiter = limiter;
        _drain = drain;
        _metrics = metrics;
        _logger = logger;
        var listener = new EventBasedNetListener();
        listener.ConnectionRequestEvent += OnConnectionRequest;
        listener.PeerConnectedEvent += OnPeerConnected;
        listener.NetworkReceiveEvent += (peer, reader, _, _) =>
        {
            if (_connections.TryGetValue(peer.Id, out var connection))
            {
                connection.Deliver(reader.GetRemainingBytesSpan());
            }
        };
        listener.PeerDisconnectedEvent += (peer, info) =>
        {
            if (_connections.TryRemove(peer.Id, out var connection))
            {
                connection.Disconnected(info.Reason);
            }
        };

        // Events run on LiteNetLib's own thread instead of a polling loop; each handler only hands work on.
        _manager = new NetManager(listener)
        {
            UnsyncedEvents = true,
            AutoRecycle = true,
            ChannelsCount = 2,
            DisconnectTimeout = options.Value.DisconnectTimeoutSeconds * 1000,
        };
    }

    /// <summary>The port the listener got, once started: the configured one, or a free one for port 0.</summary>
    public int LocalPort => _manager.LocalPort;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_manager.Start(_options.Value.Port))
        {
            throw new InvalidOperationException($"Could not listen on UDP port {_options.Value.Port}.");
        }

        LogListening(_logger, _manager.LocalPort);
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // Sessions were told to come back (server-closing) while draining; this sends the disconnects.
        StopManager(sendDisconnectMessages: true);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        StopManager(sendDisconnectMessages: false);
        base.Dispose();
    }

    // NetManager.Stop is not safe to call from two threads at once (both pass its running check, and the
    // second joins a thread the first already cleared), and a stop can overlap disposal.
    private void StopManager(bool sendDisconnectMessages)
    {
        lock (_stopLock)
        {
            _manager.Stop(sendDisconnectMessages);
        }
    }

    private void OnConnectionRequest(ConnectionRequest request)
    {
        var address = request.RemoteEndPoint.Address;
        if (_drain.IsDraining || !request.Data.TryGetString(out var key) || key != _options.Value.ConnectionKey)
        {
            request.Reject();
            return;
        }

        var codec = _codecs.Negotiate(request.Data.TryGetString(out var name) ? [name] : []);
        if (codec is null || !_limiter.TryAcquire(address))
        {
            request.Reject();
            return;
        }

        // Connected fires during Accept, on this same thread: the codec must be waiting for it already.
        var endpoint = request.RemoteEndPoint.ToString();
        _accepting[endpoint] = codec;
        if (request.Accept() is null)
        {
            _accepting.TryRemove(endpoint, out _);
            _limiter.Release(address);
        }
    }

    private void OnPeerConnected(NetPeer peer)
    {
        if (!_accepting.TryRemove(peer.ToString(), out var codec))
        {
            peer.Disconnect();
            return;
        }

        var connection = new UdpConnection(peer, codec, _server.Value, _metrics);
        _connections[peer.Id] = connection;
        _metrics.ConnectionOpened();
        _ = RunAsync(peer, connection);
    }

    private async Task RunAsync(NetPeer peer, UdpConnection connection)
    {
        try
        {
            await _host.RunAsync(connection, _stopping);
        }
        finally
        {
            _metrics.ConnectionClosed();
            _limiter.Release(peer.Address);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Listening for UDP clients on port {Port}")]
    private static partial void LogListening(ILogger logger, int port);
}
