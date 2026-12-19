using JetBrains.Annotations;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

/// <summary>The connected clients join again, so they load the interface and resources again</summary>
[UsedImplicitly]
public sealed class RequestReconnectClients : Request {
    public void Respond(DebugAdapterClient client, int clients) {
        client.SendMessage(Response.NewSuccess(this, new { clients }));
    }
}
