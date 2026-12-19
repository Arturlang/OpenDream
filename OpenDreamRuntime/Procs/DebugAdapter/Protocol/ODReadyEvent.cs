using System.Text.Json.Serialization;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

public sealed class ODReadyEvent : IEvent {
    Event IEvent.ToEvent() => new("$opendream/ready", this);

    [JsonPropertyName("gamePort")] public int Port { get; set; }

    /// <summary>0 for the host's first world, one more for each world reboot</summary>
    [JsonPropertyName("boot")] public int Boot { get; set; }

    [JsonPropertyName("json")] public string? Json { get; set; }

    public ODReadyEvent(int port, int boot, string? json) {
        Port = port;
        Boot = boot;
        Json = json;
    }
}
