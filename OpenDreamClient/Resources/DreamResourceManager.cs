using OpenDreamShared;
using OpenDreamShared.Network.Messages;
using OpenDreamClient.Resources.ResourceTypes;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Utility;
using Robust.Shared.Asynchronous;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpaceWizards.Sodium;

namespace OpenDreamClient.Resources;

public interface IDreamResourceManager {
    void Initialize();
    ResPath CreateCacheFile(string filename, string data);
    ResPath CreateCacheFile(string filename, byte[] data);

    /// <param name="resourceId">Integer ID of the resource, as assigned by the server.</param>
    /// <param name="onLoadCallback">
    /// Callback to run when this resource is done loading.
    /// Note that if the resource is immediately available,
    /// this callback is immediately invoked before this function returns.
    /// </param>
    /// <typeparam name="T">The type of resource to load as.</typeparam>
    void LoadResourceAsync<T>(int resourceId, Action<T> onLoadCallback) where T : DreamResource;

    /// <summary>Update callbacks of all loaded resources (test probe)</summary>
    int CountUpdateCallbacks();

    void LookupResourceAsync(string resourcePath, Action<int> onSuccess, Action onFailure);

    /// <summary>The server said one of its resources changed</summary>
    event Action? ResourceUpdated;

    ResPath GetCacheFilePath(string filename);
    public bool EnsureCacheFile(string filename);

    /// <summary>If the resource is loaded: a load would give it at once</summary>
    bool IsLoaded(int resourceId);

    /// <summary>If a load would need the network (not loaded, not on disk, not sent ahead)</summary>
    bool NeedsDownload(int resourceId);

    int PreloadFilesLeft { get; }
    long PreloadBytesLeft { get; }
    int PreloadFilesDone { get; }
    long PreloadBytesDone { get; }
    double PreloadSeconds { get; }

    /// <summary>Resource loads that had to wait since connecting, for the test probe</summary>
    IReadOnlyList<ResourceFetch> Fetches { get; }
    double PreloadMainMs { get; }
    double PreloadMainMaxMs { get; }
}

/// <summary>A load that had to wait, with the seconds since connecting and the ms until it was usable</summary>
public readonly record struct ResourceFetch(double At, int Id, string Type, int Bytes, double Ms, bool Downloaded, bool Asked);

internal sealed partial class DreamResourceManager : IDreamResourceManager {
    private readonly Dictionary<int, LoadingResourceEntry> _loadingResources = new();

    /// <summary>Icon files decoded and not yet loaded (test probe)</summary>
    public int DecodedWaiting => _decodedDmis.Count;
    private readonly Dictionary<int, DreamResource> _resourceCache = new();

    /// <summary>Resources asked of the server and not here yet (performance display)</summary>
    public int LoadingCount => _loadingResources.Count;

    public int CountUpdateCallbacks() {
        var n = 0;
        foreach (var resource in _resourceCache.Values)
            n += resource.OnUpdateCallbacks.Count;
        return n;
    }
    private readonly Dictionary<string, PendingResourceLookup> _pendingResourceLookups = new();
    private readonly Dictionary<string, int> _resourcePathToIdCache = new(); //note this can contain both \ref[]s and paths

    [Dependency] private IResourceManager _resourceManager = default!;
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private IDynamicTypeFactory _typeFactory = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private ITaskManager _taskManager = default!;

    private ResPath _cacheDirectory;
    private int _mainThreadId;

    private ISawmill _sawmill = default!;

    /// <summary>Files the server sent with browse_rsc() whose data is on its way</summary>
    private readonly HashSet<string> _activeBrowseRscRequests = new();
    /// <summary>Files the browser asked for before a browse_rsc(): asked of the server once</summary>
    private readonly HashSet<string> _speculativeBrowseRscRequests = new();
    private readonly object _browseRscLock = new();
    /// <summary>browse_rsc() files coming in parts: the data so far, the parts got, bytes got</summary>
    private readonly Dictionary<string, (byte[] Data, HashSet<int> Offsets, int Got)> _browseRscParts = new();
    /// <summary>browse_rsc() files whose first parts came (under _browseRscLock)</summary>
    private readonly HashSet<string> _browseRscComing = new();

    private static string NormalizeCacheFilename(string filename) {
        // BYOND drops directory components for browse_rsc() cache filenames.
        return new ResPath(filename).Filename;
    }

    public void Initialize() {
        _sawmill = Logger.GetSawmill("opendream.res");
        _mainThreadId = Environment.CurrentManagedThreadId;

        _netManager.RegisterNetMessage<MsgBrowseResource>(RxBrowseResource);
        _netManager.RegisterNetMessage<MsgBrowseResourceResponse>(RxBrowseResourceResponse);
        _netManager.RegisterNetMessage<MsgRequestResource>();
        _netManager.RegisterNetMessage<MsgLookupResource>();
        _netManager.RegisterNetMessage<MsgLookupResourceResponse>(RxLookupResourceResponse);
        _netManager.RegisterNetMessage<MsgResource>(RxResource);
        _netManager.RegisterNetMessage<MsgResourceHash>(RxResourceHash);
        _netManager.RegisterNetMessage<MsgResourceHashes>(RxResourceHashes);
        _netManager.RegisterNetMessage<MsgPreloadResources>();
        _netManager.RegisterNetMessage<MsgNotifyResourceUpdate>(RxResourceUpdateNotification);
        _netManager.RegisterNetMessage<MsgLoadResource>(RxLoadResource);

        // Resource ids are the server's. Kept over a reconnect, the next server's ids gave the old files, or a load
        // that never came: icons had no texture, and the map drew black and took no clicks
        _netManager.Disconnect += (_, _) => {
            _loadingResources.Clear();
            _resourceCache.Clear();
            _sentHashes.Clear();
            _listHashes.Clear();
            _unwritten.Clear();
            _madeAsk.Clear();
            _sentData.Clear();
            _pendingResourceLookups.Clear();
            _resourcePathToIdCache.Clear();
            _browseRscParts.Clear();
            _session++;
            foreach (var decoded in _decodedDmis.Values)
                decoded.Image.Dispose();
            _decodedDmis.Clear();
            foreach (var task in _prefetch.Values) {
                if (task.IsCompletedSuccessfully)
                    task.GetAwaiter().GetResult().Decoded?.Image.Dispose();
            }

            _prefetch.Clear();
            _prefetchOrder.Clear();
            lock (_browseRscLock) {
                _activeBrowseRscRequests.Clear();
                _speculativeBrowseRscRequests.Clear();
                _browseRscComing.Clear();
                Monitor.PulseAll(_browseRscLock);
            }

            _cacheDirectory = default;
            _cacheLock?.Dispose();
            _cacheLock = null;
            _liveHashes = null;
            _madeListPath = null;
            _preloadLeft.Clear();
            _preloadWriting = 0;
            _preloadOn = _preloadLogged = false;
            _preloadClock.Reset();
            PreloadBytesLeft = PreloadBytesDone = 0;
            PreloadFilesDone = 0;
        };
    }

    private void EnsureCacheDirectory() {
        if (_cacheDirectory != default)
            return;
        if (_netManager.ServerChannel is null)
            throw new Exception("Server doesn't appear to be connected, can't use cache right now!");

        var address = _netManager.ServerChannel.RemoteEndPoint.ToString();
        address = address.Replace(':', '.'); // colons aren't legal on Windows

        // Another client on this machine joined the same server: it has the folder locked, so take the next one.
        // Two clients in one folder wrote the same browse() files (a client lost its chat page).
        for (var n = 0; n < 16; n++) {
            var dir = new ResPath(n == 0 ? $"/OpenDream/Cache/{address}" : $"/OpenDream/Cache/{address}_{n}");
            _resourceManager.UserData.CreateDir(dir);
            if (!_resourceManager.UserData.Exists(dir))
                throw new Exception($"Could not create cache directory at {dir}");

            try {
                _cacheLock = _resourceManager.UserData.Open(dir / "client.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            } catch (IOException) {
                continue;
            }

            _cacheDirectory = dir;
            break;
        }

        if (_cacheDirectory == default)
            throw new Exception($"No free cache directory for {address}");
        _sawmill.Debug($"Cache directory is {_cacheDirectory}");
    }

    /// <summary>Held open while connected, so another client on this machine takes another cache folder</summary>
    private Stream? _cacheLock;

    private void RxBrowseResource(MsgBrowseResource message) {
        var filename = NormalizeCacheFilename(message.Filename);
        var cacheFilePath = GetCacheFilePath(filename);

        _sawmill.Verbose($"Received cache check for {filename} hash: {BitConverter.ToString(message.DataHash)}");
        EnsureCacheDirectory();
        if (_browseRscParts.ContainsKey(filename)) {
            // Its parts are on their way already (asked for before this message came)
            lock (_browseRscLock) {
                _activeBrowseRscRequests.Add(filename);
                Monitor.PulseAll(_browseRscLock);
            }

            return;
        }

        if(_resourceManager.UserData.Exists(cacheFilePath) && GetFileHash(cacheFilePath).SequenceEqual(message.DataHash)){
            _sawmill.Verbose($"Cache hit for {filename}");
        } else {
            if (_resourceManager.UserData.Exists(cacheFilePath)) {
                _sawmill.Debug($"Cache hit for {filename} but hashes did not match (hash: {BitConverter.ToString(GetFileHash(cacheFilePath))}). Re-requesting!");
                _resourceManager.UserData.Delete(cacheFilePath);
            } else {
                _sawmill.Debug($"Cache miss for {filename}, requesting from server.");
            }

            // The file is on its way: a browser request for it waits for it (EnsureCacheFile)
            bool askedAlready;
            lock (_browseRscLock) {
                _activeBrowseRscRequests.Add(filename);
                // The browser's ask before this message: the server sends it for that ask, now or at its browse_rsc().
                // A second ask sent the whole file twice on the same link.
                askedAlready = _speculativeBrowseRscRequests.Contains(filename);
                Monitor.PulseAll(_browseRscLock);
            }

            if (!askedAlready)
                _netManager.ServerChannel?.SendMessage(new MsgBrowseResourceRequest { Filename = filename });
        }
    }

    private byte[] GetFileHash(ResPath path) {
        using var stream = _resourceManager.UserData.OpenRead(path);
        Span<byte> filebytes = new(new byte[stream.Length]);
        stream.ReadToEnd(filebytes);
        return CryptoGenericHashBlake2B.Hash(32, filebytes, ReadOnlySpan<byte>.Empty);
    }

    private void RxBrowseResourceResponse(MsgBrowseResourceResponse message) {
        var filename = NormalizeCacheFilename(message.Filename);
        byte[] data;
        if (message.Offset == 0 && message.Data.Length == message.Total) {
            data = message.Data;
            _browseRscParts.Remove(filename);
        } else {
            if (!_browseRscParts.TryGetValue(filename, out var parts) || parts.Data.Length != message.Total)
                parts = (new byte[message.Total], new HashSet<int>(), 0);

            // A part sent twice (the file asked for twice) counts once
            if (parts.Offsets.Add(message.Offset)) {
                message.Data.CopyTo(parts.Data, message.Offset);
                parts.Got += message.Data.Length;
            }

            if (parts.Got < message.Total) {
                _browseRscParts[filename] = parts;
                lock (_browseRscLock) {
                    _browseRscComing.Add(filename);
                    Monitor.PulseAll(_browseRscLock);
                }

                return;
            }

            _browseRscParts.Remove(filename);
            data = parts.Data;
        }

        EnsureCacheDirectory();
        CreateCacheFile(filename, data);

        lock (_browseRscLock) {
            _activeBrowseRscRequests.Remove(filename);
            _speculativeBrowseRscRequests.Remove(filename);
            _browseRscComing.Remove(filename);
            Monitor.PulseAll(_browseRscLock);
        }
    }

    /// <summary>
    /// Resources kept on disk between sessions, named by the hash of their data (as BYOND's cache). Without it
    /// each icon file came over the network again in each session: a new body showed its overlays one by one.
    /// </summary>
    private ResPath RscCacheDirectory =>
        new ResPath("/OpenDream") / new ResPath(_cfg.GetCVar(OpenDreamCVars.RscCacheFolder)).Filename;

    /// <summary>One file for each server: the day it was last joined, then the hashes of its resource files</summary>
    private ResPath RscServersDirectory => RscCacheDirectory / "servers";

    /// <summary>A server not joined for this many days no longer keeps files in the cache</summary>
    private const int RscServerKeepDays = 90;

    /// <summary>Hashes (hex) of the connected server's resource files</summary>
    private HashSet<string>? _liveHashes;

    /// <summary>
    /// Files the server made while the game ran (icons made by DM code), in the cache too, oldest first. They are
    /// in no server's list: a list of their own keeps them. TGMC makes each new body's icons again with new ids;
    /// the same bytes came over the network again for each body (T30).
    /// </summary>
    private readonly List<string> _madeHashes = new();
    private readonly HashSet<string> _madeSet = new();
    private ResPath? _madeListPath;
    private const int MaxMadeFiles = 2000;

    private bool _madeListChanged;

    private void WriteMadeList() {
        if (_madeListPath is not { } path)
            return;

        _madeListChanged = false;
        var text = new StringBuilder();
        text.Append(Today()).Append('\n');
        foreach (var hash in _madeHashes)
            text.Append(hash).Append('\n');
        var list = text.ToString();
        QueueWrite(() => _resourceManager.UserData.WriteAllText(path, list));
    }

    /// <summary>Adds a file the server made at runtime to the list of cached files to keep</summary>
    private void NoteMadeFile(string hex) {
        if (!_madeSet.Add(hex))
            return;

        _madeHashes.Add(hex);
        if (_madeHashes.Count > MaxMadeFiles) {
            // It's deleted on the next connect unless it's in another list
            _madeSet.Remove(_madeHashes[0]);
            _madeHashes.RemoveAt(0);
        }

        _madeListChanged = true;
    }

    private readonly Queue<Action> _writes = new();
    private bool _writing;

    /// <summary>Writes files one at a time on a worker, since each can take 1-10 ms</summary>
    private void QueueWrite(Action write) {
        lock (_writes) {
            _writes.Enqueue(write);
            if (_writing)
                return;
            _writing = true;
        }

        System.Threading.Tasks.Task.Run(() => {
            while (true) {
                Action? next;
                lock (_writes) {
                    if (!_writes.TryDequeue(out next)) {
                        _writing = false;
                        break;
                    }
                }

                try {
                    next();
                } catch (Exception e) {
                    _sawmill.Warning($"Resource cache write failed: {e.Message}");
                }
            }

            _taskManager.RunOnMainThread(() => {
                if (_madeListChanged)
                    WriteMadeList();
            });
        });
    }

    /// <summary>
    /// Saves a file to the disk cache under its hash. Loads use the copy in memory until it's written.
    /// </summary>
    /// <param name="expected">The hash the server sent for it (hex), if any</param>
    private void CacheFile(int resourceId, byte[] data, string? expected, bool preload) {
        if (_liveHashes == null)
            return;

        _unwritten[resourceId] = data;
        var session = _session;
        QueueWrite(() => {
            var written = false;
            var hex = string.Empty;
            try {
                var hash = RscHash(data);
                hex = RscHex(hash);
                if (expected != null && hex != expected) {
                    _sawmill.Warning($"Resource id {resourceId} does not match its hash");
                } else {
                    var path = RscCachePath(hash);
                    if (!_resourceManager.UserData.Exists(path)) {
                        _resourceManager.UserData.CreateDir(RscCacheDirectory);
                        WriteCacheFile(path, data);
                    }

                    written = true;
                }
            } catch (IOException e) {
                _sawmill.Warning($"Resource cache write failed for id {resourceId}: {e.Message}");
            }

            _taskManager.RunOnMainThread(() => {
                if (session != _session)
                    return;

                if (_unwritten.TryGetValue(resourceId, out var last) && ReferenceEquals(last, data))
                    _unwritten.Remove(resourceId);
                if (written && _liveHashes?.Contains(hex) == false)
                    NoteMadeFile(hex);
                if (!preload)
                    return;

                _preloadWriting--;
                if (written) {
                    PreloadFilesDone++;
                    PreloadBytesDone += data.Length;
                }

                CheckPreloadDone();
            });
        });
    }

    private static string RscHex(ReadOnlySpan<byte> hash) {
        return BitConverter.ToString(hash.ToArray()).Replace("-", "");
    }

    private ResPath RscCachePath(byte[] hash) {
        return RscCacheDirectory / RscHex(hash);
    }

    private static int Today() {
        return (int)(DateTime.UtcNow - DateTime.UnixEpoch).TotalDays;
    }

    /// <summary>
    /// The server's list of resource hashes. It is kept for this server, and the cached files that are in no
    /// server's list are deleted, so the cache does not grow without end.
    /// </summary>
    private void RxResourceHashes(MsgResourceHashes message) {
        _connectClock.Restart();
        _fetches.Clear();
        PreloadMainMs = PreloadMainMaxMs = 0;
        var live = new HashSet<string>();
        var count = Math.Min(message.Ids.Length, message.Hashes.Length / MsgResourceHash.HashLength);
        var hexes = new string[count];
        for (var i = 0; i < count; i++) {
            hexes[i] = RscHex(message.Hashes.AsSpan(i * MsgResourceHash.HashLength, MsgResourceHash.HashLength));
            live.Add(hexes[i]);
            _listHashes[message.Ids[i]] = message.Hashes.AsSpan(i * MsgResourceHash.HashLength, MsgResourceHash.HashLength).ToArray();
        }

        _liveHashes = live;
        _preloadOn = message.PreloadRate > 0;

        if (_netManager.ServerChannel is not { } channel)
            return;

        try {
            var userData = _resourceManager.UserData;
            userData.CreateDir(RscServersDirectory);

            // The files not on disk: the server sends them in the background, in its order (icons first).
            // Preload off on the server: ask for none.
            var have = new HashSet<string>(userData.DirectoryEntries(RscCacheDirectory));
            var ids = new List<int>();
            for (var i = 0; i < count && message.PreloadRate > 0; i++) {
                if (have.Contains(hexes[i]) || !_preloadLeft.TryAdd(message.Ids[i], (message.Sizes[i], hexes[i])))
                    continue;

                ids.Add(message.Ids[i]);
                have.Add(hexes[i]); // Don't download the same file twice under different names
                PreloadBytesLeft += message.Sizes[i];
            }

            // Send this even if it's empty, so the server knows we have every file
            if (_preloadOn)
                _netManager.ClientSendMessage(new MsgPreloadResources { Ids = ids.ToArray() });
            if (ids.Count > 0) {
                _preloadClock.Restart();
                _sawmill.Info($"Preload: {ids.Count} files, {PreloadBytesLeft / 1024} KB not in the cache");
            }

            var text = new StringBuilder();
            text.Append(Today()).Append('\n');
            foreach (var hash in live)
                text.Append(hash).Append('\n');
            // Colons are not legal in a Windows file name
            var server = channel.RemoteEndPoint.ToString().Replace(':', '.').Replace('[', '_').Replace(']', '_');
            userData.WriteAllText(RscServersDirectory / (server + ".txt"), text.ToString());

            // The files this server made in earlier sessions: kept, their list dated today
            _madeListPath = RscServersDirectory / (server + ".made.txt");
            _madeHashes.Clear();
            _madeSet.Clear();
            if (userData.Exists(_madeListPath.Value)) {
                var madeLines = userData.ReadAllText(_madeListPath.Value).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                for (var i = 1; i < madeLines.Length; i++) {
                    if (_madeSet.Add(madeLines[i]))
                        _madeHashes.Add(madeLines[i]);
                }
            }

            WriteMadeList();

            var used = new HashSet<string>();
            var today = Today();
            foreach (var name in userData.DirectoryEntries(RscServersDirectory).ToArray()) {
                var path = RscServersDirectory / name;
                var lines = userData.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0 || !int.TryParse(lines[0], out var day) || today - day > RscServerKeepDays) {
                    userData.Delete(path);
                    continue;
                }

                for (var i = 1; i < lines.Length; i++)
                    used.Add(lines[i]);
            }

            var deleted = 0;
            foreach (var name in userData.DirectoryEntries(RscCacheDirectory).ToArray()) {
                // Only the cache's own files: a hash in hex
                if (name.Length != MsgResourceHash.HashLength * 2 || used.Contains(name))
                    continue;

                userData.Delete(RscCacheDirectory / name);
                deleted++;
            }

            if (deleted > 0)
                _sawmill.Debug($"Resource cache: deleted {deleted} files that no server uses");
        } catch (IOException e) {
            _sawmill.Warning($"Resource cache clean-up failed: {e.Message}");
        }
    }

    private static byte[] RscHash(byte[] data) {
        return CryptoGenericHashBlake2B.Hash(MsgResourceHash.HashLength, data, ReadOnlySpan<byte>.Empty);
    }

    // Sent by the server before it was asked for: the hash of a large file, a small file's data (icons of new
    // appearances). A load uses them with no round trip.
    private readonly Dictionary<int, byte[]> _sentHashes = new();
    private readonly Dictionary<int, byte[]> _sentData = new();

    /// <summary>File hashes from the list the server sent at connect</summary>
    private readonly Dictionary<int, byte[]> _listHashes = new();

    /// <summary>Received files that haven't been written to the disk cache yet</summary>
    private readonly Dictionary<int, byte[]> _unwritten = new();

    private byte[]? ReadCachedFile(int resourceId, byte[] hash, bool deleteBad = true) {
        try {
            var path = RscCachePath(hash);
            if (!_resourceManager.UserData.Exists(path))
                return null;

            var dipAt = LoopStats.DipOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var data = _resourceManager.UserData.ReadAllBytes(path);
            var dipRead = dipAt != 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            // A file cut short by a crash
            var same = RscHash(data).SequenceEqual(hash);
            if (dipAt != 0) {
                LoopStats.DipAddTicks("res_disk_read_us", dipRead - dipAt);
                LoopStats.DipAddTicks("res_hash_us", System.Diagnostics.Stopwatch.GetTimestamp() - dipRead);
            }

            if (same)
                return data;

            if (deleteBad)
                _resourceManager.UserData.Delete(path);
        } catch (IOException e) {
            _sawmill.Warning($"Resource cache read failed for id {resourceId}: {e.Message}");
        }

        return null;
    }

    private void RxResourceHash(MsgResourceHash message) {
        if (!_loadingResources.ContainsKey(message.ResourceId)) {
            if (!_resourceCache.ContainsKey(message.ResourceId)) {
                _sentHashes[message.ResourceId] = message.Hash;
                Prefetch(message.ResourceId, null, message.Hash);
            }

            return;
        }

        if (!AsyncCacheRead) {
            CachedFileRead(message.ResourceId, ReadCachedFile(message.ResourceId, message.Hash));
            return;
        }

        // A cold disk read took 4-30 ms in the frame (a /tg/ explosion's sounds): on a worker. A bad file is left for
        // the main thread's path (a preload may be writing it now).
        var id = message.ResourceId;
        var hash = message.Hash;
        var decode = AsyncDmiDecode;
        var session = _session;
        System.Threading.Tasks.Task.Run(() => {
            var data = ReadCachedFile(id, hash, false);
            // The load comes a frame or more later anyway (the read): its icon decode too
            var decoded = decode && data != null ? DecodeDmi(data) : null;
            // Not there or bad: the main thread's read deletes a bad file, then asks for a download
            _taskManager.RunOnMainThread(() => {
                if (session != _session) {
                    decoded?.Image.Dispose();
                    return;
                }

                if (decoded != null && _loadingResources.ContainsKey(id))
                    _decodedDmis[id] = decoded;
                CachedFileRead(id, data ?? ReadCachedFile(id, hash));
            });
        });
    }

    /// <summary>Test probe "tilevis cacheread off": the cache file read in the frame, as before</summary>
    public static bool AsyncCacheRead = true;

    private void CachedFileRead(int resourceId, byte[]? data) {
        if (!_loadingResources.ContainsKey(resourceId))
            return;

        if (data != null) {
            ResourceReceived(resourceId, data);
            return;
        }

        _netManager.ClientSendMessage(new MsgRequestResource { ResourceId = resourceId, Download = true });
    }

    /// <summary>Preload files not here yet: size and hash (hex)</summary>
    private readonly Dictionary<int, (int Size, string Hash)> _preloadLeft = new();
    private readonly System.Diagnostics.Stopwatch _preloadClock = new();
    private int _preloadWriting;
    private bool _preloadOn;
    private bool _preloadLogged;

    /// <summary>For tests (probe status): the preload's files and bytes left, and those it wrote to the cache</summary>
    public int PreloadFilesLeft => _preloadLeft.Count + _preloadWriting;
    public long PreloadBytesLeft { get; private set; }
    public int PreloadFilesDone { get; private set; }
    public long PreloadBytesDone { get; private set; }
    public double PreloadSeconds => _preloadClock.Elapsed.TotalSeconds;

    private readonly System.Diagnostics.Stopwatch _connectClock = new();
    private readonly List<ResourceFetch> _fetches = new();
    public IReadOnlyList<ResourceFetch> Fetches => _fetches;
    public double PreloadMainMs { get; private set; }
    public double PreloadMainMaxMs { get; private set; }

    /// <summary>A preloaded file goes to the disk cache only, not decoded: it is read from there when first used</summary>
    private void RxPreload(MsgResource message) {
        if (!_preloadLeft.Remove(message.ResourceId, out var expected))
            return;

        PreloadBytesLeft -= expected.Size;
        _preloadWriting++;
        CacheFile(message.ResourceId, message.ResourceData, expected.Hash, true);

        // Something waits for it now
        if (_loadingResources.ContainsKey(message.ResourceId))
            LoadReceived(message.ResourceId, message.ResourceData);
    }

    private void CheckPreloadDone() {
        if (PreloadFilesLeft > 0 || !_preloadClock.IsRunning)
            return;

        _preloadClock.Stop();
        if (_preloadLogged)
            return;

        _preloadLogged = true;
        _sawmill.Info($"Preload done: {PreloadFilesDone} files, {PreloadBytesDone / 1024} KB in {PreloadSeconds:0.0} s");
    }

    private readonly List<int> _madeAsk = new();

    /// <summary>
    /// Requests a file the server made at runtime if it's not on disk, before something needs it
    /// </summary>
    private void PreloadMadeFile(int resourceId, byte[] hash) {
        // Already loading or loaded
        _prefetch.Remove(resourceId);
        if (!_preloadOn || _loadingResources.ContainsKey(resourceId) || _resourceCache.ContainsKey(resourceId) ||
            !_sentHashes.ContainsKey(resourceId) || _listHashes.ContainsKey(resourceId) ||
            !_preloadLeft.TryAdd(resourceId, (0, RscHex(hash))))
            return;

        _preloadClock.Start();
        _madeAsk.Add(resourceId);
        if (_madeAsk.Count > 1)
            return;

        // Send all requests of this frame in one message
        _taskManager.RunOnMainThread(() => {
            if (_madeAsk.Count > 0)
                _netManager.ClientSendMessage(new MsgPreloadResources { Ids = _madeAsk.ToArray() });
            _madeAsk.Clear();
        });
    }

    private void RxResource(MsgResource message) {
        if (message.Preload) {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            RxPreload(message);
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            PreloadMainMs += ms;
            PreloadMainMaxMs = Math.Max(PreloadMainMaxMs, ms);
            return;
        }

        // Asked for before the preload came to it: the server takes it off the preload
        if (_preloadLeft.Remove(message.ResourceId, out var preloadEntry)) {
            PreloadBytesLeft -= preloadEntry.Size;
            CheckPreloadDone();
        }

        string? expected = null;
        if (_listHashes.TryGetValue(message.ResourceId, out var listHash))
            expected = RscHex(listHash);
        if (expected != null || message.ResourceData.Length >= MsgResourceHash.MinCachedSize)
            CacheFile(message.ResourceId, message.ResourceData, expected, false);

        if (!_loadingResources.ContainsKey(message.ResourceId)) {
            if (!_resourceCache.ContainsKey(message.ResourceId)) {
                _sentData[message.ResourceId] = message.ResourceData;
                Prefetch(message.ResourceId, message.ResourceData, null);
            }

            return;
        }

        LoadReceived(message.ResourceId, message.ResourceData);
    }

    /// <summary>
    /// Loads a file that was just received. Icons are parsed and decoded on a worker, so they show up a frame or more
    /// later.
    /// </summary>
    private void LoadReceived(int id, byte[] data) {
        if (AsyncDmiDecode && _loadingResources[id].ResourceType == typeof(DMIResource) &&
            !_resourceCache.ContainsKey(id) && !_decodedDmis.ContainsKey(id)) {
            var session = _session;
            System.Threading.Tasks.Task.Run(() => {
                var decoded = DecodeDmi(data);
                _taskManager.RunOnMainThread(() => {
                    if (session != _session || !_loadingResources.ContainsKey(id) || _resourceCache.ContainsKey(id))
                        return;
                    if (decoded != null)
                        _decodedDmis[id] = decoded;
                    ResourceReceived(id, data, true);
                });
            });
            return;
        }

        ResourceReceived(id, data, true);
    }

    /// <summary>On a worker; null if not an image or it fails (the main thread decodes it again and reports the error
    /// there)</summary>
    private static DMIResource.Decoded? DecodeDmi(byte[] data) {
        // Icon files are PNG; sounds and others are not decoded
        if (data.Length < 8 || data[0] != 0x89 || data[1] != 0x50 || data[2] != 0x4E || data[3] != 0x47)
            return null;

        try {
            var decoded = DMIResource.Decode(data);
            System.Threading.Interlocked.Increment(ref DMIResource.DecodesWorker);
            return decoded;
        } catch (Exception) {
            return null;
        }
    }

    private void ResourceReceived(int resourceId, byte[] resourceData, bool downloaded = false) {
        var message = (ResourceId: resourceId, ResourceData: resourceData);
        // A file can change the picture with no change of look (an icon file updated in place)
        OpenDreamClient.Rendering.DreamViewOverlay.RequestRedraw();
        if (_loadingResources.ContainsKey(message.ResourceId)) {
            LoadingResourceEntry entry = _loadingResources[message.ResourceId];
            DreamResource resource;
            if (_resourceCache.ContainsKey(message.ResourceId)) {
                _resourceCache[message.ResourceId].UpdateData(message.ResourceData); //we update instead of replacing so we don't have to replace the handle in everything that uses it
                OpenDreamClient.Rendering.DreamIcon.SharedColorFrames.Clear();
                foreach (var cb in _resourceCache[message.ResourceId].OnUpdateCallbacks)
                    cb.ResourceUpdated();
                resource = _resourceCache[message.ResourceId];
            } else {
                resource = LoadResourceFromData(
                    entry.ResourceType,
                    message.ResourceId,
                    message.ResourceData);
                _resourceCache[message.ResourceId] = resource;
            }

            foreach (Action<DreamResource> callback in entry.LoadCallbacks) {
                try {
                    callback.Invoke(resource);
                } catch (Exception e) {
                    _sawmill.Fatal($"Exception while calling resource load callback: {e.Message}");
                }
            }

            _loadingResources.Remove(message.ResourceId);
            if (_fetches.Count < 20000)
                _fetches.Add(new ResourceFetch(_connectClock.Elapsed.TotalSeconds, resourceId, entry.ResourceType.Name, resourceData.Length,
                    System.Diagnostics.Stopwatch.GetElapsedTime(entry.Started).TotalMilliseconds, downloaded, entry.Asked));
        } else {
            throw new Exception($"Received unexpected resource packet for resource id {message.ResourceId}");
        }
    }

    public event Action? ResourceUpdated;

    private void RxResourceUpdateNotification(MsgNotifyResourceUpdate message) {
        ResourceUpdated?.Invoke();
        _sentHashes.Remove(message.ResourceId);
        _sentData.Remove(message.ResourceId);
        _prefetch.Remove(message.ResourceId);
        _listHashes.Remove(message.ResourceId);
        _unwritten.Remove(message.ResourceId);
        if (_preloadLeft.Remove(message.ResourceId, out var old)) {
            PreloadBytesLeft -= old.Size;
            CheckPreloadDone();
        }

        if (!_loadingResources.ContainsKey(message.ResourceId) && _resourceCache.TryGetValue(message.ResourceId, out var cached)) { //either we're already requesting it, or we don't have it so don't need to update
            _sawmill.Debug($"Resource id {message.ResourceId} was updated, reloading");
            _loadingResources[message.ResourceId] = new LoadingResourceEntry(cached.GetType());
            var msg = new MsgRequestResource { ResourceId = message.ResourceId };
            _netManager.ClientSendMessage(msg);
        }
    }

    private void RxLookupResourceResponse(MsgLookupResourceResponse message) {
        if (_pendingResourceLookups.Remove(message.ResourcePathOrRef, out var pendingResourceLookup)) {
            if (message.Success) {
                _resourcePathToIdCache[message.ResourcePathOrRef] = message.ResourceId;
                foreach (var successCallback in pendingResourceLookup.SuccessCallbacks)
                    successCallback.Invoke(message.ResourceId);
            } else
                foreach (var failureCallback in pendingResourceLookup.FailureCallbacks)
                    failureCallback.Invoke();
        } else {
            throw new Exception($"Recieved unexpected resource lookup response for {message.ResourcePathOrRef} (id: {message.ResourceId})");
        }
    }

    private void RxLoadResource(MsgLoadResource message) {
        if (message.Kind == MsgLoadResource.FileKind.Sound)
            LoadResourceAsync<ResourceSound>(message.ResourceId, _ => { });
        else
            LoadResourceAsync<DMIResource>(message.ResourceId, _ => { });
    }

    public void LoadResourceAsync<T>(int resourceId, Action<T> onLoadCallback) where T : DreamResource {
        DreamResource? resource = GetCachedResource(resourceId);

        if (resource != null) {
            onLoadCallback.Invoke((T)resource);
            return;
        }

        // Check if file exists in local Robust resources.
        if (_resourceManager.TryContentFileRead($"/Rsc/{resourceId}", out var stream)) {
            byte[] data;
            using (stream) {
                data = stream.CopyToArray();
            }

            _sawmill.Verbose($"File existed locally, skipping server request: {resourceId}");

            resource = LoadResourceFromData(typeof(T), resourceId, data);

            onLoadCallback((T)resource);
            return;
        }

        // An icon file sent ahead whose worker decode is not there (dropped after 60 s unused, as a /tg/ blast's
        // effect icons sent at join): read and decoded on a worker, loaded a frame or more later (PERF-44)
        var onWorker = typeof(T) == typeof(DMIResource) && AsyncDmiDecode && !_loadingResources.ContainsKey(resourceId) &&
                       !_prefetch.ContainsKey(resourceId) && !_decodedDmis.ContainsKey(resourceId);

        // Sent before it was asked for
        if (_sentData.Remove(resourceId, out var sentData)) {
            if (onWorker) {
                LoadOnWorker(resourceId, typeof(T), sentData, null, loaded => onLoadCallback((T)loaded));
                return;
            }

            TakePrefetch(resourceId);
            onLoadCallback((T)LoadResourceFromData(typeof(T), resourceId, sentData));
            return;
        }

        // Just received and not written yet, so there's nothing to read on disk
        if (!_loadingResources.ContainsKey(resourceId) && _unwritten.TryGetValue(resourceId, out var unwritten)) {
            _sentHashes.Remove(resourceId);
            LoadOnWorker(resourceId, typeof(T), unwritten, null, loaded => onLoadCallback((T)loaded));
            return;
        }

        var download = _preloadLeft.ContainsKey(resourceId);
        if (download)
            _sentHashes.Remove(resourceId);

        if (_sentHashes.Remove(resourceId, out var sentHash) && !_loadingResources.ContainsKey(resourceId)) {
            if (onWorker) {
                LoadOnWorker(resourceId, typeof(T), null, sentHash, loaded => onLoadCallback((T)loaded));
                return;
            }

            // The prefetch's read when it had the file; else (none, not there, bad) the main thread's read, which
            // deletes a bad file
            var cached = TakePrefetch(resourceId) ?? ReadCachedFile(resourceId, sentHash);
            if (cached != null) {
                onLoadCallback((T)LoadResourceFromData(typeof(T), resourceId, cached));
                return;
            }

            download = true; // Not on disk: the hash would only come again
        }

        // We already have its hash from the server's list
        if (!download && !_loadingResources.ContainsKey(resourceId) && _listHashes.TryGetValue(resourceId, out var listHash)) {
            LoadOnWorker(resourceId, typeof(T), null, listHash, loaded => onLoadCallback((T)loaded));
            return;
        }

        // File does not exist locally. Send a request to the server.
        if (!_loadingResources.ContainsKey(resourceId)) {
            _loadingResources[resourceId] = new LoadingResourceEntry(typeof(T), true);

            var msg = new MsgRequestResource { ResourceId = resourceId, Download = download };
            _netManager.ClientSendMessage(msg);

            var timeout = _cfg.GetCVar(OpenDreamCVars.DownloadTimeout);
            Robust.Shared.Timing.Timer.Spawn(TimeSpan.FromSeconds(timeout), () => {
                if (_loadingResources.ContainsKey(resourceId)) {
                    _sawmill.Warning(
                        $"Resource id {resourceId} was requested, but is still not received {timeout} seconds later.");
                }
            });
        }

        _loadingResources[resourceId].LoadCallbacks.Add(loadedResource => {
            onLoadCallback.Invoke((T)loadedResource);
        });
    }

    private bool AsyncDmiDecode => _cfg.GetCVar(OpenDreamCVars.DmiDecodeAsync);

    /// <summary>
    /// An icon file loaded as one still on the way: its data (or its cache file, by hash) read and decoded on a worker,
    /// then loaded on the main thread. Its looks wait meanwhile, as for a file not received yet.
    /// </summary>
    private void LoadOnWorker(int id, Type type, byte[]? data, byte[]? hash, Action<DreamResource> callback) {
        var entry = new LoadingResourceEntry(type);
        entry.LoadCallbacks.Add(callback);
        _loadingResources[id] = entry;
        var session = _session;
        System.Threading.Tasks.Task.Run(() => {
            var bytes = data ?? ReadCachedFile(id, hash!, false);
            var decoded = bytes != null && type == typeof(DMIResource) ? DecodeDmi(bytes) : null;
            _taskManager.RunOnMainThread(() => {
                if (session != _session || !_loadingResources.ContainsKey(id) || _resourceCache.ContainsKey(id))
                    return;
                if (decoded != null)
                    _decodedDmis[id] = decoded;
                // Not on disk or bad: the main thread's read deletes a bad file, then asks for a download
                CachedFileRead(id, bytes ?? ReadCachedFile(id, hash!));
            });
        });
    }

    // Counts disconnects: a worker's result for the last server's resource id is dropped
    private int _session;

    // Icon files decoded on a worker, for the main thread's load (taken by LoadResourceFromData)
    private readonly Dictionary<int, DMIResource.Decoded> _decodedDmis = new();

    // Files sent ahead (a hash, small data): read and decoded on workers as they come
    private readonly Dictionary<int, System.Threading.Tasks.Task<(byte[]? Data, DMIResource.Decoded? Decoded)>>
        _prefetch = new();

    private readonly Queue<(int Id, DateTime At)> _prefetchOrder = new();
    private static readonly TimeSpan PrefetchKeep = TimeSpan.FromSeconds(60);

    /// <summary>Prefetched files a load used, and Stopwatch ticks the main thread waited for them (test probe)</summary>
    public static long PrefetchUsed, PrefetchWaitTicks;

    /// <summary>
    /// A file sent ahead (the icons of new appearances, before the states that use them): read and decoded on a
    /// worker now, many at once. The load stays in the same frame as before (a new atom is drawn whole at once); it
    /// waits only for what is left of its own file's decode (/tg/'s join: 290 icon files decoded one by one in the
    /// frame took 436 ms).
    /// </summary>
    private void Prefetch(int resourceId, byte[]? data, byte[]? hash) {
        if (!AsyncDmiDecode || _prefetch.ContainsKey(resourceId))
            return;

        // A decoded image not loaded in a while is dropped (memory): its load decodes it in the frame
        var now = DateTime.UtcNow;
        while (_prefetchOrder.TryPeek(out var old) && now - old.At > PrefetchKeep) {
            _prefetchOrder.Dequeue();
            if (_prefetch.TryGetValue(old.Id, out var stale) && stale.IsCompleted) {
                _prefetch.Remove(old.Id);
                stale.GetAwaiter().GetResult().Decoded?.Image.Dispose();
            }
        }

        _prefetchOrder.Enqueue((resourceId, now));
        var session = _session;
        _prefetch[resourceId] = System.Threading.Tasks.Task.Run(() => {
            var bytes = data ?? ReadCachedFile(resourceId, hash!, false);
            if (bytes == null) {
                _taskManager.RunOnMainThread(() => {
                    if (session == _session)
                        PreloadMadeFile(resourceId, hash!);
                });
            }

            return (bytes, bytes != null ? DecodeDmi(bytes) : null);
        });
    }

    /// <summary>The prefetch of a file: waits for it, keeps its decode for the load, gives its data (null: none or
    /// not read)</summary>
    private byte[]? TakePrefetch(int resourceId) {
        if (!_prefetch.Remove(resourceId, out var task))
            return null;

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var (data, decoded) = task.GetAwaiter().GetResult();
        PrefetchWaitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        PrefetchUsed++;
        if (decoded != null)
            _decodedDmis[resourceId] = decoded;
        return data;
    }

    private DreamResource LoadResourceFromData(Type resourceType, int resourceId, byte[] data) {
        _decodedDmis.Remove(resourceId, out var decoded);
        object[] args = resourceType == typeof(DMIResource)
            ? new object[] { resourceId, data, _clyde, _taskManager, _mainThreadId, decoded! }
            : new object[] { resourceId, data };

        var dipAt = LoopStats.DipOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var resource = (DreamResource)_typeFactory.CreateInstance(resourceType, args);
        if (dipAt != 0) {
            LoopStats.DipAddTicks("res_make " + resourceType.Name + "_us",
                System.Diagnostics.Stopwatch.GetTimestamp() - dipAt);
            LoopStats.DipAdd("res_kb " + resourceType.Name, data.Length / 1024);
        }

        _resourceCache[resourceId] = resource;
        return resource;
    }

    public ResPath GetCacheFilePath(string filename) {
        EnsureCacheDirectory();

        return _cacheDirectory / NormalizeCacheFilename(filename);
    }

    public ResPath CreateCacheFile(string filename, string data) {
        EnsureCacheDirectory();

        // in BYOND when filename is a path everything except the filename at the end gets ignored - meaning all resource files end up directly in the cache folder
        var path = GetCacheFilePath(filename);
        WriteCacheFile(path, Encoding.UTF8.GetBytes(data));
        return new ResPath(filename);
    }

    public ResPath CreateCacheFile(string filename, byte[] data) {
        EnsureCacheDirectory();

        // in BYOND when filename is a path everything except the filename at the end gets ignored - meaning all resource files end up directly in the cache folder
        var path = GetCacheFilePath(filename);
        WriteCacheFile(path, data);
        return new ResPath(filename);
    }

    private void WriteCacheFile(ResPath path, ReadOnlySpan<byte> data) {
        var tempPath = new ResPath($"{path}.{Guid.NewGuid():N}.tmp");
        _resourceManager.UserData.WriteAllBytes(tempPath, data);

        if (_resourceManager.UserData.Exists(path))
            _resourceManager.UserData.Delete(path);

        using (var source = _resourceManager.UserData.Open(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var destination = _resourceManager.UserData.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) {
            source.CopyTo(destination);
        }

        _resourceManager.UserData.Delete(tempPath);
    }

    /// <summary>
    /// Blocking check for a cached file from `browse_rsc()`, on a browser request's own thread.
    /// A file sent with browse_rsc() whose data is on its way: wait until it is here or the connection is gone, as
    /// BYOND's page waits for the files sent before it. A wait of 5 s from the last part gave up on files still
    /// coming: on a slow link with drops no part came for 6 s, and the page's retries failed at once.
    /// A file not sent yet: ask the server once and wait up to 100 ms; later asks give false at once.
    /// </summary>
    /// <param name="filename">filepath of the cached resource (eg `./foo.png`)</param>
    public bool EnsureCacheFile(string filename) {
        filename = NormalizeCacheFilename(filename);
        var actualPath = GetCacheFilePath(filename);
        if (_resourceManager.UserData.Exists(actualPath)) {
            return true;
        }

        var start = DateTime.UtcNow;
        var askEnd = start;
        lock (_browseRscLock) {
            if (!_activeBrowseRscRequests.Contains(filename) && _speculativeBrowseRscRequests.Add(filename)) {
                // The browser can ask before the browse_rsc() message is here. The server answers when it permits
                // the file (now for a resource ref, else at its browse_rsc()).
                askEnd = start.AddMilliseconds(100);
                _taskManager.RunOnMainThread(() =>
                    _netManager.ServerChannel?.SendMessage(new MsgBrowseResourceRequest { Filename = filename }));
            }

            while (true) {
                if (_resourceManager.UserData.Exists(actualPath))
                    return true;

                // Reliable delivery: it comes, or the connection drops (Disconnect wakes this)
                if (_activeBrowseRscRequests.Contains(filename) || _browseRscComing.Contains(filename)) {
                    Monitor.Wait(_browseRscLock, 1000);
                    continue;
                }

                var left = askEnd - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                    break;

                Monitor.Wait(_browseRscLock, left);
            }
        }

        _sawmill.Debug($"Cache was ensured for {filename}, but it is not here after {(DateTime.UtcNow - start).TotalMilliseconds:F0} ms.");
        return false;
    }

    public bool IsLoaded(int resourceId) {
        return _resourceCache.ContainsKey(resourceId);
    }

    public bool NeedsDownload(int resourceId) {
        if (_resourceCache.ContainsKey(resourceId) || _sentData.ContainsKey(resourceId))
            return false;
        if (_unwritten.ContainsKey(resourceId))
            return false;
        if (_loadingResources.ContainsKey(resourceId) || _preloadLeft.ContainsKey(resourceId))
            return true;
        if (_sentHashes.TryGetValue(resourceId, out var hash) || _listHashes.TryGetValue(resourceId, out hash))
            return !_resourceManager.UserData.Exists(RscCachePath(hash));

        return !_resourceManager.ContentFileExists($"/Rsc/{resourceId}");
    }

    private DreamResource? GetCachedResource(int resourceId) {
        _resourceCache.TryGetValue(resourceId, out var cached);

        return cached;
    }

    /// <summary>
    /// Used for lookup of resource IDs from paths and ref strings.
    /// Note that this will fail for any resource that has not already been loaded by the server.
    /// </summary>
    /// <param name="resourcePathOrRef"></param>Either a path 'path/to/resource.dmi' or a ref '\ref[0xDEADBEEF]'
    /// <param name="onSuccess"></param>Action to invoke on successful lookup
    /// <param name="onFailure"></param>Action to invoke on failed lookup (ie, the server does not have a loaded resource that matches this string)
    public void LookupResourceAsync(string resourcePathOrRef, Action<int> onSuccess, Action onFailure) {
        if (_resourcePathToIdCache.TryGetValue(resourcePathOrRef, out var resourceId)) {
            onSuccess.Invoke(resourceId);
            return;
        }

        if (!_pendingResourceLookups.ContainsKey(resourcePathOrRef)) {
            _pendingResourceLookups[resourcePathOrRef] = new PendingResourceLookup();
            _pendingResourceLookups[resourcePathOrRef].SuccessCallbacks.Add(onSuccess);
            _pendingResourceLookups[resourcePathOrRef].FailureCallbacks.Add(onFailure);

            var msg = new MsgLookupResource { ResourcePathOrRef = resourcePathOrRef };
            _netManager.ClientSendMessage(msg);

            var timeout = _cfg.GetCVar(OpenDreamCVars.DownloadTimeout);
            Robust.Shared.Timing.Timer.Spawn(TimeSpan.FromSeconds(timeout), () => {
                if (_pendingResourceLookups.TryGetValue(resourcePathOrRef, out var pendingLookup)) {
                    _sawmill.Warning(
                        $"Resource id {resourcePathOrRef} lookup was requested, but is still not received {timeout} seconds later.");
                    foreach (var failureCallback in pendingLookup.FailureCallbacks)
                        failureCallback.Invoke();
                }
            });
        } else {
            _pendingResourceLookups[resourcePathOrRef].SuccessCallbacks.Add(onSuccess);
            _pendingResourceLookups[resourcePathOrRef].FailureCallbacks.Add(onFailure);
        }
    }

    private struct LoadingResourceEntry(Type resourceType, bool asked = false) {
        public readonly long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        public readonly bool Asked = asked;
        public readonly Type ResourceType = resourceType;
        public readonly List<Action<DreamResource>> LoadCallbacks = new();
    }

    private struct PendingResourceLookup() {
        public readonly List<Action<int>> SuccessCallbacks = new();
        public readonly List<Action> FailureCallbacks = new();
    }
}
