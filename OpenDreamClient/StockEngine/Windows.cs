using Robust.Client;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace OpenDreamClient.StockEngine;

/// <summary>Windows, menus, clipboard and frame cap of our engine fork</summary>
public static class StockWindows {
    extension(IClydeWindow window) {
        /// <summary>No OS window position: winget pos is 0,0 and winset pos does nothing</summary>
        public Vector2i Position {
            get => default;
            set { }
        }

        /// <summary>No title-bar menu: OpenDreamMenu falls back to its in-window menu bar</summary>
        public bool SetSystemMenuItems(IReadOnlyList<SystemMenuEntry> entries) => false;

        public bool TextInputActive => false;

        /// <summary>Not supported, a window keeps the title bar it was created with</summary>
        public void SetStyles(OSWindowStyles styles) { }
    }

    extension(OSWindowStyles) {
        /// <summary>can-minimize=false isn't supported</summary>
        public static OSWindowStyles NoMinimize => OSWindowStyles.None;
    }

    extension(OSWindow window) {
        /// <summary>A prompt always takes the focus when it opens</summary>
        public bool ActivateOnShow {
            get => true;
            set { }
        }

        /// <summary>No window inside a control: the prompt opens as its own OS window</summary>
        public Control? EmbedParent {
            get => null;
            set { }
        }

        public void Activate() { }
    }

    extension(MenuBar menu) {
        public bool IsMenuOpen => false;
        public void OpenMenu(int index) { }
        public void CloseMenu() { }
    }

    extension(IClipboardManager clipboard) {
        /// <summary>No files on the clipboard: the bug reporter says so</summary>
        public bool SetFiles(string[] paths, byte[]? png) => false;
    }

    extension(IGameController controller) {
        /// <summary>No content frame cap: the engine's vsync and display.maxfps pace frames</summary>
        public int ContentMaxFps {
            get => 0;
            set { }
        }
    }
}

/// <summary>An entry of the fork's title-bar menu (never shown here)</summary>
public sealed class SystemMenuEntry {
    public string Text = string.Empty;
    public bool Checked;
    public bool Disabled;
    public Action? OnSelected;
    public List<SystemMenuEntry>? Children;
}
