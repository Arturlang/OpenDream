using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared;
using OpenDreamShared.Network.Messages;
using OpenDreamShared.Resources;
using Robust.Server.ServerStatus;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Utility;
using SpaceWizards.Sodium;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamRuntime.Resources;

public sealed partial class DreamResourceManager {
    [Dependency] private IServerNetManager _netManager = default!;
    [Dependency] private IStatusHost _statusHost = default!;
    [Dependency] private IDependencyCollection _dependencyCollection = default!;
    [Dependency] private ISerializationManager _serializationManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    public string RootPath { get; private set; } = default!;
    public DMFResource? InterfaceFile { get; private set; }

    /// <summary>Savefiles are written in BYOND's binary format (cvar opendream.savefile_byond_format)</summary>
    public bool SavefileByondFormat => _cfg.GetCVar(OpenDreamCVars.SavefileByondFormat);

    private DreamAczProvider _aczProvider = default!;
    private readonly List<DreamResource> _resourceCache = new();
    private readonly Dictionary<string, int> _resourcePathToId = new();
    private readonly Dictionary<string, IconResource> _md5ToGeneratedIcon = new();
    // Generated icons by a hash of their atlas pixels and description. The icon's pixels are read to compare, and
    // decoded again if they were dropped: the cache does not hold them.
    private readonly Dictionary<ulong, (IconResource Icon, string Description)> _pixelsToGeneratedIcon = new();
    private readonly Dictionary<(string, string), DreamResource> _cacheCopies = new();
    private readonly Dictionary<(string Name, string Hash), DreamResource> _uploads = new();
    private readonly Dictionary<string, string[]> _listingCache = new();
    private readonly List<string> _queuedResourceLoads = new();

    private ISawmill _sawmill = default!;

    public void PreInitialize() {
        // Icon files can come from players: no decoders that no icon needs
        ImageFormats.RestrictToGameFormats();
        // Before any image is loaded. ImageSharp's pool kept up to 1/8 of RAM of freed 4 MB blocks; the server's
        // images are few and kept (see IconResource.BudgetBytes). Server process only: the client is another one.
        SixLabors.ImageSharp.Configuration.Default.MemoryAllocator = SixLabors.ImageSharp.Memory.MemoryAllocator.Create(
            new SixLabors.ImageSharp.Memory.MemoryAllocatorOptions {
                MaximumPoolSizeMegabytes = Math.Max(0, _cfg.GetCVar(OpenDreamCVars.ImagePoolMb))
            });
        IconResource.BudgetBytes = Math.Max(0, _cfg.GetCVar(OpenDreamCVars.IconPixelsBudgetMb)) * 1024L * 1024L;
        _sawmill = Logger.GetSawmill("opendream.res");
        _netManager.RegisterNetMessage<MsgRequestResource>(RxRequestResource);
        _netManager.RegisterNetMessage<MsgResource>();
        _netManager.RegisterNetMessage<MsgResourceHash>();
        _netManager.RegisterNetMessage<MsgResourceHashes>();
        _netManager.RegisterNetMessage<MsgPreloadResources>(RxPreloadResources);
        _netManager.RegisterNetMessage<MsgNotifyResourceUpdate>();
    }

    public void Initialize(string rootPath, string[] resources, string? interfaceFile) {
        _resourceCache.Clear();
        _resourcePathToId.Clear();
        _listingCache.Clear();
        // Made icons of an earlier world have ids of its cache
        _recipeToGeneratedIcon.Clear();
        _pixelsToGeneratedIcon.Clear();
        _md5ToGeneratedIcon.Clear();
        _cacheCopies.Clear();
        _uploads.Clear();

        // An empty resource path is the console
        _resourceCache.Add(new ConsoleOutputResource());
        _resourcePathToId.Add(string.Empty, 0);

        RootPath = rootPath;

        // Used to ensure external DLL calls see a consistent current directory.
        Directory.SetCurrentDirectory(RootPath);

        _sawmill.Debug($"Resource root path set to {RootPath}");

        resources = resources.Select(resource => NormalizeResourcePath(resource)!).ToArray();
        interfaceFile = NormalizeResourcePath(interfaceFile);

        // Immediately build list of resources from rsc.
        for (var i = 0; i < resources.Length; i++) {
            var resource = resources[i];
            var loaded = LoadResource(resource);
            // Resource IDs must be consistent with the ordering, or else packaged resources will mismatch.
            // First resource is the hardcoded console resource
            DebugTools.Assert(loaded.Id == i + 1, "Resource IDs not consistent!");
        }

        // Hashed on another thread from the files, so the data of unused resources does not stay in memory.
        var files = new List<DreamResource>();
        foreach (var resource in _resourceCache) {
            if (resource is IconResource && resource.FilePath != null)
                files.Add(resource);
        }

        foreach (var resource in _resourceCache) {
            if (resource is not IconResource && resource.FilePath != null)
                files.Add(resource);
        }

        _liveHashes = Task.Run(() => HashFiles(files));

        _aczProvider = new DreamAczProvider(_dependencyCollection, rootPath, resources);
        _statusHost.SetMagicAczProvider(_aczProvider);
        _statusHost.SetFullHybridAczProvider(_aczProvider);

        if (!string.IsNullOrWhiteSpace(interfaceFile)) {
            if (DoesFileExist(interfaceFile))
                InterfaceFile = (DMFResource)LoadResource(interfaceFile);
            else
                throw new FileNotFoundException("Interface DMF not found at " + Path.Join(rootPath, interfaceFile));
        }
    }

    /// <summary>If a file or directory is at the path. "" and "." are the game directory, and a final "/" is ignored.</summary>
    public bool DoesFileExist(string resourcePath) {
        if (resourcePath is "" or "." or "./")
            return true;

        resourcePath = NormalizeResourcePath(resourcePath.TrimEnd('/', '\\'))!;
        var filePath = GetFilePath(resourcePath);
        return File.Exists(filePath) || Directory.Exists(filePath);
    }

    public DreamResource LoadResource(string resourcePath) {
        return LoadResource(resourcePath, preserveResourcePath: false);
    }

    public DreamResource LoadResource(string resourcePath, bool preserveResourcePath) {
        var normalizedResourcePath = NormalizeResourcePath(resourcePath)!;
        var cachePath = preserveResourcePath ? resourcePath : normalizedResourcePath;
        DreamResource resource;
        int resourceId;

        DreamResource GetResource() {
            var filePath = GetFilePath(normalizedResourcePath);
            var storedResourcePath = preserveResourcePath ? resourcePath : normalizedResourcePath;

            // Create a new type of resource based on its extension
            switch (Path.GetExtension(normalizedResourcePath)) {
                case ".dmf":
                    resource = new DMFResource(resourceId, filePath, storedResourcePath, _serializationManager);
                    break;
                case ".dmi":
                case ".png":
                case ".bmp":
                    resource = new IconResource(resourceId, filePath, storedResourcePath);
                    break;
                case ".jpg":
                case ".rsi": // RT-specific, not in BYOND
                case ".gif":
                    // TODO implement other icon file types
                    goto default;

                default:
                    resource = new DreamResource(resourceId, filePath, storedResourcePath);
                    break;
            }

            return resource;
        }

        if (_resourcePathToId.TryGetValue(cachePath, out resourceId)) {
            resource = _resourceCache[resourceId];
        } else {
            resourceId = _resourceCache.Count;
            resource = GetResource();
            _resourceCache.Add(resource);
            _resourcePathToId.Add(cachePath, resourceId);
        }

        ProcessQueuedResourceLoads();
        return resource;
    }

    /// <summary>Resources whose file is not the one read or hashed (write time or length): a hot reload reads them again</summary>
    public List<DreamResource> HotReloadChangedResources() {
        var changed = new List<DreamResource>();
        foreach (var resource in _resourceCache) {
            // Never read nor hashed: no client has it, the next use reads the file
            if (resource.FilePath == null || !resource.WasRead)
                continue;
            try {
                if (resource.FileDiffersFromRead())
                    changed.Add(resource);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Being written: the next reload sees it
            }
        }

        return changed;
    }

    public void QueueResourceLoad(string resourcePath) {
        _queuedResourceLoads.Add(NormalizeResourcePath(resourcePath)!);
    }

    public void ProcessQueuedResourceLoads() {
        while(_queuedResourceLoads.Any()) {
            LoadResource(_queuedResourceLoads.Pop());
        }
    }

    public bool TryLoadResource(int resourceId, [NotNullWhen(true)] out DreamResource? resource) {
        if (resourceId >= 0 && resourceId < _resourceCache.Count) {
            resource = _resourceCache[resourceId];
            return true;
        }

        resource = null;
        return false;
    }

    public bool TryLoadResource(string resourcePathOrRef, [NotNullWhen(true)] out DreamResource? resource) {
        resource = null;

        if (TryParseResourceRef(resourcePathOrRef, out var resourceId))
            return TryLoadResource(resourceId, out resource);

        resourcePathOrRef = NormalizeResourcePath(resourcePathOrRef)!;
        return _resourcePathToId.TryGetValue(resourcePathOrRef, out var pathResourceId) && TryLoadResource(pathResourceId, out resource);
    }

    private static bool TryParseResourceRef(string resourcePathOrRef, out int resourceId) {
        resourceId = 0;

        if (!resourcePathOrRef.StartsWith('[') || !resourcePathOrRef.EndsWith(']'))
            return false;

        var refText = resourcePathOrRef[1..^1];
        if (!refText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(refText[2..], System.Globalization.NumberStyles.HexNumber, null, out var refValue))
            return false;

        var refType = (RefType)(refValue & DreamRefManager.RefTypeMask);
        if (refType is not (RefType.DreamResourceIcon or RefType.DreamResource))
            return false;

        resourceId = (int)(refValue & DreamRefManager.RefIdMask);
        return true;
    }

    public bool TryLoadIcon(DreamValue value, [NotNullWhen(true)] out IconResource? icon) {
        if (value.TryGetValueAsDreamObject<DreamObjectIcon>(out var iconObj)) {
            icon = iconObj.Icon.GenerateDMI();
            return true;
        }

        DreamResource? resource;

        if (value.TryGetValueAsString(out var resourcePath)) {
            resource = LoadResource(resourcePath);
        } else {
            value.TryGetValueAsDreamResource(out resource);
        }

        if (resource is IconResource iconResource) {
            icon = iconResource;
            return true;
        }

        icon = null;
        return false;
    }

    /// <summary>
    /// Dynamically create a new generic resource that clients can use
    /// </summary>
    /// <param name="data">The resource's data</param>
    public DreamResource CreateResource(byte[] data) {
        int resourceId = _resourceCache.Count;
        DreamResource resource = new DreamResource(resourceId, data);

        _resourceCache.Add(resource);
        _aczProvider.AddResource(resourceId, data);
        return resource;
    }

    /// <summary>Data with a name and no file on disk ("[f]" gives the name), as a file read from a savefile</summary>
    public DreamResource CreateNamedResource(byte[] data, string name, bool icon) {
        int resourceId = _resourceCache.Count;
        DreamResource resource = icon ? IconResource.Named(resourceId, data, name) : DreamResource.CacheCopy(resourceId, data, name);
        _resourceCache.Add(resource);
        _aczProvider.AddResource(resourceId, data);
        return resource;
    }

    /// <summary>Adds a file from a player, or finds it if it was uploaded before. It's kept until the world restarts.</summary>
    public DreamResource AddUpload(UploadedFile file, string name) {
        if (_uploads.TryGetValue((name, file.Hash), out var known))
            return known;

        // Don't add it to the client package, a large upload would cause a rebuild. Clients request it when they need it.
        var resource = file.IsIcon
            ? IconResource.Named(_resourceCache.Count, file.Data, name)
            : DreamResource.CacheCopy(_resourceCache.Count, file.Data, name);
        _resourceCache.Add(resource);
        _uploads[(name, file.Hash)] = resource;
        return resource;
    }

    /// <summary>
    /// fcopy_rsc() of a file: a cache entry with the file's name and its data now.
    /// Later changes to the file (fdel, text2file) do not change it, as in BYOND.
    /// </summary>
    public DreamResource? CopyFileToCache(string resourcePath) {
        var source = LoadResource(resourcePath);
        var data = source.ReadDataUnheld();
        if (data == null)
            return null;

        var key = (source.ResourcePath ?? resourcePath, CalculateMd5(data));
        if (_cacheCopies.TryGetValue(key, out var existing))
            return existing;

        var resource = DreamResource.CacheCopy(_resourceCache.Count, data, source.ResourcePath);
        _resourceCache.Add(resource);
        _aczProvider.AddResource(resource.Id, data);
        _cacheCopies[key] = resource;
        return resource;
    }

    /// <summary>
    /// Dynamically create a new icon resource that clients can use
    /// </summary>
    /// <param name="data">The resource's data</param>
    /// <param name="texture">The image texture</param>
    /// <param name="dmi">The image's DMI information, assumed to be equal to what's in the data argument</param>
    private readonly Dictionary<DreamIcon.IconRecipe, IconResource> _recipeToGeneratedIcon = new();

    /// <summary>The icon resource made before from the same file and operations (see DreamIcon.Recipe)</summary>
    public bool TryGetIconByRecipe(DreamIcon.IconRecipe recipe, [NotNullWhen(true)] out IconResource? icon) =>
        _recipeToGeneratedIcon.TryGetValue(recipe, out icon);

    public void AddIconRecipe(DreamIcon.IconRecipe recipe, IconResource icon) => _recipeToGeneratedIcon[recipe] = icon;

    /// <summary>
    /// The icon resource made before from the same atlas pixels and description, if any. The same pixels and
    /// description give the same PNG, so this is the resource that the PNG's md5 would find, with no PNG made.
    /// </summary>
    public bool TryGetGeneratedIcon(Image<Rgba32> texture, string description, out ulong pixelKey,
        [NotNullWhen(true)] out IconResource? icon) {
        icon = null;
        pixelKey = 0;
        if (!texture.DangerousTryGetSinglePixelMemory(out var memory))
            return false;

        var bytes = MemoryMarshal.AsBytes(memory.Span);
        pixelKey = PixelKey(bytes, texture.Width, description);
        if (!_pixelsToGeneratedIcon.TryGetValue(pixelKey, out var known) || known.Description != description)
            return false;
        var knownTexture = known.Icon.Texture;
        if (knownTexture.Width != texture.Width || knownTexture.Height != texture.Height ||
            !knownTexture.DangerousTryGetSinglePixelMemory(out var knownMemory) ||
            !MemoryMarshal.AsBytes(knownMemory.Span).SequenceEqual(bytes))
            return false;

        icon = known.Icon;
        return true;
    }

    private static ulong PixelKey(ReadOnlySpan<byte> bytes, int width, string description) {
        ulong hash = 14695981039346656037UL ^ (ulong)width ^ ((ulong)(uint)description.GetHashCode() << 32);
        var words = MemoryMarshal.Cast<byte, ulong>(bytes);
        foreach (var word in words)
            hash = BitOperations.RotateLeft((hash ^ word) * 0x9E3779B97F4A7C15UL, 31);
        for (int i = words.Length * 8; i < bytes.Length; i++)
            hash = (hash ^ bytes[i]) * 1099511628211UL;

        return hash;
    }

    /// <summary>
    /// A made icon with a new id now and its PNG made when first needed. Only for an icon found by its pixels
    /// (<paramref name="pixelKey"/> not 0): equal icons then share the resource with no PNG compare.
    /// </summary>
    public IconResource CreateLazyIconResource(Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi, ulong pixelKey,
        string description, Func<byte[]> encode) {
        var resource = new IconResource(_resourceCache.Count, texture, dmi, encode);
        _resourceCache.Add(resource);
        _pixelsToGeneratedIcon[pixelKey] = (resource, description);
        _aczProvider.AddLazyResource(resource.Id, () => resource.ResourceData!, texture.Width * texture.Height);
        return resource;
    }

    /// <summary>A generated icon: as the other overload, and kept for <see cref="TryGetGeneratedIcon"/></summary>
    public IconResource CreateIconResource(byte[] data, Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi,
        ulong pixelKey, string description) {
        var resource = CreateIconResource(data, texture, dmi);
        if (pixelKey != 0)
            _pixelsToGeneratedIcon[pixelKey] = (resource, description);

        return resource;
    }

    public IconResource CreateIconResource(byte[] data, Image<Rgba32> texture, DMIParser.ParsedDMIDescription dmi) {
        var resourceId = _resourceCache.Count;
        var md5 = CalculateMd5(data);
        if (_md5ToGeneratedIcon.TryGetValue(md5, out var possibleDuplicate) && possibleDuplicate.ResourceData != null) {
            if (data.SequenceEqual(possibleDuplicate.ResourceData))
                return possibleDuplicate;
        }

        IconResource resource = new IconResource(resourceId, data, texture, dmi);
        _resourceCache.Add(resource);
        _md5ToGeneratedIcon[md5] = resource; // Would override in the case of collisions, but whatever
        _aczProvider.AddResource(resourceId, data);
        return resource;
    }

    /// <summary>
    /// Dynamically create a new icon resource that clients can use
    /// </summary>
    /// <param name="data">The resource's data</param>
    public IconResource CreateIconResource(byte[] data) {
        var resourceId = _resourceCache.Count;
        var md5 = CalculateMd5(data);
        if (_md5ToGeneratedIcon.TryGetValue(md5, out var possibleDuplicate) && possibleDuplicate.ResourceData != null) {
            if (data.SequenceEqual(possibleDuplicate.ResourceData))
                return possibleDuplicate;
        }

        IconResource resource = new IconResource(resourceId, data);
        _resourceCache.Add(resource);
        _md5ToGeneratedIcon[md5] = resource;  // Would override in the case of collisions, but whatever
        _aczProvider.AddResource(resourceId, data);
        return resource;
    }

    /// <summary>The resource files a client keeps on disk: ids, sizes, and hashes one after the other</summary>
    private Task<(int[] Ids, int[] Sizes, byte[] Hashes)> _liveHashes =
        Task.FromResult((Array.Empty<int>(), Array.Empty<int>(), Array.Empty<byte>()));

    private (int[], int[], byte[]) HashFiles(List<DreamResource> files) {
        var ids = new List<int>();
        var sizes = new List<int>();
        using var hashes = new MemoryStream();
        var lengths = new Dictionary<DreamResource, long>();
        foreach (var resource in files) {
            var info = new FileInfo(resource.FilePath!);
            if (info is { Exists: true, Length: > 0 })
                lengths[resource] = info.Length;
        }

        // This is also the order of the preload. Small files are most of the files but only a tenth of the data, and each
        // missing one costs a round trip.
        foreach (var resource in files.Where(lengths.ContainsKey).OrderBy(r => lengths[r] >= MsgResourceHash.MinCachedSize)) {
            var id = resource.Id;
            var file = resource.FilePath!;
            try {
                resource.NoteRead();
                var data = DreamResource.ReadFileShared(file);
                hashes.Write(CryptoGenericHashBlake2B.Hash(MsgResourceHash.HashLength, data, ReadOnlySpan<byte>.Empty));
                ids.Add(id);
                sizes.Add(data.Length);
            } catch (IOException e) {
                _sawmill.Warning($"Could not hash {file}: {e.Message}");
            }
        }

        return (ids.ToArray(), sizes.ToArray(), hashes.ToArray());
    }

    /// <summary>
    /// At connect: the client deletes the files in its disk cache that no server uses, and asks for the ones it does
    /// not have (<see cref="MsgPreloadResources"/>)
    /// </summary>
    public void SendLiveHashes(INetChannel channel) {
        // The hashes aren't ready right after startup. UpdatePreloads sends them later.
        if (!_liveHashes.IsCompleted) {
            _waitForHashes.Add(channel);
            return;
        }

        var (ids, sizes, hashes) = LiveHashes();
        channel.SendMessage(new MsgResourceHashes {
            Ids = ids, Sizes = sizes, Hashes = hashes,
            PreloadRate = PreloadRate
        });
    }

    private readonly List<INetChannel> _waitForHashes = new();

    /// <summary>False if the game sets client.preload_rsc to 0. Files are then only sent when they're first used.</summary>
    public bool ClientsPreload { get; set; } = true;

    private int PreloadRate => ClientsPreload ? Math.Max(0, _cfg.GetCVar(OpenDreamCVars.PreloadRate)) : 0;

    // The listed files each client is missing, once it has told us
    private readonly Dictionary<INetChannel, HashSet<int>> _lacks = new();

    private readonly PreloadScheduler<INetChannel> _preloads = new();
    private long _preloadLastTicks = System.Diagnostics.Stopwatch.GetTimestamp();

    private void RxPreloadResources(MsgPreloadResources message) {
        if (PreloadRate <= 0 || !_liveHashes.IsCompleted)
            return;

        var (liveIds, liveSizes, _) = LiveHashes();
        var sizes = new Dictionary<int, int>(liveIds.Length);
        for (var i = 0; i < liveIds.Length; i++)
            sizes[liveIds[i]] = liveSizes[i];

        var files = new List<(int, int)>();
        var made = new List<(int, int)>();
        foreach (var id in message.Ids) {
            if (sizes.TryGetValue(id, out var size))
                files.Add((id, size));
            else if (_hashes.TryGetValue(id, out var known)) // Made at runtime, its hash was sent separately
                made.Add((id, known.Data.Length));
        }

        // Only the first message is about the list
        _lacks.TryAdd(message.MsgChannel, files.Select(file => file.Item1).ToHashSet());
        var count = _preloads.Start(message.MsgChannel, made, true) + _preloads.Start(message.MsgChannel, files);
        _sawmill.Debug($"Preload for {message.MsgChannel}: {count} files");
    }

    /// <summary>
    /// Each tick: sends each client the next preload files that its share of the rate allows
    /// (opendream.preload_rate, opendream.preload_rate_total), on the preload channels. A file asked for
    /// (<see cref="RxRequestResource"/>) goes at once on the other channels.
    /// </summary>
    public void UpdatePreloads() {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var seconds = (now - _preloadLastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        _preloadLastTicks = now;
        IconResource.EncodeOld();
        if (_waitForHashes.Count > 0 && _liveHashes.IsCompleted) {
            foreach (var channel in _waitForHashes)
                SendLiveHashes(channel);
            _waitForHashes.Clear();
        }

        if (_preloads.Count == 0)
            return;

        var rate = PreloadRate * 1024.0;
        var total = _cfg.GetCVar(OpenDreamCVars.PreloadRateTotal) * 1024.0;
        var done = _preloads.Update(seconds, rate, total, ReadPreloadFile, SendPreloadFile, ReleasePreloadData, PreloadDataLength,
            channel => channel.Ping);

        if (done == null)
            return;

        foreach (var (channel, preload) in done.Where(d => d.Preload.Whole))
            _sawmill.Info($"Preload for {channel} done: {preload.FilesSent} files, {preload.BytesSent / 1024} KB in {preload.Clock.Elapsed.TotalSeconds:0.0} s; game thread {preload.GameMs:0} ms, at most {preload.MaxMs:0.0} ms in a tick");
    }

    /// <summary>Preload reads in pooled buffers, with the file's length (a buffer is longer). A join's preload read
    /// all files into new arrays: 135 MB of large object heap garbage on /tg/ (PERF-12).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], System.Runtime.CompilerServices.StrongBox<int>> _pooledLengths = new();

    private Task<byte[]?> ReadPreloadFile(int id) {
        var resource = _resourceCache[id];
        if (resource.DataHeld || resource.FilePath is not { } path)
            return Task.Run(resource.ReadDataUnheld);

        return Task.Run(() => {
            if (!File.Exists(path))
                return resource.ReadDataUnheld();

            resource.NoteRead();
            var buffer = DreamResource.ReadFileRented(path, out var length);
            if (buffer != null)
                _pooledLengths.AddOrUpdate(buffer, new(length));
            return buffer ?? resource.ReadDataUnheld();
        });
    }

    private int PreloadDataLength(byte[] data) =>
        _pooledLengths.TryGetValue(data, out var length) ? length.Value : data.Length;

    private void ReleasePreloadData(byte[] data) {
        if (_pooledLengths.Remove(data))
            System.Buffers.ArrayPool<byte>.Shared.Return(data);
    }

    /// <summary>
    /// On a preload channel with no file waiting for its window. Else false: a client on a slow link does not get
    /// more queued than its link takes, so the server does not hold the files in memory.
    /// </summary>
    private bool SendPreloadFile(INetChannel channel, int id, byte[] data) {
        for (var i = 0; i < MsgResource.PreloadChannels; i++) {
            var msg = new MsgResource {
                ResourceId = id, ResourceData = data, DataLength = PreloadDataLength(data), Preload = true,
                Channel = MsgResource.PreloadChannel + (int)((_nextPreloadChannel + i) % MsgResource.PreloadChannels)
            };

            if (!channel.CanSendImmediately(msg.DeliveryMethod, msg.SequenceChannel))
                continue;

            SendFile(channel, msg, msg.DataLength);
            _nextPreloadChannel += (uint)i + 1;
            return true;
        }

        return false;
    }

    private uint _nextPreloadChannel;

    /// <summary>Files go out on the resource channels in turn, so a download uses all of their windows</summary>
    private uint _nextResourceChannel;

    // Per client: the resources it was sent without asking (a hash, or a small file's data)
    private readonly Dictionary<INetChannel, HashSet<int>> _sentUnasked = new();
    // Hashes of large resources, with the data they were made from
    private readonly Dictionary<int, (byte[] Data, byte[] Hash)> _hashes = new();

    private Dictionary<int, (byte[] Hash, int Size)>? _liveHashById;

    /// <summary>
    /// The hash made at start from the file of a large resource whose data is not in memory. The first join sent
    /// the hash of every icon in use: it read all of their files into memory (~250 MB in one tick on /tg/, PERF-12).
    /// </summary>
    private bool TryGetLiveHash(DreamResource resource, [NotNullWhen(true)] out byte[]? hash) {
        hash = null;
        if (resource.DataHeld || resource.FilePath == null || !_liveHashes.IsCompletedSuccessfully)
            return false;
        if (_staleLiveHashes?.Contains(resource.Id) == true)
            return false;

        if (LiveHashById() is not { } live || !live.TryGetValue(resource.Id, out var known) || known.Size < MsgResourceHash.MinCachedSize)
            return false;

        hash = known.Hash;
        return true;
    }

    /// <summary>The hashes and sizes from startup by resource id. Null if they aren't ready yet.</summary>
    private Dictionary<int, (byte[] Hash, int Size)>? LiveHashById() {
        if (_liveHashById != null || !_liveHashes.IsCompletedSuccessfully)
            return _liveHashById;

        // Already completed, so this doesn't block
        var (ids, sizes, hashes) = _liveHashes.GetAwaiter().GetResult();
        _liveHashById = new(ids.Length);
        for (var i = 0; i < ids.Length; i++)
            _liveHashById[ids[i]] = (hashes.AsSpan(i * MsgResourceHash.HashLength, MsgResourceHash.HashLength).ToArray(), sizes[i]);
        return _liveHashById;
    }

    /// <summary>Whether the client has this listed file on disk, so we only need to send the hash</summary>
    private bool ClientHas(INetChannel channel, int id, [NotNullWhen(true)] out byte[]? hash) {
        hash = null;
        if (!_lacks.TryGetValue(channel, out var lacks) || lacks.Contains(id) || LiveHashById() is not { } live ||
            !live.TryGetValue(id, out var known) || _staleLiveHashes?.Contains(id) == true)
            return false;

        hash = known.Hash;
        return true;
    }

    /// <summary>Ids whose file a hot reload read again: their hash from the start is wrong now</summary>
    private HashSet<int>? _staleLiveHashes;

    /// <summary>The start's hashes without the files edited since (no cost while there are none)</summary>
    private (int[] Ids, int[] Sizes, byte[] Hashes) LiveHashes() {
        var live = _liveHashes.GetAwaiter().GetResult();
        if (_staleLiveHashes == null)
            return live;

        var ids = new List<int>();
        var sizes = new List<int>();
        var hashes = new List<byte>();
        for (var i = 0; i < live.Ids.Length; i++) {
            if (_staleLiveHashes.Contains(live.Ids[i]))
                continue;
            ids.Add(live.Ids[i]);
            sizes.Add(live.Sizes[i]);
            hashes.AddRange(live.Hashes.AsSpan(i * MsgResourceHash.HashLength, MsgResourceHash.HashLength).ToArray());
        }

        return (ids.ToArray(), sizes.ToArray(), hashes.ToArray());
    }

    /// <summary>
    /// A hot reload read the file again: the hash from the start is not sent any more, and each client gets the
    /// resource's new hash or data when it next needs it
    /// </summary>
    public void HotReloadForget(DreamResource resource) {
        _recipeToGeneratedIcon.Clear();
        _staleLiveHashes ??= new();
        _staleLiveHashes.Add(resource.Id);
        _liveHashById?.Remove(resource.Id);
        _hashes.Remove(resource.Id);
        foreach (var sent in _sentUnasked.Values)
            sent.Remove(resource.Id);
    }

    private byte[] ResourceHash(DreamResource resource, byte[] data) {
        if (_hashes.TryGetValue(resource.Id, out var known) && ReferenceEquals(known.Data, data))
            return known.Hash;

        var hash = CryptoGenericHashBlake2B.Hash(MsgResourceHash.HashLength, data, ReadOnlySpan<byte>.Empty);
        _hashes[resource.Id] = (data, hash);
        return hash;
    }

    /// <summary>
    /// The icons of new appearances, sent before the appearances: the hash of a large file (the client reads it from
    /// its disk cache) or a small file's data. Asked for when first drawn, each cost a round trip: a new body drew
    /// its first frames without the icons not loaded yet.
    /// </summary>
    /// <param name="later">If given: the icons whose file must be read, made or hashed go here and are not sent
    /// (<see cref="PrepareIcons"/> on another thread, then <see cref="SendPreparedIcons"/>)</param>
    public void SendIcons(IEnumerable<INetChannel> channels, HashSet<int> resourceIds, List<DreamResource>? later = null) {
        foreach (var channel in channels) {
            if (!_sentUnasked.TryGetValue(channel, out var sent))
                _sentUnasked[channel] = sent = new();

            foreach (var id in resourceIds) {
                if (sent.Contains(id) || !TryLoadResource(id, out var resource))
                    continue;

                if (ClientHas(channel, id, out var liveHash) || TryGetLiveHash(resource, out liveHash)) {
                    sent.Add(id);
                    SendIconsStats.LiveHashes++;
                    SendHash(channel, new MsgResourceHash { ResourceId = id, Hash = liveHash });
                    continue;
                }

                // A client that just joined hasn't told us which files it has yet
                var mayHaveIt = PreloadRate > 0 && !_lacks.ContainsKey(channel) && LiveHashById()?.ContainsKey(id) == true;
                if (later != null && (mayHaveIt || !IsQuickToSend(resource))) {
                    later.Add(resource);
                    continue;
                }

                sent.Add(id);
                if (resource.ResourceData is not { } data)
                    continue;

                if (data.Length >= MsgResourceHash.MinCachedSize) {
                    SendIconsStats.Hashed++;
                    SendHash(channel, new MsgResourceHash { ResourceId = id, Hash = ResourceHash(resource, data) });
                } else {
                    SendIconsStats.Small++;
                    SendFile(channel, new MsgResource { ResourceId = id, ResourceData = data }, data.Length);
                }
            }
        }
    }

    /// <summary>Data in memory, and a small file or a large one hashed before</summary>
    private bool IsQuickToSend(DreamResource resource) {
        if (!resource.DataHeld || resource.ResourceData is not { } data)
            return false;

        return data.Length < MsgResourceHash.MinCachedSize ||
               (_hashes.TryGetValue(resource.Id, out var known) && ReferenceEquals(known.Data, data));
    }

    /// <summary>Any thread: reads or makes the data of these icons, and hashes the large ones</summary>
    public static List<(DreamResource Resource, byte[] Data, byte[]? Hash)> PrepareIcons(List<DreamResource> resources) {
        var prepared = new List<(DreamResource, byte[], byte[]?)>(resources.Count);
        foreach (var resource in resources) {
            if (resource.ResourceData is not { } data)
                continue;

            var hash = data.Length >= MsgResourceHash.MinCachedSize
                ? CryptoGenericHashBlake2B.Hash(MsgResourceHash.HashLength, data, ReadOnlySpan<byte>.Empty)
                : null;
            prepared.Add((resource, data, hash));
        }

        return prepared;
    }

    /// <summary>Game thread: sends the icons of <see cref="PrepareIcons"/> that the client did not get meanwhile</summary>
    public void SendPreparedIcons(INetChannel channel, List<(DreamResource Resource, byte[] Data, byte[]? Hash)> prepared) {
        if (!_sentUnasked.TryGetValue(channel, out var sent))
            _sentUnasked[channel] = sent = new();

        foreach (var (resource, data, hash) in prepared) {
            if (!sent.Add(resource.Id))
                continue;

            if (ClientHas(channel, resource.Id, out var liveHash)) {
                SendHash(channel, new MsgResourceHash { ResourceId = resource.Id, Hash = liveHash });
            } else if (hash != null) {
                _hashes[resource.Id] = (data, hash);
                SendHash(channel, new MsgResourceHash { ResourceId = resource.Id, Hash = hash });
            } else {
                SendFile(channel, new MsgResource { ResourceId = resource.Id, ResourceData = data }, data.Length);
            }
        }
    }

    /// <summary>Counts of <see cref="SendIcons"/> for the join log line: hashes from the start, large icons hashed
    /// and small ones sent on the game thread</summary>
    public (int LiveHashes, int Hashed, int Small) SendIconsStats;

    /// <summary>Resource files sent to a client since it joined (a preload's too), and hashes sent in their place</summary>
    public sealed class SentCounts {
        public int Files, Hashes;
        public long Bytes;
    }

    private readonly Dictionary<INetChannel, SentCounts> _sentCounts = new();

    private SentCounts CountsFor(INetChannel channel) {
        if (!_sentCounts.TryGetValue(channel, out var counts))
            _sentCounts[channel] = counts = new();
        return counts;
    }

    private void SendFile(INetChannel channel, MsgResource msg, int length) {
        var counts = CountsFor(channel);
        counts.Files++;
        counts.Bytes += length;
        // It doesn't have to be preloaded anymore
        if (!msg.Preload)
            _preloads.Forget(channel, msg.ResourceId);
        if (_lacks.TryGetValue(channel, out var lacks))
            lacks.Remove(msg.ResourceId);
        channel.SendMessage(msg);
    }

    private void SendHash(INetChannel channel, MsgResourceHash msg) {
        CountsFor(channel).Hashes++;
        channel.SendMessage(msg);
    }

    public SentCounts? SentTo(INetChannel channel) => _sentCounts.GetValueOrDefault(channel);

    /// <summary>Preload files the client still waits for</summary>
    public int PreloadFilesLeft(INetChannel channel) => _preloads.FilesLeft(channel);

    /// <summary>All resources, by id</summary>
    public IReadOnlyList<DreamResource> Resources => _resourceCache;

    public void ForgetChannel(INetChannel channel) {
        _sentCounts.Remove(channel);
        _sentUnasked.Remove(channel);
        _lacks.Remove(channel);
        _waitForHashes.Remove(channel);
        var left = _preloads.Stop(channel);
        if (left >= 0)
            _sawmill.Info($"Preload for {channel} stopped: the client left, {left} files not sent");
    }

    public void RxRequestResource(MsgRequestResource pRequestResource) {
        if (TryLoadResource(pRequestResource.ResourceId, out var resource)) {
            if (!pRequestResource.Download && TryGetLiveHash(resource, out var liveHash)) {
                SendHash(pRequestResource.MsgChannel, new MsgResourceHash { ResourceId = resource.Id, Hash = liveHash });
                return;
            }

            if(resource.ResourceData is null) {
                throw new Exception($"Attempted to send a bad resource {resource.ResourcePath} with ID {resource.Id}");
            }
            // A large file: its hash first. The client can have it on disk from an earlier session.
            if (!pRequestResource.Download && resource.ResourceData.Length >= MsgResourceHash.MinCachedSize) {
                SendHash(pRequestResource.MsgChannel, new MsgResourceHash {
                    ResourceId = resource.Id,
                    Hash = ResourceHash(resource, resource.ResourceData)
                });
                return;
            }

            var channels = Math.Clamp(_cfg.GetCVar(OpenDreamCVars.ResourceChannels), 0, MsgResource.MaxChannels);
            var msg = new MsgResource {
                ResourceId = resource.Id, ResourceData = resource.ResourceData,
                Channel = channels > 0 ? 1 + (int)(_nextResourceChannel++ % (uint)channels) : 0
            };

            SendFile(pRequestResource.MsgChannel, msg, resource.ResourceData.Length);
        } else {
            _sawmill.Warning(
                $"User {pRequestResource.MsgChannel} requested resource with id '{pRequestResource.ResourceId}', which doesn't exist");
        }
    }

    public bool DeleteFile(string filePath) {
        try {
            File.Delete(filePath);
            FileChanged(filePath);
        } catch (Exception) {
            return false;
        }

        return true;
    }

    public bool DeleteDirectory(string directoryPath) {
        try {
            Directory.Delete(directoryPath, true);
            _listingCache.Clear();

            // Files read from the directory must not keep their old contents
            var prefix = NormalizeResourcePath(directoryPath.TrimEnd('/', '\\'));
            if (prefix != null) {
                foreach (var (path, id) in _resourcePathToId) {
                    if (path.StartsWith(prefix + "/", StringComparison.Ordinal))
                        _resourceCache[id].ReloadFromDisk();
                }
            }
        } catch (Exception) {
            return false;
        }

        return true;
    }

    /// <summary>Replaces a file's contents, as rust_g's file_write does</summary>
    public bool SaveTextToFile(string filePath, string text) => SaveTextToFile(filePath, text, false, out _);

    /// <param name="append">Appends the text without a newline, as rust_g's file_append does</param>
    /// <param name="error">Why the write failed; null when it worked</param>
    public bool SaveTextToFile(string filePath, string text, bool append, out string? error) {
        try {
            Directory.GetParent(filePath)?.Create();
            if (append)
                File.AppendAllText(filePath, text);
            else
                File.WriteAllText(filePath, text);
            FileChanged(filePath);
        } catch (Exception e) {
            error = e.Message;
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// text2file: appends rather than replaces, and writes each call as lines. Every newline in the text becomes the
    /// platform's line break and one more always follows, even for an empty string.
    /// </summary>
    public bool AppendLinesToFile(string filePath, string text) {
        try {
            Directory.GetParent(filePath)?.Create();
            // Only "\n" is a line ending. A "\r" in the text is written as it is.
            File.AppendAllText(filePath, text.Replace("\n", Environment.NewLine) + Environment.NewLine);
            FileChanged(filePath);
        } catch (Exception) {
            return false;
        }

        return true;
    }

    private void FileChanged(string filePath) {
        _listingCache.Clear();

        // A file2text of this path read before the write would otherwise keep returning the old contents
        var normalized = NormalizeResourcePath(filePath);
        if (normalized != null && _resourcePathToId.TryGetValue(normalized, out var resourceId))
            _resourceCache[resourceId].ReloadFromDisk();
    }

    /// <summary>Copies a directory and all in it. Files at the destination with other names stay.</summary>
    public bool CopyDirectory(string sourcePath, string destinationPath) {
        try {
            if (!Directory.Exists(sourcePath))
                return true;

            foreach (var file in Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories)) {
                var target = Path.Combine(destinationPath, Path.GetRelativePath(sourcePath, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                DreamResource.CopyFileShared(file, target);
                FileChanged(target);
            }

            foreach (var directory in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(destinationPath, Path.GetRelativePath(sourcePath, directory)));

            _listingCache.Clear();
        } catch (Exception) {
            return false;
        }

        return true;
    }

    public void CreateDirectory(string path) {
        try {
            Directory.CreateDirectory(path);
            _listingCache.Clear();
        } catch (Exception) {
            // BYOND gives no error
        }
    }

    /// <summary>Copies a file. A null source makes an empty file.</summary>
    public bool CopyFile(DreamResource? sourceFile, string destinationFilePath) {
        try {
            var dir = Path.GetDirectoryName(destinationFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            if (sourceFile?.ResourceData == null)
                File.WriteAllText(destinationFilePath, string.Empty);
            else
                File.WriteAllBytes(destinationFilePath, sourceFile.ResourceData);

            FileChanged(destinationFilePath);
        } catch (Exception) {
            return false;
        }

        return true;
    }

    public string[] EnumerateListing(string path) {
        path = NormalizeResourcePath(path)!;
        if (_listingCache.TryGetValue(path, out var cachedEntries))
            return cachedEntries.ToArray();

        // The last part of the path is a prefix of the names, in any case
        string directory = Path.GetDirectoryName(path) is { Length: > 0 } dir ? dir : ".";
        string prefix = Path.GetFileName(path);
        if (!Directory.Exists(directory))
            return [];

        var entries = Directory.GetFileSystemEntries(directory)
            .Where(entry => Path.GetFileName(entry).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        for (var i = 0; i < entries.Length; i++) {
            var relPath = Path.GetRelativePath(directory, entries[i]);
            if (Directory.Exists(entries[i])) relPath += "/";
            entries[i] = relPath;
        }

        _listingCache[path] = entries;
        return entries;
    }

    private string CalculateMd5(byte[] date) {
        using MD5 md5 = MD5.Create();

        return Encoding.ASCII.GetString(md5.ComputeHash(date));
    }

    private static string? NormalizeResourcePath(string? resourcePath) {
        return resourcePath?.Replace('\\', '/');
    }

    private string GetFilePath(string resourcePath) {
        return Path.IsPathRooted(resourcePath) ? resourcePath : Path.Join(RootPath, resourcePath);
    }
}
