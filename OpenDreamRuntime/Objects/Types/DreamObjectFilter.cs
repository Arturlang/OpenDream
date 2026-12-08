using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectFilter(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    /// <summary>The filter list this filter object was read from. A change to the filter changes the list too.</summary>
    public DreamFilterList? AttachedTo;

    public override bool ShouldCallNew => false;

    public DreamFilter Filter = null!;

    /// <summary>A filter of a static appearance. BYOND ignores changes to it.</summary>
    public bool ReadOnly;

    // "[F]" is "", also with a name (BYOND 516, parity vars filterargs.make)
    public override string GetDisplayName(DMCompiler.Bytecode.StringFormatEncoder.FormatSuffix? suffix = null) => string.Empty;

    protected override bool TryGetVar(string varName, out DreamValue value) {
        value = DreamFilterHelpers.GetVar(Filter, varName, ObjectTree);
        return true;
    }

    // A filter that is not on an atom keeps its changes too
    protected override void SetVar(string varName, DreamValue value) {
        if (ReadOnly)
            return;

        var newFilter = DreamFilterHelpers.SetVar(Filter, varName, value);
        if (newFilter == null)
            return;

        int index = AttachedTo?.GetIndexOfFilter(Filter) ?? -1;
        Filter = newFilter;
        if (index >= 0)
            AttachedTo!.SetFilter(index + 1, newFilter);
    }

    public static DreamObjectFilter? TryCreateFilter(DreamObjectTree objectTree, IEnumerable<(string Name, DreamValue Value)> properties) {
        Type? filterType = null;
        var propertyList = new List<(string Name, DreamValue Value)>();

        foreach (var property in properties) {
            if (property.Value.IsNull)
                continue;

            if (property.Name == "type" && property.Value.TryGetValueAsString(out var filterTypeName)) {
                filterType = DreamFilter.GetType(filterTypeName);
            }

            propertyList.Add(property);
        }

        if (filterType == null)
            return null;

        var filter = DreamFilterHelpers.Create(filterType, propertyList);

        var filterObject = objectTree.CreateObject<DreamObjectFilter>(objectTree.Filter);
        filterObject.Filter = filter;
        return filterObject;
    }

    public static DreamObjectFilter? TryCreateFilter(DreamObjectTree objectTree, DreamList list) {
        static IEnumerable<(string, DreamValue)> EnumerateProperties(DreamList list) {
            foreach (var key in list.EnumerateValues()) {
                if (!key.TryGetValueAsString(out var keyStr))
                    continue;

                using var value = list.GetValue(key);
                if (value.IsNull)
                    continue;

                yield return (keyStr, value);
            }
        }

        return TryCreateFilter(objectTree, EnumerateProperties(list));
    }
}

/// <summary>
/// The filters of an appearance with no object (overlays[i], atom.appearance).
/// As in BYOND, each read makes a new list, and the list and its filters do not change.
/// </summary>
public sealed class DreamAppearanceFilterList : DreamList {
    public DreamAppearanceFilterList(DreamObjectTree objectTree, IEnumerable<DreamFilter> filters)
        : base(objectTree.List.ObjectDefinition, 0) {
        foreach (var filter in filters) {
            var filterObject = objectTree.CreateObject<DreamObjectFilter>(objectTree.Filter);
            filterObject.Filter = filter;
            filterObject.ReadOnly = true;
            base.AddValue(new(filterObject));
            filterObject.DecRef();
        }
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsString(out var name))
            return base.GetValue(key);

        foreach (var value in EnumerateValues()) {
            if (value.TryGetValueAsDreamObject<DreamObjectFilter>(out var filterObject) && filterObject.Filter.FilterName == name) {
                value.IncRef();
                return value;
            }
        }

        return DreamValue.Null;
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        if (varName == "type") // BYOND: a special list has no type
            throw new DMException("Cannot read .type");

        return base.TryGetVar(varName, out value);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) { }

    public override void AddValue(DreamValue value) { }

    public override void RemoveValue(DreamValue value) { }

    public override void Insert(int index, DreamValue value) { }

    public override void Cut(int start = 1, int end = 0) {
        throw new DMException("special list may not be cut");
    }
}
