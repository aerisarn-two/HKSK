using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.MovementArbiter;

namespace HKSK.Simulation;

/// <summary>Impact-stage modifier atoms in constraint chain order.
/// Soft uses X, Mass uses local inertia XYZ and inverse mass W,
/// Surface uses world XYZ and Center uses body-local XYZ.</summary>
public enum ImpactAtom { Soft = 26, Mass = 27, Surface = 29, Ignore = 30, Center = 31 }
public readonly record struct ImpactModifier(ImpactAtom Atom, Vector4 Value)
{
    internal Vector3 Offset(Vector3 normal, Matrix4x4 frame)
    {
        Vector3 v = new(Value.X,Value.Y,Value.Z);
        // B708F7 multiplies the dot by the supplied velocity, not by the normal.
        return Atom == ImpactAtom.Surface ? v - v*RagdollMapper.Dot(normal,v) : Rotate(v,frame);
    }

    internal Matrix4x4 ScaleInertia(Matrix4x4 inertia, Matrix4x4 frame)
    {
        if (Value.X == Value.Y && Value.Y == Value.Z)
            return Matrix4x4.Multiply(inertia,Value.X);
        // B70632..B70697: retain off-diagonal terms from the frame change.
        var transpose = Matrix4x4.Transpose(frame);
        var local = Append(Append(transpose,inertia),frame);
        local.M11 *= Value.X;
        local.M22 *= Value.Y;
        local.M33 *= Value.Z;
        return Append(frame,Append(local,transpose));
    }
}

/// <summary>Body rotation at +170, distinct from the accumulator basis.
/// This describes the immediate response only, not the later schema.</summary>
public sealed record ImpactModifiers(Matrix4x4 BodyFrame, params ImpactModifier[] Chain)
{
    internal bool Ignored => Chain is [{ Atom: ImpactAtom.Ignore }, ..];
}

/// <summary>B8AC70 response before constraint compilation. Impulse is in
/// contact coordinates (normal, two tangents). Angular is in world axes,
/// CoreAngular in accumulator axes.</summary>
public readonly record struct ContactImpact(Vector3 Impulse, bool Sliding, Vector3 Linear,
    Vector3 Angular, Vector3 CoreAngular)
{
    /// <summary>B8D634 requests one immediate report if any stage
    /// exceeded the cap, even if a later stage reduced the impulse.</summary>
    public bool Breached { get; init; }
    /// <summary>Residual linear velocity written to accumulator zero,
    /// not to the fixed body, after unwinding the modifier chain.</summary>
    public Vector3 FixedLinear { get; init; }

    /// <summary>C27690 and C27CE0 for a dynamic accumulator against
    /// a stationary fixed body. Use the decoded
    /// properties byte for ImpulseLimit; zero code means null.</summary>
    public static ContactImpact Solve(VelocityAccumulator a, ContactNormal point, float speed, byte restitution,
        ImpactModifiers? modifiers = null)
    {
        if (a.Type != 0 || point.Disabled || modifiers is { Ignored: true } || point.ImpulseLimit is <= 0 ||
            !(speed < 0 && point.Coefficient >= 0) || restitution <= 38)
            throw new ArgumentException("Expected a high-restitution impact on a dynamic body.");
        var n = point.Normal;
        var u = ProxyCapsule.Perpendicular(n);
        u *= ReciprocalRoot(Dot(u,u));
        var v = Cross(n,u);
        var arm = point.Position-a.Center;
        var basis = a.WorldToCore;
        var world = Matrix4x4.Transpose(basis);
        var omega = Rotate(a.Angular,world);
        var inverse = a.Inverse;
        // AAADD0 then AAAE50: form the world inverse inertia before
        // multiplying by the three angular Jacobians.
        var scaled = Matrix4x4.CreateScale(inverse.X,inverse.Y,inverse.Z);
        var inertia = Append(Append(world,scaled),basis);
        var linear = a.Linear;
        Vector3 fixedLinear = default, saved = default, savedFixed = default;
        if (modifiers != null)
        {
            if (modifiers.Chain.Length > 16) throw new NotSupportedException("External modifier stack.");
            foreach (var m in modifiers.Chain)
            {
                switch (m.Atom)
                {
                    case ImpactAtom.Soft:
                        // B704C9 uses one global snapshot, even for nested soft atoms.
                        saved = linear;
                        savedFixed = fixedLinear;
                        break;
                    case ImpactAtom.Mass:
                        inertia = m.ScaleInertia(inertia,modifiers.BodyFrame);
                        inverse.W *= m.Value.W;
                        break;
                    case ImpactAtom.Surface:
                        fixedLinear += m.Offset(n,modifiers.BodyFrame);
                        break;
                    case ImpactAtom.Ignore:
                        // B8D564 tests only the chain head.
                        break;
                    case ImpactAtom.Center:
                        var offset = m.Offset(n,modifiers.BodyFrame);
                        arm -= offset;
                        linear -= Cross(offset,omega);
                        break;
                    default: throw new NotSupportedException($"Unknown impact atom {m.Atom}.");
                }
            }
        }
        var x = Cross(arm,n);
        var y = Cross(arm,u);
        var z = Cross(arm,v);
        var dx = Rotate(x,inertia);
        var dy = Rotate(y,inertia);
        var dz = Rotate(z,inertia);
        Vector3 Project(Vector3 w) => new(Dot(w,x),Dot(w,y),Dot(w,z));
        var col0 = Project(dx) + new Vector3(inverse.W,0,0);
        var col1 = Project(dy) + new Vector3(0,inverse.W,0);
        var col2 = Project(dz) + new Vector3(0,0,inverse.W);
        var adj = Cross(col1,col2);
        float invDet = 1f/MathF.Max(1e-33f,Dot(col0,adj));
        var delta = linear - fixedLinear;
        var relative = Project(omega) + new Vector3(Dot(n,delta),Dot(u,delta),Dot(v,delta));
        float approach = -MathF.Min(relative.X,speed);
        float bounce = approach*(restitution*(1f/128));
        var rhs = new Vector3(approach+bounce,-relative.Y,-relative.Z);
        var impulse = (adj*invDet*rhs.X + Cross(col2,col0)*invDet*rhs.Y) + Cross(col0,col1)*invDet*rhs.Z;
        float cap = point.ImpulseLimit ?? 3.40282e38f;
        bool breached = impulse.X > cap;
        // C27DF3 scales all three components before the cone test.
        if (breached) impulse *= cap/impulse.X;
        float mu = point.Coefficient;
        bool sliding = impulse.Y*impulse.Y + impulse.Z*impulse.Z > (mu*mu)*(impulse.X*impulse.X) ||
            impulse.X < 0;
        if (sliding)
        {
            // C27E45: solve the normal first, limit the residual tangent
            // pair, then add only positive normal correction.
            float normalMass = 1f/MathF.Max(1e-11f,col0.X);
            float tangentMass = 1f/MathF.Max(1e-22f,col2.Z*col1.Y-col2.Y*col1.Z);
            float normal = rhs.X*normalMass;
            if (normal > cap)
            {
                normal = cap;
                breached = true;
            }
            var residual = rhs-col0*normal;
            float t = (residual.Y*col2.Z-residual.Z*col2.Y)*tangentMass;
            float s = (residual.Z*col1.Y-residual.Y*col2.Y)*tangentMass;
            float square = t*t+s*s, limit = normal*mu;
            if (square > limit*limit)
            {
                float fraction = MathF.Sqrt((limit*limit)/square);
                t *= fraction;
                s *= fraction;
            }
            residual = (residual-col1*t)-col2*s;
            float extra = MathF.Max(0,(residual.X-bounce)*normalMass);
            if (normal+extra > cap)
            {
                extra = cap-normal;
                breached = true;
            }
            normal += extra;
            if (normal > cap)
            {
                normal = cap;
                breached = true;
            }
            impulse = new(normal,t,s);
        }
        linear += ((n*impulse.X+u*impulse.Y)+v*impulse.Z)*inverse.W;
        var angular = omega + ((dx*impulse.X+dy*impulse.Y)+dz*impulse.Z);
        // B8D110 unwinds in reverse, after the impulse has been recorded.
        if (modifiers != null)
        {
            for (int i = modifiers.Chain.Length-1; i >= 0; i--)
            {
                var m = modifiers.Chain[i];
                switch (m.Atom)
                {
                    case ImpactAtom.Soft:
                        float f = m.Value.X;
                        linear = saved*(1-f) + linear*f;
                        angular = omega*(1-f) + angular*f;
                        fixedLinear = savedFixed*(1-f) + fixedLinear*f;
                        break;
                    case ImpactAtom.Surface:
                        fixedLinear -= m.Offset(n,modifiers.BodyFrame);
                        break;
                    case ImpactAtom.Center:
                        linear += Cross(m.Offset(n,modifiers.BodyFrame),angular);
                        break;
                }
            }
        }
        return new(impulse,sliding,linear,angular,Rotate(angular,basis)) { Breached = breached, FixedLinear = fixedLinear };
    }
}
