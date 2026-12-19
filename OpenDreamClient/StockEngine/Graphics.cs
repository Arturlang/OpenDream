using Robust.Client.Graphics;

namespace OpenDreamClient.StockEngine;

/// <summary>GPU sections, frame stats and font synthesis of our engine fork</summary>
public static class StockGraphics {
    extension(IClyde clyde) {
        public void GpuSection(string? tag) { }

        public string SystemDescription => "official engine";

        public ClydeFrameStats GetFrameStats(bool reset) => default;
    }
}

/// <summary>Frame counters of the fork; all zero here</summary>
public struct ClydeFrameStats {
    public long SubmitTicks;
}

/// <summary>Bold and italic made from a regular face. Here maptext bold and italic use the regular face.</summary>
[Flags]
public enum FontSynthesis : byte {
    None = 0,
    Bold = 1,
    Oblique = 2,
}
