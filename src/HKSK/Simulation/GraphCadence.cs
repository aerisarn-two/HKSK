using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One +190 bone count entry. DistanceSquared is compared to
/// horizontal eye distance squared after reciprocal node scaling.</summary>
public readonly record struct BoneLod(float DistanceSquared, int Count, bool FootIk = true);

/// <summary>BCEDB0 input for an active graph with a scene root. Supply the
/// root's world translation minus the optional eye position and its bound
/// radius. The three switches are update bytes +2A/+2B/+2C. RootOffset
/// is the first mapped bone's world position minus the scene bound center,
/// or null if the mapping is absent. WrapperFlag is +2E. SceneFootEnabled
/// is the global switch at 20C5B00, or null without an attached driver
/// and character foot info.</summary>
public readonly record struct GraphFrame(float Delta, Vector3? EyeOffset, float Radius, float Scale = 1,
    int BoneLimit = ushort.MaxValue, bool Force = false, bool AllowPrediction = true,
    bool UseDistance = true, bool PredictionDisabled = false, Vector3? RootOffset = null,
    bool WrapperFlag = false, bool? SceneFootEnabled = null)
{
    public RagdollAttachment Ragdoll { get; init; }
}

/// <summary>Wrapper +249 and the two driver calls. TimedDelta is null
/// when AD4280 was skipped. World is the temporary track 0 passed to AD2300.
/// A suppressed blend skips both AD2300 and the AD41C0 reset.</summary>
public readonly record struct SceneFootPass(bool Flag, float? TimedDelta, BoneTransform? World)
{
    public bool Skipped { get; init; }
    public bool Reset => !Skipped && World == null;
    /// <summary>Character +38 and the temporary output's track 12, when present.</summary>
    public bool HasTrack12Driver { get; init; }
    public float? Track12Fraction { get; init; }
}

/// <summary>Null Update means reuse; zero means generate with zero elapsed time.
/// Null Output means BCAE00 suppressed both scene publication and transform.</summary>
public sealed record GraphPublication(float? Update, int Requested, int Buffer, Vector2 Offsets,
    PosePublication? Output)
{
    public Vector2 Weights { get; init; } = Output?.Weights ?? default;
    /// <summary>BCF187 resets driver C7/C8 and CA/CB before requesting
    /// registration with BD9AD0 and 104FA60. Supply GraphInput.Physics
    /// to execute capture and retain the wrapper in the listener.</summary>
    public bool RegisterRagdoll { get; init; }
    /// <summary>Current buffer tracks before interpolation. Reused frames
    /// keep these even when their published world and motion change.</summary>
    public (BoneTransform World, BoneTransform Extracted) BufferedRoot { get; init; }
    /// <summary>Track 2 before interpolation. Its length is the request on
    /// the last generation, not necessarily this publication's request.</summary>
    public ReadOnlyMemory<BoneTransform> BufferedLocals { get; init; }
    /// <summary>Prefix copied to the character, including a direct foot
    /// pass at BCCC5A even when the subsequent scene write is suppressed.</summary>
    public ReadOnlyMemory<BoneTransform> CharacterLocals { get; init; }
    public SceneFootPass? Feet { get; init; }
    /// <summary>Track 11 in the current prediction buffer, before interpolation.</summary>
    public FootControlTrack? BufferedFoot { get; init; }
    /// <summary>Prediction tracks 4–9, before physics route selection.</summary>
    public RagdollControls? BufferedDrives { get; init; }
    public RagdollControls? OlderDrives { get; init; }
    public bool OlderPoseActive { get; init; }
    /// <summary>Temporary track consumed by AD2300 and the resulting private solve.</summary>
    public FootControlTrack? DriverInput { get; init; }
    public FootFrame? FootResult { get; init; }
}

/// <summary>BCEDB0 followed by BCF480 with synchronous generation, dense
/// normal outputs and optional scene foot driver dispatch.</summary>
public sealed class GraphCadence
{
    private readonly int bones;
    private readonly BoneLod[] levels;
    internal sealed record Buffered(GeneratorPose Pose, FootControlTrack? Foot, RagdollControls? Drives);
    private Buffered? older, current;
    private Vector2 offsets = new(float.MinValue);
    private Vector2 weights;
    private int buffer;

    public GraphCadence(BoneTransform character, int bones, params BoneLod[] levels)
    {
        if (bones is <= 0 or > short.MaxValue ||
            levels.Any(l => !(l.DistanceSquared >= 0 && float.IsFinite(l.DistanceSquared)) ||
                l.Count <= 0 || l.Count > bones))
            throw new ArgumentException("Invalid graph bone levels.");
        Character = character;
        this.bones = bones;
        this.levels = levels.ToArray();
    }

    /// <summary>Supply the active clip horizon before graph update. On an
    /// update, return a fresh absolute output with the requested bone count.
    /// The callback receives graph seconds, which may exceed frame time.</summary>
    public GraphPublication Step(GraphFrame frame, float deadline, Func<float, int, GeneratorPose> generate)
    {
        var plan = Schedule(frame, deadline);
        return Publish(plan, plan.Update is float dt ? generate(dt, plan.Count) : null, Character);
    }

    internal readonly record struct Plan(float? Update, int Count, Vector2 Offsets, Buffered? Previous,
        SceneFootPass? Feet, bool Suppressed, bool RegisterRagdoll);
    internal BoneTransform Character { get; set; }

    internal Plan Schedule(GraphFrame frame, float deadline, bool muted = false)
    {
        if (!(frame.Delta > 0 && float.IsFinite(frame.Delta)) || !float.IsFinite(deadline) ||
            !(frame.Scale > 0 && float.IsFinite(frame.Scale)) || !(frame.Radius >= 0 && float.IsFinite(frame.Radius)) ||
            frame.BoneLimit is < 0 or > ushort.MaxValue ||
            frame.RootOffset is { } root && !float.IsFinite(Dot(root, root)) ||
            frame.EyeOffset is { } eye && !float.IsFinite(Dot(eye, eye)))
            throw new ArgumentException("Invalid animation update data.");
        bool suppressed = frame.Ragdoll.SuppressesPublication;
        var (count, footIk) = Request(frame);
        // BCEDFB copies +2E first. Only the enabled branch at BCF2FF
        // records scene time (also on reuse) and masks +249 with LOD.
        SceneFootPass? feet = frame.SceneFootEnabled is bool enabled
            ? new(frame.WrapperFlag && (!enabled || footIk), enabled ? frame.Delta : null, null)
            : null;
        var times = offsets - new Vector2(frame.Delta);
        bool firstLater = times.X >= times.Y;
        float high = firstLater ? times.X : times.Y;
        float low = firstLater ? times.Y : times.X;
        float? update = null;
        var previous = older;
        if (frame.Force || high < 0 || low == float.MinValue)
        {
            float prediction = Prediction(frame, deadline);
            float future = prediction + high;
            if (prediction > 0 && future > 1.25f * frame.Delta)
            {
                update = prediction;
                times = firstLater ? new(high, future) : new(future, high);
                previous = current;
            }
            else
            {
                update = Math.Max(0, Math.Min(-high, frame.Delta));
                previous = high > 0 ? current : null;
                if (high <= 0) times = new(0, float.MinValue);
            }
        }
        return new(update, count, times, previous, feet, suppressed, suppressed && !muted);
    }

    private static FootControlTrack? Copy(FootControlTrack? track) =>
        track == null ? null : new(track.Gains.ToArray(), track.Fraction);

    internal GraphPublication Publish(Plan plan, GeneratorPose? generated, BoneTransform input,
        FootControlTrack? track = null, SceneFootBinding? scene = null, RagdollControls? drives = null)
    {
        var (update, count, times, previous, feet, suppressed, register) = plan;
        if (update.HasValue != (generated != null) || generated != null && generated.Local.Length != count)
            throw new InvalidDataException("Generated pose does not match the scheduled request.");
        var output = generated == null ? current : new Buffered(generated, Copy(track), drives?.CopyFor(drives.Generator));
        if (output == null) throw new InvalidOperationException("Missing graph output.");
        var next = output.Pose;
        var result = suppressed ? null : PosePublication.Publish(input, previous?.Pose ?? next, next, times, count,
            weights, olderEnabled: previous != null);
        var nextWeights = weights;
        bool blend = result?.Interpolated ?? PosePublication.AdvanceWeights(times, count, ref nextWeights, previous != null);
        BoneTransform[] locals = result?.Pose.Local ?? [];
        // BCCA33 replaces the interpolated world's temporary copy with
        // the input character frame. BCCC0A copies the current output as-is.
        if (suppressed && blend && feet is { } skipped)
            feet = skipped with { Skipped = true };
        else if (feet is { Flag: true, TimedDelta: not null } pass && count > 0 && (!blend || locals.Length > 0))
        {
            feet = pass with { World = blend ? input : next.World };
            if (suppressed) locals = next.Local.ToArray();
        }
        FootControlTrack? driverInput = null;
        FootFrame? solve = null;
        if (scene != null && feet is { Skipped: false } dispatch)
        {
            // Twelve-track storage with no active writer has fraction zero,
            // unlike an output whose track table ends before index 11.
            if (!dispatch.Reset)
                driverInput = (blend
                    ? FootControls.Transition(previous!.Foot, output.Foot, result!.Weights.X)
                    : Copy(output.Foot)) ?? new([], 0);
            solve = scene.Driver.Step(dispatch, locals, driverInput, scene.Cast, scene.Scratch,
                input.Scale.X);
        }
        older = previous;
        current = output;
        if (update.HasValue) buffer ^= 1;
        offsets = times;
        weights = result?.Weights ?? nextWeights;
        Character = result?.World.Character ?? input;
        return new(update, count, buffer, times, result)
        {
            Weights = weights, RegisterRagdoll = register, CharacterLocals = locals,
            BufferedRoot = (next.World, next.Extracted), BufferedLocals = next.Local, Feet = feet,
            BufferedDrives = output.Drives?.CopyFor(""), OlderDrives = previous?.Drives?.CopyFor(""),
            OlderPoseActive = previous != null,
            BufferedFoot = Copy(output.Foot), DriverInput = driverInput, FootResult = solve
        };
    }

    internal RagdollDrivePlan DrivePlan(float fraction, int? boneCount = null)
    {
        if (current == null) throw new InvalidOperationException("Missing graph output.");
        var drives = current.Drives ?? new RagdollControls("", boneCount ??
            throw new InvalidOperationException("Expected live controls or a ragdoll bone count."));
        // Both output objects are allocated. Clearing the older pose
        // leaves an empty track table for BDA2C0, not a null pointer.
        return RagdollDrivePlan.Select(drives, older?.Drives ?? new("", drives.BoneCount),
            weights, fraction, older != null);
    }

    internal RagdollPose RagdollPose(float? fraction, RagdollDrivePlan? plan = null)
    {
        var next = current?.Pose ?? throw new InvalidOperationException("Missing graph output.");
        float weight = fraction is float t ? weights.Y + (weights.X-weights.Y)*t : weights.X;
        // BCAC09 uses both buffered counts, not +240 or the IK-corrected
        // character prefix. BCACAE restores the incoming character scale.
        bool blend = older != null && (plan == null || plan.Interpolated);
        var pose = blend ? PosePublication.Blend(older!.Pose, next, weight, short.MaxValue)
            : next with { Local = next.Local.ToArray() };
        var root = pose.World;
        if (fraction == null)
            root = older == null && pose.Local.Length == 0 ? Character : root with { Scale = Character.Scale };
        var controls = plan?.Controls ?? current.Drives;
        if (fraction == null)
        {
            if (older != null)
                controls = RagdollControls.Combine([(new(older.Drives, null), 1-weight),
                    (new(current.Drives, null), weight)], 1);
            else if (pose.Local.Length == 0) controls = null; // BCAC41 skips AECA70
        }
        return new(root, pose.Local, blend) { Controls = controls?.CopyFor("") };
    }

    internal RagdollPublication PublishPhysics(RagdollPose pose)
    {
        var world = WorldPublication.Publish(Character, pose.World);
        Character = world.Character;
        return new(world, pose);
    }

    // BCC2C0 uses XY only. Each matching threshold takes the larger
    // of its count and the original capped request, not the last result.
    private (int Count, bool FootIk) Request(GraphFrame frame)
    {
        if (frame.Force) return (bones, true);
        int limit = Math.Min(bones, frame.BoneLimit);
        if (!frame.UseDistance)
        {
            // BCC3DA compares the mapped world translation with the scene
            // bound, not the eye. A missing slot or exact contact keeps zero.
            if (limit == 0 && frame.RootOffset is { } root && Dot(root, root) > frame.Radius * frame.Radius)
                return (1, false);
            return (limit, false);
        }
        int result = bones;
        bool footIk = true;
        if (frame.EyeOffset is not { } eye) return (result, footIk);
        float inverse = 1 / frame.Scale;
        float squared = (eye.X*eye.X + eye.Y*eye.Y) * (inverse * inverse);
        foreach (var level in levels)
        {
            if (squared <= level.DistanceSquared) break;
            result = Math.Max(level.Count, limit);
            footIk = level.FootIk;
        }
        return (result, footIk);
    }

    // BCEF6B instead uses XYZ and a bound-radius adjustment. With +2C
    // clear the engine starts at FLT_MAX even for a nearby eye.
    private float Prediction(GraphFrame frame, float deadline)
    {
        if (frame.Force || !frame.AllowPrediction || frame.PredictionDisabled ||
            frame.EyeOffset is not { } eye || frame.UseDistance && current == null) return 0;
        float squared = frame.UseDistance ? Dot(eye, eye) : float.MaxValue;
        if (frame.Radius != 0)
        {
            float factor = 80 / frame.Radius;
            squared *= factor * factor;
        }
        if (squared <= 400 * 400) return 0;
        float seconds = squared >= 800 * 800 ? .25f :
            (.25f - .08f) * ((MathF.Sqrt(squared) - 400) / 400) + .08f;
        return deadline > seconds ? seconds : deadline - frame.Delta * .5f;
    }
}
