using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One +190 bone count entry. DistanceSquared is compared to
/// horizontal eye distance squared after reciprocal node scaling.</summary>
public readonly record struct BoneLod(float DistanceSquared, int Count);

/// <summary>BCEDB0 input for an active graph with a scene root. Supply the
/// root's world translation minus the optional eye position and its bound
/// radius. The three switches are update bytes +2A/+2B/+2C. RootOffset
/// is the first mapped bone's world position minus the scene bound center,
/// or null if the mapping is absent.</summary>
public readonly record struct GraphFrame(float Delta, Vector3? EyeOffset, float Radius, float Scale = 1,
    int BoneLimit = ushort.MaxValue, bool Force = false, bool AllowPrediction = true,
    bool UseDistance = true, bool PredictionDisabled = false, Vector3? RootOffset = null);

/// <summary>Null Update means reuse; zero means generate with zero elapsed time.</summary>
public sealed record GraphPublication(float? Update, int Requested, int Buffer, Vector2 Offsets,
    PosePublication Output)
{
    /// <summary>Current buffer tracks before interpolation. Reused frames
    /// keep these even when their published world and motion change.</summary>
    public (BoneTransform World, BoneTransform Extracted) BufferedRoot { get; init; }
    /// <summary>Track 2 before interpolation. Its length is the request on
    /// the last generation, not necessarily this publication's request.</summary>
    public ReadOnlyMemory<BoneTransform> BufferedLocals { get; init; }
}

/// <summary>BCEDB0 followed by BCF480 with synchronous generation, dense
/// normal outputs and no scene IK, ragdoll or post-generation callbacks.</summary>
public sealed class GraphCadence
{
    private readonly int bones;
    private readonly BoneLod[] levels;
    private GeneratorPose? older, current;
    private BoneTransform character;
    private Vector2 offsets = new(float.MinValue);
    private Vector2 weights;
    private int buffer;

    public GraphCadence(BoneTransform character, int bones, params BoneLod[] levels)
    {
        if (bones is <= 0 or > short.MaxValue ||
            levels.Any(l => !(l.DistanceSquared >= 0 && float.IsFinite(l.DistanceSquared)) ||
                l.Count <= 0 || l.Count > bones))
            throw new ArgumentException("Invalid graph bone levels.");
        this.character = character;
        this.bones = bones;
        this.levels = levels.ToArray();
    }

    /// <summary>Supply the active clip horizon before graph update. On an
    /// update, return a fresh absolute output with the requested bone count.
    /// The callback receives graph seconds, which may exceed frame time.</summary>
    public GraphPublication Step(GraphFrame frame, float deadline, Func<float, int, GeneratorPose> generate)
    {
        var plan = Schedule(frame, deadline);
        return Publish(plan, plan.Update is float dt ? generate(dt, plan.Count) : null, character);
    }

    internal readonly record struct Plan(float? Update, int Count, Vector2 Offsets, GeneratorPose? Previous);
    internal BoneTransform Character => character;

    internal Plan Schedule(GraphFrame frame, float deadline)
    {
        if (!(frame.Delta > 0 && float.IsFinite(frame.Delta)) || !float.IsFinite(deadline) ||
            !(frame.Scale > 0 && float.IsFinite(frame.Scale)) || !(frame.Radius >= 0 && float.IsFinite(frame.Radius)) ||
            frame.BoneLimit is < 0 or > ushort.MaxValue ||
            frame.RootOffset is { } root && !float.IsFinite(Dot(root, root)) ||
            frame.EyeOffset is { } eye && !float.IsFinite(Dot(eye, eye)))
            throw new ArgumentException("Invalid animation update data.");
        int count = Request(frame);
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
        return new(update, count, times, previous);
    }

    internal GraphPublication Publish(Plan plan, GeneratorPose? generated, BoneTransform input)
    {
        var (update, count, times, previous) = plan;
        if (update.HasValue != (generated != null) || generated != null && generated.Local.Length != count)
            throw new InvalidDataException("Generated pose does not match the scheduled request.");
        var next = generated ?? current;
        if (next == null) throw new InvalidOperationException("Missing graph output.");
        var result = PosePublication.Publish(input, previous ?? next, next, times, count,
            weights, olderEnabled: previous != null);
        older = previous;
        current = next;
        if (update.HasValue) buffer ^= 1;
        offsets = times;
        weights = result.Weights;
        character = result.World.Character;
        return new(update, count, buffer, times, result)
            { BufferedRoot = (next.World, next.Extracted), BufferedLocals = next.Local };
    }

    // BCC2C0 uses XY only. Each matching threshold takes the larger
    // of its count and the original capped request, not the last result.
    private int Request(GraphFrame frame)
    {
        if (frame.Force) return bones;
        int limit = Math.Min(bones, frame.BoneLimit);
        if (!frame.UseDistance)
        {
            // BCC3DA compares the mapped world translation with the scene
            // bound, not the eye. A missing slot or exact contact keeps zero.
            if (limit == 0 && frame.RootOffset is { } root && Dot(root, root) > frame.Radius * frame.Radius)
                return 1;
            return limit;
        }
        int result = bones;
        if (frame.EyeOffset is not { } eye) return result;
        float inverse = 1 / frame.Scale;
        float squared = (eye.X*eye.X + eye.Y*eye.Y) * (inverse * inverse);
        foreach (var level in levels)
        {
            if (squared <= level.DistanceSquared) break;
            result = Math.Max(level.Count, limit);
        }
        return result;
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
