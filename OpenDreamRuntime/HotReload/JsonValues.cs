using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Resources;

namespace OpenDreamRuntime.HotReload;

/// <summary>Values of a compiled json (var defaults, global initial values) read without the compile's numbering</summary>
public static class JsonValues {
    /// <summary>The value as text with type and proc ids written as paths, so two compiles can be compared</summary>
    public static string Canon(JsonElement value, DreamTypeJson[] types, ProcDefinitionJson[] procs) {
        var builder = new StringBuilder();
        Write(builder, value, types, procs);
        return builder.ToString();
    }

    public static string ProcPath(ProcDefinitionJson proc, DreamTypeJson[] types) {
        var owner = types[proc.OwningTypeId].Path;
        return owner == "/" ? $"/proc/{proc.Name}" : $"{owner}/proc/{proc.Name}";
    }

    public static string ProcPath(DreamProc proc) {
        var owner = proc.OwningType.Path;
        return owner == "/" ? $"/proc/{proc.Name}" : $"{owner}/proc/{proc.Name}";
    }

    private static void Write(StringBuilder builder, JsonElement value, DreamTypeJson[] types, ProcDefinitionJson[] procs) {
        switch (value.ValueKind) {
            case JsonValueKind.Object when value.TryGetProperty("type", out var typeProperty):
                var kind = (JsonVariableType)typeProperty.GetByte();
                switch (kind) {
                    case JsonVariableType.Type:
                        builder.Append("type:").Append(types[value.GetProperty("value").GetInt32()].Path);
                        return;
                    case JsonVariableType.Proc:
                        builder.Append("proc:").Append(ProcPath(procs[value.GetProperty("value").GetInt32()], types));
                        return;
                    case JsonVariableType.Resource:
                        builder.Append("rsc:").Append(NormalizeResource(value.GetProperty("resourcePath").GetString()));
                        return;
                    case JsonVariableType.List:
                    case JsonVariableType.AList:
                        builder.Append(kind == JsonVariableType.List ? "list(" : "alist(");
                        if (value.TryGetProperty("values", out var values)) {
                            foreach (var item in values.EnumerateArray()) {
                                if (item.ValueKind == JsonValueKind.Object && !item.TryGetProperty("type", out _)) {
                                    Write(builder, item.GetProperty("key"), types, procs);
                                    builder.Append('=');
                                    Write(builder, item.GetProperty("value"), types, procs);
                                } else {
                                    Write(builder, item, types, procs);
                                }

                                builder.Append(',');
                            }
                        }

                        builder.Append(')');
                        return;
                    default:
                        builder.Append(kind.ToString());
                        return;
                }
            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(value.GetString()));
                return;
            case JsonValueKind.Number:
                builder.Append(value.GetSingle().ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                return;
            default:
                builder.Append(value.GetRawText());
                return;
        }
    }

    public static string NormalizeResource(string? path) => (path ?? string.Empty).Replace('\\', '/');

    /// <summary>The live value is what the json value would make</summary>
    public static bool Same(object? json, DreamValue live, DreamTypeJson[] types, ProcDefinitionJson[] procs) {
        if (json is not JsonElement value)
            return live.IsNull;

        switch (value.ValueKind) {
            case JsonValueKind.Null:
                return live.IsNull;
            case JsonValueKind.String:
                return live.TryGetValueAsString(out var text) && text == value.GetString();
            case JsonValueKind.Number:
                return live.TryGetValueAsFloat(out var number) && number.Equals(value.GetSingle());
            case JsonValueKind.Object:
                var kind = (JsonVariableType)value.GetProperty("type").GetByte();
                switch (kind) {
                    case JsonVariableType.Type:
                        return live.TryGetValueAsType(out var type) && type.Path == types[value.GetProperty("value").GetInt32()].Path;
                    case JsonVariableType.Proc:
                        return live.TryGetValueAsProc(out var proc) &&
                               ProcPath(proc) == ProcPath(procs[value.GetProperty("value").GetInt32()], types);
                    case JsonVariableType.Resource:
                        return live.TryGetValueAsDreamResource(out var resource) && resource.ResourcePath is { } resourcePath &&
                               SameResource(resourcePath, value.GetProperty("resourcePath").GetString());
                    case JsonVariableType.PositiveInfinity:
                        return live.TryGetValueAsFloat(out var pos) && float.IsPositiveInfinity(pos);
                    case JsonVariableType.NegativeInfinity:
                        return live.TryGetValueAsFloat(out var neg) && float.IsNegativeInfinity(neg);
                    case JsonVariableType.List:
                    case JsonVariableType.AList:
                        return SameList(value, live, types, procs);
                    default:
                        return false;
                }
            default:
                return false;
        }
    }

    private static bool SameResource(string live, string? json) {
        return string.Equals(Path.GetFullPath(live), Path.GetFullPath(json ?? string.Empty), StringComparison.OrdinalIgnoreCase) ||
               NormalizeResource(live) == NormalizeResource(json);
    }

    private static bool SameList(JsonElement value, DreamValue live, DreamTypeJson[] types, ProcDefinitionJson[] procs) {
        if (!live.TryGetValueAsDreamList(out var list))
            return false;

        var items = value.TryGetProperty("values", out var values) ? values.EnumerateArray().ToList() : new List<JsonElement>();
        var keys = list.EnumerateValues().ToList();
        if (keys.Count != items.Count)
            return false;

        for (int i = 0; i < items.Count; i++) {
            var item = items[i];
            if (item.ValueKind == JsonValueKind.Object && !item.TryGetProperty("type", out _)) {
                if (!Same(item.GetProperty("key"), keys[i], types, procs))
                    return false;
                if (!Same(item.GetProperty("value"), list.GetValue(keys[i]), types, procs))
                    return false;
            } else if (!Same(item, keys[i], types, procs)) {
                return false;
            }
        }

        return true;
    }
}
