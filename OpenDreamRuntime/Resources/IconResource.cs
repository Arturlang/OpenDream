using System.IO;
using System.Threading;
using OpenDreamShared.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamRuntime.Resources;

public sealed class IconResource : DreamResource {
    /// <summary>
    /// The pixels, decoded on first use. An icon whose bytes are known can drop them again: the decoded icons
    /// that can be decoded again are kept up to <see cref="BudgetBytes"/>, the least recently used go first.
    /// They were 500 MB on a /tg/ server, kept for good.
    /// </summary>
    public Image<Rgba32> Texture {
        get {
            var texture = _texture;
            if (texture != null) {
                if (_lruNode != null)
                    Touch(this);
                return texture;
            }

            texture = Image.Load<Rgba32>(PixelData);
            Interlocked.Increment(ref _decodes);
            if (_decodedBefore)
                Interlocked.Increment(ref _redecodes);
            _decodedBefore = true;
            _texture = texture;
            Track(this);
            return texture;
        }
    }

    public DMIParser.ParsedDMIDescription DMI => _dmi ??= DMIParser.ParseDMI(new MemoryStream(PixelData));

    /// <summary>
    /// The bytes this icon's states and pixels come from, kept from their first read. As in BYOND, icon(file) holds
    /// what the file was: tg's spritesheets make icon("data/spritesheets/x.png") and then delete the file. The pixels
    /// are decoded from these bytes, also again after the budget dropped them.
    /// </summary>
    private byte[] PixelData => _pixelData ??= ResourceData ?? throw new InvalidOperationException("Icon resource has no data");

    private byte[]? _pixelData;
    private Image<Rgba32>? _texture;
    private DMIParser.ParsedDMIDescription? _dmi;
    private bool _decodedBefore;
    private LinkedListNode<IconResource>? _lruNode;
    private long _textureBytes;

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
        _decodedBefore = true;
        Track(this);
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
        _decodedBefore = true;
        lock (NotEncoded) {
            var bytes = (long)texture.Width * texture.Height * 4;
            NotEncoded.Enqueue((this, bytes));
            _notEncodedBytes += bytes;
        }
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
                // Its PNG is known now: its pixels can be dropped and decoded again
                Track(this);
            }

            return _encoded;
        }
    }

    public override (long Data, long Pixels) HeldBytes {
        get {
            var data = base.HeldBytes.Data + (_encoded?.Length ?? 0);
            // Most often the same array as the data
            if (data == 0)
                data = _pixelData?.Length ?? 0;
            return (data, _texture is { } texture ? texture.Width * texture.Height * 4L : 0);
        }
    }

    public override bool HasData => _encode != null || _encoded != null || base.HasData;

    /// <summary>The file was edited: its bytes, states and pixels are read again on next use</summary>
    public override void FileChanged() {
        if (FilePath == null)
            return;

        base.FileChanged();
        lock (LruLock) {
            if (_lruNode != null) {
                Lru.Remove(_lruNode);
                _lruNode = null;
                _heldBytes -= _textureBytes;
            }
        }

        _pixelData = null;
        _texture = null;
        _dmi = null;
    }

    #region Decoded pixels kept

    // Made icons with no PNG yet, oldest first. Some have got theirs since.
    private static readonly Queue<(IconResource Icon, long Bytes)> NotEncoded = new();
    private static long _notEncodedBytes;
    private static int _encoding;

    /// <summary>
    /// Encodes the oldest made icons on another thread while they hold more pixels than the budget, so that those can
    /// be dropped too: some games make thousands of icons at start (300 MB of pixels) and never read them again.
    /// </summary>
    public static void EncodeOld() {
        if (Volatile.Read(ref _notEncodedBytes) <= BudgetBytes || Interlocked.Exchange(ref _encoding, 1) != 0)
            return;

        System.Threading.Tasks.Task.Run(static () => {
            try {
                while (true) {
                    IconResource icon;
                    lock (NotEncoded) {
                        if (_notEncodedBytes <= BudgetBytes || !NotEncoded.TryDequeue(out var oldest))
                            return;
                        icon = oldest.Icon;
                        _notEncodedBytes -= oldest.Bytes;
                    }

                    icon.MakeData();
                }
            } finally {
                Volatile.Write(ref _encoding, 0);
            }
        });
    }

    private static readonly object LruLock = new();
    private static readonly LinkedList<IconResource> Lru = new(); // most recently used first
    private static long _heldBytes, _decodes, _redecodes;

    /// <summary>opendream.icon_pixels_budget_mb, set by the resource manager</summary>
    public static long BudgetBytes = 64L << 20;

    /// <summary>Icons decoded, and how many of them were decoded before (dropped for the budget)</summary>
    public static (long Decodes, long Again, long HeldBytes) Counters => (_decodes, _redecodes, _heldBytes);

    private static void Track(IconResource icon) {
        // Only an icon whose bytes are known can be decoded again. Others (made icons with no PNG yet, pixels-only
        // icons) keep their pixels.
        if (icon.Id < 0 || icon._encode != null || icon._texture is not { } texture)
            return;

        lock (LruLock) {
            if (icon._lruNode != null)
                return;

            icon._textureBytes = (long)texture.Width * texture.Height * 4;
            icon._lruNode = Lru.AddFirst(icon);
            _heldBytes += icon._textureBytes;
            while (_heldBytes > BudgetBytes && Lru.Last is { } last && last.Value != icon) {
                var old = last.Value;
                Lru.RemoveLast();
                old._lruNode = null;
                old._texture = null;
                _heldBytes -= old._textureBytes;
            }
        }
    }

    private static void Touch(IconResource icon) {
        // The frames of one icon read its pixels one after another: no lock while it is already the newest
        if (Lru.First == icon._lruNode)
            return;

        lock (LruLock) {
            var node = icon._lruNode;
            if (node == null || node == Lru.First)
                return;

            Lru.Remove(node);
            Lru.AddFirst(node);
        }
    }

    #endregion
}
