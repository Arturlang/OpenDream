using System;
using NUnit.Framework;
using OpenDreamRuntime.Memory;

namespace Content.Tests;

[TestFixture]
public sealed class ProcessMemoryTests {
    [Test]
    public void ReadsLinuxProcFiles() {
        string[] status = ["Name:\tOpenDreamServer", "VmPeak:\t 9000000 kB", "VmRSS:\t 2048 kB", "RssAnon:\t    1000 kB",
            "RssFile:\t 1048 kB", "VmSwap:\t      24 kB"];
        string[] meminfo = ["MemTotal:       16384000 kB", "MemFree:          100 kB", "MemAvailable:    8192 kB"];
        Assert.That(ProcessMemory.FromProcFiles(status, meminfo),
            Is.EqualTo(new ProcessMemory(2048 * 1024, 1024 * 1024, 8192 * 1024)));
    }

    [Test]
    public void ReadsThisProcess() {
        var memory = ProcessMemory.Read();
        Assert.That(memory.WorkingSet, Is.GreaterThan(1 << 20));
        Assert.That(memory.Private, Is.GreaterThan(1 << 20));
        Assert.That(memory.MachineFree, Is.GreaterThan(1 << 20));
        Assert.That(memory.WorkingSet, Is.EqualTo(Environment.WorkingSet).Within(256 << 20));
    }

    [TestCase("/obj/item", "/obj/item", true)]
    [TestCase("/obj/item/pen", "/obj/item", true)]
    [TestCase("/obj/item/pen", "/obj/item/", true)]
    [TestCase("/obj/item_box", "/obj/item", false)]
    [TestCase("/obj/item/Pen", "pen", true)]
    [TestCase("/obj/item", null, true)]
    [TestCase("/obj/item", "", true)]
    public void TypeFilter(string path, string? prefix, bool matches) {
        Assert.That(MemoryCensus.Matches(path, prefix), Is.EqualTo(matches));
    }
}
