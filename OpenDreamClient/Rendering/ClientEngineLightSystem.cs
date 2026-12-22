using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Counts the engine light states the client applies (test probe: an animated light needs none a frame), and tells
/// the light's kept source lists when a light changed, came, went or moved (DreamViewOverlay.LightGatherVersion)
/// </summary>
public sealed partial class ClientEngineLightSystem : EntitySystem {
    [Dependency] private SharedTransformSystem _transform = default!;

    public static int StatesApplied;

    private EntityQuery<DreamLightComponent> _lightQuery;

    public override void Initialize() {
        _lightQuery = GetEntityQuery<DreamLightComponent>();
        SubscribeLocalEvent<DreamLightComponent, AfterAutoHandleStateEvent>((_, _, _) => {
            StatesApplied++;
            DreamViewOverlay.LightGatherVersion++;
        });
        SubscribeLocalEvent<DreamLightComponent, ComponentStartup>((_, _, _) => DreamViewOverlay.LightGatherVersion++);
        SubscribeLocalEvent<DreamLightComponent, ComponentShutdown>((_, _, _) => DreamViewOverlay.LightGatherVersion++);
        // A sprite on a light's holder changes where the light is taken from (its logical place)
        SubscribeLocalEvent<DMISpriteComponent, ComponentStartup>((uid, _, _) => {
            if (HoldsStaticLight(Transform(uid)))
                DreamViewOverlay.LightGatherVersion++;
        });
        _transform.OnGlobalMoveEvent += OnMove;
    }

    public override void Shutdown() {
        _transform.OnGlobalMoveEvent -= OnMove;
    }

    private void OnMove(ref MoveEvent args) {
        if (_lightQuery.TryGetComponent(args.Sender, out var light) && !light.Dynamic ||
            HoldsStaticLight(args.Component))
            DreamViewOverlay.LightGatherVersion++;
    }

    /// <summary>A child is a light that is not dynamic (the gather takes its place from its holder)</summary>
    private bool HoldsStaticLight(TransformComponent xform) {
        if (xform.ChildCount == 0)
            return false;
        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child)) {
            if (_lightQuery.TryGetComponent(child, out var light) && !light.Dynamic)
                return true;
        }

        return false;
    }
}
