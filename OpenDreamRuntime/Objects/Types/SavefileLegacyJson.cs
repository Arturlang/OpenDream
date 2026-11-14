using System.IO;
using System.Text.Json;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Reads the JSON savefile format of older OpenDream versions into a <see cref="SaveNode"/> tree.
/// Each JSON node is a directory: {"$type": kind, "_nodes": {name: node}, ...}. Objects keep their vars in a ".N"
/// directory, as in the current format.
/// </summary>
public static class SavefileLegacyJson {
    public static bool IsLegacy(string data) => data.TrimStart().StartsWith('{');

    public static void Read(string json, SaveNode root) {
        using var doc = JsonDocument.Parse(json);
        ReadNode(doc.RootElement, root);
    }

    private static void ReadNode(JsonElement element, SaveNode node) {
        if (element.TryGetProperty("_nodes", out var children) && children.ValueKind == JsonValueKind.Object) {
            foreach (var child in children.EnumerateObject())
                ReadNode(child.Value, node.GetOrAddChild(child.Name));
        }

        // An object value kept its vars beside the value; they are now a child of the directory
        if (ReadValue(element) is { } value)
            node.Values.Add(value);
    }

    private static SaveValue? ReadValue(JsonElement element) {
        string kind = element.TryGetProperty("$type", out var t) ? t.GetString() ?? "" : "";
        switch (kind) {
            case "primitive": {
                if (!element.TryGetProperty("Value", out var v) || !v.TryGetProperty("Type", out var type))
                    return SaveNull.Instance;
                v.TryGetProperty("Value", out var raw);
                return type.GetInt32() switch {
                    1 when raw.ValueKind == JsonValueKind.String => new SaveText(raw.GetString()!),
                    2 when raw.ValueKind == JsonValueKind.Number => new SaveNumber(raw.GetSingle()),
                    _ => SaveNull.Instance
                };
            }
            case "typepath":
                return new SaveType(element.GetProperty("TypePath").GetString() ?? "");
            case "objectpath":
                return new SaveObject(element.GetProperty("Path").GetString() ?? "");
            case "file": {
                string? name = element.TryGetProperty("Name", out var n) ? n.GetString() : null;
                string? ext = element.TryGetProperty("Ext", out var e) ? e.GetString() : null;
                byte[] data = Convert.FromBase64String(element.GetProperty("Data").GetString() ?? "");
                return new SaveFile(name ?? "", ext, data);
            }
            case "list": {
                var items = new List<(SaveValue, SaveValue?)>();
                var keys = element.GetProperty("AssocKeys");
                element.TryGetProperty("AssocData", out var data);
                bool assoc = data.ValueKind == JsonValueKind.Array;
                int i = 0;
                foreach (var key in keys.EnumerateArray()) {
                    SaveValue? value = null;
                    if (assoc && i < data.GetArrayLength() && data[i].ValueKind != JsonValueKind.Null)
                        value = ReadValue(data[i]) ?? SaveNull.Instance;
                    items.Add((ReadValue(key) ?? SaveNull.Instance, value));
                    i++;
                }

                return new SaveList(items);
            }
            default: // "dir": no value
                return null;
        }
    }

    /// <summary>Keeps a copy of the old file (name.json.bak) the first time it is read, before it is saved in the new format.</summary>
    public static void Backup(string path) {
        string backup = path + ".json.bak";
        if (File.Exists(path) && !File.Exists(backup))
            File.Copy(path, backup);
    }
}
