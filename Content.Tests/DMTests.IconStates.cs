using System.Diagnostics;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Procs;

namespace Content.Tests;

public sealed partial class DMTests {
    private double TimeGlobalProc(string name) {
        Assert.That(_objectTree.TryGetGlobalProc(name, out var proc), $"no proc {name}");
        var watch = Stopwatch.StartNew();
        DreamThread.Run(name, async state => {
            await state.Call(proc!, null, null);
            return DreamValue.Null;
        }).Dispose();
        watch.Stop();
        Assert.That(_dreamMan.LastDMException, Is.Null);
        return watch.Elapsed.TotalMilliseconds;
    }

    /// <summary>
    /// tg's huskify_image on each limb (7 images of one 96-state file): new /icon(file), ColorTone, image.icon = it.
    /// Each made every state of the file; the result is the same icon each time.
    /// </summary>
    [Test]
    public void HuskOfManyStateIconIsFast() {
        TestFiles(System.IO.Path.Join("Icon", "husk_many_states.dm"), DMTestFlags.NoError, -1);
        var first = TimeGlobalProc("husk_bench");
        var second = TimeGlobalProc("husk_bench");
        var fresh = TimeGlobalProc("husk_bench_new");
        TestContext.Out.WriteLine($"husk of 7 limbs, 96-state file: {first:N1} ms, again {second:N1} ms; one new tone {fresh:N1} ms");
        Assert.That(second, Is.LessThan(40));
    }
}
