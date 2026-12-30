using System.Numerics;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public sealed record BlenderChild(MotionClip Clip, float Key, float WorldWeight = 1, float[]? Mask = null);
public readonly record struct BlenderDelta(int Child, float Seconds);
public enum BlenderAction { Copy, Update, Blend, Activate, Deactivate }
/// <summary>Index is a graph variable for Copy, −1 for Blend, otherwise a child slot.</summary>
public readonly record struct BlenderOperation(BlenderAction Action, int Index);
public sealed record BlenderFrame(PoseFrame Pose, int[] Active, float[] Weights, float[] Elapsed,
    int[] Activated, int[] Deactivated, BlenderDelta[] Updates, BlenderDelta[] Seeks,
    float Frequency, float SyncTime, float[] Rates, BlenderOperation[] Order);

/// <summary>One persistent hkbBlenderGenerator root with distinct direct clip children.
/// Parameters and weights are supplied at the blender's update, after the old children ran.</summary>
public sealed class BlenderPlayer
{
    private readonly BlenderChild[] children;
    private readonly Skeleton rig;
    private readonly BoneTransform[] reference;
    private readonly ClipClock?[] controls;
    private readonly GraphClock[] clocks;
    private readonly int flags, master;
    private readonly float minimum, maximum;
    public BlenderBindings? Bindings { get; }
    public BlenderInputs Inputs { get; private set; }
    private GraphClock parent = GraphClock.Inactive;
    private Matrix4x4 root = Matrix4x4.Identity;
    private double time;
    private bool Sync => (flags & 1) != 0;
    private bool KeepActive => (flags & 8) != 0;
    private bool Parametric => (flags & 16) != 0;
    public BlenderFrame Current { get; private set; }

    public BlenderPlayer(BlenderChild[] children, int flags = 0, float parameter = 0,
        int master = -1, float minimum = -1, float maximum = 1, float threshold = 0)
        : this(children, flags, parameter, master, minimum, maximum, threshold, null) { }

    public static BlenderPlayer FromGenerator(hkbBlenderGenerator root, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve)
    {
        var bindings = new BlenderBindings(root, variables);
        var children = root.m_children.Select(c => new BlenderChild(resolve((hkbClipGenerator)c.m_generator!),
            c.m_weight, c.m_worldFromModelWeight, c.m_boneWeights?.m_boneWeights.ToArray())).ToArray();
        return new(children, root.m_flags, root.m_blendParameter, root.m_indexOfSyncMasterChild,
            root.m_minCyclicBlendParameter, root.m_maxCyclicBlendParameter, root.m_referencePoseWeightThreshold, bindings);
    }

    private BlenderPlayer(BlenderChild[] children, int flags, float parameter, int master,
        float minimum, float maximum, float threshold, BlenderBindings? bindings)
    {
        if (children.Length < 2 || children.Select(c => c.Clip).Distinct().Count() != children.Length ||
            master < -1 || master >= children.Length || !float.IsFinite(parameter) ||
            !(threshold >= 0 && float.IsFinite(threshold)))
            throw new ArgumentException("Expected distinct children, valid master and finite settings.");
        if ((flags & ~(1 | 4 | 8 | 16 | 32)) != 0 || (flags & 48) == 32)
            throw new NotSupportedException($"Unsupported blender flags {flags}.");
        this.flags = flags;
        this.children = children.ToArray();
        this.master = master;
        this.minimum = minimum;
        this.maximum = maximum;
        Bindings = bindings;
        rig = children[0].Clip.Rig;
        if (children.Any(c => c.Clip.Rig != rig || !(c.WorldWeight >= 0 && c.WorldWeight <= 1)))
            throw new ArgumentException("Blender children require one rig and valid world weights.");
        if ((Sync || master >= 0) && children.Any(c => !c.Clip.Loop || c.Clip.Rate < .001))
            throw new NotSupportedException("Clock propagation requires cyclic clips with rates >= .001.");
        if (Sync)
            for (int i = 0; i < children.Length; i++)
                for (int j = 0; j < i; j++)
                {
                    var a = children[i].Clip;
                    var b = children[j].Clip;
                    _ = new PhaseMap(a.Duration, a.Points, b.Duration, b.Points);
                }
        reference = rig.Bones.Select(b => b.ReferencePose).ToArray();
        controls = new ClipClock?[children.Length];
        clocks = new GraphClock[children.Length];
        Inputs = new(threshold, parameter, children.Select(c => c.Key).ToArray(),
            children.Select(c => c.WorldWeight).ToArray());
        Current = Evaluate(0);
    }

    private float[] Resolve(float[] values, float at)
    {
        if (values.Length != children.Length || !values.All(float.IsFinite) || !float.IsFinite(at))
            throw new ArgumentException("Supply one finite key per child and a finite parameter.");
        bool cyclic = (flags & 32) != 0;
        var weights = Parametric
            ? GeneratorBlend.Parametric(values, at, cyclic ? minimum : null, cyclic ? maximum : null)
            : values.Select(v => GeneratorBlend.Weight(v, (flags & 4) != 0)).ToArray();
        if (weights.All(w => w == 0))
            throw new NotSupportedException("A material replay requires a contributing child.");
        return weights;
    }

    public BlenderFrame Step(float dt, float? parameter = null, float[]? weights = null)
    {
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        if ((parameter.HasValue && !Parametric) || (weights != null && Parametric))
            throw new ArgumentException("Use parameter for fixed keys or weights for ordinary children.");
        if (Bindings != null && (weights != null || parameter != null))
            throw new ArgumentException("Supply saved blender controls through graph variables.");
        if (weights != null || parameter != null)
            Inputs = Inputs with { Keys = weights?.ToArray() ?? Inputs.Keys, Parameter = parameter ?? Inputs.Parameter };
        return Current = Evaluate(dt);
    }

    /// <summary>65237 on published controls, before supplying the next frame's inputs.</summary>
    public PlayingClip[] Collect(Func<MotionClip, CacheSampler?> cache, float offset)
    {
        if (!float.IsFinite(offset)) throw new ArgumentOutOfRangeException(nameof(offset));
        List<PlayingClip> playing = [];
        foreach (int i in Current.Active)
        {
            var c = children[i];
            var value = AnimationMovement.Collect(new(cache(c.Clip), controls[i]!.Local, Current.Rates[i], 1),
                offset, Current.Weights[i], Inputs.WorldWeights[i], KeepActive);
            if (value is { } e) playing.Add(new(c.Clip.Name, e.PoseWeight, e.Motion));
        }
        return playing.ToArray();
    }

    private BlenderFrame Evaluate(float dt)
    {
        List<BlenderDelta> updates = [], seeks = [];
        List<int> entered = [], exited = [], active = [];
        List<Crossing> events = [];
        List<BlenderOperation> order = [];
        float[] rates = dt == 0 ? children.Select(c => (float)c.Clip.Rate).ToArray() : [.. Current.Rates];
        var deltas = new BoneTransform[children.Length];
        var speeds = new double[children.Length];
        Array.Fill(deltas, BoneTransform.Identity);
        // AD0EA0 uses the published clocks. A leaving child can still emit a trigger.
        for (int i = 0; i < children.Length; i++)
        {
            if (controls[i] is not { } control) continue;
            var clip = children[i].Clip;
            float step = Sync || i == master ? parent.ChildStep(clocks[i], dt) : dt;
            // AD0EA0 has already computed the step with last frame's rate.
            Bindings?.CopyRate(i, rates, order);
            order.Add(new(BlenderAction.Update, i));
            updates.Add(new(i, step));
            double before = control.Local;
            long cycles = control.Cycles;
            control.Advance(step, rates[i], events);
            double after = (control.Cycles - cycles) * clip.Duration + control.Local;
            deltas[i] = clip.Delta(before, after);
            speeds[i] = (after - before) / dt;
        }
        // ACBFBC: the root copies its own inputs and its cached bindables
        // after the old children have run, just before virtual update.
        if (Bindings != null) Inputs = Bindings.Copy(Inputs, order);
        if (dt != 0) order.Add(new(BlenderAction.Blend, -1));
        float threshold = Inputs.Threshold;
        var weights = Resolve(Inputs.Keys, Inputs.Parameter);
        // B01990 -> B027F0, then active-list rebuild. A newly active clip
        // contributes to this pose but has zero elapsed playback time.
        for (int i = 0; i < children.Length; i++)
        {
            if (weights[i] == 0 && !KeepActive && i != master)
            {
                if (controls[i] != null) exited.Add(i);
                continue;
            }
            active.Add(i);
            var clip = children[i].Clip;
            if (controls[i] == null)
            {
                Bindings?.CopyRate(i, rates, order);
                order.Add(new(BlenderAction.Activate, i));
                controls[i] = new(clip);
                entered.Add(i);
            }
            clocks[i] = GraphClock.From(clip, controls[i]!.Local, rate: rates[i]);
        }
        if (Sync)
        {
            var syncWeights = active.Select(i => master < 0 ? weights[i] : i == master ? 1f : 0f).ToArray();
            parent = GraphClock.Blend(active.Select(i => clocks[i]).ToArray(), syncWeights,
                dt == 0 ? null : parent.Advanced(dt), threshold);
            // B021B0 seeks only newly active ordinary children. Forced-active
            // and master slots never receive the second activation bit.
            if (!KeepActive && parent.Frequency != 0)
                foreach (int i in entered)
                {
                    if (i == master) continue;
                    float seek = parent.MapTo(clocks[i]);
                    seeks.Add(new(i, seek));
                    clocks[i] = clocks[i] with { Local = seek };
                    var clip = children[i].Clip;
                    controls[i] = new(clip, GraphClock.SeekSeconds(clip, seek, rates[i]));
                }
        }
        else parent = master < 0 ? GraphClock.Inactive : clocks[master];

        // B2A21E copies inputs again immediately before deactivation.
        foreach (int i in exited)
        {
            Bindings?.CopyRate(i, rates, order);
            order.Add(new(BlenderAction.Deactivate, i));
            controls[i] = null;
        }

        var inputs = new BlendChild[active.Count];
        var samples = new ClockSample[active.Count];
        for (int j = 0; j < active.Count; j++)
        {
            int i = active[j];
            var c = children[i];
            var clock = controls[i]!;
            inputs[j] = new(c.Clip.Generate(clock.Local, BoneTransform.Identity, clock.Extracted),
                weights[i], Inputs.WorldWeights[i], c.Mask);
            samples[j] = new(c.Clip.Name, clock.Local, weights[i], speeds[i]);
        }
        var pose = GeneratorBlend.Generate(inputs, reference, threshold);
        if (pose.Valid?.Contains(false) == true)
            throw new NotSupportedException("A material replay needs a fully populated pose.");
        var delta = GeneratorBlend.Trajectory(inputs, active.Select(i => deltas[i]).ToArray(), threshold, false);
        root = MotionClip.Matrix(delta) * root;
        time += dt;
        var frame = MotionPlayer.Frame(rig, time, pose.Local, root, samples, events) with
            { WorldFromIdentity = pose.World, Extracted = pose.Extracted };
        return new(frame, active.ToArray(), weights, active.Select(i => controls[i]!.Elapsed).ToArray(),
            entered.ToArray(), exited.ToArray(), updates.ToArray(), seeks.ToArray(), parent.Frequency, parent.Local,
            rates, order.ToArray());
    }
}
