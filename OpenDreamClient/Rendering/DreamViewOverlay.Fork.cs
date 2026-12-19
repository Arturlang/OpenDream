namespace OpenDreamClient.Rendering;

/// <summary>GPU timer sections (display.gpu_stats) need our engine fork; the launcher build leaves this file out</summary>
internal sealed partial class DreamViewOverlay {
    partial void ReadGpuTags() {
        GpuTags = _configManager.GetCVar(Robust.Shared.CVars.DisplayGpuStats) > 0;
    }
}
