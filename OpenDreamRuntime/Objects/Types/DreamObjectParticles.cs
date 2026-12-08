using System.Linq;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectParticles : DreamObject {
    private DreamParticlesComponent.ParticleData _particlesData;
    private List<MutableAppearance> _icons = new();
    private List<string> _iconStates = new();
    private Dictionary<DreamObjectMovable, DreamParticlesComponent> _owners;
    private static int _nextSourceId;

    public DreamObjectParticles(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        _owners = [];
        // Atoms that share this datum get the same id: the client can pool their simulations
        _particlesData = new() { SourceId = System.Threading.Interlocked.Increment(ref _nextSourceId) };

        //populate component with settings from type
        // The values are the vars' defaults already: writing them to the object too gave each new /particles its
        // own copy of every var page (TGMC makes one for each bullet impact).
        _applyingDefaults = true;
        foreach (KeyValuePair<string,DreamValue> kv in ObjectDefinition.Variables) {
            if (kv.Key is not ("parent_type" or "type" or "vars"))
                SetVar(kv.Key, kv.Value);
        }

        _applyingDefaults = false;
    }

    private bool _applyingDefaults;

    protected override void HandleDeletion() {
        foreach(var owner in _owners.Keys) {
            if(owner.Particles != this)
                // This should never happen, but leaving things in an invalid state would be even worse
                RemoveOwner(owner);
            else
                owner.Particles = null; // calls RemoveOwner
        }

        _icons = null!;
        _iconStates = null!;
        _particlesData = null!;
        _owners = null!;

        base.HandleDeletion();
    }

    public void AddOwner(DreamObjectMovable movable) {
        if(Deleting || Deleted)
            throw new InvalidOperationException($"{movable} tried to add new owner to deleted particles");
        if(movable.Deleting || movable.Deleted)
            throw new InvalidOperationException($"deleted movable tried to own particles {this}");
        if(_owners.ContainsKey(movable))
            throw new ArgumentException($"{movable} tried to own {this} while already owning");

        DreamParticlesComponent component = new() { Data = _particlesData };
        EntityManager.AddComponent(movable.Entity, component);
        _owners.Add(movable, component);
    }

    public void RemoveOwner(DreamObjectMovable movable) {
        if(!_owners.TryGetValue(movable, out var component)) {
            throw new ArgumentException($"{movable} tried to remove {this} but doesn't own it");
        }

        EntityManager.RemoveComponent(movable.Entity, component);
        component.Data = null!;
        _owners.Remove(movable);
    }

    private void MarkDirty() {
        foreach(var (movable, component) in _owners) {
            EntityManager.Dirty(movable.Entity, component);
        }
    }

    /// <param name="noZ">z for a vector of 2</param>
    private bool TryConvertVector(DreamValue value, out Vector3 newVec, float noZ = 0) {
        // A list of 2 is x and y (/tg/ smoke: gravity = list(0, 0.95)). It was dropped: no gravity, the smoke did not rise
        if (DreamObjectVector.TryGetComponents(value, out var x, out var y, out var z, out var is3D)) {
            newVec = new Vector3(x, y, is3D ? z : noZ);
            return true;
        }

        if (value.TryGetValueAsIDreamList(out var vectorList) && vectorList.GetLength() >= 3) {
            using var boundXValue = vectorList.GetValue(new(1));
            using var boundYValue = vectorList.GetValue(new(2));
            using var boundZValue = vectorList.GetValue(new(3));
            var boundX = boundXValue.UnsafeGetValueAsFloat();
            var boundY = boundYValue.UnsafeGetValueAsFloat();
            var boundZ = boundZValue.UnsafeGetValueAsFloat();

            newVec = new Vector3(boundX, boundY, boundZ);
            return true;
        } else if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vectorVector /*lol*/)) {
            newVec = vectorVector.AsVector3;
            return true;
        }

        newVec = default;
        return false;
    }

    /// <summary>
    /// A gradient list as gradient() reads it: a number before a colour is its place; places not given are spread
    /// evenly (the first 0, the last 1 or the highest place); "loop" repeats it. TGMC's King Off-Guard has
    /// list(1, "#f00", 2, "#ff0", "loop"): the numbers were taken as missing colours (transparent).
    /// </summary>
    private void ParseGradient(DreamList list) {
        var positions = new List<float?>();
        var colors = new List<Color>();
        var loop = false;
        float? pending = null;
        foreach (var item in list.EnumerateValues()) {
            if (item.TryGetValueAsFloat(out var position)) {
                if (pending != null) {
                    positions.Add(pending);
                    colors.Add(new Color(0, 0, 0, 0));
                }

                pending = position;
                continue;
            }

            if (!item.TryGetValueAsString(out var text))
                continue;
            if (text == "loop") {
                loop = true;
                continue;
            }

            if (text == "space" && list.ContainsKey(item))
                continue;

            positions.Add(pending);
            colors.Add(ColorHelpers.TryParseColor(text, out var c, defaultAlpha: string.Empty) ? c : new Color(0, 0, 0, 0));
            pending = null;
        }

        if (pending != null) {
            positions.Add(pending);
            colors.Add(new Color(0, 0, 0, 0));
        }

        if (positions.Count > 0) {
            positions[0] ??= 0;
            positions[^1] ??= Math.Max(1, positions.Max() ?? 1);
            for (int i = 1; i < positions.Count; i++) {
                if (positions[i] != null)
                    continue;

                int known = i + 1;
                while (positions[known] == null)
                    known++;

                float start = positions[i - 1]!.Value, end = positions[known]!.Value;
                for (int j = i; j < known; j++)
                    positions[j] = start + (end - start) * (j - i + 1) / (known - i + 1);
            }
        }

        var order = Enumerable.Range(0, positions.Count).OrderBy(i => positions[i]!.Value).ToArray();
        _particlesData.GradientPositions = order.Select(i => positions[i]!.Value).ToArray();
        _particlesData.Gradient = order.Select(i => colors[i]).ToArray();
        _particlesData.GradientLoop = loop;
    }

    protected override void SetVar(string varName, DreamValue value) {
        //good news, these only update on assignment, so we don't need to track the generator, list, or matrix objects
        switch (varName) {
            case "width": //num
                _particlesData.Width = (int)value.UnsafeGetValueAsFloat();
                break;
            case "height": //num
                _particlesData.Height = (int)value.UnsafeGetValueAsFloat();
                break;
            case "count": //num
                if (!value.TryGetValueAsInteger(out var count))
                    break;

                _particlesData.Count = count;
                break;
            case "spawning": //num
                _particlesData.Spawning = value.UnsafeGetValueAsFloat();
                break;
            case "bound1": //list or vector
                if(TryConvertVector(value, out var bound1Vec, float.MinValue))
                    _particlesData.Bound1 = bound1Vec;

                break;
            case "bound2": //list or vector
                if(TryConvertVector(value, out var bound2Vec, float.MaxValue))
                    _particlesData.Bound2 = bound2Vec;

                break;
            case "gravity": //list or vector
                if(TryConvertVector(value, out var gravityVec))
                    _particlesData.Gravity = gravityVec;

                break;
            case "gradient": //color gradient list
                if (value.TryGetValueAsDreamList(out var colorList))
                    ParseGradient(colorList);
                else {
                    _particlesData.Gradient = [];
                    _particlesData.GradientPositions = [];
                    _particlesData.GradientLoop = false;
                }

                break;
            case "color": //color, or a gradient index (num or generator)
                _particlesData.Color = value.TryGetValueAsString(out var particleColor) &&
                                       ColorHelpers.TryParseColor(particleColor, out var parsedColor, defaultAlpha: string.Empty)
                    ? parsedColor
                    : null;
                _particlesData.ColorIndex = value.TryGetValueAsFloat(out var colorIndex) ? new GeneratorNum(colorIndex)
                    : value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var colorGenerator) && colorGenerator.Generator is IGeneratorNum colorNum ? colorNum
                    : null;
                break;
            case "color_change": //num or generator
                _particlesData.ColorChange = value.TryGetValueAsFloat(out var colorChange) ? new GeneratorNum(colorChange)
                    : value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var changeGenerator) && changeGenerator.Generator is IGeneratorNum changeNum ? changeNum
                    : null;
                break;
            case "transform": //matrix
                if (value.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrix)) {
                    float[] m = DreamObjectMatrix.MatrixToTransformFloatArray(matrix);
                    _particlesData.Transform = new(m[0], m[1], m[2], m[3], m[4], m[5]);
                }

                break;
            case "icon": //list or icon
                _icons.Clear();
                if (value.TryGetValueAsIDreamList(out var iconList)) {
                    foreach (DreamValue iconValue in iconList.EnumerateValues()) {
                        if (!DreamResourceManager.TryLoadIcon(iconValue, out var iconRsc))
                            continue;

                        MutableAppearance iconAppearance = MutableAppearance.Get();
                        iconAppearance.Icon = iconRsc.Id;
                        _icons.Add(iconAppearance);
                    }
                } else if (DreamResourceManager.TryLoadIcon(value, out var iconRsc)) {
                    MutableAppearance iconAppearance = MutableAppearance.Get();
                    iconAppearance.Icon = iconRsc.Id;
                    _icons.Add(iconAppearance);
                }

                List<ImmutableAppearance> immutableAppearances = new();
                foreach (var icon in _icons) {
                    foreach (var iconState in _iconStates) {
                        MutableAppearance iconCombo = MutableAppearance.GetCopy(icon);
                        iconCombo.IconState = iconState;
                        immutableAppearances.Add(AppearanceSystem!.AddAppearance(iconCombo));
                    }
                }

                _particlesData.TextureList = immutableAppearances.ToArray();
                break;
            case "icon_state": //list or string
                _iconStates.Clear();
                if (value.TryGetValueAsIDreamList(out var iconStateList)) {
                    foreach (DreamValue iconValue in iconStateList.EnumerateValues()) {
                        if (!iconValue.TryGetValueAsString(out var iconState))
                            continue;

                        _iconStates.Add(iconState);
                    }
                } else if (value.TryGetValueAsString(out var iconState)) {
                    _iconStates.Add(iconState);
                }

                immutableAppearances = new();
                foreach (var icon in _icons) {
                    foreach (var iconState in _iconStates) {
                        MutableAppearance iconCombo = MutableAppearance.GetCopy(icon);
                        iconCombo.IconState = iconState;
                        immutableAppearances.Add(AppearanceSystem!.AddAppearance(iconCombo));
                    }
                }

                _particlesData.TextureList = immutableAppearances.ToArray();
                break;
            case "lifespan": //num or generator
                if (value.TryGetValueAsFloat(out float floatValue)) {
                    _particlesData.Lifespan = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Lifespan = generator.RequireType<IGeneratorNum>();
                }

                break;
            case "fadein": //num or generator
                if (value.TryGetValueAsInteger(out int intValue)) {
                    _particlesData.FadeIn = new GeneratorNum(intValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.FadeIn = generator.RequireType<IGeneratorNum>();
                }

                break;
            case "fade": //num or generator
                if (value.TryGetValueAsInteger(out intValue)) {
                    _particlesData.FadeOut = new GeneratorNum(intValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.FadeOut = generator.RequireType<IGeneratorNum>();
                }

                break;
            case "position": //num, list, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.SpawnPosition = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.SpawnPosition = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.SpawnPosition = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.SpawnPosition = new GeneratorVector2(Vector2.Zero);
                }

                break;
            case "velocity": //num, list, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.SpawnVelocity = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.SpawnVelocity = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.SpawnVelocity = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.SpawnVelocity = new GeneratorVector2(Vector2.Zero);
                }

                break;
            case "scale": //num, list, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Scale = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Scale = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.Scale = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.Scale = new GeneratorVector2(Vector2.One);
                }

                break;
            case "grow": //num, list, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Growth = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Growth = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.Growth = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.Growth = new GeneratorVector2(Vector2.Zero);
                }

                break;
            case "rotation": //num or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Rotation = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Rotation = generator.RequireType<IGeneratorNum>();
                }

                break;
            case "spin": //num or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Spin = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Spin = generator.RequireType<IGeneratorNum>();
                }

                break;
            case "friction": //num, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Friction = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Friction = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.Friction = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.Friction = new GeneratorVector2(Vector2.Zero);
                }

                break;
            case "drift": //num, vector, or generator
                if (value.TryGetValueAsFloat(out floatValue)) {
                    _particlesData.Drift = new GeneratorNum(floatValue);
                } else if (value.TryGetValueAsDreamObject<DreamObjectGenerator>(out var generator)) {
                    _particlesData.Drift = generator.RequireType<IGeneratorVector>();
                } else if (DreamObjectVector.TryCreateFromValue(value, ObjectTree, out var vector)) {
                    _particlesData.Drift = new GeneratorVector2(vector.AsVector2);
                    vector.DecRef();
                } else {
                    _particlesData.Drift = new GeneratorVector2(Vector2.Zero);
                }

                break;
        }

        //doing this here is fine 99% of the time since we're usually going to be changing particle vars
        MarkDirty(); //but this is a potentially redundant call
        if (!_applyingDefaults)
            base.SetVar(varName, value); //all calls should set the internal vars, so GetVar() can just be default also
    }
}
