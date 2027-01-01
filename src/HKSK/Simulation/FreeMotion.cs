using System.Numerics;
using HKX2;
using static HKX2.MotionType;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Decoded hkpMotion values. Supply the speed limits from the
/// byte-indexed float table, and the high-word floats after expansion.</summary>
public readonly record struct FreeMotionSettings(MotionType Type, float GravityFactor, float LinearDamping,
    float AngularDamping, float TimeFactor, float MaxLinear, float MaxAngular, float Radius,
    Vector2 DistanceSquared, Vector2 RotationSquared)
{
    /// <summary>Motion +D0 in local axes, required by type 6.</summary>
    public Vector3 InverseInertia { get; init; }
}

public readonly record struct AngularTransfer(Vector3 Momentum, Vector3 Restored);

/// <summary>World solver +125..127. Advance once per positive solver
/// interval, before visiting any island; all bodies use the same value.</summary>
public readonly record struct PhysicsSelection(byte Fast, byte Slow, byte Phase)
{
    public PhysicsSelection Next()
    {
        int phase = Phase + 1;
        if (phase > 16 || Fast > 3 || Slow > 1)
            throw new InvalidOperationException("Invalid world deactivation counters.");
        int flip = (phase & 7) switch { 4 => 1, 0 => 2, _ => 0 };
        return new((byte)(Fast ^ flip), (byte)(phase == 16 ? 1 - Slow : Slow), (byte)(phase & 15));
    }
}

/// <summary>One of the two deactivation reference records. The upper
/// bits of Counter store the previous count and the solver selection bits.</summary>
public readonly record struct MotionReference(Vector3 Center, float Peak, uint Orientation, ushort Counter)
{
    internal MotionReference Update(RigidMotion motion, float radius, float distance, float rotation, byte select)
    {
        static float Decode(uint b) => ((int)(b & 255) - 128) * .00859375f;
        static uint Encode(float f) => (BitConverter.SingleToUInt32Bits(f * 116.363632f + 196736.5f) >> 6) & 255;
        var q = motion.Rotation;
        var prior = new Quaternion(Decode(Orientation), Decode(Orientation >> 8),
            Decode(Orientation >> 16), Decode(Orientation >> 24));
        var d = Center - motion.Center;
        int count = Counter & 127;
        int history = (select << 14) | (count << 7);
        if (Dot(d, d) > distance || MotionClip.Dot4(prior - q, prior - q) > rotation)
        {
            uint packed = Encode(q.X) | (Encode(q.Y) << 8) | (Encode(q.Z) << 16) | (Encode(q.W) << 24);
            return new(motion.Center, 0, packed, (ushort)history);
        }
        float speed = SpeedSquared(motion.Linear,motion.Angular,radius);
        return this with { Peak = Math.Max(speed, Peak), Counter = (ushort)(history | (count + 1 - (count >> 6))) };
    }

    internal static float SpeedSquared(Vector3 linear, Vector3 angular, float radius)
    {
        float r = Math.Min(radius,1);
        return Dot(linear,linear) + (r*r)*Dot(angular,angular);
    }
}

/// <summary>B838A0 integration for a body in an unconstrained island.
/// The returned sweep and velocities feed the next physical substep.</summary>
public readonly record struct FreeMotion(RagdollBodyFrame Frame, Vector3 Linear, Vector3 Angular,
    Vector4 Delta, byte Phase, MotionReference Fast, MotionReference Slow)
{
    public HierarchyBody Body => Frame.Sweep is { } sweep
        ? new(Frame.Current.Translation, sweep.LocalCenter, new(sweep.End, sweep.To, Linear, Angular))
        : throw new InvalidOperationException("Expected an end-of-step body sweep.");

    /// <summary>B80E42 adjusts only the time at the start of the sweep.
    /// Called by the world for active bodies, before sleep decisions.</summary>
    public FreeMotion Rebase(PhysicsRebase change)
    {
        var sweep = Frame.Sweep ?? throw new InvalidOperationException("Expected a physical sweep.");
        return this with { Frame = Frame with { Sweep = sweep with { BaseTime = sweep.BaseTime + change.Offset } } };
    }

    /// <summary>Returns the next motion and its contribution to the island
    /// minimum. A fixed body contributes int.MaxValue. Use the rounded solver
    /// interval, not the listener delta, for gravity and damping.</summary>
    public (FreeMotion Next, int Inactive) Step(FreeMotionSettings settings, PhysicsSubstep step,
        Vector3 gravity, bool fastSelect, bool slowSelect) =>
        Step(settings, step, gravity, fastSelect, slowSelect, out _);

    /// <summary>Also report type-6 angular momentum and the restored
    /// angular velocity before the final speed limit.</summary>
    public (FreeMotion Next, int Inactive) Step(FreeMotionSettings settings, PhysicsSubstep step,
        Vector3 gravity, bool fastSelect, bool slowSelect, out AngularTransfer? transfer) =>
        Step(settings, step, gravity, new((byte)(fastSelect ? 1 : 0), (byte)(slowSelect ? 1 : 0), 0), out transfer);

    public (FreeMotion Next, int Inactive) Step(FreeMotionSettings settings, PhysicsSubstep step,
        Vector3 gravity, PhysicsSelection selection, out AngularTransfer? transfer)
    {
        transfer = null;
        if (settings.Type == MOTION_FIXED) return (this, int.MaxValue);
        if (settings.Type is < MOTION_DYNAMIC or > MOTION_CHARACTER)
            throw new NotSupportedException($"Unsupported free motion type {settings.Type}.");
        if (Frame.Sweep is not { } sweep || !(step.Duration > 0) ||
            !(settings.MaxLinear >= 0 && settings.MaxAngular >= 0 && settings.TimeFactor >= 0))
            throw new ArgumentException("Expected a body sweep, positive interval and nonnegative speed limits and time factor.");

        float dt = step.Duration;
        var linear = Linear;
        var angular = Angular;
        if (settings.Type != MOTION_KEYFRAMED)
        {
            if (settings.Type != MOTION_CHARACTER) linear += gravity * dt * settings.GravityFactor;
            linear *= Math.Max(0, 1 - settings.LinearDamping * dt);
            angular *= Math.Max(0, 1 - settings.AngularDamping * dt);
        }
        Vector3 momentum = default;
        if (settings.Type == MOTION_THIN_BOX_INERTIA)
        {
            var inv = settings.InverseInertia;
            if (!(inv.X > 0 && inv.Y > 0 && inv.Z > 0 && float.IsFinite(inv.X + inv.Y + inv.Z)))
                throw new ArgumentException("Expected positive inverse inertia on all three local axes.");
            // B83D09 retains momentum before the velocity sanity check,
            // using the incoming matrix rather than the sweep quaternion.
            momentum = InertialProduct(angular, Frame.Current, InverseScale(inv));
        }
        var moved = Integrate(sweep, settings, step, linear, angular);
        if (settings.Type == MOTION_THIN_BOX_INERTIA)
        {
            angular = InertialProduct(momentum, moved.Frame.Current, settings.InverseInertia);
            transfer = new(momentum, angular);
            moved = moved with { Linear = Limit(moved.Linear, settings.MaxLinear), Angular = Limit(angular, settings.MaxAngular) };
        }
        return moved.UpdateHistory(settings, selection);
    }

    // Both island paths use the same sweep increment. B860F0 then
    // discards these velocities in favor of a separate solver result.
    internal FreeMotion Integrate(SweptBody sweep, FreeMotionSettings settings, PhysicsSubstep step,
        Vector3 linear, Vector3 angular)
    {
        static bool Valid(Vector3 v) =>
            Math.Abs(v.X) < 1000000 && Math.Abs(v.Y) < 1000000 && Math.Abs(v.Z) < 1000000;
        if (!Valid(linear) || !Valid(angular)) linear = angular = Vector3.UnitX;
        linear = Limit(linear, settings.MaxLinear);
        float time = step.Duration * settings.TimeFactor;
        var center = sweep.End + linear * time;
        var half = angular * (.5f * time);
        float square = Dot(half, half) * .4052847f;
        float limit = Math.Min(.9f, time * settings.MaxAngular * .318309873f);
        if (square > limit * limit)
        {
            float scale = limit / MathF.Sqrt(square);
            half *= scale;
            angular *= scale;
            square = limit * limit;
        }
        float fourth = square * square;
        float w = 1 - square * .822948f - fourth * .130529f - (square * .044408f) * fourth;
        var q = MotionClip.Unit(Multiply(new(half, w), sweep.To));
        var delta = new Vector4(half + half, MathF.Sqrt(square) * MathF.PI);
        var basis = ControllerRotation.Basis(q);
        basis.Translation = center - MovementArbiter.Rotate(sweep.LocalCenter, basis);
        var next = new SweptBody(sweep.End, step.Start, center, step.InverseDuration, sweep.To, q, sweep.LocalCenter);
        return this with { Frame = new(basis, next), Linear = linear, Angular = angular, Delta = delta };
    }

    internal (FreeMotion Next, int Inactive) UpdateHistory(FreeMotionSettings settings, PhysicsSelection selection)
    {
        // Every fourth update checks the fast record, except every
        // sixteenth which checks the slow one. FF disables both checks.
        int phase = Phase + 1;
        var fast = Fast;
        var slow = Slow;
        if (phase == 256) phase = 255;
        else if ((phase & 3) == 0)
        {
            var motion = Body.Motion;
            if ((phase & 15) == 0)
            {
                phase = 0;
                slow = slow.Update(motion, settings.Radius, settings.DistanceSquared.Y, settings.RotationSquared.Y, selection.Slow);
            }
            else fast = fast.Update(motion, settings.Radius, settings.DistanceSquared.X, settings.RotationSquared.X, selection.Fast);
        }
        return (this with { Phase = (byte)phase, Fast = fast, Slow = slow },
            Math.Max(fast.Counter & 127, slow.Counter & 127));
    }

    /// <summary>104B173, active island scan after all substeps, even
    /// after a zero callback. Pass the resolved filter word or null.</summary>
    public FreeMotion FinishFrame(MotionType type, uint? filter, out bool clearLinear, out bool clearAngular)
    {
        static bool Small(Vector3 v) =>
            Math.Abs(v.X) <= .001f && Math.Abs(v.Y) <= .001f && Math.Abs(v.Z) <= .001f;
        var layer = (CollisionLayer?)(filter & 0x7f);
        bool eligible = type == MOTION_KEYFRAMED &&
            layer is not (CollisionLayer.Biped or CollisionLayer.DeadBiped or CollisionLayer.BipedNoController);
        clearLinear = eligible && !Small(Linear);
        clearAngular = eligible && !Small(Angular);
        return this with { Linear = clearLinear ? default : Linear, Angular = clearAngular ? default : Angular };
    }

    internal static Vector3 InertialProduct(Vector3 world, Matrix4x4 basis, Vector3 diagonal) =>
        MovementArbiter.Rotate(MovementArbiter.Rotate(world, Matrix4x4.Transpose(basis)) * diagonal, basis);

    internal static Vector3 Limit(Vector3 velocity, float limit)
    {
        float square = Dot(velocity, velocity);
        return square > limit * limit ? velocity * (limit / MathF.Sqrt(square)) : velocity;
    }
}
