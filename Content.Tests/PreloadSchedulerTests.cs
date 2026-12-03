using System.Collections.Generic;
using System.Linq;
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

    private static IEnumerable<(int, int)> Files(int count) => Enumerable.Range(1, count).Select(i => (i, FileSize));

    /// <summary>Runs 10 s of 50 ms ticks and gives the KB per second each client got</summary>
    private static Dictionary<string, double> Run(double rateKb, double totalKb, params string[] clients) {
        var scheduler = new PreloadScheduler<string>();
        var bytes = new Dictionary<string, long>();
        foreach (var client in clients) {
            scheduler.Start(client, Files(100000));
            bytes[client] = 0;
        }

        for (var tick = 0; tick < 200; tick++) {
            scheduler.Update(0.05, rateKb * 1024, totalKb * 1024, (client, _) => {
                bytes[client] += FileSize;
                return FileSize;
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
        var done = scheduler.Update(1, 1024 * 1024, 0, (_, id) => {
            sent.Add(id);
            return FileSize;
        });

        Assert.That(sent, Is.EqualTo(new[] { 1, 3 }));
        Assert.That(done, Has.Count.EqualTo(1));
        Assert.That(scheduler.Count, Is.EqualTo(0));
    }

    [Test]
    public void BlockedFileStaysFirst() {
        var scheduler = new PreloadScheduler<string>();
        scheduler.Start("a", Files(2));
        var blocked = true;
        var sent = new List<int>();
        int Send(string _, int id) {
            if (blocked)
                return -1;
            sent.Add(id);
            return FileSize;
        }

        scheduler.Update(1, 1024 * 1024, 0, Send);
        blocked = false;
        scheduler.Update(1, 1024 * 1024, 0, Send);
        Assert.That(sent, Is.EqualTo(new[] { 1, 2 }));
    }
}
