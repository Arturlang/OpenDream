using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Tests;

/// <summary>
/// PERF-48: a /tg/ server kept 953 decoded icons, about 500 MB. Icons made only for their size or states decode
/// nothing; decoded pixels that can be decoded again are kept up to a budget.
/// </summary>
public sealed partial class DMTests {
    private DreamValue CallGlobal(string name) {
        Assert.That(_objectTree.TryGetGlobalProc(name, out var proc), $"no proc {name}");
        var result = DreamThread.Run(name, async state => await state.Call(proc!, null, null));
        Assert.That(_dreamMan.LastDMException, Is.Null);
        return result;
    }

    [Test]
    public void IconSizeAndStatesDecodeNothing() {
        TestFiles(System.IO.Path.Join("Icon", "decode_lazy.dm"), DMTestFlags.NoError, -1);
        var before = IconResource.Counters.Decodes;

        Assert.That(CallGlobal("decode_size_only").MustGetValueAsInteger(), Is.EqualTo(550 * 10000 + 550));
        Assert.That(CallGlobal("decode_states_only").MustGetValueAsInteger(), Is.EqualTo(1));
        Assert.That(IconResource.Counters.Decodes, Is.EqualTo(before), "decodes for size and states");

        CallGlobal("decode_pixel_big").Dispose();
        Assert.That(IconResource.Counters.Decodes, Is.EqualTo(before + 1), "one decode for a pixel");
    }

    // From OD main a3fa537f8, before the change
    private const string MainHashes = "d2a8792417da137712da064403f16b9e,cdf26ae6f615b2e591713412f0218be0," +
        "99d4c53ef3c644478d3c6663426553f3,7910eb9020a9557433a84ccd977e4059,4224fa7e5035832dc2a6abf48824716b," +
        "aac445fdd392f4f6b2de4b12a0186780";

    /// <summary>Made icons give the same PNG bytes, also with the pixels of their sources dropped after each use</summary>
    [Test]
    public void MadeIconBytesStayTheSame([Values(64, 0)] int budgetMb) {
        TestFiles(System.IO.Path.Join("Icon", "generated_hashes.dm"), DMTestFlags.NoError, -1);
        var budget = IconResource.BudgetBytes;
        try {
            IconResource.BudgetBytes = budgetMb * 1024L * 1024L;
            using var hashes = CallGlobal("generated_hashes");
            TestContext.Out.WriteLine(hashes.MustGetValueAsString());
            Assert.That(hashes.MustGetValueAsString(), Is.EqualTo(MainHashes));
        } finally {
            IconResource.BudgetBytes = budget;
        }
    }

    /// <summary>RW makes 5000 icons at start and kept the pixels of all of them, 316 MB, as they had no PNG yet</summary>
    [Test]
    public void MadeIconsGetTheirPngInTheBackground() {
        var budget = IconResource.BudgetBytes;
        try {
            IconResource.BudgetBytes = 1;
            var icons = new IconResource[8];
            for (int i = 0; i < icons.Length; i++) {
                var image = new Image<Rgba32>(32, 32, new Rgba32((byte)(i * 10), 1, 2, 255));
                icons[i] = new IconResource(1000 + i, image, null!, () => {
                    using var stream = new MemoryStream();
                    image.SaveAsPng(stream);
                    return stream.ToArray();
                });
            }

            IconResource.EncodeOld();
            // The newest one keeps its pixels
            Assert.That(() => icons.Count(icon => icon.HeldBytes.Pixels > 0), Is.LessThanOrEqualTo(1).After(5000, 10));
            for (int i = 0; i < icons.Length; i++)
                Assert.That(icons[i].Texture[5, 5], Is.EqualTo(new Rgba32((byte)(i * 10), 1, 2, 255)));
        } finally {
            IconResource.BudgetBytes = budget;
        }
    }

    [Test]
    public void DroppedIconPixelsAreDecodedAgainTheSame() {
        TestFiles(System.IO.Path.Join("Icon", "decode_lazy.dm"), DMTestFlags.NoError, -1);
        var budget = IconResource.BudgetBytes;
        try {
            var big = CallGlobal("decode_pixel_big");
            // A budget below one icon: each decode drops the other
            IconResource.BudgetBytes = 1;
            CallGlobal("decode_pixel_small").Dispose();
            var again = IconResource.Counters.Again;
            var bigAgain = CallGlobal("decode_pixel_big");
            Assert.That(IconResource.Counters.Again, Is.EqualTo(again + 1), "the big icon decoded again");
            Assert.That(bigAgain, Is.EqualTo(big));
            Assert.That(IconResource.Counters.HeldBytes, Is.LessThanOrEqualTo(1100L * 1100 * 4));
        } finally {
            IconResource.BudgetBytes = budget;
        }
    }
}
