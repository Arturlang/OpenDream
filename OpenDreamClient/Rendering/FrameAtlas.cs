using Robust.Client.Graphics;
using Robust.Shared.Graphics;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Render target pages cut in slots of one frame size, for icon frames that are drawn once and kept (colour
/// frames). Sprites with frames on one page draw in one batch; each frame in its own target was a texture change
/// (a new draw batch) for each sprite (PERF-14). A slot has one transparent texel row and column round it.
/// </summary>
/// <param name="filtered">The pages are read bilinear</param>
internal sealed class FrameAtlas(IClyde clyde, bool filtered = false) {
    public const int PageSize = 1024;
    public const int MaxFrame = 256;

    public sealed class Page(IRenderTexture target, Vector2i slot, int columns) {
        public readonly IRenderTexture Target = target;
        public readonly Vector2i Slot = slot;
        public readonly int Columns = columns;
        public readonly Stack<int> Free = new();
        public int Used;
        /// <summary>Cleared to transparent (before its first frame is drawn)</summary>
        public bool Cleared;
    }

    public sealed class Slot(Page page, int index, AtlasTexture texture, Vector2 position) {
        public readonly Page Page = page;
        public readonly int Index = index;
        public readonly AtlasTexture Texture = texture;
        /// <summary>Top left of the frame in the page, pixels from the top</summary>
        public readonly Vector2 Position = position;
    }

    private readonly Dictionary<Vector2i, List<Page>> _pages = new();

    /// <summary>Pages made since start, for the test probe</summary>
    public static long PagesMade;

    /// <summary>The textures of all pages (to tell an atlas frame from an icon file's)</summary>
    public static readonly HashSet<Texture> PageTextures = new(ReferenceEqualityComparer.Instance);

    /// <summary>A free slot for a frame of this size; null if the frame is too large</summary>
    public Slot? Rent(Vector2i size) {
        if (size.X <= 0 || size.Y <= 0 || size.X > MaxFrame || size.Y > MaxFrame)
            return null;

        if (!_pages.TryGetValue(size, out var pages)) {
            pages = new List<Page>();
            _pages.Add(size, pages);
        }

        Page? page = null;
        foreach (var p in pages) {
            if (p.Free.Count > 0) {
                page = p;
                break;
            }
        }

        if (page == null) {
            var slot = size + new Vector2i(2, 2);
            var columns = PageSize / slot.X;
            var rows = PageSize / slot.Y;
            page = new Page(clyde.CreateRenderTarget(new Vector2i(PageSize, PageSize), new(RenderTargetColorFormat.Rgba8),
                filtered ? new TextureSampleParameters { Filter = true } : null, $"Frame atlas {size.X}x{size.Y}"), slot, columns);
            for (var i = columns * rows - 1; i >= 0; i--)
                page.Free.Push(i);
            pages.Add(page);
            PageTextures.Add(page.Target.Texture);
            PagesMade++;
        }

        var index = page.Free.Pop();
        page.Used++;
        var x = (index % page.Columns) * page.Slot.X + 1;
        var y = (index / page.Columns) * page.Slot.Y + 1;
        var texture = new AtlasTexture(page.Target.Texture, new UIBox2(x, y, x + size.X, y + size.Y));
        return new Slot(page, index, texture, new Vector2(x, y));
    }

    public void Return(Slot slot) {
        slot.Page.Free.Push(slot.Index);
        slot.Page.Used--;
    }

    /// <summary>Pages with no frame in use go (all are free after a clear)</summary>
    public void FreeEmptyPages() {
        foreach (var pages in _pages.Values) {
            for (var i = pages.Count - 1; i >= 0; i--) {
                if (pages[i].Used > 0)
                    continue;
                PageTextures.Remove(pages[i].Target.Texture);
                pages[i].Target.Dispose();
                pages.RemoveAt(i);
            }
        }
    }
}
