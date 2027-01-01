using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.MovementArbiter;

namespace HKSK.Simulation;

/// <summary>B8AC70 response before constraint compilation. Impulse is in
/// contact coordinates (normal, two tangents). Angular is in world axes,
/// CoreAngular in accumulator axes.</summary>
public readonly record struct ContactImpact(Vector3 Impulse, bool Sliding, Vector3 Linear,
    Vector3 Angular, Vector3 CoreAngular)
{
    /// <summary>B8D634 requests one immediate report if any stage
    /// exceeded the cap, even if a later stage reduced the impulse.</summary>
    public bool Breached { get; init; }

    /// <summary>C27690 and C27CE0 for a dynamic accumulator against
    /// a stationary fixed body, without modifiers. Use the decoded
    /// properties byte for ImpulseLimit; zero code means null.</summary>
    public static ContactImpact Solve(VelocityAccumulator a, ContactNormal point, float speed, byte restitution)
    {
        if (a.Type != 0 || point.Disabled || point.ImpulseLimit is <= 0 ||
            !(speed < 0 && point.Coefficient >= 0) || restitution <= 38)
            throw new ArgumentException("Expected a high-restitution impact on a dynamic body.");
        var n = point.Normal;
        var u = ProxyCapsule.Perpendicular(n);
        u *= ReciprocalRoot(Dot(u,u));
        var v = Cross(n,u);
        var arm = point.Position-a.Center;
        var x = Cross(arm,n);
        var y = Cross(arm,u);
        var z = Cross(arm,v);
        var basis = a.WorldToCore;
        var world = Matrix4x4.Transpose(basis);
        var omega = Rotate(a.Angular,world);
        var inverse = a.Inverse;
        // AAADD0 then AAAE50: form the world inverse inertia before
        // multiplying by the three angular Jacobians.
        var scaled = Matrix4x4.CreateScale(inverse.X,inverse.Y,inverse.Z);
        var inertia = Append(Append(world,scaled),basis);
        var dx = Rotate(x,inertia);
        var dy = Rotate(y,inertia);
        var dz = Rotate(z,inertia);
        Vector3 Project(Vector3 w) => new(Dot(w,x),Dot(w,y),Dot(w,z));
        var col0 = Project(dx) + new Vector3(inverse.W,0,0);
        var col1 = Project(dy) + new Vector3(0,inverse.W,0);
        var col2 = Project(dz) + new Vector3(0,0,inverse.W);
        var adj = Cross(col1,col2);
        float invDet = 1f/MathF.Max(1e-33f,Dot(col0,adj));
        var relative = Project(omega) + new Vector3(Dot(n,a.Linear),Dot(u,a.Linear),Dot(v,a.Linear));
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
        var linear = a.Linear + ((n*impulse.X+u*impulse.Y)+v*impulse.Z)*inverse.W;
        var angular = omega + ((dx*impulse.X+dy*impulse.Y)+dz*impulse.Z);
        return new(impulse,sliding,linear,angular,Rotate(angular,basis)) { Breached = breached };
    }
}
