using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.FootPlacement;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One AE 56976 leg after character scaling. Heights are model-space values.</summary>
public sealed record FootSetup(Vector3 FootEnd, Vector3 WorldUp, Vector3 ModelUp, float Ground,
    float Planted, float Raised, float Maximum, float Minimum, float Above, float Below, bool Lock);

public readonly record struct FootGains(float OnOff, float Up, float Down, float Planted, float Raised, float Unlock);

/// <summary>Target sent to the two-joint solver, followed by the ankle rotation override.
/// A null position means the solver and override were skipped.</summary>
public readonly record struct FootTarget(Vector3? Position, Quaternion Rotation, float Weight,
    Vector3 WorldNormal, float VerticalError, bool Hit, bool Locked);

/// <summary>Persistent AE 56977 placement state for one leg. Step once per generation.</summary>
public sealed class FootPlant(FootSetup setup)
{
    private float groundHeight = setup.Ground, minimum = setup.Minimum, maximum = setup.Maximum;
    internal void Offset(float delta)
    {
        groundHeight += delta;
        minimum += delta;
        maximum += delta;
    }

    private float weight;
    private Vector3 normal = setup.WorldUp;
    public float PreviousHeight { get; private set; }
    public float PreviousOffset { get; private set; }
    public Vector3 Anchor { get; private set; }
    public Vector3 EndAnchor { get; private set; }
    public Vector3 UnlockOffset { get; private set; }
    private bool locked;

    /// <param name="world">Rigid world-from-model transform.</param>
    /// <param name="animated">Authored model-space ankle before previous solvers.</param>
    /// <param name="current">Current model-space ankle, used for both probes.</param>
    /// <param name="gains">Per-generation gains, independent of elapsed seconds.</param>
    /// <param name="enabled">False skips both probes and fades the previous correction.</param>
    /// <param name="filter">Optional collision filter.</param>
    /// <param name="cast">External world-space scene query.</param>
    public FootTarget Step(BoneTransform world, BoneTransform animated, BoneTransform current,
        FootGains gains, bool enabled, uint? filter, Func<FootRay, FootRayHit?> cast) =>
        Step(world, animated, current, gains, enabled, filter, cast, setup.WorldUp);

    internal FootTarget Step(BoneTransform world, BoneTransform animated, BoneTransform current,
        FootGains gains, bool enabled, uint? filter, Func<FootRay, FootRayHit?> cast, Vector3 up)
    {
        if (world.Scale != Vector3.One)
            throw new NotSupportedException("Foot placement requires a rigid world transform.");
        var inverse = Quaternion.Conjugate(world.Rotation);
        var translation = -Rotate(world.Translation, inverse);
        Vector3 Model(Vector3 v) => Rotate(v, inverse) + translation;
        Vector3 World(Vector3 v) => Rotate(v, world.Rotation) + world.Translation;
        var localUp = Rotate(up, inverse);
        var ankle = current.Translation;
        var point = World(ankle);
        var toe = Rotate(setup.FootEnd * current.Scale, current.Rotation);
        float height = Dot(animated.Translation, setup.ModelUp);
        bool wasLocked = locked;
        locked = enabled && setup.Lock && height < setup.Planted;
        if (locked && wasLocked)
        {
            point = Anchor;
            ankle = Model(point);
        }
        else if (locked)
        {
            Anchor = point;
            EndAnchor = World(ankle + toe);
        }

        var support = enabled ? Cast(point, locked ? EndAnchor : World(ankle + toe),
            up, setup.Above, setup.Below, filter, cast) : null;
        bool hit = support.HasValue;
        float ground, error;
        Vector3 target;
        if (support is { } contact)
        {
            if (locked)
            {
                Anchor = point = contact.Position;
                ankle = Model(point);
                EndAnchor = World(ankle + toe);
            }
            ground = Dot(up, contact.Position);
            error = ground - (Dot(up, world.Translation) + groundHeight);
            var flat = contact.Position - up * ground;
            float planted = Math.Clamp(1 - (height - setup.Planted) / (setup.Raised - setup.Planted), 0, 1);
            float gain = (1 - planted) * gains.Raised + planted * gains.Planted;
            if (weight != 0)
                ground = PreviousHeight + (ground >= PreviousHeight ? gains.Up : gains.Down) * gain * (ground - PreviousHeight);
            if (locked) UnlockOffset = default;
            else if (setup.Lock)
            {
                if (wasLocked)
                {
                    var delta = Anchor - flat;
                    UnlockOffset = delta - up * Dot(up, delta);
                }
                flat += UnlockOffset;
                UnlockOffset *= 1 - gains.Unlock;
            }
            target = Model(flat + up * ground) + localUp * (height - groundHeight);
            float z = Dot(setup.ModelUp, target);
            if (z > maximum) target += setup.ModelUp * (maximum - z);
            // A9EB58 rejects a low target but preserves the lock, unlike a ray miss.
            if (z < minimum)
            {
                hit = false;
                error = 0;
                target = ankle + localUp * PreviousOffset;
                ground = Dot(up, point) + PreviousOffset - height;
            }
            else normal = contact.Normal;
            PreviousOffset = Dot(target - ankle, setup.ModelUp);
        }
        else
        {
            locked = false;
            error = 0;
            target = ankle + localUp * PreviousOffset;
            ground = Dot(up, point) + PreviousOffset - height;
        }
        PreviousHeight = ground;
        weight += ((hit ? 1 : 0) - weight) * gains.OnOff;
        if (weight < .01f) weight = 0;
        if (weight == 0) return new(null, current.Rotation, 0, normal, 0, hit, locked);
        var tilt = Align(localUp, Rotate(normal, inverse));
        var rotation = MotionClip.Unit(animated.Rotation * (1 - weight) + Multiply(tilt, animated.Rotation) * weight);
        return new(target, rotation, weight, normal, error, hit, locked);
    }

    // 25781 with its near-opposition branch and 57105 perpendicular fallback.
    internal static Quaternion Align(Vector3 from, Vector3 to)
    {
        float dot = Dot(from, to);
        if (dot > .99999f) return Quaternion.Identity;
        if (dot < -.99999f)
        {
            return Perpendicular(from);
        }
        var cross = Cross(from, to);
        float half = .5f * dot + .5f;
        float inv = ReciprocalRoot(half);
        float scale = inv * .5f;
        if (dot < -.999f)
        {
            float square = Dot(cross, cross);
            float sine = half - dot;
            scale = square == 0 ? 0 : ReciprocalRoot(sine) * sine * ReciprocalRoot(square);
        }
        return new(cross * scale, inv * half);
    }

    internal static Quaternion Perpendicular(Vector3 from)
    {
        var a = Cross(from, Vector3.One);
        var b = Cross(from, Vector3.UnitX);
        var axis = Dot(a, a) < Dot(b, b) ? b : a;
        float square = Dot(axis, axis);
        return square == 0 ? default : new(axis * ReciprocalRoot(square), 0);
    }
}
