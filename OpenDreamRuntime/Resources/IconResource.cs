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

    /// <summary>Data with a name and no file, such as an icon read from a savefile</summary>
    public static IconResource Named(int id, byte[] data, string resourcePath) {
        var resource = new IconResource(id, (string?)null, resourcePath);
        resource.SetData(data);
        return resource;
    }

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

    /// <summary>
    /// A made icon whose PNG is encoded when something first needs the bytes (a client, a file, md5()). Most made
    /// icons are only shown as appearances; the encode at make time was most of fcopy_rsc() and image(icon).
    /// </summary>
    public IconResource(int id, Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi, Func<byte[]> encode) :
        base(id, null, null) {
        _texture = texture;
        _dmi = dmi;
        _encode = encode;
    }

    private Func<byte[]>? _encode;
    private byte[]? _encoded;
    private readonly object _encodeLock = new();

    // Clients' resource requests and preloads can ask from other threads
    protected override byte[]? MakeData() {
        if (_encode == null)
            return _encoded;

        lock (_encodeLock) {
            if (_encode != null) {
                _encoded = _encode();
                _encode = null;
            }

            return _encoded;
        }
    }

    public override bool HasData => _encode != null || _encoded != null || base.HasData;
}
