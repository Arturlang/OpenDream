using System.Diagnostics.CodeAnalysis;
using System.Linq;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace OpenDreamClient.Interface.Controls;

internal sealed class ControlTab(ControlDescriptor controlDescriptor, ControlWindow window)
    : InterfaceControl(controlDescriptor, window) {
    private ControlDescriptorTab TabDescriptor => (ControlDescriptorTab)ElementDescriptor;

    private TabContainer _tab = default!;
    private readonly List<ControlWindow> _tabs = new();

    protected override Control CreateUIElement() {
        _tab = new TabContainer();

        return _tab;
    }

    protected override void UpdateElementDescriptor() {
        base.UpdateElementDescriptor();

        _tabs.Clear();
        _tab.RemoveAllChildren();

        var tabIds = TabDescriptor.Tabs.Value.Split(',',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        foreach (var tabId in tabIds) {
            if (!InterfaceManager.Windows.TryGetValue(tabId, out var pane))
                continue;

            TabContainer.SetTabTitle(pane.UIElement, pane.Title);
            pane.HostWindow = Window;
            _tab.AddChild(pane.UIElement);
            _tabs.Add(pane);
            if (TabDescriptor.CurrentTab.Value == pane.Title)
                _tab.CurrentTab = pane.UIElement.GetPositionInParent();
        }
    }

    public override bool TryGetProperty(string property, [NotNullWhen(true)] out IDMFProperty? value) {
        switch (property) {
            case "current-tab":
                // No tabs, or a tab that is gone, is no current tab
                var currentTab = _tab.CurrentTab >= 0 && _tab.CurrentTab < _tab.ChildCount ? _tab.GetChild(_tab.CurrentTab) : null;
                value = _tabs.FirstOrDefault(tab => tab.UIElement == currentTab)?.Id ?? new DMFPropertyString(string.Empty);
                return true;
            default:
                return base.TryGetProperty(property, out value);
        }
    }
}
