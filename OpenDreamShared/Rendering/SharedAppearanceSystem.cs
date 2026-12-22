using OpenDreamShared.Dream;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using System;

namespace OpenDreamShared.Rendering;

public abstract class SharedAppearanceSystem : EntitySystem {
    public abstract ImmutableAppearance MustGetAppearanceById(uint appearanceId);
    public abstract void RemoveAppearance(ImmutableAppearance appearance);

    [Serializable, NetSerializable]
    public sealed class NewAppearancesEvent(byte[] data) : EntityEventArgs {
        public byte[] Data { get; } = data;
    }

    [Serializable, NetSerializable]
    public sealed class RemoveAppearancesEvent(uint[] appearances) : EntityEventArgs {
        public uint[] Appearances { get; } = appearances;
    }

    [Serializable, NetSerializable]
    public sealed class AnimationEvent(NetEntity entity, uint targetAppearanceId, TimeSpan duration, AnimationEasing easing, int loop, AnimationFlags flags, int delay, bool chainAnim, uint? turfId, string? tag, string? command, string? atomRef, bool stop, uint? startAppearanceId = null)
        : EntityEventArgs {
        public NetEntity Entity = entity;
        public uint TargetAppearanceId = targetAppearanceId;
        /// <summary>The atom's appearance when animate() was called. Vars set in the same tick are in it, and not in any state the client gets.</summary>
        public uint? StartAppearanceId = startAppearanceId;
        public TimeSpan Duration = duration;
        public AnimationEasing Easing = easing;
        public int Loop = loop;
        public AnimationFlags Flags = flags;
        public int Delay = delay;
        public bool ChainAnim = chainAnim;
        public uint? TurfId = turfId;
        /// <summary>The animated turf's place (DM x, y, z); TurfZ 0: not a turf</summary>
        public int TurfX, TurfY, TurfZ;
        public string? Tag = tag;
        public string? Command = command;
        public string? AtomRef = atomRef;
        public bool Stop = stop;
        /// <summary>The atom's animate() sequence this is in (0: none kept) and its place there: a client that gets
        /// a step twice (event and sprite state) runs it once</summary>
        public int Serial, Index;
    }

    /// <summary>A tick's animate() calls for one client, in call order</summary>
    [Serializable, NetSerializable]
    public sealed class AnimationEventsBatch(AnimationEvent[] events) : EntityEventArgs {
        public AnimationEvent[] Events = events;
    }

    [Serializable, NetSerializable]
    public sealed class FlickEvent(ClientObjectReference clientRef, int iconId, string? iconState) : EntityEventArgs {
        public ClientObjectReference ClientRef = clientRef;
        public int IconId = iconId;
        public string? IconState = iconState;
    }

    /// <summary>A tick's flick() calls for one client, in call order</summary>
    [Serializable, NetSerializable]
    public sealed class FlickEventsBatch(FlickEvent[] events) : EntityEventArgs {
        public FlickEvent[] Events = events;
    }
}
