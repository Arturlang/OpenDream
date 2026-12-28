using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Resources;
using Robust.Shared.IoC;

namespace Content.Tests;

public sealed partial class DMTests {
    private DreamIcon CallForIcon(string name, params DreamValue[] args) {
        Assert.That(_objectTree.TryGetGlobalProc(name, out var proc), $"no proc {name}");
        var result = DreamThread.Run(name, async state => await state.Call(proc!, null, null, args));
        Assert.That(_dreamMan.LastDMException, Is.Null);
        Assert.That(result.TryGetValueAsDreamObject<DreamObjectIcon>(out var icon));
        return icon!.Icon;
    }

    /// <summary>
    /// tg rescales its click catcher every time the view size changes. The same scaled icon has to be found by its
    /// recipe, without generating the pixels.
    /// </summary>
    [Test]
    public void ScaledIconIsFoundAgain() {
        TestFiles(System.IO.Path.Join("Icon", "ScaleUp.dm"), DMTestFlags.NoError, -1);
        var resources = IoCManager.Resolve<DreamResourceManager>();
        DreamIcon Scaled(string state, int width, int height) =>
            CallForIcon("scaled_icon", new DreamValue(state), new DreamValue(width), new DreamValue(height));

        var first = Scaled("grad", 64, 96);
        Assert.That(first.Recipe, Is.Not.Null);
        Assert.That(resources.TryGetIconByRecipe(first.Recipe!, out _), Is.False);
        var made = first.GenerateDMI();
        Assert.That(resources.TryGetIconByRecipe(Scaled("grad", 64, 96).Recipe!, out var found));
        Assert.That(found, Is.SameAs(made));

        Assert.That(Scaled("solid", 64, 96).Recipe, Is.Not.EqualTo(first.Recipe));
        Assert.That(Scaled("grad", 96, 64).Recipe, Is.Not.EqualTo(first.Recipe));
        var blended = CallForIcon("scaled_icon_blended", new DreamValue("grad"), new DreamValue(64), new DreamValue(96));
        Assert.That(blended.Recipe, Is.Not.EqualTo(first.Recipe));
        Assert.That(blended.GenerateDMI(), Is.Not.SameAs(made));

        // Editing the file has to regenerate the pixels
        resources.HotReloadForget(made);
        Assert.That(resources.TryGetIconByRecipe(first.Recipe!, out _), Is.False);
    }
}
