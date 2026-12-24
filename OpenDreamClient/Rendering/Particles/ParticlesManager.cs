using System.Linq;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using Robust.Client.Graphics;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering.Particles;

/// <summary>
///     System for creating and managing particle effects.
/// </summary>
[PublicAPI]
public sealed class ParticlesManager {
    /// <summary>The simulation each emitter draws, and its key (see ClientDreamParticlesSystem.SimulationKey)</summary>
    private readonly Dictionary<EntityUid, (string Key, ParticleSystem System)> _particleSystems = new();
    /// <summary>Each simulation once, with the count of emitters that draw it</summary>
    private readonly Dictionary<string, (ParticleSystem System, int Users)> _simulations = new();

    /// <summary>Stopwatch ticks spent in FrameUpdate, for RENDERPERF</summary>
    public static long PerfUpdateTicks;
    /// <summary>Simulations, and emitters</summary>
    public static int PerfSystems, PerfEmitters;

    public void FrameUpdate(FrameEventArgs args) {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        // can't use parallel foreach here because IoC doesn't have context in parallel tasks
        foreach (var (particleSys, _) in _simulations.Values) {
            particleSys.FrameUpdate(args);
        }

        PerfUpdateTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        PerfSystems = _simulations.Count;
        PerfEmitters = _particleSystems.Count;
    }

    /// <summary>The emitter draws the simulation with this key; made from the args when there is none yet</summary>
    public ParticleSystem CreateParticleSystem(EntityUid entity, string key, Func<ParticleSystemArgs> args) {
        DestroyParticleSystem(entity);
        if (_simulations.TryGetValue(key, out var shared)) {
            _simulations[key] = (shared.System, shared.Users + 1);
        } else {
            shared = (new ParticleSystem(args()), 1);
            _simulations.Add(key, shared);
        }

        _particleSystems[entity] = (key, shared.System);
        SpriteChanges.Entity(entity, SpriteChanges.Source.Particles);
        return shared.System;
    }

    /// <summary>
    /// The emitter's simulation goes on under a new key, its own (a shared one is copied first), so its live
    /// particles stay. Null if the emitter has none.
    /// </summary>
    public ParticleSystem? MoveParticleSystem(EntityUid entity, string key) {
        if (!_particleSystems.TryGetValue(entity, out var old))
            return null;

        var shared = _simulations[old.Key];
        ParticleSystem system;
        if (shared.Users <= 1) {
            _simulations.Remove(old.Key);
            system = shared.System;
        } else {
            _simulations[old.Key] = (shared.System, shared.Users - 1);
            system = shared.System.Copy();
        }

        _simulations[key] = (system, 1);
        _particleSystems[entity] = (key, system);
        SpriteChanges.Entity(entity, SpriteChanges.Source.Particles);
        return system;
    }

    public void DestroyParticleSystem(EntityUid entity) {
        if (!_particleSystems.Remove(entity, out var old))
            return;

        SpriteChanges.Entity(entity, SpriteChanges.Source.Particles);

        var shared = _simulations[old.Key];
        if (shared.Users <= 1)
            _simulations.Remove(old.Key);
        else
            _simulations[old.Key] = (shared.System, shared.Users - 1);
    }

    public bool TryGetParticleSystem(EntityUid entity, [NotNullWhen(true)] out ParticleSystem? system) {
        system = _particleSystems.TryGetValue(entity, out var entry) ? entry.System : null;
        return system != null;
    }

    public bool TryGetParticleSystem(EntityUid entity, out ParticleSystem? system, out string key) {
        if (_particleSystems.TryGetValue(entity, out var entry)) {
            system = entry.System;
            key = entry.Key;
            return true;
        }

        system = null;
        key = string.Empty;
        return false;
    }

    /// <summary>Every emitter with the simulation it draws (for tests)</summary>
    public IEnumerable<KeyValuePair<EntityUid, ParticleSystem>> AllSystems() =>
        _particleSystems.Select(kv => new KeyValuePair<EntityUid, ParticleSystem>(kv.Key, kv.Value.System));
}

public sealed class ParticleSystem {
    /// <summary>A BYOND tick: particle vars count in these</summary>
    private const float TickSeconds = 0.1f;

    //unchanging
    public Vector2i RenderSize => _particleSystemSize;

    private Vector2i _particleSystemSize;
    private uint _particleCount;
    private ParticleSystemArgs _args = default!;
    private Vector3 _lowerBound;
    private Vector3 _upperBound;
    private Matrix3x2 _baseTransform;

    /// <summary>Particles owed by the spawning rate and not made yet, so the rate does not depend on the frame rate</summary>
    private float _spawnOwed;

    private Particle[] _particles;

    public ParticleSystem(ParticleSystemArgs args) {
        _particles = [];
        UpdateSystem(args);
    }

    /// <summary>A copy with the same live particles</summary>
    public ParticleSystem Copy() {
        var copy = new ParticleSystem(_args);
        copy._particles = _particles.ToArray();
        copy._spawnOwed = _spawnOwed;
        return copy;
    }

    public void UpdateSystem(ParticleSystemArgs args) {
        _args = args;
        _particleSystemSize = args.ParticleSystemSize;
        if (_particleCount != args.ParticleCount || _particles.Length != args.ParticleCount) {
            _particleCount = args.ParticleCount;
            Particle[] newParticles = new Particle[_particleCount];
            for (int i = 0; i < _particleCount; i++)
                newParticles[i] = i < _particles.Length ? _particles[i] : new();
            _particles = newParticles;
        }

        _lowerBound = args.LowerDrawBound ?? new Vector3(-_particleSystemSize.X, -_particleSystemSize.Y, float.MinValue);
        _upperBound = args.UpperDrawBound ?? new Vector3(_particleSystemSize.X, _particleSystemSize.Y, float.MaxValue);
        _baseTransform = args.BaseTransform ?? Matrix3x2.Identity;
    }

    public void FrameUpdate(FrameEventArgs args) {
        var dt = args.DeltaSeconds;
        _spawnOwed += _args.ParticlesPerTick * dt / TickSeconds;

        for (int i = 0; i < _particleCount; i++) {
            ref var p = ref _particles[i];
            if (p.Active) {
                p.Lifetime += dt;
                p.TickTime += dt;
                // BYOND moves particles a whole tick at a time
                while (p.TickTime >= TickSeconds) {
                    p.TickTime -= TickSeconds;
                    var drift = _args.Drift?.Invoke() ?? Vector3.Zero;
                    p.Velocity += _args.Gravity + drift;
                    p.Velocity -= p.Velocity * p.Friction;
                    p.Position += p.Velocity;
                    p.Scale += p.Grow;
                    p.Rotation += p.Spin;
                    p.ColorIndex += p.ColorChange;
                }

                ApplyColor(ref p);

                if (p.Lifetime > p.Lifespan || p.Position.X > _upperBound.X ||
                    p.Position.Y > _upperBound.Y || p.Position.Z > _upperBound.Z ||
                    p.Position.X < _lowerBound.X || p.Position.Y < _lowerBound.Y ||
                    p.Position.Z < _lowerBound.Z)
                    p.Active = false;

                p.Texture ??= _args.Icon();
            }

            if (!p.Active && _spawnOwed >= 1f) {
                _spawnOwed -= 1f;
                Spawn(ref p);
            }
        }

        // Owed particles beyond free slots are dropped, as BYOND makes none while at count
        _spawnOwed = Math.Min(_spawnOwed, Math.Max(1f, _args.ParticlesPerTick));
    }

    private void Spawn(ref Particle p) {
        p.Lifetime = 0;
        p.TickTime = 0;
        p.Texture = _args.Icon();
        p.Position = _args.SpawnPosition?.Invoke() ?? Vector3.Zero;
        p.Velocity = _args.SpawnVelocity?.Invoke() ?? Vector3.Zero;
        p.Friction = _args.Friction?.Invoke() ?? Vector3.Zero;
        p.Scale = _args.Scale?.Invoke() ?? Vector2.One;
        p.Grow = _args.Grow?.Invoke() ?? Vector2.Zero;
        p.Rotation = _args.Rotation?.Invoke() ?? 0f;
        p.Spin = _args.Spin?.Invoke() ?? 0f;
        p.Lifespan = (_args.Lifespan?.Invoke() ?? float.PositiveInfinity) * TickSeconds;
        p.Fadein = (_args.Fadein?.Invoke() ?? 0f) * TickSeconds;
        p.Fadeout = (_args.Fadeout?.Invoke() ?? 0f) * TickSeconds;
        p.ColorIndex = _args.ColorIndex?.Invoke() ?? 0f;
        p.ColorChange = _args.ColorChange?.Invoke() ?? 0f;
        ApplyColor(ref p);
        p.Active = true;
    }

    /// <summary>
    /// Colour at the particle's age, with its fade in and fade out. Also at spawn: a new particle was drawn for a
    /// frame at full alpha (TGMC's shuttle dust, lifespan 8 and fade 50, flashed bright squares).
    /// </summary>
    private void ApplyColor(ref Particle p) {
        // color as a colour wins; else the gradient at the particle's index (color + color_change each tick)
        p.Color = _args.Color ?? _args.Gradient?.Invoke(p.ColorIndex) ?? Color.White;
        if (p.Fadein > p.Lifetime)
            p.Color.A *= Math.Clamp(p.Lifetime / p.Fadein, 0, 1);
        if (p.Fadeout > p.Lifespan - p.Lifetime)
            p.Color.A *= Math.Clamp((p.Lifespan - p.Lifetime) / p.Fadeout, 0, 1);
    }

    /// <summary>Colour of each live particle (for tests)</summary>
    public IEnumerable<Color> ActiveParticleColors() {
        foreach (var p in _particles) {
            if (p.Active)
                yield return p.Color;
        }
    }

    /// <summary>Position, scale and rotation of each live particle (for tests)</summary>
    public IEnumerable<(Vector3 Position, Vector2 Scale, float Rotation)> ActiveParticleStates() {
        foreach (var p in _particles) {
            if (p.Active)
                yield return (p.Position, p.Scale, p.Rotation);
        }
    }

    /// <param name="transform">Maps particle space (pixels, y up, origin at the centre of the atom) to the target</param>
    /// <param name="tint">The owner's colour and alpha (a particle holder in vis_contents gets its holder's)</param>
    /// <param name="smooth">Gives a bilinear copy of a frame, for scaled or turned particles</param>
    /// <returns>The count of particles drawn</returns>
    public int Draw(DrawingHandleWorld handle, Matrix3x2 transform, Color tint, Func<Texture, Texture>? smooth = null) {
        // Live particles by z, lower first; equal z in slot order. Most systems (flat ones) are in order already.
        // BYOND does not draw a particle with z below -1 (scenes/partcal -D ZTEST -D ZTEST2: z -1 drawn, -1.1 not; TGMC's
        // Off-Guard, position generator("sphere", 0, 14, NORMAL_RAND), loses about 40% of its particles; MISC-31).
        if (_order.Length < _particles.Length)
            _order = new int[_particles.Length];
        var count = 0;
        var inOrder = true;
        for (var i = 0; i < _particles.Length; i++) {
            ref var p = ref _particles[i];
            if (p is not { Active: true, Texture: not null } || p.Position.Z < -1f)
                continue;

            if (count > 0 && p.Position.Z < _particles[_order[count - 1]].Position.Z)
                inOrder = false;
            _order[count++] = i;
        }

        if (!inOrder) {
            _zOrder.Particles = _particles;
            Array.Sort(_order, 0, count, _zOrder);
        }

        for (var n = 0; n < count; n++) {
            ref var p = ref _particles[_order[n]];

            // Between ticks the particle goes on at its velocity, so the motion is smooth
            var step = p.TickTime / TickSeconds;
            var at = new Vector2(p.Position.X + p.Velocity.X * step, p.Position.Y + p.Velocity.Y * step);
            var size = p.Texture!.Size;
            // BYOND draws a still particle with no scale, no turn and z 0 on whole pixels, sharp; a scaled, turned,
            // moving or z-placed one bilinear and fainter (scenes/partcal, MISC-31)
            var plain = MathF.Abs(p.Scale.X - 1f) < 0.001f && MathF.Abs(p.Scale.Y - 1f) < 0.001f &&
                        MathF.Abs(p.Rotation % 360f) < 0.001f && p.Position.Z == 0f &&
                        p.Velocity.X == 0f && p.Velocity.Y == 0f;
            var texture = p.Texture;
            if (plain)
                at = new Vector2(MathF.Round(at.X), MathF.Round(at.Y));
            else if (smooth != null) {
                if (!_smoothed.TryGetValue(p.Texture, out var s)) {
                    s = smooth(p.Texture);
                    _smoothed[p.Texture] = s;
                }

                texture = s;
            }

            // Its own scale and rotation, about its own centre (rotation is clockwise; y is up here)
            var own = Matrix3x2.CreateScale(p.Scale.X, p.Scale.Y)
                      * Matrix3x2.CreateRotation(-p.Rotation * MathF.PI / 180f)
                      * Matrix3x2.CreateTranslation(at);
            handle.SetTransform(own * _baseTransform * transform);
            // The engine makes a draw colour linear; the map works on sRGB bytes.
            // The region is in by half a pixel: a turned or scaled frame took colour from the next frame of the DMI
            // (TGMC fire.dmi: purple and black lines from the state beside "bonfire", T39).
            if (texture != p.Texture)
                handle.DrawTextureRect(texture, new Box2(-size / 2f, size / 2f), Color.ToSrgb(p.Color * tint));
            else
                handle.DrawTextureRectRegion(p.Texture, new Box2(-size / 2f, size / 2f), Color.ToSrgb(p.Color * tint),
                    new UIBox2(0.5f, 0.5f, size.X - 0.5f, size.Y - 0.5f));
        }

        _smoothed.Clear();
        return count;
    }

    /// <summary>The bilinear copy of each frame, for one draw</summary>
    private readonly Dictionary<Texture, Texture> _smoothed = new();
    private int[] _order = Array.Empty<int>();
    private readonly ZOrder _zOrder = new();

    /// <summary>Slot indices by the particle's z, then by slot: a stable order</summary>
    private sealed class ZOrder : IComparer<int> {
        public Particle[] Particles = Array.Empty<Particle>();

        public int Compare(int a, int b) {
            var c = Particles[a].Position.Z.CompareTo(Particles[b].Position.Z);
            return c != 0 ? c : a.CompareTo(b);
        }
    }
}

internal struct Particle {
    public Texture? Texture;
    public Vector3 Position;
    /// <summary>Pixels per tick</summary>
    public Vector3 Velocity;
    public Vector3 Friction;
    public Vector2 Scale;
    public Vector2 Grow;
    /// <summary>Degrees clockwise</summary>
    public float Rotation;
    public float Spin;
    public Color Color;
    /// <summary>Gradient index, and its change each tick</summary>
    public float ColorIndex;
    public float ColorChange;
    /// <summary>Seconds alive</summary>
    public float Lifetime;
    /// <summary>Seconds since the last tick step</summary>
    public float TickTime;
    public float Lifespan;
    public float Fadein;
    public float Fadeout;
    public bool Active;
}
