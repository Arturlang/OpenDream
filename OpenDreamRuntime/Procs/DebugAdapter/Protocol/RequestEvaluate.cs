using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace OpenDreamRuntime.Procs.DebugAdapter.Protocol;

[UsedImplicitly]
public sealed class RequestEvaluate : Request {
    [JsonPropertyName("arguments")] public required RequestEvaluateArguments Arguments { get; set; }

    [UsedImplicitly]
    public sealed class RequestEvaluateArguments {
        [JsonPropertyName("expression")] public required string Expression { get; set; }
        [JsonPropertyName("frameId")] public int? FrameId { get; set; }
        [JsonPropertyName("context")] public string? Context { get; set; }
    }

    public void Respond(DebugAdapterClient client, Variable result) {
        client.SendMessage(Response.NewSuccess(this, new {
            result = result.Value,
            variablesReference = result.VariablesReference,
            namedVariables = result.NamedVariables,
            indexedVariables = result.IndexedVariables
        }));
    }
}
