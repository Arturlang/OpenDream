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

    void LookupResourceAsync(string resourcePath, Action<int> onSuccess, Action onFailure);

    ResPath GetCacheFilePath(string filename);
    public bool EnsureCacheFile(string filename, int timeoutSeconds = 5);

    /// <summary>If the resource is loaded: a load would give it at once</summary>
    bool IsLoaded(int resourceId);

    int PreloadFilesLeft { get; }
    long PreloadBytesLeft { get; }
    int PreloadFilesDone { get; }
    long PreloadBytesDone { get; }
    double PreloadSeconds { get; }
}

internal sealed partial class DreamResourceManager : IDreamResourceManager {
    private readonly Dictionary<int, LoadingResourceEntry> _loadingResources = new();
    private readonly Dictionary<int, DreamResource> _resourceCache = new();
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

    private readonly HashSet<string> _activeBrowseRscRequests = new();
    private readonly Dictionary<string, DateTime> _lastSpeculativeBrowseRscRequest = new();
    private readonly object _browseRscLock = new();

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

        // Resource ids are the server's. Kept over a reconnect, the next server's ids gave the old files, or a load
        // that never came: icons had no texture, and the map drew black and took no clicks
        _netManager.Disconnect += (_, _) => {
            _loadingResources.Clear();
            _resourceCache.Clear();
            _sentHashes.Clear();
            _sentData.Clear();
            _pendingResourceLookups.Clear();
            _resourcePathToIdCache.Clear();
            lock (_browseRscLock) {
                _activeBrowseRscRequests.Clear();
                _lastSpeculativeBrowseRscRequest.Clear();
            }

            _cacheDirectory = default;
            _liveHashes = null;
            _preloadLeft.Clear();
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

        _cacheDirectory = new ResPath($"/OpenDream/Cache/{address}");
        _resourceManager.UserData.CreateDir(_cacheDirectory);
        if (!_resourceManager.UserData.Exists(_cacheDirectory))
            throw new Exception($"Could not create cache directory at {_cacheDirectory}");

        _sawmill.Debug($"Cache directory is {_cacheDirectory}");
    }

    private void RxBrowseResource(MsgBrowseResource message) {
        var filename = NormalizeCacheFilename(message.Filename);
        var cacheFilePath = GetCacheFilePath(filename);

        _sawmill.Verbose($"Received cache check for {filename} hash: {BitConverter.ToString(message.DataHash)}");
        EnsureCacheDirectory();
        if(_resourceManager.UserData.Exists(cacheFilePath) && GetFileHash(cacheFilePath).SequenceEqual(message.DataHash)){
            _sawmill.Verbose($"Cache hit for {filename}");
        } else {
            var requestAlreadyActive = false;
            lock (_browseRscLock) {
                requestAlreadyActive = !_activeBrowseRscRequests.Add(filename);
            }

            if (_resourceManager.UserData.Exists(cacheFilePath)) {
                _sawmill.Debug($"Cache hit for {filename} but hashes did not match (hash: {BitConverter.ToString(GetFileHash(cacheFilePath))}). Re-requesting!");
                _resourceManager.UserData.Delete(cacheFilePath);
            } else {
                _sawmill.Debug($"Cache miss for {filename}, requesting from server.");
            }

            // A browser subresource can request a file before the server has permitted it with browse_rsc().
            // That speculative request can sit in _activeBrowseRscRequests without producing data. When the
            // authoritative browse_rsc() announcement arrives, ask again even if the speculative request is
            // still marked active.
            if (requestAlreadyActive)
                _sawmill.Debug($"Browse_rsc announcement arrived while {filename} already had an active request. Re-requesting now that it is permitted.");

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

        bool expected;
        lock (_browseRscLock) {
            expected = _activeBrowseRscRequests.Remove(filename);
            _lastSpeculativeBrowseRscRequest.Remove(filename);
        }

        if (!expected)
            _sawmill.Debug($"Received a browse_rsc response for a file we were no longer waiting for: {filename}");

        EnsureCacheDirectory();
        CreateCacheFile(filename, message.Data);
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

    /// <summary>Hashes (hex) of the connected server's resource files. Only these are written to the cache.</summary>
    private HashSet<string>? _liveHashes;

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
        var live = new HashSet<string>();
        var count = Math.Min(message.Ids.Length, message.Hashes.Length / MsgResourceHash.HashLength);
        var hexes = new string[count];
        for (var i = 0; i < count; i++) {
            hexes[i] = RscHex(message.Hashes.AsSpan(i * MsgResourceHash.HashLength, MsgResourceHash.HashLength));
            live.Add(hexes[i]);
        }

        _liveHashes = live;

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
                PreloadBytesLeft += message.Sizes[i];
            }

            if (ids.Count > 0) {
                _preloadClock.Restart();
                _sawmill.Info($"Preload: {ids.Count} files, {PreloadBytesLeft / 1024} KB not in the cache");
                _netManager.ClientSendMessage(new MsgPreloadResources { Ids = ids.ToArray() });
            }

            var text = new StringBuilder();
            text.Append(Today()).Append('\n');
            foreach (var hash in live)
                text.Append(hash).Append('\n');
            // Colons are not legal in a Windows file name
            var server = channel.RemoteEndPoint.ToString().Replace(':', '.').Replace('[', '_').Replace(']', '_');
            userData.WriteAllText(RscServersDirectory / (server + ".txt"), text.ToString());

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

    private byte[]? ReadCachedFile(int resourceId, byte[] hash) {
        try {
            var path = RscCachePath(hash);
            if (!_resourceManager.UserData.Exists(path))
                return null;

            var data = _resourceManager.UserData.ReadAllBytes(path);
            // A file cut short by a crash
            if (RscHash(data).SequenceEqual(hash))
                return data;

            _resourceManager.UserData.Delete(path);
        } catch (IOException e) {
            _sawmill.Warning($"Resource cache read failed for id {resourceId}: {e.Message}");
        }

        return null;
    }

    private void RxResourceHash(MsgResourceHash message) {
        if (!_loadingResources.ContainsKey(message.ResourceId)) {
            if (!_resourceCache.ContainsKey(message.ResourceId))
                _sentHashes[message.ResourceId] = message.Hash;
            return;
        }

        var data = ReadCachedFile(message.ResourceId, message.Hash);
        if (data != null) {
            ResourceReceived(message.ResourceId, data);
            return;
        }

        _netManager.ClientSendMessage(new MsgRequestResource { ResourceId = message.ResourceId, Download = true });
    }

    /// <summary>Preload files not here yet: size and hash (hex)</summary>
    private readonly Dictionary<int, (int Size, string Hash)> _preloadLeft = new();
    private readonly System.Diagnostics.Stopwatch _preloadClock = new();

    /// <summary>For tests (probe status): the preload's files and bytes left, and those it wrote to the cache</summary>
    public int PreloadFilesLeft => _preloadLeft.Count;
    public long PreloadBytesLeft { get; private set; }
    public int PreloadFilesDone { get; private set; }
    public long PreloadBytesDone { get; private set; }
    public double PreloadSeconds => _preloadClock.Elapsed.TotalSeconds;

    /// <summary>A preloaded file goes to the disk cache only, not decoded: it is read from there when first used</summary>
    private void RxPreload(MsgResource message) {
        if (!_preloadLeft.Remove(message.ResourceId, out var expected))
            return;

        PreloadBytesLeft -= expected.Size;
        var hash = RscHash(message.ResourceData);
        if (RscHex(hash) != expected.Hash) {
            _sawmill.Warning($"Preload: resource id {message.ResourceId} does not match its hash");
        } else {
            try {
                var path = RscCachePath(hash);
                if (!_resourceManager.UserData.Exists(path)) {
                    _resourceManager.UserData.CreateDir(RscCacheDirectory);
                    WriteCacheFile(path, message.ResourceData);
                }

                PreloadFilesDone++;
                PreloadBytesDone += message.ResourceData.Length;
            } catch (IOException e) {
                _sawmill.Warning($"Preload: cache write failed for id {message.ResourceId}: {e.Message}");
            }
        }

        // Something waits for it now
        if (_loadingResources.ContainsKey(message.ResourceId))
            ResourceReceived(message.ResourceId, message.ResourceData);

        if (_preloadLeft.Count == 0) {
            _preloadClock.Stop();
            _sawmill.Info($"Preload done: {PreloadFilesDone} files, {PreloadBytesDone / 1024} KB in {PreloadSeconds:0.0} s");
        }
    }

    private void RxResource(MsgResource message) {
        if (message.Preload) {
            RxPreload(message);
            return;
        }

        // Asked for before the preload came to it: the server takes it off the preload
        if (_preloadLeft.Remove(message.ResourceId, out var preloadEntry)) {
            PreloadBytesLeft -= preloadEntry.Size;
            if (_preloadLeft.Count == 0)
                _preloadClock.Stop();
        }

        if (!_loadingResources.ContainsKey(message.ResourceId)) {
            if (!_resourceCache.ContainsKey(message.ResourceId))
                _sentData[message.ResourceId] = message.ResourceData;
            return;
        }

        // A file made while the game runs is not in the server's list: it would be deleted at the next connect
        if (message.ResourceData.Length >= MsgResourceHash.MinCachedSize && _liveHashes != null) {
            try {
                var hash = RscHash(message.ResourceData);
                var path = RscCachePath(hash);
                if (_liveHashes.Contains(RscHex(hash)) && !_resourceManager.UserData.Exists(path)) {
                    _resourceManager.UserData.CreateDir(RscCacheDirectory);
                    WriteCacheFile(path, message.ResourceData);
                }
            } catch (IOException e) {
                _sawmill.Warning($"Resource cache write failed for id {message.ResourceId}: {e.Message}");
            }
        }

        ResourceReceived(message.ResourceId, message.ResourceData);
    }

    private void ResourceReceived(int resourceId, byte[] resourceData) {
        var message = (ResourceId: resourceId, ResourceData: resourceData);
        if (_loadingResources.ContainsKey(message.ResourceId)) {
            LoadingResourceEntry entry = _loadingResources[message.ResourceId];
            DreamResource resource;
            if (_resourceCache.ContainsKey(message.ResourceId)) {
                _resourceCache[message.ResourceId].UpdateData(message.ResourceData); //we update instead of replacing so we don't have to replace the handle in everything that uses it
                _resourceCache[message.ResourceId].OnUpdateCallbacks.ForEach(cb => cb.Invoke());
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
        } else {
            throw new Exception($"Received unexpected resource packet for resource id {message.ResourceId}");
        }
    }

    private void RxResourceUpdateNotification(MsgNotifyResourceUpdate message) {
        _sentHashes.Remove(message.ResourceId);
        _sentData.Remove(message.ResourceId);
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

        // Sent before it was asked for
        if (_sentData.Remove(resourceId, out var sentData)) {
            onLoadCallback((T)LoadResourceFromData(typeof(T), resourceId, sentData));
            return;
        }

        var download = false;
        if (_sentHashes.Remove(resourceId, out var sentHash) && !_loadingResources.ContainsKey(resourceId)) {
            var cached = ReadCachedFile(resourceId, sentHash);
            if (cached != null) {
                onLoadCallback((T)LoadResourceFromData(typeof(T), resourceId, cached));
                return;
            }

            download = true; // Not on disk: the hash would only come again
        }

        // File does not exist locally. Send a request to the server.
        if (!_loadingResources.ContainsKey(resourceId)) {
            _loadingResources[resourceId] = new LoadingResourceEntry(typeof(T));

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

    private DreamResource LoadResourceFromData(Type resourceType, int resourceId, byte[] data) {
        object[] args = resourceType == typeof(DMIResource)
            ? new object[] { resourceId, data, _clyde, _taskManager, _mainThreadId }
            : new object[] { resourceId, data };

        var resource = (DreamResource)_typeFactory.CreateInstance(resourceType, args);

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
    /// Blocking check for the existence of a cached file from `browse_rsc()`. Returns true when the file is ready, or returns false if the file is not ready within timeoutSeconds.
    /// </summary>
    /// <param name="filename">filepath of the cached resource (eg `./foo.png`)</param>
    /// <param name="timeoutSeconds">how long to block for while waiting for the resource. Default 5 seconds.</param>
    /// <returns></returns>
    public bool EnsureCacheFile(string filename, int timeoutSeconds = 5) {
        filename = NormalizeCacheFilename(filename);
        var actualPath = GetCacheFilePath(filename);
        if (_resourceManager.UserData.Exists(actualPath)) {
            return true;
        }

        lock (_browseRscLock) {
            if (_activeBrowseRscRequests.Add(filename)) {
                var now = DateTime.UtcNow;
                if (_lastSpeculativeBrowseRscRequest.TryGetValue(filename, out var lastRequest) &&
                    now - lastRequest < TimeSpan.FromSeconds(2)) {
                    _activeBrowseRscRequests.Remove(filename);
                    return false;
                }

                _lastSpeculativeBrowseRscRequest[filename] = now;

                // The embedded browser can request subresources before the browse_rsc()
                // announcement packet has been processed locally. Ask the server; it
                // will only answer if this file was actually permitted.
                _netManager.ServerChannel?.SendMessage(new MsgBrowseResourceRequest { Filename = filename });
            } else {
                _sawmill.Debug($"Cache was ensured for {filename}, but it is already waiting for browse_rsc data.");
                return false;
            }
        }

        // Browser subresource requests run on CEF's request path, so keep speculative
        // waits short. A later browse_rsc() announcement will re-request even while
        // this filename is marked active.
        DateTime thresholdTime = DateTime.Now.AddMilliseconds(100);
        while (!_resourceManager.UserData.Exists(actualPath) && DateTime.Now < thresholdTime) {
            Task.Delay(10).GetAwaiter().GetResult();
        }

        if (_resourceManager.UserData.Exists(actualPath))
            return true;

        lock (_browseRscLock) {
            _activeBrowseRscRequests.Remove(filename);
        }

        _sawmill.Debug($"Cache was ensured for {filename}, but it did not arrive after requesting it from the server.");
        return false;
    }

    public bool IsLoaded(int resourceId) {
        return _resourceCache.ContainsKey(resourceId);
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

    private struct LoadingResourceEntry(Type resourceType) {
        public readonly Type ResourceType = resourceType;
        public readonly List<Action<DreamResource>> LoadCallbacks = new();
    }

    private struct PendingResourceLookup() {
        public readonly List<Action<int>> SuccessCallbacks = new();
        public readonly List<Action> FailureCallbacks = new();
    }
}
