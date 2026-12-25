using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Serialization.Manager;

namespace OpenDreamClient.Interface;

public sealed class InterfaceMenu : InterfaceElement {
    public readonly Dictionary<string, MenuElement> MenuElementsById = new();
    public readonly Dictionary<string, MenuElement> MenuElementsByName = new();
    public readonly MenuBar MenuBar;

    /// <summary>Top-level elements in the order they were added</summary>
    private readonly List<MenuElement> _topLevel = new();
    private readonly bool _pauseMenuCreation;

    public InterfaceMenu(MenuDescriptor descriptor) : base(descriptor) {
        MenuBar = new MenuBar {
            Margin = new(4, 0)
        };

        _pauseMenuCreation = true;
        foreach (MenuElementDescriptor menuElement in descriptor.Elements) {
            AddChild(menuElement);
        }

        _pauseMenuCreation = false;
        CreateMenu();
    }

    public void SetGroupChecked(string group, string id) {
        foreach (MenuElement menuElement in MenuElementsById.Values) {
            if (menuElement.ElementDescriptor is not MenuElementDescriptor menuElementDescriptor)
                continue;

            if (menuElementDescriptor.Group.AsRaw() == group) {
                menuElementDescriptor.IsChecked = new DMFPropertyBool(menuElementDescriptor.Id.AsRaw() == id);
            }
        }
    }

    public override void AddChild(ElementDescriptor descriptor) {
        if (descriptor is not MenuElementDescriptor elementDescriptor)
            throw new ArgumentException($"Attempted to add a {descriptor} to a menu", nameof(descriptor));

        MenuElement element;
        if (string.IsNullOrEmpty(elementDescriptor.Category.Value)) {
            element = new(elementDescriptor, this);
            _topLevel.Add(element);
        } else {
            if (!MenuElementsById.TryGetValue(elementDescriptor.Category.Value, out var parentMenu) &&
                !MenuElementsByName.TryGetValue(elementDescriptor.Category.Value, out parentMenu)) {
                //if category is set but the parent element doesn't exist, create it
                var parentMenuDescriptor = new MenuElementDescriptor {
                    Id = elementDescriptor.Category,
                    Name = elementDescriptor.Category
                };

                parentMenu = new(parentMenuDescriptor, this);
                MenuElementsById.Add(parentMenu.Id.AsRaw(), parentMenu);
                _topLevel.Add(parentMenu);
            }

            //now add this as a child
            element = new MenuElement(elementDescriptor, this);
            element.Parent = parentMenu;
            parentMenu.Children.Add(element);
        }

        MenuElementsById.Add(element.Id.AsRaw(), element);
        MenuElementsByName[element.MenuElementDescriptor.Name.AsRaw()] = element;
        CreateMenu(); // Update the menu to include the new child
        if (!_pauseMenuCreation)
            (InterfaceManager as DreamInterfaceManager)?.OpenDreamMenu?.ElementAdded(element);
    }

    /// <summary>Removes the element and its children (winset parent=none)</summary>
    public void RemoveElement(MenuElement element) {
        if (element.Parent != null)
            element.Parent.Children.Remove(element);
        else
            _topLevel.Remove(element);

        void Forget(MenuElement e) {
            MenuElementsById.Remove(e.Id.AsRaw());
            if (MenuElementsByName.TryGetValue(e.MenuElementDescriptor.Name.AsRaw(), out var named) && named == e)
                MenuElementsByName.Remove(e.MenuElementDescriptor.Name.AsRaw());
            foreach (var child in e.Children)
                Forget(child);
        }

        Forget(element);
        CreateMenu();
    }

    /// <summary>The elements that are shown, in menu order: one with index N (1 or more) goes to place N among them</summary>
    internal static List<MenuElement> Ordered(List<MenuElement> elements) {
        var result = new List<MenuElement>(elements.Count);
        var placed = new List<MenuElement>();
        foreach (var e in elements) {
            if (!e.IsShown)
                continue;

            if (e.MenuElementDescriptor.Index.Value >= 1)
                placed.Add(e);
            else
                result.Add(e);
        }

        placed.Sort((a, b) => a.MenuElementDescriptor.Index.Value.CompareTo(b.MenuElementDescriptor.Index.Value));
        foreach (var e in placed)
            result.Insert(Math.Clamp((int)e.MenuElementDescriptor.Index.Value - 1, 0, result.Count), e);
        return result;
    }

    public void CreateMenu() {
        if (_pauseMenuCreation)
            return;

        (InterfaceManager as DreamInterfaceManager)?.OpenDreamMenu?.MarkDirty();
        MenuBar.Menus.Clear();

        foreach (MenuElement menuElement in Ordered(_topLevel)) {
            MenuBar.Menu menu = new() {
                Title = menuElement.MenuElementDescriptor.Name.AsRaw()
            };

            // TODO: Character after '&' becomes a selection shortcut
            menu.Title = menu.Title.Replace("&", string.Empty);

            MenuBar.Menus.Add(menu);
            //visit each node in the tree, populating the menu from that
            foreach (MenuElement child in Ordered(menuElement.Children))
                menu.Entries.Add(child.CreateMenuEntry());
        }
    }

    public sealed class MenuElement(MenuElementDescriptor data, InterfaceMenu menu) : InterfaceElement(data) {
        public readonly List<MenuElement> Children = new();
        public MenuElement? Parent;
        public InterfaceMenu Menu => menu;

        /// <summary>False hides it: the option it's for does nothing in this game</summary>
        public bool Available = true;

        /// <summary>Greyed out by the client, whatever is-disabled says</summary>
        public bool Locked;

        /// <summary>A submenu goes when everything in it is hidden</summary>
        public bool IsShown {
            get {
                if (!Available)
                    return false;
                if (Children.Count == 0)
                    return Id.AsRaw() != OpenDreamMenu.GameId;

                foreach (var child in Children) {
                    if (child.IsShown)
                        return true;
                }

                return false;
            }
        }

        public MenuElementDescriptor MenuElementDescriptor => (MenuElementDescriptor) ElementDescriptor;
        public DMFPropertyString Category => MenuElementDescriptor.Category;
        public DMFPropertyString Command => MenuElementDescriptor.Command;

        public MenuBar.MenuEntry CreateMenuEntry() {
            string text = MenuElementDescriptor.Name.AsRaw();
            text = text.Replace("&", string.Empty); // TODO: Character after '&' becomes a selection shortcut

            if(Children.Count > 0) {
                MenuBar.SubMenu subMenu = new() {
                    Text = text
                };

                foreach(MenuElement child in Ordered(Children))
                    subMenu.Entries.Add(child.CreateMenuEntry());

                return subMenu;
            }

            if (string.IsNullOrEmpty(text))
                return new MenuBar.MenuSeparator();

            if(MenuElementDescriptor.CanCheck.Value)
                if(MenuElementDescriptor.IsChecked.Value)
                    text += " ☑";

            MenuBar.MenuButton menuButton = new() {
                Text = text,
                Disabled = MenuElementDescriptor.IsDisabled.Value || Locked
            };

            menuButton.OnPressed += Press;
            return menuButton;
        }

        /// <summary>The user picks this entry</summary>
        public void Press() {
            if (MenuElementDescriptor.IsDisabled.Value || Locked)
                return;

            if(MenuElementDescriptor.CanCheck.Value)
                if(!string.IsNullOrEmpty(MenuElementDescriptor.Group.Value))
                    menu.SetGroupChecked(MenuElementDescriptor.Group.Value, MenuElementDescriptor.Id.AsRaw());
                else
                    MenuElementDescriptor.IsChecked = new DMFPropertyBool(!MenuElementDescriptor.IsChecked.Value);
            menu.CreateMenu();
            if (!string.IsNullOrEmpty(MenuElementDescriptor.Command.Value))
                InterfaceManager.RunCommand(Command.AsRaw());
            else if ((InterfaceManager as DreamInterfaceManager)?.OpenDreamMenu.DefaultCommand(Id.AsRaw()) is { } command) // A skin's own copy of an OpenDream entry
                InterfaceManager.RunCommand(command);
        }

        protected override void UpdateElementDescriptor() {
            // winset of name, is-checked, is-disabled, index
            menu.MenuElementsByName[MenuElementDescriptor.Name.AsRaw()] = this;
            menu.CreateMenu();
            (InterfaceManager as DreamInterfaceManager)?.OpenDreamMenu.ElementChanged(this);
        }

        public override void AddChild(ElementDescriptor descriptor) {
            // Set the child's category to this element
            // TODO: The "parent" and "category" attributes seem to be treated differently in BYOND; not the same thing.
            descriptor = ((MenuElementDescriptor) descriptor).WithCategory(IoCManager.Resolve<ISerializationManager>(), MenuElementDescriptor.Id);

            // Pass this on to the parent menu
            menu.AddChild(descriptor);
        }
    }
}
