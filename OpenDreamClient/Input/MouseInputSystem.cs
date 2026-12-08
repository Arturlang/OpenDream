using OpenDreamClient.Input.ContextMenu;
using OpenDreamClient.Interface;
using OpenDreamClient.Interface.Controls.UI;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamClient.Rendering;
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
    private ISawmill _sawmill = default!;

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
        // Where the press was in the viewport; a move 3 px or more from it makes the press a drag
        public Vector2 PressRelative;
        // The last MouseDrag sent, so one is sent only when the atom or the place under the mouse changes
        public ClientObjectReference? LastDragOver;
        public string? LastDragLoc;
    }

    public override void Initialize() {
        UpdatesOutsidePrediction = true;
        _sawmill = _logManager.GetSawmill("opendream.mouseinput");

        _contextMenu = new ContextMenuPopup();
        _userInterfaceManager.ModalRoot.AddChild(_contextMenu);
        _clyde.OnWindowFocused += OnWindowFocused;
    }

    /// <summary>The right-click menu closes when its window loses focus, as a Windows menu does</summary>
    private void OnWindowFocused(WindowFocusedEventArgs args) {
        if (!args.Focused && _contextMenu.Visible && _contextMenu.Window?.Id == args.Window.Id)
            _contextMenu.CloseAll();
    }


    public override void Shutdown() {
        CommandBinds.Unregister<MouseInputSystem>();
        _clyde.OnWindowFocused -= OnWindowFocused;
        // Each connection makes a new map overlay (DMISpriteSystem); the old one's mouse map found nothing after a
        // reconnect, so no click reached the world
        _dreamViewOverlay = null;
        _contextMenu.Orphan(); // Initialize makes a new one for the next connection
    }

    public bool HandleViewportEvent(ScalingViewport viewport, GUIBoundKeyEventArgs args, ControlDescriptor descriptor) {
        if (args.State == BoundKeyState.Down)
            return OnPress(viewport, args, descriptor);
        else
            return OnRelease(viewport, args);
    }

    public void HandleStatClick(string atomRef, MouseButton button) {
        bool shift = _inputManager.IsKeyDown(Keyboard.Key.Shift);
        bool ctrl = _inputManager.IsKeyDown(Keyboard.Key.Control);
        bool alt = _inputManager.IsKeyDown(Keyboard.Key.Alt);

        RaiseNetworkEvent(new StatClickedEvent(atomRef, button, shift, ctrl, alt));
    }

    public void HandleAtomMouseEntered(ScalingViewport viewport, Vector2 relativePos, ClientObjectReference atomRef, Vector2i iconPos) {
        UpdateMouseCursor(viewport, atomRef);
        if (!HasMouseEventEnabled(atomRef, AtomMouseEvents.Enter))
            return;

        RaiseNetworkEvent(new MouseEnteredEvent(atomRef, CreateClickParams(viewport, relativePos, iconPos)));
    }

    public void HandleAtomMouseExited(ScalingViewport viewport, ClientObjectReference atomRef) {
        UpdateMouseCursor(viewport, null);
        if (!HasMouseEventEnabled(atomRef, AtomMouseEvents.Exit))
            return;

        RaiseNetworkEvent(new MouseExitedEvent(atomRef, CreateClickParams(viewport, Vector2.Zero, Vector2i.Zero)));
    }

    public void HandleAtomMouseMove(ScalingViewport viewport, Vector2 relativePos, ClientObjectReference atomRef, Vector2i iconPos) {
        if (!HasMouseEventEnabled(atomRef, AtomMouseEvents.Move))
            return;

        RaiseNetworkEvent(new MouseMoveEvent(atomRef, CreateClickParams(viewport, relativePos, iconPos)));
    }

    /// <summary>The wheel turned over the viewport. Delta is Robust's (1 a notch, + up). Null keys: as held now.</summary>
    public void HandleMouseWheel(ScalingViewport viewport, Vector2 relativePos, ScreenCoordinates globalPos, Vector2 delta,
        bool? shift = null, bool? ctrl = null, bool? alt = null) {
        if (GetAtomUnderMouse(viewport, relativePos, globalPos) is not { } under)
            return;
        if (!HasMouseEventEnabled(under.Atom, AtomMouseEvents.Wheel))
            return;

        var p = CreateClickParams(viewport, relativePos, under.IconPosition);
        p = new(p.ScreenLoc, p.Button, shift ?? _inputManager.IsKeyDown(Keyboard.Key.Shift),
            ctrl ?? _inputManager.IsKeyDown(Keyboard.Key.Control), alt ?? _inputManager.IsKeyDown(Keyboard.Key.Alt),
            p.IconX, p.IconY, p.Control);
        RaiseNetworkEvent(new MouseWheelEvent(under.Atom, (int)MathF.Round(delta.X * 120), (int)MathF.Round(delta.Y * 120), p));
    }

    public (ClientObjectReference Atom, Vector2i IconPosition, bool IsScreen)? GetAtomUnderMouse(ScalingViewport viewport, Vector2 relativePos, ScreenCoordinates globalPos) {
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

        // The drawn view turns with the eye's grid when that grid is moved; a sprite of another grid has its own frame
        var turned = !_dreamViewOverlay.MainViewIsWorld || underMouse.GridToView != null;
        var spritePos = DreamViewOverlay.SpriteFrame(underMouse, _dreamViewOverlay.EngineToView(mapCoords.Position));
        if (underMouse.ClickUid == EntityUid.Invalid) { // A turf
            var turf = turned && underMouse.GridUid.IsValid()
                ? GetTurfOnGrid(underMouse.GridUid, spritePos, out _)
                : GetTurfUnderMouse(mapCoords, out _);
            if (turf == null)
                return null;

            return (turf.Value.Atom, turf.Value.IconPosition, false);
        } else {
            var iconPosition = (Vector2i) (((turned ? spritePos : mapCoords.Position) - underMouse.Position) * _dreamInterfaceManager.IconSize);
            var reference = new ClientObjectReference(_entityManager.GetNetEntity(underMouse.ClickUid));

            return (reference, iconPosition, underMouse.IsScreen);
        }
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
        var clickParams = CreateClickParams(viewport, args, underMouse.Value.IconPosition); // If client.show_popup_menu is disabled, this will handle sending right clicks

        _selectedEntity = new(atom, args.PointerLocation, clickParams) { PressRelative = args.RelativePixelPosition };
        if (HasMouseEventEnabled(atom, AtomMouseEvents.Down))
            RaiseNetworkEvent(new MouseDownEvent(atom, clickParams));
        return true;
    }

    /// <summary>
    /// The mouse moved over the map. With a button held after a press, this is client.MouseDrag(): the pressed atom,
    /// the atom under the mouse now, and the held button in the params.
    /// </summary>
    public void HandleDragMove(ScalingViewport viewport, Vector2 relativePos, ClientObjectReference? over, Vector2i iconPos) {
        if (_selectedEntity is not { } selected)
            return;
        if (!selected.IsDrag && (relativePos - selected.PressRelative).Length() > 3f) {
            selected.IsDrag = true;
            UpdateMouseCursor(viewport, selected.Atom);
        }
        if (!selected.IsDrag)
            return;
        if (!HasMouseEventEnabled(selected.Atom, AtomMouseEvents.Drag))
            return;

        var held = selected.ClickParams;
        var now = CreateClickParams(viewport, relativePos, iconPos);
        var loc = now.ScreenLoc.ToCoordinates();
        if (selected.LastDragLoc == loc && Equals(selected.LastDragOver, over))
            return;

        selected.LastDragOver = over;
        selected.LastDragLoc = loc;
        var dragParams = new ClickParams(now.ScreenLoc, held.Button, held.Shift, held.Ctrl, held.Alt, now.IconX,
            now.IconY, now.Control);
        RaiseNetworkEvent(new MouseDragEvent(selected.Atom, over, held.Control, dragParams));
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
            ? new MouseUpEvent(upAtom, CreateClickParams(viewport, args, overAtom?.IconPosition ?? Vector2i.Zero))
            : null;

        if (!_selectedEntity.IsDrag) {
            RaiseNetworkEvent(new AtomClickedEvent(_selectedEntity.Atom, _selectedEntity.ClickParams) { Up = up });
        } else {
            RaiseNetworkEvent(new AtomDraggedEvent(_selectedEntity.Atom, overAtom?.Atom, _selectedEntity.ClickParams) { Up = up });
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

    private ClickParams CreateClickParams(ScalingViewport viewport, GUIBoundKeyEventArgs args, Vector2i iconPos) {
        MouseButton button = GetMouseButton(args.Function);
        bool shift = _inputManager.IsKeyDown(Keyboard.Key.Shift);
        bool ctrl = _inputManager.IsKeyDown(Keyboard.Key.Control);
        bool alt = _inputManager.IsKeyDown(Keyboard.Key.Alt);
        UIBox2i viewportBox = viewport.GetDrawBox();
        Vector2 screenLocPos = (args.RelativePixelPosition - viewportBox.TopLeft) / viewportBox.Size * viewport.ViewportSize;
        ScreenLocation screenLoc = ViewRelativeScreenLoc(viewport, screenLocPos);

        // TODO: Take icon transformations into account for iconPos
        return new(screenLoc, button, shift, ctrl, alt, iconPos.X, iconPos.Y, viewport.ControlName);
    }

    /// <summary>
    /// <see cref="CreateClickParams(OpenDreamClient.Interface.Controls.UI.ScalingViewport,Robust.Client.UserInterface.GUIBoundKeyEventArgs,Robust.Shared.Maths.Vector2i)"/>
    /// but without information about mouse/keyboard buttons
    /// </summary>
    private ClickParams CreateClickParams(ScalingViewport viewport, Vector2 relativePos, Vector2i iconPos) {
        UIBox2i viewportBox = viewport.GetDrawBox();
        Vector2 screenLocPos = (relativePos - viewportBox.TopLeft) / viewportBox.Size * viewport.ViewportSize;
        ScreenLocation screenLoc = ViewRelativeScreenLoc(viewport, screenLocPos);

        // TODO: Take icon transformations into account for iconPos
        return new(screenLoc, MouseButton.Left, false, false, false, iconPos.X, iconPos.Y, viewport.ControlName);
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

        return new ScreenLocation((int)MathF.Floor(x), (int)MathF.Floor(y), iconSize);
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
