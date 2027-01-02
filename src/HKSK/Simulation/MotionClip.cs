using System.Numerics;
using HKFBX.Model;
using HKSK.Havok;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct Cue(string Name, double Time, bool Once = false)
{
    /// <summary>Event flag 1: participates in scheduling but not delivery.</summary>
    public bool Silent { get; init; }
    public string? Payload { get; init; }
    internal object? PayloadSource { get; init; }
    internal Crossing Crossing(string clip, bool suppressed = false) =>
        new(clip, Name, Time, suppressed) { Payload = Payload, PayloadSource = PayloadSource };
}

/// <summary>Embedded motion only. The AnimationData visitor is independent of this policy.</summary>
public enum ExtractionMode { Normal, ContinueAtEnd, Ignore }

/// <summary>Mode 3 publishes either a round trip or one leg (clip flag 2).</summary>
public enum PingPongMode { Off, RoundTrip, OneLeg }

/// <summary>A clip bound to one skeleton. Clock times are in asset seconds.</summary>
public sealed class MotionClip
{
    private sealed record Asset(SampledAnimation? Dense, RootMotion Root, SplineSampler? Spline = null,
        short[]? Mapping = null, bool Additive = false, Lazy<SampledAnimation>? Grid = null,
        float CropStart = 0, float CropEnd = 0, bool FillMissing = false,
        ExtractionMode Extraction = ExtractionMode.Normal, float EnforcedDuration = 0,
        PingPongMode PingPong = PingPongMode.Off, BoneMirror? Mirror = null, bool PrivateBinding = false);
    private readonly Asset asset;
    private readonly bool[]? valid;
    public string Name { get; }
    public Skeleton Rig { get; }
    /// <summary>Frame grid for inspection. Spline playback always evaluates the original curves.</summary>
    public SampledAnimation Animation => asset.Dense ?? asset.Grid!.Value;
    public SplineSampler? Spline => asset.Spline;
    public bool Additive => asset.Additive;
    internal bool[]? Valid => asset.FillMissing ? null : valid;
    internal bool SparseNormal => Valid != null && !Additive;
    public float AssetDuration => asset.Dense?.Duration ?? Spline!.Duration;
    public int FrameCount => asset.Dense?.FrameCount ?? Spline!.FrameCount;
    public int TrackCount => asset.Dense?.TrackCount ?? Spline!.TrackCount;
    public RootMotion RootMotion => asset.Root;
    public float CropStart => asset.CropStart;
    public float CropEnd => asset.CropEnd;
    public float PlayDuration => AssetDuration - (CropStart + CropEnd);
    public float EnforcedDuration => asset.EnforcedDuration;
    internal float CueDuration => EnforcedDuration > 0 ? EnforcedDuration : PlayDuration;
    // AEA5C0 and AEA620 use different float operations, not inverse
    // conversions through a shared reciprocal.
    internal float ControlRate(float rate) => EnforcedDuration > 0 ? (PlayDuration / EnforcedDuration) * rate : rate;
    internal float ControlStart(float start) => Math.Min(PlayDuration, EnforcedDuration > 0
        ? (start / EnforcedDuration) * PlayDuration : start);
    public bool Cropped => CropStart != 0 || CropEnd != 0;
    public CacheSampler? Cache { get; }
    public AnimatedReference? Reference { get; }
    public ExtractionMode Extraction => asset.Extraction;
    public PingPongMode PingPong => asset.PingPong;
    public bool Mirrored => asset.Mirror != null;
    internal BoneTransform OrientMotion(BoneTransform delta) => Mirrored ? BoneMirror.Motion(delta) : delta;
    public bool Loop { get; }
    public double Start { get; }
    public double Rate { get; }
    public double Duration => AssetDuration;
    public IReadOnlyList<SyncPoint> Points { get; }
    public IReadOnlyList<Cue> Triggers { get; }
    public IReadOnlyList<Cue> Cues { get; }

    public MotionClip(string name, Skeleton rig, SampledAnimation animation,
        bool loop = true, double start = 0, double rate = 1,
        IEnumerable<SyncPoint>? points = null, IEnumerable<Cue>? cues = null, CacheSampler? cache = null,
        AnimatedReference? reference = null, float enforcedDuration = 0, bool fillMissing = false, bool additive = false)
        : this(name, rig, new Asset(animation, animation.RootMotion, Additive: additive,
            FillMissing: fillMissing, EnforcedDuration: enforcedDuration),
            loop, start, rate, points, cues, cache, reference) { }

    /// <summary>Sample a Skyrim spline binding directly. A sparse additive binding
    /// needs a normal base in a blender before it can produce a complete pose.
    /// Clip flag 8 fills absent tracks from the rig (identity for additive deltas).</summary>
    public static MotionClip FromSpline(string name, Skeleton rig, hkaAnimationBinding binding,
        bool loop = true, double start = 0, double rate = 1, IEnumerable<SyncPoint>? points = null,
        IEnumerable<Cue>? cues = null, CacheSampler? cache = null, AnimatedReference? reference = null,
        RootMotion? rootMotion = null, bool fillMissing = false, float enforcedDuration = 0,
        SynchronizedBinding? synchronized = null)
    {
        if (binding.m_animation is not hkaSplineCompressedAnimation animation || binding.m_blendHint is not (0 or 1))
            throw new NotSupportedException($"Expected a normal or additive spline binding on {name}.");
        var sampler = new SplineSampler(animation);
        if (synchronized != null && (synchronized.BoneCount != rig.Count || synchronized.TransformCount != sampler.TrackCount))
            throw new InvalidDataException($"Synchronized binding dimensions differ on {name}.");
        var map = synchronized?.TrackToBone.Take(sampler.TrackCount).ToArray() ?? binding.m_transformTrackToBoneIndices.ToArray();
        var root = rootMotion ?? RootMotion.None;
        var annotations = UncompressedAnimation.Annotations(animation);
        return new(name, rig, new Asset(null, root, sampler, map, binding.m_blendHint == 1,
            new(() => sampler.Grid(map, annotations, root)), FillMissing: fillMissing, EnforcedDuration: enforcedDuration,
            PrivateBinding: synchronized != null),
            loop, start, rate, points, cues, cache, reference);
    }

    public MotionClip WithPlayback(double start, double rate, IEnumerable<SyncPoint> points) =>
        new(Name, Rig, asset, Loop, start, rate, points, Triggers, Cache, Reference);

    public MotionClip WithExtraction(ExtractionMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return new(Name, Rig, asset with { Extraction = mode }, Loop, Start, Rate, Points, Triggers, Cache, Reference);
    }

    public MotionClip WithPingPong(PingPongMode mode)
    {
        if (!Enum.IsDefined(mode) || Loop && mode != PingPongMode.Off)
            throw new ArgumentException("Ping-pong requires a non-cyclic control.", nameof(mode));
        return new(Name, Rig, asset with { PingPong = mode }, Loop, Start, Rate, Points, Triggers, Cache, Reference);
    }

    public MotionClip WithMirror(BoneMirror mirror)
    {
        if (mirror.Rig != Rig)
            throw new ArgumentException($"Mirror rig mismatch on {Name}.");
        return new(Name, Rig, asset with { Mirror = mirror }, Loop, Start, Rate, Points, Triggers, Cache, Reference);
    }

    private int Destination(int bone) => asset.Mirror?.Partner(bone) ?? bone;

    /// <summary>Start is relative to the
    /// trimmed interval, as are regular cues. Samples and control clocks stay in asset seconds.</summary>
    public MotionClip WithCrop(float head, float tail, double? start = null) =>
        new(Name, Rig, asset with { CropStart = head, CropEnd = tail }, Loop, start ?? Start, Rate, Points, Triggers, Cache, Reference);

    private MotionClip(string name, Skeleton rig, Asset source,
        bool loop, double start, double rate, IEnumerable<SyncPoint>? points, IEnumerable<Cue>? cues,
        CacheSampler? cache, AnimatedReference? reference)
    {
        Name = name;
        Rig = rig;
        asset = source;
        Cache = cache;
        Reference = reference;
        Loop = loop;
        Start = start;
        Rate = rate;
        if (Cropped && !(CropStart >= 0 && CropEnd >= 0 && PlayDuration > 0 && AssetDuration - CropEnd > CropStart))
            throw new NotSupportedException($"Expected a positive crop interval: {name}.");
        // AE8FB4 counts both coincident SyncRight entries on Riekling MT WalkR.
        // Sabrecat TurnLoopingRight publishes its last marker at duration.
        // A two-clip PhaseMap still requires unambiguous interior markers.
        Points = PhaseMap.Validate(PlayDuration, points ?? [], leaf: true);
        // AE 59252 -> AEB420 -> AEA660: stable sort of resolved float times.
        Triggers = (cues ?? []).Select(c => c is { Payload: not null, PayloadSource: null }
            ? c with { PayloadSource = new object() } : c).OrderBy(c => (float)c.Time).ToArray();
        Cues = Triggers.Any(c => c.Silent) ? Triggers.Where(c => !c.Silent).ToArray() : Triggers;
        double bound = Math.Max(Duration, EnforcedDuration);
        if (!(EnforcedDuration >= 0 && float.IsFinite(EnforcedDuration) &&
              float.IsFinite((float)rate) && start >= -CropStart && start <= bound) ||
            Triggers.Any(c => !(c.Time >= 0 && c.Time <= (c.Once ? float.MaxValue : bound))))
            throw new InvalidDataException($"Invalid clock or cue in {name}.");
        for (int i = 0; i < rig.Count; i++)
            if (rig.Bones[i].ParentIndex < -1 || rig.Bones[i].ParentIndex >= i)
                throw new InvalidDataException($"Expected parents before children in {rig.Name}.");
        // B1D750 scatters by the same binding for interleaved keys and splines.
        var map = asset.Dense?.TrackToBone ?? asset.Mapping!;
        int mapped = map.Count == 0 ? Math.Min(TrackCount, rig.Count) : map.Count(i => i >= 0 && i < rig.Count);
        if (rig.Count == 0 || TrackCount <= 0 || map.Count != 0 && map.Count != TrackCount ||
            map.Any(i => i < 0 || i >= rig.Count && !(asset.PrivateBinding && i == rig.Count + 1)) ||
            map.Count != 0 && map.Where(i => i < rig.Count).Distinct().Count() != mapped)
            throw new InvalidDataException($"Invalid transform track binding in {name}.");
        if ((TrackCount > rig.Count || asset.PrivateBinding) && source.Mirror != null)
            throw new NotSupportedException($"Mirroring a wider or privately bound source skeleton on {name}.");
        if (mapped < rig.Count)
        {
            valid = new bool[rig.Count];
            for (int i = 0; i < TrackCount; i++)
            {
                int bone = map.Count == 0 ? i : map[i];
                if (bone < rig.Count) valid[Destination(bone)] = true;
            }
        }
        if (asset.Dense is not { } animation) return;
        if (animation.FrameCount < 1 || animation.Transforms.Length != (long)animation.FrameCount * TrackCount)
            throw new InvalidDataException($"Invalid interleaved transform array in {name}.");
        foreach (var t in animation.Transforms)
            if (!float.IsFinite(t.Translation.LengthSquared() + t.Scale.LengthSquared()) ||
                !(t.Rotation.LengthSquared() is > 0.9f and < 1.1f))
                throw new InvalidDataException($"Invalid transform in {name}.");
    }

    internal int BoundBone(int track)
    {
        var map = asset.Dense?.TrackToBone ?? asset.Mapping!;
        return Destination(map.Count == 0 ? track : map[track]);
    }

    internal double Local(double time) => Loop ? time - Math.Floor(time / Duration) * Duration :
        Math.Clamp(time, 0, Duration);

    internal void Sample(double time, BoneTransform[] pose, float weight, bool resolved = false)
    {
        float local = (float)(resolved ? time : Local(time));
        if (Spline != null)
        {
            Span<BoneTransform> tracks = Spline.TrackCount <= 256
                ? stackalloc BoneTransform[Spline.TrackCount] : new BoneTransform[Spline.TrackCount];
            Spline.Sample(local, tracks);
            var mapping = asset.Mapping!;
            // AEACD4 -> B1D750 scatters the raw samples without normalizing.
            // With an implicit map B1D834 skips indices outside the pose.
            // Keep the full asset stride (including spline block offsets).
            for (int i = 0; i < tracks.Length; i++)
            {
                int target = mapping.Length == 0 ? i : mapping[i];
                if (target >= Rig.Count) continue;
                int bone = Destination(target);
                var value = tracks[i];
                if (!float.IsFinite(value.Translation.LengthSquared() + value.Scale.LengthSquared()) ||
                    !(value.Rotation.LengthSquared() > 0 && float.IsFinite(value.Rotation.LengthSquared())))
                    throw new InvalidDataException($"Invalid spline transform in {Name} at {local}, track {i}.");
                if (asset.Mirror != null) value = asset.Mirror.Reflect(bone, value, Additive);
                pose[bone] = weight == 1 ? value : Blend(pose[bone], value, weight);
            }
            if (asset.FillMissing) Fill(pose, weight);
            return;
        }
        float key = local / Animation.Duration * (Animation.FrameCount - 1);
        int b = Math.Min((int)key + 1, Animation.FrameCount - 1), a = Math.Max(0, b - 1);
        float fraction = key - a;
        for (int i = 0; i < Math.Min(Animation.TrackCount, Rig.Count); i++)
        {
            int bone = Destination(Animation.BoneForTrack(i));
            var first = Animation[a, i];
            var last = Animation[b, i];
            // C4A20D copies the final key verbatim, even its quaternion.
            var value = local >= Animation.Duration ? last : Interpolate(first, last, fraction);
            if (asset.Mirror != null) value = asset.Mirror.Reflect(bone, value, Additive);
            pose[bone] = weight == 1 ? value : Blend(pose[bone], value, weight);
        }
        if (asset.FillMissing) Fill(pose, weight);
    }

    // AECE40 runs at clip generation for flag 8, otherwise at the
    // graph boundary (ACDE51) with the final pose validity bits.
    internal void Fill(BoneTransform[] pose, float weight)
    {
        if (valid == null) return;
        for (int i = 0; i < valid.Length; i++)
        {
            if (valid[i]) continue;
            var value = Additive ? BoneTransform.Identity : Rig.Bones[i].ReferencePose;
            pose[i] = weight == 1 ? value : Blend(pose[i], value, weight);
        }
    }

    // C4AD4E–C4AE11. Even the first key goes through normalization.
    // One ULP here can move a mapped recovery anchor by several ULPs.
    private static BoneTransform Interpolate(BoneTransform first, BoneTransform last, float t, bool effect = false)
    {
        var q = first.Rotation;
        var r = last.Rotation;
        float dot = (q.X*r.X + q.Z*r.Z) + (q.Y*r.Y + q.W*r.W);
        var rotation = q * (1 - t) + r * (dot < 0 ? -t : t);
        // BF1EB1 and AEEEE0 use identity for degenerate effect inputs.
        return new(first.Translation * (1 - t) + last.Translation * t, Unit(rotation, effect),
            first.Scale * (1 - t) + last.Scale * t);
    }

    internal static float Dot4(Quaternion a, Quaternion b) =>
        (a.X*b.X + a.Z*b.Z) + (a.Y*b.Y + a.W*b.W);

    // AA4EE0, shared by ankle filtering and rigid hierarchy control.
    internal static Quaternion Slerp(Quaternion a, Quaternion b, float t)
    {
        float dot = Dot4(a, b);
        float sign = dot < 0 ? -1 : 1;
        dot = Math.Abs(dot);
        if (dot >= .999f) return Unit(a * (1-t) + b * (sign*t));
        float angle = (float)Math.Acos(dot), part = angle*t;
        float inv = 1 / MathF.Sqrt(1 - dot*dot);
        return Unit(a * ((float)Math.Sin(angle-part)*inv) + b * ((float)Math.Sin(part)*inv*sign));
    }

    internal static Quaternion Unit(Quaternion q, bool effect = false)
    {
        float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
        if (effect && square < 1.1920929e-7f) return Quaternion.Identity;
        return square == 0 ? default : q * RagdollMapper.ReciprocalRoot(square);
    }

    /// <summary>AE 59257, resolved local time, precomputed delta, no prediction or retargeting.</summary>
    public GeneratorPose Generate(double time, BoneTransform world, BoneTransform delta, float scale = 1)
    {
        if (!double.IsFinite(time) || time < 0 || time > Duration || !(scale > 0 && float.IsFinite(scale)))
            throw new ArgumentOutOfRangeException();
        var pose = new BoneTransform[Rig.Count];
        Sample(time, pose, 1, resolved: true);
        // BF06E0 scales sampled translations; AE8BC6 scales only a normal
        // root. AE8BFC fills holes afterwards, without rescaling them.
        if (scale != 1)
            for (int i = 0; i < pose.Length; i++)
            {
                if (valid != null && !valid[i]) continue;
                pose[i] = new(pose[i].Translation * scale, pose[i].Rotation,
                    i == 0 && !Additive ? pose[i].Scale * scale : pose[i].Scale);
            }
        return Output(GeneratorBlend.Compose(world, delta), delta, pose);
    }

    internal GeneratorPose Output(BoneTransform world, BoneTransform delta, BoneTransform[] local) =>
        new(world, delta, local, Additive, Valid?.ToArray());

    /// <summary>Dense pose path, AE 64112: hemisphere correction and normalized linear interpolation.</summary>
    public static BoneTransform Blend(BoneTransform a, BoneTransform b, float t) =>
        Interpolate(a, b, t, effect: true);

    internal static Matrix4x4 Matrix(BoneTransform t) =>
        Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation) *
        Matrix4x4.CreateTranslation(t.Translation);

    private Matrix4x4 Root(double time)
    {
        var root = RootMotion;
        return Matrix4x4.CreateFromQuaternion(Cache?.Rotation((float)time) ?? root.RotationAt((float)time)) *
            Matrix4x4.CreateTranslation(Cache?.Translation((float)time) ?? root.TranslationAt((float)time));
    }

    // Delta in the previous root's coordinate system (row vectors). A
    // synchronized seek must never teleport the actor to the target origin.
    internal BoneTransform Delta(double from, double to)
    {
        if (RootMotion.IsEmpty || from == to) return BoneTransform.Identity;
        long wraps = Loop ? checked((long)(Math.Floor(to / Duration) - Math.Floor(from / Duration))) : 0;
        return Travel(Local(from), Local(to), wraps);
    }

    // Transport the authored path across the actual control seam. Keep
    // endpoint samples distinct from the beginning of the next cycle.
    internal BoneTransform Travel(double from, double to, long wraps)
    {
        if (RootMotion.IsEmpty || (from == to && wraps == 0)) return BoneTransform.Identity;
        Matrix4x4.Invert(Root(from), out var inv);
        var m = Root(to);
        if (wraps != 0)
        {
            Matrix4x4.Invert(Root(CropStart), out var origin);
            var cycle = origin * Root(AssetDuration - CropEnd);
            if (wraps < 0)
            {
                Matrix4x4.Invert(cycle, out cycle);
                wraps = -wraps;
            }
            for (; wraps > 0; wraps >>= 1, cycle *= cycle)
                if ((wraps & 1) != 0) m *= cycle;
        }
        m *= inv;
        return OrientMotion(new(m.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)), Vector3.One));
    }
}
