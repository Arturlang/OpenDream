using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNativeDatabaseQuery {
    [DreamProc("Add")]
    [DreamProcParameter("text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("item1")]
    public static DreamValue NativeProc_Add(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        if (bundle.Arguments.Length > 0)
            query.Add(bundle.Arguments[0], bundle.Arguments[1..]);
        return DreamValue.Null;
    }

    [DreamProc("Clear")]
    public static DreamValue NativeProc_Clear(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        query.Clear();
        return DreamValue.Null;
    }

    [DreamProc("Close")]
    public static DreamValue NativeProc_Close(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        query.CloseReader();
        return DreamValue.Null;
    }

    /// <summary>Columns(): the column names, or null before the query has run. Columns(n): the name of column n (1-based), or "".</summary>
    [DreamProc("Columns")]
    [DreamProcParameter("column", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_Columns(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;
        var names = query.GetColumnNames();

        if (bundle.GetArgument(0, "column").TryGetValueAsInteger(out var column))
            return new DreamValue(names != null && column >= 1 && column <= names.Count ? names[column - 1] : string.Empty);

        return names == null ? DreamValue.Null : new DreamValue(bundle.ObjectTree.CreateList(names.ToArray()));
    }

    [DreamProc("Error")]
    public static DreamValue NativeProc_Error(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        return new DreamValue(query.GetErrorCode());
    }

    [DreamProc("ErrorMsg")]
    public static DreamValue NativeProc_ErrorMsg(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        return new DreamValue(query.GetErrorMessage());
    }

    /// <summary>
    /// Execute(database): database is a /database or the name of a database file; without one, the last database
    /// this query ran on. Returns 1 or 0.
    /// </summary>
    [DreamProc("Execute")]
    [DreamProcParameter("database", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_Execute(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;
        var databaseValue = bundle.GetArgument(0, "database");

        if (databaseValue.TryGetValueAsDreamObject(out DreamObjectDatabase? database)) {
            if (!database.WasOpened) // new /database with no file (PARITY-1, test Database/new_empty)
                throw new DMCrashRuntime("Bad database");
            if (!database.TryGetConnection(out var connection)) {
                query.SetClosedDatabaseError();
                return new DreamValue(0);
            }

            return new DreamValue(query.Execute(connection!, database) ? 1 : 0);
        }

        if (databaseValue.IsNull && query.LastConnection is { } lastConnection)
            return new DreamValue(query.Execute(lastConnection, null) ? 1 : 0);

        if (databaseValue.TryGetValueAsString(out var filename)) {
            var opened = DreamObjectDatabase.OpenConnection(filename);
            if (opened == null)
                throw new DMCrashRuntime("Bad database");
            return new DreamValue(query.Execute(opened, null) ? 1 : 0);
        }

        throw new DMCrashRuntime("Bad database");
    }

    [DreamProc("RowsAffected")]
    public static DreamValue NativeProc_RowsAffected(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        return new DreamValue(query.RowsAffected());
    }

    [DreamProc("Reset")]
    public static DreamValue NativeProc_Reset(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        return new DreamValue(query.Reset() ? 1 : 0);
    }

    [DreamProc("NextRow")]
    public static DreamValue NativeProc_NextRow(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;

        return new DreamValue(query.NextRow() ? 1 : 0);
    }

    /// <summary>GetColumn(n): the value in column n (1-based) of the current row, or in the column with that name.</summary>
    [DreamProc("GetColumn")]
    [DreamProcParameter("column")]
    public static DreamValue NativeProc_GetColumn(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;
        var argument = bundle.GetArgument(0, "column");

        if (argument.TryGetValueAsString(out var columnName))
            return query.GetColumnValue(columnName);
        return argument.TryGetValueAsInteger(out var column) ? query.GetColumnValue(column) : DreamValue.Null;
    }

    [DreamProc("GetRowData")]
    public static DreamValue NativeProc_GetRowData(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = (DreamObjectDatabaseQuery)src!;
        var data = query.GetRowData(bundle.ObjectTree);

        return data == null ? DreamValue.Null : new DreamValue(data);
    }
}
