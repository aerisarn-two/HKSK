using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

public readonly record struct Cue(string Name, double Time, bool Once = false);

/// <summary>A dense clip bound to one skeleton. Clock times are in asset seconds.</summary>
public sealed class MotionClip
{
    public string Name { get; }
    public Skeleton Rig { get; }
    public SampledAnimation Animation { get; }
    public CacheSampler? Cache { get; }
    public AnimatedReference? Reference { get; }
    public bool Loop { get; }
    public double Start { get; }
    public double Rate { get; }
    public double Duration => Animation.Duration;
    public IReadOnlyList<SyncPoint> Points { get; }
    public IReadOnlyList<Cue> Cues { get; }

    public MotionClip(string name, Skeleton rig, SampledAnimation animation,
        bool loop = true, double start = 0, double rate = 1,
        IEnumerable<SyncPoint>? points = null, IEnumerable<Cue>? cues = null, CacheSampler? cache = null,
        AnimatedReference? reference = null)
    {
        Name = name;
        Rig = rig;
        Animation = animation;
        Cache = cache;
        Reference = reference;
        Loop = loop;
        Start = start;
        Rate = rate;
        Points = PhaseMap.Validate(Duration, points ?? []);
        // AE 59252 -> AEB420 -> AEA660: stable sort of resolved float times.
        Cues = (cues ?? []).OrderBy(c => (float)c.Time).ToArray();
        if (!(rate > 0 && double.IsFinite(rate) && start >= 0 && start <= Duration) ||
            Cues.Any(c => !(c.Time >= 0 && c.Time <= (c.Once ? float.MaxValue : Duration))))
            throw new InvalidDataException($"Invalid clock or cue in {name}.");
        if (rig.Count == 0 || animation.FrameCount < 1 || animation.TrackCount != rig.Count ||
            animation.Transforms.Length != (long)animation.FrameCount * rig.Count ||
            (animation.TrackToBone.Count != 0 && animation.TrackToBone.Count != rig.Count) ||
            !Enumerable.Range(0, rig.Count).Select(animation.BoneForTrack).Order().SequenceEqual(Enumerable.Range(0, rig.Count)))
            throw new InvalidDataException($"Expected one transform track per bone in {name}.");
        for (int i = 0; i < rig.Count; i++)
            if (rig.Bones[i].ParentIndex < -1 || rig.Bones[i].ParentIndex >= i)
                throw new InvalidDataException($"Expected parents before children in {rig.Name}.");
        foreach (var t in animation.Transforms)
            if (!float.IsFinite(t.Translation.LengthSquared() + t.Scale.LengthSquared()) ||
                !(t.Rotation.LengthSquared() is > 0.9f and < 1.1f))
                throw new InvalidDataException($"Invalid transform in {name}.");
    }

    internal double Local(double time) => Loop ? time - Math.Floor(time / Duration) * Duration :
        Math.Clamp(time, 0, Duration);

    internal void Sample(double time, BoneTransform[] pose, float weight, bool resolved = false)
    {
        float local = (float)(resolved ? time : Local(time));
        float key = local / Animation.Duration * (Animation.FrameCount - 1);
        int b = Math.Min((int)key + 1, Animation.FrameCount - 1), a = Math.Max(0, b - 1);
        float fraction = key - a;
        for (int i = 0; i < pose.Length; i++)
        {
            int bone = Animation.BoneForTrack(i);
            var first = Animation[a, i];
            var last = Animation[b, i];
            // C4A20D copies the final key verbatim, even its quaternion.
            var value = local >= Animation.Duration ? last : Interpolate(first, last, fraction);
            pose[bone] = weight == 1 ? value : Blend(pose[bone], value, weight);
        }
    }

    // C4AD4E–C4AE11. Even the first key goes through normalization.
    // One ULP here can move a mapped recovery anchor by several ULPs.
    private static BoneTransform Interpolate(BoneTransform first, BoneTransform last, float t)
    {
        var q = first.Rotation;
        var r = last.Rotation;
        float dot = (q.X*r.X + q.Z*r.Z) + (q.Y*r.Y + q.W*r.W);
        return new(first.Translation * (1 - t) + last.Translation * t,
            Unit(q * (1 - t) + r * (dot < 0 ? -t : t)),
            first.Scale * (1 - t) + last.Scale * t);
    }

    internal static Quaternion Unit(Quaternion q)
    {
        float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
        return square == 0 ? default : q * RagdollMapper.ReciprocalRoot(square);
    }

    /// <summary>AE 59257, resolved local time, precomputed delta, no prediction or retargeting.</summary>
    public GeneratorPose Generate(double time, BoneTransform world, BoneTransform delta, float scale = 1)
    {
        if (!double.IsFinite(time) || time < 0 || time > Duration || !(scale > 0 && float.IsFinite(scale)))
            throw new ArgumentOutOfRangeException();
        var pose = new BoneTransform[Rig.Count];
        Sample(time, pose, 1, resolved: true);
        if (scale != 1)
            for (int i = 0; i < pose.Length; i++)
                pose[i] = new(pose[i].Translation * scale, pose[i].Rotation,
                    i == 0 ? pose[i].Scale * scale : pose[i].Scale);
        return new(GeneratorBlend.Compose(world, delta), delta, pose);
    }

    /// <summary>Dense pose path, AE 64112: hemisphere correction and normalized linear interpolation.</summary>
    public static BoneTransform Blend(BoneTransform a, BoneTransform b, float t) =>
        new(a.Translation * (1 - t) + b.Translation * t,
            Quaternion.Lerp(a.Rotation, b.Rotation, t),
            a.Scale * (1 - t) + b.Scale * t);

    internal static Matrix4x4 Matrix(BoneTransform t) =>
        Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation) *
        Matrix4x4.CreateTranslation(t.Translation);

    private Matrix4x4 Root(double time)
    {
        var root = Animation.RootMotion;
        return Matrix4x4.CreateFromQuaternion(Cache?.Rotation((float)time) ?? root.RotationAt((float)time)) *
            Matrix4x4.CreateTranslation(Cache?.Translation((float)time) ?? root.TranslationAt((float)time));
    }

    // Delta in the previous root's coordinate system (row vectors). A
    // synchronized seek must never teleport the actor to the target origin.
    internal BoneTransform Delta(double from, double to)
    {
        if (Animation.RootMotion.IsEmpty || from == to) return BoneTransform.Identity;
        Matrix4x4.Invert(Root(Local(from)), out var inv);
        var m = Root(Local(to));
        if (Loop)
        {
            long wraps = checked((long)(Math.Floor(to / Duration) - Math.Floor(from / Duration)));
            if (wraps > 0)
            {
                Matrix4x4.Invert(Root(0), out var origin);
                var cycle = origin * Root(Duration);
                for (; wraps > 0; wraps >>= 1, cycle *= cycle)
                    if ((wraps & 1) != 0) m *= cycle;
            }
        }
        m *= inv;
        return new(m.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)), Vector3.One);
    }
}
