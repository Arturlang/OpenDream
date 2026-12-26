using System.Diagnostics.CodeAnalysis;
using System.Linq;
using OpenDreamClient.Interface.Controls;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;

namespace OpenDreamClient.Interface;

[Virtual]
public partial class InterfaceElement {
    public DMFPropertyString Type => ElementDescriptor.Type;
    public DMFPropertyString Id => ElementDescriptor.Id;

    /// <summary>The type as winget() and winexists() give it: upper case, MENU for menu items, MACRO for macros</summary>
    public string TypeName => this switch {
        InterfaceMenu or InterfaceMenu.MenuElement => "MENU",
        InterfaceMacroSet or InterfaceMacro => "MACRO",
        // A control made in code, such as a browse() popup's browser, has no type in its descriptor
        InterfaceControl when string.IsNullOrEmpty(Type.Value) => GetType().Name.Replace("Control", "").ToUpperInvariant(),
        _ => (Type.Value ?? string.Empty).ToUpperInvariant()
    };

    public ElementDescriptor ElementDescriptor;

    [Dependency] protected IDreamInterfaceManager InterfaceManager = default!;
    [Dependency] private ISerializationManager _serializationManager = default!;

    protected InterfaceElement(ElementDescriptor elementDescriptor) {
        ElementDescriptor = elementDescriptor;
        IoCManager.InjectDependencies(this);
    }

    public void PopulateElementDescriptor(MappingDataNode node, ISerializationManager serializationManager) {
        if (GetType() == typeof(ControlChild)) {
            // CHILD's top/bottom attributes alias to left/right
            // Code is duplicated in WindowDescriptor.CreateChildDescriptor()
            // TODO: A bit hacky. Remove this (may be worth abandoning RT's serialization manager)
            if (node.TryGet("top", out var topValue))
                node["left"] = topValue;
            if (node.TryGet("bottom", out var bottomValue))
                node["right"] = bottomValue;
        }

        try {
            MappingDataNode original =
                (MappingDataNode)serializationManager.WriteValue(ElementDescriptor.GetType(), ElementDescriptor);
            foreach (var key in node.Keys) {
                original.Remove(key);
            }

            MappingDataNode newNode = original.Merge(node);

            var descriptor = serializationManager.Read(ElementDescriptor.GetType(), newNode);
            if(descriptor is null) throw new NullReferenceException(); // We're in a try/catch anyway, just play it safe
            // A window's controls aren't written, so keep the old ones
            if (ElementDescriptor is WindowDescriptor oldWindow && descriptor is WindowDescriptor newWindow)
                newWindow.ControlDescriptors.AddRange(oldWindow.ControlDescriptors);
            ElementDescriptor = (ElementDescriptor)descriptor;
            UpdateElementDescriptor();
        } catch (Exception e) {
            Logger.GetSawmill("opendream.interface").Error($"Error while populating values of \"{Id}\": {e}");
        }
    }

    /// <summary>
    /// Attempt to get a DMF property
    /// You only need to create an override for this if the property can't be straight read from the ElementDescriptor
    /// </summary>
    public virtual bool TryGetProperty(string property, [NotNullWhen(true)] out IDMFProperty? value) {
        if (property == "type") { // BYOND gives the type in upper case
            value = new DMFPropertyString(TypeName);
            return true;
        }

        MappingDataNode original =
                (MappingDataNode)_serializationManager.WriteValue(ElementDescriptor.GetType(), ElementDescriptor, alwaysWrite: true); //alwayswrite because we want to access all properties, even defaults
        if (original.TryGet(property, out var node) && _serializationManager.TryGetVariableType(ElementDescriptor.GetType(), property, out var propertyDef)) {
            object? propertyValue;
            try {
                propertyValue = _serializationManager.Read(propertyDef, node);
            } catch (Exception) { // A property without a value, such as on-size, reads as empty
                value = new DMFPropertyString(string.Empty);
                return true;
            }

            if (propertyValue is IDMFProperty dmfProperty) {
                value = dmfProperty;
                return true;
            }

            if (propertyValue is string stringProperty) {
                value = new DMFPropertyString(stringProperty);
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <summary>
    /// The properties winget(id, "*") gives, as BYOND lists them: no OpenDream-only or internal keys,
    /// and anchors, runtime and window geometry added.
    /// </summary>
    public IEnumerable<(string Name, IDMFProperty Value)> EnumerateProperties() {
        var noType = this is InterfaceMenu or InterfaceMenu.MenuElement or InterfaceMacroSet or InterfaceMacro;
        var names = new HashSet<string>();
        foreach (var (name, value) in EnumerateDescriptorProperties()) {
            if (name is "id" or "focus" || name.StartsWith("opendream-", StringComparison.Ordinal) ||
                (noType && name == "type") || name.Length == 0 || char.IsUpper(name[0]))
                continue;

            names.Add(name);
            yield return (name, value);
        }

        if (this is not InterfaceControl)
            yield break;

        IEnumerable<(string, IDMFProperty)> extras = [
            ("anchor1", new DMFPropertyString("none")),
            ("anchor2", new DMFPropertyString("none")),
            ("runtime", new DMFPropertyBool(false))
        ];
        if (this is ControlWindow) {
            extras = extras.Concat([
                ("inner-pos", new DMFPropertyPos(0, 0)), ("outer-pos", new DMFPropertyPos(0, 0)), ("screen-pos", new DMFPropertyPos(0, 0)),
                ("inner-size", new DMFPropertySize(0, 0)), ("outer-size", new DMFPropertySize(0, 0)), ("screen-size", new DMFPropertySize(0, 0)),
                ("is-fullscreen", new DMFPropertyBool(false))
            ]);
        }

        // A live value where the element has one, else the default
        foreach (var (name, fallback) in extras) {
            if (names.Contains(name))
                continue;

            IDMFProperty? value = null;
            try {
                if (!TryGetProperty(name, out value))
                    value = null;
            } catch (Exception) {
                value = null;
            }

            yield return (name, value ?? fallback);
        }
    }

    protected virtual IEnumerable<(string Name, IDMFProperty Value)> EnumerateDescriptorProperties() {
        MappingDataNode original =
            (MappingDataNode)_serializationManager.WriteValue(ElementDescriptor.GetType(), ElementDescriptor, alwaysWrite: true);

        foreach (var property in original.Keys) {
            // Prefer whatever the element reports live. The descriptor only holds the values
            // declared in the DMF, so geometry like size/pos would otherwise come back as it
            // was written rather than as it was laid out - and TGUI reads its size from a
            // wildcard winget, so a stale value there mislays the whole interface.
            //
            // TryGetProperty reads through the serialization manager, which throws on a null
            // node for a non-nullable type. That must not escape: one bad property would
            // abort the whole enumeration, and a wildcard winget along with it.
            IDMFProperty? liveValue = null;
            try {
                if (!TryGetProperty(property, out liveValue))
                    liveValue = null;
            } catch (Exception) {
                liveValue = null;
            }

            if (liveValue != null) {
                yield return (property, liveValue);
                continue;
            }

            if (!original.TryGet(property, out var node) ||
                !_serializationManager.TryGetVariableType(ElementDescriptor.GetType(), property, out var propertyDef)) {
                continue;
            }

            object? propertyValue;
            try {
                propertyValue = _serializationManager.Read(propertyDef, node);
            } catch (Exception) {
                continue;
            }

            if (propertyValue is IDMFProperty dmfProperty) {
                yield return (property, dmfProperty);
            } else if (propertyValue is string stringProperty) {
                yield return (property, new DMFPropertyString(stringProperty));
            }
        }
    }

    // TODO: Replace PopulateElementDescriptor with this
    public virtual void SetProperty(string property, string value, bool manualWinset = false) {
        if (property == "font-style") // BYOND keeps only the style words it knows, in lower case
            value = string.Join(' ', value.ToLowerInvariant().Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Where(style => style is "bold" or "italic" or "underline" or "strike").Distinct());

        MappingDataNode node = new() {
            {property, value}
        };

        PopulateElementDescriptor(node, _serializationManager);
    }

    protected virtual void UpdateElementDescriptor() {
    }

    public virtual void AddChild(ElementDescriptor descriptor) {
        throw new InvalidOperationException($"{this} cannot add a child");
    }

    public virtual void Shutdown() {
    }
}
