using System.Text;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Dream;
using OpenDreamShared.Input;
using Robust.Shared.Timing;

namespace OpenDreamRuntime.Input;

internal sealed partial class MouseInputSystem : SharedMouseInputSystem {
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;
    [Dependency] private IDreamMapManager _mapManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly TimeSpan _doubleClickDelay = TimeSpan.FromMilliseconds(250);

    public override void Initialize() {
        base.Initialize();

        SubscribeNetworkEvent<AtomClickedEvent>(OnAtomClicked);
        SubscribeNetworkEvent<AtomDraggedEvent>(OnAtomDragged);
        SubscribeNetworkEvent<StatClickedEvent>(OnStatClicked);
        SubscribeNetworkEvent<MouseEnteredEvent>(OnMouseEntered);
        SubscribeNetworkEvent<MouseExitedEvent>(OnMouseExited);
        SubscribeNetworkEvent<MouseMoveEvent>(OnMouseMove);
        SubscribeNetworkEvent<MouseDownEvent>(OnMouseDown);
        SubscribeNetworkEvent<MouseDragEvent>(OnMouseDrag);
        SubscribeNetworkEvent<MouseWheelEvent>(OnMouseWheel);
    }

    private void OnMouseWheel(MouseWheelEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (_dreamManager.GetFromClientReference(connection, e.Atom) is not DreamObjectAtom atom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Wheel))
            return;

        connection.Client?.SpawnProc("MouseWheel", usr: connection.Mob,
            new DreamValue(atom), new DreamValue(e.DeltaX), new DreamValue(e.DeltaY), TurfOf(atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params, withButton: false))).Dispose();
    }

    /// <summary>The turf of an atom on the map, else null (a screen object). The location argument of BYOND.</summary>
    private DreamValue TurfOf(DreamObjectAtom? atom) {
        if (atom == null)
            return DreamValue.Null;
        if (atom is DreamObjectTurf turf)
            return new DreamValue(turf);
        var pos = _atomManager.GetAtomPosition(atom);
        return _mapManager.TryGetTurfAt((pos.X, pos.Y), pos.Z, out var found) ? new DreamValue(found) : DreamValue.Null;
    }

    /// <summary>The control argument: "window.control", or null when the client sent none</summary>
    private static DreamValue ControlOf(ClickParams clickParams) =>
        string.IsNullOrEmpty(clickParams.Control) ? DreamValue.Null : new DreamValue(clickParams.Control);

    private void OnMouseDown(MouseDownEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (_dreamManager.GetFromClientReference(connection, e.Atom) is not DreamObjectAtom atom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Down))
            return;

        connection.Client?.SpawnProc("MouseDown", usr: connection.Mob,
            new DreamValue(atom), TurfOf(atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    // Not a network event of its own: it comes in the Click or drop event of the release, and runs first
    private void OnMouseUp(MouseUpEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (e.Atom == null || _dreamManager.GetFromClientReference(connection, e.Atom.Value) is not DreamObjectAtom atom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Up))
            return;

        connection.Client?.SpawnProc("MouseUp", usr: connection.Mob,
            new DreamValue(atom), TurfOf(atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void OnMouseDrag(MouseDragEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (_dreamManager.GetFromClientReference(connection, e.SrcAtom) is not DreamObjectAtom src)
            return;
        if (!_atomManager.GetEnabledMouseEvents(src).HasFlag(AtomMouseEvents.Drag))
            return;

        var over = e.OverAtom != null
            ? _dreamManager.GetFromClientReference(connection, e.OverAtom.Value) as DreamObjectAtom
            : null;
        connection.Client?.SpawnProc("MouseDrag", usr: connection.Mob,
            new DreamValue(src), new DreamValue(over), TurfOf(src), TurfOf(over),
            string.IsNullOrEmpty(e.SrcControl) ? DreamValue.Null : new DreamValue(e.SrcControl), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void OnAtomClicked(AtomClickedEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (e.Up != null)
            OnMouseUp(e.Up, sessionEvent);

        var clicked = _dreamManager.GetFromClientReference(connection, e.ClickedAtom);
        if (clicked is not DreamObjectAtom atom)
            return;

        HandleAtomClick(e, atom, sessionEvent);
    }

    private void OnAtomDragged(AtomDraggedEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        if (e.Up != null)
            OnMouseUp(e.Up, sessionEvent);

        var src = _dreamManager.GetFromClientReference(connection, e.SrcAtom);
        if (src is not DreamObjectAtom srcAtom)
            return;

        var usr = connection.Mob;
        var srcPos = _atomManager.GetAtomPosition(srcAtom);
        var over = (e.OverAtom != null)
            ? _dreamManager.GetFromClientReference(connection, e.OverAtom.Value) as DreamObjectAtom
            : null;

        _mapManager.TryGetTurfAt((srcPos.X, srcPos.Y), srcPos.Z, out var srcLoc);

        DreamValue overLocValue = DreamValue.Null;
        if (over != null) {
            var overPos = _atomManager.GetAtomPosition(over);

            _mapManager.TryGetTurfAt((overPos.X, overPos.Y), overPos.Z, out var overLoc);
            overLocValue = new(overLoc);
        }

        connection.Client?.SpawnProc("MouseDrop", usr: usr,
            new DreamValue(src),
            new DreamValue(over),
            new DreamValue(srcLoc), // TODO: Location can be a skin element
            overLocValue,
            ControlOf(e.Params), // The drop ends on the control it started on
            ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void OnStatClicked(StatClickedEvent e, EntitySessionEventArgs sessionEvent) {
        using var atom = _refManager.LocateRef(e.AtomRef);
        if (!atom.TryGetValueAsDreamObject<DreamObjectAtom>(out var dreamObject))
            return;

        HandleAtomClick(e, dreamObject, sessionEvent);
    }

    private void OnMouseEntered(MouseEnteredEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        var atom = _dreamManager.GetFromClientReference(connection, e.Atom);
        if (atom is not DreamObjectAtom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Enter))
            return;

        // Through client.MouseEntered(), which calls the one of the atom unless the game overrides it (BYOND)
        connection.Client?.SpawnProc("MouseEntered", usr: connection.Mob,
            new DreamValue(atom), TurfOf((DreamObjectAtom)atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void OnMouseExited(MouseExitedEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        var atom = _dreamManager.GetFromClientReference(connection, e.Atom);
        if (atom is not DreamObjectAtom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Exit))
            return;

        connection.Client?.SpawnProc("MouseExited", usr: connection.Mob,
            new DreamValue(atom), TurfOf((DreamObjectAtom)atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void OnMouseMove(MouseMoveEvent e, EntitySessionEventArgs sessionEvent) {
        var connection = _dreamManager.GetConnectionBySession(sessionEvent.SenderSession);
        var atom = _dreamManager.GetFromClientReference(connection, e.Atom);
        if (atom is not DreamObjectAtom)
            return;
        if (!_atomManager.GetEnabledMouseEvents(atom).HasFlag(AtomMouseEvents.Move))
            return;

        connection.Client?.SpawnProc("MouseMove", usr: connection.Mob,
            new DreamValue(atom), TurfOf((DreamObjectAtom)atom), ControlOf(e.Params),
            new DreamValue(ConstructClickParams(e.Params))).Dispose();
    }

    private void HandleAtomClick(IAtomMouseEvent e, DreamObjectAtom atom, EntitySessionEventArgs sessionEvent) {
        var session = sessionEvent.SenderSession;
        var connection = _dreamManager.GetConnectionBySession(session);
        var usr = connection.Mob;

        var clickParams = ConstructClickParams(e.Params);

        // Double click fires before the second Click() fires
        if (_timing.RealTime - connection.LastClickTime <= _doubleClickDelay) {
            connection.Client?.SpawnProc("DblClick", usr: usr,
                new DreamValue(atom),
                TurfOf(atom),
                ControlOf(e.Params),
                new DreamValue(clickParams)).Dispose();
        }

        connection.Client?.SpawnProc("Click", usr: usr,
            new DreamValue(atom),
            TurfOf(atom),
            ControlOf(e.Params),
            new DreamValue(clickParams)).Dispose();

        connection.LastClickTime = _timing.RealTime;
    }

    /// <param name="withButton">False for the wheel: no button keys</param>
    private string ConstructClickParams(ClickParams clickParams, bool withButton = true) {
        StringBuilder paramsBuilder = new StringBuilder(96); // Click param strings are typically ~86 chars with all modifiers held. 96 is 64*1.5

        // All of these parameters have been ordered with BYOND parity

        paramsBuilder.Append($"icon-x={clickParams.IconX.ToString()};");
        paramsBuilder.Append($"icon-y={clickParams.IconY.ToString()};");
        if (clickParams.VisX != 0) {
            paramsBuilder.Append($"vis-x={clickParams.VisX.ToString()};");
            paramsBuilder.Append($"vis-y={clickParams.VisY.ToString()};");
        }

        string button = GetButtonParamName(clickParams.Button);

        if (withButton) paramsBuilder.Append($"{button}=1;");

        // Modifier keys
        if (clickParams.Ctrl) paramsBuilder.Append("ctrl=1;");
        if (clickParams.Shift) paramsBuilder.Append("shift=1;");
        if (clickParams.Alt) paramsBuilder.Append("alt=1;");

        if (withButton) paramsBuilder.Append($"button={button};");

        // Screen loc
        paramsBuilder.Append($"screen-loc={clickParams.ScreenLoc.ToCoordinates()}");

        return paramsBuilder.ToString();
    }
}
