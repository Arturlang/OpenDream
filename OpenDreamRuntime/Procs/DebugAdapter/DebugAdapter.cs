using System.Net.Sockets;
using OpenDreamRuntime.Procs.DebugAdapter.Protocol;

namespace OpenDreamRuntime.Procs.DebugAdapter;

public sealed class DebugAdapter {
    public delegate void OnClientConnectedHandler(DebugAdapterClient client);

    public event OnClientConnectedHandler? OnClientConnected;

    /// <summary>A client was connected and every client is gone now</summary>
    public bool Lost { get; private set; }

    private readonly List<DebugAdapterClient> _clients = new();

    public bool AnyClientsConnected() => _clients.Count > 0;

    public bool HasQueuedMessages() {
        foreach (var client in _clients) {
            if (client.HasQueuedMessages || !client.Connected)
                return true;
        }

        return false;
    }

    public void ConnectOut(string? host = null, int? port = null) {
        var client = new DebugAdapterClient(new TcpClient(host ?? "127.0.0.1", port ?? 25567));
        _clients.Add(client);
        OnClientConnected?.Invoke(client);
        client.StartReading();
    }

    public void HandleMessages() {
        for (int i = 0; i < _clients.Count; i++) {
            DebugAdapterClient client = _clients[i];

            client.HandleMessages();
            if (!client.Connected) {
                _clients.RemoveAt(i--);
                Lost = _clients.Count == 0;
            }
        }
    }

    public void Shutdown() {
        foreach (DebugAdapterClient client in _clients) {
            client.Close();
        }

        _clients.Clear();
    }

    public void SendAll<T>(T message) where T : ProtocolMessage {
        foreach (DebugAdapterClient client in _clients) {
            client.SendMessage(message);
        }
    }

    public void SendAll(IEvent evt) => SendAll(evt.ToEvent());
}
