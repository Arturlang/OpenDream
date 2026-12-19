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
        var ok = new DMCompiler.DMCompiler().Compile(new() { Files = [file], OutputFile = output });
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

    /// <summary>A change hot reload holds (a var default for now) applies nothing at all, not even the proc beside it</summary>
    [Test]
    public void HotReloadRefusedAppliesNothing() {
        var r = HotLoadAndReload(
            "/datum/hr_a\n\tvar/v = 1\n/proc/hr_value()\n\treturn 1\n",
            "/datum/hr_a\n\tvar/v = 2\n/proc/hr_value()\n\treturn 2\n");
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
}
