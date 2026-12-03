using System.Diagnostics;

namespace OpenDreamRuntime.Resources;

/// <summary>
/// The preloads of resource files to clients: which file goes to which client, and when. Each client gets at most
/// opendream.preload_rate, and all clients together at most opendream.preload_rate_total, split evenly.
/// </summary>
public sealed class PreloadScheduler<TClient> where TClient : notnull {
    public sealed class Preload {
        public readonly Queue<(int Id, int Size)> Files = new();
        public readonly HashSet<int> Queued = new();
        public double Budget;
        public long BytesSent;
        public int FilesSent;
        public double GameMs, MaxMs;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
    }

    private readonly Dictionary<TClient, Preload> _preloads = new();

    public int Count => _preloads.Count;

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

    public void Stop(TClient client) {
        _preloads.Remove(client);
    }

    /// <summary>The file was asked for and sent: the preload does not send it again</summary>
    public void Forget(TClient client, int id) {
        if (_preloads.TryGetValue(client, out var preload))
            preload.Queued.Remove(id);
    }

    /// <summary>
    /// Sends each client the files its share of the rate allows since the last update. send(client, id) gives the
    /// bytes sent, 0 if the file is gone, or -1 if the client cannot take it now (it stays first in the queue).
    /// Gives the preloads that are done.
    /// </summary>
    public List<(TClient Client, Preload Preload)>? Update(double seconds, double rate, double total,
        Func<TClient, int, int> send) {
        if (_preloads.Count == 0)
            return null;

        List<(TClient, Preload)>? done = null;
        var share = Share(rate, total, _preloads.Count);
        foreach (var (client, preload) in _preloads) {
            var t0 = Stopwatch.GetTimestamp();
            // Not more than a quarter second of data saved up
            preload.Budget = Math.Min(preload.Budget + share * seconds, share / 4);
            while (preload.Budget > 0 && preload.Files.TryPeek(out var file)) {
                if (!preload.Queued.Contains(file.Id)) {
                    preload.Files.Dequeue();
                    continue;
                }

                var sent = send(client, file.Id);
                if (sent < 0)
                    break;

                preload.Files.Dequeue();
                preload.Queued.Remove(file.Id);
                if (sent == 0)
                    continue;

                preload.Budget -= sent;
                preload.BytesSent += sent;
                preload.FilesSent++;
            }

            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            preload.GameMs += ms;
            preload.MaxMs = Math.Max(preload.MaxMs, ms);
            if (preload.Files.Count == 0 || rate <= 0)
                (done ??= new()).Add((client, preload));
        }

        if (done != null) {
            foreach (var (client, _) in done)
                _preloads.Remove(client);
        }

        return done;
    }
}
