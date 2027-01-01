using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Havok-space center of mass, orientation and velocities.
/// The controller remembers target values, not the velocities it wrote.</summary>
public readonly record struct RigidMotion(Vector3 Center, Quaternion Rotation, Vector3 Linear, Vector3 Angular);

public readonly record struct HierarchyBody(Vector3 Origin, Vector3 LocalCenter, RigidMotion Motion);
public readonly record struct HierarchyWrite(int Body, Vector3 Linear, Vector3 Angular, float? Stress);
public sealed record HierarchyStep(BoneTransform[] World, RigidMotion[] History, HierarchyWrite[] Writes);

/// <summary>BF0FE0 / C452C0. Retain one instance per rigid controller.
/// Parents, controls and gains are in body order. Locals are in bone order.</summary>
public sealed class RagdollHierarchy
{
    private readonly int[] parents, mapping;
    private RigidMotion[]? history;
    public ReadOnlySpan<int> Parents => parents;
    public ReadOnlySpan<RigidMotion> History => history;

    /// <summary>BF0CD1 initial palette. Duration is a separate driver track.</summary>
    public static RigidDrive DefaultControl { get; } =
        new(.17f, 0, 1, .6f, .05f, 1.4f, 1.8f, .1f, .3f, .3f, .03f, .1f, 0);

    /// <summary>BF0BB0 constructs body parents from skeleton parents
    /// and seeds history immediately, before the first velocity update.</summary>
    public static RagdollHierarchy Create(ReadOnlySpan<int> boneParents, ReadOnlySpan<int> boneToBody,
        ReadOnlySpan<HierarchyBody> bodies)
    {
        if (boneParents.Length != boneToBody.Length || bodies.IsEmpty)
            throw new ArgumentException("Expected one mapping per bone and a nonempty body array.");
        var parents = new int[bodies.Length];
        Array.Fill(parents, -1);
        for (int i = 0; i < boneParents.Length; i++)
        {
            int p = boneParents[i];
            if (p < -1 || p >= i) throw new ArgumentException("Expected parent-first bones.");
            if (boneParents.Length == bodies.Length)
            {
                parents[i] = p;
                continue;
            }
            int body = boneToBody[i];
            if (body < 0) continue;
            if (body >= parents.Length) throw new ArgumentException("Body index out of range.");
            while (p >= 0 && boneToBody[p] < 0) p = boneParents[p];
            parents[body] = p < 0 ? -1 : boneToBody[p];
        }
        var result = new RagdollHierarchy(parents, boneToBody) { history = new RigidMotion[bodies.Length] };
        for (int i = 0; i < bodies.Length; i++) result.history[i] = bodies[i].Motion;
        return result;
    }

    public RagdollHierarchy(ReadOnlySpan<int> parents, ReadOnlySpan<int> boneToBody)
    {
        this.parents = parents.ToArray();
        mapping = boneToBody.ToArray();
        int n = parents.Length;
        if (n == 0 || this.parents.Where((p, i) => p < -1 || p >= i).Any() ||
            mapping.Length != n && (mapping.Any(i => i >= n) || mapping.Where(i => i >= 0).Distinct().Count() != n))
            throw new ArgumentException("Expected ordered body parents and complete target coverage.");
    }

    /// <summary>BF103C: no matching index array selects palette entry zero everywhere.</summary>
    public HierarchyStep Step(float delta, BoneTransform root, ReadOnlySpan<BoneTransform> locals,
        ReadOnlySpan<HierarchyBody> bodies) =>
        Step(delta, root, locals, bodies, Enumerable.Repeat(DefaultControl, parents.Length).ToArray());

    public HierarchyStep Step(float delta, BoneTransform root, ReadOnlySpan<BoneTransform> locals,
        ReadOnlySpan<HierarchyBody> bodies, ReadOnlySpan<RigidDrive?> controls,
        ReadOnlySpan<float> gains = default, bool reset = false)
    {
        int n = parents.Length;
        if (!(delta > 0 && float.IsFinite(delta)) || locals.Length != mapping.Length || bodies.Length != n ||
            controls.Length != n || !gains.IsEmpty && gains.Length != n)
            throw new ArgumentException("Expected a positive step and matching controller arrays.");
        // BF11DC bypasses the bone map entirely when the counts match.
        if (locals.Length != n)
        {
            var mapped = new BoneTransform[n];
            for (int i = 0; i < locals.Length; i++)
                if (mapping[i] >= 0) mapped[mapping[i]] = locals[i];
            locals = mapped;
        }
        bool initialize = reset || history == null;
        history ??= new RigidMotion[n];
        var world = new BoneTransform[n];
        List<HierarchyWrite> writes = [];
        float inverse = 1 / delta;
        for (int i = 0; i < n; i++)
        {
            var body = bodies[i];
            var current = body.Motion;
            if (initialize) history[i] = current;
            int parent = parents[i];
            // C45AF0 always propagates the unfiltered animation transform.
            var raw = world[i] = Compose(parent < 0 ? root : world[parent], locals[i]);
            if (controls[i] is not { } drive) continue;
            float gain = gains.IsEmpty ? 1 : gains[i];
            float hierarchy = drive.HierarchyGain * gain;
            var position = raw.Translation;
            var rotation = raw.Rotation;
            if (parent >= 0 && hierarchy > 0)
            {
                var p = bodies[parent];
                var attached = Compose(new(p.Origin, p.Motion.Rotation, Vector3.One), locals[i]);
                position = position * (1-hierarchy) + attached.Translation * hierarchy;
                rotation = MotionClip.Slerp(rotation, attached.Rotation, hierarchy);
            }
            var center = Rotate(body.LocalCenter, rotation) + position;
            var previous = history[i];
            var linear = (center - previous.Center) * inverse;
            var angular = Spin(previous.Rotation, rotation) * inverse;
            history[i] = new(center, rotation, linear, angular);
            var v = Adjust(current.Linear, previous.Linear, linear, (center-current.Center)*inverse,
                drive, gain, drive.PositionMaxLinearVelocity);
            var w = Adjust(current.Angular, previous.Angular, angular, Spin(current.Rotation, rotation)*inverse,
                drive, gain, drive.PositionMaxAngularVelocity);
            float snap = drive.SnapGain * gain;
            float? stress = null;
            if (snap != 0)
            {
                // Snap uses the raw animation, not the hierarchy-adjusted target.
                var absolute = Rotate(body.LocalCenter, raw.Rotation) + raw.Translation;
                v += Snap(((absolute-current.Center)*inverse-v)*snap, drive.SnapMaxLinearVelocity,
                    inverse*drive.SnapMaxLinearDistance*snap, out float a);
                w += Snap((Spin(current.Rotation, raw.Rotation)*inverse-w)*snap, drive.SnapMaxAngularVelocity,
                    inverse*drive.SnapMaxAngularDistance*snap, out float b);
                stress = a+b;
            }
            writes.Add(new(i, v, w, stress));
        }
        return new(world, history.ToArray(), writes.ToArray());
    }

    // C456AF uses twice the imaginary part, unlike B9A9C0's axis-angle.
    private static Vector3 Spin(Quaternion a, Quaternion b)
    {
        Vector3 u = new(a.X, a.Y, a.Z), v = new(b.X, b.Y, b.Z);
        var xyz = Cross(u, v) - u*b.W + v*a.W;
        return (xyz + xyz) * (float.IsNegative(MotionClip.Dot4(a, b)) ? -1 : 1);
    }

    private static Vector3 Adjust(Vector3 velocity, Vector3 previous, Vector3 target, Vector3 correction,
        RigidDrive drive, float gain, float limit)
    {
        velocity = velocity*(1-drive.VelocityDamping) + (target-previous)*(drive.AccelerationGain*gain);
        velocity += (target-velocity)*(drive.VelocityGain*gain);
        var error = (correction-velocity)*(drive.PositionGain*gain);
        float square = Dot(error, error);
        if (square > limit*limit) error *= limit / MathF.Sqrt(square);
        return velocity + error;
    }

    private static Vector3 Snap(Vector3 error, float max, float threshold, out float stress)
    {
        float square = Dot(error, error);
        stress = square / (max*max);
        if (square <= max*max) return error;
        return error * (square < threshold*threshold ? MathF.Sqrt(max*max/square) : max*threshold/square);
    }
}
