using System.Buffers;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Shared.Utility;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;
using DMCompiler.DM;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Rendering;
using DreamValueType = OpenDreamRuntime.DreamValue.DreamValueType;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;
using Robust.Server;
using Robust.Shared.Asynchronous;

namespace OpenDreamRuntime.Procs.Native;

/// <remarks>
/// Note that this proc container also includes global procs which are used to create some DM objects,
/// like filter(), matrix(), etc.
/// </remarks>
internal static class DreamProcNativeRoot {
    private static readonly Regex CkeyExRegex = new("[^A-Za-z0-9@_-]", RegexOptions.Compiled);
    private static readonly string? RefcountTraceRefId = Environment.GetEnvironmentVariable("OPENDREAM_REFCOUNT_TRACE_REFID");
    private static readonly string? RefcountTraceType = Environment.GetEnvironmentVariable("OPENDREAM_REFCOUNT_TRACE_TYPE");

    [DreamProc("alert")]
    [DreamProcParameter("Usr", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Message", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Title", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Button1", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Button2", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Button3", Type = DreamValueTypeFlag.String)]
    public static async Task<DreamValue> NativeProc_alert(AsyncNativeProc.AsyncNativeProcState state) {
        string message, title, button1, button2, button3;

        DreamValue usrArgument = state.GetArgument(0, "Usr");
        usrArgument.TryGetValueAsDreamObject(out var usr);

        if (usr is DreamObjectMob or DreamObjectClient) {
            message = state.GetArgument(1, "Message").Stringify();
            title = state.GetArgument(2, "Title").Stringify();
            button1 = state.GetArgument(3, "Button1").Stringify();
            button2 = state.GetArgument(4, "Button2").Stringify();
            button3 = state.GetArgument(5, "Button3").Stringify();
        } else { // Implicitly use usr, shift args over 1
            usr = state.Usr;
            message = usrArgument.Stringify();
            title = state.GetArgument(1, "Message").Stringify();
            button1 = state.GetArgument(2, "Title").Stringify();
            button2 = state.GetArgument(3, "Button1").Stringify();
            button3 = state.GetArgument(4, "Button2").Stringify();
        }

        DreamConnection? connection = null;
        if (usr is DreamObjectMob usrMob)
            connection = usrMob.Connection;
        else if (usr is DreamObjectClient usrClient)
            connection = usrClient.Connection;

        if (connection == null)
            return new("OK"); // Returns "OK" if Usr is invalid

        if (String.IsNullOrEmpty(button1)) button1 = "Ok";

        return await connection.Alert(title, message, button1, button2, button3);
    }

    [DreamProc("ascii2text")]
    [DreamProcParameter("N", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_ascii2text(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue ascii = bundle.GetArgument(0, "N");
        if (ascii.IsNull)
            return DreamValue.EmptyString;
        if (!ascii.TryGetValueAsFloat(out float code))
            throw new DMException("bad number");

        // BYOND strings end at NUL, so 0 (and anything that truncates to 0 or below) gives an empty string.
        // Past U+10FFFF, NaN included, BYOND gives U+FFFD. A surrogate stays a lone surrogate.
        if (!(code < 0x110000))
            return new DreamValue("�");
        int codePoint = (int)code;
        if (codePoint <= 0)
            return DreamValue.EmptyString;
        if (codePoint is >= 0xD800 and <= 0xDFFF)
            return new DreamValue(((char)codePoint).ToString());

        return new DreamValue(char.ConvertFromUtf32(codePoint));
    }

    public static DreamList Block(DreamObjectTree objectTree, IDreamMapManager mapManager,
        DreamObjectTurf corner1, DreamObjectTurf corner2) {
        return Block(objectTree, mapManager, corner1.X, corner1.Y, corner1.Z, corner2.X, corner2.Y, corner2.Z);
    }

    public static DreamList Block(DreamObjectTree objectTree, IDreamMapManager mapManager,
        int x1, int y1, int z1, int x2, int y2, int z2) {
        int startX = Math.Min(x1, x2);
        int startY = Math.Min(y1, y2);
        int startZ = Math.Min(z1, z2);
        int endX = Math.Max(x1, x2);
        int endY = Math.Max(y1, y2);
        int endZ = Math.Max(z1, z2);

        // The block is cut to the map
        startX = Math.Max(startX, 1);
        startY = Math.Max(startY, 1);
        startZ = Math.Max(startZ, 1);
        endX = Math.Min(endX, mapManager.Size.X);
        endY = Math.Min(endY, mapManager.Size.Y);
        endZ = Math.Min(endZ, mapManager.Levels);
        if (startX > endX || startY > endY || startZ > endZ)
            return objectTree.CreateList();

        // Collected in z-y-x order
        return mapManager.CreateTurfsBlock(startX, startY, startZ, endX, endY, endZ);
    }

    [DreamProc("block")]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.DreamObject | DreamValueTypeFlag.Float)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.DreamObject | DreamValueTypeFlag.Float)]
    [DreamProcParameter("StartZ", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("EndX", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("EndY", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("EndZ", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_block(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg1 = bundle.GetArgument(0, "Start");
        var arg2 = bundle.GetArgument(1, "End");

        if (arg1.TryGetValueAsDreamObject<DreamObjectTurf>(out var startT)) {
            if (!arg2.TryGetValueAsDreamObject<DreamObjectTurf>(out var endT))
                return new DreamValue(bundle.ObjectTree.CreateList());

            return new(Block(bundle.ObjectTree, bundle.MapManager, startT, endT));
        } else {
            // Need to check that we weren't passed something like block("cat", turf) which should return an empty list
            if (arg2.TryGetValueAsDreamObject<DreamObjectTurf>(out _))
                return new DreamValue(bundle.ObjectTree.CreateList());

            // coordinate-style. The start must be numbers; with four or more arguments, null is 0.
            // End coordinates that are not numbers are the start.
            if (bundle.Arguments.Length < 3)
                return new DreamValue(bundle.ObjectTree.CreateList());
            for (int i = 0; i < 3; i++) {
                var argument = bundle.Arguments[i];
                if (argument.Type != DreamValueType.Float && (!argument.IsNull || bundle.Arguments.Length < 4))
                    return new DreamValue(bundle.ObjectTree.CreateList());
            }

            arg1.TryGetValueAsInteger(out var x1);
            arg2.TryGetValueAsInteger(out var y1);
            bundle.GetArgument(2, "StartZ").TryGetValueAsInteger(out var z1);
            if (!bundle.GetArgument(3, "EndX").TryGetValueAsInteger(out var x2))
                x2 = x1; // Last three default to the start coords if null or invalid
            if (!bundle.GetArgument(4, "EndY").TryGetValueAsInteger(out var y2))
                y2 = y1;
            if (!bundle.GetArgument(5, "EndZ").TryGetValueAsInteger(out var z2))
                z2 = z1;

            return new(Block(bundle.ObjectTree, bundle.MapManager, x1, y1, z1, x2, y2, z2));
        }
    }

    [DreamProc("bounds_dist")]
    [DreamProcParameter("Reference", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Target", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_bounds_dist(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Reference").TryGetValueAsDreamObject<DreamObjectAtom>(out var origin) ||
            !bundle.GetArgument(1, "Target").TryGetValueAsDreamObject<DreamObjectAtom>(out var target)) {
            return new DreamValue(float.PositiveInfinity);
        }

        var position1 = bundle.AtomManager.GetAtomPosition(origin);
        var position2 = bundle.AtomManager.GetAtomPosition(target);
        if (position1.Z != position2.Z) {
            return new DreamValue(float.PositiveInfinity);
        }

        //todo, support step for pixel movement
        if (!origin.TryGetVariable("bound_width", out var originWidth)) {
            originWidth = new(bundle.DreamManager.WorldInstance.IconSize);
        }

        if (!origin.TryGetVariable("bound_height", out var originHeight)) {
            originHeight = new(bundle.DreamManager.WorldInstance.IconSize);
        }

        if (!target.TryGetVariable("bound_width", out var targetWidth)) {
            targetWidth = new(bundle.DreamManager.WorldInstance.IconSize);
        }

        if (!origin.TryGetVariable("bound_height", out var targetHeight)) {
            targetHeight = new(bundle.DreamManager.WorldInstance.IconSize);
        }

        return new DreamValue(MathF.Max(MathF.Abs(position2.X - position1.X) * bundle.DreamManager.WorldInstance.IconSize -
                                    MathF.Abs(originWidth.MustGetValueAsFloat() + targetWidth.MustGetValueAsFloat()) / 2,
                                    MathF.Abs(position2.Y - position1.Y) * bundle.DreamManager.WorldInstance.IconSize -
                                    MathF.Abs(originHeight.MustGetValueAsFloat() + targetHeight.MustGetValueAsFloat()) / 2));
    }

    [DreamProc("ceil")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_ceil(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (TryEachComponent(bundle, bundle.GetArgument(0, "A"), MathF.Ceiling, out var components))
            return components;

        bundle.GetArgument(0, "A").TryGetValueAsFloat(out float floatNum);

        return new DreamValue(MathF.Ceiling(floatNum));
    }

    [DreamProc("ckey")]
    [DreamProcParameter("Key", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_ckey(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Key").TryGetValueAsString(out var key) || key.Length == 0) {
            return DreamValue.Null;
        }

        return new DreamValue(DreamProcNativeHelpers.Ckey(key));
    }

    [DreamProc("ckeyEx")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_ckeyEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Text").TryGetValueAsString(out var text) || text.Length == 0) {
            return DreamValue.Null;
        }

        text = CkeyExRegex.Replace(text, ""); //Remove all punctuation except - and _
        return new DreamValue(text);
    }

    [DreamProc("clamp")]
    [DreamProcParameter("Value", Type = DreamValueTypeFlag.Float | DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Low", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("High", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_clamp(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "Value");
        DreamValue low = bundle.GetArgument(1, "Low");
        DreamValue high = bundle.GetArgument(2, "High");

        // A vector between two vectors, or a pixloc between two pixlocs, is clamped in each component.
        // A vector with a null low bound (after the bounds are put in order) gives null.
        static float ClampComponent(float value, float low, float high) {
            if (low > high)
                (low, high) = (high, low);
            return MathF.Min(MathF.Max(value, low), high);
        }

        if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var clampVector)) {
            bool lowIsVector = low.TryGetValueAsDreamObject<DreamObjectVector>(out var lowVector);
            if (low.IsNull || (high.IsNull && (lowIsVector || (low.TryGetValueAsFloat(out var lowNumber) && lowNumber > 0))))
                return DreamValue.Null;

            if (lowIsVector && high.TryGetValueAsDreamObject<DreamObjectVector>(out var highVector)) {
                return new DreamValue(DreamObjectVector.Create(bundle.ObjectTree,
                    ClampComponent(clampVector.X, lowVector!.X, highVector.X),
                    ClampComponent(clampVector.Y, lowVector.Y, highVector.Y),
                    ClampComponent(clampVector.Z, lowVector.Z, highVector.Z),
                    clampVector.Is3D || lowVector.Is3D || highVector.Is3D));
            }
        }

        if (value.TryGetValueAsDreamObject<DreamObjectPixloc>(out var clampPixloc) &&
            low.TryGetValueAsDreamObject<DreamObjectPixloc>(out var lowPixloc) &&
            high.TryGetValueAsDreamObject<DreamObjectPixloc>(out var highPixloc)) {
            return new DreamValue(DreamObjectPixloc.Create(bundle.ObjectTree,
                ClampComponent(clampPixloc.X, lowPixloc.X, highPixloc.X),
                ClampComponent(clampPixloc.Y, lowPixloc.Y, highPixloc.Y), clampPixloc.Z));
        }

        // The bounds are the min() and max() of the two, which may make a null bound 0
        if (ByondGreater(low, high))
            (low, high) = (high, low);
        var lower = MinMaxReplaces(low, high, false) ? low : high;
        var upper = MinMaxReplaces(low, high, true) ? low : high;
        (low, high) = (lower, upper);

        // A list is clamped in place, from its last item
        if (value.TryGetValueAsDreamList(out var list)) {
            var items = list.EnumerateValues().ToList();
            for (int i = items.Count - 1; i >= 0; i--) {
                var clamped = Clamp(items[i], low, high);
                if (!clamped.Equals(items[i]))
                    list.SetValue(new DreamValue(i + 1), clamped);
            }

            value.IncRef(); // The arguments are disposed after the call
            return value;
        }

        var result = Clamp(value, low, high);
        result.IncRef();
        return result;

        static DreamValue Clamp(DreamValue value, DreamValue low, DreamValue high) {
            if (ByondGreater(low, value, true))
                return low;
            return ByondGreater(value, high) ? high : value;
        }
    }

    /// <summary>
    /// The &gt; of BYOND for the bounds of clamp(). null is 0 against a number and comes before any text.
    /// NaN is never greater. Other values cannot be compared.
    /// </summary>
    private static bool ByondGreater(DreamValue a, DreamValue b, bool reverseMessage = false) {
        if ((a.IsNull || a.Type == DreamValue.DreamValueType.Float) && (b.IsNull || b.Type == DreamValue.DreamValueType.Float))
            return (a.IsNull ? 0 : a.MustGetValueAsFloat()) > (b.IsNull ? 0 : b.MustGetValueAsFloat());

        if (a.TryGetValueAsString(out var aText) && b.TryGetValueAsString(out var bText))
            return string.CompareOrdinal(aText, bText) > 0;
        if (a.IsNull && b.Type == DreamValue.DreamValueType.String)
            return false;
        if (a.Type == DreamValue.DreamValueType.String && b.IsNull)
            return true;

        if (reverseMessage)
            (a, b) = (b, a);
        throw new DMException($"type mismatch: cannot compare {MinMaxText(a)} to {MinMaxText(b)}");
    }

    /// <summary>
    /// cmptext() and sorttext() and their Ex forms. Values that are not text count as "", except in cmptextEx(), which
    /// compares them as values. Case-insensitive forms compare upper case text and ignore text macros. cmptext() is 1
    /// when all are equal. sorttext() is 1 when the texts are in ascending order, -1 when descending, and 0 when all
    /// are equal or unordered.
    /// </summary>
    private static DreamValue CompareTexts(NativeProc.Bundle bundle, bool caseSensitive, bool equality) {
        string Text(DreamValue value) {
            if (!value.TryGetValueAsString(out var text))
                return string.Empty;
            return caseSensitive ? text : StringFormatDecoder.RemoveFormatting(text).ToUpperInvariant();
        }

        if (bundle.Arguments.Length == 0)
            return new DreamValue(0);

        string previous = Text(bundle.Arguments[0]);
        bool ascending = false, descending = false;
        for (int i = 1; i < bundle.Arguments.Length; i++) {
            if (equality && caseSensitive && (bundle.Arguments[i].Type != DreamValueType.String || bundle.Arguments[0].Type != DreamValueType.String)) {
                if (!bundle.Arguments[i].Equals(bundle.Arguments[0]) || bundle.Arguments[i].Type == DreamValueType.Float && float.IsNaN(bundle.Arguments[i].MustGetValueAsFloat()))
                    return DreamValue.False;
                continue;
            }

            string current = Text(bundle.Arguments[i]);
            int comparison = string.CompareOrdinal(previous, current);
            if (equality && comparison != 0)
                return DreamValue.False;
            ascending |= comparison < 0;
            descending |= comparison > 0;
            previous = current;
        }

        if (equality)
            return DreamValue.True;
        return new DreamValue(ascending == descending ? 0 : ascending ? 1 : -1);
    }

    [DreamProc("cmptext")]
    [DreamProcParameter("T1", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_cmptext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return CompareTexts(bundle, false, true);
    }

    [DreamProc("cmptextEx")]
    [DreamProcParameter("T1", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_cmptextEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return CompareTexts(bundle, true, true);
    }

    [DreamProc("copytext")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_copytext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        int start = TextPositionArgument(bundle, 1, 1);
        int end = TextPositionArgument(bundle, 2, 0);

        if (!bundle.GetArgument(0, "T").TryGetValueAsString(out string? text))
            return (end == 0) ? DreamValue.Null : DreamValue.EmptyString;
        if (!CopyRange(ByteText.Length(text), ref start, ref end))
            return DreamValue.EmptyString;

        return new DreamValue(ByteText.Slice(text, start - 1, end - 1));
    }

    /// <summary>
    /// A text position argument as BYOND reads it. An omitted argument takes the default. An explicit null and a
    /// non-number count as 0. Huge values saturate so later arithmetic cannot overflow.
    /// </summary>
    private static int TextPositionArgument(NativeProc.Bundle bundle, int position, int defaultValue) {
        if (bundle.Arguments.Length <= position)
            return defaultValue;
        if (!bundle.Arguments[position].TryGetValueAsFloat(out float value) || float.IsNaN(value))
            return 0;

        return (int)Math.Clamp(value, -1e9f, 1e9f);
    }

    /// <summary>
    /// BYOND's copytext() range rules for a text of len positions. Returns false when the result is empty.
    /// Negative positions count from the end. Out-of-range positions clamp and never cause an error.
    /// </summary>
    private static bool CopyRange(int len, ref int start, ref int end) {
        if (start == 0)
            return false;
        if (start < 0)
            start = Math.Max(start + len + 1, 1);
        if (start > len)
            return false;

        if (end <= 0)
            end += len + 1;
        if (end > len + 1)
            end = len + 1;

        return end > start;
    }

    /// <summary>The UTF-16 offset of each code point of text, then text.Length, so _char procs count code points.</summary>
    private static int[] CodePointOffsets(string text) {
        var offsets = new List<int>(text.Length + 1);
        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
            offsets.Add(i);

        offsets.Add(text.Length);
        return offsets.ToArray();
    }

    [DreamProc("copytext_char")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_copytext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        int start = TextPositionArgument(bundle, 1, 1);
        int end = TextPositionArgument(bundle, 2, 0);

        if (!bundle.GetArgument(0, "T").TryGetValueAsString(out string? text))
            return (end == 0) ? DreamValue.Null : DreamValue.EmptyString;

        int[] offsets = CodePointOffsets(text);
        if (!CopyRange(offsets.Length - 1, ref start, ref end))
            return DreamValue.EmptyString;

        return new DreamValue(text.Substring(offsets[start - 1], offsets[end - 1] - offsets[start - 1]));
    }

    [DreamProc("CRASH")]
    [DreamProcParameter("msg", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_CRASH(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "msg").TryGetValueAsString(out var message);

        // BYOND doesn't give a message if the value is anything other than a string
        throw new DMCrashRuntime(message ?? string.Empty);
    }

    [DreamProc("_dm_db_new_con")]
    [DreamProcParameter("filename", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc__dm_db_new_con(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var database = bundle.ObjectTree.CreateObject(bundle.ObjectTree.Database);
        database.InitSpawn(new DreamProcArguments(bundle.Arguments));

        return new DreamValue(database);
    }

    [DreamProc("_dm_db_connect")]
    [DreamProcParameter("database", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("filename", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc__dm_db_connect(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "database").TryGetValueAsDreamObject<DreamObjectDatabase>(out var database))
            return DreamValue.False;

        if (!bundle.GetArgument(1, "filename").TryGetValueAsString(out var filename))
            return DreamValue.False;

        return new DreamValue(database.Open(filename) ? 1 : 0);
    }

    [DreamProc("_dm_db_close")]
    [DreamProcParameter("database", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_close(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "database").TryGetValueAsDreamObject<DreamObjectDatabase>(out var database))
            return DreamValue.False;

        database.Close();
        return DreamValue.True;
    }

    [DreamProc("__od_savefile_convert")]
    [DreamProcParameter("path", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("format", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc___od_savefile_convert(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "path").TryGetValueAsString(out var path) ||
            !bundle.GetArgument(1, "format").TryGetValueAsString(out var format) || format is not ("byond" or "opendream"))
            throw new DMException("__od_savefile_convert(path, format): format must be \"byond\" or \"opendream\"");

        var (converted, skipped) = Objects.Types.SavefileConvert.Convert(path, format == "byond");
        foreach (var line in skipped)
            Logger.GetSawmill("opendream.res").Warning($"Savefile not converted: {line}");
        return new DreamValue(converted);
    }

    [DreamProc("_dm_db_is_connected")]
    [DreamProcParameter("database", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_is_connected(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "database").TryGetValueAsDreamObject<DreamObjectDatabase>(out var database))
            return DreamValue.False;

        return new DreamValue(database.IsConnected() ? 1 : 0);
    }

    [DreamProc("_dm_db_quote")]
    [DreamProcParameter("value")]
    public static DreamValue NativeProc__dm_db_quote(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var value = bundle.GetArgument(0, "value");
        if (value.IsNull)
            return new DreamValue("NULL");

        return new DreamValue("'" + value.Stringify().Replace("'", "''") + "'");
    }

    [DreamProc("_dm_db_new_query")]
    [DreamProcParameter("text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("item1")]
    public static DreamValue NativeProc__dm_db_new_query(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var query = bundle.ObjectTree.CreateObject(bundle.ObjectTree.DatabaseQuery);
        query.InitSpawn(new DreamProcArguments(bundle.Arguments));

        return new DreamValue(query);
    }

    [DreamProc("_dm_db_execute")]
    [DreamProcParameter("query", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("database", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_execute(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "query").TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            return DreamValue.False;

        if (!bundle.GetArgument(1, "database").TryGetValueAsDreamObject<DreamObjectDatabase>(out var database) ||
            !database.TryGetConnection(out var connection))
            return DreamValue.False;

        return query.Execute(connection!, database) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("_dm_db_next_row")]
    [DreamProcParameter("query", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_next_row(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "query").TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            return DreamValue.False;

        return new DreamValue(query.NextRow() ? 1 : 0);
    }

    [DreamProc("_dm_db_rows_affected")]
    [DreamProcParameter("query", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_rows_affected(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "query").TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            return new DreamValue(0);

        return new DreamValue(query.RowsAffected());
    }

    [DreamProc("_dm_db_row_count")]
    [DreamProcParameter("query", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_row_count(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "query").TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            return new DreamValue(0);

        return new DreamValue(0); // TODO: rows of a SELECT
    }

    [DreamProc("_dm_db_error_msg")]
    [DreamProcParameter("database_or_query", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc__dm_db_error_msg(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var databaseOrQuery = bundle.GetArgument(0, "database_or_query");
        string? message = null;
        if (databaseOrQuery.TryGetValueAsDreamObject<DreamObjectDatabase>(out var database))
            message = database.GetErrorMessage();
        else if (databaseOrQuery.TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            message = query.GetErrorMessage();

        // No error is null here (ErrorMsg() gives "" as BYOND's /database does)
        return string.IsNullOrEmpty(message) ? DreamValue.Null : new DreamValue(message);
    }

    [DreamProc("_dm_db_columns")]
    [DreamProcParameter("query", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("column", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc__dm_db_columns(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "query").TryGetValueAsDreamObject<DreamObjectDatabaseQuery>(out var query))
            return DreamValue.Null;

        var names = query.GetColumnNames() ?? new List<string>();
        if (bundle.GetArgument(1, "column").TryGetValueAsInteger(out var column))
            return column >= 1 && column <= names.Count ? new DreamValue(names[column - 1]) : DreamValue.Null;

        return new DreamValue(bundle.ObjectTree.CreateList(names.ToArray()));
    }

    [DreamProc("noise_hash")]
    [DreamProcParameter("arg1")]
    public static DreamValue NativeProc_noise_hash(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var numbers = new List<float>();

        foreach (var argument in bundle.Arguments) {
            if (argument.TryGetValueAsString(out _))
                continue; // Reserved hash name

            if (argument.TryGetValueAsDreamList(out var list)) {
                foreach (var listValue in list.EnumerateValues()) {
                    if (listValue.TryGetValueAsFloat(out var number))
                        numbers.Add(number);
                }
            } else if (argument.TryGetValueAsFloat(out var number)) {
                numbers.Add(number);
            }
        }

        if (numbers.Count == 0)
            return new DreamValue(0);

        using var sha256 = SHA256.Create();
        var text = string.Join(";", numbers.Select(number => number.ToString("R", CultureInfo.InvariantCulture)));
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(text));
        var hashValue = BitConverter.ToUInt64(hash, 0);

        return new DreamValue(hashValue / (ulong.MaxValue + 1d));
    }

    [DreamProc("fcopy")]
    [DreamProcParameter("Src", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("Dst", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_fcopy(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg1 = bundle.GetArgument(0, "Src");

        // The source must be a file, text or a datum, and the destination text. A source with no data makes an empty file.
        DreamResource? srcFile = null;
        if (arg1.TryGetValueAsDreamObject<DreamObjectImage>(out _) || arg1.TryGetValueAsDreamList(out _)) {
            throw new DMException("bad file");
        } else if (bundle.ResourceManager.TryLoadIcon(arg1, out var icon)) {
            srcFile = icon;
        } else if (arg1.TryGetValueAsDreamResource(out DreamResource? arg1Rsc)) {
            srcFile = arg1Rsc;
        } else if (arg1.TryGetValueAsDreamObject<DreamObjectSavefile>(out var savefile)) {
            srcFile = savefile.Resource;
        } else if (arg1.TryGetValueAsString(out var srcPath)) {
            // A path that ends in "/" copies the directory
            if (srcPath.EndsWith('/')) {
                if (!bundle.GetArgument(1, "Dst").TryGetValueAsString(out var dstDirectory))
                    throw new DMException("bad file");
                return new DreamValue(dstDirectory.EndsWith('/') && bundle.ResourceManager.CopyDirectory(srcPath, dstDirectory) ? 1 : 0);
            }

            if (srcPath.Length > 0)
                srcFile = bundle.ResourceManager.LoadResource(srcPath);
        } else if (!arg1.TryGetValueAsDreamObject(out var datum) || datum == null) {
            throw new DMException("bad file");
        }

        if (!bundle.GetArgument(1, "Dst").TryGetValueAsString(out var dst))
            throw new DMException("bad file");

        // A file copied to a directory path makes the directory, but copies nothing
        if (dst.EndsWith('/')) {
            bundle.ResourceManager.CreateDirectory(dst);
            return DreamValue.False;
        }

        if (srcFile?.ResourceData == null) {
            bundle.ResourceManager.CopyFile(null, dst);
            return DreamValue.False;
        }

        return new DreamValue(bundle.ResourceManager.CopyFile(srcFile, dst) ? 1 : 0);
    }

    [DreamProc("fcopy_rsc")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_fcopy_rsc(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg1 = bundle.GetArgument(0, "File");

        // A file is already in the cache, so it is itself
        if (arg1.TryGetValueAsDreamResource(out var arg1Rsc))
            return arg1Rsc.HasData ? arg1 : DreamValue.Null;

        if (bundle.ResourceManager.TryLoadIcon(arg1, out var icon)) {
            // HasData: a made icon's PNG is not made here
            if (!icon.HasData)
                return DreamValue.Null;

            // An /icon's made file is in the cache already, and a copy of the same bytes gave this same resource
            // back, after a clone and an MD5 of it
            if (arg1.TryGetValueAsDreamObject<DreamObjectIcon>(out _))
                return new(icon);

            // The bytes only: the copy's pixels are decoded if something reads them (spritesheets only copy)
            if (icon.ResourceData is not { } data)
                return DreamValue.Null;
            return new(bundle.ResourceManager.CreateIconResource(data.ToArray()));
        }
        if (!arg1.TryGetValueAsString(out var filePath))
            return DreamValue.Null;

        var resource = bundle.ResourceManager.CopyFileToCache(filePath);
        return resource == null ? DreamValue.Null : new DreamValue(resource);
    }

    [DreamProc("load_resource")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_load_resource(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return NativeProc_fcopy_rsc(bundle, src, usr);
    }

    [DreamProc("fdel")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_fdel(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue file = bundle.GetArgument(0, "File");

        string? filePath;
        if (file.TryGetValueAsDreamResource(out var resource)) {
            filePath = resource.ResourcePath;
        } else if(!file.TryGetValueAsString(out filePath)) {
            throw new DMException($"{file} is not a valid file");
        }

        if (filePath == null)
            return DreamValue.False;

        bool successful = filePath.EndsWith("/") ? bundle.ResourceManager.DeleteDirectory(filePath) : bundle.ResourceManager.DeleteFile(filePath);
        return new DreamValue(successful ? 1 : 0);
    }

    [DreamProc("fexists")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_fexists(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue file = bundle.GetArgument(0, "File");

        string? filePath;
        if (file.TryGetValueAsDreamResource(out var rsc)) {
            filePath = rsc.ResourcePath;
        } else if (!file.TryGetValueAsString(out filePath)) {
            return DreamValue.Null;
        }

        return new DreamValue(filePath != null && bundle.ResourceManager.DoesFileExist(filePath) ? 1 : 0);
    }

    [DreamProc("file")]
    [DreamProcParameter("Path", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_file(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue path = bundle.GetArgument(0, "Path");

        if (path.TryGetValueAsString(out var rscPath)) {
            var resource = bundle.ResourceManager.LoadResource(rscPath, preserveResourcePath: true);

            return new DreamValue(resource);
        }

        if (path.Type == DreamValueType.DreamResource) {
            return path;
        }

        throw new DMException("invalid filename");
    }

    [DreamProc("file2text")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_file2text(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue file = bundle.GetArgument(0, "File");
        DreamResource? resource;

        if (file.TryGetValueAsString(out var rscPath)) {
            resource = bundle.ResourceManager.LoadResource(rscPath);
            // A path is read from disk each time, as in BYOND: another program can have changed the file
            resource.ReloadFromDisk();
        } else if (!file.TryGetValueAsDreamResource(out resource)) {
            return DreamValue.Null;
        }

        // file(path) stays in the cache: read the file again too
        string? text = resource.ReadAsByondTextFromDisk();
        return (text != null) ? new DreamValue(text) : DreamValue.Null;
    }

    [DreamProc("filter")]
    [DreamProcParameter("type", Type = DreamValueTypeFlag.String)] // Must be from a valid list
    [DreamProcParameter("name", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("size", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("color", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("x", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("y", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("offset", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("flags", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("border", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("render_source", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("icon", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("space", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("transform", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("blend_mode", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("density", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("threshold", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("factor", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("repeat", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("radius", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("falloff", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("alpha", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_filter(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var propertyValues = ArrayPool<DreamValue>.Shared.Rent(bundle.Arguments.Length);

        // ReadOnlySpan shenanigans making things difficult..
        bundle.Arguments.CopyTo(propertyValues);

        static IEnumerable<(string, DreamValue)> EnumerateProperties(List<string> argumentNames, DreamValue[] values) {
            for (int i = 0; i < argumentNames.Count; i++) { // Every argument is a filter property
                var propertyName = argumentNames[i];
                var property = values[i];
                if (property.IsNull)
                    continue;

                yield return (propertyName, property);
            }
        }

        var propertyEnumerator = EnumerateProperties(bundle.Proc.ArgumentNames!, propertyValues);
        var filter = DreamObjectFilter.TryCreateFilter(bundle.ObjectTree, propertyEnumerator);

        ArrayPool<DreamValue>.Shared.Return(propertyValues, clearArray: true);
        return new(filter);
    }

    [DreamProc("findtext")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_findtext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindText(bundle, caseSensitive: false, codePoints: false);
    }

    [DreamProc("findtext_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_findtext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindText(bundle, caseSensitive: false, codePoints: true);
    }

    [DreamProc("findtextEx")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_findtextEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindText(bundle, caseSensitive: true, codePoints: false);
    }

    [DreamProc("findtextEx_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_findtextEx_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindText(bundle, caseSensitive: true, codePoints: true);
    }

    [DreamProc("findlasttext")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_findlasttext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindLastText(bundle, caseSensitive: false, codePoints: false);
    }

    [DreamProc("findlasttext_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_findlasttext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindLastText(bundle, caseSensitive: false, codePoints: true);
    }

    [DreamProc("findlasttextEx")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_findlasttextEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindLastText(bundle, caseSensitive: true, codePoints: false);
    }

    [DreamProc("findlasttextEx_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_findlasttextEx_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return FindLastText(bundle, caseSensitive: true, codePoints: true);
    }

    /// <summary>
    /// findtext() and its variants. Positions are bytes, or code points for the _char procs. A non-text haystack
    /// is "", and a non-text needle (other than a regex) is "". An empty needle matches at the clamped Start.
    /// A match must fit in [Start, End). A far-negative End leaves no room, so the result is 0.
    /// </summary>
    private static DreamValue FindText(NativeProc.Bundle bundle, bool caseSensitive, bool codePoints) {
        bundle.GetArgument(0, "Haystack").TryGetValueAsString(out var text);
        text ??= string.Empty;
        DreamValue needleArg = bundle.GetArgument(1, "Needle");
        needleArg.TryGetValueAsDreamObject(out DreamObjectRegex? regex);
        if (!needleArg.TryGetValueAsString(out var needle))
            needle = string.Empty;

        var units = new TextUnits(text, codePoints);
        int start = (regex != null ? DreamProcNativeRegex.Continuation(regex, text) : null) ?? TextPositionArgument(bundle, 2, 1);
        int end = TextPositionArgument(bundle, 3, 0);
        if (start < 0)
            start = Math.Max(units.Length + start + 1, 1);
        else if (start == 0)
            start = units.Length + 1;
        if (start > units.Length + 1)
            return new DreamValue(0);
        if (end <= 0)
            end = end == 0 ? units.Length + 1 : Math.Max(units.Length + end + 1, 1);
        end = Math.Min(end, units.Length + 1);

        int startChar = units.ToCharIndex(start - 1);
        if (regex is not null) {
            // End only limits where a match may start. The match itself can run past End.
            return new DreamValue(regex.Find(text, start, end, codePoints));
        }

        if (needle.Length == 0)
            return new DreamValue(start);
        if (end - start < TextUnits.UnitLength(needle, codePoints))
            return new DreamValue(0);

        // The match must end at or before End, so End snaps back to a character start
        int endChar = units.ToCharIndexFloor(end - 1);
        if (endChar - startChar < needle.Length)
            return new DreamValue(0);

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int index = text.IndexOf(needle, startChar, endChar - startChar, comparison);
        return new DreamValue(index < 0 ? 0 : units.ToUnit(index) + 1);
    }

    /// <summary>
    /// findlasttext() and its variants. Start is the last position a match may start at (0 is the end, negative
    /// counts back from the end, -1 being the last position). End is the first position a match may start at.
    /// A non-text needle, a regex included, is "". An empty needle gives min(Start, len+1).
    /// </summary>
    private static DreamValue FindLastText(NativeProc.Bundle bundle, bool caseSensitive, bool codePoints) {
        bundle.GetArgument(0, "Haystack").TryGetValueAsString(out var text);
        text ??= string.Empty;
        if (!bundle.GetArgument(1, "Needle").TryGetValueAsString(out var needle))
            needle = string.Empty;

        var units = new TextUnits(text, codePoints);
        int start = TextPositionArgument(bundle, 2, 0);
        int end = TextPositionArgument(bundle, 3, 1);
        if (start <= 0)
            start = start == 0 ? units.Length + 1 : units.Length + start + 1;
        if (start < 1)
            return new DreamValue(0);
        start = Math.Min(start, units.Length + 1);
        // An omitted End is 1. An explicit 0 (null or a non-number included) is the end of the text.
        if (end <= 0)
            end = end == 0 ? units.Length + 1 : Math.Max(units.Length + end + 1, 1);

        if (needle.Length == 0)
            return new DreamValue(start);

        // Start is the latest match start, so it snaps back. End is the earliest, so it snaps forward.
        int latestChar = units.ToCharIndexFloor(start - 1), earliestChar = units.ToCharIndex(end - 1);
        latestChar = Math.Min(latestChar, text.Length - needle.Length);
        if (latestChar < earliestChar)
            return new DreamValue(0);

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int searchEnd = latestChar + needle.Length - 1;
        int index = text.LastIndexOf(needle, searchEnd, searchEnd - earliestChar + 1, comparison);
        return new DreamValue(index < 0 ? 0 : units.ToUnit(index) + 1);
    }

    [DreamProc("flick")]
    [DreamProcParameter("Icon", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("Object", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_flick(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var iconArg = bundle.GetArgument(0, "Icon");
        var objectArg = bundle.GetArgument(1, "Object");

        if (!objectArg.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom))
            return DreamValue.Null;

        var appearance = bundle.AtomManager.MustGetAppearance(atom);
        int iconId;
        if (iconArg.TryGetValueAsString(out var iconState)) {
            if (appearance.Icon == null)
                return DreamValue.Null;

            iconId = appearance.Icon.Value;
        } else if (iconArg.TryGetValueAsDreamResource(out var resource)) {
            iconId = resource.Id;
            iconState = appearance.IconState;
        } else {
            return DreamValue.Null;
        }

        var entitySystemManager = IoCManager.Resolve<IEntitySystemManager>();
        if (!entitySystemManager.TryGetEntitySystem(out ServerAppearanceSystem? appearanceSystem))
            return DreamValue.Null;

        appearanceSystem.Flick(atom, iconId, iconState);
        return DreamValue.Null;
    }

    [DreamProc("flist")]
    [DreamProcParameter("Path", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_flist(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Path").TryGetValueAsString(out var path)) {
            path = "./";
        }

        try {
            var listing = bundle.ResourceManager.EnumerateListing(path);
            var list = bundle.ObjectTree.CreateList(listing);

            return new DreamValue(list);
        } catch (DirectoryNotFoundException) {
            return new DreamValue(bundle.ObjectTree.CreateList()); // empty list
        }
    }

    /// <summary>
    /// A math proc on a vector is a new vector of each component. On a pixloc it is a new pixloc of x and y.
    /// </summary>
    private static bool TryEachComponent(NativeProc.Bundle bundle, DreamValue value, Func<float, float> func, out DreamValue result) {
        if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            result = new(DreamObjectVector.Create(bundle.ObjectTree, func(vector.X), func(vector.Y), func(vector.Z), vector.Is3D));
            return true;
        }

        if (value.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc)) {
            result = new(DreamObjectPixloc.Create(bundle.ObjectTree, func(pixloc.X), func(pixloc.Y), pixloc.Z));
            return true;
        }

        result = default;
        return false;
    }

    [DreamProc("floor")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_floor(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (TryEachComponent(bundle, bundle.GetArgument(0, "A"), MathF.Floor, out var components))
            return components;

        bundle.GetArgument(0, "A").TryGetValueAsFloat(out float floatNum);

        return new DreamValue(MathF.Floor(floatNum));
    }

    [DreamProc("fract")]
    [DreamProcParameter("n", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_fract(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg = bundle.GetArgument(0, "n");
        if (arg.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc))
            return new DreamValue(pixloc.Fract());
        // A vector keeps the sign of a whole number, as fmod() does
        if (TryEachComponent(bundle, arg, n => float.IsInfinity(n) ? 0 : n % 1, out var components))
            return components;

        arg.TryGetValueAsFloat(out float floatNum);

        if(float.IsInfinity(floatNum)) {
            return new DreamValue(0);
        }

        return new DreamValue(floatNum - MathF.Truncate(floatNum));
    }

    [DreamProc("ftime")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("IsCreationTime", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_ftime(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue file = bundle.GetArgument(0, "File");
        DreamValue isCreationTime = bundle.GetArgument(1, "IsCreationTime");

        if (file.TryGetValueAsString(out var rscPath)) {
            var fi = new FileInfo(rscPath);
            if (isCreationTime.IsTruthy()) {
                return new DreamValue((fi.CreationTime - new DateTime(2000, 1, 1)).TotalMilliseconds / 100);
            }

            return new DreamValue((fi.LastWriteTime - new DateTime(2000, 1, 1)).TotalMilliseconds / 100);
        }

        throw new DMException("invalid filename");
    }

    /// <summary>
    /// The arguments of get_step_to() and get_steps_to(), as BYOND 516 takes them (PARITY-8): Ref must be a movable
    /// on the map (a turf gives null). Min under 0, NaN or infinite is 0. A Trg that is not on a turf (null, text, a
    /// datum, an area, something inside another atom) is the point (0, 0) on Ref's level.
    /// </summary>
    private static bool TryGetStepToArgs(NativeProc.Bundle bundle, out DreamObjectMovable refAtom,
        out (int X, int Y, int Z) loc, out (int X, int Y, int Z) dest, out int min) {
        dest = default;
        min = 0;
        loc = default;
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out refAtom!) || refAtom.Deleted)
            return false;

        loc = bundle.AtomManager.GetAtomPosition(refAtom);
        if (loc.Z == 0)
            return false;

        if (bundle.GetArgument(2, "Min").TryGetValueAsFloat(out var minFloat) && float.IsFinite(minFloat) && minFloat > 0)
            min = (int)minFloat;

        var trg = bundle.GetArgument(1, "Trg");
        if (trg.TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom) && trgAtom is not DreamObjectArea &&
            (trgAtom is DreamObjectTurf || trgAtom is DreamObjectMovable { Loc: DreamObjectTurf }))
            dest = bundle.AtomManager.GetAtomPosition(trgAtom);
        else
            dest = (0, 0, loc.Z);
        return true;
    }

    [DreamProc("get_step_to")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Min", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_get_step_to(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!TryGetStepToArgs(bundle, out var refAtom, out var loc, out var dest, out var minArg))
            return DreamValue.Null;

        var worldView = bundle.DreamManager.WorldInstance.DefaultView;
        var maxSteps = Math.Max(worldView.Width, worldView.Height) - 1;
        var steps = bundle.MapManager.CalculateSteps(loc, dest, minArg, maxSteps, refAtom);

        // We perform a whole path-find then return only the first step
        // Truly, DM's most optimized proc
        var direction = steps.FirstOrDefault();
        var stepLoc = direction switch {
            // The ref says get_step_to() returns 0 if there's no change, but it also says it returns null.
            // I wasn't able to get it to return 0 so null it is.
            0 => null,
            _ => DreamProcNativeHelpers.GetStep(bundle.AtomManager, bundle.MapManager, refAtom, direction)
        };

        return new(stepLoc);
    }

    private static readonly AtomDirection[] ClockwiseDirs = [
        AtomDirection.North, AtomDirection.Northeast, AtomDirection.East, AtomDirection.Southeast,
        AtomDirection.South, AtomDirection.Southwest, AtomDirection.West, AtomDirection.Northwest
    ];

    /// <summary>
    /// get_step_away() as BYOND 516 does it (headless checks, PARITY-2): the step straight away from Trg. When a dense
    /// Ref cannot go there (a dense turf or dense movable), the steps 45, 90, 135 and 180 degrees off are tried in
    /// that order, a random one of each free pair. Only density counts; no Enter() or Cross() is called.
    /// Max: 1 to 32767 is the most distance at which a step is still given; under 1 or not a number is
    /// world.view + 1; 32768 and more give null. A Trg that is not an atom on the map counts as straight south.
    /// </summary>
    [DreamProc("get_step_away")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Max", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_get_step_away(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectAtom>(out var refAtom) ||
            refAtom is DreamObjectArea || refAtom.Deleted)
            return DreamValue.Null;

        var loc = bundle.AtomManager.GetAtomPosition(refAtom);
        if (loc.Z == 0)
            return DreamValue.Null;

        int limit;
        if (bundle.GetArgument(2, "Max").TryGetValueAsFloat(out var max) && max >= 1) {
            if (max >= 32768)
                return DreamValue.Null;
            limit = (int)max;
        } else {
            var view = bundle.DreamManager.WorldInstance.DefaultView;
            limit = (Math.Max(view.Width, view.Height) - 1) / 2 + 1; // Not checked on BYOND for a "WxH" view

        }

        AtomDirection away;
        int dist;
        if (bundle.GetArgument(1, "Trg").TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom) &&
            trgAtom is not DreamObjectArea && bundle.AtomManager.GetAtomPosition(trgAtom) is var dest && dest.Z != 0) {
            bundle.MapManager.InFrameOf(loc, ref dest); // Across a flying ship's hull: in Ref's frame
            away = DreamProcNativeHelpers.GetDir(dest, loc); // The z-level does not count
            dist = Math.Max(Math.Abs(dest.X - loc.X), Math.Abs(dest.Y - loc.Y));
        } else {
            away = AtomDirection.North;
            dist = loc.Y;
        }

        if (dist > limit)
            return DreamValue.Null;

        bool moverDense = refAtom.TryGetVariable("density", out var density) && density.IsTruthy();
        density.Dispose();

        // The turf one step in dir, or null when it is off the map or blocked for Ref
        var atomManager = bundle.AtomManager;
        var mapManager = bundle.MapManager;
        DreamObjectTurf? Free(AtomDirection dir) {
            var turf = DreamProcNativeHelpers.GetStep(atomManager, mapManager, refAtom, dir);
            if (turf == null || !moverDense)
                return turf;
            if (turf.IsDense)
                return null;
            if (!mapManager.TryGetCellAt((turf.X, turf.Y), turf.Z, out var cell))
                return turf;
            foreach (var movable in cell.Movables) {
                if (movable == refAtom || !movable.TryGetVariable("density", out var d))
                    continue;
                using (d)
                    if (d.IsTruthy())
                        return null;
            }

            return turf;
        }

        int start = Array.IndexOf(ClockwiseDirs, away);
        if (start < 0) { // Same tile: any of the 8, at random
            var free = new List<DreamObjectTurf>(8);
            foreach (var dir in ClockwiseDirs)
                if (Free(dir) is { } t)
                    free.Add(t);
            return free.Count == 0 ? DreamValue.Null : new(free[bundle.DreamManager.Random.Next(free.Count)]);
        }

        if (Free(away) is { } straight)
            return new(straight);
        for (int off = 1; off <= 4; off++) {
            var a = Free(ClockwiseDirs[(start + off) % 8]);
            var b = off < 4 ? Free(ClockwiseDirs[(start - off + 8) % 8]) : null;
            if (a != null && b != null)
                return new(bundle.DreamManager.Random.Next(2) == 0 ? a : b);
            if (a != null || b != null)
                return new(a ?? b);
        }

        return DreamValue.Null;
    }

    [DreamProc("get_steps_to")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Min", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_get_steps_to(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!TryGetStepToArgs(bundle, out var refAtom, out var loc, out var dest, out var minArg))
            return DreamValue.Null;

        var worldView = bundle.DreamManager.WorldInstance.DefaultView;
        var maxSteps = Math.Max(worldView.Width, worldView.Height) - 1;

        // TODO: The DM ref says null is returned if this needs more than world.view*2 steps, so that's what we do.
        //       However, that's pretty far off what actually happens. It seems to still try to move you towards the goal in some way.
        var steps = bundle.MapManager.CalculateSteps(loc, dest, minArg, maxSteps, refAtom);
        var result = bundle.ObjectTree.CreateList();

        foreach (var step in steps) {
            result.AddValue(new((int)step));
        }

        // Null if there are no steps
        if (result.GetLength() == 0) {
            result.DecRef();
            return DreamValue.Null;
        } else {
            return new(result);
        }
    }

    [DreamProc("generator")]
    [DreamProcParameter("type", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("rand", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_generator(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamObject generator = bundle.ObjectTree.CreateObject(bundle.ObjectTree.Generator);

        generator.InitSpawn(new DreamProcArguments(bundle.Arguments));
        return new DreamValue(generator);
    }

    [DreamProc("hascall")]
    [DreamProcParameter("Object", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("ProcName", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_hascall(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg = bundle.GetArgument(0, "Object");
        if (!arg.TryGetValueAsDreamObject<DreamObject>(out var obj))
            return new DreamValue(0);
        if(!bundle.GetArgument(1, "ProcName").TryGetValueAsString(out var procName))
            return new DreamValue(0);

        return new DreamValue(obj.ObjectDefinition.HasProc(procName) ? 1 : 0);
    }

    [DreamProc("hearers")]
    [DreamProcParameter("Depth", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_hearers(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) { //TODO: Change depending on center
        return DreamProcNativeHelpers.HandleViewersHearers(bundle, usr, true);
    }

    [DreamProc("html_decode")]
    [DreamProcParameter("HtmlText", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_html_decode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        string htmlText = bundle.GetArgument(0, "HtmlText").Stringify();

        return new DreamValue(ByondHtml.Decode(htmlText));
    }

    [DreamProc("html_encode")]
    [DreamProcParameter("PlainText", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_html_encode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        string plainText = bundle.GetArgument(0, "PlainText").Stringify();

        return new DreamValue(ByondHtml.Encode(plainText));
    }

    [DreamProc("icon_states")]
    [DreamProcParameter("Icon", Type = DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("mode", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_icon_states(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        // TODO: implement mode=0 and mode=2 when TILED_ICON_MAP is implemented
        // var mode = bundle.GetArgument(1, "mode").MustGetValueAsInteger();

        var arg = bundle.GetArgument(0, "Icon");

        if (arg.TryGetValueAsDreamObject<DreamObjectIcon>(out var iconObj)) {
            // Fast path for /icon, we don't need to generate the entire DMI
            return CreateIconStatesList(bundle, iconObj.Icon.States.Keys);
        } else if (bundle.ResourceManager.TryLoadIcon(arg, out var iconRsc)) {
            return CreateIconStatesList(bundle, iconRsc.DMI.States.Keys);
        } else if (arg.IsNull) {
            return DreamValue.Null;
        } else {
            throw new DMException($"Bad icon {arg}");
        }
    }

    private static DreamValue CreateIconStatesList(NativeProc.Bundle bundle, IEnumerable<string> states) {
        return new DreamValue(bundle.ObjectTree.CreateList(states.ToArray()));
    }

    [DreamProc("image")]
    [DreamProcParameter("icon", Type = DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("loc", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("icon_state", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("layer", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("pixel_x", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("pixel_y", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_image(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamObject imageObject = bundle.ObjectTree.CreateObject(bundle.ObjectTree.Image);

        imageObject.InitSpawn(new DreamProcArguments(bundle.Arguments)); // TODO: Don't create another thread
        return new DreamValue(imageObject);
    }

    [DreamProc("isarea")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_isarea(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            if (!arg.IsDreamObject<DreamObjectArea>())
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("isfile")]
    [DreamProcParameter("File")]
    public static DreamValue NativeProc_isfile(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue file = bundle.GetArgument(0, "File");

        return new DreamValue((file.Type == DreamValueType.DreamResource) ? 1 : 0);
    }

    [DreamProc("isicon")]
    [DreamProcParameter("Icon")]
    public static DreamValue NativeProc_isicon(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue icon = bundle.GetArgument(0, "Icon");
        return new DreamValue(bundle.ResourceManager.TryLoadIcon(icon, out _) ? 1 : 0);
    }

    [DreamProc("isinf")]
    [DreamProcParameter("n", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_isinf(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.GetArgument(0, "n").TryGetValueAsFloat(out float floatnum)) {
            return new DreamValue(float.IsInfinity(floatnum) ? 1f : 0f);
        }

        return DreamValue.False;
    }

    [DreamProc("islist")]
    [DreamProcParameter("Object")]
    public static DreamValue NativeProc_islist(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bool isList = bundle.GetArgument(0, "Object").TryGetValueAsIDreamList(out _);
        return new DreamValue(isList ? 1 : 0);
    }

    [DreamProc("isloc")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_isloc(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            // The DM reference says "mobs, objs, turfs, or areas"
            // You might think this excludes /atom/movable, but it does not
            // So test for any DreamObjectAtom type
            if (!arg.TryGetValueAsDreamObject<DreamObjectAtom>(out _))
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("ismob")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_ismob(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            if (!arg.IsDreamObject<DreamObjectMob>())
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("isobj")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_isobj(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            if (!arg.TryGetValueAsDreamObject(out var dreamObject) || dreamObject == null || !dreamObject.IsSubtypeOf(bundle.ObjectTree.Obj))
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("ismovable")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_ismovable(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            if (!arg.IsDreamObject<DreamObjectMovable>())
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("isnan")]
    [DreamProcParameter("n", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_isnan(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.GetArgument(0, "n").TryGetValueAsFloat(out float floatNum))
            return new DreamValue(float.IsNaN(floatNum) ? 1 : 0);

        return DreamValue.False;
    }

    /// <summary>
    /// get_dist(): the largest of the x, y and z distances. The same atom is -1, and an atom off the map is infinitely far.
    /// </summary>
    [DreamProc("get_dist")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Loc2", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_get_dist(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        // A value is -1 from itself. Values that are not atoms on the map, and areas, are infinitely far.
        if (bundle.GetArgument(0, "Loc1").Equals(bundle.GetArgument(1, "Loc2")))
            return new DreamValue(-1);

        // Pixlocs are apart by the larger pixel distance, in tiles
        if (bundle.GetArgument(0, "Loc1").TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc1) &&
            bundle.GetArgument(1, "Loc2").TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc2)) {
            return new DreamValue(MathF.Max(MathF.Abs(pixloc2.X - pixloc1.X), MathF.Abs(pixloc2.Y - pixloc1.Y)) /
                                  bundle.DreamManager.WorldInstance.IconSize);
        }

        if (!bundle.GetArgument(0, "Loc1").TryGetValueAsDreamObject<DreamObjectAtom>(out var loc1) ||
            !bundle.GetArgument(1, "Loc2").TryGetValueAsDreamObject<DreamObjectAtom>(out var loc2) ||
            loc1 is DreamObjectArea || loc2 is DreamObjectArea)
            return new DreamValue(float.PositiveInfinity);
        if (loc1 == loc2)
            return new DreamValue(-1);

        var pos1 = bundle.AtomManager.GetAtomPosition(loc1);
        var pos2 = bundle.AtomManager.GetAtomPosition(loc2);
        if (pos1.Z == 0 || pos2.Z == 0)
            return new DreamValue(float.PositiveInfinity);

        // The z-level does not count. A flying ship and its host: in host tiles.
        bundle.MapManager.SameWorld(ref pos1, ref pos2);
        return new DreamValue(Math.Max(Math.Abs(pos2.X - pos1.X), Math.Abs(pos2.Y - pos1.Y)));
    }

    [DreamProc("jointext")]
    [DreamProcParameter("List")]
    [DreamProcParameter("Glue")]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_jointext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var listValue = bundle.GetArgument(0, "List");
        if (listValue.TryGetValueAsIDreamList(out var list)) {
            return new DreamValue(DreamProcNativeList.Join(list, bundle.Arguments.Length > 1 ? bundle.Arguments[1] : DreamValue.Null,
                DreamProcNativeList.ListPosition(bundle, 2, 1), DreamProcNativeList.ListPosition(bundle, 3, 0)));
        }

        if (listValue.TryGetValueAsString(out var text))
            return new DreamValue(text);
        throw new DMException("bad text or out of bounds");
    }

    [DreamProc("isnull")]
    [DreamProcParameter("Val")]
    public static DreamValue NativeProc_isnull(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "Val");

        return new DreamValue((value.IsNull) ? 1 : 0);
    }

    [DreamProc("isnum")]
    [DreamProcParameter("Val")]
    public static DreamValue NativeProc_isnum(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "Val");

        return new DreamValue((value.Type == DreamValueType.Float) ? 1 : 0);
    }

    [DreamProc("ispath")]
    [DreamProcParameter("Val")]
    [DreamProcParameter("Type", Type = DreamValueTypeFlag.DreamType)]
    public static DreamValue NativeProc_ispath(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "Val");
        DreamValue type = bundle.GetArgument(1, "Type");

        if (!value.TryGetValueAsType(out var valueType))
            return new DreamValue(0);

        // With a second argument, it must be a type
        if (bundle.Arguments.Length < 2)
            return new DreamValue(1);
        return new DreamValue(type.TryGetValueAsType(out var ancestor) && valueType.ObjectDefinition.IsSubtypeOf(ancestor) ? 1 : 0);
    }

    [DreamProc("istext")]
    [DreamProcParameter("Val")]
    public static DreamValue NativeProc_istext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "Val");

        return new DreamValue((value.Type == DreamValueType.String) ? 1 : 0);
    }

    [DreamProc("isturf")]
    [DreamProcParameter("Loc1", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_isturf(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        foreach (var arg in bundle.Arguments) {
            if (!arg.IsDreamObject<DreamObjectTurf>())
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    [DreamProc("json_decode")]
    [DreamProcParameter("JSON", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("flags", Type = DreamValueTypeFlag.Float)]
    [MustDisposeResource]
    public static DreamValue NativeProc_json_decode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "JSON").TryGetValueAsString(out var json);
        // Comments are allowed only when there is no flags argument, not when it is null
        int? flags = bundle.Arguments.Length < 2 ? null : bundle.Arguments[1].TryGetValueAsInteger(out var flagsValue) ? flagsValue : 0;
        return ByondJson.Decode(json, flags, bundle.ObjectTree);
    }

    [DreamProc("json_encode")]
    [DreamProcParameter("Value")]
    [DreamProcParameter("flags")]
    public static DreamValue NativeProc_json_encode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(1, "flags").TryGetValueAsInteger(out var flags);
        return new DreamValue(ByondJson.Encode(bundle.GetArgument(0, "Value"), flags, bundle.Thread.Current as DMProcState));
    }

    public static DreamValue _length(DreamValue value, bool countBytes) {
        if (value.TryGetValueAsString(out var str)) {
            return new DreamValue(countBytes ? ByteText.Length(str) : str.EnumerateRunes().Count());
        } else if (value.TryGetValueAsIDreamList(out var list)) {
            return new DreamValue(list.GetLength());
        } else if (value.TryGetValueAsDreamResource(out var resource)) {
            return new DreamValue(resource.ResourceData?.Length ?? 0);
        } else if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            return new DreamValue(vector.Len);
        } else if (value.Type is DreamValueType.Float or DreamValueType.DreamObject or DreamValueType.DreamType) {
            return new DreamValue(0);
        }

        throw new DMException($"Cannot check length of {value}");
    }

    [DreamProc("length_char")]
    [DreamProcParameter("E")]
    public static DreamValue NativeProc_length_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "E");
        return _length(value, false);
    }

    [DreamProc("lerp")]
    [DreamProcParameter("A")]
    [DreamProcParameter("B")]
    [DreamProcParameter("factor", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_lerp(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue valA = bundle.GetArgument(0, "A");
        DreamValue valB = bundle.GetArgument(1, "B");
        DreamValue valFactor = bundle.GetArgument(2, "factor");

        if (!valFactor.TryGetValueAsFloatCoerceNull(out var factor))
            throw new DMException($"lerp factor {valFactor} is not a num");

        if (valA.TryGetValueAsFloatCoerceNull(out var floatA) && valB.TryGetValueAsFloatCoerceNull(out var floatB)) {
            return new DreamValue(floatA + (floatB - floatA) * factor);
        }

        if (valA.TryGetValueAsDreamObject<DreamObjectVector>(out var vectorA) &&
            valB.TryGetValueAsDreamObject<DreamObjectVector>(out var vectorB)) {
            var result = bundle.ObjectTree.CreateObject<DreamObjectVector>(bundle.ObjectTree.Vector);
            var is3D = vectorA.Is3D || vectorB.Is3D;

            result.Initialize(is3D
                ? new(new(vectorA.X + (vectorB.X - vectorA.X) * factor),
                    new(vectorA.Y + (vectorB.Y - vectorA.Y) * factor),
                    new(vectorA.Z + (vectorB.Z - vectorA.Z) * factor))
                : new(new(vectorA.X + (vectorB.X - vectorA.X) * factor),
                    new(vectorA.Y + (vectorB.Y - vectorA.Y) * factor)));

            return new DreamValue(result);
        }

        if (valA.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixA) &&
            valB.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixB)) {
            var result = DreamObjectMatrix.MatrixClone(bundle.ObjectTree, matrixA);
            DreamObjectMatrix.InterpolateMatrix(result, matrixB, factor);

            return new DreamValue(result);
        }

        // TODO: Change this to a type mismatch runtime once the other valid arg types are supported
        throw new NotImplementedException($"lerp() currently only supports nums and null; got {valA} and {valB}");
    }

    [DreamProc("list2params")]
    [DreamProcParameter("List")]
    public static DreamValue NativeProc_list2params(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "List").TryGetValueAsIDreamList(out var list))
            return new DreamValue(string.Empty);

        return new DreamValue(List2Params(list, bundle.RefManager));
    }

    [DreamProc("load_ext")]
    [DreamProcParameter("LibName", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("FuncName", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_load_ext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var library = DMOpcodeHandlers.NormalizeExternalLibraryName(bundle.GetArgument(0, "LibName").MustGetValueAsString());
        var function = bundle.GetArgument(1, "FuncName").MustGetValueAsString();

        DMOpcodeHandlers.ResolveExternalFunction(bundle.ResourceManager, library, function);

        return new DreamValue(new DreamObjectExternalProc(bundle.ObjectTree.Root.ObjectDefinition, library, function));
    }

    [DreamProc("lowertext")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_lowertext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg = bundle.GetArgument(0, "T");
        if (!arg.TryGetValueAsString(out var text)) {
            arg.IncRef(); // The arguments are disposed after the call
            return arg;
        }

        return new DreamValue(text.ToLowerInvariant());
    }

    // TODO: Out-line all of the exception throws into no-inline functions.
    [DreamProc("matrix")]
    [DreamProcParameter("a")]
    [DreamProcParameter("b")]
    [DreamProcParameter("c")]
    [DreamProcParameter("d")]
    [DreamProcParameter("e")]
    [DreamProcParameter("f")]
    public static DreamValue NativeProc_matrix(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamObjectMatrix matrix;
        // normal, documented uses of matrix().
        switch(bundle.Arguments.Length) {
            case 6: // Take the arguments and construct a matrix.
            case 0: // Since arguments are empty, this just creates an identity matrix.
                matrix = bundle.ObjectTree.CreateObject<DreamObjectMatrix>(bundle.ObjectTree.Matrix);

                matrix.InitSpawn(new DreamProcArguments(bundle.Arguments));
                return new DreamValue(matrix);
            case 1: // Clone the matrix, as a plain /matrix. matrix(null) is the identity.
                var firstArg = bundle.GetArgument(0, "a");
                if (firstArg.IsNull)
                    return new DreamValue(DreamObjectMatrix.MakeMatrix(bundle.ObjectTree, 1, 0, 0, 0, 1, 0));
                if (!firstArg.TryGetValueAsDreamObject<DreamObjectMatrix>(out var argObject)) // Expecting a matrix here
                    throw new DMException(firstArg.Type == DreamValue.DreamValueType.Float && firstArg.MustGetValueAsFloat() is > 0 and < 5
                        ? "Wrong number of arguments in matrix operation"
                        : "Invalid matrix");
                return new DreamValue(DreamObjectMatrix.MakeMatrix(bundle.ObjectTree, argObject.A, argObject.B, argObject.C, argObject.D, argObject.E, argObject.F));
            case 5:
                throw new DMException("Wrong number of arguments in matrix operation");
            case 4:
            case 3:
            case 2:
                break;
            default:
                throw new ArgumentException($"/matrix() called with {bundle.Arguments.Length}, expected 6 or less");
        }

        /* Byond here be dragons.
            * In 2015, Lummox posted onto the BYOND forums this little blog post: http://www.byond.com/forum/post/1881375
            * in it, he describes an otherwise-completely-undocumented use of the matrix() proc
            * in which it takes, some sort of "opcode" and some system of arguments and does stuff with them,
            * all of which are just aliases for already-existing behaviour in DM through the /matrix methods
            * (m.Clone() or m.Interpolate() and so on)
            *
            * Normally I'd never stoop to developing any such ridiculous behaviour, but for some reason,
            * Paradise and a few other targets actually make use of these alternative signatures.
            * So, here's that.
        */
        //First lets extract the opcode.
        var opcodeArgument = bundle.GetArgument(bundle.Arguments.Length - 1, "opcode");
        if (!opcodeArgument.TryGetValueAsInteger(out int opcodeArgumentValue))
            throw new ArgumentException($"/matrix() override called with '{opcodeArgument}', expecting opcode");

        bool doModify = false; // A bool to represent the MATRIX_MODIFY flag
        if ((opcodeArgumentValue & (int)MatrixOpcode.Modify) == (int)MatrixOpcode.Modify) {
            doModify = true;
            opcodeArgumentValue &= ~(int)MatrixOpcode.Modify;
        }

        MatrixOpcode opcode = (MatrixOpcode)opcodeArgumentValue;
        if (!Enum.IsDefined(opcode))
            throw new ArgumentException($"/matrix() override called with invalid opcode '{opcodeArgumentValue}'");

        //Now do the transformation or whatever that's implied by the opcode.
        var firstArgument = bundle.GetArgument(0, "a");
        var secondArgument = bundle.GetArgument(1, "b");
        switch (opcode) {
            case MatrixOpcode.Copy: // Clone the matrix. Basically a redundant version of matrix(m).
                if (!firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var argObject)) // Expecting a matrix here
                    throw new ArgumentException($"/matrix() called with invalid argument '{firstArgument}'");

                matrix = DreamObjectMatrix.MatrixClone(bundle.ObjectTree, argObject);
                return new DreamValue(matrix);
            case MatrixOpcode.Invert:
                if (!firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixInput)) // Expecting a matrix here
                    throw new ArgumentException($"/matrix() called with invalid argument '{firstArgument}'");

                //Choose whether we are inverting the original matrix or a clone of it
                var invertableMatrix = doModify ? matrixInput : DreamObjectMatrix.MatrixClone(bundle.ObjectTree, matrixInput);
                if (DreamObjectMatrix.TryInvert(invertableMatrix)) {
                    if (doModify)
                        invertableMatrix.IncRef();

                    return new DreamValue(invertableMatrix);
                }

                if (!doModify)
                    invertableMatrix.DecRef();

                throw new ArgumentException("/matrix provided for MATRIX_INVERT cannot be inverted");
            case MatrixOpcode.Rotate:
                var angleArgument = firstArgument;
                if (firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixToRotate))
                    angleArgument = secondArgument; //We have a matrix to rotate, and an angle to rotate it by.
                angleArgument.TryGetValueAsFloat(out float rotationAngle); // An angle that is not a number is 0

                var (angleSin, angleCos) = DreamObjectMatrix.RotationSinCos(rotationAngle);

                var rotationMatrix = DreamObjectMatrix.MakeMatrix(bundle.ObjectTree, angleCos, angleSin, 0, -angleSin, angleCos, 0);
                if (matrixToRotate == null)
                    return new DreamValue(rotationMatrix);

                if (!doModify)
                    matrixToRotate = DreamObjectMatrix.MatrixClone(bundle.ObjectTree, matrixToRotate);

                DreamObjectMatrix.MultiplyMatrix(matrixToRotate, rotationMatrix);
                rotationMatrix.DecRef();
                if (doModify)
                    matrixToRotate.IncRef();

                return new DreamValue(matrixToRotate);
            case MatrixOpcode.Scale:
                //Four possible signatures: two to create a scale-matrix, and one to scale an existing matrix
                //matrix(scale, MATRIX_SCALE)
                //matrix(x,  y, MATRIX_SCALE)
                //
                //matrix(m1,scale,MATRIX_SCALE)
                //matrix(m1,x,y,MATRIX_SCALE)
                float horizontalScale;
                float verticalScale;
                if (firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixArgument)) { // scaling a matrix
                    var scaledMatrix = doModify
                        ? matrixArgument
                        : DreamObjectMatrix.MatrixClone(bundle.ObjectTree, matrixArgument);

                    if (!secondArgument.TryGetValueAsFloat(out horizontalScale)) {
                        if (!doModify)
                            scaledMatrix.DecRef();

                        throw new ArgumentException($"/matrix() called with invalid scaling factor '{secondArgument}'");
                    }

                    if (bundle.Arguments.Length == 4) {
                        if (!bundle.GetArgument(2, "c").TryGetValueAsFloat(out verticalScale)) {
                            if (!doModify)
                                scaledMatrix.DecRef();

                            throw new ArgumentException($"/matrix() called with invalid scaling factor '{bundle.GetArgument(2, "c")}'");
                        }
                    } else {
                        verticalScale = horizontalScale;
                    }

                    DreamObjectMatrix.ScaleMatrix(scaledMatrix, horizontalScale, verticalScale);
                    if (doModify)
                        scaledMatrix.IncRef();

                    return new DreamValue(scaledMatrix);
                } else { // making a scale-matrix. Factors that are not numbers are 0, and a null x is y.
                    firstArgument.TryGetValueAsFloat(out horizontalScale);
                    if (bundle.Arguments.Length == 3) { // The 3-argument version of scale. matrix(x,y, MATRIX_SCALE)
                        secondArgument.TryGetValueAsFloat(out verticalScale);
                        if (firstArgument.IsNull)
                            horizontalScale = verticalScale;
                    } else { // The 2-argument version. matrix(scale, MATRIX_SCALE)
                        verticalScale = horizontalScale;
                    }

                    //A scaling matrix has the form {s,0,0, 0,s,0}, where s is the scaling factor.
                    return new DreamValue(DreamObjectMatrix.MakeMatrix(bundle.ObjectTree, horizontalScale, 0, 0, 0, verticalScale, 0));
                }
            case MatrixOpcode.Translate:
                //Possible signatures:
                //matrix(x, MATRIX_TRANSLATE), although this one isn't even freaking documented in the blog post!!
                //matrix(x, y, MATRIX_TRANSLATE)
                //matrix(m1, x, y, MATRIX_TRANSLATE)
                if(bundle.Arguments.Length == 4) { // the 4-arg situation
                    if (!firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var targetMatrix)) // Expecting a matrix here
                        throw new ArgumentException($"/matrix() called with invalid argument '{firstArgument}', expecting matrix");

                    DreamObjectMatrix translateMatrix;
                    if (doModify)
                        translateMatrix = targetMatrix;
                    else
                        translateMatrix = DreamObjectMatrix.MatrixClone(bundle.ObjectTree, targetMatrix);

                    bundle.GetArgument(1,"b").TryGetValueAsFloat(out float horizontalOffset);
                    translateMatrix.C += horizontalOffset;

                    bundle.GetArgument(2, "c").TryGetValueAsFloat(out float verticalOffset);
                    translateMatrix.F += verticalOffset;
                    if (doModify)
                        translateMatrix.IncRef();

                    return new DreamValue(translateMatrix);
                }

                // Offsets that are not numbers are 0
                float verticalShift;
                firstArgument.TryGetValueAsFloat(out var horizontalShift);
                if (bundle.Arguments.Length == 3) {
                    bundle.GetArgument(1, "b").TryGetValueAsFloat(out verticalShift);
                } else {
                    verticalShift = horizontalShift;
                }

                var translationMatrix = DreamObjectMatrix.MakeMatrix(bundle.ObjectTree, 1, 0, horizontalShift, 0, 1, verticalShift);
                return new DreamValue(translationMatrix);
            case MatrixOpcode.Interpolate:
                if (!firstArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var interpolateFrom))
                    throw new ArgumentException($"/matrix() called with invalid argument '{firstArgument}', expecting matrix");
                if (!secondArgument.TryGetValueAsDreamObject<DreamObjectMatrix>(out var interpolateTo))
                    throw new ArgumentException($"/matrix() called with invalid argument '{secondArgument}', expecting matrix");
                if (!bundle.GetArgument(2, "c").TryGetValueAsFloat(out var interpolateT))
                    throw new ArgumentException($"/matrix() called with invalid interpolation factor '{bundle.GetArgument(2, "c")}'");

                var interpolatedMatrix = doModify
                    ? interpolateFrom
                    : DreamObjectMatrix.MatrixClone(bundle.ObjectTree, interpolateFrom);
                DreamObjectMatrix.InterpolateMatrix(interpolatedMatrix, interpolateTo, interpolateT);
                if (doModify)
                    interpolatedMatrix.IncRef();

                return new DreamValue(interpolatedMatrix);
            default: // Being here means that the opcode is defined but not yet implemented within this switch.
                throw new NotImplementedException($"/matrix() called with unimplemented opcode '{Enum.GetName(opcode)}'");
        }
    }

    private static DreamValue MaxComparison(DreamValue max, DreamValue value) {
        if (value.TryGetValueAsFloat(out var lFloat)) {
            if (max.IsNull && lFloat >= 0)
                max = value;
            else if (max.TryGetValueAsFloat(out var rFloat) && lFloat > rFloat)
                max = value;
        } else if (value.IsNull) {
            if (max.TryGetValueAsFloat(out var maxFloat) && maxFloat <= 0)
                max = value;
        } else if (value.TryGetValueAsString(out var lString)) {
            if (max.IsNull)
                max = value;
            else if (max.TryGetValueAsString(out var rString) && string.Compare(lString, rString, StringComparison.Ordinal) > 0)
                max = value;
        } else {
            throw new DMException($"Cannot compare {max} and {value}");
        }

        return max;
    }

    [DreamProc("max")]
    [DreamProcParameter("A")]
    public static DreamValue NativeProc_max(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return MinMax(bundle, true);
    }

    [DreamProc("md5")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_md5(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if(bundle.Arguments.Length > 1) throw new DMException("md5() only takes one argument");
        DreamValue arg = bundle.GetArgument(0, "T");

        byte[] bytes;

        if (arg.TryGetValueAsDreamResource(out DreamResource? resource)) {
            byte[]? filebytes = resource.ResourceData;

            if (filebytes == null) {
                return DreamValue.Null;
            }

            bytes = filebytes;
        } else if (arg.TryGetValueAsString(out string? textdata)) {
            bytes = Encoding.UTF8.GetBytes(textdata);
        } else {
            return DreamValue.Null;
        }

        MD5 md5 = MD5.Create();
        byte[] output = md5.ComputeHash(bytes);
        //Match BYOND formatting
        string hash = BitConverter.ToString(output).Replace("-", "").ToLower();
        return new DreamValue(hash);
    }

    [DreamProc("min")]
    [DreamProcParameter("A")]
    public static DreamValue NativeProc_min(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return MinMax(bundle, false);
    }

    /// <summary>
    /// min() and max() as in BYOND: each value takes the place of the result when it is less (or greater) or equal.
    /// The arguments go from the last to the first; the items of one list argument go from the first.
    /// </summary>
    private static DreamValue MinMax(NativeProc.Bundle bundle, bool isMax) {
        // Numbers only, the usual call: no lists
        if (bundle.Arguments.Length > 1) {
            var numbers = true;
            float best = 0;
            for (int i = 0; i < bundle.Arguments.Length; i++) {
                if (!bundle.Arguments[i].TryGetValueAsFloat(out var number) || float.IsNaN(number)) {
                    numbers = false;
                    break;
                }

                best = i == 0 ? number : (isMax ? MathF.Max(best, number) : MathF.Min(best, number));
            }

            if (numbers)
                return new DreamValue(best);
        }

        List<DreamValue> values;
        bool fromEnd = true;
        if (bundle.Arguments.Length == 1) {
            DreamValue arg = bundle.GetArgument(0, "A");
            if (!arg.TryGetValueAsIDreamList(out var list)) {
                arg.IncRef(); // The arguments are disposed after the call
                return arg;
            }

            values = list.EnumerateValues().ToList();
            fromEnd = false;
        } else {
            values = bundle.Arguments.ToArray().ToList();
        }

        if (values.Count == 0)
            return DreamValue.Null;
        if (fromEnd)
            values.Reverse();

        // A vector with null gives null
        if (values.Exists(v => v.IsNull) && values.Exists(v => v.TryGetValueAsDreamObject<DreamObjectVector>(out _)) &&
            values.TrueForAll(v => v.IsNull || v.TryGetValueAsDreamObject<DreamObjectVector>(out _)))
            return DreamValue.Null;

        // Pixlocs give the least (or greatest) x and y
        if (values.TrueForAll(v => v.TryGetValueAsDreamObject<DreamObjectPixloc>(out _))) {
            var pixlocs = values.Select(v => (DreamObjectPixloc)v.MustGetValueAsDreamObject()!).ToList();
            var (x, y) = (pixlocs[0].X, pixlocs[0].Y);
            foreach (var pixloc in pixlocs.Skip(1)) {
                x = isMax ? MathF.Max(x, pixloc.X) : MathF.Min(x, pixloc.X);
                y = isMax ? MathF.Max(y, pixloc.Y) : MathF.Min(y, pixloc.Y);
            }

            return new DreamValue(DreamObjectPixloc.Create(bundle.ObjectTree, x, y, pixlocs[0].Z));
        }

        // Vectors give the least (or greatest) of each component
        if (values.TrueForAll(v => v.TryGetValueAsDreamObject<DreamObjectVector>(out _))) {
            var vectors = values.Select(v => (DreamObjectVector)v.MustGetValueAsDreamObject()!).ToList();
            var combined = vectors[0].AsVector3;
            foreach (var vector in vectors.Skip(1))
                combined = isMax ? System.Numerics.Vector3.Max(combined, vector.AsVector3) : System.Numerics.Vector3.Min(combined, vector.AsVector3);

            return new DreamValue(vectors.Exists(v => v.Is3D)
                ? DreamObjectVector.CreateFromValue(combined, bundle.ObjectTree)
                : DreamObjectVector.CreateFromValue(new System.Numerics.Vector2(combined.X, combined.Y), bundle.ObjectTree));
        }

        DreamValue result = values[0];
        for (int i = 1; i < values.Count; i++) {
            if (MinMaxReplaces(values[i], result, isMax))
                result = values[i];
        }

        result.IncRef();
        return result;
    }

    /// <summary>
    /// If value takes the place of result. null is 0 against a number, but a null value must be strictly less
    /// (or greater). A null value takes the place of text only in min(). NaN is never less or greater.
    /// </summary>
    private static bool MinMaxReplaces(DreamValue value, DreamValue result, bool isMax) {
        if (value.IsNull) {
            if (result.TryGetValueAsFloat(out var number))
                return isMax ? 0 > number : 0 < number;
            return result.IsNull || (!isMax && result.Type == DreamValue.DreamValueType.String);
        }

        if ((value.IsNull || value.Type == DreamValue.DreamValueType.Float) &&
            (result.IsNull || result.Type == DreamValue.DreamValueType.Float)) {
            float v = value.IsNull ? 0 : value.MustGetValueAsFloat();
            float r = result.IsNull ? 0 : result.MustGetValueAsFloat();
            return isMax ? v >= r : v <= r;
        }

        if (value.TryGetValueAsString(out var valueText)) {
            if (result.IsNull)
                return false;
            if (result.TryGetValueAsString(out var resultText)) {
                int order = string.CompareOrdinal(valueText, resultText);
                return isMax ? order >= 0 : order <= 0;
            }
        }

        throw new DMException($"type mismatch: cannot compare {MinMaxText(result)} to {MinMaxText(value)}");
    }

    /// <summary>A value in a type mismatch error: text in quotes, numbers and vectors as they are, others with their type</summary>
    private static string MinMaxText(DreamValue value) {
        if (value.TryGetValueAsString(out var text))
            return $"\"{text}\"";
        if (value.IsNull)
            return "null";
        if (value.TryGetValueAsType(out var type))
            return $"{type.Path} ({type.Path})";
        if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            return vector.ToString();
        if (value.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc))
            return pixloc.ToString();
        if (value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject is not null and not DreamObjectVector)
            return $"{value.Stringify()} ({dreamObject.ObjectDefinition.Type})";
        return value.Stringify();
    }

    [DreamProc("nonspantext")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needles", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_nonspantext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SpanText(bundle, false, false);
    }

    [DreamProc("nonspantext_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needles", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_nonspantext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SpanText(bundle, true, false);
    }

    [DreamProc("num2text")]
    [DreamProcParameter("N")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_num2text(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue number = bundle.GetArgument(0, "N");

        number.TryGetValueAsFloat(out float floatNum);

        // Digits that are not a number count as 0
        int digits = 6;
        if (bundle.Arguments.Length > 1) {
            digits = bundle.Arguments[1].TryGetValueAsFloat(out var digitsValue) && !float.IsNaN(digitsValue)
                ? (int)Math.Clamp(digitsValue, -1e9f, 1e9f)
                : 0;
        }

        if (bundle.Arguments.Length > 2) {
            if (!bundle.Arguments[2].TryGetValueAsFloat(out var radix) || float.IsNaN(radix) || (int)radix is < 2 or > 36)
                throw new DMException("bad radix");
            return new DreamValue(DreamProcNativeHelpers.FormatRadix(floatNum, digits, (int)radix));
        }

        return new DreamValue(DreamProcNativeHelpers.FormatSignificant(floatNum, digits));
    }

    [DreamProc("ohearers")]
    [DreamProcParameter("Depth", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_ohearers(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) { //TODO: Change depending on center
        return DreamProcNativeHelpers.HandleOviewersOhearers(bundle, usr, true);
    }

    /// <summary>
    /// view(), range(), oview() and orange(). The list has the contents of the center, then each turf in range (only the
    /// visible ones for view()) with its area and contents. oview() and orange() leave out the center and its contents.
    /// A range of "WxH" is a rectangle; an even size has its extra row and column below and to the left.
    /// view() and oview() of a mob use its sight and see_invisible (BYOND 516, PARITY-6): BLIND sees nothing,
    /// SEE_THRU or SEE_MOBS|SEE_OBJS|SEE_TURFS see the whole rect, SEE_OBJS and SEE_MOBS see invisible objs and mobs
    /// (up to 100). range() hides invisibility 101 only. A client center is its eye, with its mob's sight; its mob
    /// and the mob's contents are not listed; with MOB_PERSPECTIVE the tiles are the ones its mob sees.
    /// </summary>
    private static DreamValue ViewOrRange(NativeProc.Bundle bundle, DreamObject? usr, bool isView, bool excludeCenter) {
        (DreamObjectAtom? center, ViewRange range) = DreamProcNativeHelpers.ResolveViewArguments(bundle.DreamManager,
            usr as DreamObjectAtom, bundle.Arguments, out var client);
        if (center is null)
            return new DreamValue(bundle.ObjectTree.CreateList());

        // The mob whose sight counts
        DreamObjectMob? viewer = client != null ? client.Connection.Mob : center as DreamObjectMob;
        SightFlags sight = isView && viewer != null ? viewer.Sight : 0;
        const SightFlags seeAll = SightFlags.SeeMobs | SightFlags.SeeObjs | SightFlags.SeeTurfs;
        if ((sight & SightFlags.Blind) != 0)
            return BlindView(bundle, center, client != null, excludeCenter);

        bool xray = (sight & SightFlags.SeeThroughOpaque) != 0 || (sight & seeAll) == seeAll;
        int seeInvisible = isView && viewer != null ? viewer.SeeInvisible : 100;
        bool seeObjs = (sight & SightFlags.SeeObjs) != 0, seeMobs = (sight & SightFlags.SeeMobs) != 0;

        // Room for each turf and its area, so the list does not grow many times
        bool walksMap = range.Width > 0 && range.Height > 0 && (client != null || center is not DreamObjectMovable { Loc: { } and not DreamObjectTurf });
        DreamList list = bundle.ObjectTree.CreateList(walksMap ? Math.Min(range.Width * range.Height + 1, 1024) : 0);

        // Contents of the center, areas, and atoms in a container. Turfs and movables of cells go in only when hasPreAdded.
        HashSet<DreamObject> added = new();
        HashSet<DreamObject>? excluded = null;
        // A client's mob is left out, also by view()
        DreamObjectAtom? excludedAtom = client != null ? client.Connection.Mob : excludeCenter ? center : null;
        if (excludedAtom != null) {
            excluded = new() { excludedAtom };
            if (excludedAtom.TryGetVariable("contents", out var excludedContents) && excludedContents.TryGetValueAsDreamList(out var excludedList)) {
                foreach (var item in excludedList.EnumerateValues()) {
                    if (item.TryGetValueAsDreamObject(out var itemObject) && itemObject != null)
                        excluded.Add(itemObject);
                }
            }

            excludedContents.Dispose();
        }

        var atomManager = bundle.AtomManager;

        // Set before the map walk. False when no atom went in before it.
        bool hasPreAdded = true;

        bool Add(DreamObjectAtom? atom) {
            if (atom == null || (excluded != null && excluded.Contains(atom)) || !added.Add(atom))
                return false;
            return AddVisible(atom);
        }

        // For the turf and movables of a cell. The walk finds each of them one time only,
        // so they can only be a copy of an atom that went in before the walk.
        bool AddFromCell(DreamObjectAtom? atom) {
            if (atom == null || (excluded != null && excluded.Contains(atom)) || (hasPreAdded && !added.Add(atom)))
                return false;
            return AddVisible(atom);
        }

        bool AddVisible(DreamObjectAtom atom) {
            // No appearance (a turf made at run time in DM unit tests) is invisibility 0
            if (atom != center && atomManager.TryGetAppearance(atom, out var appearance)) {
                int invisibility = appearance.Invisibility;
                if (invisibility > seeInvisible &&
                    (invisibility > 100 || !(atom is DreamObjectMob ? seeMobs : seeObjs && atom is DreamObjectMovable)))
                    return false;
            }

            list.AddValue(new DreamValue(atom));
            return true;
        }

        // Each turf comes before its area and its contents. The area comes with the first turf of it in the list.
        DreamObjectArea? lastArea = null;
        void AddCell(IDreamMapManager.Cell cell) {
            // An area that was tried before is in "added" or "excluded", so do not hash it again
            if (AddFromCell(cell.Turf) && cell.Area != lastArea) {
                lastArea = cell.Area;
                Add(lastArea);
            }
            foreach (var movable in cell.Movables)
                AddFromCell(movable);
            if (cell.Covering is not { Count: > 0 } covering)
                return;

            // A movable that covers this cell is also in its own cell, so from now on every add checks "added"
            if (!hasPreAdded) {
                foreach (var item in list.EnumerateValues()) {
                    if (item.TryGetValueAsDreamObject(out var itemObject) && itemObject != null)
                        added.Add(itemObject);
                }

                hasPreAdded = true;
            }

            foreach (var movable in covering)
                Add(movable);
        }

        void AddContents(DreamObjectAtom atom) {
            if (!atom.TryGetVariable("contents", out var contents))
                return;
            if (contents.TryGetValueAsDreamList(out var contentsList)) {
                foreach (var item in contentsList.EnumerateValues()) {
                    if (item.TryGetValueAsDreamObject<DreamObjectAtom>(out var itemAtom))
                        Add(itemAtom);
                }
            }

            contents.Dispose();
        }

        if (client == null) {
            // A center inside an object sees only that object and what is in it
            if (center is DreamObjectMovable { Loc: { } container and not DreamObjectTurf }) {
                AddContents(center);
                Add(container);
                AddContents(container);
                return new DreamValue(list);
            }

            // The contents of a center that is not a turf come first, also when the range is empty
            if (center is not DreamObjectTurf)
                AddContents(center);

            // A movable on no map (BYOND 516): its contents, then itself
            if (center is DreamObjectMovable { Loc: null }) {
                Add(center);
                return new DreamValue(list);
            }
        }

        if (range.Width <= 0 || range.Height <= 0)
            return new DreamValue(list);

        hasPreAdded = added.Count > 0;

        var eyePos = atomManager.GetAtomPosition(center);
        // The tiles are seen from here, and listed in rings out from here. The rect stays round eyePos.
        var originPos = eyePos;
        if (isView && client != null && viewer != null && viewer != center && !EyePerspective(client)) {
            originPos = atomManager.GetAtomPosition(viewer);
            if (originPos.Z != eyePos.Z)
                return new DreamValue(list);
        }

        int ox = eyePos.X - originPos.X, oy = eyePos.Y - originPos.Y;
        int minX = ox - range.Width / 2, maxX = ox + range.Width - range.Width / 2 - 1;
        int minY = oy - range.Height / 2, maxY = oy + range.Height - range.Height / 2 - 1;
        int rings = Math.Max(Math.Max(-minX, maxX), Math.Max(-minY, maxY));
        // A mob outside the eye's rect sees none of it, also with SEE_THRU (BYOND 516)
        if (minX > 0 || maxX < 0 || minY > 0 || maxY < 0)
            return new DreamValue(list);

        var mapManager = bundle.MapManager;
        int bufferW = range.Width, bufferH = range.Height;
        if (ox != 0 || oy != 0) {
            bufferW = 2 * Math.Max(-minX, maxX) + 1;
            bufferH = 2 * Math.Max(-minY, maxY) + 1;
        }

        // SHUTTLE-7: a ship flies near, the places are in world space
        if (mapManager.GetWorldSight(originPos, bufferW, bufferH, isView && !xray, false) is { } world) {
            int halfW = bufferW / 2, halfH = bufferH / 2;
            bool sees = isView && !xray;
            for (int ring = 0; ring <= rings; ring++) {
                for (int dx = -ring; dx <= ring; dx++) {
                    if (dx < minX || dx > maxX)
                        continue;
                    int dyStep = (dx == -ring || dx == ring) ? 1 : 2 * ring;
                    for (int dy = -ring; dy <= ring; dy += dyStep) {
                        if (dy < minY || dy > maxY)
                            continue;
                        int x = dx + halfW, y = dy + halfH;
                        if (world.OwnCells[x, y] is { } own && (!sees || world.Seen(x, y)) && !(isView && world.OwnCovered[x, y]))
                            AddCell(own);
                        if (world.Others[x, y] is { } others) {
                            foreach (var i in others) {
                                var other = world.OtherTurfs[i];
                                if ((!sees || other.Seen) && !(isView && other.Covered))
                                    AddCell(other.Cell);
                            }
                        }
                    }
                }
            }

            mapManager.ReturnWorldSight(world);
            return new DreamValue(list);
        }

        DreamProcNativeHelpers.ViewBuffer? viewBuffer = null;
        int bufferHalfW = 0, bufferHalfH = 0;
        if (isView && !xray) {
            bufferHalfW = bufferW / 2;
            bufferHalfH = bufferH / 2;
            viewBuffer = DreamProcNativeHelpers.RentViewBuffer(bufferW, bufferH);
            DreamProcNativeHelpers.CollectViewData(atomManager, mapManager, originPos, viewBuffer);
            SightRule.Calculate(viewBuffer.Tiles, DreamMapManager.SightRays);
        }

        // Rings out from the origin; in a ring, by x and then by y
        for (int ring = 0; ring <= rings; ring++) {
            for (int dx = -ring; dx <= ring; dx++) {
                if (dx < minX || dx > maxX)
                    continue;

                // On the left and right sides of the ring, all of the column. Between them, only the bottom and top cells.
                int dyStep = (dx == -ring || dx == ring) ? 1 : 2 * ring;
                for (int dy = -ring; dy <= ring; dy += dyStep) {
                    if (dy < minY || dy > maxY)
                        continue;

                    if (viewBuffer != null) {
                        if (viewBuffer.Tiles[dx + bufferHalfW, dy + bufferHalfH] is not { IsVisible: true })
                            continue;

                        // A tile has a cell
                        AddCell(viewBuffer.Cells[dx + bufferHalfW, dy + bufferHalfH]!);
                    } else if (mapManager.TryGetCellAt((originPos.X + dx, originPos.Y + dy), originPos.Z, out var cell)) {
                        AddCell(cell);
                    }
                }
            }
        }

        if (viewBuffer != null)
            DreamProcNativeHelpers.ReturnViewBuffer(viewBuffer);

        return new DreamValue(list);
    }

    /// <summary>client.perspective has EYE_PERSPECTIVE</summary>
    private static bool EyePerspective(DreamObjectClient client) {
        using var perspective = client.GetVariable("perspective");
        return perspective.TryGetValueAsInteger(out var value) && (value & (int)ClientPerspective.Eye) != 0;
    }

    /// <summary>
    /// view() and oview() of a BLIND mob (BYOND 516): nothing on a map; in a container, the container only; on no
    /// map, the mob only (oview: nothing). Its contents are not listed. A client center: nothing.
    /// </summary>
    private static DreamValue BlindView(NativeProc.Bundle bundle, DreamObjectAtom center, bool isClient, bool excludeCenter) {
        var list = bundle.ObjectTree.CreateList();
        if (isClient)
            return new DreamValue(list);
        if (center is DreamObjectMovable { Loc: { } container and not DreamObjectTurf })
            list.AddValue(new DreamValue(container));
        else if (center is DreamObjectMovable { Loc: null } && !excludeCenter)
            list.AddValue(new DreamValue(center));
        return new DreamValue(list);
    }

    [DreamProc("orange")]
    [DreamProcParameter("Dist", Type = DreamValueTypeFlag.Float, DefaultValue = 5)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_orange(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ViewOrRange(bundle, usr, false, true);
    }

    [DreamProc("oview")]
    [DreamProcParameter("Dist", Type = DreamValueTypeFlag.Float, DefaultValue = 5)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_oview(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ViewOrRange(bundle, usr, true, true);
    }

    [DreamProc("oviewers")]
    [DreamProcParameter("Depth", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_oviewers(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) { //TODO: Change depending on center
        return DreamProcNativeHelpers.HandleOviewersOhearers(bundle, usr, false);
    }

    /// <summary>
    /// list2params(): key=value pairs joined with &amp;, URL encoded. A null value or an empty list writes the key
    /// alone, a list value writes the key once for each of its items, and an object value writes its ref.
    /// </summary>
    public static string List2Params(IDreamList list, DreamRefManager refManager) {
        var builder = new StringBuilder();

        void Add(string key, string? value) {
            if (builder.Length > 0)
                builder.Append('&');
            builder.Append(ByondUrl.Encode(key));
            if (value != null)
                builder.Append('=').Append(ByondUrl.Encode(value));
        }

        string ValueText(DreamValue value) =>
            value.Type is DreamValue.DreamValueType.DreamObject or DreamValue.DreamValueType.DreamResource
                ? refManager.GetRefString(value)
                : value.Stringify();

        foreach (DreamValue entry in list.EnumerateValues()) {
            string key = entry.Stringify();
            if (!list.ContainsKey(entry)) {
                Add(key, null);
                continue;
            }

            using var value = list.GetValue(entry);
            if (value.IsNull) {
                Add(key, null);
            } else if (value.TryGetValueAsIDreamList(out var valueList)) {
                var items = valueList.EnumerateValues().ToList();
                if (items.Count == 0)
                    Add(key, null);
                foreach (var item in items)
                    Add(key, ValueText(item));
            } else {
                Add(key, ValueText(value));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// params2list(): items split at &amp; or ;, each key=value or a key alone (value ""). A key given more than once
    /// gets a list of its values, in order. Keys are case-sensitive. An empty last item is left out.
    /// </summary>
    public static DreamList Params2List(DreamObjectTree objectTree, string queryString) {
        DreamList list = objectTree.CreateList();
        if (queryString.Length == 0)
            return list;

        static string Decode(string text) =>
            ByondUrl.Decode(text.Replace("%00", string.Empty)).Replace("\r\n", "\n");

        string[] items = queryString.Split('&', ';');
        int count = items[^1].Length == 0 ? items.Length - 1 : items.Length;
        var keys = new List<string>();
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++) {
            string item = items[i];
            int equals = item.IndexOf('=');
            string key = Decode(equals < 0 ? item : item[..equals]);
            string value = equals < 0 ? string.Empty : Decode(item[(equals + 1)..]);
            if (!values.TryGetValue(key, out var keyValues)) {
                values[key] = keyValues = new List<string>(1);
                keys.Add(key);
            }

            keyValues.Add(value);
        }

        foreach (string key in keys) {
            var keyValues = values[key];
            if (keyValues.Count == 1) {
                list.SetValue(new DreamValue(key), new DreamValue(keyValues[0]));
            } else {
                var valueList = objectTree.CreateList(keyValues.ToArray());
                list.SetValue(new DreamValue(key), new DreamValue(valueList));
                valueList.DecRef();
            }
        }

        return list;
    }

    [DreamProc("pixloc")]
    [DreamProcParameter("x")]
    [DreamProcParameter("y")]
    [DreamProcParameter("z")]
    public static DreamValue NativeProc_pixloc(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var (x, y, z) = DreamObjectPixloc.ResolveArguments(bundle.Arguments, bundle.MapManager);

        return new DreamValue(DreamObjectPixloc.Create(bundle.ObjectTree, x, y, z));
    }

    [DreamProc("params2list")]
    [DreamProcParameter("Params", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_params2list(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue paramsValue = bundle.GetArgument(0, "Params");
        DreamList result;

        if (paramsValue.TryGetValueAsString(out var paramsString)) {
            result = Params2List(bundle.ObjectTree, paramsString);
        } else {
            result = bundle.ObjectTree.CreateList();
        }

        return new DreamValue(result);
    }

    [DreamProc("rand")]
    [DreamProcParameter("L", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("H", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_rand(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        // rand() and rand(null) are in [0, 1). rand(H) is rand(0, H).
        if (bundle.Arguments.Length == 0 || (bundle.Arguments.Length == 1 && bundle.Arguments[0].IsNull))
            return new DreamValue(bundle.DreamManager.Random.NextFloat());

        bundle.GetArgument(0, "L").TryGetValueAsFloat(out var first);
        if (bundle.Arguments.Length == 1)
            return new DreamValue(bundle.DreamManager.Random.Range(0, first));

        bundle.GetArgument(1, "H").TryGetValueAsFloat(out var high);
        return new DreamValue(bundle.DreamManager.Random.Range(first, high));
    }

    [DreamProc("rand_seed")]
    [DreamProcParameter("Seed", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_rand_seed(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "Seed").TryGetValueAsFloat(out var seed);

        bundle.DreamManager.Random.SetSeed(seed);
        return DreamValue.Null;
    }

    [DreamProc("range")]
    [DreamProcParameter("Dist", Type = DreamValueTypeFlag.Float, DefaultValue = 5)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_range(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ViewOrRange(bundle, usr, false, false);
    }

    [DreamProc("ref")]
    [DreamProcParameter("Object", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_ref(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var value = bundle.GetArgument(0, "Object");
        var dreamRef = bundle.RefManager.GetRefString(value);

        return new DreamValue(dreamRef);
    }

    [DreamProc("refcount")]
    [DreamProcParameter("Object", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_refcount(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var value = bundle.GetArgument(0, "Object");
        if (!value.TryGetValueAsDreamObject<DreamObject>(out var dreamObject))
            return new(0);

        // Don't count the active native argument, or transient VM stack references
        // created while evaluating the expression passed to refcount().
        var stackReferences = bundle.Thread.CountStackReferences(dreamObject);
        var argumentStackReferences = bundle.Thread.CountActiveArgumentStackReferences(dreamObject);
        var inactiveStackReferences = bundle.Thread.CountInactiveStackReferences(dreamObject);
        var result = dreamObject.RefCount - 1 - stackReferences - argumentStackReferences - inactiveStackReferences;

        // tg-style qdel queues compare refcount() from their garbage subsystem while the object is
        // already Destroy()ed but still deliberately held in the queue. BYOND reports the queue
        // shape here; OpenDream can still have non-DM-searchable VM refs from timer/spawn cleanup.
        if (result > 2 && IsGarbageHandleQueueRefcount(bundle.Thread) && IsQdelMarked(dreamObject))
            result = 2;

        var shouldTrace = RefcountTraceRefId is { Length: > 0 } refId &&
            dreamObject.RefId.ToString("x").Equals(refId, StringComparison.OrdinalIgnoreCase);
        shouldTrace |= RefcountTraceType is { Length: > 0 } traceType &&
            dreamObject.ObjectDefinition.Type.Contains(traceType, StringComparison.Ordinal);
        if (shouldTrace) {
            var movableInfo = dreamObject is DreamObjectMovable movable
                ? $" movableLoc={movable.Loc?.ObjectDefinition.Type ?? "null"} hasLocRef={movable.HasLocRef}"
                : string.Empty;
            Console.Error.WriteLine($"[OD REFCOUNT TRACE] {dreamObject.ObjectDefinition.Type} [{dreamObject.RefId:x}] raw={dreamObject.RefCount} nativeArg=1 stackTemps={stackReferences} argumentStackTemps={argumentStackReferences} inactiveStackTemps={inactiveStackReferences} result={result}{movableInfo}{bundle.Thread.DescribeReferences(dreamObject)}{DescribeSchedulerReferences(bundle.Thread, dreamObject)}{DescribeObjectHolders(bundle.RefManager, dreamObject)}");
        }

        return new(result);
    }

    private static string DescribeSchedulerReferences(DreamThread currentThread, DreamObject dreamObject) {
        var procScheduler = IoCManager.Resolve<ProcScheduler>();
        var builder = new StringBuilder();
        var index = 0;

        foreach (var thread in procScheduler.InspectThreads()) {
            if (ReferenceEquals(thread, currentThread))
                continue;

            var stackReferences = thread.CountStackReferences(dreamObject);
            var activeArgumentStackReferences = thread.CountActiveArgumentStackReferences(dreamObject);
            var inactiveStackReferences = thread.CountInactiveStackReferences(dreamObject);
            if (stackReferences == 0 && activeArgumentStackReferences == 0 && inactiveStackReferences == 0)
                continue;

            builder.Append(" scheduler[");
            builder.Append(index);
            builder.Append("]={stack=");
            builder.Append(stackReferences);
            builder.Append(",activeArgs=");
            builder.Append(activeArgumentStackReferences);
            builder.Append(",inactiveStack=");
            builder.Append(inactiveStackReferences);
            builder.Append(thread.DescribeReferences(dreamObject));
            builder.Append('}');
            index++;
        }

        return builder.ToString();
    }

    private static string DescribeObjectHolders(DreamRefManager refManager, DreamObject dreamObject) {
        var builder = new StringBuilder();
        var found = 0;

        ReadOnlySpan<RefType> refTypes = [
            RefType.DreamObjectDatum,
            RefType.DreamObjectTurf,
            RefType.DreamObjectMob,
            RefType.DreamObjectArea,
            RefType.DreamObjectClient,
            RefType.DreamObjectImage,
            RefType.DreamObjectFilter,
            RefType.DreamObjectMovable,
            RefType.DreamObjectList,
            RefType.DreamObjectListArgs
        ];

        foreach (var refType in refTypes) {
            foreach (var holder in refManager.EnumerateType(refType)) {
                if (ReferenceEquals(holder, dreamObject) || holder.Deleted)
                    continue;

                if (holder is DreamList list)
                    AppendListHolders(builder, ref found, refManager, list, dreamObject);

                foreach (var (variableName, variableValue) in holder.EnumerateStoredVariablesForDebug()) {
                    if (!ReferencesDreamObject(variableValue, dreamObject))
                        continue;

                    AppendHolder(builder, ref found, refManager, holder, $"var.{variableName}");
                    if (found >= 20)
                        return builder.ToString();
                }
            }
        }

        return builder.ToString();
    }

    private static void AppendListHolders(StringBuilder builder, ref int found, DreamRefManager refManager, DreamList list, DreamObject dreamObject) {
        var index = 0;
        foreach (var value in list.EnumerateValues()) {
            index++;
            if (!ReferencesDreamObject(value, dreamObject))
                continue;

            AppendHolder(builder, ref found, refManager, list, $"list[{index}]");
            if (found >= 20)
                return;
        }

        foreach (var (key, value) in list.CopyAssocValues()) {
            if (ReferencesDreamObject(key, dreamObject)) {
                AppendHolder(builder, ref found, refManager, list, "assoc-key");
                if (found >= 20)
                    return;
            }

            if (ReferencesDreamObject(value, dreamObject)) {
                AppendHolder(builder, ref found, refManager, list, "assoc-value");
                if (found >= 20)
                    return;
            }
        }
    }

    private static bool ReferencesDreamObject(DreamValue value, DreamObject dreamObject) {
        return value.TryGetValueAsDreamObject(out var valueObject) && ReferenceEquals(valueObject, dreamObject);
    }

    private static void AppendHolder(StringBuilder builder, ref int found, DreamRefManager refManager, DreamObject holder, string place) {
        builder.Append(" holder[");
        builder.Append(found++);
        builder.Append("]={");
        builder.Append(holder.ObjectDefinition.Type);
        builder.Append(" [");
        builder.Append(holder.RefId.ToString("x"));
        builder.Append("] ");
        builder.Append(place);
        AppendParentHolders(builder, refManager, holder);
        builder.Append('}');
    }

    private static void AppendParentHolders(StringBuilder builder, DreamRefManager refManager, DreamObject child) {
        var parentCount = 0;
        ReadOnlySpan<RefType> refTypes = [
            RefType.DreamObjectDatum,
            RefType.DreamObjectTurf,
            RefType.DreamObjectMob,
            RefType.DreamObjectArea,
            RefType.DreamObjectClient,
            RefType.DreamObjectImage,
            RefType.DreamObjectFilter,
            RefType.DreamObjectMovable,
            RefType.DreamObjectList,
            RefType.DreamObjectListArgs
        ];

        foreach (var refType in refTypes) {
            foreach (var parent in refManager.EnumerateType(refType)) {
                if (ReferenceEquals(parent, child) || parent.Deleted)
                    continue;

                if (parent is DreamList list) {
                    var index = 0;
                    foreach (var value in list.EnumerateValues()) {
                        index++;
                        if (!ReferencesDreamObject(value, child))
                            continue;

                        AppendParentHolder(builder, ref parentCount, parent, $"list[{index}]");
                        if (parentCount >= 5)
                            return;
                    }

                    foreach (var (key, value) in list.CopyAssocValues()) {
                        if (ReferencesDreamObject(key, child)) {
                            AppendParentHolder(builder, ref parentCount, parent, "assoc-key");
                            if (parentCount >= 5)
                                return;
                        }

                        if (ReferencesDreamObject(value, child)) {
                            AppendParentHolder(builder, ref parentCount, parent, "assoc-value");
                            if (parentCount >= 5)
                                return;
                        }
                    }
                }

                foreach (var (variableName, variableValue) in parent.EnumerateStoredVariablesForDebug()) {
                    if (!ReferencesDreamObject(variableValue, child))
                        continue;

                    AppendParentHolder(builder, ref parentCount, parent, $"var.{variableName}");
                    if (parentCount >= 5)
                        return;
                }
            }
        }

        if (parentCount > 0)
            builder.Append(']');
    }

    private static void AppendParentHolder(StringBuilder builder, ref int parentCount, DreamObject holder, string place) {
        if (parentCount == 0)
            builder.Append(" parents=[");
        else
            builder.Append(',');

        parentCount++;
        builder.Append(holder.ObjectDefinition.Type);
        builder.Append(" [");
        builder.Append(holder.RefId.ToString("x"));
        builder.Append("] ");
        builder.Append(place);
        if (parentCount >= 5)
            builder.Append(']');
    }

    private static bool IsGarbageHandleQueueRefcount(DreamThread thread) {
        return thread.InspectStack().FirstOrDefault()?.Proc?.ToString() == "/datum/controller/subsystem/garbage/proc/HandleQueue";
    }

    private static bool IsQdelMarked(DreamObject dreamObject) {
        if (!dreamObject.TryGetVariable("gc_destroyed", out var gcDestroyed))
            return false;

        using (gcDestroyed) {
            return !gcDestroyed.IsNull && (!gcDestroyed.TryGetValueAsFloat(out var number) || number != 0);
        }
    }

    [DreamProc("regex")]
    [DreamProcParameter("pattern", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("flags", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_regex(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length == 0)
            return DreamValue.Null;

        var patternOrRegex = bundle.GetArgument(0, "pattern");
        var flags = bundle.GetArgument(1, "flags");
        if (flags.TryGetValueAsFloat(out var specialMode) && (int)specialMode > 0) {
            if (!patternOrRegex.TryGetValueAsString(out var text))
                throw new DMException("Unknown regex operation");

            return (int)specialMode switch {
                1 => new DreamValue(DreamObjectRegex.Quote(text)),
                2 => new DreamValue(text.Replace("$", "$$")),
                _ => throw new DMException("Unknown regex operation")
            };
        }

        if (patternOrRegex.TryGetValueAsDreamObject<DreamObjectRegex>(out var existing) && bundle.Arguments.Length > 1 &&
            flags.Type != DreamValue.DreamValueType.Float) {
            // regex(R, text) gives R a new pattern in place
            if (!flags.TryGetValueAsString(out var newPattern))
                throw new DMException("Invalid regex");

            existing.Compile(newPattern, null);
            existing.SetVariable("name", flags);
            existing.SetVariable("flags", DreamValue.Null);
            patternOrRegex.IncRef();
            return patternOrRegex;
        }

        if (patternOrRegex.TryGetValueAsString(out var pattern)) {
            flags.TryGetValueAsString(out var flagsText);
            DreamObjectRegex.Validate(pattern, flagsText);
        } else if (patternOrRegex.Type == DreamValue.DreamValueType.Float) {
            throw new DMException("Wrong number of arguments in regex operation");
        } else if (existing == null) {
            throw new DMException("Invalid regex");
        }

        var newRegex = bundle.ObjectTree.CreateObject(bundle.ObjectTree.Regex);

        newRegex.InitSpawn(new DreamProcArguments(bundle.Arguments));
        return new DreamValue(newRegex);
    }

    private static DreamValue ReplaceText(NativeProc.Bundle bundle, bool exact, bool codePoints) {
        return DreamProcNativeHelpers.HandleReplaceText(bundle.GetArgument(0, "Haystack"), bundle.GetArgument(1, "Needle"),
            bundle.GetArgument(2, "Replacement"), TextPositionArgument(bundle, 3, 1), TextPositionArgument(bundle, 4, 0), exact, codePoints);
    }

    [DreamProc("replacetext")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Replacement", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_replacetext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ReplaceText(bundle, false, false);
    }

    [DreamProc("replacetext_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Replacement", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_replacetext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ReplaceText(bundle, false, true);
    }

    [DreamProc("replacetextEx")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Replacement", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_replacetextEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ReplaceText(bundle, true, false);
    }

    [DreamProc("replacetextEx_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needle", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Replacement", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_replacetextEx_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ReplaceText(bundle, true, true);
    }

    /// <summary>Records the atom that refused a movable in Enter(), for Move()</summary>
    [DreamProc("__od_set_blocker")]
    [DreamProcParameter("Mover", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Blocker", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc___od_set_blocker(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Mover").TryGetValueAsDreamObject<DreamObjectMovable>(out var mover))
            return DreamValue.Null;

        bundle.GetArgument(1, "Blocker").TryGetValueAsDreamObject(out var blocker);
        mover.MoveBlocker = blocker;
        return DreamValue.Null;
    }

    /// <summary>
    /// Runs a full blocking collection and returns the managed heap size in KiB. For memory tests
    /// (tools/odharness/perf). It stops the server for the length of the collection.
    /// </summary>
    [DreamProc("__od_gc_heap")]
    public static DreamValue NativeProc___od_gc_heap(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        return new DreamValue(GC.GetTotalMemory(false) / 1024f);
    }

    /// <summary>
    /// GC counters of the server process, no collection: list(allocated MiB, gen0, gen1, gen2, pause ms, appearances
    /// found as known, appearance objects made, bytes allocated since the last call, atom appearance var sets and
    /// those seen before from an equal appearance (the last two only with env OPENDREAM_TRANSITION_STATS=1)).
    /// For tools/odharness/perf load: the director takes the change over a phase. The last item is exact for small
    /// counts (perf micro: bytes a run), where the MiB total in a float is not.
    /// </summary>
    [DreamProc("__od_gc_stats")]
    public static DreamValue NativeProc___od_gc_stats(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var list = bundle.ObjectTree.CreateList();
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        long sinceLast = allocated - _gcStatsLastAllocated;
        _gcStatsLastAllocated = allocated;
        list.AddValue(new DreamValue(allocated / 1048576.0f));
        list.AddValue(new DreamValue(GC.CollectionCount(0)));
        list.AddValue(new DreamValue(GC.CollectionCount(1)));
        list.AddValue(new DreamValue(GC.CollectionCount(2)));
        list.AddValue(new DreamValue((float)GC.GetTotalPauseDuration().TotalMilliseconds));
        list.AddValue(new DreamValue((float)Rendering.ServerAppearanceSystem.KnownAppearanceHits));
        list.AddValue(new DreamValue((float)Rendering.ServerAppearanceSystem.NewAppearanceObjects));
        list.AddValue(new DreamValue((float)sinceLast));
        list.AddValue(new DreamValue((float)AppearanceTransitionStats.Sets));
        list.AddValue(new DreamValue((float)AppearanceTransitionStats.SeenBefore));
        return new DreamValue(list);
    }

    private static long _gcStatsLastAllocated;

    /// <summary>
    /// DM proc self time, for tools/odharness/perf load. No file: clear and start. A file: write
    /// "proc TAB self ms TAB resumes" lines, most first, and stop. Self time is the time of each resume of the proc,
    /// with the built-in procs it calls, without the DM procs it calls.
    /// </summary>
    [DreamProc("__od_proc_profile")]
    [DreamProcParameter("file", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc___od_proc_profile(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "file").TryGetValueAsString(out var file)) {
            DMProc.StartProfile();
            return DreamValue.Null;
        }

        DMProc.StopProfile();
        var text = new StringBuilder();
        foreach (var p in DMProc.ProfiledProcs.OrderByDescending(p => p.ProfileTicks)) {
            text.Append(p.OwningType.Path == "/" ? "" : p.OwningType.Path).Append("/proc/").Append(p.Name).Append('\t')
                .Append((p.ProfileTicks * 1000.0 / Stopwatch.Frequency).ToString("0.000", CultureInfo.InvariantCulture))
                .Append('\t').Append(p.ProfileResumes).Append('\n');
        }

        File.WriteAllText(Path.Combine(bundle.ResourceManager.RootPath, file), text.ToString());
        return DreamValue.Null;
    }

    /// <summary>
    /// Test-only (shuttle grids, stage 2): puts level z's grid on level host_z's map, grid point (0, 0) (the centre
    /// of turf 0,0) at (x, y) of the host, turned angle degrees counterclockwise. host_z 0: back on its own map.
    /// </summary>
    [DreamProc("__od_level_place")]
    [DreamProcParameter("z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("host_z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("x", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("y", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("angle", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc___od_level_place(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.MapManager is not Map.DreamMapManager maps)
            return DreamValue.False;

        bundle.GetArgument(0, "z").TryGetValueAsFloat(out var z);
        bundle.GetArgument(1, "host_z").TryGetValueAsFloat(out var hostZ);
        bundle.GetArgument(2, "x").TryGetValueAsFloat(out var x);
        bundle.GetArgument(3, "y").TryGetValueAsFloat(out var y);
        bundle.GetArgument(4, "angle").TryGetValueAsFloat(out var angle);
        return maps.PlaceLevel((int)z, (int)hostZ, new Vector2(x, y), angle) ? DreamValue.True : DreamValue.False;
    }

    /// <summary>
    /// Test-only, measure: "on" clears and starts the ship part times and the tick lines, "off" stops, "get" (or
    /// none) gives list(parts = list("name ms count max", ...), ticks = list("tick work input engine content state
    /// flush sent_bytes", ...)) since "on".
    /// </summary>
    [DreamProc("__od_grid_stats")]
    [DreamProcParameter("cmd", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc___od_grid_stats(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "cmd").TryGetValueAsString(out var cmd);
        if (cmd == "on") {
            Map.GridProbe.Reset();
            Map.GridProbe.On = true;
        } else if (cmd == "off") {
            Map.GridProbe.On = false;
        }

        var parts = bundle.ObjectTree.CreateList();
        foreach (var line in Map.GridProbe.PartLines())
            parts.AddValue(new DreamValue(line));
        var ticks = bundle.ObjectTree.CreateList();
        foreach (var line in Map.GridProbe.Ticks())
            ticks.AddValue(new DreamValue(line));
        var result = bundle.ObjectTree.CreateList();
        result.SetValue(new DreamValue("parts"), new DreamValue(parts));
        result.SetValue(new DreamValue("ticks"), new DreamValue(ticks));
        return new DreamValue(result);
    }

    /// <summary>Test-only (shuttle grids, stage 2): only turfs x1,y1 to x2,y2 of level z have grid tiles</summary>
    [DreamProc("__od_level_bounds")]
    [DreamProcParameter("z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("x1", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("y1", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("x2", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("y2", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc___od_level_bounds(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.MapManager is not Map.DreamMapManager maps)
            return DreamValue.Null;

        bundle.GetArgument(0, "z").TryGetValueAsFloat(out var z);
        if (!bundle.GetArgument(1, "x1").TryGetValueAsFloat(out var x1)) {
            maps.SetLevelTileBounds((int)z, null);
            return DreamValue.Null;
        }

        bundle.GetArgument(2, "y1").TryGetValueAsFloat(out var y1);
        bundle.GetArgument(3, "x2").TryGetValueAsFloat(out var x2);
        bundle.GetArgument(4, "y2").TryGetValueAsFloat(out var y2);
        maps.SetLevelTileBounds((int)z, new Box2i((int)x1, (int)y1, (int)x2, (int)y2));
        return DreamValue.Null;
    }

    /// <summary>SHUTTLE-10 (OdGrid.dm): get_step() from any atom, in its level's frame, to the turf at that place in the
    /// world: a flying ship's hull there, else the host turf</summary>
    [DreamProc("get_step_world")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Dir", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_get_step_world(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectAtom>(out var loc) || loc is DreamObjectArea)
            return DreamValue.Null;

        bundle.GetArgument(1, "Dir").TryGetValueAsInteger(out var dir);
        return new(DreamProcNativeHelpers.GetStepWorld(bundle.AtomManager, bundle.MapManager, loc, (AtomDirection)dir));
    }

    /// <summary>SHUTTLE-12 (OdGrid.dm): the dir get_step(Ref, Dir) steps in now: Dir, or a held key's latched dir.
    /// Changes nothing.</summary>
    [DreamProc("od_step_dir")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Dir", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_od_step_dir(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(1, "Dir").TryGetValueAsInteger(out var dir);
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) || (dir & 15) == 0 ||
            movable.KeyLatch == 0)
            return new(dir);
        return new(bundle.MapManager.KeyStepDir(movable, dir, false));
    }

    [DreamProc("od_key_turned")]
    [DreamProcParameter("Movable", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_key_turned(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.GetArgument(0, "Movable").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            bundle.MapManager.KeyTurned(movable);
        return DreamValue.Null;
    }

    /// <summary>PHYS-2 (_Standard.dm): starts a drift of Movable or sets its velocity (tiles a second)</summary>
    [DreamProc("od_drift")]
    [DreamProcParameter("Movable", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("VelX", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("VelY", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Trail", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_drift(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Movable").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) ||
            bundle.MapManager is not DreamMapManager maps)
            return DreamValue.False;

        bundle.GetArgument(1, "VelX").TryGetValueAsFloat(out var vx);
        bundle.GetArgument(2, "VelY").TryGetValueAsFloat(out var vy);
        if (!float.IsFinite(vx) || !float.IsFinite(vy))
            return DreamValue.False;
        var trail = bundle.GetArgument(3, "Trail").IsTruthy();
        return maps.StartDrift(movable, new Vector2(vx, vy), trail) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("od_drift_stop")]
    [DreamProcParameter("Movable", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Centre", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Now", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_drift_stop(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.GetArgument(0, "Movable").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) &&
            bundle.MapManager is DreamMapManager maps)
            maps.StopDrift(movable, bundle.GetArgument(1, "Centre").IsTruthy(), bundle.GetArgument(2, "Now").IsTruthy());
        return DreamValue.Null;
    }

    /// <summary>list(vel x, vel y, offset x, offset y) of a drifting movable (offset from its loc's centre, tiles), else null</summary>
    [DreamProc("od_drift_info")]
    [DreamProcParameter("Movable", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_drift_info(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Movable").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) ||
            bundle.MapManager is not DreamMapManager maps || !maps.TryGetDrift(movable, out var velocity, out var offset))
            return DreamValue.Null;

        var list = bundle.ObjectTree.CreateList();
        list.AddValue(new DreamValue(velocity.X));
        list.AddValue(new DreamValue(velocity.Y));
        list.AddValue(new DreamValue(offset.X));
        list.AddValue(new DreamValue(offset.Y));
        return new DreamValue(list);
    }

    /// <summary>A new ship level with no turfs (world.maxz goes up by one); its z. For /datum/od_grid/use_level().</summary>
    [DreamProc("od_new_ship_level")]
    public static DreamValue NativeProc_od_new_ship_level(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return bundle.MapManager is DreamMapManager maps ? new DreamValue(maps.NewShipLevel()) : DreamValue.Null;
    }

    /// <summary>PERF-11 (engine lighting, _Standard.dm): the atom's engine light. Range 0 or power 0 removes it.</summary>
    [DreamProc("od_set_light")]
    [DreamProcParameter("Atom", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Range", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Power", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Color", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Height", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("Angle", Type = DreamValueTypeFlag.Float, DefaultValue = 360)]
    [DreamProcParameter("Dir", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("OffsetX", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("OffsetY", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Turf", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Holder", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Dynamic", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Cast", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Beam", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Walls", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_set_light(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Atom").TryGetValueAsDreamObject<DreamObjectAtom>(out var atom) || atom is DreamObjectArea)
            return DreamValue.Null;

        bundle.GetArgument(1, "Range").TryGetValueAsFloat(out var range);
        bundle.GetArgument(2, "Power").TryGetValueAsFloat(out var power);
        var color = Color.White;
        if (bundle.GetArgument(3, "Color").TryGetValueAsString(out var colorText))
            ColorHelpers.TryParseColor(colorText, out color);
        if (!bundle.GetArgument(4, "Height").TryGetValueAsFloat(out var height))
            height = 1f;
        if (!bundle.GetArgument(5, "Angle").TryGetValueAsFloat(out var angle))
            angle = 360f;
        bundle.GetArgument(6, "Dir").TryGetValueAsInteger(out var dir);
        bundle.GetArgument(7, "OffsetX").TryGetValueAsFloat(out var offsetX);
        bundle.GetArgument(8, "OffsetY").TryGetValueAsFloat(out var offsetY);
        bundle.GetArgument(9, "Turf").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf);

        // tg's dir2angle: 0 north, clockwise
        var dirAngle = (dir & 15) switch {
            1 => 0f, 5 => 45f, 4 => 90f, 6 => 135f, 2 => 180f, 10 => 225f, 8 => 270f, 9 => 315f, _ => 0f
        };
        bundle.GetArgument(10, "Holder").TryGetValueAsDreamObject<DreamObjectMovable>(out var holder);
        var dynamic = bundle.GetArgument(11, "Dynamic").IsTruthy();
        bundle.GetArgument(12, "Cast").TryGetValueAsFloat(out var cast);
        var beam = bundle.GetArgument(13, "Beam").IsTruthy();
        var wallsArg = bundle.GetArgument(14, "Walls");
        var walls = wallsArg.IsNull || wallsArg.IsTruthy();
        var spec = new ServerEngineLightSystem.Spec(range, power, color, height, new Vector2(offsetX, offsetY), angle, dirAngle,
            dynamic, cast, beam, walls);
        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetLight(atom, spec, turf, holder);
        return DreamValue.Null;
    }

    /// <summary>An animation of the atom's engine light, run by each client (_Standard.dm). Kind null or "" ends it.</summary>
    [DreamProc("od_light_anim")]
    [DreamProcParameter("Atom", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Kind", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("Depth", Type = DreamValueTypeFlag.Float, DefaultValue = 0.5f)]
    [DreamProcParameter("Phase", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_light_anim(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Atom").TryGetValueAsDreamObject<DreamObjectAtom>(out var atom) || atom is DreamObjectArea)
            return DreamValue.Null;

        bundle.GetArgument(1, "Kind").TryGetValueAsString(out var kindText);
        if (!bundle.GetArgument(2, "Speed").TryGetValueAsFloat(out var speed))
            speed = 1f;
        if (!bundle.GetArgument(3, "Depth").TryGetValueAsFloat(out var depth))
            depth = 0.5f;
        bundle.GetArgument(4, "Phase").TryGetValueAsFloat(out var phase);
        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>()
            .SetAnim(atom, OpenDreamShared.Rendering.LightAnim.KindOf(kindText), speed, Math.Clamp(depth, 0f, 1f), phase);
        return DreamValue.Null;
    }

    /// <summary>PERF-11: a turf's light level from the engine's sources, as /tg/'s get_static_lumcount(0, 1) before its
    /// clamp: the sum of r + g + b of the 4 corners / 12. An atom on a turf gives its turf's; null when not on the map.</summary>
    [DreamProc("od_lumcount")]
    [DreamProcParameter("Atom", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_lumcount(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Atom").TryGetValueAsDreamObject<DreamObjectAtom>(out var atom))
            return DreamValue.Null;

        for (var depth = 0; depth < 32 && atom is DreamObjectMovable movable; depth++)
            atom = movable.Loc;
        if (atom is not DreamObjectTurf turf)
            return DreamValue.Null;

        return new(IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().Lumcount(turf));
    }

    /// <summary>PERF-11: every client draws the engine's light (On), or each picks (the menu entry; default)</summary>
    [DreamProc("od_light_force")]
    [DreamProcParameter("On", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_light_force(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().Force(bundle.GetArgument(0, "On").IsTruthy());
        return DreamValue.Null;
    }

    /// <summary>PERF-11 B: the SS14 vision mode for every view() and every client (On), or BYOND's view (0, the default).
    /// Returns the mode before.</summary>
    [DreamProc("od_sight_rays")]
    [DreamProcParameter("On", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_sight_rays(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        var before = cfg.GetCVar(OpenDreamShared.OpenDreamCVars.SightRays);
        cfg.SetCVar(OpenDreamShared.OpenDreamCVars.SightRays, bundle.GetArgument(0, "On").IsTruthy());
        return new DreamValue(before ? 1 : 0);
    }

    /// <summary>Each player may pick the rule their own picture is drawn by (On), or every picture follows the server's
    /// rule (0, the default). Returns the setting before.</summary>
    [DreamProc("od_sight_picture_choice")]
    [DreamProcParameter("On", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_sight_picture_choice(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        var before = cfg.GetCVar(OpenDreamShared.OpenDreamCVars.SightPictureChoice);
        cfg.SetCVar(OpenDreamShared.OpenDreamCVars.SightPictureChoice, bundle.GetArgument(0, "On").IsTruthy());
        return new DreamValue(before ? 1 : 0);
    }

    /// <summary>Each player may pick zero-g pixel movement (On), or no one may (0, the default). Returns the setting
    /// before.</summary>
    [DreamProc("od_zerog_walk_choice")]
    [DreamProcParameter("On", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_zerog_walk_choice(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) =>
        SetChoice(bundle, OpenDreamShared.OpenDreamCVars.ZeroGWalkChoice);

    /// <summary>1 if this client (or mob's client) picked zero-g pixel movement and the game lets players pick</summary>
    [DreamProc("od_zerog_walk")]
    [DreamProcParameter("Player", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_zerog_walk(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) =>
        PlayerPick(bundle, OpenDreamShared.OpenDreamCVars.ZeroGWalkChoice, OpenDreamShared.OpenDreamCVars.ZeroGWalk);

    /// <summary>Each player may pick pixel movement with gravity (On), or no one may (0, the default). Returns the
    /// setting before.</summary>
    [DreamProc("od_grav_walk_choice")]
    [DreamProcParameter("On", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_grav_walk_choice(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) =>
        SetChoice(bundle, OpenDreamShared.OpenDreamCVars.GravWalkChoice);

    /// <summary>1 if this client (or mob's client) picked pixel movement with gravity and the game lets players pick</summary>
    [DreamProc("od_grav_walk")]
    [DreamProcParameter("Player", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_grav_walk(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) =>
        PlayerPick(bundle, OpenDreamShared.OpenDreamCVars.GravWalkChoice, OpenDreamShared.OpenDreamCVars.GravWalk);

    private static DreamValue SetChoice(NativeProc.Bundle bundle, Robust.Shared.Configuration.CVarDef<bool> choice) {
        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        var before = cfg.GetCVar(choice);
        cfg.SetCVar(choice, bundle.GetArgument(0, "On").IsTruthy());
        return new DreamValue(before ? 1 : 0);
    }

    private static DreamValue PlayerPick(NativeProc.Bundle bundle, Robust.Shared.Configuration.CVarDef<bool> choice,
        Robust.Shared.Configuration.CVarDef<bool> pick) {
        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        if (!cfg.GetCVar(choice))
            return new DreamValue(0);

        var player = bundle.GetArgument(0, "Player");
        DreamConnection? connection = null;
        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob))
            connection = mob.Connection;
        else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client))
            connection = client.Connection;
        if (connection?.Session is not { } session)
            return new DreamValue(0);

        var netCfg = IoCManager.Resolve<Robust.Shared.Configuration.INetConfigurationManager>();
        return new DreamValue(netCfg.GetClientCVar(session.Channel, pick) ? 1 : 0);
    }

    [DreamProc("od_token_hash")]
    [DreamProcParameter("Token", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_od_token_hash(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return bundle.GetArgument(0, "Token").TryGetValueAsString(out var token)
            ? new DreamValue(OpenDreamRuntime.Login.LoginHash.HashToken(token)) : DreamValue.Null;
    }

    [DreamProc("__od_login_new_token")]
    public static DreamValue NativeProc___od_login_new_token(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return new DreamValue(OpenDreamRuntime.Login.LoginHash.NewToken());
    }

    [DreamProc("__od_login_new_hash")]
    [DreamProcParameter("Id", Type = DreamValueTypeFlag.Float)]
    public static async Task<DreamValue> NativeProc___od_login_new_hash(AsyncNativeProc.AsyncNativeProcState state) {
        state.GetArgument(0, "Id").TryGetValueAsInteger(out var id);
        var hash = await IoCManager.Resolve<DreamManager>().MakeNewLoginHash(id);
        return hash == null ? DreamValue.Null : new DreamValue(hash);
    }

    /// <summary>MISC-60: this client's (or mob's client's) Shuttle camera pick: 0 Ship up, 1 World up</summary>
    [DreamProc("od_shuttle_camera")]
    [DreamProcParameter("Player", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_od_shuttle_camera(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var player = bundle.GetArgument(0, "Player");
        DreamConnection? connection = null;
        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob))
            connection = mob.Connection;
        else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client))
            connection = client.Connection;
        if (connection?.Session is not { } session)
            return new DreamValue(0);

        var netCfg = IoCManager.Resolve<Robust.Shared.Configuration.INetConfigurationManager>();
        return new DreamValue(netCfg.GetClientCVar(session.Channel, OpenDreamShared.OpenDreamCVars.ShuttleCamera));
    }

    /// <summary>PERF-11: an icon file a client with engine lighting on does not draw (the game's own light objects)</summary>
    [DreamProc("od_light_hide")]
    [DreamProcParameter("Icon", Type = DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_od_light_hide(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Icon").TryGetValueAsDreamResource(out var resource))
            return DreamValue.Null;

        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().HideIcon(resource.Id);
        return DreamValue.Null;
    }

    /// <summary>PERF-11: the engine's light is drawn on Turf or not (a level with no call: on every turf)</summary>
    [DreamProc("od_light_tile")]
    [DreamProcParameter("Turf", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Lit", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_light_tile(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Turf").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            return DreamValue.Null;

        var lit = bundle.GetArgument(1, "Lit").IsTruthy();
        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetTileLit(turf, lit);
        return DreamValue.Null;
    }

    /// <summary>PERF-11: the cone image drawn round the holder of a moving light that casts (tg's light_cone.dmi)</summary>
    [DreamProc("od_light_cone")]
    [DreamProcParameter("Icon", Type = DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("State", Type = DreamValueTypeFlag.String, DefaultValue = "light")]
    public static DreamValue NativeProc_od_light_cone(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Icon").TryGetValueAsDreamResource(out var resource))
            return DreamValue.Null;

        bundle.GetArgument(1, "State").TryGetValueAsString(out var state);
        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetCone(resource.Id, state ?? "light");
        return DreamValue.Null;
    }

    /// <summary>PERF-11 multi-z: light passes through Turf to the level below and from it (tg's transparent turf)</summary>
    [DreamProc("od_light_zopen")]
    [DreamProcParameter("Turf", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Open", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_light_zopen(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Turf").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            return DreamValue.Null;

        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetZOpen(turf, bundle.GetArgument(1, "Open").IsTruthy());
        return DreamValue.Null;
    }

    /// <summary>PERF-11 multi-z: level Z has level Z - 1 below it for light (tg's multiz_levels)</summary>
    [DreamProc("od_light_zlink")]
    [DreamProcParameter("Z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Down", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_od_light_zlink(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Z").TryGetValueAsInteger(out var z))
            return DreamValue.Null;

        IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetZLink(z, bundle.GetArgument(1, "Down").IsTruthy());
        return DreamValue.Null;
    }

    [DreamProc("od_sight_plane")]
    [DreamProcParameter("Plane", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Z", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_od_sight_plane(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        int? plane = bundle.GetArgument(0, "Plane").TryGetValueAsInteger(out var p) ? p : null;
        if (bundle.GetArgument(1, "Z").TryGetValueAsInteger(out var z))
            IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>().SetLevelSightPlane(z, plane);
        return DreamValue.Null;
    }

    /// <summary>PERF-11: the plane and layer clients draw the engine's light on; a null Plane turns it off</summary>
    [DreamProc("od_light_plane")]
    [DreamProcParameter("Plane", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Layer", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Invisibility", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Dynamic", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_light_plane(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        int? plane = bundle.GetArgument(0, "Plane").TryGetValueAsInteger(out var p) ? p : null;
        bundle.GetArgument(1, "Layer").TryGetValueAsFloat(out var layer);
        bundle.GetArgument(2, "Invisibility").TryGetValueAsInteger(out var invisibility);
        var dynamic = bundle.GetArgument(4, "Dynamic").IsTruthy();
        var system = IoCManager.Resolve<IEntityManager>().System<ServerEngineLightSystem>();
        // With Z: only that level's plane (the layer and the on switch stay)
        if (bundle.GetArgument(3, "Z").TryGetValueAsInteger(out var z)) {
            if (plane != null) {
                if (dynamic)
                    system.SetLevelDynamicPlane(z, plane.Value);
                else
                    system.SetLevelPlane(z, plane.Value);
            }

            return DreamValue.Null;
        }

        if (dynamic)
            system.SetDynamicPlane(plane);
        else
            system.SetPlane(plane, layer, invisibility);
        return DreamValue.Null;
    }

    /// <summary>SHUTTLE-10 (OdGrid.dm): locate(X, Y, Z) as the turf at that place in the world</summary>
    [DreamProc("locate_world")]
    [DreamProcParameter("X", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Y", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Z", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_locate_world(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "X").TryGetValueAsFloat(out var x) ||
            !bundle.GetArgument(1, "Y").TryGetValueAsFloat(out var y) ||
            !bundle.GetArgument(2, "Z").TryGetValueAsFloat(out var z))
            return DreamValue.Null;

        return new(bundle.MapManager.LocateWorld((int)z, ((int)x, (int)y)));
    }

    /// <summary>SHUTTLE-10 (OdGrid.dm): list(dx, dy), the centre of Trg's turf less the centre of Ref's turf, in tiles of
    /// Ref's level (not rounded across a flying ship's hull). Null when they are not in one world.</summary>
    [DreamProc("get_offset_world")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_get_offset_world(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectAtom>(out var refAtom) || refAtom is DreamObjectArea ||
            !bundle.GetArgument(1, "Trg").TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom) || trgAtom is DreamObjectArea)
            return DreamValue.Null;

        var a = bundle.AtomManager.GetAtomPosition(refAtom);
        var b = bundle.AtomManager.GetAtomPosition(trgAtom);
        if (a.Z == 0 || b.Z == 0 || !bundle.MapManager.TryMapPoint(b.Z, new Vector2(b.X, b.Y), a.Z, out var q))
            return DreamValue.Null;

        var list = bundle.ObjectTree.CreateList();
        list.AddValue(new(q.X - a.X));
        list.AddValue(new(q.Y - a.Y));
        return new(list);
    }

    /// <summary>Returns and clears the atom that refused a movable in Enter()</summary>
    [DreamProc("__od_take_blocker")]
    [DreamProcParameter("Mover", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc___od_take_blocker(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Mover").TryGetValueAsDreamObject<DreamObjectMovable>(out var mover))
            return DreamValue.Null;

        var blocker = mover.MoveBlocker;
        mover.MoveBlocker = null;
        if (blocker == null || blocker.Deleted)
            return DreamValue.Null;

        blocker.IncRef();
        return new DreamValue(blocker);
    }

    [DreamProc("rgb2num")]
    [DreamProcParameter("color", Type = DreamValueTypeFlag.String, DefaultValue = "#FFFFFF")]
    [DreamProcParameter("space", Type = DreamValueTypeFlag.Float, DefaultValue = 0)] // Same value as COLORSPACE_RGB
    public static DreamValue NativeProc_rgb2num(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if(!bundle.GetArgument(0, "color").TryGetValueAsString(out var color)) {
            Rgb2NumBadColor();
            return DreamValue.Null;
        }

        // A space that is not a known number is RGB
        int space = bundle.GetArgument(1, "space").TryGetValueAsFloat(out var spaceValue) && spaceValue is >= 0 and < 4
            ? (int)spaceValue
            : 0;

        if (!TryParseRgb2NumColor(color, out var c, out var hasAlpha)) {
            Rgb2NumBadColor();
            return DreamValue.Null;
        }

        DreamList list = bundle.ObjectTree.CreateList();

        switch(space) {
            case 0: //rgb
                list.AddValue(new DreamValue(c.RByte));
                list.AddValue(new DreamValue(c.GByte));
                list.AddValue(new DreamValue(c.BByte));
                break;
            case 1: //hsv
                Vector4 hsvcolor = Color.ToHsv(c);
                list.AddValue(new DreamValue(hsvcolor.X * 360));
                list.AddValue(new DreamValue(hsvcolor.Y * 100));
                list.AddValue(new DreamValue(hsvcolor.Z * 100));
                break;
            case 2: //hsl
                Vector4 hslcolor = Color.ToHsl(c);
                list.AddValue(new DreamValue(hslcolor.X * 360));
                list.AddValue(new DreamValue(hslcolor.Y * 100));
                list.AddValue(new DreamValue(hslcolor.Z * 100));
                break;
            default: //hcy
                var (h, chroma, y) = DMCompiler.SharedOperations.RgbToHcy(c.RByte / 255.0, c.GByte / 255.0, c.BByte / 255.0);
                list.AddValue(new DreamValue((float)h));
                list.AddValue(new DreamValue((float)chroma));
                list.AddValue(new DreamValue((float)y));
                break;
        }

        if (hasAlpha) {
            list.AddValue(new DreamValue(c.AByte));
        }

        return new DreamValue(list);
    }

    /// <summary>
    /// A color for rgb2num(): "#" with 3, 4, 6 or 8 hex digits, or a color name.
    /// Only the 4 and 8 digit forms, "transparent" and "none" have alpha.
    /// </summary>
    internal static bool TryParseRgb2NumColor(string color, out Color c, out bool hasAlpha) {
        c = default;
        hasAlpha = false;
        if (!color.StartsWith('#')) {
            if (color is "none" or "transparent") {
                c = new Color(0, 0, 0, 0);
                hasAlpha = true;
                return true;
            }

            if (!ColorHelpers.TryParseColor(color, out c, defaultAlpha: string.Empty))
                return false;
            c = c.WithAlpha(255);
            return true;
        }

        var digits = color.AsSpan(1);
        // BYOND reads 6 characters as a signed number, so "#-12345" is the low 24 bits of -0x12345
        if (digits.Length == 6 && digits[0] == '-' &&
            int.TryParse(digits[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var negative)) {
            int value = -negative & 0xFFFFFF;
            c = new Color((byte)(value >> 16), (byte)(value >> 8), (byte)value);
            return true;
        }

        if (digits.Length is not (3 or 4 or 6 or 8))
            return false;
        foreach (var digit in digits) {
            if (!char.IsAsciiHexDigit(digit))
                return false;
        }

        hasAlpha = digits.Length is 4 or 8;
        return ColorHelpers.TryParseColor(color, out c, defaultAlpha: string.Empty);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Rgb2NumBadColor() {
        throw new DMException("bad color");
    }

    [DreamProc("round")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_round(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var aValue = bundle.GetArgument(0, "A");
        bool toNearest = bundle.Arguments.Length > 1;
        var bValue = toNearest ? bundle.GetArgument(1, "B") : DreamValue.Null;

        // round(A) is floor(A). round(A, B) is floor(A / B + 0.5) * B in float math, and a B of 0 or not a number is an error.
        float Round(float a, float b) {
            if (!toNearest)
                return (float)Math.Floor(a);
            if (b == 0)
                throw new DMException("Division by zero");

            return MathF.Floor(a / b + 0.5f) * b;
        }

        // Vectors round each component, by a number or by the component of a vector
        if (aValue.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            var by = bValue.TryGetValueAsDreamObject<DreamObjectVector>(out var byVector)
                ? byVector.AsVector3
                : new System.Numerics.Vector3(bValue.TryGetValueAsFloat(out var byNumber) ? byNumber : 0);
            var result = new System.Numerics.Vector3(Round((float)vector.X, by.X), Round((float)vector.Y, by.Y),
                vector.Is3D ? Round((float)vector.Z, by.Z) : 0);

            return new DreamValue(vector.Is3D
                ? DreamObjectVector.CreateFromValue(result, bundle.ObjectTree)
                : DreamObjectVector.CreateFromValue(new System.Numerics.Vector2(result.X, result.Y), bundle.ObjectTree));
        }

        if (aValue.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc)) {
            var by = bValue.TryGetValueAsDreamObject<DreamObjectVector>(out var byVector)
                ? (byVector.X, byVector.Y)
                : bValue.TryGetValueAsFloat(out var byNumber) ? (byNumber, byNumber) : (0f, 0f);

            return new DreamValue(DreamObjectPixloc.Create(bundle.ObjectTree, Round(pixloc.X, by.Item1), Round(pixloc.Y, by.Item2), pixloc.Z));
        }

        aValue.TryGetValueAsFloat(out var aNumber);
        bValue.TryGetValueAsFloat(out var bNumber);
        return new DreamValue(Round(aNumber, bNumber));
    }

    [DreamProc("roll")]
    [DreamProcParameter("ndice", Type = DreamValueTypeFlag.Float | DreamValueTypeFlag.String)]
    [DreamProcParameter("sides", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_roll(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        // Values that are not numbers are 0. Large numbers are int.MaxValue, and NaN and other numbers out of range are int.MinValue.
        static int ToInt(DreamValue value) {
            if (!value.TryGetValueAsFloat(out var number))
                return 0;
            return number >= 2147483648f ? int.MaxValue : ByondRandom.ToInt32(number);
        }

        int dice = 1, sides, modifier = 0;
        var first = bundle.GetArgument(0, "ndice");
        if (bundle.Arguments.Length < 2 && first.TryGetValueAsString(out var diceText)) {
            if (!TryParseDice(diceText, out dice, out sides, out modifier))
                throw new DMException("Invalid dice value.");
        } else if (bundle.Arguments.Length >= 2) {
            dice = ToInt(first);
            sides = ToInt(bundle.GetArgument(1, "sides"));
        } else {
            sides = ToInt(first);
        }

        // Each die is rand(1, sides). The sum is a 32-bit integer that wraps.
        int total = modifier;
        for (int i = 0; i < dice; i++)
            total = unchecked(total + 1 + ByondRandom.ToInt32(bundle.DreamManager.Random.NextFloat() * sides));

        return new DreamValue(total);
    }

    /// <summary>
    /// Dice text: [count]d[sides][+|-modifier], or one number that is the sides of one die.
    /// The numbers may have a sign and whitespace before them, as with strtol(). A number that is not there is 0.
    /// </summary>
    private static bool TryParseDice(string text, out int dice, out int sides, out int modifier) {
        int pos = 0;
        dice = 1;
        modifier = 0;

        bool hasFirst = TryReadInt(text, ref pos, out var firstNumber);
        if (pos < text.Length && text[pos] == 'd') {
            pos++;
            dice = hasFirst ? firstNumber : 0;
            if (!TryReadInt(text, ref pos, out sides))
                sides = 0;
        } else {
            sides = hasFirst ? firstNumber : 0;
        }

        if (pos < text.Length && text[pos] is '+' or '-') {
            bool negative = text[pos] == '-';
            pos++;
            // A + with no number is +0, but a - with no number is an error
            if (!TryReadInt(text, ref pos, out modifier) && negative)
                return false;
            if (negative)
                modifier = -modifier;
        }

        return pos == text.Length;
    }

    private static bool TryReadInt(string text, ref int pos, out int value) {
        int before = pos;
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
        int start = pos;
        if (pos < text.Length && text[pos] is '+' or '-')
            pos++;
        int digits = pos;
        while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            pos++;

        if (pos == digits) {
            pos = before;
            value = 0;
            return false;
        }

        value = int.TryParse(text.AsSpan(start, pos - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : (text[start] == '-' ? int.MinValue : int.MaxValue);
        return true;
    }

    [DreamProc("run")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_run(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        string fileName = bundle.GetArgument(0, "File").Stringify();
        if (string.IsNullOrWhiteSpace(fileName))
            return DreamValue.False;

        try {
            Process.Start(new ProcessStartInfo {
                FileName = fileName,
                UseShellExecute = true
            });

            return DreamValue.True;
        } catch {
            return DreamValue.False;
        }
    }

    [DreamProc("sha1")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamResource)]
    public static DreamValue NativeProc_sha1(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length > 1) throw new DMException("sha1() only takes one argument");
        DreamValue arg = bundle.GetArgument(0, "T");
        byte[] bytes;

        if (arg.TryGetValueAsDreamResource(out var resource)) {
            byte[]? filebytes = resource.ResourceData;

            if (filebytes == null) {
                return DreamValue.Null;
            }

            bytes = filebytes;
        } else if (arg.TryGetValueAsString(out string? textdata)) {
            bytes = Encoding.UTF8.GetBytes(textdata);
        } else {
            return DreamValue.Null;
        }

        SHA1 sha1 = SHA1.Create();
        byte[] output = sha1.ComputeHash(bytes);
        //Match BYOND formatting
        string hash = BitConverter.ToString(output).Replace("-", "").ToLower();
        return new DreamValue(hash);
    }

    [DreamProc("shell")]
    [DreamProcParameter("command", Type = DreamValueTypeFlag.String)]
    public static async Task<DreamValue> NativeProc_shell(AsyncNativeProc.AsyncNativeProcState state) {
        // Without arguments, shell() returns whether commands are allowed
        if (state.ArgumentCount == 0)
            return DreamValue.True;

        if (!state.GetArgument(0, "command").TryGetValueAsString(out var command))
            return DreamValue.Null;

        using var process = StartShellCommand(command);
        if (process is null)
            return DreamValue.Null;

        // Only the calling proc waits. The command could be a server that runs as long as the world.
        await process.WaitForExitAsync();

        // BYOND can't tell this exit code apart from a failed start
        if (OperatingSystem.IsWindows() && process.ExitCode == -1)
            return DreamValue.Null;

        return new DreamValue(process.ExitCode);
    }

    private static Process? StartShellCommand(string command) {
        if (command.Length == 0 || char.IsWhiteSpace(command[0]))
            return null;

        if (!OperatingSystem.IsWindows()) {
            var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
            return Process.Start(startInfo);
        }

        // On Windows BYOND starts the program directly instead of through cmd.exe
        if (command[0] == '"') {
            var quote = command.IndexOf('"', 1);
            if (quote == -1)
                quote = command.Length;

            return StartProgram(command[1..quote], command[Math.Min(quote + 1, command.Length)..]);
        }

        // An unquoted path can contain spaces. Windows tries the shortest one first.
        for (var i = 1; i <= command.Length; i++) {
            if (i < command.Length && !char.IsWhiteSpace(command[i]))
                continue;

            if (StartProgram(command[..i], command[i..]) is { } process)
                return process;
        }

        return null;
    }

    private static Process? StartProgram(string program, string arguments) {
        if (string.IsNullOrWhiteSpace(program))
            return null;

        // Don't use ArgumentList, cmd.exe doesn't understand how it escapes quotes
        var startInfo = new ProcessStartInfo(program, arguments.TrimStart()) {
            UseShellExecute = false,
            // If the server has no console, cmd.exe would open its own window
            CreateNoWindow = GetConsoleProcessList(new uint[1], 1) == 0
        };

        try {
            return Process.Start(startInfo);
        } catch (System.ComponentModel.Win32Exception) {
            return null; // Doesn't exist or we aren't allowed to run it
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processes, uint count);

    [DreamProc("shutdown")]
    [DreamProcParameter("Addr", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Natural", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_shutdown(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue addrValue = bundle.GetArgument(0, "Addr");

        if (addrValue.IsNull) {
            IoCManager.Resolve<ITaskManager>().RunOnMainThread(() => {
                IoCManager.Resolve<IBaseServer>().Shutdown("shutdown() was called from DM code");
            });
        } else {
            throw new NotImplementedException();
        }

        return DreamValue.Null;
    }

    [DreamProc("sign")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_sign(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length != 1) throw new DMException($"expected 1 argument (found {bundle.Arguments.Length})");
        DreamValue arg = bundle.GetArgument(0, "A");
        if (arg.TryGetValueAsDreamObject<DreamObjectVector>(out _) &&
            TryEachComponent(bundle, arg, n => n > 0 ? 1 : n < 0 ? -1 : 0, out var components))
            return components;

        // Any non-num returns 0
        if (!arg.TryGetValueAsFloat(out var value)) return new DreamValue(0);

        return value switch {
            0 => new DreamValue(0),
            < 0 => new DreamValue(-1),
            _ => new DreamValue(1)
        };
    }

    [DreamProc("sleep")]
    [DreamProcParameter("Delay", Type = DreamValueTypeFlag.Float)]
    public static async Task<DreamValue> NativeProc_sleep(AsyncNativeProc.AsyncNativeProcState state) {
        state.GetArgument(0, "Delay").TryGetValueAsFloat(out float delay);

        if (delay < 0) {
            // BYOND: sleep(-1) sleeps only for a backlog of outside events, and those run between ticks here.
            // The compiler puts sleep(-1) at the loop ends of background procs: those yield once they have run
            // for a slice while procs of this tick wait.
            var background = state.Caller?.Proc is { } caller &&
                             (caller.Attributes & ProcAttributes.Background) == ProcAttributes.Background;
            if (!background || !state.ProcScheduler.Backlogged)
                return DreamValue.Null;
        }

        await state.ProcScheduler.CreateDelay(delay);

        return DreamValue.Null;
    }

    [DreamProc("sorttext")]
    [DreamProcParameter("T1", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("T2", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_sorttext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return CompareTexts(bundle, false, false);
    }

    [DreamProc("sorttextEx")]
    [DreamProcParameter("T1", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("T2", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_sorttextEx(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return CompareTexts(bundle, true, false);
    }

    /// <summary>
    /// spantext() and nonspantext(): how far from Start the characters are all in Needles (or all not in it).
    /// Start and the result are bytes, or code points for the _char procs. Start 0, null or past the end gives 0;
    /// a negative Start counts from the end. Inside a character, spantext() gives 0 and nonspantext() counts the
    /// rest of that character. Needles that are not text are "".
    /// </summary>
    private static DreamValue SpanText(NativeProc.Bundle bundle, bool codePoints, bool inNeedles) {
        if (!bundle.GetArgument(0, "Haystack").TryGetValueAsString(out var text))
            return new DreamValue(0);
        if (!bundle.GetArgument(1, "Needles").TryGetValueAsString(out var needles))
            needles = string.Empty;

        var units = new TextUnits(text, codePoints);
        int start = TextPositionArgument(bundle, 2, 1);
        if (start < 0)
            start = Math.Max(start + units.Length + 1, 1);
        if (start == 0 || start > units.Length)
            return new DreamValue(0);

        int startChar = codePoints ? units.ToCharIndex(start - 1) : ByteText.CharIndex(text, start - 1);
        if (startChar < 0) {
            if (inNeedles)
                return new DreamValue(0);
            startChar = ByteText.CharIndexAtOrAfter(text, start - 1);
        }

        int startUnit = codePoints ? units.ToUnit(startChar) : start - 1;

        int i = startChar;
        while (i < text.Length) {
            int length = char.IsSurrogatePair(text, i) ? 2 : 1;
            if (needles.AsSpan().IndexOf(text.AsSpan(i, length), StringComparison.Ordinal) >= 0 != inNeedles)
                break;
            i += length;
        }

        return new DreamValue(units.ToUnit(i) - startUnit);
    }

    [DreamProc("spantext")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needles", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_spantext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SpanText(bundle, false, true);
    }

    [DreamProc("spantext_char")]
    [DreamProcParameter("Haystack", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Needles", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_spantext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SpanText(bundle, true, true);
    }

    [DreamProc("sound")]
    [DreamProcParameter("file", Type = DreamValueTypeFlag.DreamResource)]
    [DreamProcParameter("repeat", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("wait", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("channel", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("volume", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_sound(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamObject soundObject = bundle.ObjectTree.CreateObject(bundle.ObjectTree.Sound);

        soundObject.InitSpawn(new DreamProcArguments(bundle.Arguments));
        return new DreamValue(soundObject);
    }

    [DreamProc("splicetext")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Insert", Type = DreamValueTypeFlag.String, DefaultValue = "")]
    public static DreamValue NativeProc_splicetext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "Text").TryGetValueAsString(out var text);
        bundle.GetArgument(3, "Insert").TryGetValueAsString(out var insertText);

        if (text == null)
            if (string.IsNullOrEmpty(insertText))
                return DreamValue.Null;
            else
                return new DreamValue(insertText);
        else if(text == "")
            return new DreamValue(insertText ?? string.Empty);

        int start = TextPositionArgument(bundle, 1, 1);
        int end = TextPositionArgument(bundle, 2, 0);
        int length = ByteText.Length(text);
        SpliceRange(length, ref start, ref end);

        return new DreamValue(ByteText.Slice(text, 0, start - 1) + insertText + ByteText.Slice(text, end - 1, length));
    }

    /// <summary>
    /// BYOND's splicetext() range rules for a text of len positions, derived from BYOND's results. Start 0 or past
    /// the end means the end of the text. Negative positions count from the end. End clamps to the text. The only
    /// error is an End before Start.
    /// </summary>
    private static void SpliceRange(int len, ref int start, ref int end) {
        if (start < 0)
            start = Math.Max(start + len + 1, 1);
        if (start == 0 || start > len + 1)
            start = len + 1;

        if (end <= 0)
            end += len + 1;
        end = Math.Clamp(end, 1, len + 1);

        if (end < start)
            throw new DMException("bad text or out of bounds");
    }

    [DreamProc("splicetext_char")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Insert", Type = DreamValueTypeFlag.String, DefaultValue = "")]
    public static DreamValue NativeProc_splicetext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "Text").TryGetValueAsString(out var text);
        bundle.GetArgument(3, "Insert").TryGetValueAsString(out var insertText);

        if (text == null) //this is for BYOND compat, and causes the function to ignore start/end if text is null or empty
            if (string.IsNullOrEmpty(insertText))
                return DreamValue.Null;
            else
                return new DreamValue(insertText);
        else if(text == "")
            return new DreamValue(insertText ?? string.Empty);

        int[] offsets = CodePointOffsets(text);
        int start = TextPositionArgument(bundle, 1, 1);
        int end = TextPositionArgument(bundle, 2, 0);
        SpliceRange(offsets.Length - 1, ref start, ref end);

        return new DreamValue(text.Substring(0, offsets[start - 1]) + insertText + text.Substring(offsets[end - 1]));
    }

    [DreamProc("splittext")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Delimiter", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("include_delimiters", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_splittext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SplitText(bundle, false);
    }

    [DreamProc("splittext_char")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Delimiter", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("include_delimiters", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_splittext_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return SplitText(bundle, true);
    }

    /// <summary>
    /// splittext() and splittext_char(). Only [Start, End] is cut; the text before and after joins the first and last
    /// pieces. A text delimiter is searched for until the search reaches End, and may start at End. A regex match must
    /// start before End. Start 0 or null gives the whole text only when End is 0. A non-text delimiter is "", which
    /// cuts between characters. A regex delimiter adds its groups after each cut; as in BYOND, a group runs on to the
    /// end of the next group when that one matched. An empty match where a piece starts is skipped.
    /// include_delimiters (1 or more) adds each delimiter before the groups.
    /// </summary>
    private static DreamValue SplitText(NativeProc.Bundle bundle, bool codePoints) {
        var pieces = bundle.ObjectTree.CreateList();
        var delimiter = bundle.GetArgument(1, "Delimiter");
        delimiter.TryGetValueAsDreamObject<DreamObjectRegex>(out var regex);
        if (!bundle.GetArgument(0, "Text").TryGetValueAsString(out var text))
            text = string.Empty;
        if (text.Length == 0 && regex == null)
            return new DreamValue(pieces);

        var units = new TextUnits(text, codePoints);
        int start = TextPositionArgument(bundle, 2, 1), end = TextPositionArgument(bundle, 3, 0);
        if (start < 0)
            start = Math.Max(start + units.Length + 1, 1);
        if ((start == 0 || start == units.Length + 1) && end == 0) {
            pieces.AddValue(new DreamValue(text));
            return new DreamValue(pieces);
        }

        if (end <= 0)
            end += units.Length + 1;
        if (start == 0 || start > units.Length || end <= start)
            return new DreamValue(pieces);
        end = Math.Min(end, units.Length + 1);

        int startChar = units.ToCharIndex(start - 1), endChar = units.ToCharIndex(end - 1), lastCutChar = units.ToCharIndexFloor(end - 1);
        bool include = bundle.Arguments.Length > 4 && bundle.Arguments[4].TryGetValueAsFloat(out var includeValue) && includeValue >= 1;
        int pieceStart = 0, position = startChar;

        void Cut(int cutStart, int cutEnd) {
            pieces.AddValue(new DreamValue(text.Substring(pieceStart, cutStart - pieceStart)));
            if (include)
                pieces.AddValue(new DreamValue(text.Substring(cutStart, cutEnd - cutStart)));
            pieceStart = cutEnd;
        }

        if (regex != null) {
            while (position <= text.Length) {
                var match = regex.Regex.Match(text, position);
                if (!match.Success || (match.Index >= endChar && !(match.Index == text.Length && endChar == text.Length)))
                    break;
                if (match.Length == 0 && match.Index == Math.Max(pieceStart, startChar)) {
                    if (match.Index >= text.Length)
                        break;
                    position = match.Index + (char.IsSurrogatePair(text, match.Index) ? 2 : 1);
                    continue;
                }

                Cut(match.Index, match.Index + match.Length);
                for (int i = 1; i <= regex.GroupCount; i++) {
                    var group = match.Groups[i];
                    if (!group.Success) {
                        pieces.AddValue(DreamValue.Null);
                        continue;
                    }

                    int groupEnd = group.Index + group.Length;
                    if (i < regex.GroupCount && match.Groups[i + 1].Success)
                        groupEnd = Math.Max(groupEnd, match.Groups[i + 1].Index + match.Groups[i + 1].Length);
                    pieces.AddValue(new DreamValue(text.Substring(group.Index, groupEnd - group.Index)));
                }
                position = match.Length > 0 ? match.Index + match.Length : match.Index + 1;
            }
        } else if (delimiter.TryGetValueAsString(out var delimiterText) && delimiterText.Length > 0) {
            int found;
            while (position < endChar && (found = text.IndexOf(delimiterText, position, StringComparison.Ordinal)) >= 0 && found <= lastCutChar) {
                Cut(found, found + delimiterText.Length);
                position = found + delimiterText.Length;
            }
        } else {
            for (int i = startChar; i < endChar; i += char.IsSurrogatePair(text, i) ? 2 : 1) {
                if (i > startChar)
                    Cut(i, i);
            }
        }

        pieces.AddValue(new DreamValue(text.Substring(pieceStart)));
        return new DreamValue(pieces);
    }

    private static void OutputToStatPanel(DreamRefManager refManager, DreamConnection connection, DreamValue name, DreamValue value) {
        if (name.IsNull && value.TryGetValueAsDreamList(out var list)) {
            foreach (var item in list.EnumerateValues())
                OutputToStatPanel(refManager, connection, name, item);
        } else {
            string nameStr = name.Stringify();
            string? atomRef = null;
            if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out _)) // Atoms are clickable
                atomRef = refManager.GetRefString(value);

            connection.AddStatPanelLine(nameStr, value.Stringify(), atomRef);
        }
    }

    [DreamProc("stat")]
    [DreamProcParameter("Name")]
    [DreamProcParameter("Value")]
    public static DreamValue NativeProc_stat(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue name = bundle.GetArgument(0, "Name");
        DreamValue value = bundle.GetArgument(1, "Value");

        if (usr is DreamObjectMob { Connection: {} usrConnection })
            OutputToStatPanel(bundle.RefManager, usrConnection, name, value);

        return DreamValue.Null;
    }

    [DreamProc("statpanel")]
    [DreamProcParameter("Panel", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Name")]
    [DreamProcParameter("Value")]
    public static DreamValue NativeProc_statpanel(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bundle.GetArgument(0, "Panel").TryGetValueAsString(out var panel);
        panel ??= string.Empty;
        DreamValue name = bundle.GetArgument(1, "Name");
        DreamValue value = bundle.GetArgument(2, "Value");

        if (usr is DreamObjectMob { Connection: {} connection }) {
            connection.SetOutputStatPanel(panel);
            if (!name.IsNull || !value.IsNull) {
                OutputToStatPanel(bundle.RefManager, connection, name, value);
            }

            return new DreamValue(connection.SelectedStatPanel == panel ? 1 : 0);
        }

        return DreamValue.False;
    }

    [DreamProc("text2ascii")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("pos", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_text2ascii(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return TextToAscii(bundle, false);
    }

    [DreamProc("text2ascii_char")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("pos", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
    public static DreamValue NativeProc_text2ascii_char(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return TextToAscii(bundle, true);
    }

    /// <summary>
    /// text2ascii() and text2ascii_char(): the code point at pos. 0 or null is 1, a negative pos counts from the end and
    /// NaN gives 0. pos counts bytes, and a byte inside a character gives U+FFFD; past the end gives 0. For _char,
    /// pos counts code points and NaN is 1. Past the end of text that is not ASCII, _char gives 0 at the end + 1 and
    /// reads the first character after that.
    /// </summary>
    private static DreamValue TextToAscii(NativeProc.Bundle bundle, bool codePoints) {
        if (!bundle.GetArgument(0, "T").TryGetValueAsString(out var text) || text.Length == 0)
            return new DreamValue(0);

        int pos = 1;
        if (bundle.Arguments.Length > 1 && bundle.Arguments[1].TryGetValueAsFloat(out var posValue)) {
            if (float.IsNaN(posValue) && !codePoints)
                return new DreamValue(0);
            pos = float.IsNaN(posValue) ? 1 : (int)Math.Clamp(posValue, -1e9f, 1e9f);
        }

        var units = new TextUnits(text, codePoints);
        if (pos == 0)
            pos = 1;
        else if (pos < 0)
            pos += units.Length + 1;
        if (pos > units.Length)
            pos = codePoints && pos > units.Length + 1 && !ByteText.IsAscii(text) ? 1 : 0;
        if (pos < 1)
            return new DreamValue(0);

        int charIndex = codePoints ? units.ToCharIndex(pos - 1) : ByteText.CharIndex(text, pos - 1);
        if (charIndex < 0)
            return new DreamValue(0xFFFD);
        return new DreamValue(char.IsSurrogatePair(text, charIndex) ? char.ConvertToUtf32(text, charIndex) : text[charIndex]);
    }

    [DreamProc("text2file")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_text2file(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Text").TryGetValueAsString(out var text)) {
            text = string.Empty;
        }

        if (!bundle.GetArgument(1, "File").TryGetValueAsString(out var file)) {
            return new DreamValue(0);
        }

        // A path that ends in "/" makes the directory, but writes nothing
        if (file.EndsWith('/')) {
            bundle.ResourceManager.CreateDirectory(file);
            return new DreamValue(0);
        }

        return new DreamValue(bundle.ResourceManager.AppendLinesToFile(file, text) ? 1 : 0);
    }

    [DreamProc("text2num")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.Float | DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("radix", Type = DreamValueTypeFlag.Float, DefaultValue = 10)]
    public static DreamValue NativeProc_text2num(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue value = bundle.GetArgument(0, "T");
        if (value.Type == DreamValueType.Float)
            return value;

        // An explicit null radix is an error in BYOND. Only an omitted one is 10.
        int radix = 10;
        if (bundle.Arguments.Length > 1) {
            if (!bundle.Arguments[1].TryGetValueAsFloat(out float radixValue) || !(radixValue >= 2 && radixValue < 37))
                throw new DMException("invalid radix");
            radix = (int)radixValue;
        }

        if (value.TryGetValueAsString(out string? valueAsString)) {
            double? valueAsDouble = radix == 10
                ? DreamProcNativeHelpers.ParseDecimalNumber(valueAsString)
                : DreamProcNativeHelpers.ParseRadixNumber(valueAsString, radix);
            return valueAsDouble.HasValue ? new DreamValue(valueAsDouble.Value) : DreamValue.Null;
        }

        // Lists, paths and objects give null
        return DreamValue.Null;
    }

    [DreamProc("text2path")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_text2path(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "T").TryGetValueAsString(out var path) || string.IsNullOrWhiteSpace(path)) {
            return DreamValue.Null;
        }

        bool isVerb = false;

        int procElementIndex = path.IndexOf("/proc/", StringComparison.Ordinal);
        if (procElementIndex == -1) {
            procElementIndex = path.IndexOf("/verb/", StringComparison.Ordinal);
            if (procElementIndex != -1)
                isVerb = true;
        }

        bool isProcPath = procElementIndex != -1;

        string? procName = null;
        if (isProcPath) {
            procName = path.Substring(path.LastIndexOf('/') + 1);

            if (procElementIndex == 0) { // global procs
                if (bundle.ObjectTree.TryGetGlobalProc(procName, out var globalProc) && globalProc.IsVerb == isVerb)
                    return new DreamValue(globalProc);
                else
                    return DreamValue.Null;
            }
        }

        string typePath = isProcPath ? path.Substring(0, procElementIndex) : path;

        if (!bundle.ObjectTree.TryGetTreeEntry(typePath, out var type) || type == bundle.ObjectTree.Root)
            return DreamValue.Null;

        if (!isProcPath || procName == null)
            return new DreamValue(type);

        // not using TryGetProc because that includes overrides
        if (type.ObjectDefinition.Procs.TryGetValue(procName, out int procId)) {
            DreamProc proc = bundle.ObjectTree.Procs[procId];
            if (proc.IsVerb == isVerb)
                return new DreamValue(proc);
        }

        return DreamValue.Null;
    }

    [DreamProc("time2text")]
    [DreamProcParameter("timestamp", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("format", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("timezone", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_time2text(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        bool hasTimezoneOffset = bundle.GetArgument(2, "timezone").TryGetValueAsFloat(out float timezoneOffset);

        if (!bundle.GetArgument(0, "timestamp").TryGetValueAsFloat(out var timestamp)) {
            // TODO This copes with nulls and is a sane default, but BYOND has weird returns for strings and stuff
            timestamp = bundle.DreamManager.WorldInstance.TimeOfDay;
        }

        if (!bundle.GetArgument(1, "format").TryGetValueAsString(out var format)) {
            format = "DDD MMM DD hh:mm:ss YYYY";
        }

        long ticks = (long)((double)timestamp * TimeSpan.TicksPerSecond / 10);

        // The DM reference says this is 0-864000. That's wrong, it's actually a 7-day range instead of 1
        if (timestamp >= 0 && timestamp < 864000*7) {
            ticks += new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day).Ticks;
        } else {
            // Offset from January 1st, 2020
            ticks += new DateTime(2000, 1, 1).Ticks;
        }

        DateTime time = new DateTime(ticks, DateTimeKind.Utc);
        if (hasTimezoneOffset) {
            time = time.AddHours(timezoneOffset);
        } else {
            time = time.ToLocalTime();
        }

        format = format.Replace("YYYY", time.Year.ToString());
        format = format.Replace("YY", (time.Year % 100).ToString("00"));
        format = format.Replace("Month", CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(time.Month));
        format = format.Replace("MMM", CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(time.Month));
        format = format.Replace("MM", time.Month.ToString("00"));
        format = format.Replace("Day", CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(time.DayOfWeek));
        format = format.Replace("DDD", CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(time.DayOfWeek));
        format = format.Replace("DD", time.Day.ToString("00"));
        format = format.Replace("hh", time.Hour.ToString("00"));
        format = format.Replace("mm", time.Minute.ToString("00"));
        format = format.Replace("ss", time.Second.ToString("00"));
        return new DreamValue(format);
    }

    [DreamProc("trimtext")]
    [DreamProcParameter("Text", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_trimtext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Text").TryGetValueAsString(out var val))
            return DreamValue.EmptyString;

        // Control characters, whitespace, and the zero-width spaces are trimmed
        static bool IsTrimmed(char c) => c <= ' ' || char.IsWhiteSpace(c) || c is '​' or '﻿' or '᠎';
        int start = 0, end = val.Length;
        while (start < end && IsTrimmed(val[start]))
            start++;
        while (end > start && IsTrimmed(val[end - 1]))
            end--;

        return new DreamValue(val[start..end]);
    }

    [DreamProc("trunc")]
    [DreamProcParameter("n", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_trunc(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue arg = bundle.GetArgument(0, "n");
        if (TryEachComponent(bundle, arg, MathF.Truncate, out var components))
            return components;
        if (arg.TryGetValueAsFloat(out float floatNum))
            return new DreamValue(MathF.Truncate(floatNum));

        return new DreamValue(0);
    }

    /// <summary> Global turn() proc </summary>
    /// <remarks> Take note that this turn proc is a counterclockwise rotation unlike the rest </remarks>
    [DreamProc("turn")]
    [DreamProcParameter("Dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Angle", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_turn(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue dirArg = bundle.GetArgument(0, "dir");
        DreamValue angleArg = bundle.GetArgument(1, "angle");

        if (dirArg.TryGetValueAsDreamObject<DreamObjectIcon>(out var icon)) {
            DreamObjectIcon clonedIcon = icon.Clone();

            clonedIcon.Turn(angleArg);
            return new(clonedIcon);
        }

        // A new vector. A 2D vector turns clockwise by a number. A 3D vector turns around a vector, by its size in degrees.
        if (dirArg.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            var turned = DreamObjectVector.Create(bundle.ObjectTree, vector.X, vector.Y, vector.Z, vector.Is3D);
            if (vector.Is3D) {
                if (!angleArg.TryGetValueAsDreamObject<DreamObjectVector>(out var axis)) {
                    turned.DecRef();
                    throw new DMException("3D rotation must be around a vector");
                }

                DreamProcNativeVector.Rotate3D(turned, axis, 1);
            } else {
                if (!angleArg.TryGetValueAsFloat(out var degrees)) {
                    turned.DecRef();
                    throw new DMException("bad angle");
                }

                DreamProcNativeVector.Rotate2D(turned, degrees, clockwise: true);
            }

            return new(turned);
        }

        // Handle an invalid angle, defaults to 0
        if (!angleArg.TryGetValueAsFloat(out float angle)) {
            angle = 0;
        }

        // If Dir is actually a matrix, call /matrix.Turn
        if (dirArg.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrix)) {
            // Clone matrix here since it's specified to return a new one
            var clonedMatrix = DreamObjectMatrix.MatrixClone(bundle.ObjectTree, matrix);

            return DreamProcNativeMatrix._NativeProc_TurnInternal(bundle.ObjectTree, clonedMatrix, angle);
        }

        // BYOND: turn(null, x) gives null. Other values that are not numbers give "bad turn".
        if (dirArg.IsNull)
            return DreamValue.Null;
        if (!dirArg.TryGetValueAsInteger(out int possibleDir)) {
            throw new DMException("bad turn");
        }

        AtomDirection dir = (AtomDirection)possibleDir;
        float? dirAngle = dir switch {
                AtomDirection.East => 0,
                AtomDirection.Northeast => 45,
                AtomDirection.North => 90,
                AtomDirection.Northwest => 135,
                AtomDirection.West => 180,
                AtomDirection.Southwest => 225,
                AtomDirection.South => 270,
                AtomDirection.Southeast => 315,
                _ => null
        };

        // Is the dir invalid?
        if (dirAngle == null) {
            // If Dir is invalid and angle is zero, 0 is returned
            if (angle == 0) {
                return new DreamValue(0);
            }

            // Otherwise, it returns a random direction
            // Can't just select a random value from AtomDirection since that contains AtomDirection.None
            var selectedDirIndex = bundle.DreamManager.Random.Next(8);
            var selectedDir = selectedDirIndex switch {
                0 => AtomDirection.North,
                1 => AtomDirection.South,
                2 => AtomDirection.East,
                3 => AtomDirection.West,
                4 => AtomDirection.Northeast,
                5 => AtomDirection.Southeast,
                6 => AtomDirection.Southwest,
                7 => AtomDirection.Northwest,
                _ => throw new UnreachableException()
            };

            return new((int)selectedDir);
        }

        dirAngle += MathF.Truncate(angle / 45) * 45;
        dirAngle %= 360;

        if (dirAngle < 0) {
            dirAngle = 360 + dirAngle;
        }

        AtomDirection toReturn = dirAngle switch {
                45 => AtomDirection.Northeast,
                90 => AtomDirection.North,
                135 => AtomDirection.Northwest,
                180 => AtomDirection.West,
                225 => AtomDirection.Southwest,
                270 => AtomDirection.South,
                315 => AtomDirection.Southeast,
                _ => AtomDirection.East
        };
        return new DreamValue((int)toReturn);
    }

    [DreamProc("typesof")]
    [DreamProcParameter("Item1", Type = DreamValueTypeFlag.DreamType | DreamValueTypeFlag.DreamObject | DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_typesof(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamList list = bundle.ObjectTree.CreateList(bundle.Arguments.Length); // Assume every arg will add at least one type

        foreach (var typeValue in bundle.Arguments) {
            IEnumerable<int>? addingProcs = null;

            if (!typeValue.TryGetValueAsType(out var type)) {
                if (typeValue.TryGetValueAsDreamObject(out var typeObj)) {
                    if (typeObj is null or DreamList) // typesof() ignores nulls and lists
                        continue;

                    type = typeObj.ObjectDefinition.TreeEntry;
                } else if (typeValue.TryGetValueAsString(out var typeString)) {
                    // Text that is not a type adds nothing
                    bool procs = typeString.EndsWith("/proc"), verbs = typeString.EndsWith("/verb");
                    if (!bundle.ObjectTree.TryGetTreeEntry(procs || verbs ? typeString[..^5] : typeString, out type))
                        continue;
                    if (procs)
                        addingProcs = type.ObjectDefinition.Procs.Values;
                    else if (verbs)
                        addingProcs = type.ObjectDefinition.Verbs?.Values ?? Enumerable.Empty<int>();
                } else {
                    continue;
                }
            }

            if (addingProcs != null) {
                foreach (var procId in addingProcs) {
                    list.AddValue(new DreamValue(bundle.ObjectTree.Procs[procId]));
                }
            } else {
                var descendants = bundle.ObjectTree.GetAllDescendants(type);

                foreach (var descendant in descendants) {
                    list.AddValue(new DreamValue(descendant));
                }
            }
        }

        return new DreamValue(list);
    }

    [DreamProc("uppertext")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_uppertext(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var arg = bundle.GetArgument(0, "T");
        if (!arg.TryGetValueAsString(out var text)) {
            arg.IncRef(); // The arguments are disposed after the call
            return arg;
        }

        return new DreamValue(text.ToUpperInvariant());
    }

    [DreamProc("url_decode")]
    [DreamProcParameter("UrlText", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_url_decode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "UrlText").TryGetValueAsString(out var urlText)) {
            return DreamValue.EmptyString;
        }

        return new DreamValue(ByondUrl.Decode(urlText));
    }

    [DreamProc("url_encode")]
    [DreamProcParameter("PlainText", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("format", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_url_encode(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        string plainText = bundle.GetArgument(0, "PlainText").Stringify();
        bool format1 = bundle.GetArgument(1, "format").TryGetValueAsFloat(out var format) && format != 0;

        return new DreamValue(ByondUrl.Encode(plainText, format1));
    }

    [DreamProc("values_cut_over")]
    [DreamProcParameter("Alist", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Max", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("inclusive", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_values_cut_over(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length < 2 || bundle.Arguments.Length > 3) throw new DMException($"expected 2-3 arguments (found {bundle.Arguments.Length})");

        DreamValue argList = bundle.GetArgument(0, "Alist");
        DreamValue argMax = bundle.GetArgument(1, "Max");
        DreamValue argInclusive = bundle.GetArgument(2, "inclusive");

        return values_cut_helper(argList, argMax, argInclusive, false);
    }

    [DreamProc("values_cut_under")]
    [DreamProcParameter("Alist", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Min", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("inclusive", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_values_cut_under(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length < 2 || bundle.Arguments.Length > 3) throw new DMException($"expected 2-3 arguments (found {bundle.Arguments.Length})");

        DreamValue argList = bundle.GetArgument(0, "Alist");
        DreamValue argMin = bundle.GetArgument(1, "Min");
        DreamValue argInclusive = bundle.GetArgument(2, "inclusive");

        return values_cut_helper(argList, argMin, argInclusive, true);
    }

    private static DreamValue values_cut_helper(DreamValue argList, DreamValue argMin, DreamValue argInclusive, bool under) {
        // BYOND explicitly doesn't check for any truthy value
        bool inclusive = argInclusive.TryGetValueAsFloat(out var inclusiveValue) && inclusiveValue >= 1;

        var cutCount = 0; // number of values cut from the list
        var min = argMin.UnsafeGetValueAsFloat();

        if (argList.TryGetValueAsIDreamList(out var list)) {
            if (!list.IsAssociative) {
                cutCount = list.GetLength();
                list.Cut();
                return new DreamValue(cutCount);
            }

            var values = list.CopyToArray();
            var assocValues = list.GetAssociativeValues();

            // Nuke any keys without values
            if (values.Length != assocValues.Count) {
                foreach (var val in values) {
                    if (!assocValues.ContainsKey(val)) {
                        cutCount += 1;
                        list.RemoveValue(val);
                    }
                }
            }

            // A copy: RemoveValue changes the table
            foreach (var (key,value) in assocValues.ToArray()) {
                if (value.TryGetValueAsFloat(out var valFloat)) {
                    switch (inclusive) {
                        case true when under && valFloat <= min:
                        case true when !under && valFloat >= min:
                        case false when under && valFloat < min:
                        case false when !under && valFloat > min:
                            list.RemoveValue(key);
                            cutCount += 1;
                            break;
                    }
                } else {
                    list.RemoveValue(key); // Keys without numeric values seem to always be removed
                    cutCount += 1;
                }
            }
        }

        return new DreamValue(cutCount);
    }

    [DreamProc("values_dot")]
    [DreamProcParameter("A", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_values_dot(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length != 2) throw new DMException("expected 2 arguments");

        DreamValue argA = bundle.GetArgument(0, "A");
        DreamValue argB = bundle.GetArgument(1, "B");

        float sum = 0; // Default return is 0 for invalid args

        if (argA.TryGetValueAsIDreamList(out var listA) && listA.IsAssociative && argB.TryGetValueAsIDreamList(out var listB) && listB.IsAssociative) {
            var aValues = listA.GetAssociativeValues();
            var bValues = listB.GetAssociativeValues();

            // sum += valueA * valueB
            // for each assoc value whose key exists in both lists
            // and when both assoc values are floats
            foreach (var (key,value) in aValues) {
                if (value.TryGetValueAsFloat(out var aFloat) && bValues.TryGetValue(key, out var bVal) &&
                    bVal.TryGetValueAsFloat(out var bFloat)) {
                    sum += (aFloat * bFloat);
                }
            }
        }

        return new DreamValue(sum);
    }

    [DreamProc("values_product")]
    [DreamProcParameter("Alist", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_values_product(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length != 1) throw new DMException("expected 1 argument");

        DreamValue arg = bundle.GetArgument(0, "Alist");

        float product = 1; // Default return is 1 for invalid args

        if (arg.TryGetValueAsIDreamList(out var list) && list.IsAssociative) {
            var assocValues = list.GetAssociativeValues();
            foreach (var (_,value) in assocValues) {
                if(value.TryGetValueAsFloat(out var valFloat)) product *= valFloat;
            }
        }

        return new DreamValue(product);
    }

    [DreamProc("values_sum")]
    [DreamProcParameter("Alist", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_values_sum(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (bundle.Arguments.Length != 1) throw new DMException("expected 1 argument");

        DreamValue arg = bundle.GetArgument(0, "Alist");

        float sum = 0; // Default return is 0 for invalid args

        if (arg.TryGetValueAsIDreamList(out var list) && list.IsAssociative) {
            var assocValues = list.GetAssociativeValues();
            foreach (var (_,value) in assocValues) {
                if(value.TryGetValueAsFloat(out var valFloat)) sum += valFloat;
            }
        }

        return new DreamValue(sum);
    }

    /// <summary>vector(): the count of the arguments is the len, so vector(1, 2, null) is 3D</summary>
    [DreamProc("vector")]
    [DreamProcParameter("x")]
    [DreamProcParameter("y")]
    [DreamProcParameter("z")]
    public static DreamValue NativeProc_vector(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var vector = bundle.ObjectTree.CreateObject<DreamObjectVector>(bundle.ObjectTree.Vector);

        try {
            vector.SetFromArguments(bundle.Arguments);
        } catch {
            vector.DecRef();
            throw;
        }

        return new DreamValue(vector);
    }

    [DreamProc("view")]
    [DreamProcParameter("Dist", Type = DreamValueTypeFlag.Float, DefaultValue = 5)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_view(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return ViewOrRange(bundle, usr, true, false);
    }

    [DreamProc("viewers")]
    [DreamProcParameter("Depth", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Center", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_viewers(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) { //TODO: Change depending on center
        return DreamProcNativeHelpers.HandleViewersHearers(bundle, usr, false);
    }

    [DreamProc("walk")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("Lag", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_walk(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var refAtom))
            return DreamValue.Null;

        // Per the ref, calling walk(Ref, 0) halts walking
        if (bundle.GetArgument(1, "Dir").TryGetValueAsInteger(out var dir) && dir == 0) {
            bundle.WalkManager.StopWalks(refAtom);
            return DreamValue.Null;
        }

        bundle.GetArgument(2, "Lag").TryGetValueAsInteger(out var lag);
        bundle.GetArgument(3, "Speed").TryGetValueAsInteger(out var speed);

        bundle.WalkManager.StartWalk(refAtom, dir, lag, speed);

        return DreamValue.Null;
    }

    [DreamProc("walk_away")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Max", Type = DreamValueTypeFlag.Float, DefaultValue = 5)]
    [DreamProcParameter("Lag", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_walk_away(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var refAtom))
            return DreamValue.Null;

        if (!bundle.GetArgument(1, "Trg").TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom)) {
            bundle.WalkManager.StopWalks(refAtom);
            return DreamValue.Null;
        }

        bundle.GetArgument(2, "Max").TryGetValueAsInteger(out var max);
        bundle.GetArgument(3, "Lag").TryGetValueAsInteger(out var lag);
        bundle.GetArgument(4, "Speed").TryGetValueAsInteger(out var speed);

        bundle.WalkManager.StartWalkAway(refAtom, trgAtom, max, lag, speed);
        return DreamValue.Null;
    }

    [DreamProc("walk_rand")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Lag", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_walk_rand(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var refAtom))
            return DreamValue.Null;

        bundle.GetArgument(1, "Lag").TryGetValueAsInteger(out var lag);
        bundle.GetArgument(2, "Speed").TryGetValueAsInteger(out var speed);

        bundle.WalkManager.StartWalkRand(refAtom, lag, speed);

        return DreamValue.Null;
    }

    [DreamProc("walk_towards")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Lag", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_walk_towards(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var refAtom))
            return DreamValue.Null;

        if (!bundle.GetArgument(1, "Trg").TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom)) {
            bundle.WalkManager.StopWalks(refAtom);
            return DreamValue.Null;
        }

        bundle.GetArgument(2, "Lag").TryGetValueAsInteger(out var lag);
        bundle.GetArgument(3, "Speed").TryGetValueAsInteger(out var speed);

        bundle.WalkManager.StartWalkTowards(refAtom, trgAtom, lag, speed);
        return DreamValue.Null;
    }

    [DreamProc("walk_to")]
    [DreamProcParameter("Ref", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Trg", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("Min", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Lag", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Speed", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_walk_to(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "Ref").TryGetValueAsDreamObject<DreamObjectMovable>(out var refAtom))
            return DreamValue.Null;

        if (!bundle.GetArgument(1, "Trg").TryGetValueAsDreamObject<DreamObjectAtom>(out var trgAtom)) {
            bundle.WalkManager.StopWalks(refAtom);
            return DreamValue.Null;
        }

        bundle.GetArgument(2, "Min").TryGetValueAsInteger(out var min);
        bundle.GetArgument(3, "Lag").TryGetValueAsInteger(out var lag);
        bundle.GetArgument(4, "Speed").TryGetValueAsInteger(out var speed);

        bundle.WalkManager.StartWalkTo(refAtom, trgAtom, min, lag, speed);
        return DreamValue.Null;
    }

    [DreamProc("winclone")]
    [DreamProcParameter("player", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("window_name", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("clone_name", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_winclone(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if(!bundle.GetArgument(1, "window_name").TryGetValueAsString(out var windowName))
            return DreamValue.Null;
        if(!bundle.GetArgument(2, "clone_name").TryGetValueAsString(out var cloneName))
            return DreamValue.Null;

        DreamValue player = bundle.GetArgument(0, "player");

        DreamConnection? connection;

        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob)) {
            connection = mob.Connection;
        } else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client)) {
            connection = client.Connection;
        } else {
            throw new ArgumentException($"Invalid \"player\" argument {player}");
        }

        connection?.WinClone(windowName, cloneName);
        return DreamValue.Null;
    }

    [DreamProc("winexists")]
    [DreamProcParameter("player", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("control_id", Type = DreamValueTypeFlag.String)]
    public static async Task<DreamValue> NativeProc_winexists(AsyncNativeProc.AsyncNativeProcState state) {
        DreamValue player = state.GetArgument(0, "player");
        if (!state.GetArgument(1, "control_id").TryGetValueAsString(out var controlId)) {
            return DreamValue.EmptyString;
        }

        DreamConnection? connection = null;
        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob)) {
            connection = mob.Connection;
        } else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client)) {
            connection = client.Connection;
        }

        if (connection == null) {
            throw new DMException($"Invalid client {player}");
        }

        return await connection.WinExists(controlId);
    }

    [DreamProc("winget")]
    [DreamProcParameter("player", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("control_id", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("params", Type = DreamValueTypeFlag.String)]
    public static async Task<DreamValue> NativeProc_winget(AsyncNativeProc.AsyncNativeProcState state) {
        DreamValue player = state.GetArgument(0, "player");
        state.GetArgument(1, "control_id").TryGetValueAsString(out var controlId);
        if (!state.GetArgument(2, "params").TryGetValueAsString(out var paramsValue))
            return new(string.Empty);

        DreamConnection? connection = null;
        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob)) {
            connection = mob.Connection;
        } else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client)) {
            connection = client.Connection;
        }

        if (connection == null) {
            throw new DMException($"Invalid client {player}");
        }

        if (string.IsNullOrEmpty(controlId) && paramsValue == "hwmode") {
            // Don't even bother querying the client, we don't have a non-hwmode
            return new("true");
        }

        return await connection.WinGet(controlId ?? string.Empty, paramsValue);
    }

    [DreamProc("winset")]
    [DreamProcParameter("player", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("control_id", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("params", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_winset(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        DreamValue player = bundle.GetArgument(0, "player");
        DreamValue controlId = bundle.GetArgument(1, "control_id");
        DreamValue winsetParams = bundle.GetArgument(2, "params");
        string? winsetControlId = null;
        if (!controlId.IsNull)
            controlId.TryGetValueAsString(out winsetControlId);

        DreamConnection? connection = null;
        if (player.TryGetValueAsDreamObject<DreamObjectMob>(out var mob)) {
            connection = mob.Connection;
        } else if (player.TryGetValueAsDreamObject<DreamObjectClient>(out var client)) {
            connection = client.Connection;
        }

        if (connection == null) {
            throw new ArgumentException($"Invalid \"player\" argument {player}");
        }

        if (!winsetParams.TryGetValueAsString(out var winsetParamsStr)) {
            if (winsetParams.TryGetValueAsIDreamList(out var winsetParamsList)) {
                winsetParamsStr = List2Params(winsetParamsList, bundle.RefManager);
            } else {
                // Params that are not text or a list do nothing, as in BYOND
                return DreamValue.Null;
            }
        }

        connection.WinSet(winsetControlId, winsetParamsStr);
        return DreamValue.Null;
    }
}
