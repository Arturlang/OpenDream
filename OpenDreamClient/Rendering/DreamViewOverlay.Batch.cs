using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

// PERF-14: what the textures of drawn sprites are, and how often the next sprite has another one (probe "texkinds")
internal sealed partial class DreamViewOverlay {
    public static bool TexKindWanted;
    public static readonly Dictionary<string, long> TexKinds = new();
    private static Texture? _lastBaseTexture;

    private static Texture BaseOf(Texture t) => t is AtlasTexture atlas ? atlas.SourceTexture : t;

    private static void CountTexKind(RendererMetaData meta, Texture frame, Texture unsmoothed, bool keepTogether) {
        string kind;
        if (keepTogether)
            kind = "kt";
        else if (meta.Maptext != null)
            kind = "maptext";
        else if (meta.IsPlaneMaster)
            kind = "plane";
        else if (meta.HasRenderSource)
            kind = "relay";
        else if (unsmoothed is AtlasTexture dmiFrame && !FrameAtlas.PageTextures.Contains(dmiFrame.SourceTexture))
            kind = "dmi";
        else if (meta.FrameIsShared)
            kind = "color";
        else
            kind = "filtered";

        if (!ReferenceEquals(frame, unsmoothed))
            kind += "+smooth";

        var baseTexture = BaseOf(frame);
        Add("sprites " + kind, 1);
        if (!ReferenceEquals(baseTexture, _lastBaseTexture))
            Add("change to " + kind, 1);
        _lastBaseTexture = baseTexture;
    }

    private static void Add(string key, long n) {
        TexKinds[key] = TexKinds.GetValueOrDefault(key) + n;
    }

    public static void ResetTexKinds() {
        TexKinds.Clear();
        _lastBaseTexture = null;
    }
}
