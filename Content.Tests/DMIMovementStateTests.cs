using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenDreamShared.Resources;

namespace Content.Tests;

/// <summary>
/// TG-15 (Bubberstation drake borg: no walk animation): a state with "movement = 1" is the moving version of the
/// state of the same name. The parser kept the first state of a name and dropped the other: the walk cycle was
/// lost, and a movement state listed first was drawn at rest.
/// </summary>
[TestFixture]
public sealed class DMIMovementStateTests {
    private static byte[] Chunk(string type, byte[] data) {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        var body = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(body, 0);
        data.CopyTo(body, typeBytes.Length);
        var result = new byte[12 + data.Length];
        WriteBigEndian(result, 0, (uint)data.Length);
        body.CopyTo(result, 4);
        // No CRC: the parser does not read it
        return result;
    }

    private static void WriteBigEndian(byte[] to, int at, uint value) {
        to[at] = (byte)(value >> 24);
        to[at + 1] = (byte)(value >> 16);
        to[at + 2] = (byte)(value >> 8);
        to[at + 3] = (byte)value;
    }

    /// <summary>A PNG header with the description in a tEXt chunk (no pixels: the parser reads only these)</summary>
    private static DMIParser.ParsedDMIDescription Parse(string description, uint width) {
        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, width);
        WriteBigEndian(ihdr, 4, 32);
        ihdr[8] = 8;
        ihdr[9] = 6;
        var stream = new MemoryStream();
        stream.Write([0x89, 0x50, 0x4E, 0x47, 0xD, 0xA, 0x1A, 0xA]);
        stream.Write(Chunk("IHDR", ihdr));
        stream.Write(Chunk("tEXt", Encoding.UTF8.GetBytes("Description\0" + description)));
        stream.Write(Chunk("IEND", Array.Empty<byte>()));
        stream.Position = 0;
        return DMIParser.ParseDMI(stream);
    }

    private const string Head = "# BEGIN DMI\nversion = 4.0\n\twidth = 32\n\theight = 32\n";

    [Test]
    public void MovementStateIsKeptApart() {
        var dmi = Parse(Head +
            "state = \"body\"\n\tdirs = 1\n\tframes = 1\n" +
            "state = \"body\"\n\tdirs = 1\n\tframes = 2\n\tdelay = 1,1\n\tmovement = 1\n" +
            "state = \"other\"\n\tdirs = 1\n\tframes = 1\n# END DMI\n", 32 * 4);

        Assert.That(dmi.States["body"].FrameCount, Is.EqualTo(1));
        Assert.That(dmi.GetMovementState("body"), Is.Not.Null, "movement state dropped");
        Assert.That(dmi.GetMovementState("body")!.FrameCount, Is.EqualTo(2));
        Assert.That(dmi.GetMovementState("body")!.Directions[OpenDreamShared.Dream.AtomDirection.South][0].X, Is.EqualTo(32));
        Assert.That(dmi.States["other"].Directions[OpenDreamShared.Dream.AtomDirection.South][0].X, Is.EqualTo(96));
        Assert.That(dmi.GetMovementState("other"), Is.Null);
    }

    [Test]
    public void MovementStateFirstIsNotTheNormalOne() {
        var dmi = Parse(Head +
            "state = \"s\"\n\tdirs = 1\n\tframes = 1\n\tmovement = 1\n" +
            "state = \"s\"\n\tdirs = 1\n\tframes = 1\n# END DMI\n", 64);

        Assert.That(dmi.States["s"].Directions[OpenDreamShared.Dream.AtomDirection.South][0].X, Is.EqualTo(32),
            "the normal state is the second one in the file");
        Assert.That(dmi.GetMovementState("s")!.Directions[OpenDreamShared.Dream.AtomDirection.South][0].X, Is.EqualTo(0));
    }

    [Test]
    public void MovementOnlyStateIsAlsoUsedAtRest() {
        var dmi = Parse(Head + "state = \"walk\"\n\tdirs = 1\n\tframes = 1\n\tmovement = 1\n# END DMI\n", 32);
        Assert.That(dmi.GetStateOrDefault("walk"), Is.Not.Null);
    }

    /// <summary>
    /// A movement-only state keeps its place among the states (icon_states() order, server icon digests): TG-15 put
    /// it after all others (Icon/TransformStates.dm failed).
    /// </summary>
    [Test]
    public void MovementOnlyStateKeepsItsPlace() {
        var dmi = Parse(Head +
            "state = \"a\"\n\tdirs = 1\n\tframes = 1\n" +
            "state = \"walk\"\n\tdirs = 1\n\tframes = 1\n\tmovement = 1\n" +
            "state = \"b\"\n\tdirs = 1\n\tframes = 1\n# END DMI\n", 96);
        Assert.That(string.Join(",", dmi.States.Keys), Is.EqualTo("a,walk,b"));
    }
}
