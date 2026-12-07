using System.IO;
using System.Text;
using NUnit.Framework;
using OpenDreamRuntime.Resources;

namespace Content.Tests;

/// <summary>
/// MISC-9: a file that another handle holds open for write (a game's logger) must still be readable, as on BYOND.
/// TGMC's admin "browse server logs" read admin.log and threw "being used by another process".
/// </summary>
[TestFixture]
public sealed class SharedFileReadTests {
    [Test]
    public void ReadFileHeldOpenForWrite() {
        var dir = Path.Combine(Path.GetTempPath(), "od_sharedread_" + System.Environment.ProcessId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "admin.log");
        try {
            using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) {
                var text = Encoding.UTF8.GetBytes("line one\n");
                writer.Write(text);
                writer.Flush();

                var resource = new DreamResource(1, path, null);
                Assert.That(resource.ReadAsString(), Is.EqualTo("line one\n"));

                var copy = Path.Combine(dir, "copy.log");
                DreamResource.CopyFileShared(path, copy);
                Assert.That(File.ReadAllText(copy), Is.EqualTo("line one\n"));
            }
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
