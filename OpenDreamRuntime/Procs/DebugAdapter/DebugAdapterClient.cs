using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using OpenDreamRuntime.Procs.DebugAdapter.Protocol;

namespace OpenDreamRuntime.Procs.DebugAdapter;

/// <summary>
/// One DAP connection. A reader thread parses messages into a queue, so the game thread never blocks on the
/// socket and a request reaches the runtime while DM code runs or the debugger holds the game stopped.
/// </summary>
public sealed class DebugAdapterClient {
    public delegate void OnRequestHandler(DebugAdapterClient client, Request req);

    public event OnRequestHandler? OnRequest;

    public bool Connected => !_closed;

    /// <summary>Set by the reader thread for each new message and when the connection ends.</summary>
    public static readonly AutoResetEvent MessageArrived = new(false);

    /// <summary>Called on the reader thread when a message is queued or the connection ends. Must be thread safe.</summary>
    public Action? OnMessageQueued;

    private readonly TcpClient _client;
    private readonly NetworkStream _netStream;
    private readonly ConcurrentQueue<Request> _queue = new();
    private readonly object _writeLock = new();
    private readonly ISawmill _sawmill;
    private volatile bool _closed;

    private int _seqCounter;

    public DebugAdapterClient(TcpClient client) {
        _client = client;
        _client.NoDelay = true;
        _netStream = _client.GetStream();

        _sawmill = Logger.GetSawmill("opendream.debug_adapter");
        _sawmill.Info($"Accepted debug adapter client {_client.Client.RemoteEndPoint}");
    }

    public void StartReading() {
        var reader = new System.Threading.Thread(ReadLoop) { IsBackground = true, Name = "DAP reader" };
        reader.Start();
    }

    public bool HasQueuedMessages => !_queue.IsEmpty;

    /// <summary>Handles the queued requests. Game thread only.</summary>
    public void HandleMessages() {
        while (_queue.TryDequeue(out var req)) {
            _sawmill.Log(LogLevel.Verbose, $"Handling {req.Command}");
            OnRequest?.Invoke(this, req);
        }
    }

    public void Close() {
        _closed = true;
        _client.Close();
    }

    public void SendMessage<T>(T message) where T : ProtocolMessage {
        if (_closed)
            return;

        lock (_writeLock) {
            message.Seq = ++_seqCounter;
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType());
            // Content-Length counts bytes, not characters
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");

            try {
                _netStream.Write(header);
                _netStream.Write(body);
            } catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) {
                _closed = true;
                MessageArrived.Set();
            }
        }
    }

    public void SendMessage(IEvent evt) => SendMessage(evt.ToEvent());

    private void ReadLoop() {
        try {
            while (!_closed) {
                int length = ReadHeader();
                if (length < 0)
                    break;

                byte[] body = new byte[length];
                _netStream.ReadExactly(body);
                var req = Parse(body);
                if (req == null)
                    continue;

                _queue.Enqueue(req);
                OnMessageQueued?.Invoke();
                MessageArrived.Set();
            }
        } catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or EndOfStreamException) {
            // The other end went away
        }

        _closed = true;
        OnMessageQueued?.Invoke();
        MessageArrived.Set();
    }

    /// <returns>The Content-Length, or -1 at the end of the stream</returns>
    private int ReadHeader() {
        int contentLength = -1;
        var line = new StringBuilder();

        while (true) {
            line.Clear();
            while (true) {
                int b = _netStream.ReadByte();
                if (b < 0)
                    return -1;
                if (b == '\n')
                    break;
                if (b != '\r')
                    line.Append((char)b);
            }

            if (line.Length == 0)
                break;

            string text = line.ToString();
            int colon = text.IndexOf(':');
            if (colon > 0 && text[..colon].Trim() == "Content-Length" && int.TryParse(text[(colon + 1)..].Trim(), out var len))
                contentLength = len;
        }

        if (contentLength < 0)
            _sawmill.Error("Header did not contain a \"Content-Length\" field");
        return Math.Max(contentLength, 0);
    }

    private Request? Parse(byte[] body) {
        try {
            using var messageJson = JsonDocument.Parse(body);
            var message = messageJson.Deserialize<ProtocolMessage>();
            if (message?.Type != "request") {
                _sawmill.Error($"Unrecognized \"type\" field: {message?.Type}");
                return null;
            }

            return Request.DeserializeRequest(messageJson);
        } catch (Exception e) {
            _sawmill.Error($"Exception while deserializing message: {e.Message}");
            return null;
        }
    }
}
