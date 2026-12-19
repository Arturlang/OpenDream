using System;
using System.IO;
using System.Linq;
using DMCompiler.Json;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.HotReload;
using OpenDreamRuntime.Procs;

namespace Content.Tests;

/// <summary>Hot reload of DM code: a loaded world takes a new compile (the debugger's "hotreload" request)</summary>
public sealed partial class DMTests {
    private string _hotDir = null!;

    private string HotCompile(string name, string source) {
        // Both versions are one source file, as an edit is
        var file = Path.Join(_hotDir, "game.dm");
        File.WriteAllText(file, source);
        var output = Path.Join(_hotDir, name + ".json");
        var ok = new DMCompiler.DMCompiler().Compile(new() { Files = [file], OutputFile = output, VarLocations = true });
        Assert.That(ok, Is.True, $"{name} did not compile");
        return output;
    }

    /// <summary>Loads the first source as the world, then hot reloads the second; returns the result</summary>
    private HotReloadResult HotLoadAndReload(string first, string second) {
        var initialDirectory = Directory.GetCurrentDirectory();
        try {
            var game = HotCompile("game", first);
            Assert.That(_dreamMan.LoadJson(game), "the first compile did not load");
            _dreamMan.StartWorld();
            var next = HotCompile("next", second);
            return new HotReloader().Reload(next);
        } finally {
            Directory.SetCurrentDirectory(initialDirectory);
        }
    }

    private DreamValue HotCall(string proc, params DreamValue[] args) {
        Assert.That(_objectTree.TryGetGlobalProc(proc, out var p), $"no proc {proc}");
        return p!.Spawn(null, new DreamProcArguments(args));
    }

    [SetUp]
    public void HotSetUp() {
        _hotDir = Path.Join(Path.GetTempPath(), $"od_hot_{Environment.ProcessId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_hotDir);
    }

    [TearDown]
    public void HotTearDown() {
        try {
            Directory.Delete(_hotDir, true);
        } catch (IOException) {
            // A json the world holds open; the temp folder is cleaned later
        }
    }

    private static string Problems(HotReloadResult r) => string.Join("\n", r.Problems);

    /// <summary>The walker reads every proc of a real compile to its exact end, as the disassembler does</summary>
    [Test]
    public void HotReloadWalkerDecodesEveryProc() {
        var path = HotCompile("walk", "/proc/hr_walk(a, b)\n\tvar/list/L = list(1, \"x\" = 2, /datum)\n\tfor (var/k in L)\n\t\tb += \"[k]\"\n" +
                              "\treturn new /datum/hr_w{v = 3}() || istype(a, /datum) || call(/proc/hr_walk)(1, 2)\n/datum/hr_w/var/v = 1\n");
        var json = HotReloader.ReadJson(path, out var error);
        Assert.That(json, Is.Not.Null, error);
        int walked = 0;
        foreach (var proc in json!.Procs.Append(json.GlobalInitProc!).Where(p => p?.Bytecode is { Length: > 0 })) {
            var code = (byte[])proc.Bytecode!.Clone();
            Assert.That(BytecodeWalker.Walk(code, (_, id) => id), $"{proc.Name} did not decode");
            Assert.That(code, Is.EqualTo(proc.Bytecode), "an identity walk changed the code");
            var offsets = new ProcDecoder(json.Strings, proc.Bytecode!).Disassemble().Count();
            Assert.That(offsets, Is.GreaterThan(0));
            walked++;
        }

        Assert.That(walked, Is.GreaterThan(100));
    }

    /// <summary>A changed proc body runs at the next call; the json of the next start is the new one</summary>
    [Test]
    public void HotReloadProcBody() {
        var r = HotLoadAndReload(
            "/proc/hr_value()\n\treturn 1\n/proc/hr_other()\n\treturn \"same\"\n",
            "/proc/hr_value()\n\treturn \"two\" + \"x\"\n/proc/hr_other()\n\treturn \"same\"\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["procs"], Is.EqualTo(1));
        Assert.That(HotCall("hr_value").ToString(), Is.EqualTo("\"twox\""));
        Assert.That(HotCall("hr_other").ToString(), Is.EqualTo("\"same\""));
        Assert.That(File.ReadAllText(Path.Join(_hotDir, "game.json")), Is.EqualTo(File.ReadAllText(Path.Join(_hotDir, "next.json"))));
    }

    /// <summary>The same code compiled again changes nothing; lines moved down only move the line tables</summary>
    [Test]
    public void HotReloadSameCodeMovedLines() {
        var r = HotLoadAndReload("/proc/hr_value()\n\treturn 1\n", "\n\n/proc/hr_value()\n\treturn 1\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["procs"], Is.EqualTo(0));
        Assert.That(r.Counts["lines"], Is.EqualTo(1));
        _objectTree.TryGetGlobalProc("hr_value", out var proc);
        Assert.That(((DMProc)proc!).GetSourceAtOffset(0).Line, Is.EqualTo(4));
    }

    /// <summary>
    /// A proc calling a new global proc, a new override between the declaration and a subtype's override, and
    /// a type proc reached through a new string and a proc reference
    /// </summary>
    [Test]
    public void HotReloadAddedProcsAndOverride() {
        const string types = "/datum/hr_a/proc/f()\n\treturn \"a\"\n/datum/hr_a/hr_b/f()\n\treturn ..() + \"b\"\n";
        var r = HotLoadAndReload(
            types + "/proc/hr_run()\n\tvar/datum/hr_a/hr_b/x = new\n\treturn x.f()\n",
            "/datum/hr_a/proc/f()\n\treturn \"a\"\n/datum/hr_a/f()\n\treturn ..() + \"x\"\n/datum/hr_a/hr_b/f()\n\treturn ..() + \"b\"\n" +
            "/proc/hr_new(v)\n\treturn \"[v]!\"\n" +
            "/proc/hr_run()\n\tvar/datum/hr_a/hr_b/x = new\n\treturn hr_new(x.f()) + call(/proc/hr_new)(\"c\")\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["procsAdded"], Is.EqualTo(2));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"axb!c!\""));
    }

    /// <summary>A removed override: ..() of the subtype goes to the declaration again</summary>
    [Test]
    public void HotReloadRemovedOverride() {
        var r = HotLoadAndReload(
            "/datum/hr_a/proc/f()\n\treturn \"a\"\n/datum/hr_a/f()\n\treturn ..() + \"x\"\n/datum/hr_a/hr_b/f()\n\treturn ..() + \"b\"\n" +
            "/proc/hr_run()\n\tvar/datum/hr_a/hr_b/x = new\n\treturn x.f()\n",
            "/datum/hr_a/proc/f()\n\treturn \"a\"\n/datum/hr_a/hr_b/f()\n\treturn ..() + \"b\"\n" +
            "/proc/hr_run()\n\tvar/datum/hr_a/hr_b/x = new\n\treturn x.f()\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["procsRemoved"], Is.EqualTo(1));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"ab\""));
    }

    /// <summary>A proc value kept from before the reload runs the new code (BYOND keeps procs by id)</summary>
    [Test]
    public void HotReloadProcValueKept() {
        var r = HotLoadAndReload(
            "var/global/hr_kept = /proc/hr_value\n/proc/hr_value()\n\treturn 1\n/proc/hr_run()\n\treturn call(hr_kept)()\n",
            "var/global/hr_kept = /proc/hr_value\n/proc/hr_value()\n\treturn 2\n/proc/hr_run()\n\treturn call(hr_kept)()\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("2"));
    }

    /// <summary>New parameters and set statements of a verb: the verb keeps its id with the new info</summary>
    [Test]
    public void HotReloadVerbSetAndParameters() {
        var r = HotLoadAndReload(
            "/mob/verb/hr_say(t as text)\n\tset category = \"A\"\n\treturn t\n",
            "/mob/verb/hr_say(t as text, n as num)\n\tset category = \"B\"\n\tset name = \"Say It\"\n\treturn \"[t][n]\"\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        var verb = _objectTree.Mob.ObjectDefinition.GetProc("hr_say");
        Assert.That(verb.VerbCategory, Is.EqualTo("B"));
        Assert.That(verb.VerbName, Is.EqualTo("Say It"));
        Assert.That(verb.ArgumentNames, Is.EqualTo(new[] { "t", "n" }));
        Assert.That(_objectTree.Mob.ObjectDefinition.Verbs!["hr_say"], Is.EqualTo(verb.Id));
    }

    /// <summary>A change hot reload holds (a new parent type) applies nothing at all, not even the proc beside it</summary>
    [Test]
    public void HotReloadRefusedAppliesNothing() {
        var r = HotLoadAndReload(
            "/datum/hr_p\n/datum/hr_a\n\tvar/v = 1\n/proc/hr_value()\n\treturn 1\n",
            "/datum/hr_p\n/datum/hr_a\n\tparent_type = /datum/hr_p\n\tvar/v = 1\n/proc/hr_value()\n\treturn 2\n");
        Assert.That(r.Applied, Is.False);
        Assert.That(r.Problems.Any(p => p.Needs == HotReloadProblem.NeedsReboot), Problems(r));
        Assert.That(HotCall("hr_value").ToString(), Is.EqualTo("1"));
        Assert.That(r.Counts.Values.All(v => v == 0));
        // Held, but a reboot reads the new json
        Assert.That(File.ReadAllText(Path.Join(_hotDir, "game.json")), Is.EqualTo(File.ReadAllText(Path.Join(_hotDir, "next.json"))));
    }

    /// <summary>A changed initializer of an existing global needs a reboot</summary>
    [Test]
    public void HotReloadGlobalInitializerNeedsReboot() {
        var r = HotLoadAndReload(
            "var/global/hr_g = list(1)\nvar/global/hr_n = 5\n/proc/hr_value()\n\treturn hr_n\n",
            "var/global/hr_g = list(2)\nvar/global/hr_n = 6\n/proc/hr_value()\n\treturn hr_n\n");
        Assert.That(r.Applied, Is.False);
        Assert.That(r.Problems.Count, Is.GreaterThanOrEqualTo(2), Problems(r));
        Assert.That(r.Problems.All(p => p.Needs == HotReloadProblem.NeedsReboot), Problems(r));
    }

    /// <summary>A json from somewhere else cannot be the running game's: rebuild</summary>
    [Test]
    public void HotReloadOtherFolderNeedsRebuild() {
        var initialDirectory = Directory.GetCurrentDirectory();
        try {
            var game = HotCompile("game", "/proc/hr_value()\n\treturn 1\n");
            Assert.That(_dreamMan.LoadJson(game));
            var sub = Path.Join(_hotDir, "sub");
            Directory.CreateDirectory(sub);
            File.Copy(game, Path.Join(sub, "game.json"));
            var r = new HotReloader().Reload(Path.Join(sub, "game.json"));
            Assert.That(r.Applied, Is.False);
            Assert.That(r.Problems.Single().Needs, Is.EqualTo(HotReloadProblem.NeedsRebuild));
        } finally {
            Directory.SetCurrentDirectory(initialDirectory);
        }
    }

    /// <summary>
    /// A new var and a new default on a type with a subtype that has vars of its own: an object made before keeps
    /// the old default and has the new var; a new object gets the new default
    /// </summary>
    [Test]
    public void HotReloadNewVarAndDefault() {
        const string procs = "var/global/datum/hr_a/hr_b/hr_obj\n/proc/hr_make()\n\thr_obj = new\n" +
                             "/proc/hr_read(datum/hr_a/hr_b/o)\n\treturn \"[o.v] [o.vars[\"nv\"]] [o.w]\"\n" +
                             "/proc/hr_old()\n\treturn hr_read(hr_obj)\n/proc/hr_new()\n\treturn hr_read(new /datum/hr_a/hr_b)\n";
        var initialDirectory = Directory.GetCurrentDirectory();
        try {
            Assert.That(_dreamMan.LoadJson(HotCompile("game", "/datum/hr_a\n\tvar/v = 1\n/datum/hr_a/hr_b\n\tvar/w = 2\n" + procs)));
            _dreamMan.StartWorld();
            HotCall("hr_make").Dispose();
            var r = new HotReloader().Reload(HotCompile("next",
                "/datum/hr_a\n\tvar/v = 10\n\tvar/nv = 7\n/datum/hr_a/hr_b\n\tvar/w = 2\n" + procs));
            Assert.That(r.Applied, Is.True, Problems(r));
            Assert.That(r.Counts["vars"], Is.EqualTo(1));
            Assert.That(r.Counts["defaults"], Is.EqualTo(1));
            Assert.That(HotCall("hr_old").ToString(), Is.EqualTo("\"1 7 2\""));
            Assert.That(HotCall("hr_new").ToString(), Is.EqualTo("\"10 7 2\""));
        } finally {
            Directory.SetCurrentDirectory(initialDirectory);
        }
    }

    /// <summary>New types, a mob among them, with vars, procs, an override of a type that exists, and istype()</summary>
    [Test]
    public void HotReloadNewTypes() {
        var r = HotLoadAndReload(
            "/datum/hr_a/proc/f()\n\treturn \"a\"\n/proc/hr_run()\n\treturn 0\n",
            "/datum/hr_a/proc/f()\n\treturn \"a\"\n/datum/hr_a/hr_new/var/x = 3\n/datum/hr_a/hr_new/f()\n\treturn ..() + \"[x]\"\n" +
            "/mob/hr_mob\n\tvar/hp = 5\n\tproc/hit()\n\t\treturn hp - 1\n" +
            "/proc/hr_run()\n\tvar/datum/hr_a/hr_new/d = new\n\tvar/mob/hr_mob/m = new\n" +
            "\treturn \"[d.f()] [m.hit()] [istype(d, /datum/hr_a)] [istype(m, /mob)] [m.name]\"\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["types"], Is.EqualTo(2));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"a3 4 1 1 hr mob\""));
    }

    /// <summary>A new global and a new static local with list() initializers get their values</summary>
    [Test]
    public void HotReloadNewGlobalAndStatic() {
        var r = HotLoadAndReload(
            "var/global/hr_n = 1\n/proc/hr_run()\n\treturn hr_n\n",
            "var/global/hr_n = 1\nvar/global/list/hr_gl = list(1, 2, 3)\n" +
            "/proc/hr_run()\n\tvar/static/list/s = list(4)\n\ts += 5\n\treturn \"[hr_n] [hr_gl.len] [s.len]\"\n");
        Assert.That(r.Applied, Is.True, Problems(r));
        Assert.That(r.Counts["vars"], Is.EqualTo(2));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"1 3 2\""));
        Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"1 3 3\""));
    }

    /// <summary>A world setting is read at the start: reboot</summary>
    [Test]
    public void HotReloadWorldSettingNeedsReboot() {
        var r = HotLoadAndReload("/world\n\tfps = 10\n/proc/hr_run()\n\treturn 1\n", "/world\n\tfps = 20\n/proc/hr_run()\n\treturn 1\n");
        Assert.That(r.Applied, Is.False);
        var problem = r.Problems.Single();
        Assert.That(problem.Needs, Is.EqualTo(HotReloadProblem.NeedsReboot), Problems(r));
        // --var-locations: the problem points at the line that sets the var
        Assert.That(Path.GetFileName(problem.File), Is.EqualTo("game.dm"), Problems(r));
        Assert.That(problem.Line, Is.EqualTo(2), Problems(r));
    }

    /// <summary>A resource file written after the server read it is read again by the same reload</summary>
    [Test]
    public void HotReloadChangedResource() {
        var initialDirectory = Directory.GetCurrentDirectory();
        try {
            var text = Path.Join(_hotDir, "hr.txt");
            File.WriteAllText(text, "one");
            const string source = "/proc/hr_run()\n\treturn file2text('hr.txt')\n";
            Assert.That(_dreamMan.LoadJson(HotCompile("game", source)));
            _dreamMan.StartWorld();
            Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"one\""));
            File.WriteAllText(text, "two");
            File.SetLastWriteTimeUtc(text, DateTime.UtcNow.AddSeconds(5));
            var r = new HotReloader().Reload(HotCompile("next", source));
            Assert.That(r.Applied, Is.True, Problems(r));
            Assert.That(r.Counts["resources"], Is.EqualTo(1));
            Assert.That(HotCall("hr_run").ToString(), Is.EqualTo("\"two\""));
        } finally {
            Directory.SetCurrentDirectory(initialDirectory);
        }
    }

    /// <summary>
    /// Time of a reload on a big game: OD_HOTRELOAD_GAME is the folder with game.json (the loaded compile) and
    /// OD_HOTRELOAD_NEXT the jsons to reload one after another (separated by ';'). Only run by hand.
    /// </summary>
    [Test, Explicit]
    public void HotReloadTiming() {
        var game = Environment.GetEnvironmentVariable("OD_HOTRELOAD_GAME");
        var next = Environment.GetEnvironmentVariable("OD_HOTRELOAD_NEXT");
        if (game == null || next == null)
            Assert.Ignore("OD_HOTRELOAD_GAME and OD_HOTRELOAD_NEXT are not set");

        // The test world cannot read a game's .dmf (no client serialization here): copies without it
        static string NoInterface(string path) {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            node["Interface"] = "";
            if (node["Resources"] is System.Text.Json.Nodes.JsonArray resources) {
                var kept = resources.Select(r => r!.GetValue<string>()).Where(r => !r.EndsWith(".dmf")).ToArray();
                node["Resources"] = new System.Text.Json.Nodes.JsonArray(kept.Select(r => (System.Text.Json.Nodes.JsonNode?)r).ToArray());
            }

            var copy = Path.Join(Path.GetDirectoryName(path), "notui_" + Path.GetFileName(path));
            File.WriteAllText(copy, node.ToJsonString());
            return copy;
        }

        game = NoInterface(game);
        next = string.Join(';', next!.Split(';').Select(NoInterface));
        var initialDirectory = Directory.GetCurrentDirectory();
        try {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(_dreamMan.LoadJson(game));
            TestContext.Out.WriteLine($"TIMING load {watch.ElapsedMilliseconds} ms");
            var reloader = new HotReloader();
            foreach (var path in next!.Split(';')) {
                watch.Restart();
                var r = reloader.Reload(path);
                TestContext.Out.WriteLine($"TIMING {Path.GetFileName(path)}: total {watch.ElapsedMilliseconds} ms, ms " +
                                          string.Join(" ", r.Ms.Select(m => $"{m.Key}={m.Value}")) + $", applied {r.Applied}, " +
                                          string.Join(" ", r.Counts.Where(c => c.Value != 0).Select(c => $"{c.Key}={c.Value}")) +
                                          $", problems {r.Problems.Count}: " + string.Join(" | ", r.Problems.Take(3)));
            }
        } finally {
            Directory.SetCurrentDirectory(initialDirectory);
        }
    }
}
