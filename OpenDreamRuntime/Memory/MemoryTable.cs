using System.Globalization;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Memory;

/// <summary>Rows of numbers and names: a list of lists for DM, or tab separated text for a file</summary>
public sealed class MemoryTable(params string[] columns) {
    public readonly string[] Columns = columns;

    /// <summary>A value is a number, text, type, proc, client or null</summary>
    public readonly List<object?[]> Rows = new();

    public void Add(params object?[] row) => Rows.Add(row);

    public DreamList ToDreamList(DreamObjectTree tree) {
        var list = tree.CreateList(Rows.Count);
        var names = Array.ConvertAll(Columns, column => new DreamValue(column));
        foreach (var row in Rows) {
            var item = tree.CreateList(names.Length);
            for (var i = 0; i < names.Length; i++)
                item.SetValue(names[i], ToDreamValue(row[i]));

            list.AddValue(new DreamValue(item));
            item.DecRef();
        }

        return list;
    }

    /// <summary>For a table of two columns: list(first = second)</summary>
    public DreamList ToDreamAssoc(DreamObjectTree tree) {
        var list = tree.CreateList(Rows.Count);
        foreach (var row in Rows)
            list.SetValue(ToDreamValue(row[0]), ToDreamValue(row[1]));
        return list;
    }

    public static DreamValue ToDreamValue(object? value) => value switch {
        null => DreamValue.Null,
        string text => new DreamValue(text),
        TreeEntry type => new DreamValue(type),
        DreamProc proc => new DreamValue(proc.ToString()),
        DreamObject obj => new DreamValue(obj),
        _ => new DreamValue(Convert.ToSingle(value, CultureInfo.InvariantCulture))
    };

    public void AppendText(StringBuilder text) {
        text.AppendJoin('\t', Columns).Append('\n');
        foreach (var row in Rows) {
            for (var i = 0; i < row.Length; i++) {
                if (i > 0)
                    text.Append('\t');
                text.Append(ToText(row[i]));
            }

            text.Append('\n');
        }
    }

    private static string ToText(object? value) => value switch {
        null => "-",
        TreeEntry type => type.Path,
        DreamObjectClient client => client.Connection.Key,
        double number => Math.Round(number, 3).ToString(CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
