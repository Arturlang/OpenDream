using System.IO;
using System.Text;
using Robust.Shared.Console;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Converts savefiles between BYOND's binary format and OpenDream's text form: one file, or each *.sav in a folder
/// tree. Used by the console command savefile_convert and the DM proc __od_savefile_convert().
/// </summary>
public static class SavefileConvert {
    /// <summary>The first line of a savefile in OpenDream's text form</summary>
    public const string TextHeader = "// OpenDream savefile";

    public enum Form { None, Byond, OpenDream, LegacyJson }

    public static Form Detect(byte[] bytes) {
        if (SavefileByondBinary.IsByond(bytes))
            return Form.Byond;
        var text = Encoding.UTF8.GetString(bytes);
        if (text.StartsWith(TextHeader))
            return Form.OpenDream;
        return SavefileLegacyJson.IsLegacy(text) ? Form.LegacyJson : Form.None;
    }

    /// <summary>Reads a savefile in any form. Null with a reason when it is not one, or when converting would lose data.</summary>
    public static SaveNode? Load(byte[] bytes, out string? problem) {
        problem = null;
        var root = new SaveNode();
        switch (Detect(bytes)) {
            case Form.Byond: {
                var result = SavefileByondBinary.Read(bytes, root);
                if (result.Error != null)
                    problem = "damaged: " + result.Error;
                else if (result.Unsupported.Count > 0)
                    problem = "values OpenDream does not read: " + string.Join("; ", result.Unsupported);
                break;
            }
            case Form.OpenDream:
                SavefileText.Read(Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n")[TextHeader.Length..], root);
                break;
            case Form.LegacyJson:
                SavefileLegacyJson.Read(Encoding.UTF8.GetString(bytes), root);
                break;
            default:
                problem = "not a savefile";
                break;
        }

        return problem == null ? root : null;
    }

    public static byte[] Encode(SaveNode root, bool byond) =>
        byond ? SavefileByondBinary.Write(root) : Encoding.UTF8.GetBytes(TextHeader + SavefileText.Write(root));

    /// <summary>
    /// Converts path (a file, or each *.sav in a folder and its subfolders) to BYOND's format or OpenDream's.
    /// A file already in that form is left as it is. The old file is kept once as name.sav.byond.bak or
    /// name.sav.od.bak. A file that is damaged or holds values OpenDream does not read is not changed.
    /// </summary>
    /// <returns>The number of files converted, and a line for each file not converted</returns>
    public static (int Converted, List<string> Skipped) Convert(string path, bool toByond) {
        var skipped = new List<string>();
        int converted = 0;
        IEnumerable<string> files;
        if (Directory.Exists(path))
            files = Directory.EnumerateFiles(path, "*.sav", SearchOption.AllDirectories);
        else if (File.Exists(path))
            files = new[] { path };
        else
            return (0, new List<string> { $"{path}: no such file or folder" });

        foreach (var file in files) {
            try {
                var bytes = File.ReadAllBytes(file);
                var form = Detect(bytes);
                if (form == (toByond ? Form.Byond : Form.OpenDream))
                    continue;
                var root = Load(bytes, out var problem);
                if (root == null) {
                    skipped.Add($"{file}: {problem}");
                    continue;
                }

                string backup = file + (form == Form.Byond ? ".byond.bak" : ".od.bak");
                if (!File.Exists(backup))
                    File.Copy(file, backup);
                string temp = file + ".tmp";
                File.WriteAllBytes(temp, Encode(root, toByond));
                File.Move(temp, file, true);
                converted++;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                skipped.Add($"{file}: {e.Message}");
            }
        }

        return (converted, skipped);
    }
}

public sealed class SavefileConvertCommand : IConsoleCommand {
    public string Command => "savefile_convert";
    public string Description => "Convert savefiles to BYOND's binary format or OpenDream's text form.";
    public string Help => "savefile_convert <byond|opendream> <file or folder>: a folder converts each *.sav in it and its subfolders. The old file is kept as .byond.bak or .od.bak.";
    public bool RequireServerOrSingleplayer => true;

    public void Execute(IConsoleShell shell, string argStr, string[] args) {
        if (!shell.IsLocal) {
            shell.WriteError("Use this command on the server console.");
            return;
        }

        if (args.Length != 2 || args[0] is not ("byond" or "opendream")) {
            shell.WriteError(Help);
            return;
        }

        var (converted, skipped) = SavefileConvert.Convert(args[1], args[0] == "byond");
        foreach (var line in skipped)
            shell.WriteError("Not converted: " + line);
        shell.WriteLine($"{converted} savefiles converted to {args[0]}");
    }
}
