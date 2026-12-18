using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Resources;
using Robust.Shared.IoC;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>
    /// NSV-1: a 32-bit library (BYOND's auxmos.dll, rust_g.dll) in the 64-bit server. The error said
    /// "File not found at ...\auxmos"; it must say what is wrong: a 32-bit library, and the 64-bit name to use.
    /// </summary>
    [Test]
    public void DllOf32BitsSaysSo() {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            Assert.Ignore("Windows x64 only");

        // A 32-bit system DLL in the game folder, loaded by name as call_ext("version32", ...) does. The folder is
        // not under the tests: TestFiles' list of .dm files took the world in as a test of its own.
        var dir = Path.Join(Path.GetTempPath(), $"od_dll32_{Environment.ProcessId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var file = Path.Join(dir, "dll32_world.dm");
        File.WriteAllText(file, "/proc/RunTest()\n\treturn 1\n");
        var compiledFile = Compile(new DMCompiler.DMCompiler(), file);
        var dll = Path.Join(dir, "version32.dll");
        File.Copy(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "version.dll"), dll, true);
        var resources = IoCManager.Resolve<DreamResourceManager>();
        var oldCwd = Directory.GetCurrentDirectory();
        try {
            Assert.That(_dreamMan.LoadJson(compiledFile!), "Failed to load"); // the game folder: RootPath
            // ResolveDllTarget gives a function pointer (unsafe); its private ResolveDll does the load
            var resolve = typeof(DllHelper).GetMethod("ResolveDll", BindingFlags.NonPublic | BindingFlags.Static)!;
            var thrown = Assert.Throws<TargetInvocationException>(() => resolve.Invoke(null, [resources, "version32"]));
            var e = thrown!.InnerException as DllNotFoundException;
            Assert.That(e, Is.Not.Null, thrown.InnerException?.ToString());
            TestContext.Out.WriteLine(e!.Message);
            Assert.That(e.Message, Does.Contain("is a 32-bit library"));
            Assert.That(e.Message, Does.Contain("version3264"));
            Assert.That(e.Message, Does.Not.Contain("File not found"));
        } finally {
            Directory.SetCurrentDirectory(oldCwd);
            Cleanup(compiledFile);
            File.Delete(file);
            File.Delete(dll);
            Directory.Delete(dir, true);
        }
    }
}
