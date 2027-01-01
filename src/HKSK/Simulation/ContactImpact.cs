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
    /// <summary>Second body's factors or center shift. Omit for identity.</summary>
    public Vector4? Second { get; init; }
    internal Vector3 SurfaceVelocity(Vector3 normal)
    {
        Vector3 v = new(Value.X,Value.Y,Value.Z);
        // B708F7 multiplies the dot by the supplied velocity, not by the normal.
        return v - v*RagdollMapper.Dot(normal,v);
    }

    internal Vector3 CenterOffset(bool second, Matrix4x4 frame) =>
        Rotate((second ? Second.GetValueOrDefault() : Value).AsVector3(),frame);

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
    public Matrix4x4 SecondFrame { get; init; } = Matrix4x4.Identity;
    internal bool Ignored => Chain is [{ Atom: ImpactAtom.Ignore }, ..];
}

public readonly record struct ImpactVelocity(Vector3 Linear, Vector3 Angular, Vector3 CoreAngular);

/// <summary>B8AC70 response before constraint compilation. Impulse is in
/// contact coordinates (normal, two tangents). Angular is in world axes,
/// CoreAngular in accumulator axes.</summary>
public readonly partial record struct ContactImpact(Vector3 Impulse, bool Sliding, Vector3 Linear,
    Vector3 Angular, Vector3 CoreAngular)
{
    /// <summary>B8D634 requests one immediate report if any stage
    /// exceeded the cap, even if a later stage reduced the impulse.</summary>
    public bool Breached { get; init; }
    /// <summary>C27D21 returned before applying an impulse. The manager
    /// still evaluates both mixed speeds and selects bodies.</summary>
    public bool Skipped { get; init; }
    /// <summary>Residual linear velocity written to accumulator zero,
    /// not to the fixed body, after unwinding the modifier chain.</summary>
    public Vector3 FixedLinear => Second.Linear;
    public ImpactVelocity Second { get; init; }

    // C27690 forms the three angular Jacobians and their inertia products
    // separately for each side, then adds their contributions in body order.
    private readonly record struct Side(Vector3 X, Vector3 Y, Vector3 Z, Vector3 Dx, Vector3 Dy, Vector3 Dz,
        Vector3 Linear, Vector3 Omega, Vector3 Saved, float InverseMass)
    {
        public Vector3 Project(Vector3 w) => new(Dot(w,X),Dot(w,Y),Dot(w,Z));
        public Vector3 Change(Vector3 impulse) => (Dx*impulse.X+Dy*impulse.Y)+Dz*impulse.Z;

        public static Side Prepare(VelocityAccumulator a, ContactNormal point, Vector3 u, Vector3 v,
            ImpactModifiers? modifiers, bool second, bool worldAngular = false)
        {
            var arm = point.Position-a.Center;
            var world = Matrix4x4.Transpose(a.WorldToCore);
            var omega = worldAngular ? a.Angular : Rotate(a.Angular,world);
            var inverse = a.Inverse;
            var scaled = Matrix4x4.CreateScale(inverse.X,inverse.Y,inverse.Z);
            var inertia = Append(Append(world,scaled),a.WorldToCore);
            var linear = a.Linear;
            Vector3 saved = default;
            if (modifiers != null)
            {
                var frame = second ? modifiers.SecondFrame : modifiers.BodyFrame;
                foreach (var m in modifiers.Chain)
                {
                    switch (m.Atom)
                    {
                        case ImpactAtom.Soft:
                            // B704C9 uses one global snapshot, even for nested soft atoms.
                            saved = linear;
                            break;
                        case ImpactAtom.Mass:
                            if (second && m.Second == null) break;
                            var scale = second ? m with { Value = m.Second!.Value } : m;
                            inertia = scale.ScaleInertia(inertia,frame);
                            inverse.W *= scale.Value.W;
                            break;
                        case ImpactAtom.Surface:
                            if (second) linear += m.SurfaceVelocity(point.Normal);
                            break;
                        case ImpactAtom.Ignore:
                            // B8D564 tests only the chain head.
                            break;
                        case ImpactAtom.Center:
                            var offset = m.CenterOffset(second,frame);
                            arm -= offset;
                            linear -= Cross(offset,omega);
                            break;
                        default: throw new NotSupportedException($"Unknown impact atom {m.Atom}.");
                    }
                }
            }
            var x = Cross(arm,point.Normal);
            var y = Cross(arm,u);
            var z = Cross(arm,v);
            return new(x,y,z,Rotate(x,inertia),Rotate(y,inertia),Rotate(z,inertia),linear,omega,saved,inverse.W);
        }

        public ImpactVelocity Finish(Vector3 linear, Vector3 angular, Vector3 normal, Matrix4x4 basis,
            ImpactModifiers? modifiers, bool second)
        {
            // B8D110 unwinds in reverse, after the impulse has been recorded.
            if (modifiers != null)
            {
                var frame = second ? modifiers.SecondFrame : modifiers.BodyFrame;
                for (int i = modifiers.Chain.Length-1; i >= 0; i--)
                {
                    var m = modifiers.Chain[i];
                    switch (m.Atom)
                    {
                        case ImpactAtom.Soft:
                            float f = m.Value.X;
                            linear = Saved*(1-f) + linear*f;
                            angular = Omega*(1-f) + angular*f;
                            break;
                        case ImpactAtom.Surface:
                            if (second) linear -= m.SurfaceVelocity(normal);
                            break;
                        case ImpactAtom.Center:
                            var offset = m.CenterOffset(second,frame);
                            linear += Cross(offset,angular);
                            break;
                    }
                }
            }
            return new(linear,angular,Rotate(angular,basis));
        }
    }

    /// <summary>C27690 and C27CE0 for a dynamic accumulator against
    /// a stationary fixed body. Use the decoded
    /// properties byte for ImpulseLimit; zero code means null.</summary>
    public static ContactImpact Solve(VelocityAccumulator a, ContactNormal point, float speed, byte restitution,
        ImpactModifiers? modifiers = null) => SolvePair(a,VelocityAccumulator.Fixed,point,speed,restitution,modifiers);

    /// <summary>Apply opposite impulses to two dynamic accumulators or
    /// to a dynamic first body and the fixed accumulator.</summary>
    public static ContactImpact SolvePair(VelocityAccumulator a, VelocityAccumulator b, ContactNormal point,
        float speed, byte restitution, ImpactModifiers? modifiers = null)
    {
        if (a.Type != 0 || b.Type != 0 && b != VelocityAccumulator.Fixed ||
            point.Disabled || modifiers is { Ignored: true } || point.ImpulseLimit is <= 0 ||
            !(speed < 0 && point.Coefficient >= 0) || restitution <= 38)
            throw new ArgumentException("Expected a high-restitution impact on a dynamic body.");
        if (modifiers?.Chain.Length > 16) throw new NotSupportedException("External modifier stack.");
        return SolveCore(a,b,point,speed,restitution,modifiers,null,out _,out _);
    }

    private static ContactImpact SolveCore(VelocityAccumulator a, VelocityAccumulator b, ContactNormal point,
        float speed, byte restitution, ImpactModifiers? modifiers, float? rotation, out Side first, out Side second)
    {
        var n = point.Normal;
        var u = ProxyCapsule.Perpendicular(n);
        u *= ReciprocalRoot(Dot(u,u));
        var v = Cross(n,u);
        first = Side.Prepare(a,point,u,v,modifiers,false,rotation.HasValue);
        second = Side.Prepare(b,point,u,v,modifiers,true,rotation.HasValue);
        float mass = first.InverseMass + second.InverseMass;
        var col0 = new Vector3(mass,0,0) + first.Project(first.Dx) + second.Project(second.Dx);
        var col1 = new Vector3(0,mass,0) + first.Project(first.Dy) + second.Project(second.Dy);
        var col2 = new Vector3(0,0,mass) + first.Project(first.Dz) + second.Project(second.Dz);
        var adj = Cross(col1,col2);
        float invDet = 1f/MathF.Max(1e-33f,Dot(col0,adj));
        var delta = first.Linear - second.Linear;
        var relative = first.Project(first.Omega) - second.Project(second.Omega) +
            new Vector3(Dot(n,delta),Dot(u,delta),Dot(v,delta));
        // C27D47 tests the supplied speed against the correction only
        // when actual speed is strictly greater. Equality still solves.
        float correction = rotation.HasValue ? .1f : 0;
        if (relative.X > speed && speed >= correction)
        {
            var unchanged = first.Finish(first.Linear,first.Omega,n,a.WorldToCore,modifiers,false);
            return new(default,false,unchanged.Linear,unchanged.Angular,unchanged.CoreAngular)
            {
                Skipped = true, Second = second.Finish(second.Linear,second.Omega,n,b.WorldToCore,modifiers,true)
            };
        }
        float approach = -MathF.Min(relative.X,speed);
        float bounce = approach*(restitution*(1f/128));
        var rhs = new Vector3(approach+(bounce+correction),-relative.Y,-relative.Z);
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
            if (rotation is float gain)
            {
                // C27F98: limit residual slip by the original tangent
                // speed before rotating the response into the normal.
                residual -= col0*extra;
                float slip = residual.Y*residual.Y+residual.Z*residual.Z;
                float original = rhs.Y*rhs.Y+rhs.Z*rhs.Z;
                normal += MathF.Sqrt(MathF.Min(slip,original))*normalMass*gain;
            }
            if (normal > cap)
            {
                normal = cap;
                breached = true;
            }
            impulse = new(normal,t,s);
        }
        var force = (n*impulse.X+u*impulse.Y)+v*impulse.Z;
        var left = first.Finish(first.Linear+force*first.InverseMass,first.Omega+first.Change(impulse),
            n,a.WorldToCore,modifiers,false);
        var right = second.Finish(second.Linear-force*second.InverseMass,second.Omega-second.Change(impulse),
            n,b.WorldToCore,modifiers,true);
        return new(impulse,sliding,left.Linear,left.Angular,left.CoreAngular) { Breached = breached, Second = right };
    }
}
