using System.Globalization;
using Robust.Client.Graphics;
using Robust.Shared.ContentPack;
using Robust.Shared.IoC;
using Robust.Shared.Utility;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Interface;

// winshot and winfilm: a window's own drawn image (UI, browsers, maps), read back from the GPU. The harness puts it
// in the window's OS frame. An OS capture is black while the screen is locked (HARNESS-12).
internal static partial class TestProbeHook {
    private static string? _filmId;
    private static IClydeWindow? _filmWindow;
    private static double _filmMs;
    private static int _filmQueued, _filmGot, _filmKept;
    private static Image<Rgb24>? _filmLast;
    private static readonly System.Diagnostics.Stopwatch FilmClock = new();
    private static readonly List<string> FilmIndex = new();

    /// <summary>"": the main window. "=TITLE": the largest shown other window with this title (may be empty)</summary>
    private static IClydeWindow? WindowOf(IClyde clyde, string which) {
        if (which.Length == 0)
            return clyde.MainWindow;
        var title = which.StartsWith('=') ? which.Substring(1) : which;
        IClydeWindow? best = null;
        foreach (var window in clyde.AllWindows) {
            if (window == clyde.MainWindow || window.IsDisposed || !window.IsVisible || window.Title != title)
                continue;
            if (best == null || window.Size.X * window.Size.Y > best.Size.X * best.Size.Y)
                best = window;
        }

        return best;
    }

    /// <summary>winshot [TITLE]: the window's next drawn image into winshot.bmp</summary>
    private static void WinShot(IResourceManager resources, ResPath root, string id, string title) {
        var clyde = IoCManager.Resolve<IClyde>();
        if (WindowOf(clyde, title) is not { } window) {
            Write(resources, root, id, Error($"no client window '{title}'"));
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        clyde.ScreenshotWindow(window, image => {
            var file = root / "winshot.bmp";
            using (var stream = resources.UserData.OpenWrite(file))
                image.SaveAsBmp(stream);
            Write(resources, root, id, new() {
                ["w"] = image.Width, ["h"] = image.Height, ["file"] = "winshot.bmp", ["title"] = window.Title,
                ["main"] = window == clyde.MainWindow, ["ms"] = clock.Elapsed.TotalMilliseconds
            });
            image.Dispose();
        });
    }

    /// <summary>winfilm MS [TITLE]: each frame's image for MS ms into winfilm/; a frame the same as the one before
    /// is only listed in index.txt ("ms same", else "ms file")</summary>
    private static void WinFilm(IResourceManager resources, ResPath root, string id, double ms, string title) {
        var clyde = IoCManager.Resolve<IClyde>();
        if (WindowOf(clyde, title) is not { } window) {
            Write(resources, root, id, Error($"no client window '{title}'"));
            return;
        }

        var dir = root / "winfilm";
        if (resources.UserData.Exists(dir)) {
            foreach (var file in resources.UserData.DirectoryEntries(dir))
                resources.UserData.Delete(dir / file);
        }

        resources.UserData.CreateDir(dir);
        _filmLast?.Dispose();
        _filmLast = null;
        FilmIndex.Clear();
        _filmQueued = _filmGot = _filmKept = 0;
        _filmMs = ms;
        _filmWindow = window;
        _filmId = id;
        FilmClock.Restart();
    }

    private static void FilmFrame(IResourceManager resources, ResPath root) {
        var clyde = IoCManager.Resolve<IClyde>();
        var ms = FilmClock.Elapsed.TotalMilliseconds;
        if (ms < _filmMs && _filmWindow is { IsDisposed: false } window) {
            _filmQueued++;
            var stamp = ((int) ms).ToString("D6", CultureInfo.InvariantCulture);
            var filmId = _filmId;
            clyde.ScreenshotWindow(window, image => {
                if (filmId != _filmId) {
                    image.Dispose();
                    return;
                }

                _filmGot++;
                if (_filmLast != null && _filmLast.Width == image.Width && _filmLast.Height == image.Height &&
                    _filmLast.GetPixelSpan().SequenceEqual(image.GetPixelSpan())) {
                    FilmIndex.Add($"{stamp} same");
                    image.Dispose();
                    return;
                }

                using (var stream = resources.UserData.OpenWrite(root / "winfilm" / $"{stamp}.bmp"))
                    image.SaveAsBmp(stream);
                FilmIndex.Add($"{stamp} {stamp}.bmp");
                _filmKept++;
                _filmLast?.Dispose();
                _filmLast = image;
            });
            return;
        }

        if (_filmGot < _filmQueued && ms < _filmMs + 2000)
            return;

        using (var writer = resources.UserData.OpenWriteText(root / "winfilm" / "index.txt"))
            writer.Write(string.Join('\n', FilmIndex) + "\n");
        Write(resources, root, _filmId!, new() {
            ["frames"] = _filmGot, ["kept"] = _filmKept, ["ms"] = ms
        });
        _filmLast?.Dispose();
        _filmLast = null;
        _filmWindow = null;
        _filmId = null;
    }
}
