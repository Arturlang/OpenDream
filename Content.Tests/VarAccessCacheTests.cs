using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// The interpreter reads and writes a plain var by slot, past the class's TryGetVar and SetVar. A name that one
/// of these methods handles itself must not be plain, or its code does not run. This test reads the names from
/// the source, so a new case in a switch that is not in DreamObjectDefinition's lists fails here.
/// </summary>
[TestFixture]
public sealed class VarAccessCacheTests {
    private static readonly (string File, Type Class)[] Classes = {
        ("Objects/DreamObject.cs", typeof(DreamObject)),
        ("Objects/Types/DreamObjectAtom.cs", typeof(DreamObjectAtom)),
        ("Objects/Types/DreamObjectMovable.cs", typeof(DreamObjectMovable)),
        ("Objects/Types/DreamObjectMob.cs", typeof(DreamObjectMob)),
        ("Objects/Types/DreamObjectTurf.cs", typeof(DreamObjectTurf)),
        ("Objects/Types/DreamObjectArea.cs", typeof(DreamObjectArea))
    };

    private static string RuntimeSource() {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
            var path = Path.Combine(dir.FullName, "OpenDreamRuntime");
            if (Directory.Exists(Path.Combine(path, "Objects")))
                return path;
        }

        throw new DirectoryNotFoundException("OpenDreamRuntime source not found");
    }

    // The bodies of TryGetVar and SetVar: from the signature to the next method at the same indent
    private static readonly Regex MethodBody =
        new(@"(bool TryGetVar|void SetVar)\(string varName[^)]*\) \{(.*?)\n    \}", RegexOptions.Singleline);

    private static readonly Regex CaseName = new(@"(case|==) ""([A-Za-z0-9_]+)""");

    private static string[] SwitchNames(string source) {
        var names = new System.Collections.Generic.List<string>();
        foreach (Match method in MethodBody.Matches(source)) {
            foreach (Match name in CaseName.Matches(method.Groups[2].Value))
                names.Add(name.Groups[2].Value);
        }

        return names.Distinct().ToArray();
    }

    [Test]
    public void SwitchNamesAreNotPlain() {
        var root = RuntimeSource();
        foreach (var (file, cls) in Classes) {
            var names = SwitchNames(File.ReadAllText(Path.Combine(root, file)));
            Assert.That(names, Is.Not.Empty, $"no var names found in {file}");
            // A class also runs the code of the classes it comes from
            foreach (var (_, sub) in Classes.Where(c => c.Class == cls || c.Class.IsSubclassOf(cls))) {
                foreach (var name in names)
                    Assert.That(DreamObjectDefinition.IsPlainVarName(sub, name), Is.False, $"{sub.Name}: \"{name}\"");
            }
        }
    }

    [Test]
    public void AppearanceVarsAreNotPlainOnAtoms() {
        foreach (var name in OpenDreamRuntime.AtomManager.AppearanceVarNames)
            Assert.That(DreamObjectDefinition.IsPlainVarName(typeof(DreamObjectMovable), name), Is.False, name);
    }

    [Test]
    public void OtherClassesAreNeverPlain() {
        Assert.That(DreamObjectDefinition.IsPlainVarName(typeof(DreamList), "foo"), Is.False);
        Assert.That(DreamObjectDefinition.IsPlainVarName(typeof(DreamObjectImage), "foo"), Is.False);
        Assert.That(DreamObjectDefinition.IsPlainVarName(typeof(DreamObject), "foo"), Is.True);
        Assert.That(DreamObjectDefinition.IsPlainVarName(typeof(DreamObjectMob), "foo"), Is.True);
    }
}
