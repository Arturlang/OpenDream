using System.Linq;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Resolves a savefile's references (see <see cref="SaveRef"/>). Use a new instance for each pass over the tree, since
/// it caches the contents of each directory.
/// </summary>
public sealed class SavefileRefs {
    private readonly Dictionary<SaveNode, List<(SaveValue Value, int Offset)>> _starts = new();
    private readonly Dictionary<SaveNode, HashSet<SaveValue>> _held = new();
    private readonly HashSet<SaveValue> _inPlace = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The target's index in its directory, and its byte offset in BYOND's format.
    /// Null if the directory was overwritten or removed.
    /// </summary>
    public (int Number, int Offset)? Find(SaveNode holder, SaveRef reference) {
        if (FindDir(holder, reference.Path) is not { } dir)
            return null;

        var starts = StartsOf(dir);
        int number = starts.FindIndex(start => ReferenceEquals(start.Value, reference.Target));
        return number < 0 ? null : (number, starts[number].Offset);
    }

    public bool HasTarget(SaveNode holder, SaveRef reference) {
        if (FindDir(holder, reference.Path) is not { } dir)
            return false;

        if (!_held.TryGetValue(dir, out var held)) {
            held = new HashSet<SaveValue>(dir.Values.SelectMany(TargetsOf), ReferenceEqualityComparer.Instance);
            _held[dir] = held;
        }

        return held.Contains(reference.Target);
    }

    /// <summary>Writes the target in place of the reference if it's no longer in its directory</summary>
    public void InPlace(SaveRef reference, Action<SaveValue> write) {
        if (!_inPlace.Add(reference.Target)) {
            write(SaveNull.Instance); // The list contains itself
            return;
        }

        write(reference.Target);
        _inPlace.Remove(reference.Target);
    }

    private List<(SaveValue Value, int Offset)> StartsOf(SaveNode dir) {
        if (!_starts.TryGetValue(dir, out var starts)) {
            starts = SavefileByondBinary.FindStarts(dir, this);
            _starts[dir] = starts;
        }

        return starts;
    }

    private static SaveNode? FindDir(SaveNode from, string path) {
        var dir = path.StartsWith('/') ? RootOf(from) : from;
        foreach (string part in path.Split('/')) {
            if (part is "" or ".")
                continue;
            if (part == "..")
                dir = dir.Parent;
            else
                dir = dir.TryGetChild(part, out var child) ? child : null;
            if (dir == null)
                return null;
        }

        return dir;
    }

    private static SaveNode RootOf(SaveNode node) {
        while (node.Parent != null)
            node = node.Parent;
        return node;
    }

    /// <summary>The direct children of a value: a list's items (each value before its key) or an appearance's vars</summary>
    private static IEnumerable<SaveValue> PartsOf(SaveValue value) => value switch {
        SaveList list => list.Items.SelectMany(item => item.Value == null ? new[] { item.Key } : new[] { item.Value, item.Key }),
        SaveAppearance look => look.Vars.Select(v => v.Value),
        _ => []
    };

    private static IEnumerable<SaveValue> TargetsOf(SaveValue value) {
        if (value is SaveList or SaveFile or SaveAppearance)
            yield return value;
        foreach (var part in PartsOf(value)) {
            foreach (var target in TargetsOf(part))
                yield return target;
        }
    }

    /// <summary>The lists in a directory's value, in the order used by object("",N) in OpenDream's files</summary>
    public static List<SaveValue> ListsOf(SaveValue value) => TargetsOf(value).Where(target => target is SaveList).ToList();

    /// <summary>
    /// Finds the target of every reference in node. byOffset treats the number as a byte offset like BYOND does.
    /// References without a target become null and are added to missing.
    /// </summary>
    public static void Resolve(SaveNode node, bool byOffset, List<string>? missing = null) {
        var refs = new SavefileRefs();
        var nodes = new Stack<(SaveNode Node, string Name)>();
        nodes.Push((node, string.Empty));
        while (nodes.TryPop(out var current)) {
            var values = current.Node.Values;
            for (int i = 0; i < values.Count; i++) {
                var top = values[i];
                values[i] = Resolved(top);

                SaveValue Resolved(SaveValue value) {
                    switch (value) {
                        case SaveUnresolvedRef unresolved: {
                            if (refs.FindTarget(current.Node, top, unresolved, byOffset) is { } target)
                                return new SaveRef(unresolved.Path == "." ? string.Empty : unresolved.Path, target);
                            missing?.Add($"\"{current.Name}\": reference \"{unresolved.Path}\",{unresolved.Number}");
                            return SaveNull.Instance;
                        }
                        case SaveList list:
                            for (int j = 0; j < list.Items.Count; j++) {
                                var (key, assoc) = list.Items[j];
                                list.Items[j] = (Resolved(key), assoc == null ? null : Resolved(assoc));
                            }

                            return list;
                        case SaveAppearance look:
                            for (int j = 0; j < look.Vars.Count; j++)
                                look.Vars[j] = (look.Vars[j].Name, Resolved(look.Vars[j].Value));
                            return look;
                        default:
                            return value;
                    }
                }
            }

            foreach (string name in current.Node.ChildNames) {
                if (current.Node.TryGetChild(name, out var child))
                    nodes.Push((child, name));
            }
        }
    }

    private SaveValue? FindTarget(SaveNode holder, SaveValue top, SaveUnresolvedRef reference, bool byOffset) {
        if (!byOffset && reference.Path.Length == 0)
            return ListsOf(top).ElementAtOrDefault((int)reference.Number);
        if (FindDir(holder, reference.Path) is not { } dir)
            return null;

        var starts = StartsOf(dir);
        if (byOffset)
            return starts.Find(start => start.Offset == reference.Number).Value;
        return reference.Number < starts.Count ? starts[(int)reference.Number].Value : null;
    }
}
