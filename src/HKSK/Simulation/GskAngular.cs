using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.MovementArbiter;

namespace HKSK.Simulation;

internal sealed partial class GskCast
{
    // C9AE20: track the capsule endpoints against the current box
    // feature when angular travel dominates the linear closing speed.
    private float AngularLimit(float start, Vector3 boxNormal, Vector3 boxPoint, float closing)
    {
        float x = a.Angle*a.Fraction(step.Duration), y = b.Angle*b.Fraction(step.Duration);
        float acceleration = x*a.Radius*x+y*b.Radius*y;
        float inverse = 1/(acceleration+1.1920929e-7f);
        float time = start, previous = start, earliest = 1;
        Span<Vector3> active = [capsule.Start,capsule.End];
        Span<float> prior = stackalloc float[2];
        int count = 2;
        while (count > 0 && time <= earliest)
        {
            var (frame,other) = Frames(time);
            var relative = CapsuleBoxCache.Relative(frame,other);
            var axis = Rotate(boxNormal,relative);
            var origin = ProxyStep.Raised(relative,boxPoint,0);
            var inverseFrame = Matrix4x4.Transpose(frame);
            var omegaA = Rotate(wa,inverseFrame);
            var omegaB = Rotate(wb,inverseFrame);
            var motion = Rotate(travel,inverseFrame);
            var center = ProxyStep.Raised(relative,b.Sweep.LocalCenter,0);
            float leftTime = 1-time, next = 1;
            int keep = 0;
            for (int i = 0; i < count; i++)
            {
                var vertex = active[i];
                float distance = Distance(axis,vertex-origin);
                if (distance > limits.Target+leftTime*closing) continue;
                var velocity = Cross(omegaA,vertex-a.Sweep.LocalCenter)-motion-Cross(omegaB,vertex-center);
                float speed = Dot(velocity,axis);
                if (distance-limits.Target+speed*leftTime > leftTime*.5f*leftTime*acceleration) continue;
                if (distance < limits.Target)
                {
                    if (time == start) return time;
                    earliest = Math.Min(earliest,RefineAngular(vertex,boxNormal,boxPoint,previous,prior[i],time,distance));
                    continue;
                }
                active[keep] = vertex;
                prior[keep++] = distance;
                float square = (distance-limits.Minimum)*2*inverse;
                if (square > leftTime*leftTime) continue;
                float dt = MathF.Sqrt(square);
                if (speed >= 0) dt += inverse*speed*2;
                else dt = Math.Max(dt,-(inverse*speed));
                if (dt > leftTime) continue;
                dt += MathF.Sqrt((limits.Target-limits.Minimum)*2*inverse);
                next = Math.Min(next,time+Math.Max(dt,minStep));
            }
            if (next == time)
            {
                if (time >= earliest) break;
                throw new InvalidDataException("Stalled angular sweep.");
            }
            (previous,time,count) = (time,next,keep);
        }
        return earliest;
    }

    private float Distance(Vector3 axis, Vector3 delta) =>
        (axis.Z*delta.Z-(left.Radius+right.Radius))+(axis.Y*delta.Y+axis.X*delta.X);

    private float RefineAngular(Vector3 vertex, Vector3 normal, Vector3 point, float lo, float d0, float hi, float d1)
    {
        float time = lo;
        for (int i = 0; i < 10 && d0 > limits.Target && d1-d0 <= -epsilon*.25f; i++)
        {
            float t = (limits.Target-d0)/(d1-d0);
            if (i%2 == 0) t = Math.Clamp(t,.1f,.9f);
            time = (1-t)*lo+t*hi;
            var (frame,other) = Frames(time);
            var relative = CapsuleBoxCache.Relative(frame,other);
            float d = Distance(Rotate(normal,relative),vertex-ProxyStep.Raised(relative,point,0));
            if (Math.Abs(d-limits.Target) < epsilon*.25f) break;
            if (d < limits.Target) (hi,d1) = (time,d);
            else (lo,d0) = (time,d);
        }
        return time;
    }
}
