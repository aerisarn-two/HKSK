using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Already active, independent children. Additive inputs must contain deltas.</summary>
public sealed record MixerInput(MotionPlayer? Player, float Weight, float WorldWeight = 1,
    float[]? Mask = null, bool Additive = false, MotionMixer? Group = null);

/// <summary>Continuous multi-child playback. No activation policy or implicit clock resets.</summary>
public sealed class MotionMixer
{
    private readonly MixerInput[] inputs;
    private readonly Skeleton rig;
    private readonly BoneTransform[] reference;
    private readonly float threshold;
    private readonly bool subtract;
    private readonly MotionPlayer[] players;
    private Matrix4x4 root = Matrix4x4.Identity;

    public MotionMixer(MixerInput[] children, float referenceThreshold = 0, bool subtractLast = false)
    {
        if (children.Length == 0 || children.Any(c => (c.Player == null) == (c.Group == null) ||
            c.Group != null && c.Additive))
            throw new ArgumentException("Each input must be a player or a nested mixer.");
        inputs = children.ToArray();
        players = inputs.SelectMany(c => c.Group?.players ?? [c.Player!]).ToArray();
        rig = players[0].Rig;
        if (players.Any(p => p.Rig != rig || p.Time != players[0].Time) ||
            players.Distinct().Count() != players.Length)
            throw new ArgumentException("Expected distinct players at the same time on a common rig.");
        reference = rig.Bones.Select(b => b.ReferencePose).ToArray();
        threshold = referenceThreshold;
        subtract = subtractLast;
    }

    public void SetWeights(float[] values)
    {
        if (values.Length != inputs.Length || values.Any(w => !(w >= 0 && w <= 1)))
            throw new ArgumentException("Provide one resolved weight in [0,1] per active child.");
        for (int i = 0; i < inputs.Length; i++) inputs[i] = inputs[i] with { Weight = values[i] };
    }

    public PoseFrame Snapshot() => Evaluate(null);
    public PoseFrame Step(double dt) => Evaluate(dt);

    public PlayingMotion[] Collect(Func<MotionPlayer, CacheSampler?> cache, float offset)
    {
        List<PlayingMotion> entries = [];
        void Visit(MotionMixer mixer, float parent)
        {
            foreach (var child in mixer.inputs)
            {
                if (child.Group != null) Visit(child.Group, parent * (child.Weight * child.WorldWeight));
                else
                {
                    var player = child.Player!;
                    var entry = AnimationMovement.Collect(player.Playing(cache(player), 0, parent),
                        offset, child.Weight, child.WorldWeight, forceActive: true);
                    entries.Add(entry!.Value.Motion);
                }
            }
        }
        Visit(this, 1);
        return entries.ToArray();
    }

    /// <summary>Visit each playing clip, including interrupted fades within
    /// mixer inputs. Cache lookup follows the clip, not its owning slot.</summary>
    public PlayingClip[] CollectClips(Func<MotionClip, CacheSampler?> cache, float offset)
    {
        List<PlayingClip> entries = [];
        void Visit(MotionMixer mixer, float pose, float motion)
        {
            foreach (var child in mixer.inputs)
            {
                float p = pose * child.Weight, m = motion * (child.Weight * child.WorldWeight);
                if (child.Group != null) Visit(child.Group, p, m);
                else entries.AddRange(child.Player!.Collect(cache, offset, p, m));
            }
        }
        Visit(this, 1, 1);
        return entries.ToArray();
    }

    private PoseFrame Evaluate(double? dt)
    {
        List<ClockSample> clocks = [];
        List<Crossing> events = [];
        var (pose, trajectory, native) = Generate(dt, 1, clocks, events);
        if (pose.Additive)
            throw new NotSupportedException("A material replay needs an absolute output pose.");
        if (dt.HasValue) root = MotionClip.Matrix(trajectory) * root;
        var frame = MotionPlayer.Frame(rig, players[0].Time, pose.Local, root, clocks.ToArray(), events, pose.Valid);
        return native ? frame with { WorldFromIdentity = pose.World, Extracted = pose.Extracted } : frame;
    }

    private (GeneratorPose Pose, BoneTransform Trajectory, bool Native) Generate(
        double? dt, double parent, List<ClockSample> clocks, List<Crossing> events)
    {
        var children = new BlendChild[inputs.Length];
        var deltas = new BoneTransform[inputs.Length];
        bool native = true;
        for (int i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            if (input.Group != null)
            {
                var nested = input.Group.Generate(dt, parent * input.Weight, clocks, events);
                children[i] = new(nested.Pose, input.Weight, input.WorldWeight, input.Mask);
                deltas[i] = nested.Trajectory;
                native &= nested.Native;
                continue;
            }
            var player = input.Player!;
            var frame = dt.HasValue ? player.Step(dt.Value) : player.Snapshot();
            deltas[i] = dt.HasValue ? player.LastDelta : BoneTransform.Identity;
            native &= frame.Extracted.HasValue;
            children[i] = new(new(frame.WorldFromIdentity ?? BoneTransform.Identity,
                frame.Extracted ?? BoneTransform.Identity, frame.Local, input.Additive || frame.Additive, frame.Valid),
                input.Weight, input.WorldWeight, input.Mask);
            foreach (var clock in frame.Clocks) clocks.Add(clock with { Weight = clock.Weight * input.Weight * parent });
            events.AddRange(frame.Crossings);
        }
        return (GeneratorBlend.Generate(children, reference, threshold, subtract),
            GeneratorBlend.Trajectory(children, deltas, threshold, subtract), native);
    }
}
