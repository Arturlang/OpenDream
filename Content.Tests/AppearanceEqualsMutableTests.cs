using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenDreamShared.Dream;
using Robust.Shared.Maths;

namespace Content.Tests;

/// <summary>
/// The server finds a known appearance from a mutable one (ImmutableAppearance.EqualsMutable and the mutable hash).
/// It must give the same answer as a new immutable appearance and Equals would.
/// </summary>
[TestFixture]
public sealed class AppearanceEqualsMutableTests {
    private static readonly List<(string Name, Action<MutableAppearance> Change)> Changes = new() {
        ("name", a => a.Name = "x"), ("desc", a => a.Desc = "d"), ("icon", a => a.Icon = 7),
        ("icon_state", a => a.IconState = "s"), ("dir", a => a.Direction = AtomDirection.North),
        ("inherits dir", a => a.InheritsDirection = false), ("dir assigned", a => a.DirAssigned = true),
        ("pixel", a => a.PixelOffset = new Vector2i(1, 2)), ("pixel w/z", a => a.PixelOffset2 = new Vector2i(3, 4)),
        ("icon w/z", a => a.IconOffset = new Vector2i(5, 6)), ("color", a => a.Color = Color.Red),
        ("alpha", a => a.Alpha = 10), ("glide", a => a.GlideSize = 2), ("layer", a => a.Layer = 4),
        ("plane", a => a.Plane = 3), ("render source", a => a.RenderSource = "r"), ("render target", a => a.RenderTarget = "t"),
        ("blend", a => a.BlendMode = BlendMode.Add), ("flags", a => a.AppearanceFlags = AppearanceFlags.KeepTogether),
        ("invisibility", a => a.Invisibility = 5), ("opacity", a => a.Opacity = true), ("override", a => a.Override = true),
        ("mouse opacity", a => a.MouseOpacity = MouseOpacity.Opaque), ("maptext", a => a.Maptext = "m"),
        ("maptext size", a => a.MaptextSize = new Vector2i(64, 8)), ("maptext offset", a => a.MaptextOffset = new Vector2i(1, 1)),
        ("drag pointer", a => a.MouseDragPointer = 2), ("drop zone", a => a.MouseDropZone = true),
        ("over pointer", a => a.MouseOverPointer = 3), ("drop pointer", a => a.MouseDropPointer = 4),
        ("vis flags", a => a.VisFlags = VisFlags.InheritIcon), ("animate movement", a => a.AnimateMovement = 0),
        ("mouse events", a => a.EnabledMouseEvents = AtomMouseEvents.Enter | AtomMouseEvents.Down),
        ("verb", a => a.Verbs.Add(3)), ("transform", a => a.Transform = new float[] { 2, 0, 0, 0, 1, 0 }),
        ("overlay", a => a.Overlays.Add(new ImmutableAppearance(MutableAppearance.Default, null))),
        ("underlay", a => a.Underlays.Add(new ImmutableAppearance(MutableAppearance.Default, null))),
    };

    [Test]
    public void SameAsImmutableEquals() {
        foreach (var (name, change) in Changes) {
            var plain = MutableAppearance.Get();
            var changed = MutableAppearance.Get();
            try {
                change(changed);
                var plainImmutable = new ImmutableAppearance(plain, null);
                var changedImmutable = new ImmutableAppearance(changed, null);

                Assert.That(changedImmutable.EqualsMutable(changed), Is.True, name);
                Assert.That(changed.GetHashCode(), Is.EqualTo(changedImmutable.GetHashCode()), name);
                Assert.That(plainImmutable.EqualsMutable(changed), Is.EqualTo(plainImmutable.Equals(changedImmutable)), name);
                Assert.That(plainImmutable.EqualsMutable(changed), Is.False, name);
            } finally {
                plain.Dispose();
                changed.Dispose();
            }
        }
    }

    /// <summary>
    /// MISC-56: the server dedupe must keep looks with other mouse event flags apart, or an atom with mouse procs
    /// gets the appearance of a plain atom and the client sends it no events. DM == (MutableAppearance) ignores them.
    /// </summary>
    [Test]
    public void MouseEventsKeepImmutableAppearancesApart() {
        var plain = MutableAppearance.Get();
        var hover = MutableAppearance.Get();
        try {
            hover.EnabledMouseEvents = AtomMouseEvents.Enter;
            var plainImmutable = new ImmutableAppearance(plain, null);
            var hoverImmutable = new ImmutableAppearance(hover, null);

            Assert.That(plainImmutable.Equals(hoverImmutable), Is.False);
            Assert.That(plainImmutable.EqualsMutable(hover), Is.False);
            Assert.That(hoverImmutable.EqualsMutable(plain), Is.False);
            Assert.That(plain.Equals(hover), Is.True, "DM ==");
            Assert.That(plain.GetHashCode(), Is.EqualTo(hover.GetHashCode()));
        } finally {
            plain.Dispose();
            hover.Dispose();
        }
    }

    /// <summary>
    /// PERF-16: the client uses an animated look again if EqualsMutable says the animated values did not change. A
    /// look made with the lists of a base (listsFrom, as each frame of an animation) must see each change too, and a
    /// transform shared with the base must not be the base's when the numbers differ.
    /// </summary>
    [Test]
    public void LookWithBaseListsSeesEachChange() {
        var baseMutable = MutableAppearance.Get();
        baseMutable.Transform = new float[] { 1, 0, 3, 0, 1, 0 };
        baseMutable.Overlays.Add(new ImmutableAppearance(MutableAppearance.Default, null));
        var baseLook = new ImmutableAppearance(baseMutable, null);
        try {
            var same = new ImmutableAppearance(baseMutable, null, baseLook, true);
            Assert.That(same.EqualsMutable(baseMutable), Is.True);
            Assert.That(same.Transform, Is.SameAs(baseLook.Transform), "equal transform: the base's array");

            foreach (var (name, change) in Changes) {
                if (name is "verb" or "overlay" or "underlay")
                    continue; // Lists come from the base: an animation never changes them
                var frame = baseLook.ToMutable();
                try {
                    change(frame);
                    Assert.That(same.EqualsMutable(frame), Is.False, name);
                    var look = new ImmutableAppearance(frame, null, baseLook, true);
                    Assert.That(look.EqualsMutable(frame), Is.True, name);
                    if (name == "transform") {
                        Assert.That(look.Transform, Is.Not.SameAs(baseLook.Transform));
                        Assert.That(look.Transform[0], Is.EqualTo(2f));
                        Assert.That(baseLook.Transform[2], Is.EqualTo(3f));
                    }
                } finally {
                    frame.Dispose();
                }
            }
        } finally {
            baseMutable.Dispose();
        }
    }
}
