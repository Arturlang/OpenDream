using System.IO;
// ReSharper disable once RedundantUsingDirective
using System.Runtime.CompilerServices;
using System.Text;
using OpenDreamShared.Dream;
namespace OpenDreamRuntime.Resources;

[Virtual]
public class DreamResource(int id, string? filePath, string? resourcePath) {
    public readonly string? ResourcePath = resourcePath;
    public readonly int Id = id;

    /// <summary>The file on disk, resolved from the game's root (not the process working directory)</summary>
    public string? FilePath => filePath;

    /// <summary>Only exists in the cache, like fcopy_rsc() copies and uploads. Never use its name as a path.</summary>
    public bool OnlyInCache => filePath == null && ResourcePath != null;

    public byte[]? ResourceData {
        get {
            if (_resourceDataBacking == null && File.Exists(filePath)) {
                // A join reads icons on another thread (ServerAppearanceSystem)
                lock (_readLock) {
                    if (_resourceDataBacking == null) {
                        NoteRead();
                        _resourceDataBacking = ReadFileShared(filePath);

                        #if TOOLS
                        _tracyMemoryId?.ReleaseMemory();
                        _tracyMemoryId = Profiler.BeginMemoryZone((ulong)(Unsafe.SizeOf<DreamResource>() + (_resourceDataBacking?.Length ?? 0)), "resource");
                        #endif
                    }
                }
            }

            return _resourceDataBacking ?? MakeData();
        }
        private set {
            #if TOOLS
            _tracyMemoryId?.ReleaseMemory();
            _tracyMemoryId = Profiler.BeginMemoryZone((ulong)(Unsafe.SizeOf<DreamResource>() + (value?.Length ?? 0)), "resource");
            #endif

            _resourceDataBacking = value;
        }
    }

    private byte[]? _resourceDataBacking;
    private readonly object _readLock = new();

    // The file's write time and length when it was last read or hashed (0: never). A hot reload reads a file that
    // differs in either again. Not "newer than": a copy keeps the source's older write time.
    private long _readStampTicks;
    private long _readStampLength;

    public bool WasRead => _readStampTicks != 0;

    public void NoteRead() {
        if (filePath == null)
            return;
        try {
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return;
            _readStampLength = info.Length;
            _readStampTicks = info.LastWriteTimeUtc.Ticks;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Being written: no stamp, the next read takes one
        }
    }

    /// <summary>The file on disk is not the one last read (another write time or length)</summary>
    public bool FileDiffersFromRead() {
        if (filePath == null || _readStampTicks == 0)
            return false;
        var info = new FileInfo(filePath);
        return info.Exists && (info.LastWriteTimeUtc.Ticks != _readStampTicks || info.Length != _readStampLength);
    }

    /// <summary>The data, read from the file if not held, and not kept: a preload does not keep all files in memory</summary>
    public byte[]? ReadDataUnheld() {
        if (_resourceDataBacking != null)
            return _resourceDataBacking;
        if (!File.Exists(filePath))
            return MakeData();
        NoteRead();
        return ReadFileShared(filePath);
    }

    /// <summary>
    /// Reads all of a file while other processes can still write it. A game's logger keeps its log files open
    /// for write; File.ReadAllBytes then fails (MISC-9), BYOND reads them.
    /// </summary>
    public static byte[] ReadFileShared(string path) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // The length can change while we read: read to the end, not to the length seen at open
        using var data = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0);
        stream.CopyTo(data);
        // Length as at open: the buffer itself, not a copy (preloads read every file: PERF-12)
        var buffer = data.GetBuffer();
        return buffer.Length == data.Length ? buffer : data.ToArray();
    }

    /// <summary>
    /// <see cref="ReadFileShared"/> into a buffer of ArrayPool&lt;byte&gt;.Shared, at least length long; the caller returns
    /// it. Null if the file grew while read (read it again whole).
    /// </summary>
    public static byte[]? ReadFileRented(string path, out int length) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        var size = (int)Math.Min(stream.Length, int.MaxValue - 1);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(size + 1);
        length = 0;
        int read;
        while ((read = stream.Read(buffer, length, buffer.Length - length)) > 0) {
            length += read;
            if (length == buffer.Length) {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                return null;
            }
        }

        return buffer;
    }

    /// <summary>Copies a file while other processes can still write it (see <see cref="ReadFileShared"/>)</summary>
    public static void CopyFileShared(string source, string destination) {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    /// <summary>Data that is made when it is first needed (a made icon's PNG). Null for other resources.</summary>
    protected virtual byte[]? MakeData() => null;

    /// <summary>The data is in memory (read from the file or made)</summary>
    public bool DataHeld => _resourceDataBacking != null;

    /// <summary>Bytes of its data in memory now, and of its decoded pixels. Reads and makes nothing.</summary>
    public virtual (long Data, long Pixels) HeldBytes => (_resourceDataBacking?.Length ?? 0, 0);

    /// <summary>True when the resource has data or can make it, without reading or making it</summary>
    public virtual bool HasData => ResourceData != null;

    #if TOOLS
    private ProfilerMemory? _tracyMemoryId;
    #endif

    public DreamResource(int id, byte[] data) : this(id, null, null) {
        ResourceData = data;
    }

    protected void SetData(byte[] data) => ResourceData = data;

    /// <summary>A cache entry with the name of a file: it keeps this data when the file changes or goes</summary>
    public static DreamResource CacheCopy(int id, byte[] data, string? resourcePath) {
        return new DreamResource(id, null, resourcePath) { ResourceData = data };
    }

    /// <summary>
    /// Invalidates any caching this resource may have, causing it to be re-read from disk.
    /// Calling this alone will not update what clients are holding.
    /// </summary>
    public void ReloadFromDisk() {
        _resourceDataBacking = null;
    }

    /// <summary>The file was edited (hot reload): everything read from it is read again</summary>
    public virtual void FileChanged() {
        NoteRead();
        ReloadFromDisk();
    }

    public virtual string? ReadAsString() {
        if (ResourceData == null) return null;

        string resourceString = Encoding.UTF8.GetString(ResourceData);

        resourceString = resourceString.Replace("\r\n", "\n");
        return resourceString;
    }

    /// <summary>
    /// file2text(): a plain file is read from disk each time, as in BYOND. Another program (TGMC's rust_g logger)
    /// can have written it since the last read.
    /// </summary>
    public string? ReadAsByondTextFromDisk() {
        if (GetType() == typeof(DreamResource) && FilePath != null)
            ReloadFromDisk();

        return ReadAsByondText();
    }

    /// <summary>
    /// The text file2text() gives: up to the first NUL byte, without a UTF-8 byte order mark, with bytes that are not
    /// valid UTF-8 read as Windows-1252. "\r\n" is "\n", and other "\r" characters are left out.
    /// </summary>
    public string? ReadAsByondText() {
        if (ResourceData == null)
            return null;

        ReadOnlySpan<byte> bytes = ResourceData;
        int nul = bytes.IndexOf((byte)0);
        if (nul >= 0)
            bytes = bytes[..nul];
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            bytes = bytes[3..];

        return OpenDreamRuntime.Procs.Native.ByondUrl.DecodeBytes(bytes.ToArray()).Replace("\r\n", "\n").Replace("\r", "");
    }

    public void Clear() {
        if (string.IsNullOrEmpty(filePath))
            return;

        CreateDirectory();
        File.WriteAllText(filePath, string.Empty);
    }

    public virtual void Output(DreamValue value) {
        if (ResourcePath == null)
            throw new Exception("Cannot write to resource without a path");
        if (OnlyInCache) // Not an error in BYOND
            return;

        // Numbers are written as text. Lists and other objects write nothing.
        string? text;
        if (value.IsNull) {
            text = string.Empty;
        } else if (value.Type is DreamValue.DreamValueType.Float or DreamValue.DreamValueType.DreamType) {
            text = value.Stringify();
        } else if (!value.TryGetValueAsString(out text)) {
            if (value.Type is DreamValue.DreamValueType.DreamObject or DreamValue.DreamValueType.DreamResource)
                return;
            throw new DMException($"Invalid output operation '{ResourcePath}' << {value}");
        }

        // Prune any remaining formatting
        text = StringFormatDecoder.RemoveFormatting(text);

        CreateDirectory();
        File.AppendAllText(ResourcePath, text.Replace("\n", "\r\n") + "\r\n");
        _resourceDataBacking = null;
    }

    private void CreateDirectory() {
        if (filePath == null)
            return;

        string? directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory))
            return;

        Directory.CreateDirectory(directory);
    }

    public override string ToString() {
        return $"'{ResourcePath}'";
    }
}
