using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Invalidates the overlay's cached light lookups and sources when a light, or anything holding one, changes or moves
/// </summary>
public sealed partial class ClientEngineLightSystem : EntitySystem {
    [Dependency] private SharedTransformSystem _transform = default!;

    public static int StatesApplied;

    /// <summary>Ignore moving holders, to test that the verify mode catches it (test probe)</summary>
    public static bool BreakHolderMoves;

    private EntityQuery<DreamLightComponent> _lightQuery;
    private EntityQuery<TransformComponent> _xformQuery;

    // Everything holding a light, with its flags for Changed(). Stale entries only cost an extra invalidation.
    private readonly Dictionary<EntityUid, byte> _holders = new();
    private const int MaxHolders = 16384;
    private int _holderLimit = MaxHolders;

    public override void Initialize() {
        _lightQuery = GetEntityQuery<DreamLightComponent>();
        _xformQuery = GetEntityQuery<TransformComponent>();
        SubscribeLocalEvent<DreamLightComponent, AfterAutoHandleStateEvent>((uid, light, _) => {
            StatesApplied++;
            AddChain(uid, Flags(light));
            Changed(3);
        });
        SubscribeLocalEvent<DreamLightComponent, ComponentStartup>((uid, light, _) => {
            AddChain(uid, Flags(light));
            Changed(3);
        });
        SubscribeLocalEvent<DreamLightComponent, ComponentShutdown>((_, _, _) => Changed(3));
        // The holder's sprite affects where the light is cast from
        SubscribeLocalEvent<DMISpriteComponent, ComponentStartup>((uid, _, _) => {
            if (_holders.TryGetValue(uid, out var flags))
                Changed(flags);
        });
        _transform.OnGlobalMoveEvent += OnMove;
    }

    public override void Shutdown() {
        _transform.OnGlobalMoveEvent -= OnMove;
    }

    private static byte Flags(DreamLightComponent light) => light.Dynamic ? (byte)1 : (byte)3;

    private static void Changed(byte flags) {
        if ((flags & 1) != 0)
            DreamViewOverlay.LightLookupVersion++;
        if ((flags & 2) != 0)
            DreamViewOverlay.LightGatherVersion++;
    }

    private void OnMove(ref MoveEvent args) {
        byte flags = 0;
        if (_lightQuery.TryGetComponent(args.Sender, out var light))
            flags = Flags(light);
        if (_holders.TryGetValue(args.Sender, out var held) && !BreakHolderMoves)
            flags |= held;
        if (flags == 0)
            return;
        Changed(flags);
        // The new parents are now holding this light too
        if (args.ParentChanged)
            AddChain(args.Sender, flags);
    }

    /// <summary>Adds the flags to every parent of the entity</summary>
    private void AddChain(EntityUid uid, byte flags) {
        if (_holders.Count > _holderLimit) {
            Rebuild();
            _holderLimit = Math.Max(MaxHolders, 2 * _holders.Count);
        }

        if (!_xformQuery.TryGetComponent(uid, out var xform))
            return;
        var parent = xform.ParentUid;
        while (parent.IsValid() && parent != xform.MapUid) {
            _holders.TryGetValue(parent, out var had);
            _holders[parent] = (byte)(had | flags);
            if (!_xformQuery.TryGetComponent(parent, out var parentXform))
                break;
            parent = parentXform.ParentUid;
        }
    }

    private void Rebuild() {
        _holders.Clear();
        var lights = EntityQueryEnumerator<DreamLightComponent, TransformComponent>();
        while (lights.MoveNext(out var uid, out var light, out var xform)) {
            var flags = Flags(light);
            var parent = xform.ParentUid;
            while (parent.IsValid() && parent != xform.MapUid) {
                _holders.TryGetValue(parent, out var had);
                _holders[parent] = (byte)(had | flags);
                if (!_xformQuery.TryGetComponent(parent, out var parentXform))
                    break;
                parent = parentXform.ParentUid;
            }
        }
    }
}
