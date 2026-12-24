using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lidgren.Network;
using OpenDreamRuntime.Objects.Types;
using Robust.Server.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace OpenDreamRuntime.Memory;

public sealed partial class MemoryCensus {
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>What each client was sent and what waits for it. Null where the engine doesn't tell.</summary>
    public MemoryTable ClientStats() {
        var table = new MemoryTable("client", "ping", "entities", "queued", "resent", "sent_mb", "received_mb", "files",
            "files_mb", "file_hashes", "files_left", "screen", "images");
        foreach (var client in _dream.Clients.OfType<DreamObjectClient>()) {
            if (client.Connection.Session is not { } session)
                continue;

            var channel = session.Channel;
            var link = ConnectionOf(channel)?.Statistics;
            var sent = _resources.SentTo(channel);
            table.Add(client, channel.Ping, EntitiesSent(session), link?.QueuedMessages, link?.ResentMessages,
                link?.SentBytes / Mb, link?.ReceivedBytes / Mb, sent?.Files ?? 0, (sent?.Bytes ?? 0) / Mb,
                sent?.Hashes ?? 0, _resources.PreloadFilesLeft(channel), client.Screen.GetLength(), client.Images.GetLength());
        }

        return table;
    }

    // The engine keeps both of these to itself

    private static NetConnection? ConnectionOf(INetChannel channel) =>
        channel.GetType().GetProperty("Connection", AnyInstance)?.GetValue(channel) as NetConnection;

    /// <summary>Entities in the client's last game state</summary>
    private int? EntitiesSent(ICommonSession session) {
        var type = typeof(PvsOverrideSystem).Assembly.GetType("Robust.Server.GameStates.PvsSystem");
        if (type == null || !_systems.TryGetEntitySystem(type, out var pvs))
            return null;
        if (type.GetField("PlayerData", AnyInstance)?.GetValue(pvs) is not IDictionary players || players[session] is not { } player)
            return null;
        if (player.GetType().GetField("LastSent", AnyInstance)?.GetValue(player) is not ITuple { Length: 2 } last)
            return null;

        return (last[1] as ICollection)?.Count;
    }
}
