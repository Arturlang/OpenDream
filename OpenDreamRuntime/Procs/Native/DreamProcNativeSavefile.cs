using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;
using System.IO;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNativeSavefile {
    [DreamProc("ExportText")]
    [DreamProcParameter("path", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("file", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_ExportText(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var savefile = (DreamObjectSavefile)src!;
        var file = bundle.GetArgument(1, "file");

        // A path that is not text is the current directory, and a path that does not exist exports ""
        bundle.GetArgument(0, "path").TryGetValueAsString(out var path);
        var result = savefile.ExportText(path);

        // With a file, the text is added to its end and the result is null
        if (bundle.Arguments.Length > 1 && !file.IsNull) {
            string? filePath = null;
            if (file.TryGetValueAsString(out var fileStr))
                filePath = fileStr;
            else if (file.TryGetValueAsDreamResource(out var fileResource) && !fileResource.OnlyInCache)
                filePath = fileResource.ResourcePath;

            if (filePath != null) {
                try {
                    File.AppendAllText(filePath, result);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                    throw new DMException("bad file");
                }

                if (file.TryGetValueAsDreamResource(out var resource))
                    resource.ReloadFromDisk();
            }

            return DreamValue.Null;
        }

        return new DreamValue(result);
    }

    [DreamProc("ImportText")]
    [DreamProcParameter("path", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("source", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_ImportText(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var savefile = (DreamObjectSavefile)src!;
        bundle.GetArgument(0, "path").TryGetValueAsString(out var path);

        var source = bundle.GetArgument(1, "source");
        string? text;
        if (source.TryGetValueAsDreamResource(out var resource))
            text = resource.ReadAsString();
        else
            source.TryGetValueAsString(out text);

        if (text == null)
            return DreamValue.False;
        savefile.ImportText(path, text);
        return DreamValue.True;
    }

    [DreamProc("Flush")]
    public static DreamValue NativeProc_Flush(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var savefile = (DreamObjectSavefile)src!;

        savefile.Flush();
        return DreamValue.Null;
    }

    [DreamProc("Lock")]
    [DreamProcParameter("timeout", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_Lock(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var savefile = (DreamObjectSavefile)src!;

        return new DreamValue(savefile.Lock() ? 1 : 0);
    }

    [DreamProc("Unlock")]
    public static DreamValue NativeProc_Unlock(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var savefile = (DreamObjectSavefile)src!;

        savefile.Unlock();
        return DreamValue.True;
    }

    /// <summary>The default /datum/Write(F): the vars that differ from their initial values, in F's current directory.</summary>
    [DreamProc("Write")]
    [DreamProcParameter("F", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_DatumWrite(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (src != null && bundle.GetArgument(0, "F").TryGetValueAsDreamObject<DreamObjectSavefile>(out var savefile))
            savefile.WriteVars(src);
        return DreamValue.Null;
    }

    /// <summary>The default /datum/Read(F): sets the vars named in F's current directory.</summary>
    [DreamProc("Read")]
    [DreamProcParameter("F", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_DatumRead(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (src != null && bundle.GetArgument(0, "F").TryGetValueAsDreamObject<DreamObjectSavefile>(out var savefile))
            savefile.ReadVars(src);
        return DreamValue.Null;
    }
}
