using System.IO;
using OpenDreamShared.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamRuntime.Resources;

public sealed class IconResource : DreamResource {
    public Image<Rgba32> Texture => _texture ??= Image.Load<Rgba32>(ResourceData ?? throw new InvalidOperationException("Icon resource has no data"));
    public DMIParser.ParsedDMIDescription DMI => _dmi ??= DMIParser.ParseDMI(new MemoryStream(ResourceData ?? throw new InvalidOperationException("Icon resource has no data")));

    private Image<Rgba32>? _texture;
    private DMIParser.ParsedDMIDescription? _dmi;

    public IconResource(int id, string? filePath, string? resourcePath) : base(id, filePath, resourcePath) { }

    public IconResource(int id, byte[] data) : base(id, data) { }

    /// <summary>Pixels only: not registered, no id and no data. For the server's own icon work (blend sources,
    /// GetPixel, transforms), which reads Texture and DMI. See DreamIcon.GeneratePixels().</summary>
    public IconResource(Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi) : base(-1, null, null) {
        _texture = texture;
        _dmi = dmi;
    }

    public IconResource(int id, byte[] data, Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi) :
        base(id, data) {
        _texture = texture;
        _dmi = dmi;
    }
}
