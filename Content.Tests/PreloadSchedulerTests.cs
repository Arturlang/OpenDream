using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using OpenDreamRuntime.Resources;

namespace Content.Tests;

/// <summary>
/// The preload's rate: each client at most opendream.preload_rate, all together at most
/// opendream.preload_rate_total, split evenly. With only the cap per client, 50 players at round start got 100 MB/s.
/// </summary>
[TestFixture]
public sealed class PreloadSchedulerTests {
    private const int FileSize = 10 * 1024;
    private static readonly byte[] Data = new byte[FileSize];

    private static IEnumerable<(int, int)> Files(int count) => Enumerable.Range(1, count).Select(i => (i, FileSize));

    private static Task<byte[]?> Read(int id) => Task.FromResult<byte[]?>(Data);

    /// <summary>Runs 10 s of 50 ms ticks and gives the KB per second each client got</summary>
    private static Dictionary<string, double> Run(double rateKb, double totalKb, params string[] clients) {
        var scheduler = new PreloadScheduler<string>();
        var bytes = new Dictionary<string, long>();
        foreach (var client in clients) {
            scheduler.Start(client, Files(100000));
            bytes[client] = 0;
        }

        for (var tick = 0; tick < 200; tick++) {
            scheduler.Update(0.05, rateKb * 1024, totalKb * 1024, Read, (client, _, data) => {
                bytes[client] += data.Length;
                return true;
            });
        }

        return bytes.ToDictionary(kv => kv.Key, kv => kv.Value / 1024.0 / 10);
    }

    [Test]
    public void OneClientGetsItsRate() {
        var got = Run(2048, 0, "a");
        Assert.That(got["a"], Is.EqualTo(2048).Within(2048 * 0.05));
    }

    [Test]
    public void TotalIsSplitEvenly() {
        var got = Run(2048, 1024, "a", "b");
        Assert.That(got["a"], Is.EqualTo(512).Within(512 * 0.05));
        Assert.That(got["b"], Is.EqualTo(512).Within(512 * 0.05));
    }

    [Test]
    public void EachClientStillAtMostItsRate() {
        var got = Run(2048, 8192, "a", "b", "c");
        foreach (var kb in got.Values)
            Assert.That(kb, Is.EqualTo(2048).Within(2048 * 0.05));
    }

    [Test]
    public void FiftyClientsTogetherAtMostTheTotal() {
        var got = Run(2048, 8192, Enumerable.Range(0, 50).Select(i => i.ToString()).ToArray());
        Assert.That(got.Values.Sum(), Is.EqualTo(8192).Within(8192 * 0.05));
    }

    [Test]
    public void FileAskedForIsNotSentAgain() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(3));
        scheduler.Forget("a", 2);
        var sent = new List<int>();
        var done = scheduler.Update(1, 1024 * 1024, 0, Read, (_, id, _) => {
            sent.Add(id);
            return true;
        });

        Assert.That(sent, Is.EqualTo(new[] { 1, 3 }));
        Assert.That(done, Has.Count.EqualTo(1));
        Assert.That(scheduler.Count, Is.EqualTo(0));
    }

    /// <summary>PERF-12: each read's buffer is given back once (sent or forgotten), not while it waits to be sent,
    /// and the rate counts the file's length, not the pooled buffer's</summary>
    [Test]
    public void ReadsAreReleasedOnce() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(3));
        scheduler.Forget("a", 2);
        var buffers = new Dictionary<int, byte[]>();
        Task<byte[]?> ReadOwn(int id) => Task.FromResult<byte[]?>(buffers[id] = new byte[FileSize * 2]);
        var released = new List<byte[]>();
        var blocked = true;
        var sent = new List<int>();
        bool Send(string _, int id, byte[] data) {
            if (blocked)
                return false;
            sent.Add(id);
            return true;
        }

        scheduler.Update(1, 1024 * 1024, 0, ReadOwn, Send, released.Add, _ => FileSize);
        Assert.That(released, Is.Empty, "released while waiting to be sent");
        blocked = false;
        var done = scheduler.Update(1, 1024 * 1024, 0, ReadOwn, Send, released.Add, _ => FileSize);
        Assert.That(sent, Is.EqualTo(new[] { 1, 3 }));
        Assert.That(released, Is.EquivalentTo(buffers.Values));
        Assert.That(done![0].Preload.BytesSent, Is.EqualTo(2 * FileSize));
    }

    [Test]
    public void MadeFilesGoFirst() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(100));
        var sent = new List<int>();
        bool Send(string _, int id, byte[] data) {
            sent.Add(id);
            return true;
        }

        scheduler.Update(0.05, 400 * 1024, 0, Read, Send);
        var before = sent.Count;
        // Files that were already read are still sent first
        scheduler.Start("a", new[] { (500, FileSize) }, true);
        scheduler.Update(1, 400 * 1024, 0, Read, Send);
        scheduler.Update(1, 400 * 1024, 0, Read, Send);
        Assert.That(sent.IndexOf(500), Is.InRange(before, before + 11));
        Assert.That(scheduler.FilesLeft("a"), Is.EqualTo(101 - sent.Count));
    }

    /// <summary>On a LAN the ping rounds to 0 ms</summary>
    [Test]
    public void GetsItsWholeRateAtNoPing() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(100000));
        long bytes = 0;
        for (var tick = 0; tick < 400; tick++) {
            if (tick == 300)
                bytes = 0;
            scheduler.Update(0.05, 1024 * 1024, 0, Read, (_, _, data) => {
                bytes += data.Length;
                return true;
            }, pingOf: _ => 0);
        }

        Assert.That(bytes / 1024.0 / 5, Is.EqualTo(1024).Within(60));
    }

    /// <summary>The rate drops when a download fills the client's link and raises its ping, then recovers</summary>
    [Test]
    public void SlowsDownWhilePingIsUp() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(100000));
        var ping = 50;
        long bytes = 0;
        double RateOver(int seconds) {
            bytes = 0;
            for (var tick = 0; tick < seconds * 20; tick++) {
                scheduler.Update(0.05, 1024 * 1024, 0, Read, (_, _, data) => {
                    bytes += data.Length;
                    return true;
                }, pingOf: _ => ping);
            }

            return bytes / 1024.0 / seconds;
        }

        RateOver(10);
        Assert.That(RateOver(5), Is.EqualTo(1024).Within(60));
        ping = 400;
        RateOver(16);
        Assert.That(RateOver(5), Is.LessThan(64));
        ping = 60;
        RateOver(30);
        Assert.That(RateOver(5), Is.EqualTo(1024).Within(60));
    }

    [Test]
    public void BlockedFileStaysFirst() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(2));
        var blocked = true;
        var sent = new List<int>();
        bool Send(string _, int id, byte[] data) {
            if (blocked)
                return false;
            sent.Add(id);
            return true;
        }

        scheduler.Update(1, 1024 * 1024, 0, Read, Send);
        blocked = false;
        scheduler.Update(1, 1024 * 1024, 0, Read, Send);
        Assert.That(sent, Is.EqualTo(new[] { 1, 2 }));
    }

    /// <summary>
    /// Files are read on other threads: a read not done yet holds the queue, and the game thread does not wait.
    /// Reads go a quarter second of the rate ahead, not the whole list (TGMC: 119 MB for each client).
    /// </summary>
    [Test]
    public void ReadsGoAheadButNotAll() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(1000));
        var reads = new List<TaskCompletionSource<byte[]?>>();
        var sent = 0;
        Task<byte[]?> SlowRead(int id) {
            reads.Add(new TaskCompletionSource<byte[]?>());
            return reads[^1].Task;
        }

        bool Send(string _, int id, byte[] data) {
            sent++;
            return true;
        }

        // 400 KB/s: a quarter second is 10 files
        scheduler.Update(0.05, 400 * 1024, 0, SlowRead, Send);
        Assert.That(sent, Is.EqualTo(0));
        Assert.That(reads, Has.Count.EqualTo(10));
        foreach (var read in reads)
            read.SetResult(Data);
        scheduler.Update(0.05, 400 * 1024, 0, SlowRead, Send);
        // 0.1 s at 400 KB/s, up to the file that takes the budget below 0
        Assert.That(sent, Is.EqualTo(4));
        Assert.That(reads, Has.Count.EqualTo(14));
    }
}
