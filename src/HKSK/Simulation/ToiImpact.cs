using System.Numerics;
using HKX2;
using static HKX2.MotionType;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Motion and local inverse inertia XYZ / inverse mass W.
/// Keyframed and fixed motion have zero inverse components.</summary>
public readonly record struct ToiMotion(MotionType Type, FreeMotion Motion, Vector4 Inverse);

[Flags]
public enum ToiSelection { None = 0, First = 1, Second = 2 }

/// <summary>Manager +90. FirstSpeed uses the first sweep against the
/// second updated velocity. SecondSpeed uses the opposite combination.
/// Breached requests one type-2 report instead of selecting bodies.</summary>
public readonly record struct ToiImpact(ContactImpact Impact, float FirstSpeed, float SecondSpeed, ToiSelection Selected);

public readonly partial record struct ContactImpact
{
    /// <summary>B7DCF0 through B6F2F0. Apply the returned world velocities
    /// to the corresponding moving bodies. The old sweeps are still needed
    /// to decide which bodies to revisit.</summary>
    public static ToiImpact SolveToi(ToiEvent e, float rotation, ToiMotion a, ToiMotion b)
    {
        static bool Supported(ToiMotion body) => body.Type == MOTION_BOX_INERTIA ||
            body.Type is MOTION_KEYFRAMED or MOTION_FIXED && body.Inverse == default;
        if (a.Type != MOTION_BOX_INERTIA && b.Type != MOTION_BOX_INERTIA || !Supported(a) || !Supported(b) ||
            (e.Flags&8) != 0 || e.Pair.Head != null || !(float.IsFinite(e.Speed) && rotation >= 0 && float.IsFinite(rotation)))
            throw new NotSupportedException("Expected an enabled TOI on a box motion without modifiers.");

        VelocityAccumulator Input(ToiMotion body, out Vector3 sweepLinear, out Vector3 sweepAngular)
        {
            var m = body.Motion;
            var s = m.Frame.Sweep ?? throw new ArgumentException("Expected a physical sweep.");
            float t = (e.Time-s.BaseTime)*s.InverseDelta;
            var center = s.Start*(1-t)+s.End*t;
            sweepLinear = (s.End-s.Start)*s.InverseDelta;
            sweepAngular = m.Delta.AsVector3()*s.InverseDelta;
            var basis = m.Frame.Current;
            basis.Translation = default;
            // B69500 reads the current basis, not the interpolated one.
            // B8A96A reads world angular velocity without a round trip.
            return new(0,null,0,m.Linear,m.Angular,body.Inverse,Matrix4x4.Transpose(basis),center);
        }
        var left = Input(a,out var va,out var wa);
        var right = Input(b,out var vb,out var wb);
        var p = e.Properties.Span;
        var point = new ContactNormal(e.Position.AsVector3(),e.Normal.AsVector3(),e.Normal.W,
            ImpulseLimit:p[18] == 0 ? null : HavokByte.Decode(p[18]),Coefficient:HavokByte.Decode(p[16]));
        var hit = SolveCore(left,right,point,e.Speed,p[17],null,rotation,out var first,out var second);
        // C27AB0 sums the two angular terms before the projected linear difference.
        float x = Dot(first.X,wa)-Dot(second.X,hit.Second.Angular)+Dot(point.Normal,va-hit.Second.Linear);
        float y = Dot(first.X,hit.Angular)-Dot(second.X,wb)+Dot(point.Normal,hit.Linear-vb);
        var selected = hit.Breached ? ToiSelection.None :
            a.Type != MOTION_BOX_INERTIA ? ToiSelection.Second :
            b.Type != MOTION_BOX_INERTIA ? ToiSelection.First :
            x < 0 && y < 0 ? ToiSelection.First | ToiSelection.Second :
            x <= y ? ToiSelection.First : ToiSelection.Second;
        return new(hit,x,y,selected);
    }
}
