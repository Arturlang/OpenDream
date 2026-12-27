using System.Linq;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Dream;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native {
    internal static class DreamProcNativeList {
        [DreamProc("Add")]
        [DreamProcParameter("Item1")]
        public static DreamValue NativeProc_Add(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;

            AddItems(list, bundle.Arguments);
            return DreamValue.Null;
        }

        private static void AddItems(IDreamList list, ReadOnlySpan<DreamValue> items) {
            // Items of a list are added with their associations
            var takesAssoc = list is not (DreamVisContentsList or DreamVisLocsList);
            foreach (var argument in items) {
                if (argument.TryGetValueAsIDreamList(out var argumentList)) {
                    foreach (DreamValue value in argumentList.EnumerateValues().ToList()) {
                        if (takesAssoc && argumentList.IsAssociative && argumentList.ContainsKey(value)) {
                            using var assoc = argumentList.GetValue(value);
                            list.AddValue(value);
                            list.SetValue(value, assoc);
                        } else {
                            list.AddValue(value);
                        }
                    }
                } else {
                    list.AddValue(argument);
                }
            }
        }

        /// <summary>
        /// The Start and End of Copy(), Cut() and Splice(), 1-based with End exclusive. Values that are not numbers,
        /// and 0, take the defaults (the whole list). NaN, negative values and values past the end are errors.
        /// </summary>
        private static (int Start, int End) ListRange(NativeProc.Bundle bundle, int startArgument, int endArgument, int length) {
            int start = ListPosition(bundle.Arguments, startArgument, length), end = ListPosition(bundle.Arguments, endArgument, length);
            if (start == 0)
                start = 1;
            if (end == 0)
                end = length + 1;
            return (start, Math.Max(end, start));
        }

        private static int ListPosition(ReadOnlySpan<DreamValue> arguments, int argument, int length) {
            if (arguments.Length <= argument || !arguments[argument].TryGetValueAsFloat(out var value))
                return 0;
            if (float.IsNaN(value) || value < 0 || value > length + 1)
                throw new DMException("bad index");
            return (int)value;
        }

        [DreamProc("Copy")]
        [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
        [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
        public static DreamValue NativeProc_Copy(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;
            var (start, end) = ListRange(bundle, 0, 1, list.GetLength());

            if (list is DreamList) {
                DreamList listCopy = (DreamList)list.CreateCopy(start, end);
                return new DreamValue(listCopy);
            } else if (list is DreamAssocList) {
                DreamAssocList listCopy = (DreamAssocList)list.CreateCopy(start, end);
                return new DreamValue(listCopy);
            } else {
                throw new Exception("Unhandled IDreamList child in NativeProc_Copy.");
            }
        }

        [DreamProc("Cut")]
        [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
        [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
        public static DreamValue NativeProc_Cut(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;
            var (start, end) = ListRange(bundle, 0, 1, list.GetLength());

            list.Cut(start, end);
            return DreamValue.Null;
        }

        [DreamProc("Find")]
        [DreamProcParameter("Elem")]
        [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
        [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
        /// <summary>Find(Elem, Start, End): Start 0 is 1, and a negative or NaN Start finds nothing.</summary>
        public static DreamValue NativeProc_Find(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            DreamValue element = bundle.GetArgument(0, "Elem");
            int start = 1;
            if (bundle.Arguments.Length > 1 && bundle.Arguments[1].TryGetValueAsFloat(out var startValue)) {
                if (float.IsNaN(startValue) || startValue < 0)
                    return new DreamValue(0);
                start = Math.Max((int)Math.Min(startValue, 1e9f), 1);
            }

            bundle.GetArgument(2, "End").TryGetValueAsInteger(out var end); //1-indexed, 0 if non-number
            if (end < 0)
                throw new DMException("bad index");
            IDreamList list = (IDreamList)src!;

            return new(list.FindValue(element, start, end));
        }

        [DreamProc("Insert")]
        [DreamProcParameter("Index", Type = DreamValueTypeFlag.Float)]
        [DreamProcParameter("Item1")]
        public static DreamValue NativeProc_Insert(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            DreamList list = (DreamList)src!;
            if (bundle.GetArgument(0, "Index").TryGetValueAsFloat(out var indexValue) && float.IsNaN(indexValue))
                throw new DMException("bad index");
            if (!bundle.GetArgument(0, "Index").TryGetValueAsInteger(out var index)) //1-indexed
                index = 0;

            if (index <= 0) index = list.GetLength() + 1;
            if (index > list.GetLength() + 1 && list is not DreamVisLocsList) throw new DMException("bad index");
            if (bundle.Arguments.Length < 2) throw new DMException("No value given to insert");

            if (list is DreamVisContentsList visContents)
                return new DreamValue(InsertVisContents(visContents, index, bundle.Arguments[1..]));
            if (list is DreamVisLocsList) { // Has no order, so any index is fine
                AddItems(list, bundle.Arguments[1..]);
                return new DreamValue(list.GetLength());
            }

            for (var i = 1; i < bundle.Arguments.Length; i++) {
                var item = bundle.Arguments[i];

                if (item.TryGetValueAsIDreamList(out var valueList)) {
                    foreach (DreamValue value in valueList.EnumerateValues()) {
                        list.Insert(index++, value);
                    }
                } else {
                    list.Insert(index++, item);
                }
            }

            return new DreamValue(index);
        }

        /// <summary>The position of the last item that went in, or 0. BYOND ignores lists here.</summary>
        private static int InsertVisContents(DreamVisContentsList list, int index, ReadOnlySpan<DreamValue> items) {
            var last = 0;
            foreach (var item in items) {
                if (list.TryInsert(index - 1, item))
                    last = index++;
            }

            return last;
        }

        [DreamProc("Join")]
        [DreamProcParameter("Glue", Type = DreamValueTypeFlag.String)]
        [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
        [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
        public static DreamValue NativeProc_Join(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            int start = bundle.GetArgument(1, "Start").TryGetValueAsInteger(out var startValue) ? startValue : 1;
            int end = bundle.GetArgument(2, "End").TryGetValueAsInteger(out var endValue) ? endValue : 0;
            return new DreamValue(Join((IDreamList)src!, bundle.Arguments.Length > 0 ? bundle.Arguments[0] : DreamValue.Null, start, end));
        }

        /// <summary>An omitted position takes the default. Null and other values that are not numbers are 0.</summary>
        public static int ListPosition(NativeProc.Bundle bundle, int argument, int defaultValue) {
            if (bundle.Arguments.Length <= argument)
                return defaultValue;
            if (!bundle.Arguments[argument].TryGetValueAsFloat(out var value) || float.IsNaN(value))
                return 0;
            return (int)Math.Clamp(value, -1e9f, 1e9f);
        }

        /// <summary>
        /// list.Join() and jointext(): items Start to End - 1 with glue between. Start 0 gives "", End 0 is the end,
        /// negative positions count from the end and End past the end clamps. Glue that is not text is "".
        /// </summary>
        public static string Join(IDreamList list, DreamValue glueValue, int start, int end) {
            var values = list is DreamList plain ? plain.ItemsToRead() : new ArraySegment<DreamValue>(list.CopyToArray());
            if (!glueValue.TryGetValueAsString(out var glue))
                glue = string.Empty;

            if (end <= 0)
                end += values.Count + 1;
            if (start < 0)
                start = Math.Max(start + values.Count + 1, 1);
            end = Math.Min(end, values.Count + 1);
            if (start == 0 || start >= end)
                return string.Empty;

            // All text (the usual case): the length is known, so the result is made once with no builder
            long length = (long)glue.Length * (end - start - 1);
            bool allText = true;
            for (int i = start; i < end && allText; i++) {
                if (values[i - 1].TryGetValueAsString(out var text))
                    length += text.Length;
                else
                    allText = false;
            }

            // BYOND drops \proper and \improper here, as in "[t]"
            if (allText && length <= int.MaxValue) {
                return StringFormatDecoder.RemoveNounMarkers(string.Create((int)length, (values, glue, start, end), static (span, state) => {
                    int at = 0;
                    for (int i = state.start; i < state.end; i++) {
                        if (i != state.start) {
                            state.glue.CopyTo(span.Slice(at));
                            at += state.glue.Length;
                        }

                        var text = state.values[i - 1].MustGetValueAsString();
                        text.CopyTo(span.Slice(at));
                        at += text.Length;
                    }
                }));
            }

            // One builder is kept: a new one grew by chunks (RW init: 180 MB of char arrays in 12 s)
            StringBuilder result = _joinBuilder ??= new();
            result.Clear();
            for (int i = start; i < end; i++) {
                if (i != start)
                    result.Append(glue);
                result.Append(values[i - 1].Stringify());
            }

            var joined = StringFormatDecoder.RemoveNounMarkers(result.ToString());
            if (result.Capacity > 1 << 16)
                _joinBuilder = null;
            return joined;
        }

        [ThreadStatic] private static StringBuilder? _joinBuilder;

        [DreamProc("Remove")]
        [DreamProcParameter("Item1")]
        public static DreamValue NativeProc_Remove(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;

            // Overlays hold appearances, so the items are removed as with -=. BYOND gives 0 here.
            // A list argument removes each of its items
            if (list is DreamOverlaysList overlays) {
                foreach (var argument in bundle.Arguments) {
                    if (argument.TryGetValueAsDreamList(out var argumentList)) {
                        foreach (var item in argumentList.EnumerateValues().ToList())
                            overlays.RemoveValue(item);
                    } else {
                        overlays.RemoveValue(argument);
                    }
                }

                return new DreamValue(0);
            }

            var removed = ListRemove(list, bundle.Arguments);
            if (list is AtomContentsList) // BYOND gives 0 for these too
                removed = 0;

            return new DreamValue(removed > 0 ? 1 : 0);
        }

        [DreamProc("RemoveAll")]
        [DreamProcParameter("Item1")]
        public static DreamValue NativeProc_RemoveAll(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;
            var totalRemoved = 0;
            int removed;
            do {
                removed = ListRemove(list, bundle.Arguments);
                totalRemoved += removed;
            } while (removed > 0);

            return new DreamValue(totalRemoved);
        }

        private static int ListRemove(IDreamList list, ReadOnlySpan<DreamValue> args) {
            var itemRemoved = 0;
            var plain = list as DreamList;
            foreach (var argument in args) {
                if (argument.TryGetValueAsIDreamList(out var argumentList)) {
                    if (argumentList ==  list) {
                        itemRemoved += list.GetLength();
                        list.Cut();
                        break;
                    }

                    foreach (DreamValue value in argumentList.EnumerateValues()) {
                        if (list.ContainsValue(value)) {
                            if (plain != null)
                                plain.RemoveValueDeferred(value);
                            else
                                list.RemoveValue(value);

                            itemRemoved++;
                        }
                    }
                } else {
                    if (list.ContainsValue(argument)) {
                        if (plain != null)
                            plain.RemoveValueDeferred(argument);
                        else
                            list.RemoveValue(argument);

                        itemRemoved++;
                    }
                }
            }

            return itemRemoved;
        }

        [DreamProc("Splice")]
        [DreamProcParameter("Start", Type = DreamValueTypeFlag.Float, DefaultValue = 1)]
        [DreamProcParameter("End", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
        [DreamProcParameter("Item1")]
        public static DreamValue NativeProc_Splice(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;
            if (list is DreamAssocList) {
                throw new DMException("special list may not be spliced");
            }

            int startIndex, end;
            if (bundle.Arguments.Length < 3) {
                (startIndex, end) = ListRange(bundle, 0, 1, list.GetLength());
                list.Cut(startIndex, end);
                return DreamValue.Null;
            }

            // With items, Start 0 is the end, negative values count back from it, values past it clamp, and an End
            // before Start swaps them. A Start that is not a number is 1.
            int length = list.GetLength();
            startIndex = bundle.Arguments[0].TryGetValueAsFloat(out var startValue) ? (int)Math.Clamp(startValue, -1e9f, 1e9f) : 1;
            end = bundle.Arguments[1].TryGetValueAsFloat(out var endValue) ? (int)Math.Clamp(endValue, -1e9f, 1e9f) : 0;
            startIndex = startIndex == 0 ? length + 1 : startIndex < 0 ? Math.Max(startIndex + length + 1, 1) : Math.Min(startIndex, length + 1);
            end = end <= 0 ? Math.Max(end + length + 1, 1) : Math.Min(end, length + 1);
            if (end < startIndex)
                (startIndex, end) = (end, startIndex);
            list.Cut(startIndex, end);

            if (list is DreamVisContentsList visContents) {
                InsertVisContents(visContents, startIndex, bundle.Arguments[2..]);
                return DreamValue.Null;
            }

            // i = 2 is Item1
            for (var i = 2; i < bundle.Arguments.Length; i++) {
                var item = bundle.Arguments[i];

                if (item.TryGetValueAsIDreamList(out var valueList)) {
                    if (list is DreamVisLocsList)
                        continue; // BYOND ignores lists here
                    foreach (DreamValue value in valueList.EnumerateValues()) {
                        list.Insert(startIndex++, value);
                    }
                } else {
                    list.Insert(startIndex++, item);
                }
            }

            return DreamValue.Null;
        }

        [DreamProc("Swap")]
        [DreamProcParameter("Index1", Type = DreamValueTypeFlag.Float)]
        [DreamProcParameter("Index2", Type = DreamValueTypeFlag.Float)]
        public static DreamValue NativeProc_Swap(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
            IDreamList list = (IDreamList)src!;
            int index1 = bundle.GetArgument(0, "Index1").MustGetValueAsInteger();
            int index2 = bundle.GetArgument(1, "Index2").MustGetValueAsInteger();
            if (index1 < 1 || index2 < 1 || index1 > list.GetLength() || index2 > list.GetLength())
                throw new DMException("bad index");

            list.Swap(index1, index2);
            return DreamValue.Null;
        }
    }
}
