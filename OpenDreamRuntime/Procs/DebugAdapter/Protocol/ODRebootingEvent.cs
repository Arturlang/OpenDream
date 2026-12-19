using System.Text.Json.Serialization;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

/// <summary>The server process ends for a world reboot; its host starts a new one that connects again</summary>
public sealed class ODRebootingEvent(int reason) : IEvent {
    Event IEvent.ToEvent() => new("$opendream/rebooting", this);

    [JsonPropertyName("reason")] public int Reason { get; set; } = reason;
}
