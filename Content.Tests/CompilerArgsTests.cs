using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

namespace Content.Tests;

/// <summary>The compiler's command line as DMCompiler.Program reads it</summary>
[TestFixture]
public sealed class CompilerArgsTests {
    private static List<(string? Name, string? Value)> Parse(params string[] args) {
        var program = typeof(DMCompiler.DMCompiler).Assembly.GetType("DMCompiler.Program")!;
        var method = program.GetMethod("StringArrayToArguments", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = new List<(string?, string?)>();
        foreach (var arg in (IEnumerable)method.Invoke(null, new object[] { args })!) {
            var type = arg.GetType();
            result.Add(((string?)type.GetField("Name")!.GetValue(arg), (string?)type.GetField("Value")!.GetValue(arg)));
        }

        return result;
    }

    /// <summary>
    /// "--define NAME": one define with its value. A second define with no value came after it, and each compile
    /// printed "Compiler arg 'define' requires a value, skipping".
    /// </summary>
    [Test]
    public void DefineTakesTheNextArg() {
        var args = Parse("--suppress-unimplemented", "--define", "CBT", "game.dme");
        Assert.That(args, Is.EqualTo(new List<(string?, string?)> {
            ("suppress-unimplemented", null), ("define", "CBT"), (null, "game.dme")
        }));
    }

    /// <summary>"--define" before another option: a define with no value (reported), and the option is kept</summary>
    [Test]
    public void DefineBeforeAnOption() {
        var args = Parse("--define", "--verbose", "game.dme");
        Assert.That(args, Is.EqualTo(new List<(string?, string?)> {
            ("define", null), ("verbose", null), (null, "game.dme")
        }));
    }

    /// <summary>"--output PATH" and "--output=PATH": the json goes there (hot reload compiles beside the running json)</summary>
    [Test]
    public void OutputTakesThePath() {
        Assert.That(Parse("--output", "C:/w/.hot.json", "game.dme"), Is.EqualTo(new List<(string?, string?)> {
            ("output", "C:/w/.hot.json"), (null, "game.dme")
        }));
        Assert.That(Parse("--output=x.json", "game.dme"), Is.EqualTo(new List<(string?, string?)> {
            ("output", "x.json"), (null, "game.dme")
        }));
    }

    /// <summary>The json is written to the output path, and nothing beside the .dme</summary>
    [Test]
    public void CompileWritesToTheOutputPath() {
        var dir = System.IO.Path.Join(System.IO.Path.GetTempPath(), $"od_output_{System.Environment.ProcessId}_{System.Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(dir);
        try {
            var file = System.IO.Path.Join(dir, "out_world.dm");
            var output = System.IO.Path.Join(dir, ".out_world.hot.json");
            System.IO.File.WriteAllText(file, "/proc/RunTest()\n\treturn 2\n");
            var ok = new DMCompiler.DMCompiler().Compile(new() { Files = [file], OutputFile = output });
            Assert.That(ok, Is.True);
            Assert.That(System.IO.File.Exists(output), Is.True);
            Assert.That(System.IO.File.Exists(System.IO.Path.ChangeExtension(file, "json")), Is.False);
        } finally {
            System.IO.Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// The compiler lets go of its source files: a reader on each stayed open until the GC finalized it, so a file
    /// could not be deleted or written just after a compile (DllOf32BitsSaysSo failed in its cleanup in full runs)
    /// </summary>
    [Test]
    public void CompileLeavesNoSourceFileOpen() {
        var dir = System.IO.Path.Join(System.IO.Path.GetTempPath(), $"od_compile_{System.Environment.ProcessId}_{System.Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(dir);
        try {
            var file = System.IO.Path.Join(dir, "open_world.dm");
            var included = System.IO.Path.Join(dir, "open_inc.dm");
            System.IO.File.WriteAllText(included, "/proc/helper()\n\treturn 2\n");
            System.IO.File.WriteAllText(file, "#include \"open_inc.dm\"\n/proc/RunTest()\n\treturn helper()\n");
            var ok = new DMCompiler.DMCompiler().Compile(new() { Files = [file] });
            Assert.That(ok, Is.True);
            Assert.DoesNotThrow(() => System.IO.File.Delete(file));
            Assert.DoesNotThrow(() => System.IO.File.Delete(included));
        } finally {
            try {
                System.IO.Directory.Delete(dir, true);
            } catch (System.IO.IOException) {
                // The old reader: the GC lets go of it later
            }
        }
    }
}
