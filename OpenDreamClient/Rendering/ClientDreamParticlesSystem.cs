using System.Linq;
using JetBrains.Annotations;
using OpenDreamClient.Interface;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using OpenDreamClient.Rendering.Particles;
using Robust.Client.Graphics;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

[UsedImplicitly]
public sealed partial class ClientDreamParticlesSystem : SharedDreamParticlesSystem {
    [Dependency] private ParticlesManager _particlesManager = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private ClientAppearanceSystem _appearanceSystem = default!;
    [Dependency] private IDreamInterfaceManager _dreamInterfaceManager = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    private RenderTargetPool _renderTargetPool = default!;

    //used for icon GetTexture(), never needs anything but default settings
    private readonly RendererMetaData _defaultRenderMetaData = new();

    public override void Initialize() {
        base.Initialize();
        SubscribeLocalEvent<DreamParticlesComponent, AfterAutoHandleStateEvent>(OnDreamParticlesComponentChange);
        SubscribeLocalEvent<DreamParticlesComponent, ComponentRemove>(HandleComponentRemove);
        _renderTargetPool = new(_clyde);
    }

    private void OnDreamParticlesComponentChange(EntityUid uid, DreamParticlesComponent component, ref AfterAutoHandleStateEvent args) {
        var key = SimulationKey(uid, component.Data);
        // A shared constant one was made in an earlier tick: the same values keep it
        if (_particlesManager.TryGetParticleSystem(uid, out var system, out var oldKey) && oldKey.StartsWith("c|") &&
            key.StartsWith("c|") && oldKey[oldKey.IndexOf('|', 2)..] == key[key.IndexOf('|', 2)..])
            key = oldKey;

        if (system != null && oldKey == key)
            system.UpdateSystem(GetParticleSystemArgs(component));
        else if (system != null) {
            // BYOND keeps the live particles, each with its own icon; new values are for new ones (TGMC's Conqueror
            // turns: its aura's icon_state is the mob's dir, the old one fades; T78)
            system = _particlesManager.MoveParticleSystem(uid, "e|" + uid.Id);
            system!.UpdateSystem(GetParticleSystemArgs(component));
        } else
            _particlesManager.CreateParticleSystem(uid, key, () => GetParticleSystemArgs(component));
    }

    /// <summary>
    /// Emitters with the same key draw one simulation. On BYOND each atom runs its own, also when atoms share one
    /// /particles datum (scenes/sharedparticles, byond.png). So a simulation is shared only where nobody can see it:
    /// (1) no randomness at all and the same values, made in the same tick: the same particles by construction;
    /// (2) a /particles datum on many atoms (TGMC's flamer fire: one for each colour, on each burning tile) gets a pool
    /// of opendream.particle_pool simulations, each atom one of them by its entity number, so neighbours differ.
    /// </summary>
    private string SimulationKey(EntityUid uid, DreamParticlesComponent.ParticleData data) {
        if (IsDeterministic(data))
            return "c|" + _gameTiming.CurTick.Value + "|" + ValueKey(data);

        var pool = _cfg.GetCVar(OpenDreamShared.OpenDreamCVars.ParticlePool);
        if (pool > 0 && data.SourceId != 0)
            return "p|" + data.SourceId + "|" + (uid.Id % pool);

        return "e|" + uid.Id;
    }

    private static bool IsConstant(IGenerator? generator) =>
        generator == null || generator.ToString()!.EndsWith("Constant)", StringComparison.Ordinal);

    private static bool IsDeterministic(DreamParticlesComponent.ParticleData data) =>
        data.TextureList.Length <= 1 && IsConstant(data.Lifespan) && IsConstant(data.FadeIn) && IsConstant(data.FadeOut) &&
        IsConstant(data.SpawnPosition) && IsConstant(data.SpawnVelocity) && IsConstant(data.Friction) &&
        IsConstant(data.Scale) && IsConstant(data.Growth) && IsConstant(data.Rotation) && IsConstant(data.Spin) &&
        IsConstant(data.Drift) && IsConstant(data.ColorIndex) && IsConstant(data.ColorChange);

    /// <summary>All values that change what a simulation shows</summary>
    private static string ValueKey(DreamParticlesComponent.ParticleData data) {
        // No params array or StringBuilder here: the client sandbox refuses them
        var gradient = string.Join(",", data.Gradient.Select(c => c.ToHex())) + "|" + string.Join(",", data.GradientPositions) +
                       "|" + data.GradientLoop + "|" + data.Color?.ToHex() + "|" + data.ColorIndex + "|" + data.ColorChange;
        var textures = string.Join(",", data.TextureList.Select(a => a.MustGetId().ToString()));
        var shape = $"{data.Width}|{data.Height}|{data.Count}|{data.Spawning}|{data.Bound1}|{data.Bound2}|{data.Gravity}|{data.Transform}";
        var generators = $"{data.Lifespan}|{data.FadeIn}|{data.FadeOut}|{data.SpawnPosition}|{data.SpawnVelocity}|{data.Friction}";
        var generators2 = $"{data.Scale}|{data.Growth}|{data.Rotation}|{data.Spin}|{data.Drift}";
        return $"{shape}|{gradient}|{textures}|{generators}|{generators2}";
    }

    /// <summary>
    /// The gradient's colour at an index, as gradient() (RGB): before the first place the first colour, after the last
    /// the last; "loop" repeats from 0 (or a lower first place) to the last place, at least every 1.
    /// </summary>
    public static Color GradientAt(DreamParticlesComponent.ParticleData data, float index) {
        var positions = data.GradientPositions;
        var colors = data.Gradient;
        if (data.GradientLoop) {
            var low = Math.Min(positions[0], 0f);
            var span = Math.Max(positions[^1] - low, 1f);
            index = low + ((index - low) % span + span) % span;
        }

        if (float.IsNaN(index) || index <= positions[0])
            return colors[0];

        for (var i = 1; i < positions.Length; i++) {
            if (index >= positions[i])
                continue;

            var left = positions[i - 1];
            var t = positions[i] > left ? (index - left) / (positions[i] - left) : 1f;
            return Color.InterpolateBetween(colors[i - 1], colors[i], t);
        }

        return colors[^1];
    }

    private void HandleComponentRemove(EntityUid uid, DreamParticlesComponent component, ref ComponentRemove args) {
        _particlesManager.DestroyParticleSystem(uid);
    }

    private ParticleSystemArgs GetParticleSystemArgs(DreamParticlesComponent comp) {
        DreamParticlesComponent.ParticleData data = comp.Data;
        Func<Texture?> textureFunc;
        if (data.TextureList.Length == 0)
            textureFunc = () => Texture.White;
        else {
            List<DreamIcon> icons = new(data.TextureList.Length);
            foreach (var appearance in data.TextureList) {
                DreamIcon icon = new(_renderTargetPool, _dreamInterfaceManager, _gameTiming, _clyde, _appearanceSystem);
                icon.SetAppearance(appearance.MustGetId());
                icons.Add(icon);
            }

            //oh god, so hacky
            textureFunc = () => _random.Pick(icons).GetTexture(null!, null!, _defaultRenderMetaData, null, null);
        }

        // Vars are in BYOND units (pixels, ticks, degrees); the particle system steps in ticks
        var result = new ParticleSystemArgs(textureFunc, new Vector2i(data.Width, data.Height), (uint)data.Count, data.Spawning) {
            Lifespan = () => data.Lifespan?.Generate(_random) ?? 1f,
            Fadein = () => data.FadeIn?.Generate(_random) ?? 0f,
            Fadeout = () => data.FadeOut?.Generate(_random) ?? 0f,
            Color = data.Color,
            Gradient = data.Gradient.Length > 0 && data.GradientPositions.Length == data.Gradient.Length
                ? index => GradientAt(data, index)
                : null,
            ColorIndex = data.ColorIndex == null ? null : () => data.ColorIndex.Generate(_random),
            ColorChange = data.ColorChange == null ? null : () => data.ColorChange.Generate(_random),
            Gravity = data.Gravity,
            SpawnPosition = () => data.SpawnPosition?.GenerateVector3(_random) ?? Vector3.Zero,
            SpawnVelocity = () => data.SpawnVelocity?.GenerateVector3(_random) ?? Vector3.Zero,
            Friction = data.Friction == null ? null : () => data.Friction.GenerateVector3(_random),
            Scale = () => data.Scale.GenerateVector2(_random),
            Grow = data.Growth == null ? null : () => data.Growth.GenerateVector2(_random),
            Rotation = data.Rotation == null ? null : () => data.Rotation.Generate(_random),
            Spin = data.Spin == null ? null : () => data.Spin.Generate(_random),
            Drift = data.Drift == null ? null : () => data.Drift.GenerateVector3(_random),
            BaseTransform = Matrix3x2.Identity
        };

        return result;
    }
}
