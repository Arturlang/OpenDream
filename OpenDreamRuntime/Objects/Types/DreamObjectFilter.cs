using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectFilter(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    /// <summary>The filter list this filter object was read from. A change to the filter changes the list too.</summary>
    public DreamFilterList? AttachedTo;

    public override bool ShouldCallNew => false;

    public DreamFilter Filter = null!;

    protected override bool TryGetVar(string varName, out DreamValue value) {
        value = DreamFilterHelpers.GetVar(Filter, varName, ObjectTree);
        return true;
    }

    // A filter that is not on an atom keeps its changes too
    protected override void SetVar(string varName, DreamValue value) {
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
