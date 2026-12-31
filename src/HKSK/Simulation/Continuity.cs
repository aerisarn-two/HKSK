using System.Numerics;

namespace HKSK.Simulation;

public readonly record struct Peak(float Value, int Frame);

/// <summary>Peaks at the arriving frame. Distances use asset units, angles radians.</summary>
public sealed class JointPeaks
{
    public Peak LocalStep { get; private set; }
    public Peak ModelStep { get; private set; }
    public Peak WorldStep { get; private set; }
    public Peak AngularSpeed { get; private set; }
    public Peak AngularAcceleration { get; private set; }
    public Peak WorldSpeed { get; private set; }
    public Peak WorldAcceleration { get; private set; }
    public Peak LowTravelXY { get; private set; }
    public int LowSteps { get; private set; }
    public float MinimumZ { get; private set; } = float.PositiveInfinity;
    private Vector3 velocity, spin;
    private float lastDt;

    internal void Measure(int bone, int frame, PoseFrame a, PoseFrame b, float? contactZ)
    {
        Peak Max(Peak p, float v) => !float.IsFinite(v) ? throw new InvalidDataException("Nonfinite pose.") :
            v > p.Value ? new(v, frame) : p;
        float dt = (float)(b.Time - a.Time);
        var from = a.World(bone);
        var to = b.World(bone);
        var move = to - from;
        MinimumZ = Math.Min(MinimumZ, Math.Min(from.Z, to.Z));
        if (from.Z <= contactZ && to.Z <= contactZ)
        {
            LowSteps++;
            LowTravelXY = Max(LowTravelXY, new Vector2(move.X, move.Y).Length());
        }
        LocalStep = Max(LocalStep, Vector3.Distance(a.Local[bone].Translation, b.Local[bone].Translation));
        ModelStep = Max(ModelStep, Vector3.Distance(a.Model[bone].Translation, b.Model[bone].Translation));
        WorldStep = Max(WorldStep, move.Length());
        var v = move / dt;
        // Quaternion log of the short rotation, in the parent's basis.
        var q = b.Local[bone].Rotation * Quaternion.Conjugate(a.Local[bone].Rotation);
        var xyz = new Vector3(q.X, q.Y, q.Z) * (q.W < 0 ? -1 : 1);
        float len = xyz.Length();
        var omega = xyz * (len > 1e-8f ? 2 * MathF.Atan2(len, Math.Abs(q.W)) / len : 2) / dt;
        WorldSpeed = Max(WorldSpeed, v.Length());
        AngularSpeed = Max(AngularSpeed, omega.Length());
        if (lastDt > 0)
        {
            WorldAcceleration = Max(WorldAcceleration, (v - velocity).Length() * 2 / (dt + lastDt));
            AngularAcceleration = Max(AngularAcceleration, (omega - spin).Length() * 2 / (dt + lastDt));
        }
        velocity = v;
        spin = omega;
        lastDt = dt;
    }
}

/// <summary>Streaming full-rig measurements. Low travel is a bone proxy, not skin slip.</summary>
public sealed class Continuity(PoseFrame first, float? contactZ = null)
{
    private PoseFrame previous = first;
    public JointPeaks[] Bones { get; } = first.Local.Select(_ => new JointPeaks()).ToArray();
    public int Steps { get; private set; }
    public void Add(PoseFrame next)
    {
        if (next.Local.Length != Bones.Length || next.Time <= previous.Time)
            throw new ArgumentException("Expected another step of the same rig.");
        Steps++;
        for (int i = 0; i < Bones.Length; i++)
            Bones[i].Measure(i, Steps, previous, next, contactZ);
        previous = next;
    }

    /// <summary>
    /// Candidate touchdowns: first downward crossing of a supplied plane per
    /// support bone, interpolated across the loop seam too. Reject ambiguous
    /// limbs rather than silently labeling a secondary dip as a new phase.
    /// </summary>
    public static SyncPoint[] Touchdowns(MotionClip clip, IReadOnlyList<int> bones, float z, int samples)
        => Touchdowns(clip, bones.Select(i => clip.Rig.Bones[i].Name).ToArray(),
            (pose, i) => pose.World(bones[i]).Z, z, samples);

    /// <summary>Find first contact for each support, using a supplied height such as the lowest skin vertex.</summary>
    public static SyncPoint[] Touchdowns(MotionClip clip, IReadOnlyList<string> supports,
        Func<PoseFrame, int, float> height, float z, int samples)
    {
        if (!clip.Loop || samples < 2 || !float.IsFinite(z)) throw new ArgumentException("Invalid contact scan.");
        var player = new MotionPlayer(clip, 0);
        double step = clip.Duration / samples;
        var heights = new float[samples, supports.Count];
        for (int j = 0; j < samples; j++)
        {
            var pose = j == 0 ? player.Snapshot() : player.Step(step / clip.Rate);
            if (clip.Spline != null || clip.TrackCount < clip.Rig.Count) pose = pose.Publish(clip.Rig);
            for (int i = 0; i < supports.Count; i++)
            {
                heights[j, i] = height(pose, i);
                if (!float.IsFinite(heights[j, i])) throw new InvalidDataException("Nonfinite support.");
            }
        }
        List<SyncPoint> markers = [];
        for (int i = 0; i < supports.Count; i++)
        {
            string name = supports[i];
            int before = markers.Count;
            for (int j = 0; j < samples; j++)
            {
                float a = heights[j, i], b = heights[(j + 1) % samples, i];
                if (a > z && b <= z)
                    markers.Add(new(name, ((j + (a - z) / (double)(a - b)) * step) % clip.Duration));
            }
            if (markers.Count != before + 1)
                throw new InvalidDataException($"{clip.Name}: {name} has {markers.Count - before} touchdowns at Z={z}.");
        }
        return PhaseMap.Validate(clip.Duration, markers.OrderBy(p => p.Time));
    }
}
