using System.Text;
using OpenDreamClient.Interface.Controls.UI;
using OpenDreamClient.Interface.Prompts;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;

namespace OpenDreamClient.Interface;

// The test probe, prompt test hook and perf overlay need fork engine members and are not in the launcher build.
// These keep the counters and calls the rest of the client makes into them; nothing reads them.

internal static class TestProbeHook {
    public static int FramesDrawn, Connects, FramesWaitingAppearance, FramesNoScreen;
    public static int EarlySourceReads, ForeignSourceReads, FramesForeignSource;
    public static string? LastNoScreen, LastForeignSource;
    public static float LastMapTurn, DrawnUp;
    public static bool CameraEasing;
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> JsReplies = new();

    public static void FrameUpdate(float deltaSeconds, IConfigurationManager cfg, IResourceManager resources,
        IDreamInterfaceManager interfaceManager, IOverlayManager overlayManager, IEntitySystemManager systems) { }
}

internal static class PromptTestHook {
    public static void Register(PromptWindow prompt) { }
    public static void Unregister(PromptWindow prompt) { }
    public static void FrameUpdate(float deltaSeconds, IConfigurationManager cfg, IResourceManager resources) { }
    public static void AppendString(StringBuilder json, string key, string? value) { }
}

internal sealed class PerfDisplay {
    public const string MenuId = "opendream_perf";
    public static PerfDisplay? Instance => null;
    public static bool Active => false;

    public PerfDisplay(IDreamInterfaceManager manager) { }

    public static string LevelId(int level) => MenuId + "_" + level;

    public Dictionary<string, object?> Describe() => new();

    public void MapDrawn(ScalingViewport viewport, DrawingHandleScreen handle, UIBox2i drawBox, long start) { }
}
