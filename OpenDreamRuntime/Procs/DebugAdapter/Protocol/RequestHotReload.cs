using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

/// <summary>Hot reload of DM code: the server takes a new compile of the running game</summary>
[UsedImplicitly]
public sealed class RequestHotReload : Request {
    [JsonPropertyName("arguments")] public RequestHotReloadArguments? Arguments { get; set; }

    [UsedImplicitly]
    public sealed class RequestHotReloadArguments {
        [JsonPropertyName("json")] public string? Json { get; set; }
    }

    public void Respond(DebugAdapterClient client, HotReload.HotReloadResult result) {
        client.SendMessage(Response.NewSuccess(this, result));
    }
}
