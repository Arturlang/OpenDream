using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

/// <summary>Counts the engine light states the client applies (test probe: an animated light needs none a frame)</summary>
public sealed class ClientEngineLightSystem : EntitySystem {
    public static int StatesApplied;

    public override void Initialize() {
        SubscribeLocalEvent<DreamLightComponent, AfterAutoHandleStateEvent>((_, _, _) => StatesApplied++);
    }
}
