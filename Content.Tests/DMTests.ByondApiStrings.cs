using System.IO;
using NUnit.Framework;
using OpenDreamRuntime.Objects;
using Robust.Shared.IoC;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>
    /// NSV-1: Byond_GetStrId finds var and proc names, as in BYOND's string table. auxmos reads the var
    /// "fire_radiation_released" of a /datum/gas by its string id and stops (panic) when it gets NONE.
    /// </summary>
    [Test]
    public void ByondApiStrIdFindsVarAndProcNames() {
        const string source = """
                              /datum/strid_gas
                              	var/strid_var_never_in_text = 50

                              /datum/strid_gas/proc/strid_proc_never_in_text()
                              	return 1

                              /proc/RunTest()
                              	return "strid literal"
                              """;
        var dir = Path.Join(Directory.GetCurrentDirectory(), TestsDirectory, "ByondApi");
        Directory.CreateDirectory(dir);
        var file = Path.Join(dir, "strid_names.dm");
        File.WriteAllText(file, source);
        var compiledFile = Compile(new DMCompiler.DMCompiler(), file);
        var oldCwd = Directory.GetCurrentDirectory(); // LoadJson moves it to the world's folder
        try {
            Assert.That(compiledFile, Is.Not.Null, "Failed to compile");
            Assert.That(_dreamMan.LoadJson(compiledFile!), "Failed to load");
            var refManager = IoCManager.Resolve<DreamRefManager>();

            Assert.That(refManager.FindStringId("strid literal"), Is.Not.Null);
            Assert.That(refManager.FindStringId("strid_var_never_in_text"), Is.Not.Null);
            Assert.That(refManager.FindStringId("strid_proc_never_in_text"), Is.Not.Null);
            var id = refManager.FindStringId("strid_var_never_in_text");
            Assert.That(refManager.FindStringId("strid_var_never_in_text"), Is.EqualTo(id), "same id the next time");
            Assert.That(refManager.FindStringId("strid name in no code"), Is.Null);
        } finally {
            Directory.SetCurrentDirectory(oldCwd);
            Cleanup(compiledFile);
            File.Delete(file);
        }
    }
}
