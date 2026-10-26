using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Procs.Native {
    internal static class DreamProcNativeRegex {
        [DreamProc("Find")]
        [DreamProcParameter("haystack", Type = DreamValue.DreamValueTypeFlag.String)]
        [DreamProcParameter("start", Type = DreamValue.DreamValueTypeFlag.Float | DreamValue.DreamValueTypeFlag.DreamObject)] // BYOND docs say these are uppercase, they're not
        [DreamProcParameter("end", DefaultValue = 0, Type = DreamValue.DreamValueTypeFlag.Float)]
        public static DreamValue NativeProc_Find(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            return FindImpl(bundle, (DreamObjectRegex)src!, false);
        }

        [DreamProc("Find_char")]
        [DreamProcParameter("haystack", Type = DreamValue.DreamValueTypeFlag.String)]
        [DreamProcParameter("start", Type = DreamValue.DreamValueTypeFlag.Float | DreamValue.DreamValueTypeFlag.DreamObject)]
        [DreamProcParameter("end", DefaultValue = 0, Type = DreamValue.DreamValueTypeFlag.Float)]
        public static DreamValue NativeProc_FindChar(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            return FindImpl(bundle, (DreamObjectRegex)src!, true);
        }

        [DreamProc("Replace")]
        [DreamProcParameter("haystack", Type = DreamValue.DreamValueTypeFlag.String)]
        [DreamProcParameter("replacement", Type = DreamValue.DreamValueTypeFlag.String | DreamValue.DreamValueTypeFlag.DreamProc)]
        [DreamProcParameter("start", DefaultValue = 1, Type = DreamValue.DreamValueTypeFlag.Float)] // BYOND docs say these are uppercase, they're not
        [DreamProcParameter("end", DefaultValue = 0, Type = DreamValue.DreamValueTypeFlag.Float)]
        public static DreamValue NativeProc_Replace(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            return ReplaceImpl(bundle, (DreamObjectRegex)src!, false);
        }

        [DreamProc("Replace_char")]
        [DreamProcParameter("haystack", Type = DreamValue.DreamValueTypeFlag.String)]
        [DreamProcParameter("replacement", Type = DreamValue.DreamValueTypeFlag.String | DreamValue.DreamValueTypeFlag.DreamProc)]
        [DreamProcParameter("start", DefaultValue = 1, Type = DreamValue.DreamValueTypeFlag.Float)]
        [DreamProcParameter("end", DefaultValue = 0, Type = DreamValue.DreamValueTypeFlag.Float)]
        public static DreamValue NativeProc_ReplaceChar(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            return ReplaceImpl(bundle, (DreamObjectRegex)src!, true);
        }

        private static DreamValue FindImpl(NativeProc.Bundle bundle, DreamObjectRegex regex, bool codePoints) {
            if (!bundle.GetArgument(0, "haystack").TryGetValueAsString(out var haystack))
                return new DreamValue(0);

            int length = TextUnits.UnitLength(haystack, codePoints);
            int? next = Continuation(regex, haystack);
            int start = next ?? PositionArgument(bundle, 1, 1);
            int end = PositionArgument(bundle, 2, 0);
            return new DreamValue(regex.Find(haystack, NormalizeStart(start, length), NormalizeEnd(end, length), codePoints));
        }

        private static DreamValue ReplaceImpl(NativeProc.Bundle bundle, DreamObjectRegex regex, bool codePoints) {
            if (!bundle.GetArgument(0, "haystack").TryGetValueAsString(out var haystack))
                return DreamValue.Null;

            int length = TextUnits.UnitLength(haystack, codePoints);
            int start = PositionArgument(bundle, 2, 1);
            int end = PositionArgument(bundle, 3, 0);
            var replacement = bundle.Arguments.Length > 1 ? bundle.Arguments[1] : DreamValue.Null;
            return new DreamValue(regex.Replace(haystack, replacement, NormalizeStart(start, length), NormalizeEnd(end, length), codePoints));
        }

        /// <summary>A global regex searching the same text again continues from next, whatever Start is.</summary>
        public static int? Continuation(DreamObjectRegex regex, string haystack) {
            if (!regex.IsGlobal)
                return null;

            using var text = regex.GetVariable("text");
            if (!text.TryGetValueAsString(out var lastHaystack) || lastHaystack != haystack)
                return null;

            using var next = regex.GetVariable("next");
            return next.TryGetValueAsInteger(out var nextValue) ? nextValue : null;
        }

        /// <summary>An omitted or null position takes the default. Other values that are not numbers are 0.</summary>
        private static int PositionArgument(NativeProc.Bundle bundle, int argument, int defaultValue) {
            if (bundle.Arguments.Length <= argument || bundle.Arguments[argument].IsNull)
                return defaultValue;
            if (!bundle.Arguments[argument].TryGetValueAsFloat(out float value) || float.IsNaN(value))
                return 0;

            return (int)Math.Clamp(value, -1e9f, 1e9f);
        }

        /// <summary>Start 0 is the end of the text. A negative Start counts back from the end.</summary>
        public static int NormalizeStart(int start, int length) {
            if (start == 0)
                return length + 1;
            return start < 0 ? Math.Max(start + length + 1, 1) : start;
        }

        /// <summary>End 0 is the end of the text. A negative End counts back from the end.</summary>
        public static int NormalizeEnd(int end, int length) {
            if (end <= 0)
                end += length + 1;
            return Math.Clamp(end, 1, length + 1);
        }
    }
}
