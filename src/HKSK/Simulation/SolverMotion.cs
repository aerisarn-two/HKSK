using System.Numerics;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>One B85200 accumulator before Jacobian construction.
/// The fourth inverse component is inverse mass. A null class leaves
/// the slot's previous class word untouched.</summary>
public readonly record struct VelocityAccumulator(byte Type, int? DeactivationClass, float GravityFactor,
    Vector3 Linear, Vector3 Angular, Vector4 Inverse, Matrix4x4 WorldToCore, Vector3 Center)
{
    public static VelocityAccumulator Fixed => new(1, null, 0, default, default, default, Matrix4x4.Identity, default);
}

/// <summary>Final velocities at +10/+20 and independent integration
/// velocities at +40/+50. Angular values use the accumulator's axes.</summary>
public readonly record struct SolverVelocities(Vector3 Linear, Vector3 Angular, Vector3 SumLinear, Vector3 SumAngular);

/// <summary>B88CF1 and B89270 boundaries of a constrained island.
/// Supply the intervening solver's results for WriteBack.</summary>
public readonly record struct SolverMotion(FreeMotion Damped, VelocityAccumulator? Accumulator)
{
    public static SolverMotion Prepare(FreeMotion body, FreeMotionSettings settings, PhysicsSubstep step,
        float inverseMass, byte deactivationClass)
    {
        if (body.Frame.Sweep is not { } sweep || !(step.Duration > 0) || settings.Type > MOTION_CHARACTER)
            throw new ArgumentException("Expected a motion with a sweep and a positive step.");
        // Type 1 advances the cursor without initializing its slot.
        if (settings.Type == MOTION_DYNAMIC) return new(body, null);
        if (settings.Type == MOTION_FIXED) return new(body, VelocityAccumulator.Fixed);
        if (settings.Type == MOTION_KEYFRAMED)
            return new(body, VelocityAccumulator.Fixed with { Linear = body.Linear, Angular = body.Angular,
                Center = sweep.End, GravityFactor = settings.GravityFactor });

        var damped = body with
        {
            Linear = body.Linear * Math.Max(0, 1 - settings.LinearDamping * step.Duration),
            Angular = body.Angular * Math.Max(0, 1 - settings.AngularDamping * step.Duration)
        };
        float t = (step.Start - sweep.BaseTime) * sweep.InverseDelta;
        var center = sweep.Start * (1-t) + sweep.End * t;
        var axes = Matrix4x4.Identity;
        var angular = damped.Angular;
        if (settings.Type is MOTION_INVALID or MOTION_BOX_INERTIA or MOTION_THIN_BOX_INERTIA)
        {
            var basis = body.Frame.Current;
            basis.Translation = default;
            axes = Matrix4x4.Transpose(basis);
            angular = MovementArbiter.Rotate(angular, axes);
        }
        return new(damped, new VelocityAccumulator(settings.Type == MOTION_CHARACTER ? (byte)2 : (byte)0, deactivationClass,
            settings.GravityFactor, damped.Linear, angular, new(settings.InverseInertia, inverseMass), axes, center));
    }

    public (FreeMotion Next, int Inactive) WriteBack(FreeMotionSettings settings, PhysicsSubstep step,
        PhysicsSelection selection, SolverVelocities solved)
    {
        if (Damped.Frame.Sweep is not { } sweep || !(step.Duration > 0) || settings.Type > MOTION_CHARACTER ||
            !(settings.MaxLinear >= 0 && settings.MaxAngular >= 0 && settings.TimeFactor >= 0))
            throw new ArgumentException("Expected a valid motion and a positive step.");
        var moved = Damped;
        var linear = Damped.Linear;
        var angular = Damped.Angular;
        if (settings.Type is not (MOTION_DYNAMIC or MOTION_FIXED))
        {
            var sumLinear = linear;
            var sumAngular = angular;
            if (settings.Type != MOTION_KEYFRAMED)
            {
                linear = solved.Linear;
                angular = solved.Angular;
                sumLinear = solved.SumLinear;
                sumAngular = solved.SumAngular;
                if (settings.Type is MOTION_INVALID or MOTION_BOX_INERTIA or MOTION_THIN_BOX_INERTIA)
                {
                    angular = MovementArbiter.Rotate(angular, Damped.Frame.Current);
                    sumAngular = MovementArbiter.Rotate(sumAngular, Damped.Frame.Current);
                }
            }
            moved = Damped.Integrate(sweep, settings, step, sumLinear, sumAngular);
            if (settings.Type == MOTION_THIN_BOX_INERTIA)
            {
                var inv = settings.InverseInertia;
                if (!(inv.X > 0 && inv.Y > 0 && inv.Z > 0))
                    throw new ArgumentException("Expected positive local inverse inertia.");
                var momentum = MovementArbiter.Rotate(solved.Angular * RagdollMapper.InverseScale(inv), Damped.Frame.Current);
                angular = FreeMotion.InertialProduct(momentum, moved.Frame.Current, inv);
            }
        }
        moved = moved with { Linear = FreeMotion.Limit(linear, settings.MaxLinear),
            Angular = FreeMotion.Limit(angular, settings.MaxAngular) };
        return moved.UpdateHistory(settings, selection);
    }
}
