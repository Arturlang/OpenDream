using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNativeDatabase {
    [DreamProc("Close")]
    public static DreamValue NativeProc_Close(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var database = (DreamObjectDatabase)src!;

        database.Close();

        return DreamValue.Null;
    }

    [DreamProc("Error")]
    public static DreamValue NativeProc_Error(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var database = (DreamObjectDatabase)src!;

        return new DreamValue(database.GetErrorCode());
    }

    [DreamProc("ErrorMsg")]
    public static DreamValue NativeProc_ErrorMsg(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var database = (DreamObjectDatabase)src!;

        return new DreamValue(database.GetErrorMessage());
    }

    [DreamProc("Open")]
    [DreamProcParameter("filename", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_Open(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var database = (DreamObjectDatabase)src!;

        DreamValue fileValue = bundle.GetArgument(0, "filename");
        if (!fileValue.TryGetValueAsString(out var filename)) {
            if (!fileValue.TryGetValueAsDreamResource(out var resource) || resource.ResourcePath == null || resource.OnlyInCache)
                return DreamValue.Null;
            filename = resource.ResourcePath;
        }

        database.Open(filename);
        return DreamValue.Null;
    }
}
