using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace Acme.Live.Server.Transport;

/// <summary>
/// A client over a WebSocket. Reads one message at a time with a size limit, and writes through a
/// bounded queue drained by one loop, so two writers never interleave frames on the socket and a
/// slow client never blocks the room that is sending to it.
/// </summary>
internal sealed partial class WebSocketConnection : IClientConnection, IDisposable
{
    private readonly WebSocket _socket;
    private readonly IMessageCodec _codec;
    private readonly ServerOptions _options;
    private readonly ServerMetrics _metrics;
    private readonly ILogger _logger;
    private readonly Channel<OutboundMessage> _queue;
    private readonly CancellationTokenSource _sendAbort = new();
    private readonly byte[] _receiveBuffer;
    private int _closeCode;
    private string _closeReason = "";
    private Task _sending = Task.CompletedTask;

    public WebSocketConnection(WebSocket socket, IPAddress? remoteAddress, IMessageCodec codec, ServerOptions options, ServerMetrics metrics, ILogger logger)
    {
        _socket = socket;
        RemoteAddress = remoteAddress;
        _codec = codec;
        _options = options;
        _metrics = metrics;
        _logger = logger;
        _queue = Channel.CreateBounded<OutboundMessage>(new BoundedChannelOptions(options.SendQueueLength)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _receiveBuffer = ArrayPool<byte>.Shared.Rent(options.MaxMessageBytes);
    }

    public IPAddress? RemoteAddress { get; }

    public IMessageCodec Codec => _codec;

    public void StartSending(CancellationToken cancellationToken) => _sending = SendLoopAsync(cancellationToken);

    public bool TrySend(OutboundMessage message) => _queue.Writer.TryWrite(message);

    public void Close(int code, string reason, bool flush = true)
    {
        if (Interlocked.CompareExchange(ref _closeCode, code, 0) != 0)
        {
            return;
        }

        _closeReason = reason;
        _queue.Writer.TryComplete();
        if (!flush)
        {
            _sendAbort.Cancel();
        }
    }

    /// <summary>
    /// The next message, or null once the client has closed. Throws <see cref="InvalidMessageException"/>
    /// for a message that does not parse and <see cref="MessageTooBigException"/> for one over the limit.
    /// </summary>
    public async ValueTask<ClientMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var limit = _options.MaxMessageBytes;
        var count = 0;
        while (true)
        {
            if (count == limit)
            {
                throw new MessageTooBigException();
            }

            var result = await _socket.ReceiveAsync(_receiveBuffer.AsMemory(count, limit - count), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.MessageType != _codec.MessageType)
            {
                throw new UnsupportedMessageTypeException();
            }

            count += result.Count;
            if (result.EndOfMessage)
            {
                _metrics.BytesReceived(count);
                return _codec.Decode(_receiveBuffer.AsSpan(0, count));
            }
        }
    }

    /// <summary>
    /// True when the client closed with 1000 (normal closure): it said goodbye and will not resume.
    /// A dropped network or a closed app tab sends no such close, and the session waits for a resume.
    /// </summary>
    public bool ClientSaidGoodbye => _socket.CloseStatus == WebSocketCloseStatus.NormalClosure && _closeCode == 0;

    /// <summary>Waits for queued messages to go out and the close frame to be sent.</summary>
    public async Task CompleteAsync()
    {
        Close(CloseCodes.Normal, "bye");
        await _sending;
    }

    public void Dispose()
    {
        _sendAbort.Dispose();
        ArrayPool<byte>.Shared.Return(_receiveBuffer);
    }

    private async Task SendLoopAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _sendAbort.Token);
        var timeout = TimeSpan.FromSeconds(_options.SendTimeoutSeconds);
        try
        {
            await foreach (var message in _queue.Reader.ReadAllAsync(stop.Token))
            {
                using var send = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                send.CancelAfter(timeout);
                await _socket.SendAsync(message.Bytes, _codec.MessageType, endOfMessage: true, send.Token);
                _metrics.BytesSent(message.Bytes.Length);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed without flushing, the request ended, or a write timed out: the close below handles it.
        }
        catch (Exception exception) when (exception is WebSocketException or IOException)
        {
            LogSendFailed(_logger, exception.Message);
            _socket.Abort();
            return;
        }

        await SendCloseAsync();
    }

    private async Task SendCloseAsync()
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.SendTimeoutSeconds));
            var code = _closeCode == 0 ? CloseCodes.Normal : _closeCode;
            await _socket.CloseOutputAsync((WebSocketCloseStatus)code, _closeReason, timeout.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or OperationCanceledException)
        {
            _socket.Abort();
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "A write to a client failed: {Reason}")]
    private static partial void LogSendFailed(ILogger logger, string reason);
}

internal sealed class MessageTooBigException() : Exception("The message is larger than Server:MaxMessageBytes.");

internal sealed class UnsupportedMessageTypeException() : Exception("The message is not in this server's format (text JSON).");
