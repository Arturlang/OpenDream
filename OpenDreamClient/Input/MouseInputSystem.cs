using OpenDreamClient.Input.ContextMenu;
using OpenDreamClient.Interface;
using OpenDreamClient.Interface.Controls.UI;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamClient.Rendering;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Input;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace OpenDreamClient.Input;

internal sealed partial class MouseInputSystem : SharedMouseInputSystem {
    [Dependency] private IInputManager _inputManager = default!;
    [Dependency] private IUserInterfaceManager _userInterfaceManager = default!;
    [Dependency] private SharedMapSystem _mapManager = default!;
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private MapSystem _mapSystem = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IDreamInterfaceManager _dreamInterfaceManager = default!;
    [Dependency] private ClientAppearanceSystem _appearanceSystem = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private ILogManager _logManager = default!;
    [Dependency] private DreamLevelSystem _levelSystem = default!;
    [Dependency] private IGameTiming _timing = default!;
    private ISawmill _sawmill = default!;

    // Moves and drags go at most once a server tick, newest wins (PERF-50). One per frame filled the one reliable
    // channel, and a press after them waited behind any lost one. A held one goes out before any other input.
    private MouseMoveEvent? _pendingMove;
    private MouseDragEvent? _pendingDrag;
    private TimeSpan _lastMoveSent, _lastDragSent, _lastHeldCheck;
    private bool _mergeMoves;
    private static MouseInputSystem? _instance;

    private DreamViewOverlay? _dreamViewOverlay;
    private ContextMenuPopup _contextMenu = default!;

    /// <summary>For the test probe</summary>
    internal ContextMenuPopup ContextMenu => _contextMenu;
    private EntityClickInformation? _selectedEntity;

    private sealed class EntityClickInformation(ClientObjectReference atom, ScreenCoordinates initialMousePos, ClickParams clickParams) {
        public readonly ClientObjectReference Atom = atom;
        public readonly ScreenCoordinates InitialMousePos = initialMousePos;
        public readonly ClickParams ClickParams = clickParams;
        public bool IsDrag; // If the current click is considered a drag (if the mouse has moved after the click)
        // Where the press was in the viewport; a move over 3 px from it onto another atom makes the press a drag
        public Vector2 PressRelative;
        // The last MouseDrag sent, so one is sent only when the atom or the place under the mouse changes
        public ClientObjectReference? LastDragOver;
        public string? LastDragLoc;
        // Current mouse position, used to update the aim when the view moves
        public required ScalingViewport Viewport;
        public Vector2 MouseRelative;
        public ScreenCoordinates MouseGlobal;
        // The tile under the mouse at the last MouseDrag. We can't tell from the atom if it's a full-screen click catcher.
        public Vector2i? LastTile;
    }

    public override void Initialize() {
        UpdatesOutsidePrediction = true;
        _sawmill = _logManager.GetSawmill("opendream.mouseinput");

        _contextMenu = new ContextMenuPopup();
        _userInterfaceManager.ModalRoot.AddChild(_contextMenu);
        _clyde.OnWindowFocused += OnWindowFocused;
        Subs.CVar(_configurationManager, OpenDreamCVars.MouseMoveMerge, OnMergeChanged, true);
        _instance = this;
    }

    private void OnMergeChanged(bool merge) {
        _mergeMoves = merge;
        if (!merge)
            FlushMoves();
    }

    /// <summary>Send a held MouseMove/MouseDrag now: call before any other input goes to the server, so the server
    /// sees the last mouse place first, as with no merge</summary>
    public static void FlushPendingInput() => _instance?.FlushMoves();

    private void FlushMoves() {
        if (_pendingMove is { } move) {
            _pendingMove = null;
            _lastMoveSent = _timing.RealTime;
            RaiseNetworkEvent(move);
        }

        if (_pendingDrag is { } drag) {
            _pendingDrag = null;
            _lastDragSent = _timing.RealTime;
            RaiseNetworkEvent(drag);
        }
    }

    public override void FrameUpdate(float frameTime) {
        AimHeldButton();

        if (_pendingMove == null && _pendingDrag == null)
            return;

        var now = _timing.RealTime;
        if (_pendingMove is { } move && now - _lastMoveSent >= _timing.TickPeriod) {
            _pendingMove = null;
            _lastMoveSent = now;
            RaiseNetworkEvent(move);
        }

        if (_pendingDrag is { } drag && now - _lastDragSent >= _timing.TickPeriod) {
            _pendingDrag = null;
            _lastDragSent = now;
            RaiseNetworkEvent(drag);
        }
    }

    private void SendMove(MouseMoveEvent move) {
        var now = _timing.RealTime;
        if (!_mergeMoves || now - _lastMoveSent >= _timing.TickPeriod) {
            _pendingMove = null;
            _lastMoveSent = now;
            RaiseNetworkEvent(move);
        } else {
            _pendingMove = move;
        }
    }

    private void SendDrag(MouseDragEvent drag) {
        var now = _timing.RealTime;
        if (!_mergeMoves || now - _lastDragSent >= _timing.TickPeriod) {
            _pendingDrag = null;
            _lastDragSent = now;
            RaiseNetworkEvent(drag);
        } else {
            _pendingDrag = drag;
        }
    }

    /// <summary>Any other input event: the held moves first</summary>
    private void Send(EntityEventArgs ev) {
        FlushMoves();
        RaiseNetworkEvent(ev);
    }

    /// <summary>The right-click menu closes when its window loses focus, as a Windows menu does</summary>
    private void OnWindowFocused(WindowFocusedEventArgs args) {
        if (!args.Focused && _contextMenu.Visible && _contextMenu.Window?.Id == args.Window.Id)
            _contextMenu.CloseAll();
    }


    public override void Shutdown() {
        CommandBinds.Unregister<MouseInputSystem>();
        _clyde.OnWindowFocused -= OnWindowFocused;
        _pendingMove = null;
        _pendingDrag = null;
        if (_instance == this)
            _instance = null;
        // Each connection makes a new map overlay (DMISpriteSystem); the old one's mouse map found nothing after a
        // reconnect, so no click reached the world
        _dreamViewOverlay = null;
        _contextMenu.Orphan(); // Initialize makes a new one for the next connection
    }

    public bool HandleViewportEvent(ScalingViewport viewport, GUIBoundKeyEventArgs args, ControlDescriptor descriptor) {
        FlushMoves();
        if (args.State == BoundKeyState.Down)
            return OnPress(viewport, args, descriptor);
        else
            return OnRelease(viewport, args);
    }

    public void HandleStatClick(string atomRef, MouseButton button) {
        bool shift = _inputManager.IsKeyDown(Keyboard.Key.Shift);
        bool ctrl = _inputManager.IsKeyDown(Keyboard.Key.Control);
        bool alt = _inputManager.IsKeyDown(Keyboard.Key.Alt);

        Send(new StatClickedEvent(atomRef, button, shift, ctrl, alt));
    }

    public void HandleAtomMouseEntered(ScalingViewport viewport, Vector2 relativePos, ClientObjectReference atomRef, Vector2i iconPos, Vector2i? vis = null) {
        FlushMoves(); // the moves over the atom before go first, also when it sends no MouseEntered
        UpdateMouseCursor(viewport, atomRef);
        if (!HasMouseEventEnabled(atomRef, AtomMouseEvents.Enter))
            return;

        Send(new MouseEnteredEvent(atomRef, CreateClickParams(viewport, relativePos, iconPos, vis)));
    }

    public void HandleAtomMouseExited(ScalingViewport viewport, ClientObjectReference atomRef) {
        FlushMoves();
        UpdateMouseCursor(viewport, null);
        if (!HasMouseEventEnabled(atomRef, AtomMouseEvents.Exit))
            return;

        Send(new MouseExitedEvent(atomRef, CreateClickParams(viewport, Vector2.Zero, Vector2i.Zero)));
    }

    public void HandleAtomMouseMove(ScalingViewport viewport, Vector2 relativePos, ClientObjectReference atomRef, Vector2i iconPos, Vector2i? vis = null) {
        // DM reference: MouseMove is called "with no buttons pressed"; a held button sends MouseDrag
        if (_selectedEntity != null || !HasMouseEventEnabled(atomRef, AtomMouseEvents.Move))
            return;

        SendMove(new MouseMoveEvent(atomRef, CreateClickParams(viewport, relativePos, iconPos, vis)));
    }

    /// <summary>The wheel turned over the viewport. Delta is Robust's (1 a notch, + up). Null keys: as held now.</summary>
    public void HandleMouseWheel(ScalingViewport viewport, Vector2 relativePos, ScreenCoordinates globalPos, Vector2 delta,
        bool? shift = null, bool? ctrl = null, bool? alt = null) {
        if (GetAtomUnderMouse(viewport, relativePos, globalPos) is not { } under)
            return;
        if (!HasMouseEventEnabled(under.Atom, AtomMouseEvents.Wheel))
            return;

        var p = CreateClickParams(viewport, relativePos, under.IconPosition, under.VisPosition);
        p = new(p.ScreenLoc, p.Button, shift ?? _inputManager.IsKeyDown(Keyboard.Key.Shift),
            ctrl ?? _inputManager.IsKeyDown(Keyboard.Key.Control), alt ?? _inputManager.IsKeyDown(Keyboard.Key.Alt),
            p.IconX, p.IconY, p.Control, p.VisX, p.VisY);
        Send(new MouseWheelEvent(under.Atom, (int)MathF.Round(delta.X * 120), (int)MathF.Round(delta.Y * 120), p));
    }

    /// <summary>The atom under a point, with BYOND's icon-x/icon-y (1-based, through the transform) and vis-x/vis-y
    /// (null where they equal icon-x/icon-y)</summary>
    public (ClientObjectReference Atom, Vector2i IconPosition, bool IsScreen, Vector2i? VisPosition)? GetAtomUnderMouse(ScalingViewport viewport, Vector2 relativePos, ScreenCoordinates globalPos) {
        _dreamViewOverlay ??= _overlayManager.GetOverlay<DreamViewOverlay>();
        if(_dreamViewOverlay.MouseMap == null)
            return null;

        var viewportBox = viewport.GetDrawBox();
        if (!viewportBox.Contains((int)relativePos.X, (int)relativePos.Y))
            return null; // Was outside of the viewport

        var mapCoords = viewport.ScreenToMap(globalPos.Position);
        var mousePos = (relativePos - viewportBox.TopLeft) / viewportBox.Size * viewport.ViewportSize;
        if (mousePos.X >= _dreamViewOverlay.MouseMap.Size.X || mousePos.Y >= _dreamViewOverlay.MouseMap.Size.Y)
            return null;

        if(_configurationManager.GetCVar(CVars.DisplayCompat))
            return null; //Compat mode causes crashes with RT's GetPixel because OpenGL ES doesn't support GetTexImage()
        var lookupColor = _dreamViewOverlay.MouseMap.GetPixel((int)mousePos.X, (int)mousePos.Y);
        var underMouse = _dreamViewOverlay.MouseMapLookup.GetValueOrDefault(lookupColor);
        if (underMouse == null)
            return null;

        // A host sprite where a shuttle covers the host: the host is not drawn there (EraseUnderGrids), so the mouse
        // takes the ship's sprite there, else its turf. The clear part of a shaped hull tile keeps the host.
        var viewPos = _dreamViewOverlay.EngineToView(mapCoords.Position);
        if (underMouse.GridRank == 0 && !underMouse.IsScreen &&
            _dreamViewOverlay.HostHiddenAt(viewPos, new Vector2i((int)mousePos.X, (int)mousePos.Y), out var shipGrid, out var shipLocal, out var ship)) {
            if (ship == null) {
                if (GetTurfOnGrid(shipGrid, shipLocal, out _) is not { } shipTurf)
                    return null;
                return (shipTurf.Atom, shipTurf.IconPosition + Vector2i.One, false, null);
            }

            underMouse = ship;
        }

        // The drawn view turns with the eye's grid when that grid is moved; a sprite of another grid has its own frame
        var turned = !_dreamViewOverlay.MainViewIsWorld || underMouse.GridToView != null;
        var spritePos = DreamViewOverlay.SpriteFrame(underMouse, viewPos);
        if (underMouse.ClickUid == EntityUid.Invalid) { // A turf
            // With shuttles in view the grids overlap: the hit's own grid, not the first grid at that place
            var turf = (turned || _dreamViewOverlay.ShipMouseMap != null) && underMouse.GridUid.IsValid()
                ? GetTurfOnGrid(underMouse.GridUid, spritePos, out _)
                : GetTurfUnderMouse(mapCoords, out _);
            if (turf == null)
                return null;

            return (turf.Value.Atom, turf.Value.IconPosition + Vector2i.One, false, null);
        } else {
            var reference = new ClientObjectReference(_entityManager.GetNetEntity(underMouse.ClickUid));
            if (IconPoint(underMouse, mousePos) is { } point)
                return (reference, point.Icon, underMouse.IsScreen, point.Vis);

            var offset = ((turned ? spritePos : mapCoords.Position) - underMouse.Position) * _dreamInterfaceManager.IconSize;
            var iconPosition = new Vector2i((int)MathF.Floor(offset.X) + 1, (int)MathF.Floor(offset.Y) + 1);
            return (reference, iconPosition, underMouse.IsScreen, null);
        }
    }

    /// <summary>
    /// icon-x/icon-y and vis-x/vis-y of a mouse map pixel on a drawn sprite, as BYOND 516 (scenes/visxy): the pixel's
    /// top-left corner goes back through the draw matrix into the main icon; x counts from 1 at the left, y from 1 at
    /// the bottom (a y-down floor, so a value on a pixel edge goes down). vis is the pixel in the drawn box of the
    /// main icon, from 1 at its bottom-left.
    /// </summary>
    private (Vector2i Icon, Vector2i? Vis)? IconPoint(RendererMetaData sprite, Vector2 mousePos) {
        var pixel = new Vector2(MathF.Floor(mousePos.X), MathF.Floor(mousePos.Y));
        var boxes = _dreamViewOverlay!.MouseMapBoxes;
        for (var i = boxes.Count - 1; i >= 0; i--) {
            var box = boxes[i];
            if (!ReferenceEquals(box.Sprite, sprite))
                continue;

            var centre = Vector2.Transform(pixel + new Vector2(0.5f), box.FromMouseMap);
            if (centre.X < box.Area.Left || centre.Y < box.Area.Bottom || centre.X >= box.Area.Right || centre.Y >= box.Area.Top)
                continue;

            var local = Vector2.Transform(pixel, box.FromMouseMap) - box.Frame.BottomLeft;
            var icon = new Vector2i((int)MathF.Floor(local.X + 0.001f) + 1, (int)MathF.Ceiling(local.Y - 0.001f));
            if (!Matrix3x2.Invert(box.FromMouseMap, out var toMouseMap))
                return (icon, null);

            // The drawn box of the main icon, in mouse map pixels (y down)
            var a = Vector2.Transform(box.Frame.BottomLeft, toMouseMap);
            var b = Vector2.Transform(box.Frame.BottomRight, toMouseMap);
            var c = Vector2.Transform(box.Frame.TopLeft, toMouseMap);
            var d = Vector2.Transform(box.Frame.TopRight, toMouseMap);
            var left = MathF.Round(MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)));
            var bottom = MathF.Round(MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y)));
            var vis = new Vector2i((int)(pixel.X - left) + 1, (int)(bottom - pixel.Y));
            return (icon, vis == icon ? null : vis);
        }

        return null;
    }

    /// <summary>The turf of a grid under a point in that grid's tiles, as the renderer places them</summary>
    public (ClientObjectReference Atom, Vector2i IconPosition)? GetTurfOnGrid(EntityUid gridEntity, Vector2 local, out uint? turfId) {
        turfId = null;
        if (!_entityManager.TryGetComponent(gridEntity, out MapGridComponent? grid))
            return null;

        // Grid coordinates are half a meter off from entity coordinates
        local += new Vector2(0.5f);
        var position = new Vector2i((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y));
        if (!_mapSystem.TryGetTile(grid, position, out Tile tile) || tile.IsEmpty)
            return null;

        turfId = (uint)tile.TypeId;
        Vector2i turfIconPosition = (Vector2i) ((local - position) * _dreamInterfaceManager.IconSize);
        return (new(position, _levelSystem.GetZ(gridEntity)), turfIconPosition);
    }

    public (ClientObjectReference Atom, Vector2i IconPosition)? GetTurfUnderMouse(MapCoordinates mapCoords, out uint? turfId) {
        // Grid coordinates are half a meter off from entity coordinates
        mapCoords = new MapCoordinates(mapCoords.Position + new Vector2(0.5f), mapCoords.MapId);

        if (_mapManager.TryFindGridAt(mapCoords, out var gridEntity, out var grid)) {
            Vector2i position = _mapSystem.CoordinatesToTile(gridEntity, grid, _mapSystem.MapToGrid(gridEntity, mapCoords));
            _mapSystem.TryGetTile(grid, position, out Tile tile);
            turfId = (uint)tile.TypeId;
            Vector2i turfIconPosition = (Vector2i) ((mapCoords.Position - position) * _dreamInterfaceManager.IconSize);

            return (new(position, _levelSystem.GetZ(gridEntity)), turfIconPosition);
        }

        turfId = null;
        return null;
    }

    private bool OnPress(ScalingViewport viewport, GUIBoundKeyEventArgs args, ControlDescriptor descriptor) {
        //either turf or atom was clicked, and it was a right-click, and the popup menu is enabled, and the right-click parameter is disabled
        if (args.Function == EngineKeyFunctions.UIRightClick && _dreamInterfaceManager.ShowPopupMenus && !descriptor.RightClick.Value) {
            // Pixels, as the draw box: with a UI scale other than 1 the UI units missed the screen object
            _contextMenu.RepopulateEntities(viewport, args.RelativePixelPosition, args.PointerLocation);
            if (_contextMenu.EntityCount != 0) { //don't open a 1x1 empty context menu
                var contextMenuLocation = args.PointerLocation.Position / _userInterfaceManager.ModalRoot.UIScale; // Take scaling into account

                _contextMenu.Measure(_userInterfaceManager.ModalRoot.Size);
                _contextMenu.Open(UIBox2.FromDimensions(contextMenuLocation, _contextMenu.DesiredSize));
            }

            return true;
        }

        var underMouse = GetAtomUnderMouse(viewport, args.RelativePixelPosition, args.PointerLocation);
        if (underMouse == null)
            return false;

        var atom = underMouse.Value.Atom;
        var clickParams = CreateClickParams(viewport, args, underMouse.Value.IconPosition, underMouse.Value.VisPosition); // If client.show_popup_menu is disabled, this will handle sending right clicks

        _selectedEntity = new(atom, args.PointerLocation, clickParams) {
            PressRelative = args.RelativePixelPosition,
            Viewport = viewport,
            MouseRelative = args.RelativePixelPosition,
            MouseGlobal = args.PointerLocation
        };
        _selectedEntity.LastTile = TileUnderMouse(_selectedEntity);
        if (HasMouseEventEnabled(atom, AtomMouseEvents.Down))
            Send(new MouseDownEvent(atom, clickParams));
        return true;
    }

    /// <summary>
    /// The mouse moved over the map. With a button held after a press, this is client.MouseDrag(): the pressed atom,
    /// the atom under the mouse now, and the held button in the params.
    /// </summary>
    public void HandleDragMove(ScalingViewport viewport, Vector2 relativePos, ScreenCoordinates globalPos, ClientObjectReference? over, Vector2i iconPos, Vector2i? vis = null) {
        if (_selectedEntity is not { } selected)
            return;

        selected.Viewport = viewport;
        selected.MouseRelative = relativePos;
        selected.MouseGlobal = globalPos;
        // BYOND: a drag starts over another atom. A move inside the pressed one (a HUD button, an item) is still a
        // click; TGMC turns a drop on itself into ClickOn(), which does nothing for a HUD slot (UI-37).
        if (!selected.IsDrag && (relativePos - selected.PressRelative).Length() > 3f && !Equals(over, selected.Atom)) {
            selected.IsDrag = true;
            UpdateMouseCursor(viewport, selected.Atom);
        }
        if (!selected.IsDrag)
            return;
        if (over != null && _dreamInterfaceManager.ClientPixelShake != Vector2.Zero && GetAimedAtom(selected) is { } aimed)
            SendDragOver(selected, aimed.Atom, aimed.IconPosition, aimed.VisPosition, false);
        else
            SendDragOver(selected, over, iconPos, vis, false);
    }

    /// <summary>The atom under the held mouse, ignoring view shake so gun recoil doesn't move the aim</summary>
    private (ClientObjectReference Atom, Vector2i IconPosition, bool IsScreen, Vector2i? VisPosition)? GetAimedAtom(EntityClickInformation selected) {
        var under = GetAtomUnderMouse(selected.Viewport, selected.MouseRelative, selected.MouseGlobal);
        var shake = ShakePixels(selected.Viewport);
        if (shake == Vector2.Zero || under is null or { IsScreen: true })
            return under;

        var global = new ScreenCoordinates(selected.MouseGlobal.Position + shake, selected.MouseGlobal.Window);
        var aimed = GetAtomUnderMouse(selected.Viewport, selected.MouseRelative + shake, global);
        return aimed is { IsScreen: true } ? null : aimed;
    }

    private Vector2 ShakePixels(ScalingViewport viewport) {
        var shake = _dreamInterfaceManager.ClientPixelShake * _dreamInterfaceManager.IconSize;
        return new Vector2(-shake.X, shake.Y) * viewport.GetDrawBox().Size / viewport.ViewportSize;
    }

    /// <summary>Sends MouseDrag when the view moves under a still mouse. Releasing is still a click.</summary>
    private void AimHeldButton() {
        if (_selectedEntity is not { } selected)
            return;

        var now = _timing.RealTime;
        if (now - _lastHeldCheck < _timing.TickPeriod)
            return;
        _lastHeldCheck = now;

        if (GetAimedAtom(selected) is not { } under)
            return;

        var moved = !Equals(under.Atom, selected.LastDragOver ?? selected.Atom);
        if (!moved && under.IsScreen && TileUnderMouse(selected) != selected.LastTile)
            moved = CoversView(under.Atom);
        if (moved)
            SendDragOver(selected, under.Atom, under.IconPosition, under.VisPosition, true);
    }

    private Vector2i? TileUnderMouse(EntityClickInformation selected) {
        if (_dreamViewOverlay == null)
            return null;

        var map = selected.Viewport.ScreenToMap(selected.MouseGlobal.Position + ShakePixels(selected.Viewport));
        var pos = _dreamViewOverlay.EngineToView(map.Position) + new Vector2(0.5f);
        return new Vector2i((int)MathF.Floor(pos.X), (int)MathF.Floor(pos.Y));
    }

    /// <summary>Whether a screen object is at least half the view's width and height, like SS13's click catcher</summary>
    private bool CoversView(ClientObjectReference atom) {
        if (_dreamViewOverlay?.MouseMap is not { } mouseMap)
            return false;

        Box2? covered = null; // A screen_loc range draws a box for each tile
        foreach (var box in _dreamViewOverlay.MouseMapBoxes) {
            if (!box.IsScreen || !atom.Equals(new ClientObjectReference(_entityManager.GetNetEntity(box.ClickUid))))
                continue;

            var drawn = box.ToMouseMap.TransformBox(box.Area);
            covered = covered?.Union(drawn) ?? drawn;
        }

        return covered is { } area && area.Width * 2 >= mouseMap.Size.X && area.Height * 2 >= mouseMap.Size.Y;
    }

    private void SendDragOver(EntityClickInformation selected, ClientObjectReference? over, Vector2i iconPos, Vector2i? vis, bool stillMouse) {
        var source = selected.Atom;
        // Games treat a middle drag between two atoms without a drop as an aimbot
        if (stillMouse && !selected.IsDrag && selected.ClickParams.Button == MouseButton.Middle && over != null)
            source = over.Value;
        if (!HasMouseEventEnabled(source, AtomMouseEvents.Drag))
            return;

        var held = selected.ClickParams;
        var now = CreateClickParams(selected.Viewport, selected.MouseRelative, iconPos, vis);
        var loc = now.ScreenLoc.ToCoordinates();
        if (!stillMouse && selected.LastDragLoc == loc && Equals(selected.LastDragOver, over))
            return;

        selected.LastDragOver = over;
        selected.LastDragLoc = loc;
        selected.LastTile = TileUnderMouse(selected);
        var dragParams = new ClickParams(now.ScreenLoc, held.Button, held.Shift, held.Ctrl, held.Alt, now.IconX,
            now.IconY, now.Control, now.VisX, now.VisY);
        SendDrag(new MouseDragEvent(source, over, held.Control, dragParams));
    }

    private bool OnRelease(ScalingViewport viewport, GUIBoundKeyEventArgs args) {
        if (_selectedEntity == null) {
            UpdateMouseCursor(viewport, null);
            return false;
        }

        var overAtom = GetAtomUnderMouse(viewport, args.RelativePixelPosition, args.PointerLocation);

        // MouseUp() before Click() or MouseDrop(), as BYOND. Over no atom it names the pressed one, so a press is
        // always followed by a release (TGMC guns fire from MouseDown() until MouseUp()).
        var upAtom = overAtom?.Atom ?? _selectedEntity.Atom;
        var up = HasMouseEventEnabled(upAtom, AtomMouseEvents.Up)
            ? new MouseUpEvent(upAtom, CreateClickParams(viewport, args, overAtom?.IconPosition ?? Vector2i.Zero, overAtom?.VisPosition))
            : null;

        if (!_selectedEntity.IsDrag) {
            Send(new AtomClickedEvent(_selectedEntity.Atom, _selectedEntity.ClickParams) { Up = up });
        } else {
            Send(new AtomDraggedEvent(_selectedEntity.Atom, overAtom?.Atom, _selectedEntity.ClickParams) { Up = up });
        }

        _selectedEntity = null;
        UpdateMouseCursor(viewport, overAtom?.Atom);
        return true;
    }

    private void UpdateMouseCursor(ScalingViewport viewport, ClientObjectReference? mouseOver) {
        var isDragging = _selectedEntity?.IsDrag ?? false;
        if (!mouseOver.HasValue || !_appearanceSystem.TryGetAppearance(mouseOver.Value, out var mouseOverAppearance)) {
            if (!isDragging)
                SetCursorFromDefine(1, _dreamInterfaceManager.Cursors.BaseCursor, viewport);
            return;
        }

        if (isDragging) {
            if (!_appearanceSystem.TryGetAppearance(_selectedEntity!.Atom, out var draggingAppearance)) {
                SetCursorFromDefine(1, _dreamInterfaceManager.Cursors.DragCursor, viewport);
                return;
            }

            // BYOND: an atom with MOUSE_INACTIVE_POINTER (the default) shows no drag pointer, also over a drop zone
            var define = draggingAppearance.MouseDragPointer == 0 ? 0
                : mouseOverAppearance.MouseDropZone ? mouseOverAppearance.MouseDropPointer
                : draggingAppearance.MouseDragPointer;
            var cursor = mouseOverAppearance.MouseDropZone
                ? _dreamInterfaceManager.Cursors.DropCursor
                : _dreamInterfaceManager.Cursors.DragCursor;
            SetCursorFromDefine(define, cursor, viewport);
        } else {
            SetCursorFromDefine(mouseOverAppearance.MouseOverPointer, _dreamInterfaceManager.Cursors.OverCursor, viewport);
        }
    }

    private void SetCursorFromDefine(int define, ICursor? activeCursor, ScalingViewport viewport) {
        _sawmill.Verbose($"SetCursor {define} {activeCursor}");

        if (_dreamInterfaceManager.Cursors.AllStateSet) {
            viewport.CustomCursorShape = _dreamInterfaceManager.Cursors.BaseCursor;
        } else {
            viewport.CustomCursorShape = define switch {
                0 => _dreamInterfaceManager.Cursors.BaseCursor, //MOUSE_INACTIVE_POINTER
                1 => activeCursor, //MOUSE_ACTIVE_POINTER
                //skipping 2 is intentional, it's what byond does
                3 => _dreamInterfaceManager.Cursors.DragCursor, //MOUSE_DRAG_POINTER
                4 => _dreamInterfaceManager.Cursors.DropCursor, //MOUSE_DROP_POINTER
                5 => _clyde.GetStandardCursor(StandardCursorShape.Arrow), //MOUSE_ARROW_POINTER
                6 => _clyde.GetStandardCursor(StandardCursorShape.Crosshair), //MOUSE_CROSSHAIRS_POINTER
                7 => _clyde.GetStandardCursor(StandardCursorShape.Hand), //MOUSE_HAND_POINTER
                _ => null
            };
        }

        _clyde.SetCursor(viewport.CustomCursorShape);
        var cursors = _dreamInterfaceManager.Cursors;
        var shape = viewport.CustomCursorShape;
        CursorName = shape == null ? "default"
            : shape == _clyde.GetStandardCursor(StandardCursorShape.Crosshair) ? "crosshair"
            : shape == _clyde.GetStandardCursor(StandardCursorShape.Hand) ? "hand"
            : shape == cursors.DragCursor ? "drag" : shape == cursors.DropCursor ? "drop"
            : shape == cursors.BaseCursor ? "base" : shape == cursors.OverCursor ? "over" : "standard";
    }

    /// <summary>For tests: the pointer last set over the map (default, base, over, drag, drop, standard)</summary>
    public string CursorName { get; private set; } = "default";

    private ClickParams CreateClickParams(ScalingViewport viewport, GUIBoundKeyEventArgs args, Vector2i iconPos, Vector2i? vis = null) {
        MouseButton button = GetMouseButton(args.Function);
        bool shift = _inputManager.IsKeyDown(Keyboard.Key.Shift);
        bool ctrl = _inputManager.IsKeyDown(Keyboard.Key.Control);
        bool alt = _inputManager.IsKeyDown(Keyboard.Key.Alt);
        UIBox2i viewportBox = viewport.GetDrawBox();
        Vector2 screenLocPos = (args.RelativePixelPosition - viewportBox.TopLeft) / viewportBox.Size * viewport.ViewportSize;
        ScreenLocation screenLoc = ViewRelativeScreenLoc(viewport, screenLocPos);

        return new(screenLoc, button, shift, ctrl, alt, iconPos.X, iconPos.Y, viewport.ControlName, vis?.X ?? 0, vis?.Y ?? 0);
    }

    /// <summary>The same with no mouse or key buttons</summary>
    private ClickParams CreateClickParams(ScalingViewport viewport, Vector2 relativePos, Vector2i iconPos, Vector2i? vis = null) {
        UIBox2i viewportBox = viewport.GetDrawBox();
        Vector2 screenLocPos = (relativePos - viewportBox.TopLeft) / viewportBox.Size * viewport.ViewportSize;
        ScreenLocation screenLoc = ViewRelativeScreenLoc(viewport, screenLocPos);

        return new(screenLoc, MouseButton.Left, false, false, false, iconPos.X, iconPos.Y, viewport.ControlName, vis?.X ?? 0, vis?.Y ?? 0);
    }

    /// <summary>
    /// The screen-loc of a viewport pixel. BYOND counts it from the view's corner even where the
    /// default map grew past the view to fit screen objects, so a HUD left of the view has x of 0 or less.
    /// </summary>
    private ScreenLocation ViewRelativeScreenLoc(ScalingViewport viewport, Vector2 viewportPixel) {
        const int iconSize = 32; // TODO: icon_size other than 32
        float x = viewportPixel.X;
        float y = viewport.ViewportSize.Y - viewportPixel.Y; // Flip the Y

        if (viewport.MapControlId == null) {
            var bounds = _dreamInterfaceManager.DefaultMapBounds;
            x += bounds.Left * iconSize;
            y += bounds.Bottom * iconSize;
        }

        // Pixel offsets from 1 to 32, as BYOND: the last pixel of tile 19 is "19:32" (scenes/visxy)
        var loc = new ScreenLocation((int)MathF.Floor(x), (int)MathF.Floor(y), iconSize);
        return new ScreenLocation(loc.X + 1, loc.Y + 1, loc.PixelOffsetX + 1, loc.PixelOffsetY + 1);
    }

    public static MouseButton GetMouseButton(BoundKeyFunction function) {
        if (function == EngineKeyFunctions.UIRightClick)
            return MouseButton.Right;
        if (function == OpenDreamKeyFunctions.MouseMiddle)
            return MouseButton.Middle;
        if (function == OpenDreamKeyFunctions.MouseButton4)
            return MouseButton.Mouse4;
        if (function == OpenDreamKeyFunctions.MouseButton5)
            return MouseButton.Mouse5;

        return MouseButton.Left;
    }

    private bool HasMouseEventEnabled(ClientObjectReference atomRef, AtomMouseEvents mouseEvent) {
        if (!_appearanceSystem.TryGetAppearance(atomRef, out var appearance))
            return false;

        return appearance.EnabledMouseEvents.HasFlag(mouseEvent);
    }
}
