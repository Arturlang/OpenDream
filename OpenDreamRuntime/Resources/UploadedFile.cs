using System.IO;
using System.Linq;
using System.Security.Cryptography;
using OpenDreamShared.Dream;
using OpenDreamShared.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamRuntime.Resources;

/// <summary>A validated file from a player</summary>
public sealed class UploadedFile {
    private const int MaxNameLength = 128;
    private const long MaxIconPixels = 8192 * 4096;

    private static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL"];

    public readonly byte[] Data;
    public readonly string Hash;
    public readonly bool IsIcon;

    private UploadedFile(byte[] data, bool isIcon) {
        Data = data;
        Hash = Convert.ToHexString(SHA256.HashData(data));
        IsIcon = isIcon;
    }

    /// <summary>
    /// The file's name without folders or invalid characters. Games use it in paths and in chat.
    /// </summary>
    public static string CleanName(string name) {
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        name = StringFormatDecoder.RemoveFormatting(name);
        name = string.Concat(name.Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c)));
        if (name.Length > MaxNameLength) {
            var extension = Path.GetExtension(name);
            if (extension.Length > 16)
                extension = string.Empty;
            name = name[..(MaxNameLength - extension.Length)] + extension;
        }

        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length == 0)
            return "file";

        // Windows treats these as devices, no matter the extension
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        var isPort = stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
        return isPort || ReservedNames.Contains(stem) ? "_" + name : name;
    }

    /// <summary>
    /// Can be called from any thread. Like in BYOND, the data decides whether it's an icon, not the name. It's decoded
    /// here so a broken image never reaches the clients.
    /// </summary>
    public static UploadedFile Read(byte[] data, DreamValueType types) {
        try {
            var info = Image.Identify(data);
            if ((long)info.Width * info.Height > MaxIconPixels)
                return new UploadedFile(data, false);

            using var image = Image.Load<Rgba32>(data);
            if (info.Metadata.DecodedImageFormat?.Name is "PNG" or "BMP") {
                DMIParser.ParseDMI(new MemoryStream(data));
                return new UploadedFile(data, true);
            }

            // Only PNG and BMP icons are supported, so convert other pictures picked as an icon to PNG
            if ((types & DreamValueType.Icon) == 0 || (types & DreamValueType.File) != 0)
                return new UploadedFile(data, false);

            while (image.Frames.Count > 1)
                image.Frames.RemoveFrame(image.Frames.Count - 1);
            using var png = new MemoryStream();
            image.SaveAsPng(png);
            return new UploadedFile(png.ToArray(), true);
        } catch (Exception) {
            return new UploadedFile(data, false);
        }
    }
}
