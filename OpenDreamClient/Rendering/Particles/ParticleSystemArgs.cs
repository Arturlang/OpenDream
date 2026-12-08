using Robust.Client.Graphics;
using Color = Robust.Shared.Maths.Color;

namespace OpenDreamClient.Rendering.Particles;

/// <summary>
///     Arguments for creating a particle system. Units are BYOND's: pixels, ticks of 0.1 s, degrees.
/// </summary>
public sealed class ParticleSystemArgs(Func<Texture?> icon, Vector2i particleSystemSize, uint particleCount, float particlesPerTick) {
    /// <summary>
    ///  Size of drawing surface
    /// </summary>
    public Vector2i ParticleSystemSize = particleSystemSize;

    /// <summary>
    ///  Maximum number of particles in this system. New particles will not be created while at this maximum.
    /// </summary>
    public uint ParticleCount = particleCount;

    /// <summary>
    ///  The number of new particles to create each tick (the spawning var). None while at the maximum.
    /// </summary>
    public float ParticlesPerTick = particlesPerTick;

    /// <summary>
    ///  The lower left hand back corner of the cuboid outside of which particles will be deactivated
    /// </summary>
    public Vector3?  LowerDrawBound;

    /// <summary>
    ///  The upper right hand front corner of the cuboid outside of which particles will be deactivated
    /// </summary>
    public Vector3? UpperDrawBound;

    /// <summary>
    /// The base transform to apply to all particles in this system
    /// </summary>
    public Matrix3x2? BaseTransform;

    /// <summary>Added to the velocity of each particle every tick</summary>
    public Vector3 Gravity;

    //queried on each particle spawn

    /// <summary>Lifespan in ticks. Defaults to infinity.</summary>
    public Func<float>? Lifespan;

    /// <summary>Fade-out time at the end of the life, in ticks</summary>
    public Func<float>? Fadeout;

    /// <summary>Fade-in time at the start of the life, in ticks</summary>
    public Func<float>? Fadein;

    /// <summary>The texture at spawning</summary>
    public Func<Texture?> Icon = icon;

    /// <summary>Position at spawning, pixels from the centre of the atom</summary>
    public Func<Vector3>? SpawnPosition;

    /// <summary>Velocity at spawning, pixels per tick</summary>
    public Func<Vector3>? SpawnVelocity;

    /// <summary>Proportion of the velocity lost each tick</summary>
    public Func<Vector3>? Friction;

    /// <summary>Scale at spawning</summary>
    public Func<Vector2>? Scale;

    /// <summary>Added to the scale each tick (grow)</summary>
    public Func<Vector2>? Grow;

    /// <summary>Rotation at spawning, degrees clockwise</summary>
    public Func<float>? Rotation;

    /// <summary>Added to the rotation each tick, degrees</summary>
    public Func<float>? Spin;

    //queried every tick

    /// <summary>Added to the velocity each tick; a generator gives a new value each tick</summary>
    public Func<Vector3>? Drift;

    /// <summary>The colour of every particle (color as a colour). Wins over the gradient.</summary>
    public Color? Color;

    /// <summary>The colour at a gradient index; null when there is no gradient</summary>
    public Func<float, Color>? Gradient;

    /// <summary>Gradient index at spawning (color as a number or generator)</summary>
    public Func<float>? ColorIndex;

    /// <summary>Added to the gradient index each tick (color_change)</summary>
    public Func<float>? ColorChange;
}
