using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;

// ReSharper disable InconsistentNaming

namespace OpenDreamRuntime.ByondApi;

/// <summary>
/// The functions BYOND 516.1674's byondapi.h has and the first OpenDream shim did not. Libraries built on that
/// header (tg's navmap_pathfinder through the meowtonin crate) load only if all of them are there.
/// </summary>
public static unsafe partial class ByondApi {
    /** byondapi.h comment:
     * Compares two values for equivalence (a ~= b)
     * Blocks if not on the main thread, unless equivalence can be determined trivially.
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ByondValue_Equiv(CByondValue* a, CByondValue* b) {
        if (a == null || b == null)
            return 0;

        var left = *a;
        var right = *b;
        return RunOnMainThread<byte>(_ => {
            try {
                using var leftValue = ValueFromDreamApi(left);
                using var rightValue = ValueFromDreamApi(right);
                return DreamOps.IsEquivalent(leftValue, rightValue) ? (byte)1 : (byte)0;
            } catch (Exception e) {
                return SetLastError(e.Message);
            }
        });
    }

    /** byondapi.h comment:
     * Equivalent to calling istype(src, text2path(typestr)).
     * Blocks if not on the main thread.
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ByondValue_IsType(CByondValue* src, byte* typestr) {
        if (src == null || typestr == null)
            return 0;

        var value = *src;
        var typeText = Marshal.PtrToStringUTF8((nint)typestr);
        return RunOnMainThread<byte>(_ => {
            try {
                if (string.IsNullOrWhiteSpace(typeText) || !_objectTree!.TryGetTreeEntry(typeText, out var type) ||
                    type == _objectTree.Root)
                    return 0; // istype(x, null) is false

                using var dreamValue = ValueFromDreamApi(value);
                return DreamOps.IsType(dreamValue, new DreamValue(type)) ? (byte)1 : (byte)0;
            } catch (Exception e) {
                return SetLastError(e.Message);
            }
        });
    }

    /** byondapi.h comment (516.1674):
     * Gets the last error from a failed call
     * If the buffer isn't big enough, it will be filled as far as it can be, and includes a trailing null.
     * @param buf char array, allocated by caller (can be null if querying length)
     * @param buflen Pointer to length of array in bytes; receives the string length (including trailing null)
     * @return True on success; false if array is not big enough
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Byond_LastErrorBuf(byte* buf, uint* buflen) {
        if (buflen == null)
            return 0;

        var utf8 = Encoding.UTF8.GetBytes(_lastError);
        var needed = (uint)utf8.Length + 1;
        var room = *buflen;
        *buflen = needed;
        if (buf == null || room == 0)
            return 0;

        var copy = (int)Math.Min((uint)utf8.Length, room - 1);
        utf8.AsSpan(0, copy).CopyTo(new Span<byte>(buf, copy));
        buf[copy] = 0;
        return room >= needed ? (byte)1 : (byte)0;
    }

    /** byondapi.h comment:
     * Sets the last error string to a copy of the input
     * NULL is treated as an empty string
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Byond_SetLastError(byte* err) {
        _lastError = err == null ? string.Empty : Marshal.PtrToStringUTF8((nint)err) ?? string.Empty;
    }

    /** byondapi.h comment:
     * Creates a list (referenced) with a given length. Equivalent to new /list(len).
     * Blocks if not on the main thread.
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Byond_CreateListLen(CByondValue* result, uint len) {
        if (result == null)
            return SetLastError("result argument was a null pointer");

        return RunOnMainThread<byte>(_ => {
            try {
                *result = GiveReference(new DreamValue(NewSizedList([len], 0)));
                return 1;
            } catch (Exception e) {
                return SetLastError(e.Message);
            }
        });
    }

    /** byondapi.h comment:
     * Creates a multi-dimensional list (referenced) with a given size. Equivalent to new/list(sizes[0],sizes[1],...).
     * Blocks if not on the main thread.
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Byond_CreateDimensionalList(CByondValue* result, uint* sizes, uint dimension) {
        if (result == null)
            return SetLastError("result argument was a null pointer");
        if (dimension > 0 && sizes == null)
            return SetLastError("sizes argument was a null pointer");

        var sizeArray = new uint[dimension];
        for (var i = 0; i < dimension; i++)
            sizeArray[i] = sizes[i];

        return RunOnMainThread<byte>(_ => {
            try {
                *result = GiveReference(new DreamValue(NewSizedList(sizeArray, 0)));
                return 1;
            } catch (Exception e) {
                return SetLastError(e.Message);
            }
        });
    }

    /// <summary>new /list(sizes[depth], sizes[depth + 1], ...): each item of a level is a new list of the next</summary>
    private static DreamList NewSizedList(uint[] sizes, int depth) {
        var list = _objectTree!.CreateList();
        if (depth >= sizes.Length)
            return list;

        for (var i = 0u; i < sizes[depth]; i++) {
            if (depth + 1 < sizes.Length)
                list.AddValue(new DreamValue(NewSizedList(sizes, depth + 1)));
            else
                list.AddValue(DreamValue.Null);
        }

        return list;
    }

    /** byondapi.h comment:
     * Removes items from a list
     * Note: Unlike in DM, if one of the items to remove is a list itself, this will treat it as an item instead of looking at the list's contents.
     * This call will never fail. It will simply return 0 if nothing was removed.
     * Blocks if not on the main thread.
     * @return Number of items removed
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Byond_ListRemove(CByondValue* loc, CByondValue* items, uint count) {
        if (loc == null || (items == null && count > 0))
            return 0;

        var listRef = *loc;
        var toRemove = new CByondValue[count];
        for (var i = 0; i < count; i++)
            toRemove[i] = items[i];

        return RunOnMainThread<uint>(_ => {
            try {
                using var listValue = ValueFromDreamApi(listRef);
                if (!listValue.TryGetValueAsDreamList(out var list))
                    return 0;

                var removed = 0u;
                foreach (var item in toRemove) {
                    using var value = ValueFromDreamApi(item);
                    var before = list.GetLength();
                    list.RemoveValue(value);
                    if (list.GetLength() < before)
                        removed++;
                }

                return removed;
            } catch (Exception e) {
                SetLastError(e.Message);
                return 0;
            }
        });
    }

    /** byondapi.h comment:
     * Returns from a byond,await: call
     * Blocks if not on the main thread.
     * @return True on success; false if the waiting proc doesn't exist
     */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Byond_Return(CByondValue* waitingProc, CByondValue* retval) {
        // OpenDream does not run byond,await: calls yet, so no proc can be waiting
        return SetLastError("no waiting proc: byond,await: calls are not supported");
    }

    /// <summary>
    /// Byondapi's own reference count of each object, as BYOND keeps one apart from its own: a library can take
    /// back only the references it was given. A DecRef past that changes nothing.
    /// </summary>
    private static readonly Dictionary<DreamObject, int> ApiReferences = new();

    /// <summary>A result the library owns (516.1674: results are referenced): one more reference, the library's</summary>
    private static CByondValue GiveReference(DreamValue value) {
        if (value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null) {
            dreamObject.IncRef();
            CollectionsMarshal.GetValueRefOrAddDefault(ApiReferences, dreamObject, out _)++;
        }

        return ValueToByondApi(value);
    }

    private static void ApiIncRef(DreamObject dreamObject) {
        dreamObject.IncRef();
        CollectionsMarshal.GetValueRefOrAddDefault(ApiReferences, dreamObject, out _)++;
    }

    /// <summary>Takes back one of the library's references; none to take back changes nothing</summary>
    private static void ApiDecRef(DreamObject dreamObject) {
        ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(ApiReferences, dreamObject);
        if (Unsafe.IsNullRef(ref count))
            return;

        if (--count <= 0)
            ApiReferences.Remove(dreamObject);
        dreamObject.DecRef();
    }
}
