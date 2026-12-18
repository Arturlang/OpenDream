using System.Reflection;
using NUnit.Framework;
using OpenDreamRuntime.Resources;

namespace Content.Tests;

/// <summary>
/// PERF-48 follow-up: after icon pixels were decoded on use, tg's spritesheets lost their icons. They make
/// icon("data/spritesheets/x.png"), delete the file, then put the icon in the asset cache: the frames read the file's
/// pixels only then, and it was gone ("Icon resource has no data", escape menu icons missing). Icon/asset_paths.dm
/// runs in the DM suite at the default budget; here also with a budget of 0, which drops each icon's pixels when
/// another is decoded.
/// </summary>
public sealed partial class DMTests {
    [Test]
    public void IconAssetPathsKeepTheirBytesWithNoBudget() {
        var budget = typeof(IconResource).GetField("BudgetBytes", BindingFlags.Public | BindingFlags.Static);
        var old = budget?.GetValue(null);
        try {
            budget?.SetValue(null, 0L);
            TestFiles(System.IO.Path.Join("Icon", "asset_paths.dm"), DMTestFlags.ReturnTrue, -1);
        } finally {
            budget?.SetValue(null, old);
        }
    }
}
