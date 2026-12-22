using OpenDreamShared.Dream;
using System.Collections.Concurrent;
using OpenDreamShared.Rendering;
using Robust.Shared.GameStates;
using Robust.Shared.Timing;
using OpenDreamRuntime.Procs.Native;

namespace OpenDreamRuntime.Rendering;

public sealed partial class DMISpriteSystem : EntitySystem {
    [Dependency] private ServerAppearanceSystem _appearance = default!;

    // Sprites with a new appearance that is not registered yet. Main thread only.
    private readonly HashSet<EntityUid> _pendingAppearances = new();
    // Appearances that GetComponentState registered: (sprite, its appearance then, the registered copy)
    private readonly ConcurrentQueue<(EntityUid, ImmutableAppearance, ImmutableAppearance)> _registeredOffThread = new();

    public override void Initialize() {
        SubscribeLocalEvent<DMISpriteComponent, ComponentGetState>(GetComponentState);
    }

    public override void Update(float frameTime) {
        RegisterPendingAppearances();
    }

    // PVS calls this, on other threads too. It must not write to the component: the main thread can change it at the
    // same time, and a write here can put back an old appearance.
    private void GetComponentState(EntityUid uid, DMISpriteComponent component, ref ComponentGetState args) {
        uint? appearanceId = null;
        var appearance = component.Appearance;
        if (appearance != null) {
            // Not registered yet when a change came after the last RegisterPendingAppearances()
            if (!appearance.TryGetId(out appearanceId)) {
                var registered = _appearance.AddAppearance(appearance);
                appearanceId = registered.MustGetId();
                // The queue keeps the registered copy alive until the main thread puts it on the sprite
                _registeredOffThread.Enqueue((uid, appearance, registered));
            }
        }

        args.State = new SharedDMISpriteComponent.DMISpriteComponentState(appearanceId, component.ScreenLocation, component.BoundOffset, component.BoundSize) {
            Loops = LoopsFor(component, args.FromTick)
        };
    }

    /// <summary>The kept animate() steps if they loop forever and the client may have missed them (it has the
    /// sprite from before they changed, or not at all). A finished animation is in the look already.</summary>
    private static OpenDreamShared.Rendering.SharedAppearanceSystem.AnimationEvent[]? LoopsFor(DMISpriteComponent component, GameTick fromTick) {
        var steps = component.AnimSteps;
        if (steps == null || fromTick >= component.AnimTick)
            return null;

        foreach (var step in steps) {
            if (step.Loop < 0)
                return steps;
        }

        return null;
    }

    /// <summary>
    /// Registers the appearances set since the last call, so atoms that look the same hold one appearance.
    /// Once per tick, not on each change: that costs a lookup for every var set.
    /// </summary>
    public void RegisterPendingAppearances() {
        while (_registeredOffThread.TryDequeue(out var entry)) {
            var (uid, unregistered, registered) = entry;
            if (TryComp<DMISpriteComponent>(uid, out var component) && ReferenceEquals(component.Appearance, unregistered))
                SetAppearance(component, registered);
        }

        if (_pendingAppearances.Count == 0)
            return;

        foreach (var uid in _pendingAppearances) {
            if (TryComp<DMISpriteComponent>(uid, out var component) && component.Appearance != null)
                SetAppearance(component, _appearance.AddAppearance(component.Appearance));
        }

        _pendingAppearances.Clear();
    }

    public void SetSpriteAppearance(Entity<DMISpriteComponent> ent, MutableAppearance appearance, bool dirty = true) {
        DMISpriteComponent component = ent.Comp;
        // Not looked up here: a lookup at each var set cost more time than the new object (icon_state change
        // 0.49 us with a lookup, 0.39 us without, 2026-12-07); it is registered once at the end of the tick
        SetSpriteAppearance(ent, new ImmutableAppearance(appearance, _appearance));
        _pendingAppearances.Add(ent.Owner);

        if(dirty)
            Dirty(ent, component);
    }

    public static void SetSpriteAppearance(Entity<DMISpriteComponent> ent, ImmutableAppearance appearance) {
        SetAppearance(ent.Comp, appearance);
    }

    // The only place that sets a sprite's appearance, so a change of opacity always reaches the view cache
    private static void SetAppearance(DMISpriteComponent component, ImmutableAppearance appearance) {
        if ((component.Appearance?.Opacity ?? false) != appearance.Opacity)
            ViewCache.OpacityChanged();
        component.Appearance = appearance;
    }

    /// <summary>As above; an appearance not registered yet is registered with this tick's, before PVS reads it.
    /// Registered by PVS, it went to the clients a tick after the state that used it.</summary>
    public void SetSpriteAppearanceRegistered(Entity<DMISpriteComponent> ent, ImmutableAppearance appearance) {
        SetAppearance(ent.Comp, appearance);
        if (!appearance.TryGetId(out _))
            _pendingAppearances.Add(ent.Owner);
    }

    public void SetSpriteScreenLocation(Entity<DMISpriteComponent> ent, ScreenLocation? screenLocation) {
        DMISpriteComponent component = ent.Comp;
        component.ScreenLocation = screenLocation;
        Dirty(ent, component);
    }

    public void SetSpriteBounds(Entity<DMISpriteComponent> ent, Vector2i boundOffset, Vector2i boundSize) {
        DMISpriteComponent component = ent.Comp;
        if (component.BoundOffset == boundOffset && component.BoundSize == boundSize)
            return;

        component.BoundOffset = boundOffset;
        component.BoundSize = boundSize;
        Dirty(ent, component);
    }
}
