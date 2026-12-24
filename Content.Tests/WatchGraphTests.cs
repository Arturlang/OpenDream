using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenDreamClient.Rendering;

namespace Content.Tests;

[TestFixture]
public sealed class WatchGraphTests {
    private sealed class Thing : Watcher<int>;

    // Watches and forgets at random, and compares with plain sets
    [Test]
    public void FindsEveryWatcher([Values(1, 2, 3)] int seed) {
        var random = new Random(seed);
        var graph = new WatchGraph<int>();
        var things = Enumerable.Range(0, 20).Select(_ => new Thing()).ToList();
        var want = things.ToDictionary(t => t, _ => new HashSet<int>());
        for (var step = 0; step < 2000; step++) {
            var thing = things[random.Next(things.Count)];
            if (random.Next(6) == 0) {
                graph.Forget(thing);
                want[thing].Clear();
            } else {
                var key = random.Next(15);
                graph.Watch(thing, key);
                want[thing].Add(key);
            }

            for (var key = 0; key < 15; key++) {
                var found = graph.Of(key)?.ToList() ?? new List<Watcher<int>>();
                Assert.That(found, Is.EquivalentTo(things.Where(t => want[t].Contains(key))), $"step {step} key {key}");
            }

            Assert.That(graph.Count, Is.EqualTo(want.Values.SelectMany(s => s).Distinct().Count()));
        }
    }
}
