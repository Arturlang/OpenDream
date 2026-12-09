using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using System;
using OpenDreamShared.Dream;

namespace OpenDreamShared.Input;

[Virtual]
public class SharedMouseInputSystem : EntitySystem {
    protected interface IAtomMouseEvent {
        public ClickParams Params { get; }
    }

    [Serializable, NetSerializable]
    public enum MouseButton {
        Left,
        Right,
        Middle,
        Mouse4,
        Mouse5
    }

    public static string GetButtonParamName(MouseButton button) {
        return button switch {
            MouseButton.Right => "right",
            MouseButton.Middle => "middle",
            MouseButton.Mouse4 => "mouse4",
            MouseButton.Mouse5 => "mouse5",
            _ => "left"
        };
    }

    [Serializable, NetSerializable]
    public struct ClickParams(ScreenLocation screenLoc, MouseButton button, bool shift, bool ctrl, bool alt, int iconX, int iconY,
        string control = "", int visX = 0, int visY = 0) {
        public ScreenLocation ScreenLoc { get; } = screenLoc;
        public MouseButton Button { get; } = button;
        public bool Right => Button == MouseButton.Right;
        public bool Middle => Button == MouseButton.Middle;
        public bool Shift { get; } = shift;
        public bool Ctrl { get; } = ctrl;
        public bool Alt { get; } = alt;
        public int IconX { get; } = iconX;
        public int IconY { get; } = iconY;
        /// <summary>vis-x/vis-y, from the drawn box's bottom-left (1-based); 0: not sent (BYOND sends them when they
        /// differ from icon-x/icon-y)</summary>
        public int VisX { get; } = visX;
        public int VisY { get; } = visY;
        /// <summary>The skin control, as "window.control" (BYOND's control argument)</summary>
        public string Control { get; } = control;
    }

    [Serializable, NetSerializable]
    public sealed class AtomClickedEvent(ClientObjectReference clickedAtom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference ClickedAtom { get; } = clickedAtom;
        public ClickParams Params { get; } = clickParams;
        /// <summary>The MouseUp() of the same release. In one event, because the server does not keep the order of
        /// events sent in the same tick, and BYOND calls MouseUp() before Click().</summary>
        public MouseUpEvent? Up;
    }

    [Serializable, NetSerializable]
    public sealed class AtomDraggedEvent(ClientObjectReference srcAtom, ClientObjectReference? over, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference SrcAtom { get; } = srcAtom;
        public ClientObjectReference? OverAtom { get; } = over;
        public ClickParams Params { get; } = clickParams;
        /// <summary>The MouseUp() of the same release, before MouseDrop(). See <see cref="AtomClickedEvent.Up"/>.</summary>
        public MouseUpEvent? Up;
    }

    [Serializable, NetSerializable]
    public sealed class StatClickedEvent(string atomRef, MouseButton button, bool shift, bool ctrl, bool alt)
        : EntityEventArgs, IAtomMouseEvent {
        public string AtomRef = atomRef; // TODO: Use ClientObjectReference

        // TODO: icon-x and icon-y
        // TODO: ScreenLoc doesn't appear at all in the click params
        public ClickParams Params { get; } = new(new(0, 0, 32), button, shift, ctrl, alt, 0, 0);
    }

    /// <summary>A mouse button went down over an atom: client.MouseDown()</summary>
    [Serializable, NetSerializable]
    public sealed class MouseDownEvent(ClientObjectReference atom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference Atom = atom;
        public ClickParams Params { get; } = clickParams;
    }

    /// <summary>A mouse button went up over an atom (null: over no atom): client.MouseUp(). Sent inside the Click or
    /// drop event of the same release.</summary>
    [Serializable, NetSerializable]
    public sealed class MouseUpEvent(ClientObjectReference? atom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference? Atom = atom;
        public ClickParams Params { get; } = clickParams;
    }

    /// <summary>The mouse moved with a button held after a press on SrcAtom: client.MouseDrag()</summary>
    [Serializable, NetSerializable]
    public sealed class MouseDragEvent(ClientObjectReference srcAtom, ClientObjectReference? over, string srcControl,
        ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference SrcAtom = srcAtom;
        public ClientObjectReference? OverAtom = over;
        public string SrcControl = srcControl;
        public ClickParams Params { get; } = clickParams;
    }

    [Serializable, NetSerializable]
    public sealed class MouseEnteredEvent(ClientObjectReference atom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference Atom = atom;
        public ClickParams Params { get; } = clickParams;
    }

    [Serializable, NetSerializable]
    public sealed class MouseExitedEvent(ClientObjectReference atom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference Atom = atom;
        public ClickParams Params { get; } = clickParams;
    }

    /// <summary>The wheel turned over an atom: client.MouseWheel(). Deltas as BYOND, 120 a notch, + is up/right.</summary>
    [Serializable, NetSerializable]
    public sealed class MouseWheelEvent(ClientObjectReference atom, int deltaX, int deltaY, ClickParams clickParams)
        : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference Atom = atom;
        public int DeltaX = deltaX, DeltaY = deltaY;
        public ClickParams Params { get; } = clickParams;
    }

    [Serializable, NetSerializable]
    public sealed class MouseMoveEvent(ClientObjectReference atom, ClickParams clickParams) : EntityEventArgs, IAtomMouseEvent {
        public ClientObjectReference Atom = atom;
        public ClickParams Params { get; } = clickParams;
    }
}
