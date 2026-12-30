using System.Globalization;
using System.IO;
using System.Text;
using OpenDreamShared;
using Robust.Client.UserInterface;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Interface;

internal sealed partial class DreamInterfaceManager {
    /// <summary>.screenshot asks where to save the picture, .screenshot auto uses the screenshots folder</summary>
    public void SaveScreenshot(bool openDialog) {
        if (!openDialog) {
            DefaultMap?.Viewport.Screenshot(img => {
                try {
                    BugReporter.Note($"Screenshot saved to {SaveToScreenshotFolder(img)}");
                } catch (Exception e) {
                    _sawmill.Error($"Failed to save a screenshot: {e}");
                    BugReporter.Note("The screenshot couldn't be saved. See the client log.");
                }
            });
            return;
        }

        // ReSharper disable once AsyncVoidLambda
        DefaultMap?.Viewport.Screenshot(async img => {
            var filters = new FileDialogFilters(new FileDialogFilters.Group("png"));
            var tuple = await _fileDialogManager.SaveFile(filters);
            if (tuple == null)
                return;

            await using var file = tuple.Value.fileStream;
            await img.SaveAsPngAsync(file);
        });
    }

    /// <summary>Saves as "World name 2026-12-31 235959.png" like BYOND does, and returns the path</summary>
    private string SaveToScreenshotFolder(Image<Rgba32> image) {
        var userData = _resourceManager.UserData;
        var dir = new ResPath(_cfg.GetCVar(OpenDreamCVars.ScreenshotDir)).ToRootedPath();
        userData.CreateDir(dir);

        var name = new StringBuilder();
        foreach (var c in WorldName) {
            if (name.Length == 100)
                break;
            name.Append(char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '_' : c);
        }

        var stem = $"{name} {DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)}".Trim();
        var path = dir / $"{stem}.png";
        for (var n = 2; userData.Exists(path); n++)
            path = dir / $"{stem} ({n}).png";

        using (var file = userData.OpenWrite(path))
            image.SaveAsPng(file);

        var relative = path.ToRelativePath().ToString();
        if (userData.RootDir is not { } root) // The engine hides this on the client because it contains the OS user name
            return relative;
        if (root.Contains('\\'))
            return root.TrimEnd('\\') + '\\' + relative.Replace('/', '\\');
        return root.TrimEnd('/') + '/' + relative;
    }
}
