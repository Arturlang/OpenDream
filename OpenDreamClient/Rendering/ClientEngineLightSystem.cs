using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Counts the engine light states the client applies (test probe: an animated light needs none a frame), and tells
/// the light's kept lookups and source lists when a light changed, came, went or moved, or anything that holds one at
/// any depth moved (DreamViewOverlay.LightLookupVersion, LightGatherVersion)
/// </summary>
public sealed partial class ClientEngineLightSystem : EntitySystem {
    [Dependency] private SharedTransformSystem _transform = default!;

    public static int StatesApplied;

    /// <summary>Test probe "lightlookup break on": a holder's move is not told (shows the verify finds it)</summary>
    public static bool BreakHolderMoves;

    private EntityQuery<DreamLightComponent> _lightQuery;
    private EntityQuery<TransformComponent> _xformQuery;

    // Entities with a light under them (any depth): 1 any light, 2 one that is not dynamic. Only added to (a holder
    // that let go of its light is told once too often, never too few times); cleared when it grows large.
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
        // A sprite on a light's holder changes where the light is taken from (its logical place)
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
        // Its new holders hold what it holds
        if (args.ParentChanged)
            AddChain(args.Sender, flags);
    }

    /// <summary>Every entity above uid, up to its map, holds flags</summary>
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
