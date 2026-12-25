using System.Diagnostics;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Memory;

/// <summary>
/// Goes over all objects a little each tick and gives back what they don't use: room for more items in lists, lists
/// that are empty and only in one var, contents and overlays lists nobody holds. Lists with the same content, and
/// objects with the same vars, share their storage until one is changed. Nothing a game can see changes.
/// </summary>
public sealed class MemoryPacker(DreamRefManager refs) {
    /// <summary>The last list, assoc table and object seen by hash. Of fixed size: a twin that has been pushed out is missed.</summary>
    internal sealed class Seen {
        private const int Bits = 17;
        private readonly DreamList?[] _items = new DreamList?[1 << Bits];
        private readonly AssocTable?[] _assocs = new AssocTable?[1 << Bits];
        private readonly DreamObject?[] _vars = new DreamObject?[1 << Bits];

        public int SharedItems, SharedAssocs, DroppedLists, SharedVars, SharedLooks;

        private readonly DreamObject?[] _slots = new DreamObject?[1 << Bits];

        /// <summary>By which vars are set, whatever to</summary>
        public ref DreamObject? FindSlots(ReadOnlySpan<int> slots) {
            var hash = slots.Length;
            foreach (var slot in slots)
                hash = hash * 31 + slot;
            return ref _slots[(uint)hash * 0x9E3779B1u >> 32 - Bits];
        }

        public ref DreamObject? FindVars(ReadOnlySpan<int> slots, ReadOnlySpan<DreamValue> values) {
            var hash = 0;
            for (var i = 0; i < slots.Length; i++)
                hash = HashCode.Combine(hash, slots[i], values[i].SameHash());
            return ref _vars[(uint)hash * 0x9E3779B1u >> 32 - Bits];
        }

        private readonly DreamObjectImage?[] _looks = new DreamObjectImage?[1 << Bits];

        public ref DreamObjectImage? FindLook(OpenDreamShared.Dream.MutableAppearance look) =>
            ref _looks[(uint)look.GetHashCode() * 0x9E3779B1u >> 32 - Bits];

        public ref DreamList? FindItems(ReadOnlySpan<DreamValue> items) {
            var hash = items.Length;
            // A few of them do, the rest is compared
            var step = Math.Max(1, items.Length / 16);
            for (var i = 0; i < items.Length; i += step)
                hash = HashCode.Combine(hash, items[i].SameHash());
            return ref _items[(uint)hash * 0x9E3779B1u >> 32 - Bits];
        }

        public ref AssocTable? FindAssoc(AssocTable table) =>
            ref _assocs[(uint)table.SameHash() * 0x9E3779B1u >> 32 - Bits];
    }

    private IEnumerator<DreamObject>? _objects;
    private Seen? _seen;
    private long _nextPass, _passEnd, _passTicks;
    private int _objectsAtLastPass;

    public int Passes { get; private set; }

    /// <summary>Ten seconds after a pass over what still is about all there is: the world isn't being set up any more</summary>
    public bool Settled => _objects == null && Stopwatch.GetElapsedTime(_passEnd).TotalSeconds > 10 &&
                           refs.TotalCount < _objectsAtLastPass + _objectsAtLastPass / 16;

    /// <summary>What the last whole pass did</summary>
    public (int SharedItems, int SharedAssocs, int DroppedLists, int SharedVars, int SharedLooks, double Ms) LastPass { get; private set; }

    /// <summary>Works for about this long. Passes are minutes apart, sooner when many objects were made.</summary>
    public void Work(TimeSpan time) {
        var start = Stopwatch.GetTimestamp();
        if (_objects == null) {
            if (start < _nextPass && refs.TotalCount < _objectsAtLastPass + _objectsAtLastPass / 8 + 100_000)
                return;

            _seen = new Seen();
            _objects = refs.EnumerateAll().GetEnumerator();
        }

        var end = start + (long)(time.TotalSeconds * Stopwatch.Frequency);
        do {
            for (var i = 0; i < 32; i++) {
                if (!_objects.MoveNext()) {
                    _passTicks += Stopwatch.GetTimestamp() - start;
                    EndPass();
                    return;
                }

                PackOne(_objects.Current, _seen!);
            }
        } while (Stopwatch.GetTimestamp() < end);

        _passTicks += Stopwatch.GetTimestamp() - start;
    }

    private void EndPass() {
        LastPass = (_seen!.SharedItems, _seen.SharedAssocs, _seen.DroppedLists, _seen.SharedVars, _seen.SharedLooks, _passTicks * 1000.0 / Stopwatch.Frequency);
        Passes++;
        _passTicks = 0;
        _objects = null;
        _seen = null;
        _objectsAtLastPass = refs.TotalCount;
        _passEnd = Stopwatch.GetTimestamp();
        _nextPass = _passEnd + 300 * Stopwatch.Frequency;
    }

    /// <summary>A whole pass now, for tests</summary>
    public void PackAll() {
        _objects = null;
        _nextPass = 0;
        Work(TimeSpan.FromHours(1));
    }

    private static void PackOne(DreamObject obj, Seen seen) {
        if (obj is not DreamList list)
            seen.DroppedLists += obj.PackVars(seen) + obj.DropIdleLists();
        else if (list.GetType() == typeof(DreamList))
            list.Pack(seen);
        if (obj is DreamAssocList assocList)
            assocList.Pack();
        else if (obj is DreamObjectImage image)
            image.PackLook(seen);
    }
}
