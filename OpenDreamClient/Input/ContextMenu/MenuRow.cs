using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace OpenDreamClient.Input.ContextMenu;

/// <summary>
/// One entry of a right-click menu, drawn as a Windows menu entry like BYOND's: an icon column, the text, and an
/// arrow when it opens a submenu. Highlighted under the mouse.
/// </summary>
internal sealed class MenuRow : PanelContainer {
    public static readonly Color Background = Color.FromHex("#F9F9F9");
    public static readonly Color Border = Color.FromHex("#CCCCCC");
    private static readonly StyleBox Normal = new StyleBoxFlat(Background);
    private static readonly StyleBox Highlight = new StyleBoxFlat(Color.FromHex("#E0E0E0"));

    public const int IconColumn = 28;

    // BYOND's menu is a Windows menu: Segoe UI 9 pt, about 12 px. NotoSans is the font we ship.
    private static Font? _menuFont;
    private static Font MenuFont => _menuFont ??=
        new VectorFont(IoCManager.Resolve<Robust.Client.ResourceManagement.IResourceCache>()
            .GetResource<Robust.Client.ResourceManagement.FontResource>("/Fonts/NotoSans-Regular.ttf"), 9);

    /// <summary>The small filled triangle at the right of an entry that opens a submenu (no font glyph needed)</summary>
    private sealed class SubmenuArrow : Control {
        protected override void Draw(DrawingHandleScreen handle) {
            var s = PixelSize;
            var h = Math.Min(s.Y, 8);
            var top = (s.Y - h) / 2f;
            var x = s.X - h / 2f - 1;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, new[] {
                new Vector2(x, top), new Vector2(x + h / 2f, top + h / 2f), new Vector2(x, top + h)
            }, Color.FromHex("#333333"));
        }
    }

    public event Action? OnPressed;
    public event Action? OnHovered;

    public readonly string Text;

    public MenuRow(string text, Texture? icon, Color iconColor, bool submenu, int height) {
        Text = text;
        MouseFilter = MouseFilterMode.Stop;
        PanelOverride = Normal;
        SetHeight = height;

        var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        var iconBox = new Control { SetWidth = IconColumn, VerticalAlignment = VAlignment.Center };
        _icon = new TextureRect {
            Texture = icon, Modulate = iconColor, Stretch = TextureRect.StretchMode.KeepAspectCentered,
            SetSize = new Vector2(16, 16), HorizontalAlignment = HAlignment.Center, VerticalAlignment = VAlignment.Center
        };
        iconBox.AddChild(_icon);

        row.AddChild(iconBox);
        row.AddChild(new Label {
            Text = text, FontColorOverride = Color.Black, FontOverride = MenuFont, VerticalAlignment = VAlignment.Center,
            HorizontalExpand = true, Margin = new Thickness(2, 0, 24, 0)
        });
        if (submenu)
            row.AddChild(new SubmenuArrow { SetSize = new Vector2(12, 12), VerticalAlignment = VAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

        AddChild(row);
    }

    protected override void MouseEntered() {
        base.MouseEntered();
        PanelOverride = Highlight;
        OnHovered?.Invoke();
    }

    protected override void MouseExited() {
        base.MouseExited();
        PanelOverride = Normal;
    }

    private readonly TextureRect _icon;

    public void SetIcon(Texture? icon) {
        _icon.Texture = icon;
        _icon.Modulate = Color.White; // A snapshot already has the atom's colour
    }

    public void SetHighlight(bool on) {
        PanelOverride = on ? Highlight : Normal;
    }

    /// <summary>As a click: for keys in the menu</summary>
    public void Press() => OnPressed?.Invoke();

    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        args.Handle();
        OnPressed?.Invoke();
    }
}
