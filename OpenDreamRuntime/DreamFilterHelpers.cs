using System.Reflection;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime;

/// <summary>
/// Converts DM filter vars (DreamValues) directly onto <see cref="DreamFilter"/> classes.
/// </summary>
public static class DreamFilterHelpers {
    private static readonly Dictionary<Type, Dictionary<string, (FieldInfo Field, bool Required, int Bit)>> FieldsByType = BuildFieldsByType();

    /// <summary>
    /// The value BYOND reads for a var that was not given, where it is not the default of the field.
    /// The field defaults are the values used to draw.
    /// </summary>
    private static readonly Dictionary<(string Type, string Var), object> ReadDefaults = new() {
        [("angular_blur", "size")] = 0.01f,
        [("bloom", "threshold")] = "#00000000",
        [("bloom", "size")] = 0f,
        [("bloom", "offset")] = 0f,
        [("bloom", "alpha")] = 0f,
        [("displace", "size")] = 0f,
        [("drop_shadow", "size")] = 0f,
        [("rays", "factor")] = 0.5f
    };

    private static Dictionary<Type, Dictionary<string, (FieldInfo Field, bool Required, int Bit)>> BuildFieldsByType() {
        var cache = new Dictionary<Type, Dictionary<string, (FieldInfo Field, bool Required, int Bit)>>();
        foreach (var type in DreamFilter.AllTypes) {
            cache[type] = BuildFields(type);
        }

        return cache;
    }

    private static Dictionary<string, (FieldInfo Field, bool Required, int Bit)> BuildFields(Type type) {
        var fields = new Dictionary<string, (FieldInfo, bool, int)>();
        for (Type? t = type; t != null && t != typeof(object); t = t.BaseType) {
            foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                var dataField = field.GetCustomAttribute<DataFieldAttribute>();
                if (dataField?.Tag == null || dataField.Tag.StartsWith("__"))
                    continue;

                fields[dataField.Tag] = (field, dataField.Required, 1 << fields.Count);
            }
        }

        return fields;
    }

    private static Dictionary<string, (FieldInfo Field, bool Required, int Bit)> GetFields(Type filterType) => FieldsByType[filterType];

    private static Exception NotFound(string varName) => new($"filter argument {varName} not found\n");

    /// <summary>
    /// Creates a new filter of the given type, applying defaults from field initializers,
    /// setting the provided vars, and enforcing required fields.
    /// </summary>
    public static DreamFilter Create(Type filterType, IEnumerable<(string Name, DreamValue Value)> vars) {
        var filter = (DreamFilter)Activator.CreateInstance(filterType)!;
        var provided = new HashSet<string>();

        foreach (var (name, value) in vars) {
            if (name == "name") {
                filter.FilterName = value.TryGetValueAsString(out var filterName) ? filterName : null;
                continue;
            }

            if (!SetField(filter, name, value))
                throw NotFound(name);
            provided.Add(name);
        }

        foreach (var (name, field) in GetFields(filterType)) {
            if (field.Required && !provided.Contains(name))
                throw new Exception($"Filter type \"{filter.FilterType}\" requires a value for \"{name}\"");
        }

        return filter;
    }

    /// <summary>
    /// Returns a copy of the filter with the given var changed, or null if the value didn't change.
    /// Copy-on-write, so appearances sharing this filter instance are not affected.
    /// </summary>
    public static DreamFilter? SetVar(DreamFilter filter, string varName, DreamValue value) {
        var newFilter = filter with { };
        if (varName == "name") {
            newFilter.FilterName = value.TryGetValueAsString(out var filterName) ? filterName : null;
        } else if (varName == "type" || !SetField(newFilter, varName, value)) {
            throw NotFound(varName);
        }

        return newFilter == filter ? null : newFilter;
    }

    /// <summary>The filter's type, its name if it has one, and the vars that were set</summary>
    public static IEnumerable<string> GivenVars(DreamFilter filter) {
        yield return "type";
        if (filter.FilterName != null)
            yield return "name";
        foreach (var (name, field) in GetFields(filter.GetType())) {
            if ((filter.SetVars & field.Bit) != 0)
                yield return name;
        }
    }

    /// <summary>The value of a filter var as BYOND gives it</summary>
    public static DreamValue GetVar(DreamFilter filter, string varName, DreamObjectTree objectTree) {
        switch (varName) {
            case "type":
                return new(filter.FilterType);
            case "name":
                return filter.FilterName != null ? new(filter.FilterName) : DreamValue.Null;
        }

        if (!GetFields(filter.GetType()).TryGetValue(varName, out var fieldInfo)) {
            if (varName == "alpha" && TryGetColorAlpha(filter, out var alpha))
                return new(alpha);

            throw NotFound(varName);
        }

        object value = fieldInfo.Field.GetValue(filter)!;
        if ((filter.SetVars & fieldInfo.Bit) == 0 && ReadDefaults.TryGetValue((filter.FilterType, varName), out var readDefault))
            value = readDefault;

        switch (value) {
            case float f:
                return new(f);
            case short s:
                return new(s);
            case int id when varName == "icon":
                return id != 0 && IoCManager.Resolve<DreamResourceManager>().TryLoadResource(id, out var resource) ? new(resource) : DreamValue.Null;
            case int i:
                return new(i);
            case string str:
                return new(str);
            case Color color when IsMatrixColor(filter, varName):
                return MatrixToList(new ColorMatrix(color), objectTree);
            case Color color:
                var hex = $"#{color.RByte:x2}{color.GByte:x2}{color.BByte:x2}";
                return new(color.AByte == 255 ? hex : hex + $"{color.AByte:x2}");
            case ColorMatrix matrix:
                return MatrixToList(matrix, objectTree);
            case Matrix3x2 m:
                return new(DreamObjectMatrix.MakeMatrix(objectTree, m.M11, m.M21, m.M31, m.M12, m.M22, m.M32));
        }

        return DreamValue.Null;
    }

    private static DreamValue MatrixToList(ColorMatrix matrix, DreamObjectTree objectTree) {
        // CreateList(n) only reserves room: the list is empty
        var list = objectTree.CreateList(20);
        foreach (var value in matrix.GetValues())
            list.AddValue(new(value));

        return new(list);
    }

    /// <summary>Colors that BYOND reads as a color matrix. A matrix value is kept as its diagonal.</summary>
    private static bool IsMatrixColor(DreamFilter filter, string varName) =>
        varName == "color" && filter is DreamFilterRays or DreamFilterLayer;

    // In BYOND, alpha of these types is the alpha of their color (/tg/ makes an outline with alpha = 0):
    // a byte of the color for outline and drop_shadow, the color matrix's alpha factor for color, layer and rays.
    private static bool TryGetColorAlpha(DreamFilter filter, out float alpha) {
        switch (filter) {
            case DreamFilterOutline outline:
                alpha = outline.Color.AByte;
                return true;
            case DreamFilterDropShadow dropShadow:
                alpha = dropShadow.Color.AByte;
                return true;
            case DreamFilterRays rays:
                alpha = rays.Color.A;
                return true;
            case DreamFilterLayer layer:
                alpha = layer.Color.A;
                return true;
            case DreamFilterColor color:
                alpha = color.Color.c44;
                return true;
            default:
                alpha = 0;
                return false;
        }
    }

    private static bool TrySetColorAlpha(DreamFilter filter, DreamValue value) {
        value.TryGetValueAsFloat(out var alpha);
        // A byte alpha is whole and from 0 to 255 (0.5 is 0, 300 is 255)
        var byteAlpha = (byte)Math.Clamp(MathF.Truncate(alpha), 0f, 255f);
        switch (filter) {
            case DreamFilterOutline outline:
                outline.Color = outline.Color.WithAlpha(byteAlpha);
                return true;
            case DreamFilterDropShadow dropShadow:
                dropShadow.Color = dropShadow.Color.WithAlpha(byteAlpha);
                return true;
            case DreamFilterRays rays:
                rays.Color = rays.Color.WithAlpha(alpha);
                return true;
            case DreamFilterLayer layer:
                layer.Color = layer.Color.WithAlpha(alpha);
                return true;
            case DreamFilterColor color:
                var matrix = color.Color;
                matrix.c44 = alpha;
                color.Color = matrix;
                return true;
            default:
                return false;
        }
    }

    private static bool SetField(DreamFilter filter, string varName, DreamValue value) {
        var fields = GetFields(filter.GetType());
        if (!fields.TryGetValue(varName, out var fieldInfo))
            return varName == "alpha" && TrySetColorAlpha(filter, value);

        fieldInfo.Field.SetValue(filter, Convert(filter, value, fieldInfo.Field.FieldType, varName));
        filter.SetVars |= fieldInfo.Bit;
        return true;
    }

    private static object Convert(DreamFilter filter, DreamValue value, Type fieldType, string varName) {
        if (fieldType == typeof(float)) {
            // Not a number is 0. Flags are whole and not negative, a color space is not negative.
            value.TryGetValueAsFloat(out var floatValue);
            if (varName == "flags")
                return MathF.Max(0f, MathF.Truncate(floatValue));
            if (varName == "space")
                return MathF.Max(0f, floatValue);

            return floatValue;
        }

        if (fieldType == typeof(int)) {
            if (varName == "icon") {
                // Only an icon or a resource. A file name or a number gives no icon.
                if (value.Type is DreamValue.DreamValueType.String or DreamValue.DreamValueType.Float || value.IsNull)
                    return 0;

                var resourceManager = IoCManager.Resolve<DreamResourceManager>();
                return resourceManager.TryLoadIcon(value, out var icon) ? icon.Id : 0;
            }

            value.TryGetValueAsInteger(out var intValue);
            return intValue;
        }

        if (fieldType == typeof(short)) {
            value.TryGetValueAsFloat(out var floatValue);
            return (short)(varName == "flags" ? MathF.Max(0f, MathF.Truncate(floatValue)) : floatValue);
        }

        if (fieldType == typeof(string)) {
            if (varName == "type")
                return value.MustGetValueAsString();

            return value.TryGetValueAsString(out var stringValue) ? stringValue : "";
        }

        if (fieldType == typeof(Color)) {
            if (value.TryGetValueAsString(out var colorString) && ColorHelpers.TryParseColor(colorString, out var color))
                return color;

            if (IsMatrixColor(filter, varName)) {
                if (value.IsNull)
                    return Color.White;
                if (value.TryGetValueAsDreamList(out var colorList) && DreamProcNativeHelpers.TryParseColorMatrix(colorList, out ColorMatrix colorMatrix))
                    return new Color(colorMatrix.c11, colorMatrix.c22, colorMatrix.c33, colorMatrix.c44);
            }

            throw new Exception("bad color");
        }

        if (fieldType == typeof(ColorMatrix)) {
            if (value.IsNull)
                return ColorMatrix.Identity;

            if (value.TryGetValueAsString(out var maybeColorString)) {
                if (ColorHelpers.TryParseColor(maybeColorString, out Color basicColor))
                    return new ColorMatrix(basicColor);
            } else if (value.TryGetValueAsDreamList(out var matrixList)) {
                if (DreamProcNativeHelpers.TryParseColorMatrix(matrixList, out ColorMatrix matrix))
                    return matrix;
            }

            throw new Exception("bad color");
        }

        if (fieldType == typeof(Matrix3x2)) {
            if (value.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrixObject)) {
                return new Matrix3x2(
                    matrixObject.A, matrixObject.D,
                    matrixObject.B, matrixObject.E,
                    matrixObject.C, matrixObject.F);
            }

            // A list of 6 numbers is a matrix too. Other values give no transform.
            if (value.TryGetValueAsDreamList(out var transformList) && transformList.GetLength() == 6) {
                var v = new float[6];
                for (int i = 0; i < 6; i++)
                    transformList.GetValue(new(i + 1)).TryGetValueAsFloat(out v[i]);

                return new Matrix3x2(v[0], v[3], v[1], v[4], v[2], v[5]);
            }

            return Matrix3x2.Identity;
        }

        throw new Exception($"Unsupported filter field type {fieldType}");
    }
}
