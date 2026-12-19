using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

/// <summary>world.Reboot(), as DM code would call it</summary>
[UsedImplicitly]
public sealed class RequestReboot : Request {
    [JsonPropertyName("arguments")] public RequestRebootArguments? Arguments { get; set; }

    [UsedImplicitly]
    public sealed class RequestRebootArguments {
        [JsonPropertyName("reason")] public int? Reason { get; set; }
    }

    public void Respond(DebugAdapterClient client) {
        client.SendMessage(Response.NewSuccess(this, new { }));
    }
}
