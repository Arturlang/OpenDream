using System.Diagnostics;
using System.Threading.Tasks;

namespace OpenDreamRuntime.Resources;

/// <summary>
/// The preloads of resource files to clients: which file goes to which client, and when. Each client gets at most
/// opendream.preload_rate, and all clients together at most opendream.preload_rate_total, split evenly.
/// Files are read on other threads, a quarter second of the rate ahead: the game thread only sends them.
/// </summary>
public sealed class PreloadScheduler<TClient> where TClient : notnull {
    public sealed class Preload {
        public readonly Queue<(int Id, int Size)> Files = new();
        public readonly HashSet<int> Queued = new();
        /// <summary>Files read ahead, in the order to send</summary>
        public readonly Queue<(int Id, int Size, Task<byte[]?> Data)> Reads = new();
        public long ReadBytes;
        public double Budget;
        public long BytesSent;
        public int FilesSent;
        public double GameMs, MaxMs;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
    }

    private readonly Dictionary<TClient, Preload> _preloads = new();

    public int Count => _preloads.Count;

    /// <summary>Files the client's preload has not sent yet (0: it has none)</summary>
    public int FilesLeft(TClient client) =>
        _preloads.TryGetValue(client, out var preload) ? preload.Files.Count + preload.Reads.Count : 0;

    /// <summary>Bytes per second for each client: rate, or less when the clients together would get more than total</summary>
    public static double Share(double rate, double total, int clients) {
        if (clients <= 0 || total <= 0)
            return rate;

        return Math.Min(rate, total / clients);
    }

    /// <summary>A new preload for the client, in the given order. Gives the count of files queued.</summary>
    public int Start(TClient client, IEnumerable<(int Id, int Size)> files) {
        var preload = new Preload();
        foreach (var file in files) {
            if (preload.Queued.Add(file.Id))
                preload.Files.Enqueue(file);
        }

        if (preload.Files.Count == 0) {
            _preloads.Remove(client);
            return 0;
        }

        _preloads[client] = preload;
        return preload.Files.Count;
    }

    /// <summary>Ends the client's preload (it left). Gives the files it did not get, or -1 if it had no preload.</summary>
    public int Stop(TClient client) {
        if (!_preloads.Remove(client, out var preload))
            return -1;

        return preload.Files.Count + preload.Reads.Count;
    }

    /// <summary>The file was asked for and sent: the preload does not send it again</summary>
    public void Forget(TClient client, int id) {
        if (_preloads.TryGetValue(client, out var preload))
            preload.Queued.Remove(id);
    }

    /// <summary>
    /// Sends each client the files its share of the rate allows since the last update. read(id) gives a file's
    /// data (null if it is gone); send(client, id, data) is false if the client cannot take it now: it stays first.
    /// Gives the preloads that are done. release(data), if given, gets each read's data once the preload is done with
    /// it (sent or no longer wanted); lengthOf(data) is its length (a pooled buffer is longer than the file).
    /// </summary>
    public List<(TClient Client, Preload Preload)>? Update(double seconds, double rate, double total,
        Func<int, Task<byte[]?>> read, Func<TClient, int, byte[], bool> send, Action<byte[]>? release = null,
        Func<byte[], int>? lengthOf = null) {
        if (_preloads.Count == 0)
            return null;

        List<(TClient, Preload)>? done = null;
        var share = Share(rate, total, _preloads.Count);
        foreach (var (client, preload) in _preloads) {
            var t0 = Stopwatch.GetTimestamp();
            // Not more than a quarter second of data saved up
            preload.Budget = Math.Min(preload.Budget + share * seconds, share / 4);
            ReadAhead(preload, share / 4, read);
            while (preload.Budget > 0 && preload.Reads.TryPeek(out var file)) {
                if (preload.Queued.Contains(file.Id)) {
                    if (!file.Data.IsCompleted)
                        break;

                    var data = file.Data.IsCompletedSuccessfully ? file.Data.GetAwaiter().GetResult() : null;
                    if (data != null) {
                        if (!send(client, file.Id, data))
                            break;

                        var length = lengthOf?.Invoke(data) ?? data.Length;
                        preload.Budget -= length;
                        preload.BytesSent += length;
                        preload.FilesSent++;
                    }
                }

                if (release != null && file.Data.IsCompletedSuccessfully && file.Data.GetAwaiter().GetResult() is { } done1)
                    release(done1);
                preload.Reads.Dequeue();
                preload.ReadBytes -= file.Size;
                preload.Queued.Remove(file.Id);
                ReadAhead(preload, share / 4, read);
            }

            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            preload.GameMs += ms;
            preload.MaxMs = Math.Max(preload.MaxMs, ms);
            if ((preload.Files.Count == 0 && preload.Reads.Count == 0) || rate <= 0)
                (done ??= new()).Add((client, preload));
        }

        if (done != null) {
            foreach (var (client, _) in done)
                _preloads.Remove(client);
        }

        return done;
    }

    /// <summary>Starts reads of the next files, up to `bytes` ahead (at least one file)</summary>
    private static void ReadAhead(Preload preload, double bytes, Func<int, Task<byte[]?>> read) {
        while ((preload.Reads.Count == 0 || preload.ReadBytes < bytes) && preload.Files.TryDequeue(out var file)) {
            if (!preload.Queued.Contains(file.Id))
                continue;

            preload.Reads.Enqueue((file.Id, file.Size, read(file.Id)));
            preload.ReadBytes += file.Size;
        }
    }
}
