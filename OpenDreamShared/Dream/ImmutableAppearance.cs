using System.Diagnostics.Contracts;
using System.IO;
using Lidgren.Network;
using Robust.Shared.Serialization;
using System.Linq;
using Robust.Shared.ViewVariables;
using Robust.Shared.Maths;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Robust.Shared.GameObjects;
using SharedAppearanceSystem = OpenDreamShared.Rendering.SharedAppearanceSystem;

namespace OpenDreamShared.Dream;

/*
 * Woe, weary traveler, modifying this class is not for the faint of heart.
 * If you modify MutableAppearance, be sure to update the following places:
 * - All of the methods on ImmutableAppearance itself
 * - MutableAppearance
 * - MutableAppearance methods in AtomManager
 * - There may be others
 */

// TODO: Wow this is huge! Probably look into splitting this by most used/least used to reduce the size of these
[Serializable, NetSerializable]
public sealed class ColorMatrixBox(ColorMatrix matrix) {
    public readonly ColorMatrix Matrix = matrix;

    /// <summary>Null for the matrix that changes nothing</summary>
    public static ColorMatrixBox? Of(in ColorMatrix matrix) => matrix.Equals(ColorMatrix.Identity) ? null : new(matrix);
}

[Serializable, NetSerializable]
public sealed class ImmutableAppearance : IEquatable<ImmutableAppearance> {
    private uint? _registeredId;

    [ViewVariables] public readonly string? Name = MutableAppearance.Default.Name;
    [ViewVariables] public readonly string? Desc = MutableAppearance.Default.Desc;
    [ViewVariables] public readonly int? Icon = MutableAppearance.Default.Icon;
    [ViewVariables] public readonly string? IconState = MutableAppearance.Default.IconState;
    [ViewVariables] public readonly AtomDirection Direction = MutableAppearance.Default.Direction;
    [ViewVariables] public readonly bool InheritsDirection = MutableAppearance.Default.InheritsDirection; // Inherits direction when used as an overlay
    // dir was assigned in DM (see MutableAppearance.DirAssigned). Server only: not sent to clients.
    [ViewVariables] public readonly bool DirAssigned;
    [ViewVariables] public readonly UndrawnVars? UndrawnVars; // Also server only
    [ViewVariables] public readonly Vector2i PixelOffset = MutableAppearance.Default.PixelOffset;  // pixel_x and pixel_y
    [ViewVariables] public readonly Vector2i PixelOffset2 = MutableAppearance.Default.PixelOffset2; // pixel_w and pixel_z
    [ViewVariables] public readonly Vector2i IconOffset = MutableAppearance.Default.IconOffset;     // icon_w and icon_z
    [ViewVariables] public readonly Color Color = MutableAppearance.Default.Color;
    [ViewVariables] public readonly byte Alpha = MutableAppearance.Default.Alpha;
    [ViewVariables] public readonly float GlideSize = MutableAppearance.Default.GlideSize;
    [ViewVariables] public readonly float Layer = MutableAppearance.Default.Layer;
    [ViewVariables] public readonly int Plane = MutableAppearance.Default.Plane;
    [ViewVariables] public readonly BlendMode BlendMode = MutableAppearance.Default.BlendMode;
    [ViewVariables] public readonly AppearanceFlags AppearanceFlags = MutableAppearance.Default.AppearanceFlags;
    [ViewVariables] public readonly sbyte Invisibility = MutableAppearance.Default.Invisibility;
    [ViewVariables] public readonly bool Opacity = MutableAppearance.Default.Opacity;
    [ViewVariables] public readonly bool Override = MutableAppearance.Default.Override;
    [ViewVariables] public readonly string? RenderSource = MutableAppearance.Default.RenderSource;
    [ViewVariables] public readonly string? RenderTarget = MutableAppearance.Default.RenderTarget;
    [ViewVariables] public readonly MouseOpacity MouseOpacity = MutableAppearance.Default.MouseOpacity;
    [ViewVariables] public readonly ImmutableAppearance[] Overlays;
    [ViewVariables] public readonly ImmutableAppearance[] Underlays;
    [ViewVariables] public readonly NetEntity[] VisContents;
    [ViewVariables] public readonly DreamFilter[] Filters;
    [ViewVariables] public readonly int[] Verbs;
    // 80 bytes, and most have none
    private readonly ColorMatrixBox? _colorMatrix;
    private static readonly ColorMatrix NoColorMatrix = ColorMatrix.Identity;
    public ref readonly ColorMatrix ColorMatrix {
        get {
            if (_colorMatrix != null)
                return ref _colorMatrix.Matrix;
            return ref NoColorMatrix;
        }
    }

    [ViewVariables] public Vector2i MaptextSize = MutableAppearance.Default.MaptextSize;
    [ViewVariables] public Vector2i MaptextOffset = MutableAppearance.Default.MaptextOffset;
    [ViewVariables] public string? Maptext = MutableAppearance.Default.Maptext;
    [ViewVariables] public AtomMouseEvents EnabledMouseEvents;
    [ViewVariables] public int MouseDragPointer = MutableAppearance.Default.MouseDragPointer;
    [ViewVariables] public bool MouseDropZone = MutableAppearance.Default.MouseDropZone;
    [ViewVariables] public int MouseOverPointer = MutableAppearance.Default.MouseOverPointer;
    [ViewVariables] public int MouseDropPointer = MutableAppearance.Default.MouseDropPointer;
    [ViewVariables] public VisFlags VisFlags = MutableAppearance.Default.VisFlags;
    [ViewVariables] public int AnimateMovement = MutableAppearance.Default.AnimateMovement;

    /// <summary> The Transform property of this appearance, in [a,d,b,e,c,f] order</summary>
    [ViewVariables] public readonly float[] Transform = MutableAppearance.Default.Transform;

    // PixelOffset2 behaves the same as PixelOffset in top-down mode. IconOffset applies only to this icon, not overlays.
    public Vector2i TotalPixelOffset => GetTotalPixelOffset(MapFormat.TopDown);

    public Vector2i GetTotalPixelOffset(MapFormat mapFormat) {
        return AppearancePositioning.GetPixelOffset(this, mapFormat, Vector2i.Zero, Vector2i.Zero, false);
    }

    [NonSerialized] private readonly SharedAppearanceSystem? _appearanceSystem;
    // Server: an object whose finalizer tells the appearance system that this registered appearance is gone.
    // Not a finalizer here: most appearances are never registered (each var change makes one), and every
    // finalizable object lives through a collection and goes through the finalizer thread.
    [NonSerialized] private object? _lifetime;
    [NonSerialized] private int? _storedHashCode;
    [NonSerialized] private List<uint>? _overlayIDs;
    [NonSerialized] private List<uint>? _underlayIDs;

    /// <param name="listsFrom">An appearance whose overlays, underlays, vis_contents and verbs are the same as these:
    /// its arrays are shared, not copied (client animation frames)</param>
    /// <param name="sameFilters">The filters too are the same as those of <paramref name="listsFrom"/></param>
    public ImmutableAppearance(MutableAppearance appearance, SharedAppearanceSystem? serverAppearanceSystem,
        ImmutableAppearance? listsFrom = null, bool sameFilters = false) {
        _appearanceSystem = serverAppearanceSystem;

        Name = appearance.Name;
        Desc = appearance.Desc;
        Icon = appearance.Icon;
        IconState = appearance.IconState;
        Direction = appearance.Direction;
        InheritsDirection = appearance.InheritsDirection;
        DirAssigned = appearance.DirAssigned;
        UndrawnVars = appearance.UndrawnVars;
        PixelOffset = appearance.PixelOffset;
        PixelOffset2 = appearance.PixelOffset2;
        IconOffset = appearance.IconOffset;
        Color = appearance.Color;
        Alpha = appearance.Alpha;
        GlideSize = appearance.GlideSize;
        _colorMatrix = ColorMatrixBox.Of(appearance.ColorMatrix);
        Layer = appearance.Layer;
        Plane = appearance.Plane;
        RenderSource = appearance.RenderSource;
        RenderTarget = appearance.RenderTarget;
        BlendMode = appearance.BlendMode;
        AppearanceFlags = appearance.AppearanceFlags;
        Invisibility = appearance.Invisibility;
        Opacity = appearance.Opacity;
        MouseOpacity = appearance.MouseOpacity;
        Maptext = appearance.Maptext;
        MaptextSize = appearance.MaptextSize;
        MaptextOffset = appearance.MaptextOffset;
        EnabledMouseEvents = appearance.EnabledMouseEvents;
        MouseDragPointer = appearance.MouseDragPointer;
        MouseDropZone = appearance.MouseDropZone;
        MouseOverPointer = appearance.MouseOverPointer;
        MouseDropPointer = appearance.MouseDropPointer;
        VisFlags = appearance.VisFlags;
        AnimateMovement = appearance.AnimateMovement;

        Overlays = listsFrom?.Overlays ?? appearance.Overlays.ToArray();
        Underlays = listsFrom?.Underlays ?? appearance.Underlays.ToArray();

        VisContents = listsFrom?.VisContents ?? appearance.VisContents.ToArray();
        Filters = sameFilters && listsFrom != null ? listsFrom.Filters : appearance.Filters.ToArray();
        Verbs = listsFrom?.Verbs ?? appearance.Verbs.ToArray();
        Override = appearance.Override;

        if (appearance.Transform != MutableAppearance.Default.Transform) {
            // The same numbers as the look the lists come from: its array (an animated look of each frame,
            // PERF-16; the array is never changed)
            if (listsFrom != null && listsFrom.Transform.AsSpan().SequenceEqual(appearance.Transform)) {
                Transform = listsFrom.Transform;
            } else {
                Transform = new float[6];
                Array.Copy(appearance.Transform, Transform, 6);
            }
        }
    }

    public void MarkRegistered(uint registeredId, object? lifetime = null) {
        _registeredId = registeredId;
        _lifetime = lifetime;
    }

    //this should only be called client-side, after network transfer
    public void ResolveOverlays(SharedAppearanceSystem appearanceSystem) {
        if(_overlayIDs is not null)
            for (int i = 0; i < _overlayIDs.Count; i++)
                Overlays[i] = appearanceSystem.MustGetAppearanceById(_overlayIDs[i]);

        if(_underlayIDs is not null)
            for (int i = 0; i < _underlayIDs.Count; i++)
                Underlays[i] = appearanceSystem.MustGetAppearanceById(_underlayIDs[i]);

        _overlayIDs = null;
        _underlayIDs = null;
    }

    /// <summary>
    /// Client, before <see cref="ResolveOverlays"/>: true if an overlay or underlay is in neither table (the
    /// appearance must wait for it).
    /// </summary>
    public bool HasUnknownOverlay(Dictionary<uint, ImmutableAppearance> known, Dictionary<uint, ImmutableAppearance> alsoKnown, out uint missing) {
        missing = 0;
        if (_overlayIDs is not null) {
            foreach (var id in _overlayIDs) {
                if (known.ContainsKey(id) || alsoKnown.ContainsKey(id))
                    continue;
                missing = id;
                return true;
            }
        }

        if (_underlayIDs is not null) {
            foreach (var id in _underlayIDs) {
                if (known.ContainsKey(id) || alsoKnown.ContainsKey(id))
                    continue;
                missing = id;
                return true;
            }
        }

        return false;
    }

    /// <summary>Client, before <see cref="ResolveOverlays"/>: the ids of the overlays and underlays</summary>
    public IEnumerable<uint> UnresolvedOverlayIds() {
        if (_overlayIDs is not null)
            foreach (var id in _overlayIDs)
                yield return id;
        if (_underlayIDs is not null)
            foreach (var id in _underlayIDs)
                yield return id;
    }

    public override bool Equals(object? obj) => obj is ImmutableAppearance immutable && Equals(immutable);

    public bool Equals(ImmutableAppearance? immutableAppearance) {
        if (immutableAppearance == null) return false;

        if (immutableAppearance.Name != Name) return false;
        if (immutableAppearance.Desc != Desc) return false;
        if (immutableAppearance.Icon != Icon) return false;
        if (immutableAppearance.IconState != IconState) return false;
        if (immutableAppearance.Direction != Direction) return false;
        if (immutableAppearance.InheritsDirection != InheritsDirection) return false;
        if (immutableAppearance.DirAssigned != DirAssigned) return false;
        if (immutableAppearance.UndrawnVars != UndrawnVars) return false;
        if (immutableAppearance.PixelOffset != PixelOffset) return false;
        if (immutableAppearance.PixelOffset2 != PixelOffset2) return false;
        if (immutableAppearance.IconOffset != IconOffset) return false;
        if (immutableAppearance.Color != Color) return false;
        if (immutableAppearance.Alpha != Alpha) return false;
        if (!immutableAppearance.GlideSize.Equals(GlideSize)) return false;
        if (_colorMatrix != immutableAppearance._colorMatrix && !immutableAppearance.ColorMatrix.Equals(ColorMatrix)) return false;
        if (!immutableAppearance.Layer.Equals(Layer)) return false;
        if (immutableAppearance.Plane != Plane) return false;
        if (immutableAppearance.RenderSource != RenderSource) return false;
        if (immutableAppearance.RenderTarget != RenderTarget) return false;
        if (immutableAppearance.BlendMode != BlendMode) return false;
        if (immutableAppearance.AppearanceFlags != AppearanceFlags) return false;
        if (immutableAppearance.Invisibility != Invisibility) return false;
        if (immutableAppearance.Opacity != Opacity) return false;
        if (immutableAppearance.MouseOpacity != MouseOpacity) return false;
        if (immutableAppearance.Overlays.Length != Overlays.Length) return false;
        if (immutableAppearance.Underlays.Length != Underlays.Length) return false;
        if (immutableAppearance.VisContents.Length != VisContents.Length) return false;
        if (immutableAppearance.Filters.Length != Filters.Length) return false;
        if (immutableAppearance.Verbs.Length != Verbs.Length) return false;
        if (immutableAppearance.Override != Override) return false;
        if (immutableAppearance.Maptext != Maptext) return false;
        if (immutableAppearance.MaptextSize != MaptextSize) return false;
        if (immutableAppearance.MaptextOffset != MaptextOffset) return false;
        if (immutableAppearance.MouseDragPointer != MouseDragPointer) return false;
        if (immutableAppearance.MouseDropZone != MouseDropZone) return false;
        if (immutableAppearance.MouseOverPointer != MouseOverPointer) return false;
        if (immutableAppearance.MouseDropPointer != MouseDropPointer) return false;
        if (immutableAppearance.VisFlags != VisFlags) return false;
        if (immutableAppearance.AnimateMovement != AnimateMovement) return false;
        // Not in the hash: it must match MutableAppearance's, whose equality (DM ==) leaves this out
        if (immutableAppearance.EnabledMouseEvents != EnabledMouseEvents) return false;

        for (int i = 0; i < Filters.Length; i++) {
            if (immutableAppearance.Filters[i] != Filters[i]) return false;
        }

        for (int i = 0; i < Overlays.Length; i++) {
            if (!immutableAppearance.Overlays[i].Equals(Overlays[i])) return false;
        }

        for (int i = 0; i < Underlays.Length; i++) {
            if (!immutableAppearance.Underlays[i].Equals(Underlays[i])) return false;
        }

        for (int i = 0; i < VisContents.Length; i++) {
            if (immutableAppearance.VisContents[i] != VisContents[i]) return false;
        }

        for (int i = 0; i < Verbs.Length; i++) {
            if (immutableAppearance.Verbs[i] != Verbs[i]) return false;
        }

        for (int i = 0; i < 6; i++) {
            if (!immutableAppearance.Transform[i].Equals(Transform[i])) return false;
        }

        return true;
    }

    /// <summary>
    /// The same test as <see cref="Equals(ImmutableAppearance?)"/>, against a mutable appearance: the server can find
    /// an appearance it has before it makes a new one (most appearance changes give one it has).
    /// </summary>
    public bool EqualsMutable(MutableAppearance appearance) {
        if (appearance.Name != Name) return false;
        if (appearance.Desc != Desc) return false;
        if (appearance.Icon != Icon) return false;
        if (appearance.IconState != IconState) return false;
        if (appearance.Direction != Direction) return false;
        if (appearance.InheritsDirection != InheritsDirection) return false;
        if (appearance.DirAssigned != DirAssigned) return false;
        if (appearance.UndrawnVars != UndrawnVars) return false;
        if (appearance.PixelOffset != PixelOffset) return false;
        if (appearance.PixelOffset2 != PixelOffset2) return false;
        if (appearance.IconOffset != IconOffset) return false;
        if (appearance.Color != Color) return false;
        if (appearance.Alpha != Alpha) return false;
        if (!appearance.GlideSize.Equals(GlideSize)) return false;
        if (!appearance.ColorMatrix.Equals(ColorMatrix)) return false;
        if (!appearance.Layer.Equals(Layer)) return false;
        if (appearance.Plane != Plane) return false;
        if (appearance.RenderSource != RenderSource) return false;
        if (appearance.RenderTarget != RenderTarget) return false;
        if (appearance.BlendMode != BlendMode) return false;
        if (appearance.AppearanceFlags != AppearanceFlags) return false;
        if (appearance.Invisibility != Invisibility) return false;
        if (appearance.Opacity != Opacity) return false;
        if (appearance.MouseOpacity != MouseOpacity) return false;
        if (appearance.Overlays.Count != Overlays.Length) return false;
        if (appearance.Underlays.Count != Underlays.Length) return false;
        if (appearance.VisContents.Count != VisContents.Length) return false;
        if (appearance.Filters.Count != Filters.Length) return false;
        if (appearance.Verbs.Count != Verbs.Length) return false;
        if (appearance.Override != Override) return false;
        if (appearance.Maptext != Maptext) return false;
        if (appearance.MaptextSize != MaptextSize) return false;
        if (appearance.MaptextOffset != MaptextOffset) return false;
        if (appearance.MouseDragPointer != MouseDragPointer) return false;
        if (appearance.MouseDropZone != MouseDropZone) return false;
        if (appearance.MouseOverPointer != MouseOverPointer) return false;
        if (appearance.MouseDropPointer != MouseDropPointer) return false;
        if (appearance.VisFlags != VisFlags) return false;
        if (appearance.AnimateMovement != AnimateMovement) return false;
        if (appearance.EnabledMouseEvents != EnabledMouseEvents) return false;

        for (int i = 0; i < Filters.Length; i++) {
            if (appearance.Filters[i] != Filters[i]) return false;
        }

        // The same object first: the deep test of each overlay is slow (an animated look of each frame, PERF-16)
        for (int i = 0; i < Overlays.Length; i++) {
            if (!ReferenceEquals(appearance.Overlays[i], Overlays[i]) && !appearance.Overlays[i].Equals(Overlays[i]))
                return false;
        }

        for (int i = 0; i < Underlays.Length; i++) {
            if (!ReferenceEquals(appearance.Underlays[i], Underlays[i]) && !appearance.Underlays[i].Equals(Underlays[i]))
                return false;
        }

        for (int i = 0; i < VisContents.Length; i++) {
            if (appearance.VisContents[i] != VisContents[i]) return false;
        }

        for (int i = 0; i < Verbs.Length; i++) {
            if (appearance.Verbs[i] != Verbs[i]) return false;
        }

        for (int i = 0; i < 6; i++) {
            if (!appearance.Transform[i].Equals(Transform[i])) return false;
        }

        return true;
    }

    public uint MustGetId() {
        if(_registeredId is null)
            throw new InvalidDataException("GetID() was called on an appearance without an ID");
        return (uint)_registeredId;
    }

    public bool TryGetId([NotNullWhen(true)] out uint? id) {
        id = _registeredId;
        return _registeredId is not null;
    }

    [SuppressMessage("ReSharper", "NonReadonlyMemberInGetHashCode")]
    public override int GetHashCode() {
        if(_storedHashCode is not null) //because everything is readonly, this only needs to be done once
            return (int)_storedHashCode;

        HashCode hashCode = new HashCode();

        hashCode.Add(Name);
        hashCode.Add(Desc);
        hashCode.Add(Icon);
        hashCode.Add(IconState);
        hashCode.Add(Direction);
        hashCode.Add(InheritsDirection);
        hashCode.Add(DirAssigned);
        hashCode.Add(UndrawnVars);
        hashCode.Add(PixelOffset);
        hashCode.Add(PixelOffset2);
        hashCode.Add(IconOffset);
        hashCode.Add(Color);
        hashCode.Add(ColorMatrix);
        hashCode.Add(Layer);
        hashCode.Add(Invisibility);
        hashCode.Add(Opacity);
        hashCode.Add(Override);
        hashCode.Add(MouseOpacity);
        hashCode.Add(Alpha);
        hashCode.Add(GlideSize);
        hashCode.Add(Plane);
        hashCode.Add(RenderSource);
        hashCode.Add(RenderTarget);
        hashCode.Add(BlendMode);
        hashCode.Add(AppearanceFlags);
        hashCode.Add(Maptext);
        hashCode.Add(MaptextOffset);
        hashCode.Add(MaptextSize);
        hashCode.Add(MouseDragPointer);
        hashCode.Add(MouseDropZone);
        hashCode.Add(MouseOverPointer);
        hashCode.Add(MouseDropPointer);
        hashCode.Add(VisFlags);
        hashCode.Add(AnimateMovement);

        foreach (ImmutableAppearance overlay in Overlays) {
            hashCode.Add(overlay.GetHashCode());
        }

        foreach (ImmutableAppearance underlay in Underlays) {
            hashCode.Add(underlay.GetHashCode());
        }

        foreach (int visContent in VisContents) {
            hashCode.Add(visContent);
        }

        foreach (DreamFilter filter in Filters) {
            hashCode.Add(filter);
        }

        foreach (int verb in Verbs) {
            hashCode.Add(verb);
        }

        for (int i = 0; i < 6; i++) {
            hashCode.Add(Transform[i]);
        }

        _storedHashCode = hashCode.ToHashCode();
        return (int)_storedHashCode;
    }

    public ImmutableAppearance(NetBuffer buffer, IRobustSerializer serializer) {
        Overlays = [];
        Underlays = [];
        VisContents = [];
        Filters = [];
        Verbs =[];

        var property = (IconAppearanceProperty)buffer.ReadByte();
        while (property != IconAppearanceProperty.End) {
            switch (property) {
                case IconAppearanceProperty.Name:
                    Name = buffer.ReadString();
                    break;
                case IconAppearanceProperty.Desc:
                    Desc = buffer.ReadString();
                    break;
                case IconAppearanceProperty.Id:
                    _registeredId = buffer.ReadVariableUInt32();
                    break;
                case IconAppearanceProperty.Icon:
                    Icon = buffer.ReadVariableInt32();
                    break;
                case IconAppearanceProperty.IconState:
                    IconState = buffer.ReadString();
                    break;
                case IconAppearanceProperty.Direction:
                    Direction = (AtomDirection)buffer.ReadByte();
                    break;
                case IconAppearanceProperty.DoesntInheritDirection:
                    InheritsDirection = false;
                    break;
                case IconAppearanceProperty.PixelOffset:
                    PixelOffset = (buffer.ReadVariableInt32(), buffer.ReadVariableInt32());
                    break;
                case IconAppearanceProperty.PixelOffset2:
                    PixelOffset2 = (buffer.ReadVariableInt32(), buffer.ReadVariableInt32());
                    break;
                case IconAppearanceProperty.IconOffset:
                    IconOffset = (buffer.ReadVariableInt32(), buffer.ReadVariableInt32());
                    break;
                case IconAppearanceProperty.Color:
                    Color = new Color(buffer.ReadByte(), buffer.ReadByte(), buffer.ReadByte(), buffer.ReadByte());
                    break;
                case IconAppearanceProperty.Alpha:
                    Alpha = buffer.ReadByte();
                    break;
                case IconAppearanceProperty.GlideSize:
                    GlideSize = buffer.ReadFloat();
                    break;
                case IconAppearanceProperty.Layer:
                    Layer = buffer.ReadFloat();
                    break;
                case IconAppearanceProperty.Plane:
                    Plane = buffer.ReadVariableInt32();
                    break;
                case IconAppearanceProperty.BlendMode:
                    BlendMode = (BlendMode)buffer.ReadByte();
                    break;
                case IconAppearanceProperty.AppearanceFlags:
                    AppearanceFlags = (AppearanceFlags)buffer.ReadInt32();
                    break;
                case IconAppearanceProperty.Invisibility:
                    Invisibility = buffer.ReadSByte();
                    break;
                case IconAppearanceProperty.Opacity:
                    Opacity = buffer.ReadBoolean();
                    break;
                case IconAppearanceProperty.Override:
                    Override = buffer.ReadBoolean();
                    break;
                case IconAppearanceProperty.RenderSource:
                    RenderSource = buffer.ReadString();
                    break;
                case IconAppearanceProperty.RenderTarget:
                    RenderTarget = buffer.ReadString();
                    break;
                case IconAppearanceProperty.MouseOpacity:
                    MouseOpacity = (MouseOpacity)buffer.ReadByte();
                    break;
                case IconAppearanceProperty.ColorMatrix:
                    _colorMatrix = ColorMatrixBox.Of(new(
                        buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle(), buffer.ReadSingle()
                    ));

                    break;
                case IconAppearanceProperty.Overlays: {
                    var overlaysCount = buffer.ReadVariableInt32();

                    Overlays = new ImmutableAppearance[overlaysCount];
                    _overlayIDs = new(overlaysCount);
                    for (int overlaysI = 0; overlaysI < overlaysCount; overlaysI++) {
                        _overlayIDs.Add(buffer.ReadVariableUInt32());
                    }

                    break;
                }
                case IconAppearanceProperty.Underlays: {
                    var underlaysCount = buffer.ReadVariableInt32();

                    Underlays = new ImmutableAppearance[underlaysCount];
                    _underlayIDs = new(underlaysCount);
                    for (int underlaysI = 0; underlaysI < underlaysCount; underlaysI++) {
                        _underlayIDs.Add(buffer.ReadVariableUInt32());
                    }

                    break;
                }
                case IconAppearanceProperty.VisContents: {
                    var visContentsCount = buffer.ReadVariableInt32();

                    VisContents = new NetEntity[visContentsCount];
                    for (int visContentsI = 0; visContentsI < visContentsCount; visContentsI++) {
                        VisContents[visContentsI] = new NetEntity(buffer.ReadInt32());
                    }

                    break;
                }
                case IconAppearanceProperty.Filters: {
                    var filtersCount = buffer.ReadInt32();

                    Filters = new DreamFilter[filtersCount];
                    for (int filtersI = 0; filtersI < filtersCount; filtersI++) {
                        var filterLength = buffer.ReadVariableInt32();
                        var filterData = buffer.ReadBytes(filterLength);
                        using var filterStream = new MemoryStream(filterData);
                        var filter = serializer.Deserialize<DreamFilter>(filterStream);

                        Filters[filtersI] = filter;
                    }

                    break;
                }
                case IconAppearanceProperty.Verbs: {
                    var verbsCount = buffer.ReadVariableInt32();

                    Verbs = new int[verbsCount];
                    for (int verbsI = 0; verbsI < verbsCount; verbsI++) {
                        Verbs[verbsI] = buffer.ReadVariableInt32();
                    }

                    break;
                }
                case IconAppearanceProperty.Transform: {
                    Transform = [
                        buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle(),
                        buffer.ReadSingle(), buffer.ReadSingle()
                    ];

                    break;
                }
                case IconAppearanceProperty.Maptext: {
                    Maptext = buffer.ReadString();
                    break;
                }
                case IconAppearanceProperty.MaptextSize: {
                    MaptextSize = (buffer.ReadVariableInt32(), buffer.ReadVariableInt32());
                    break;
                }
                case IconAppearanceProperty.MaptextOffset: {
                    MaptextOffset = (buffer.ReadVariableInt32(), buffer.ReadVariableInt32());
                    break;
                }
                case IconAppearanceProperty.EnabledMouseEvents: {
                    EnabledMouseEvents = (AtomMouseEvents)buffer.ReadByte();
                    break;
                }
                case IconAppearanceProperty.MouseDragPointer: {
                    MouseDragPointer = buffer.ReadVariableInt32();
                    break;
                }
                case IconAppearanceProperty.MouseDropZone: {
                    MouseDropZone = true;
                    break;
                }
                case IconAppearanceProperty.MouseOverPointer: {
                    MouseOverPointer = buffer.ReadVariableInt32();
                    break;
                }
                case IconAppearanceProperty.MouseDropPointer: {
                    MouseDropPointer = buffer.ReadVariableInt32();
                    break;
                }
                case IconAppearanceProperty.VisFlags: {
                    VisFlags = (VisFlags)buffer.ReadVariableInt32();
                    break;
                }
                case IconAppearanceProperty.AnimateMovement: {
                    AnimateMovement = buffer.ReadVariableInt32();
                    break;
                }
                default:
                    throw new Exception($"Invalid property {property}");
            }

            property = (IconAppearanceProperty)buffer.ReadByte();
        }

        if(_registeredId is null)
            throw new Exception("No appearance ID found in buffer");
    }

    //Creates an editable *copy* of this appearance, which must be added to the ServerAppearanceSystem to be used.
    [Pure]
    public MutableAppearance ToMutable() {
        MutableAppearance result = MutableAppearance.Get();

        result.Name = Name;
        result.Desc = Desc;
        result.Icon = Icon;
        result.IconState = IconState;
        result.Direction = Direction;
        result.InheritsDirection = InheritsDirection;
        result.DirAssigned = DirAssigned;
        result.UndrawnVars = UndrawnVars;
        result.PixelOffset = PixelOffset;
        result.PixelOffset2 = PixelOffset2;
        result.IconOffset = IconOffset;
        result.Color = Color;
        result.Alpha = Alpha;
        result.GlideSize = GlideSize;
        result.ColorMatrix = ColorMatrix;
        result.Layer = Layer;
        result.Plane = Plane;
        result.RenderSource = RenderSource;
        result.RenderTarget = RenderTarget;
        result.BlendMode = BlendMode;
        result.AppearanceFlags = AppearanceFlags;
        result.Invisibility = Invisibility;
        result.Opacity = Opacity;
        result.MouseOpacity = MouseOpacity;
        result.Override = Override;
        result.Maptext = Maptext;
        result.MaptextOffset = MaptextOffset;
        result.MaptextSize = MaptextSize;
        result.EnabledMouseEvents = EnabledMouseEvents;
        result.MouseDragPointer = MouseDragPointer;
        result.MouseDropZone = MouseDropZone;
        result.MouseOverPointer = MouseOverPointer;
        result.MouseDropPointer = MouseDropPointer;
        result.VisFlags = VisFlags;
        result.AnimateMovement = AnimateMovement;

        result.Overlays.EnsureCapacity(Overlays.Length);
        result.Underlays.EnsureCapacity(Underlays.Length);
        result.VisContents.EnsureCapacity(VisContents.Length);
        result.Filters.EnsureCapacity(Filters.Length);
        result.Verbs.EnsureCapacity(Verbs.Length);
        result.Overlays.AddRange(Overlays);
        result.Underlays.AddRange(Underlays);
        result.VisContents.AddRange(VisContents);
        result.Filters.AddRange(Filters);
        result.Verbs.AddRange(Verbs);

        if (Transform != MutableAppearance.Default.Transform) {
            result.Transform = new float[6];
            Array.Copy(Transform, result.Transform, 6);
        }

        return result;
    }

    public void WriteToBuffer(NetBuffer buffer, IRobustSerializer serializer) {
        buffer.Write((byte)IconAppearanceProperty.Id);
        buffer.WriteVariableUInt32(MustGetId());

        if (Name != MutableAppearance.Default.Name) {
            buffer.Write((byte)IconAppearanceProperty.Name);
            buffer.Write(Name ?? string.Empty);
        }

        if (Desc != MutableAppearance.Default.Desc) {
            buffer.Write((byte)IconAppearanceProperty.Desc);
            buffer.Write(Desc);
        }

        if (Icon != null) {
            buffer.Write((byte)IconAppearanceProperty.Icon);
            buffer.WriteVariableInt32(Icon.Value);
        }

        if (IconState != null) {
            buffer.Write((byte)IconAppearanceProperty.IconState);
            buffer.Write(IconState);
        }

        if (Direction != MutableAppearance.Default.Direction) {
            buffer.Write((byte)IconAppearanceProperty.Direction);
            buffer.Write((byte)Direction);
        }

        if (InheritsDirection != true) {
            buffer.Write((byte)IconAppearanceProperty.DoesntInheritDirection);
        }

        if (PixelOffset != MutableAppearance.Default.PixelOffset) {
            buffer.Write((byte)IconAppearanceProperty.PixelOffset);
            buffer.WriteVariableInt32(PixelOffset.X);
            buffer.WriteVariableInt32(PixelOffset.Y);
        }

        if (PixelOffset2 != MutableAppearance.Default.PixelOffset2) {
            buffer.Write((byte)IconAppearanceProperty.PixelOffset2);
            buffer.WriteVariableInt32(PixelOffset2.X);
            buffer.WriteVariableInt32(PixelOffset2.Y);
        }

        if (IconOffset != MutableAppearance.Default.IconOffset) {
            buffer.Write((byte)IconAppearanceProperty.IconOffset);
            buffer.WriteVariableInt32(IconOffset.X);
            buffer.WriteVariableInt32(IconOffset.Y);
        }

        if (Color != MutableAppearance.Default.Color) {
            buffer.Write((byte)IconAppearanceProperty.Color);
            buffer.Write(Color.RByte);
            buffer.Write(Color.GByte);
            buffer.Write(Color.BByte);
            buffer.Write(Color.AByte);
        }

        if (Alpha != MutableAppearance.Default.Alpha) {
            buffer.Write((byte)IconAppearanceProperty.Alpha);
            buffer.Write(Alpha);
        }

        if (!GlideSize.Equals(MutableAppearance.Default.GlideSize)) {
            buffer.Write((byte)IconAppearanceProperty.GlideSize);
            buffer.Write(GlideSize);
        }

        if (!ColorMatrix.Equals(MutableAppearance.Default.ColorMatrix)) {
            buffer.Write((byte)IconAppearanceProperty.ColorMatrix);

            foreach (var value in ColorMatrix.GetValues())
                buffer.Write(value);
        }

        if (!Layer.Equals(MutableAppearance.Default.Layer)) {
            buffer.Write((byte)IconAppearanceProperty.Layer);
            buffer.Write(Layer);
        }

        if (Plane != MutableAppearance.Default.Plane) {
            buffer.Write((byte)IconAppearanceProperty.Plane);
            buffer.WriteVariableInt32(Plane);
        }

        if (BlendMode != MutableAppearance.Default.BlendMode) {
            buffer.Write((byte)IconAppearanceProperty.BlendMode);
            buffer.Write((byte)BlendMode);
        }

        if (AppearanceFlags != MutableAppearance.Default.AppearanceFlags) {
            buffer.Write((byte)IconAppearanceProperty.AppearanceFlags);
            buffer.Write((int)AppearanceFlags);
        }

        if (Invisibility != MutableAppearance.Default.Invisibility) {
            buffer.Write((byte)IconAppearanceProperty.Invisibility);
            buffer.Write(Invisibility);
        }

        if (Opacity != MutableAppearance.Default.Opacity) {
            buffer.Write((byte)IconAppearanceProperty.Opacity);
            buffer.Write(Opacity);
        }

        if (Override != MutableAppearance.Default.Override) {
            buffer.Write((byte)IconAppearanceProperty.Override);
            buffer.Write(Override);
        }

        if (!string.IsNullOrWhiteSpace(RenderSource)) {
            buffer.Write((byte)IconAppearanceProperty.RenderSource);
            buffer.Write(RenderSource);
        }

        if (!string.IsNullOrWhiteSpace(RenderTarget)) {
            buffer.Write((byte)IconAppearanceProperty.RenderTarget);
            buffer.Write(RenderTarget);
        }

        if (MouseOpacity != MutableAppearance.Default.MouseOpacity) {
            buffer.Write((byte)IconAppearanceProperty.MouseOpacity);
            buffer.Write((byte)MouseOpacity);
        }

        if (Overlays.Length != 0) {
            buffer.Write((byte)IconAppearanceProperty.Overlays);

            buffer.WriteVariableInt32(Overlays.Length);
            foreach (var overlay in Overlays) {
                buffer.WriteVariableUInt32(overlay.MustGetId());
            }
        }

        if (Underlays.Length != 0) {
            buffer.Write((byte)IconAppearanceProperty.Underlays);

            buffer.WriteVariableInt32(Underlays.Length);
            foreach (var underlay in Underlays) {
                buffer.WriteVariableUInt32(underlay.MustGetId());
            }
        }

        if (VisContents.Length != 0) {
            buffer.Write((byte)IconAppearanceProperty.VisContents);

            buffer.WriteVariableInt32(VisContents.Length);
            foreach (var item in VisContents) {
                buffer.Write((int)item);
            }
        }

        if (Filters.Length != 0) {
            buffer.Write((byte)IconAppearanceProperty.Filters);

            buffer.Write(Filters.Length);
            foreach (var filter in Filters) {
                using var filterStream = new MemoryStream();

                serializer.Serialize(filterStream, filter);
                buffer.WriteVariableInt32((int)filterStream.Length);
                filterStream.TryGetBuffer(out var filterBuffer);
                buffer.Write(filterBuffer);
            }
        }

        if (Verbs.Length != 0) {
            buffer.Write((byte)IconAppearanceProperty.Verbs);

            buffer.WriteVariableInt32(Verbs.Length);
            foreach (var verb in Verbs) {
                buffer.WriteVariableInt32(verb);
            }
        }

        if (!Transform.SequenceEqual(MutableAppearance.Default.Transform)) {
            buffer.Write((byte)IconAppearanceProperty.Transform);

            for (int i = 0; i < 6; i++) {
                buffer.Write(Transform[i]);
            }
        }

        if(!string.IsNullOrEmpty(Maptext)){
            buffer.Write((byte) IconAppearanceProperty.Maptext);
            buffer.Write(Maptext);
        }

        if (MaptextOffset != MutableAppearance.Default.MaptextOffset) {
            buffer.Write((byte)IconAppearanceProperty.MaptextOffset);
            buffer.WriteVariableInt32(MaptextOffset.X);
            buffer.WriteVariableInt32(MaptextOffset.Y);
        }

        if (MaptextSize != MutableAppearance.Default.MaptextSize) {
            buffer.Write((byte)IconAppearanceProperty.MaptextSize);
            buffer.WriteVariableInt32(MaptextSize.X);
            buffer.WriteVariableInt32(MaptextSize.Y);
        }

        if (EnabledMouseEvents != MutableAppearance.Default.EnabledMouseEvents) {
            buffer.Write((byte)IconAppearanceProperty.EnabledMouseEvents);
            buffer.Write((byte)EnabledMouseEvents);
        }

        if (MouseDragPointer != MutableAppearance.Default.MouseDragPointer) {
            buffer.Write((byte)IconAppearanceProperty.MouseDragPointer);
            buffer.WriteVariableInt32(MouseDragPointer);
        }

        if (MouseDropZone) {
            buffer.Write((byte)IconAppearanceProperty.MouseDropZone);
        }

        if (MouseOverPointer != MutableAppearance.Default.MouseOverPointer) {
            buffer.Write((byte)IconAppearanceProperty.MouseOverPointer);
            buffer.WriteVariableInt32(MouseOverPointer);
        }

        if (MouseDropPointer != MutableAppearance.Default.MouseDropPointer) {
            buffer.Write((byte)IconAppearanceProperty.MouseDropPointer);
            buffer.WriteVariableInt32(MouseDropPointer);
        }

        if (VisFlags != MutableAppearance.Default.VisFlags) {
            buffer.Write((byte)IconAppearanceProperty.VisFlags);
            buffer.WriteVariableInt32((int)VisFlags);
        }

        if (AnimateMovement != MutableAppearance.Default.AnimateMovement) {
            buffer.Write((byte)IconAppearanceProperty.AnimateMovement);
            buffer.WriteVariableInt32(AnimateMovement);
        }

        buffer.Write((byte)IconAppearanceProperty.End);
    }

    public int ReadFromBuffer(NetBuffer buffer, IRobustSerializer serializer) {
        throw new NotImplementedException();
    }
}
