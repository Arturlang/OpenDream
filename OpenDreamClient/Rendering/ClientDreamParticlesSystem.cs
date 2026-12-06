using JetBrains.Annotations;
using OpenDreamClient.Interface;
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
        if (_particlesManager.TryGetParticleSystem(uid, out var system))
            system.UpdateSystem(GetParticleSystemArgs(component));
        else
            _particlesManager.CreateParticleSystem(uid, GetParticleSystemArgs(component));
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
            Color = data.Color is { } particleColor
                ? _ => particleColor
                : data.Gradient.Length > 0
                ? lifetime => {
                    var colorIndex = (int)(lifetime * data.Gradient.Length);
                    colorIndex = Math.Clamp(colorIndex, 0, data.Gradient.Length - 1);
                    return data.Gradient[colorIndex];
                }
                : _ => Color.White,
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
