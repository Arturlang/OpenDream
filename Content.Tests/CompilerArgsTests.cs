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
}
