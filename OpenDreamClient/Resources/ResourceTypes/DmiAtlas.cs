using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Resources.ResourceTypes;

/// <summary>
/// Texture pages that hold the sheets of many icon files (PERF-14). Sprites of different files on one page draw in one
/// batch; a texture for each file was a new batch at nearly each sprite. A sheet gets one transparent texel round it.
/// Rows of sheets of about one height (shelves). Space of a file loaded again is not used again (rare).
/// </summary>
internal static class DmiAtlas {
    public const int PageSize = 4096;
    public const int MaxSheet = 2048;

    private sealed class Shelf(int y, int height) {
        public readonly int Y = y;
        public readonly int Height = height;
        public int X;
    }

    private sealed class Page(OwnedTexture texture) {
        public readonly OwnedTexture Texture = texture;
        public readonly List<Shelf> Shelves = new();
        public int NextY;
    }

    private static readonly List<Page> Pages = new();
    private static Rgba32[]? _clear;

    /// <summary>For the test probe: pages made, sheets placed, texels of sheets placed</summary>
    public static long PagesMade, SheetsPlaced, TexelsPlaced, SheetsApart;

    /// <summary>The page and the sheet's top left on it, or null: the sheet is too large</summary>
    public static (Texture Page, Vector2i TopLeft)? Place(IClyde clyde, Image<Rgba32> image) {
        if (image.Width > MaxSheet || image.Height > MaxSheet) {
            SheetsApart++;
            return null;
        }

        var w = image.Width + 2;
        var h = image.Height + 2;
        foreach (var page in Pages) {
            if (TryPlace(page, w, h, out var at))
                return Upload(page, image, at);
        }

        // Not set texels of a blank texture are not defined. Only a sheet and its ring are ever sampled: the ring is
        // cleared with the sheet (Upload). Clearing the whole page was 64 MB of uploads in one frame (PERF-44).
        var made = new Page(clyde.CreateBlankTexture<Rgba32>(new Vector2i(PageSize, PageSize), $"DMI atlas {Pages.Count}",
            new TextureLoadParameters { Srgb = false }));
        Pages.Add(made);
        PagesMade++;
        TryPlace(made, w, h, out var first);
        return Upload(made, image, first);
    }

    private static (Texture, Vector2i) Upload(Page page, Image<Rgba32> image, Vector2i at) {
        var topLeft = at + new Vector2i(1, 1);
        page.Texture.SetSubImage(topLeft, image);
        // The transparent ring round the sheet (linear sampling at its edge reads it)
        var w = image.Width + 2;
        var h = image.Height + 2;
        _clear ??= new Rgba32[MaxSheet + 2];
        page.Texture.SetSubImage<Rgba32>(at, new Vector2i(w, 1), _clear.AsSpan(0, w));
        page.Texture.SetSubImage<Rgba32>(at + new Vector2i(0, h - 1), new Vector2i(w, 1), _clear.AsSpan(0, w));
        page.Texture.SetSubImage<Rgba32>(at + new Vector2i(0, 1), new Vector2i(1, h - 2), _clear.AsSpan(0, h - 2));
        page.Texture.SetSubImage<Rgba32>(at + new Vector2i(w - 1, 1), new Vector2i(1, h - 2), _clear.AsSpan(0, h - 2));
        SheetsPlaced++;
        TexelsPlaced += (long)image.Width * image.Height;
        return (page.Texture, topLeft);
    }

    private static bool TryPlace(Page page, int w, int h, out Vector2i at) {
        // The lowest shelf that fits it and is not much taller
        Shelf? best = null;
        foreach (var shelf in page.Shelves) {
            if (shelf.Height >= h && shelf.Height <= h * 3 / 2 + 2 && PageSize - shelf.X >= w &&
                (best == null || shelf.Height < best.Height))
                best = shelf;
        }

        if (best == null && PageSize - page.NextY >= h) {
            best = new Shelf(page.NextY, h);
            page.Shelves.Add(best);
            page.NextY += h;
        }

        if (best == null) {
            at = default;
            return false;
        }

        at = new Vector2i(best.X, best.Y);
        best.X += w;
        return true;
    }
}
