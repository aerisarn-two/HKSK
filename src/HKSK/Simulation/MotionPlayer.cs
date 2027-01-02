using System.Numerics;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public enum Timing { Independent, Duration, Markers }
/// <summary>Overrides track 0 and the agent's movement weight, independently of track 1.</summary>
public enum RootSource { Blend, From, To }
public enum Reentry { Default, Continue, Reset, Blend }
public enum TransitionEvents { Default, Both, IgnoreFrom, IgnoreTo }

// Shared by the machine record and its motion layer, never by saved effect
// templates or different activations of the same transition.
internal sealed class EffectTiming(Variables variables, int index, int fractionIndex, float seconds, float fraction, int endMode)
{
    public float Value { get; private set; } = seconds;
    public float Fraction { get; private set; } = fraction;
    public float? Deadline { get; private set; }
    public bool UsesClock => endMode != 0;
    public bool BindsFraction => fractionIndex >= 0;

    public void Copy()
    {
        if (fractionIndex >= 0)
        {
            Fraction = variables.Real(fractionIndex);
            if (!(Fraction >= 0 && Fraction <= 1))
                throw new InvalidDataException($"Invalid bound destination start fraction: {Fraction}.");
        }
        if (index < 0) return;
        float value = variables.Real(index);
        if (!float.IsFinite(value) || value < 0)
            throw new InvalidDataException($"Invalid bound transition duration: {value}.");
        Value = value;
    }

    // B1BFAB supplies the source record for independent effects. B1BE9E
    // instead passes the new blended publication on the synchronized path.
    public void Publish(GraphClock clock, float age)
    {
        if (!UsesClock) return;
        float tail = clock.Period - clock.Local;
        Deadline = clock.Frequency == 0 ? 0 : endMode == 1 ? tail : Math.Min(tail, Value - age);
    }
}

/// <summary>Resolved values, not variable bindings. Use null for a hard cut.</summary>
public sealed record Fade(double Seconds, Timing Timing = Timing.Independent,
    BlendCurve Curve = BlendCurve.BLEND_CURVE_SMOOTH, RootSource Root = RootSource.Blend,
    Reentry Reentry = Reentry.Default, double StartFraction = 0, TransitionEvents Events = TransitionEvents.Default)
{
    internal EffectTiming? Live { get; init; }
    internal float CurrentSeconds => Live?.Value ?? (float)Seconds;
    internal float CurrentFraction => Live?.Fraction ?? (float)StartFraction;
    internal float Remaining(float age) => Live?.Deadline ?? CurrentSeconds - age;

    public static Fade FromEffect(hkbBlendingTransitionEffect effect) => FromMachine(effect, false);

    internal static Fade FromMachine(hkbBlendingTransitionEffect effect, bool graphClocks)
    {
        const FlagBits supported = FlagBits.FLAG_IGNORE_FROM_WORLD_FROM_MODEL | FlagBits.FLAG_SYNC |
            FlagBits.FLAG_IGNORE_TO_WORLD_FROM_MODEL;
        var flags = (FlagBits)effect.m_flags;
        var end = (EndMode)effect.m_endMode;
        if (end != EndMode.END_MODE_NONE && (!graphClocks || !Enum.IsDefined(end)) || (flags & ~supported) != 0)
            throw new NotSupportedException($"Unsupported transition settings: {effect.m_name}");
        // B29D68 (track 0) and C444EE (movement visitor) both test
        // IGNORE_FROM first and skip the other test when it is set.
        return new(effect.m_duration, (flags & FlagBits.FLAG_SYNC) != 0 ? Timing.Markers : Timing.Independent,
            (BlendCurve)effect.m_blendCurve, (flags & FlagBits.FLAG_IGNORE_FROM_WORLD_FROM_MODEL) != 0 ? RootSource.To :
            (flags & FlagBits.FLAG_IGNORE_TO_WORLD_FROM_MODEL) != 0 ? RootSource.From : RootSource.Blend,
            (Reentry)effect.m_selfTransitionMode, effect.m_toGeneratorStartTimeFraction,
            (TransitionEvents)effect.m_eventMode);
    }

    /// <summary>AE 59491 and B1B7F0. A shared generator is enumerated once, never suppressed.</summary>
    public (bool From, bool To) EventMask(TransitionEvents project, bool same = false) =>
        NodeChildren.EventMask(Events, project, same);

    public double Weight(double age)
    {
        if (Seconds == 0) return age == 0 ? 0 : 1;
        double t = Math.Clamp(age / Seconds, 0, 1);
        return Evaluate(t);
    }

    internal float PoseWeight(float age, float remaining, float offset)
    {
        float total = age + remaining;
        if (total == 0) return 0;
        return NativeCurve(Math.Min(age + offset, total) / total);
    }

    // AD7280 rounds square and cube before combining them. A weight
    // one ULP below 1 can keep an outgoing control track present.
    private float NativeCurve(float t)
    {
        float square = t * t, cube = square * t;
        return Math.Clamp(Curve switch
        {
            BlendCurve.BLEND_CURVE_LINEAR => t,
            BlendCurve.BLEND_CURVE_SMOOTH => 3 * square - 2 * cube,
            BlendCurve.BLEND_CURVE_LINEAR_TO_SMOOTH => square - cube + t,
            BlendCurve.BLEND_CURVE_SMOOTH_TO_LINEAR => 2 * square - cube,
            _ => throw new NotSupportedException(Curve.ToString())
        }, 0, 1);
    }

    internal float PredictedWeight(float age, float offset)
    {
        float total = age + Remaining(age);
        // C444C8 clamps the quotient before calling the same AD7280.
        return NativeCurve(total == 0 ? 0 : Math.Clamp((age + offset) / total, 0, 1));
    }

    private double Evaluate(double t)
    {
        return Curve switch
        {
            BlendCurve.BLEND_CURVE_LINEAR => t,
            BlendCurve.BLEND_CURVE_SMOOTH => t * t * (3 - 2 * t),
            BlendCurve.BLEND_CURVE_LINEAR_TO_SMOOTH => t * (1 + t * (1 - t)),
            BlendCurve.BLEND_CURVE_SMOOTH_TO_LINEAR => t * t * (2 - t),
            _ => throw new NotSupportedException(Curve.ToString())
        };
    }
}

public readonly record struct ClockSample(string Clip, double Local, double Weight, double Rate);
public readonly record struct Crossing(string Clip, string Event, double Local, bool Suppressed = false)
{
    public string? Payload { get; init; }
    internal object? PayloadSource { get; init; }
}
public readonly record struct PlayingClip(string Clip, float PoseWeight, PlayingMotion Motion);
public readonly record struct ActiveEffect(int? TargetState, bool Done, bool LinkedToPrevious = true);
public sealed record PoseFrame(double Time, BoneTransform[] Local, Matrix4x4[] Model,
    Matrix4x4 Root, ClockSample[] Clocks, IReadOnlyList<Crossing> Crossings)
{
    public Vector3 World(int bone) => Vector3.Transform(Model[bone].Translation, Root);
    /// <summary>Generator tracks for a step with an identity input world. Null for analytical clocks.</summary>
    public BoneTransform? WorldFromIdentity { get; init; }
    public BoneTransform? Extracted { get; init; }
    // Missing locals have reference values for inspection, but cannot
    // contribute to another generator until publication.
    internal bool[]? Valid { get; init; }
    /// <summary>The native dense bit, distinct from having every individual bone bit set.</summary>
    public bool Dense => Valid == null;
    public bool Has(int bone) => Valid == null || Valid[bone];
    public bool Additive { get; internal init; }

    /// <summary>Finish an isolated generator as a graph output. ACDE1C
    /// and ACDEC2 normalize the world and local rotations after modifiers.</summary>
    public PoseFrame Publish(Skeleton rig)
    {
        if (Additive) throw new NotSupportedException("An additive mixer input needs an absolute base.");
        if (rig.Count != Local.Length) throw new ArgumentException("Pose and rig sizes differ.");
        var local = Local.ToArray();
        PublishLocals(rig, local, Valid);
        return MotionPlayer.Frame(rig, Time, local, Root, Clocks, Crossings) with
        {
            WorldFromIdentity = WorldFromIdentity is { } w ? w with { Rotation = MotionClip.Unit(w.Rotation) } : null,
            Extracted = Extracted
        };
    }

    internal static void PublishLocals(Skeleton rig, BoneTransform[] local, bool[]? valid)
    {
        // ACDE51 fills unclaimed bones *after* all passes, including a
        // dense overlay that may have changed values without setting bits.
        if (valid != null) GeneratorPose.FillMissing(rig, local, valid);
        for (int i = 0; i < local.Length; i++)
            local[i] = local[i] with { Rotation = MotionClip.Unit(local[i].Rotation) };
    }
}

/// <summary>
/// Driven, fixed-step pose player. A new transition blends the whole still
/// live chain into its target. The caller supplies accepted transitions;
/// there is no event routing, actor AI, collision or IK in this layer.
/// </summary>
public sealed class MotionPlayer : IMovementNode
{
    private sealed class Layer(MotionClip? clip, double time, BlenderPlayer? tree = null, NestedMachine? nested = null,
        bool borrowed = false)
    {
        public readonly MotionClip? Leaf = clip;
        // A transferred tree still supplies output to the old parent, but
        // only its destination may visit, rebuild or deactivate its nodes.
        public BlenderPlayer? Tree => TransferredOut ? null : tree;
        public BlenderPlayer? OutputTree => tree ?? UnwrappedBy?.Tree;
        public readonly NestedMachine? Nested = nested;
        // A second path may consume a sibling's pose and clock. Only the
        // owning path enumerates, updates and retires the shared records.
        public MotionPlayer? ClipOwner;
        public Layer? ClipPeer;
        public BlenderPlayer? ControlSource;
        public BlenderPlayer.Node? SharedGroup;
        public BlenderPlayer? GroupOwner;
        public bool Borrowed => borrowed || ClipOwner != null;
        public bool TransferredOut { get; private set; }
        public bool TransferredFromTree;
        public void ReleaseChild() => borrowed = TransferredOut = true;
        public void TransferTo(Layer other)
        {
            if (Nested == null || Nested != other.Nested || borrowed || !other.Borrowed)
                throw new InvalidOperationException("Expected a shared nested machine.");
            borrowed = true;
            other.AcceptOwnership();
        }
        private void AcceptOwnership() => borrowed = TransferredOut = false;
        private readonly NestedMachine[] direct = nested == null ? [] : [nested];
        public NestedMachine[] Machines => Tree?.Machines ?? (borrowed ? [] : direct);
        public NestedMachine? Machine => Nested ?? tree?.Machine;
        public MotionClip Clip => Leaf ?? throw new InvalidOperationException("Expected a direct clip.");
        public bool RepeatedClip => Leaf != null && RepeatedBy != null;
        public IEnumerable<MotionClip> ActiveClips => Borrowed || RepeatedClip || UnwrappedBy != null ? [] : Nested?.Player.ActiveLeaves ?? Tree?.ActiveClips ?? [Clip];
        public GraphClock Published(IReadOnlyCollection<string>? markers) =>
            SeekClocks?[0] ?? SharedGroup?.Sync ?? Nested?.PublishedClock ?? OutputTree?.Sync ??
                GraphClock.From(Clip, Clock!.Local, markers, (float)Rate, Start, Clock.Returning);
        public double Time = time, Weight, Share, Speed, Before, Rate = clip?.Rate ?? 1;
        public long BeforeCycles;
        public float Start = (float)(clip?.Start ?? 0);
        public float? Fraction;
        public BlenderBindings? Inputs;
        public ClipRates? Rates;
        public void CopyInputs()
        {
            if (Inputs == null) return;
            float rate = (float)Rate;
            Fraction = Inputs.CopyClip(0, ref rate, ref Start, Clip.AssetDuration, null);
            Rate = rate;
        }

        public void Seek(float seconds)
        {
            Clock!.Seek(seconds, (float)Rate, Start);
            Time = Clock.Local;
        }
        public float Age;
        public Fade? Fade;
        public PhaseMap? Link;
        public double? FixedWeight;
        public int Master = -1;
        public int? TargetState;
        public ClipClock? Clock;
        public SyncPair? Sync;
        public StateModifiers? Modifiers;
        public Layer? RepeatedBy;
        // Only the outgoing modifier is private. The destination owns the tree.
        public Layer? UnwrappedBy;
        public MotionClip? CarriedOverlay;
        public StateModifiers? OwnModifiers => RepeatedBy == null ? Modifiers : null;
        public ModifierTracks Controls;
        public BoneTransform[]? SourcePose, SavedPose;
        public bool CapturePose;
        public GraphClock[]? SeekClocks;
        public GraphClock SeekThroughWrappers(GraphClock clock)
        {
            SeekClocks = StateModifiers.Seek(clock, Modifiers?.Depth ?? 0);
            return SeekClocks[^1];
        }
        public float Remaining;
        public bool SeekOnEntry;
    }

    private readonly List<Layer> layers = [];
    private readonly int limit;
    private readonly bool nativeClocks, mixerInput;
    private bool MachineClock { get; init; }
    private Matrix4x4 root = Matrix4x4.Identity;
    public Skeleton Rig { get; }
    public double Time { get; private set; }
    public BoneTransform LastDelta { get; private set; } = BoneTransform.Identity;
    public int ActiveTransitions => layers is [{ Tree.Effect: not null }] ? 1 : layers.Count - 1;
    internal MotionClip? Destination => layers[^1].Leaf;
    internal BlenderPlayer? DestinationTree => layers[^1].Tree;
    internal IEnumerable<BlenderParents[]> ActiveTreeParents => layers.AsEnumerable().Reverse()
        .Select(layer => layer.Tree).OfType<BlenderPlayer>().Select(tree => tree.ActiveParents.ToArray());
    internal ClipClock? DestinationClock => layers[^1].Clock;
    internal float DestinationStart => layers[^1].Start;
    internal GraphClock PublishedClock => SourceClock(layers[^1], null);
    internal IEnumerable<MotionClip> ActiveLeaves => layers.AsEnumerable().Reverse().SelectMany(l => l.ActiveClips);
    internal bool HasMachines => layers.Exists(l => l.Machines.Length > 0 || l.Borrowed);
    internal bool IsActive(hkbStateMachine machine) =>
        layers.Exists(l => l.Machines.Any(m => ReferenceEquals(m.Saved, machine)));
    internal NestedMachine? FindActive(hkbStateMachine machine)
    {
        foreach (var layer in layers)
            foreach (var child in layer.Machines)
            {
                if (ReferenceEquals(child.Saved, machine)) return child;
                if (child.Player.FindActive(machine) is { } live) return live;
            }
        return null;
    }
    internal bool PendingChildren => layers.Exists(l => l.Machines.Any(m => m.PendingRebuild));
    internal NestedState? NestedState
    {
        get
        {
            NestedState? result = null;
            foreach (var layer in layers)
                for (int i = layer.Machines.Length - 1; i >= 0; i--)
                    result = layer.Machines[i].State(result);
            return result;
        }
    }
    internal NestedMachine? DestinationMachine => layers[^1].Machine;
    internal MachineRuntime? NestedRuntime(hkbStateMachine? target) =>
        (DestinationTree ?? layers[^1].GroupOwner) is { } tree && target != null
            ? tree.ResolveArm(target)
            : DestinationMachine?.Runtime;
    internal MachineRuntime? ResolveArm(hkbStateMachine saved)
    {
        if (DestinationTree?.ResolveArm(saved) is { } live) return live;
        if (ParentTree is { Machines: [var arm], SavedRoot: hkbBlenderGenerator group } &&
            arm.Saved == saved && ActiveGenerators.FixedSlots(group)) return arm.Runtime;
        return null;
    }

    private BlenderPlayer? ParentTree =>
        layers is [{ Borrowed: false, Nested: { Referenced: false, ChangingState: false } parent }] &&
        parent.Player.layers is [{ Modifiers: null, Tree: { } tree }] ? tree : null;
    private BlenderPlayer? NestedTree => layers[0].Modifiers == null ? ParentTree : null;
    private BlenderPlayer? NestedMixedTree =>
        NestedTree is { } tree && ActiveGenerators.MixedMachinePair(tree.SavedRoot) ? tree : null;
    internal bool Borrowed => layers[^1].Borrowed;
    internal MotionClip? DirectClip => layers is [{ Leaf: { } clip, Inputs: null, Modifiers: null }] ? clip : null;
    internal BlenderPlayer.Node? SharedGroup => layers[^1].SharedGroup;
    private ClipClock? SingleControl(MotionClip clip)
    {
        if (layers is not [{ Modifiers: null, Borrowed: false } only]) return null;
        return only.Leaf == clip ? only.Clock : only.Tree?.SelectedControl(clip);
    }

    // AF14B1 preserves the first record when two sibling machines start
    // on one clip. Both masks see its sample, but only one path updates it.
    internal void ShareDirectClip(MotionPlayer owner)
    {
        if (layers is not [{ Leaf: { } clip, Inputs: null, Modifiers: null } layer]) return;
        var clock = owner.SingleControl(clip);
        if (clock == null || layer.ClipOwner != null) return;
        layer.ClipOwner = owner;
        layer.Clock = clock;
        layer.Time = clock.Local;
    }

    // Both endpoints are single, unwrapped paths to the same saved clip.
    // Move the update slot with the first visit, not with the machine's age.
    internal void FollowControl(MotionPlayer owner)
    {
        var source = owner.layers[0];
        var layer = layers[0];
        layer.ClipOwner = owner;
        layer.Clock = source.Clock;
        layer.Time = source.Clock!.Local;
        layer.Rate = source.Rate;
        layer.Speed = source.Speed;
        layer.SeekClocks = null;
        LastDelta = owner.LastDelta;
    }

    internal void TakeControl(MotionPlayer previous)
    {
        FollowControl(previous);
        layers[0].ClipOwner = null;
        previous.FollowControl(this);
    }

    internal void SetControlStep(float step) => sharedDestinationStep = step;

    private MotionPlayer SwitchPath()
    {
        var player = this;
        while (player.layers is [{ Modifiers: null, Borrowed: false } layer] &&
            (layer.Nested ?? layer.Tree?.SelectedMachine) is { Referenced: false } child)
            player = child.Player;
        return player;
    }

    internal ClipClock? SwitchControl(MotionClip clip) => SwitchPath().layers is
        [{ Leaf: { } leaf, Clock: { } clock, Inputs: null, Modifiers: null, Borrowed: false }] && leaf == clip ? clock : null;

    internal void ShareSwitchControl(MotionPlayer basis)
    {
        if (SwitchPath().layers is [{ Tree: { } tree, Modifiers: null, Borrowed: false }])
            tree.BorrowSwitchControl(basis);
    }

    private static Layer RequireControl(Layer layer)
    {
        var owner = layer.ClipOwner ?? throw new NotSupportedException($"Detached shared clip {layer.Clip.Name}.");
        if (owner.SingleControl(layer.Clip) == layer.Clock) return owner.layers[0];
        foreach (var arm in owner.layers)
            if (arm.ClipPeer == layer && arm.Tree?.SelectedControl(layer.Clip) == layer.Clock) return arm;
        throw new NotSupportedException($"Changing the owner of shared clip {layer.Clip.Name}.");
    }

    // AF14B1: when a selector leaves and returns to a sibling's direct
    // clip, the active record changes position without a new activation.
    internal MotionPlayer? ShareSelectorControl(BlenderPlayer next, MotionPlayer sibling, Fade? fade)
    {
        if (layers is not [{ Tree: { } tree, Modifiers: null } source] ||
            sibling.layers is not [{ Leaf: { } clip, Inputs: null, Modifiers: null } peer] ||
            fade is { Timing: not Timing.Independent } or { CurrentFraction: not 0 } ||
            tree.SavedRoot is not hkbManualSelectorGenerator || next.SavedRoot is not hkbManualSelectorGenerator)
            return null;
        if (peer.ClipOwner == this && tree.SelectedControl(clip) == peer.Clock && !next.Clips.Contains(clip))
        {
            source.ClipPeer = peer;
            return null;
        }
        if (peer.Borrowed || next.SelectedControl(clip) == null || tree.Clips.Contains(clip)) return null;
        next.RestoreControls(new() { [clip] = new(peer.Clock!, sibling.LastDelta, peer.Speed) }, publish: true);
        peer.ClipOwner = this;
        return sibling;
    }

    internal float MapBorrowedStep(float step)
    {
        var layer = layers[^1];
        var clock = layer.Nested?.Player.beforeRestart ?? layer.Published(null);
        float childStep = clock.ChildStep(clock, step);
        var mapped = layer.Modifiers?.MapStep(childStep, clock, layer.SeekClocks) ?? childStep;
        layer.SeekClocks = null;
        return mapped;
    }
    internal IEnumerable<(string Clip, ClipClock Clock, float Rate)> ActiveControls
    {
        get
        {
            for (int i = layers.Count - 1; i >= 0; i--)
                if (layers[i].Borrowed || layers[i].RepeatedClip || layers[i].UnwrappedBy != null) continue;
                else if (layers[i].Nested is { } child)
                {
                    foreach (var c in child.Player.ActiveControls) yield return c;
                }
                else if (layers[i].Tree is { } tree)
                {
                    foreach (var c in tree.ActiveControls) yield return c;
                }
                else yield return (layers[i].Clip.Name, layers[i].Clock!, (float)layers[i].Rate);
        }
    }
    internal Action<MotionClip, bool>? ActivationChanged { get; set; }
    internal Action<MotionClip, float>? Seeked { get; set; }
    internal Action<Crossing>? CueRaised { get; set; }
    internal StateModifiers? DestinationModifiers
    {
        get => layers[^1].Modifiers;
        set => layers[^1].Modifiers = value;
    }
    internal bool SharesModifiers(StateModifiers group) =>
        layers.Any(l => l.OwnModifiers?.ExclusiveNodes.Overlaps(group.ExclusiveNodes) == true ||
            l.Tree?.SharesModifiers(group) == true ||
            l.Machines.Any(m => m.Player.SharesModifiers(group)));

    internal StateModifiers? FindWrapper(hkbModifierGenerator wrapper) =>
        layers.FindLast(l => (l.Tree != null || l.Leaf != null) && ReferenceEquals(l.OwnModifiers?.Saved, wrapper))?.Modifiers;

    internal StateModifiers? ShareAssignments(hkbModifierGenerator wrapper, Variables words) =>
        wrapper.m_modifier is not hkbModifierList ? null :
        layers.FindLast(l => ReferenceEquals(l.OwnModifiers?.Saved.m_modifier, wrapper.m_modifier))
            ?.OwnModifiers?.ShareAssignments(wrapper, words);

    private void Suppression(Span<bool> suppressed)
    {
        bool inherited = true;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            var (from, to) = layers[i].Fade?.EventMask(DefaultEvents) ?? (true, true);
            suppressed[i] = !inherited || !to;
            inherited &= from;
        }
    }

    // B1C0E4 saves the character pose on the first update after B29D07.
    // Capturing it on the earlier generation would freeze the wrong frame.
    internal void CaptureSourcePoses(ReadOnlySpan<BoneTransform> characterPose)
    {
        foreach (var layer in layers)
        {
            foreach (var machine in layer.Machines) machine.Player.CaptureSourcePoses(characterPose);
            layer.SourcePose = null;
            if (!layer.CapturePose) continue;
            layer.SavedPose = CharacterPose(characterPose);
            layer.CapturePose = false;
        }
    }

    private BoneTransform[] CharacterPose(ReadOnlySpan<BoneTransform> pose) =>
        pose.IsEmpty ? Rig.Bones.Select(b => b.ReferencePose).ToArray() : pose.ToArray();

    private ModifierTracks generated;
    internal ModifierTracks GeneratedTracks => generated;
    internal ModifierTracks GenerateModifiers(ReadOnlySpan<BoneTransform> characterPose = default)
    {
        // ACF9EF visits surviving wrappers in active-record order, even
        // when their events are suppressed or their pose weight is zero.
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            var layer = layers[i];
            if (layer.RepeatedBy is { } owner)
            {
                layer.Controls = owner.Controls;
                continue;
            }
            layer.Controls = layer.UnwrappedBy?.Controls ?? (layer.Borrowed ?
                layer.Nested?.Player.generated ?? layer.OutputTree?.GeneratedTracks ?? default : layer.Tree != null
                ? layer.Tree.Recompose(generateModifiers: true, characterPose: characterPose)
                : layer.Nested?.Player.GenerateModifiers(characterPose) ?? default);
            if (layer.Modifiers is not { } modifiers) continue;
            if (!modifiers.NeedsWorld) layer.Controls = modifiers.Generate(childControls: layer.Controls);
            else
            {
                var child = layer.OutputTree?.Current.Pose ?? layer.Nested?.Player.Snapshot();
                var local = child?.Local ?? new BoneTransform[Rig.Count];
                if (child == null) layer.Clock!.Sample(local, 1);
                // AD8720 resolves the private solver input. A get-up modifier
                // only reads it; the original track keeps its validity.
                if ((child?.Valid ?? layer.Leaf?.Valid) is { } mask)
                {
                    if (child != null) local = local.ToArray();
                    GeneratorPose.FillMissing(Rig, local, mask);
                }
                layer.Controls = modifiers.Generate(local, child?.WorldFromIdentity ?? layer.Clock!.Extracted, layer.Controls);
            }
        }
        // Generation visits destination first, but each effect consumes
        // the accumulated output of the older effects as its source.
        var result = layers[0].Controls;
        if (layers.Count == 1) return generated = result;
        Weights([]);
        for (int i = 1; i < layers.Count; i++)
        {
            var layer = layers[i];
            float weight = (float)layer.Weight;
            result = new(RagdollControls.Transition(result.Drives, layer.Controls.Drives, weight),
                FootControls.Transition(result.Foot, layer.Controls.Foot, weight));
            if (result.Drives?.ReplacedSourcePose != true) continue;
            layer.SourcePose = layer.SavedPose ?? CharacterPose(characterPose);
            layer.CapturePose = layer.SavedPose == null;
        }
        return generated = result;
    }

    internal bool HasSourcePose => layers.Any(l => l.SourcePose != null || l.Machines.Any(m => m.Player.HasSourcePose));

    internal IEnumerable<MatchState> Matches => layers.AsEnumerable().Reverse()
        .SelectMany(l => l.Borrowed ? [] : l.Tree?.Matches ?? l.Nested?.Player.Matches ?? []);
    internal IEnumerable<CyclicState> CyclicTransitions => layers.AsEnumerable().Reverse()
        .SelectMany(l => l.Borrowed ? [] : l.Tree?.CyclicTransitions ?? l.Nested?.Player.CyclicTransitions ?? []);
    internal IEnumerable<SequenceState> Sequences => layers.AsEnumerable().Reverse()
        .SelectMany(l => l.Borrowed ? [] : l.Tree?.Sequences ?? l.Nested?.Player.Sequences ?? []);
    internal IEnumerable<SynchronizedClipPlayer> Participants => layers.AsEnumerable().Reverse()
        .SelectMany(l => l.Borrowed ? [] : l.Tree?.Participants ?? l.Nested?.Player.Participants ?? []);

    // The newest wrapper discovers the list first. AF1732 overwrites its
    // suppression bit on each subsequent visit, including the oldest source.
    private StateModifiers? ModifierRecord(int index, ReadOnlySpan<bool> masks, out bool suppressed)
    {
        suppressed = masks[index];
        var group = layers[index].OwnModifiers;
        if (group?.HasSharedList != true) return group;
        for (int j = index + 1; j < layers.Count; j++)
            if (group.SharesList(layers[j].OwnModifiers)) return null;
        for (int j = 0; j < index; j++)
            if (group.SharesList(layers[j].OwnModifiers))
            {
                suppressed = masks[j];
                break;
            }
        return group;
    }

    internal bool DispatchModifiers(int global, int id, List<ModifierEvent> trace, out ChildDispatch? received,
        RetainedPath? retained = null, bool muteParent = false)
    {
        received = null;
        Span<bool> suppressed = stackalloc bool[layers.Count];
        Suppression(suppressed);
        if (retained is { } path && path.Owner == this)
        {
            suppressed[0] = path.Muted;
            muteParent = path.Muted;
            retained = null;
        }
        else if (muteParent) suppressed.Fill(true);
        bool changed = false;
        for (int i = layers.Count - 1; i >= 0; i--)
            if (layers[i].RepeatedBy == null) layers[i].Tree?.SetSuppression(suppressed[i]);
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            for (int j = 0; j < layers[i].Machines.Length; j++)
            {
                var child = layers[i].Machines[j];
                int previous = child.Player.previousParent is { } source ? layers.IndexOf(source) : -1;
                bool muted = suppressed[MachineMask(i, j)];
                var route = previous < 0 ? retained :
                    new RetainedPath(child.Player.armOwner ?? child.Player, suppressed[previous]);
                if (muted && route == null) continue;
                int local = child.Events.Local(global);
                changed |= child.Player.DispatchModifiers(global, local, trace, out var descendant,
                    route, muted);
                ChildDispatch? delivery = local < 0 || muted ? descendant : child.Dispatch(local) with { Child = descendant };
                if (delivery is { } item)
                    received = received is { } prior ? AppendSibling(prior, item) : item;
            }
            if (id < 0 || muteParent) continue;
            if (layers[i].Tree is { } tree) changed |= tree.Dispatch(id, trace);
            if (ModifierRecord(i, suppressed, out bool muteModifier) is { } group && !muteModifier)
                changed |= group.Receive(id, trace);
        }
        return changed;

        static ChildDispatch AppendSibling(ChildDispatch head, ChildDispatch tail) =>
            head with { Sibling = head.Sibling is { } next ? AppendSibling(next, tail) : tail };
    }

    internal void RebuildModifiers(bool transitioned)
    {
        for (int i = layers.Count - 1; i >= 0; i--)
            foreach (var child in layers[i].Machines) child.Player.RebuildModifiers(transitioned);
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            layers[i].Tree?.RebuildModifiers(true);
            layers[i].OwnModifiers?.Rebuild(true);
        }
        if (!transitioned)
        {
            foreach (var layer in layers) layer.Tree?.RefreshSync();
            RefreshSync([]);
        }
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            layers[i].Tree?.RebuildModifiers(false);
            layers[i].OwnModifiers?.Rebuild(false);
        }
    }
    internal bool IsActive(MotionClip clip) => layers.Any(l => l.Leaf == clip ||
        l.Tree?.ActiveClips.Contains(clip) == true || !l.TransferredOut && l.Nested?.Player.IsActive(clip) == true);
    internal bool ReturningClip(MotionClip clip) => Destination != clip && layers.Exists(l => l.Leaf == clip);
    internal bool CanTakeControl(MotionClip clip, Fade? fade) =>
        layers is [{ Tree: { } source, Modifiers: null }]
            ? source.CanYieldControl(clip) && fade is null or { Timing: Timing.Independent, StartFraction: 0, Live: null }
            : CanTransfer(fade) && NestedTree?.HasFixedControl(clip) == true;
    internal bool OwnsArm(MotionClip clip) => layers.Any(l => l.Tree?.Clips.Contains(clip) == true &&
        l.Tree.ActiveClips.Contains(clip));

    // Sharing is scoped to the immediate state trees of one effect stack.
    // Capture the old records before a cut or update can remove either path.
    internal BlenderPlayer.SharedLeaves? SharedArms(BlenderPlayer? entering = null)
    {
        if (layers.Count == 1 && entering == null) return null;
        var trees = layers.AsEnumerable().Reverse().Select(l => l.Tree).OfType<BlenderPlayer>().ToArray();
        if (trees.Length + (entering == null ? 0 : 1) < 2) return null;
        HashSet<MotionClip> seen = entering == null ? [] : [.. entering.Clips];
        if (!trees.Any(t => t.Clips.Any(c => !seen.Add(c)))) return null;
        BlenderPlayer.SharedLeaves shared = new();
        foreach (var tree in trees) shared.Remember(tree);
        return shared;
    }

    public TransitionEvents DefaultEvents { get; init; }

    public MotionPlayer(MotionClip initial, double? start = null, int capacity = 32, bool nativeClocks = false)
        : this(initial, start, capacity, nativeClocks, mixer: false) { }

    /// <summary>A mixer input can carry additive clips and their transition
    /// stack. Its deltas need a base before publication or measurement.
    /// Use machineClock for a state-machine slot: the last remaining clip
    /// receives its delta through the aliased sync record, even on its own.</summary>
    public static MotionPlayer ForMixer(MotionClip clip, double? start = null, bool nativeClocks = true,
        int capacity = 32, TransitionEvents defaultEvents = TransitionEvents.Default, bool machineClock = false) =>
        machineClock && !nativeClocks ? throw new ArgumentException("Machine slots require native clocks.") :
        new(clip, start, capacity, nativeClocks, mixer: true) { DefaultEvents = defaultEvents, MachineClock = machineClock };

    private MotionPlayer(MotionClip initial, double? start, int capacity, bool nativeClocks, bool mixer)
    {
        if (capacity is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (start.HasValue && !(start >= 0 && start <= initial.Duration))
            throw new ArgumentOutOfRangeException(nameof(start));
        Rig = initial.Rig;
        limit = capacity;
        this.nativeClocks = nativeClocks;
        mixerInput = mixer;
        layers.Add(Create(initial, start));
    }

    internal MotionPlayer(StateClip initial, int capacity)
    {
        if (capacity is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(capacity));
        Rig = initial.Clip.Rig;
        limit = capacity;
        nativeClocks = true;
        layers.Add(Create(initial.Clip, null, initial.Inputs, initial.Rates));
    }

    internal MotionPlayer(BlenderPlayer initial, int capacity)
    {
        if (capacity is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(capacity));
        Rig = initial.Rig;
        limit = capacity;
        nativeClocks = true;
        layers.Add(new(null, 0, initial));
    }

    internal MotionPlayer(NestedMachine initial, int capacity, bool borrowed = false)
    {
        Rig = initial.Player.Rig;
        limit = capacity;
        nativeClocks = true;
        layers.Add(new(null, 0, nested: initial, borrowed: borrowed));
    }

    internal MotionPlayer(BlenderPlayer owner, BlenderPlayer.Node shared, int capacity)
    {
        Rig = owner.Rig;
        limit = capacity;
        nativeClocks = true;
        layers.Add(new(null, 0, borrowed: true) { SharedGroup = shared, GroupOwner = owner });
    }

    private Layer Create(MotionClip clip, double? start, BlenderBindings? inputs = null, ClipRates? rates = null)
    {
        if (clip.Additive && !mixerInput) throw new NotSupportedException($"Additive clip without base: {clip.Name}.");
        if ((clip.Cropped || clip.EnforcedDuration != 0 || clip.Rate <= 0 || clip.PingPong != PingPongMode.Off) && !nativeClocks)
            throw new NotSupportedException($"Trimmed, retimed, reversed or ping-pong controls require native clocks: {clip.Name}.");
        var layer = new Layer(clip, start ?? clip.Start) { Inputs = inputs, Rates = rates };
        if (nativeClocks)
        {
            if (rates != null) layer.Rate = rates.Read(clip);
            if (inputs != null || rates != null)
            {
                layer.CopyInputs();
                start ??= layer.Fraction is float fraction ? ClipClock.ControlledStart(clip, fraction)
                    : ClipClock.FreshStart(clip, layer.Start, (float)layer.Rate);
            }
            layer.Clock = new(clip, start);
            layer.Time = layer.Clock.Local;
        }
        return layer;
    }

    /// <summary>AE 65237 leaf input, before the next update. Caller resolves the prediction offset.</summary>
    public PlayingMotion Playing(CacheSampler? cache, float offset, float weight = 1, bool mirrored = false)
    {
        if (layers.Count != 1 || layers[0].Clock is not { } clock)
            throw new InvalidOperationException("Expected one native clip clock.");
        return new(cache, clock.Local + offset, (float)layers[0].Rate, weight, mirrored || layers[0].Clip.Mirrored);
    }

    /// <summary>AE 65237, active transition stack. Visit destinations newest first.</summary>
    public PlayingClip[] Collect(Func<MotionClip, CacheSampler?> cache, float offset) => Collect(cache, offset, 1, 1);

    internal PlayingClip[] Collect(Func<MotionClip, CacheSampler?> cache, float offset, float pose, float motion)
    {
        if (!nativeClocks || !float.IsFinite(offset))
            throw new InvalidOperationException("Expected native clocks and a finite prediction offset.");
        return new MovementVisit(cache, offset).Collect(this, pose, motion);
    }

    IEnumerable<MovementEdge> IMovementNode.Movement(MovementVisit visit, MovementPath path)
    {
        float pose = path.Pose, motion = path.Motion;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            var l = layers[i];
            var fade = l.Fade;
            float w = fade?.PredictedWeight(l.Age, visit.Offset) ?? 1;
            float m = fade?.Root switch { RootSource.From => 0, RootSource.To => 1, _ => w };
            // C44592 visits the destination before C445D8 reduces the
            // source weights. Even a repeated destination consumes weight.
            IMovementNode destination = l.Nested?.Player ?? l.SharedGroup ??
                l.OutputTree?.MovementRoot ?? (IMovementNode)l.Clock!;
            yield return new(destination, new(pose * w, motion * m, (float)l.Rate));
            pose *= 1 - w;
            motion *= 1 - m;
        }
    }

    /// <summary>A two-child blend, useful for testing one interval of a speed ladder.</summary>
    public static MotionPlayer Blend(MotionClip a, MotionClip b, double weight, Timing timing, int master = -1)
    {
        if (!(weight >= 0 && weight <= 1) || master is < -1 or > 1)
            throw new ArgumentOutOfRangeException(nameof(weight));
        var player = new MotionPlayer(a);
        player.Transition(b, new Fade(1, timing));
        player.layers[1].FixedWeight = weight;
        player.layers[1].Master = master;
        return player;
    }

    /// <summary>Supply a resolved speed for every active instance of this clip until changed.</summary>
    public void SetRate(MotionClip clip, double rate)
    {
        if (layers.Any(l => l.Sync != null)) throw new NotSupportedException("Cannot change a synchronized rate during a fade.");
        if (!float.IsFinite((float)rate) || !nativeClocks && rate <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        if (!layers.Any(l => l.Clip == clip)) throw new ArgumentException("Inactive clip.");
        foreach (var l in layers)
            if (l.Clip == clip) l.Rate = rate;
    }

    /// <summary>Change the resolved second-child weight of a live two-child blender.</summary>
    public void SetBlendWeight(double weight)
    {
        if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        if (layers.Count < 2 || layers[1].FixedWeight == null)
            throw new InvalidOperationException("No active two-child blender.");
        layers[1].FixedWeight = weight;
    }

    public void Transition(MotionClip destination, Fade? fade, IReadOnlyCollection<string>? markers = null,
        double? entry = null, int? targetState = null) =>
        Transition(destination, fade, null, targetState, markers, entry);

    // Both ends name the same active record. A cut retains the control.
    // B1BB97 copies the sync clock before a blend restarts playback; an
    // explicit reset instead reactivates during enumeration (B1B81D).
    internal GraphClock? ReenterClip(Fade? fade, bool wrapped, BlenderBindings? inputs)
    {
        if (layers is not [{ Leaf: { } clip, Borrowed: false, Modifiers: null } source] || wrapped)
            throw new NotSupportedException("Clip re-entry requires one direct, independently owned control.");
        if (fade == null) return null;
        if (inputs != null || source.Inputs != null || fade.Live?.UsesClock == true)
            throw new NotSupportedException("Bound clip re-entry requires a distinct generator.");
        var clock = source.Clock!;
        GraphClock Published() => GraphClock.From(clip, clock.Local, rate: (float)source.Rate, returning: clock.Returning);
        var before = Published();
        if (fade.Reentry == Reentry.Reset) ActivationChanged?.Invoke(clip, false);
        clock.Reenter(fade.Reentry, (float)fade.Seconds, source.Start, (float)source.Rate);
        if (fade.Reentry == Reentry.Reset) ActivationChanged?.Invoke(clip, true);
        source.Time = clock.Local;
        return fade.Reentry == Reentry.Reset ? Published() : before;
    }

    internal void BeginEffect(GeneratorEffect effect, NestedMachine.TreeFactory compile, NestedMachine.Factory create)
    {
        if (layers is not [{ Leaf: { } previous, Modifiers: null, Fraction: null, Borrowed: false }] ||
            !(BlenderPlayer.IsTree(effect.Destination) || effect.Destination is hkbClipGenerator destination &&
                (PlaybackMode)destination.m_mode is PlaybackMode.MODE_SINGLE_PLAY or PlaybackMode.MODE_LOOPING))
            throw new NotSupportedException("Expected an ordinary clip source and a playable generator destination.");
        var tree = compile(effect.Saved, create, null, null, this, effect);
        layers[0] = new(null, 0, tree);
        foreach (var clip in tree.ActiveClips)
            if (clip != previous) ActivationChanged?.Invoke(clip, true);
        if (!tree.ActiveClips.Contains(previous)) ActivationChanged?.Invoke(previous, false);
        foreach (var (clip, seconds) in tree.ControlSeeks) Seeked?.Invoke(clip, seconds);
    }

    private void EndEffect(BlenderPlayer tree)
    {
        var (clip, clock, rate, start, speed, rates) = tree.EffectDestination();
        layers[0] = new(clip, clock.Local) { Clock = clock, Rate = rate, Start = start, Speed = speed, Rates = rates,
            Inputs = tree.Effect!.DestinationInputs };
    }

    internal void Transition(MotionClip destination, Fade? fade, StateModifiers? modifiers, int? targetState,
        IReadOnlyCollection<string>? markers = null, double? entry = null, BlenderBindings? inputs = null,
        ClipRates? rates = null)
    {
        if (destination.Rig != Rig) throw new ArgumentException("Bind clips to the same rig.");
        if (destination.Additive && !mixerInput) throw new NotSupportedException($"Additive clip without base: {destination.Name}.");
        if (!nativeClocks && (destination.Additive || Destination?.Additive == true))
            throw new NotSupportedException("Additive mixer transitions require native clocks.");
        if (!nativeClocks && fade != null && (destination.SparseNormal || Destination?.SparseNormal == true))
            throw new NotSupportedException("Sparse normal transitions require native clocks.");
        if (markers != null && fade?.Timing != Timing.Markers)
            throw new ArgumentException("Marker selection requires marker synchronization.");
        if (entry.HasValue && (fade?.Timing != Timing.Independent || !(entry >= 0 && entry <= destination.Duration)))
            throw new ArgumentException("Invalid independent destination time.");
        if (nativeClocks && markers == null && entry == null && modifiers == null && inputs == null &&
            CanTakeControl(destination, fade))
        {
            var source = layers[0].Tree ?? NestedTree!;
            var direct = Create(destination, null, rates: rates);
            var retained = source.YieldControl(destination, direct.Clock!);
            if (retained != null)
            {
                direct.Clock = retained;
                direct.Time = retained.Local;
            }
            if (fade == null)
            {
                Deactivate(1);
                layers[0] = direct;
                if (retained == null) ActivationChanged?.Invoke(destination, true);
                return;
            }
            direct.ControlSource = source;
            direct.Fade = fade;
            direct.TargetState = targetState;
            Append(direct, notify: retained == null);
            return;
        }
        if (fade == null)
        {
            if (nativeClocks && ReturningClip(destination))
                throw new NotSupportedException("A cut to a still-fading clip is not verified.");
            Deactivate(layers.Count);
            layers.Clear();
            layers.Add(Create(destination, null, inputs, rates));
            DestinationModifiers = modifiers;
            ActivationChanged?.Invoke(destination, true);
            return;
        }
        if (!(fade.Seconds >= 0 && fade.Seconds <= float.MaxValue) ||
            !(fade.StartFraction >= 0 && fade.StartFraction <= 1) ||
            !Enum.IsDefined(fade.Curve) || !Enum.IsDefined(fade.Timing) ||
            !Enum.IsDefined(fade.Root) || !Enum.IsDefined(fade.Reentry) || !Enum.IsDefined(fade.Events))
            throw new ArgumentException("Invalid blending effect.");
        Layer previous = layers[^1];
        if (nativeClocks && ReturningClip(destination))
        {
            ReturnClip(destination, fade, targetState, modifiers, inputs, entry);
            return;
        }
        if (nativeClocks && layers.Count == 1 && destination == previous.Leaf && entry == null && markers == null)
        {
            // B1B875/B1BB43: one child, no destination seek, even with flag 2.
            ReenterClip(fade, modifiers != null, inputs);
            return;
        }
        var next = Create(destination, entry, inputs, rates);
        next.SeekOnEntry = entry == null && fade.Timing == Timing.Independent;
        if (!nativeClocks && entry == null && fade.StartFraction != 0)
            next.Time = destination.Duration * fade.StartFraction;
        next.Modifiers = modifiers;
        next.Fade = fade;
        next.TargetState = targetState;
        var active = layers.FindLast(l => l.Leaf == destination);
        if (nativeClocks && active != null)
            throw new NotSupportedException("Native effects require distinct active generators.");
        if (fade.Timing != Timing.Independent && (previous.Tree != null || previous.Nested != null))
            ConnectTree(next);
        else if (fade.Timing != Timing.Independent)
        {
            if (!nativeClocks && (!previous.Clip.Loop || !destination.Loop))
                throw new NotSupportedException("Analytical sync requires two cyclic clips.");
            IEnumerable<SyncPoint> Points(MotionClip c) => fade.Timing == Timing.Markers
                ? c.Points.Where(p => markers == null || markers.Contains(p.Name)) : [];
            if (nativeClocks)
            {
                if (markers != null && Points(previous.Clip).Select(p => p.Name).Intersect(
                    Points(destination).Select(p => p.Name)).Count() != markers.Count)
                    throw new ArgumentException("Expected distinct markers present in both clips.");
                // AE8DED publishes an inactive clock at zero on activation.
                // AE82BD writes the signed minimum back on the first update;
                // a later transition observes the new rate, not the saved one.
                if (previous.Inputs == null && previous.Rate != previous.Clip.Rate &&
                    previous.Rate != ClipClock.UpdateRate((float)previous.Clip.Rate))
                    throw new NotSupportedException("Native sync after a manual rate override.");
                if (layers.Count > 1 && markers != null)
                    throw new NotSupportedException("Marker subsets require a direct source clip.");
                next.Sync = new(fade.Timing == Timing.Duration ? [] : markers);
            }
            else
            {
                var link = new PhaseMap(previous.Clip.PlayDuration, Points(previous.Clip), destination.PlayDuration, Points(destination));
                if (markers != null && link.Shared.Count != markers.Count)
                    throw new ArgumentException("Expected distinct markers present in both clips.");
                next.Link = link;
                next.Time = destination.Local(link.At(previous.Time).Time);
            }
        }
        else if (active != null && (fade.Reentry == Reentry.Continue ||
            (fade.Reentry == Reentry.Default && destination.Loop)))
        {
            if (layers.Count == 1) return; // identical generators share a clock and emit each cue once
            next.Time = active.Time;
            next.Rate = active.Rate;
        }
        if (active != null && fade.Reentry == Reentry.Reset)
            active.Time = next.Time;
        Append(next);
    }

    private void ReturnClip(MotionClip clip, Fade fade, int? target, StateModifiers? modifiers,
        BlenderBindings? inputs, double? entry)
    {
        bool direct = fade.Timing == Timing.Independent && layers.All(l => l.Leaf != null && l.Sync == null);
        bool nested = layers.Count == 3 && limit >= 3 && layers[0].Leaf == clip && clip.Loop &&
            fade.Reentry == Reentry.Default && layers.All(l => !l.Borrowed && l.RepeatedBy == null &&
                (l.Fade == null || l.Fade is { StartFraction: 0, Live: null } && l.Fade.Events == fade.Events)) &&
            (layers[1].Nested != null && fade.Timing == Timing.Independent &&
                (layers[2].Leaf != null && layers[1].Fade!.Timing == layers[2].Fade!.Timing ||
                 layers[2].Nested != null && fade.Events == TransitionEvents.Both) ||
             // B -> A -> child -> B: the first independent effect publishes
             // an inactive source, so a sync connection starts without a seek.
             layers[1].Leaf != null && layers[1].Sync == null && layers[2].Nested != null &&
                fade.Timing == layers[2].Fade!.Timing);
        static bool Independent(Fade? f) => f is { Timing: Timing.Independent, StartFraction: 0 } &&
            f.Live is null or { UsesClock: false, BindsFraction: false };
        bool wrapped = layers is [{ Leaf: { Loop: true } source, Modifiers: { } live, Borrowed: false },
                { Tree.Machines.Length: 0, Fade: { } first }] && source == clip && live == modifiers &&
            !live.HasGeneration && !live.HasSharedList && Independent(first) && Independent(fade) &&
            fade.Reentry == Reentry.Default && limit >= 2;
        bool plain = (direct || nested) && fade is { StartFraction: 0, Live: null } &&
            modifiers == null && layers.All(l => l.Modifiers == null);
        if (!(plain || wrapped) || inputs != null || entry != null || layers.Any(l => l.Inputs != null))
            throw new NotSupportedException("Expected a return to an unbound clip in a verified stack.");
        var old = layers.FindLast(l => l.Leaf == clip)!;
        // The new destination owns the active record. Older effects still
        // consume the same generated pose, even on their retirement step.
        var clock = old.Clock!;
        if (fade.Reentry == Reentry.Reset) ActivationChanged?.Invoke(clip, false);
        clock.Reenter(fade.Reentry, (float)fade.Seconds, old.Start, (float)old.Rate);
        var next = new Layer(clip, clock.Local) { Clock = clock, Rate = old.Rate, Rates = old.Rates, Fade = fade, TargetState = target,
            Modifiers = modifiers };
        if (fade.Timing != Timing.Independent) ConnectTree(next);
        foreach (var layer in layers)
            if (layer.Leaf == clip)
            {
                layer.RepeatedBy = next;
                layer.Time = clock.Local;
            }
        Append(next, notify: fade.Reentry == Reentry.Reset);
    }

    // A delayed edge can fire again while the old state's local transitions
    // are still enabled. Keep both effects, but enumerate the target once.
    internal bool RepeatMachine(hkbStateMachine saved, Fade? fade, int target, int? entry)
    {
        if (layers is not [{ Leaf: not null, Modifiers: null }, { Nested: { } child, Borrowed: false,
                Modifiers: null, Fade: { } first } previous] || child.Saved != saved ||
            previous.TargetState != target || entry.HasValue || limit < 2 || child.Referenced ||
            child.PendingRebuild || fade is not { StartFraction: 0, Live: null, Reentry: Reentry.Default } ||
            first != fade || !child.PublishedClock.Loop) return false;
        var next = new Layer(null, 0, nested: child, borrowed: true) { Fade = fade, TargetState = target };
        if (fade.Timing != Timing.Independent) ConnectTree(next);
        previous.TransferTo(next);
        Append(next, notify: false);
        return true;
    }

    internal GraphClock? ReenterMachine(hkbStateMachine saved, Fade? fade, int? entry, MotionPlayer root,
        NestedMachine.Factory create)
    {
        if (layers is not [{ Nested: { } child, Borrowed: false, Modifiers: null }] ||
            !ReferenceEquals(saved, child.Saved)) return null;
        if (fade is not { Timing: Timing.Independent, StartFraction: 0 } || fade.Live?.UsesClock == true)
            throw new NotSupportedException($"Unsupported self effect on {saved.m_name}.");
        if (fade.Reentry == Reentry.Reset)
        {
            // B1B81D requests reactivation during enumeration. The new
            // control, not the outgoing publication, supplies the delta.
            if (child.Referenced || child.Player.layers.Any(l => l.Leaf == null || l.Modifiers != null) ||
                saved.m_states.Any(s => MachineRuntime.Playback(s) is not hkbClipGenerator))
                throw new NotSupportedException("A machine reset requires direct clips.");
            var replacement = child.Reset(create, entry);
            // Enumeration resets a retained leaf immediately. Other
            // controls retire in old record order after activation.
            var clip = replacement.Player.Destination!;
            if (child.Player.IsActive(clip)) ActivationChanged?.Invoke(clip, false);
            layers.Clear();
            Append(new(null, 0, nested: replacement));
            foreach (var old in child.Player.ActiveLeaves)
                if (old != clip) ActivationChanged?.Invoke(old, false);
            return replacement.Player.PublishedClock;
        }
        RebuildChildren(root);
        var clock = child.Player.PublishedClock;
        var mode = fade.Reentry == Reentry.Default ? clock.Loop ? Reentry.Continue : Reentry.Blend : fade.Reentry;
        child.Reenter(fade with { Reentry = mode }, entry);
        return clock;
    }

    // ACE230 visits live records, including the sources of unfinished
    // effects. B1BB97 has already copied the clock used for this update.
    private GraphClock? beforeRestart;
    internal void RestartDescendants(Fade fade)
    {
        beforeRestart = PublishedClock;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            var layer = layers[i];
            // ACE230 visits the shared machine through its owning destination.
            if (layer.TransferredOut && (layers.Count == 1 ||
                i+1 < layers.Count && layers[i+1].Nested == layer.Nested)) continue;
            if (layer.Borrowed || layer.RepeatedBy != null || layer.Sync != null || layer.CarriedOverlay != null)
                throw new NotSupportedException("Re-entry requires independent, unshared descendants.");
            foreach (var child in layer.Machines) child.Reenter(fade, null);
            layer.Tree?.Reenter(fade);
            if (layer.Clock != null && layer.Fraction == null)
            {
                layer.Clock.Reenter(Reentry.Blend, fade.CurrentSeconds, layer.Start, (float)layer.Rate);
                layer.Time = layer.Clock.Local;
            }
        }
    }

    // AF14B1 reuses the saved machine, even across a change in parent type.
    // The destination owns its update. The older path still consumes its pose.
    internal NestedMachine? ReleaseMachine(hkbStateMachine saved)
    {
        if (layers is not [{ Nested: { } child, Borrowed: false } source] || child.Saved != saved ||
            child.Referenced || child.PendingRebuild) return null;
        source.ReleaseChild();
        return child;
    }

    private static bool CanTransfer(Fade? fade) => fade == null ||
        fade is { Timing: Timing.Independent, StartFraction: 0, Reentry: Reentry.Default,
            Live: null or { UsesClock: false, BindsFraction: false } };

    internal bool TakeMachine(hkbStateMachine saved, Fade? fade, int target, Func<StateModifiers?> activate,
        hkbGenerator? path, MotionPlayer root)
    {
        if (path is hkbModifierGenerator wrapper && wrapper.m_generator == saved &&
            fade is null or { Timing: Timing.Independent, StartFraction: 0, Live: null, Reentry: Reentry.Default } &&
            ParentTree?.ReleaseArm(wrapper, out var group, fade == null && PendingChildren
                ? child => child.Rebuild(this, root) : null) is { } retained)
        {
            // A direct wrapper takes the effect's destination mask.
            return Adopt(retained, group, false);
        }
        if (PendingChildren) return false;
        var tree = layers is [{ Tree: { } direct, Modifiers: null }] ? direct : null;
        bool throughParent = tree == null;
        if (throughParent)
        {
            if (path != saved || fade is not (null or { Timing: Timing.Independent, StartFraction: 0, Live: null,
                    Reentry: Reentry.Default or Reentry.Blend })) return false;
            tree = NestedMixedTree;
        }
        else if (!CanTransfer(fade)) return false;
        if (tree?.ReleaseMachine(saved) is not { } child) return false;
        // The retiring parent still samples the machine through its pair.
        // Only the bare destination can restart the descendant controls.
        if (throughParent && fade != null && (fade.Reentry == Reentry.Blend || !child.PublishedClock.Loop))
            child.Reenter(fade with { Reentry = Reentry.Blend }, null);
        return Adopt(child, activate(), fade != null);

        bool Adopt(NestedMachine machine, StateModifiers? modifiers, bool fromTree)
        {
            var next = new Layer(null, 0, nested: machine) { Fade = fade, TargetState = target,
                Modifiers = modifiers, TransferredFromTree = fromTree };
            if (fade == null)
            {
                Deactivate(1);
                layers.Clear();
            }
            Append(next, notify: false);
            return true;
        }
    }

    // The effect sees distinct saved generators, but AF14B1 reaches the
    // same active machine. Only a bare destination re-enters that machine.
    internal bool RewrapMachine(hkbGenerator? saved, Fade? fade, int target, MotionPlayer root,
        Func<StateModifiers?> activate)
    {
        if (layers is not [{ Nested: { } child, Borrowed: false } source] || child.Referenced ||
            fade is not (null or { Timing: Timing.Independent, StartFraction: 0,
                Live: null, Reentry: Reentry.Default or Reentry.Continue or Reentry.Blend })) return false;
        static bool Wraps(hkbGenerator? node, hkbStateMachine machine) =>
            node is hkbModifierGenerator { m_modifier: BSIsActiveModifier, m_generator: var inner }
                && inner == machine;
        bool bare = saved == child.Saved;
        if (bare ? !Wraps(source.Modifiers?.Saved, child.Saved) :
            source.Modifiers != null || !Wraps(saved, child.Saved)) return false;
        if (bare) RebuildChildren(root);
        var next = new Layer(null, 0, nested: child) { Fade = fade, TargetState = target, Modifiers = activate() };
        if (bare && fade != null && (fade.Reentry == Reentry.Blend ||
            fade.Reentry == Reentry.Default && !child.PublishedClock.Loop))
            child.Reenter(fade with { Reentry = Reentry.Blend }, null);
        source.ReleaseChild();
        if (fade == null)
        {
            Deactivate(1);
            layers.Clear();
        }
        Append(next, notify: false);
        return true;
    }

    // When the destination discovers a machine through a new parent,
    // AF14B1 keeps the active record. The original parent can still supply
    // the delta and mask until its own effect retires.
    private Layer? previousParent;
    // A synchronized machine edge wins +78 over an independent descriptor.
    // The old descriptor still supplies +84 to the shared record only.
    internal readonly record struct RetainedPath(MotionPlayer Owner, bool Muted, float? Step = null);
    private MotionPlayer? armOwner;
    private void ForgetParent() => (previousParent, armOwner) = (null, null);

    // AF14B1 can also find a live record on a later descent, after one
    // of the parents spent time in a different state. The first path in
    // destination-first order owns the update, regardless of which returned.
    private void JoinMachine(int index, NestedMachine returning)
    {
        var player = returning.Player;
        if (player.DirectClip == null || player.Borrowed || player.previousParent != null ||
            returning.MachineCut() is not { } saved || ActiveGenerators.Unwrap(saved) is not hkbStateMachine target)
            return;
        for (int j = layers.Count - 1; j >= 0; j--)
        {
            if (layers[j] is not { Borrowed: false, Nested: { } peer } || peer.Player.previousParent != null ||
                peer.Player.layers is not [{ Borrowed: false, Nested: { Referenced: false } child } live] ||
                child.Saved != target) continue;
            int first = Math.Max(index, j), last = Math.Min(index, j);
            for (int k = first; k > last; k--)
                if (layers[k].Fade?.Timing != Timing.Independent) return;
            if (peer.ChangingState && peer.DirectCut() == null) return;
            bool same = live.Modifiers?.Saved == saved;
            var next = new Layer(null, 0, nested: child)
            {
                TargetState = returning.Runtime.PlaybackState.m_stateId,
                Modifiers = same ? live.Modifiers : returning.ActivatePath(saved)
            };
            player.Deactivate(1);
            player.layers[0] = next;
            // If both parents cut, only the incoming edge survives. Do
            // not keep the departing parent's suppression or delta.
            var source = peer.ChangingState || index > j ? live : next;
            source.ReleaseChild();
            if (same) source.RepeatedBy = source == live ? next : live;
            if (!peer.ChangingState) layers[first].Nested!.Player.previousParent = layers[last];
            player.RefreshSync([]);
            returning.FinishRebuild();
            return;
        }
    }

    // Both parent dispatches have completed. A cut can drop either incoming
    // edge while the effect joining the two parents continues to run.
    private static void CutTransfer(NestedMachine previous, NestedMachine current)
    {
        var target = current.Player;
        if (target.armOwner != null ||
            previous.Player.layers is not [{ TransferredOut: true, Nested: { } child } old] ||
            target.layers is not [{ Borrowed: false, Nested: { } shared } live] || child != shared ||
            previous.ChangingState && previous.DirectCut() == null ||
            current.ChangingState && current.DirectCut() == null)
            throw new NotSupportedException("Changing a parent during a nested machine transfer.");

        if (!previous.ChangingState)
        {
            // The former source becomes the sole owner again. A repeated
            // modifier belongs to the surviving edge too, without a reset.
            live.TransferTo(old);
            if (old.RepeatedBy == live)
            {
                old.RepeatedBy = null;
                live.RepeatedBy = old;
            }
        }
        target.ForgetParent();
    }

    internal NestedMachine EnterMachine(NestedMachine.Factory create, hkbStateMachine machine, int? entry,
        NestedMachine.ForcedEntry? below, Fade? fade, Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate,
        MotionPlayer root)
    {
        MotionPlayer? recipient = null;
        MotionPlayer? Reuse(hkbStateMachine incoming, hkbGenerator saved)
        {
            bool blend = layers.Count == 1 && fade is { Timing: Timing.Independent, StartFraction: 0,
                Live: null, Reentry: Reentry.Blend };
            if (entry != null || below != null || IsActive(machine) || !blend && !CanTransfer(fade) ||
                layers.Any(l => !CanTransfer(l.Fade))) return null;
            var target = ActiveGenerators.Unwrap(saved);
            foreach (var parent in layers)
            {
                if (parent.Nested is not { Referenced: false, ChangingState: false } old || parent.Borrowed ||
                    old.Player.layers is not [{ Borrowed: false } arm] || old.Player.previousParent != null) continue;
                // B2A21E retires the old clips in descriptor order. On a
                // cut, a concurrent child edge must release its own source
                // at the arm's position, not after the last ordinary leaf.
                if (layers.Count == 1 && !blend && fade?.Live == null && arm.Modifiers == null &&
                    arm.Tree?.ReleaseArm(saved, out var group, fade == null && old.PendingRebuild
                        ? child => child.Rebuild(recipient!, root) : null) is { } live)
                {
                    recipient = new(live, incoming.m_maxSimultaneousTransitions)
                        { DefaultEvents = DefaultEvents, DestinationModifiers = group };
                    return recipient;
                }
                if (incoming != machine) continue;
                bool same = arm.Modifiers?.Saved == saved;
                if (!same && (arm.Modifiers?.Saved.m_modifier is not (null or BSIsActiveModifier) ||
                    saved != target && saved is not hkbModifierGenerator { m_modifier: BSIsActiveModifier })) continue;
                MotionPlayer next;
                if (arm.Nested is { Referenced: false } child && child.Saved == target)
                    next = new(child, machine.m_maxSimultaneousTransitions) { DefaultEvents = DefaultEvents };
                else if (arm.Tree is { IndependentMachinePair: true, SavedRoot: hkbBlenderGenerator pair } tree &&
                    pair == target && ActiveGenerators.FixedSlots(pair) && layers.Count == 1 && !blend && fade?.Live == null)
                    next = new(tree, machine.m_maxSimultaneousTransitions) { DefaultEvents = DefaultEvents };
                else continue;
                next.previousParent = parent;
                next.DestinationModifiers = same ? arm.Modifiers : activate(saved, next);
                if (same) arm.RepeatedBy = next.layers[0];
                arm.ReleaseChild();
                return next;
            }
            return null;
        }
        var result = create(machine, entry, below: below, reuse: Reuse);
        if (recipient != null)
        {
            result.Player.previousParent = layers[0];
            result.Player.armOwner = recipient;
        }
        return result;
    }

    // AF1732 writes +84 independently of the delta parent. A bare direct
    // destination gets the effect's own mask after the source was visited.
    private int MachineMask(int i, int j) => i > 0 && (layers[i].Tree?.Transferred(j) == true ||
        layers[i-1].TransferredOut && layers[i-1].Nested == layers[i].Machines[j] &&
            (layers[i].Tree != null || layers[i].Modifiers != null) ||
        layers[i].TransferredFromTree && layers[i].Modifiers != null)
        ? i-1 : i;

    internal void Transition(NestedMachine nested, Fade? fade, int targetState, StateModifiers? modifiers,
        bool deferRebuild = false, bool borrowed = false)
    {
        if (fade != null && !(fade.StartFraction >= 0 && fade.StartFraction <= 1))
            throw new NotSupportedException("Invalid nested destination start fraction.");
        if (nested.Player.Rig != Rig ||
            IsActive(nested.Saved) ||
            (nested.Player.DestinationModifiers is { } inner &&
                (SharesModifiers(inner) || modifiers?.ExclusiveNodes.Overlaps(inner.ExclusiveNodes) == true)))
            throw new NotSupportedException("Expected disjoint nested machines on the same rig.");
        MotionClip? overlay = null;
        if (nested.Player.ActiveLeaves.FirstOrDefault(IsActive) is { } overlap)
        {
            if (!deferRebuild && !borrowed && modifiers == null && !nested.Referenced && CanTransfer(fade) &&
                layers is [{ Leaf: not null, Inputs: null, Modifiers: null, Borrowed: false } direct] &&
                nested.Player.layers is [{ Tree: { } destination, Modifiers: null }] && destination.HasFixedControl(overlap))
            {
                // AF14B1 keeps the original control. The new descriptor
                // owns the visit, while the direct source still samples it.
                destination.RestoreControls(new() { [overlap] = new(direct.Clock!, LastDelta, direct.Speed) }, publish: true);
                nested.Player.LastDelta = destination.LastDelta;
                direct.ReleaseChild();
            }
            else if (deferRebuild || layers.Count != 1 || layers[0].Nested is not { } source ||
                source.ChangingState || source.Player.ActiveTransitions != 0 ||
                source.Player.DestinationTree is not { } from || nested.Player.DestinationTree is not { } to ||
                fade is { Timing: not Timing.Independent } or { StartFraction: not 0 } ||
                nested.Player.ActiveLeaves.Any(c => c != overlap && IsActive(c)) ||
                !to.InheritOverlay(from, overlap))
                throw new NotSupportedException($"Unsupported shared descendant clip: {overlap.Name}.");
            overlay = overlap;
        }
        if (fade == null)
        {
            Deactivate(layers.Count);
            layers.Clear();
        }
        var next = new Layer(null, 0, nested: nested, borrowed: borrowed) { Fade = fade, TargetState = targetState, Modifiers = modifiers,
            CarriedOverlay = overlay,
            SeekOnEntry = fade?.Timing == Timing.Independent };
        if (fade != null && fade.Timing != Timing.Independent) ConnectTree(next);
        if (deferRebuild) layers.Add(next);
        else Append(next);
    }

    // ACFE90 can start more than one edge before the single ACFE4A rebuild.
    // Layers compose oldest first; new records activate destination first.
    internal void FinishNestedBatch(int count)
    {
        for (int i = layers.Count - 1; i >= layers.Count - count; i--) NotifyInitial(layers[i]);
        RefreshSync([]);
    }

    // The destination points to the exact generator underneath the
    // outgoing latch. Even a zero-duration Continue retains both edges
    // through generation when it starts on the second event pass.
    internal bool RetainTree(hkbGenerator saved, hkbGenerator group, Fade? fade, int targetState, int? entry,
        Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate)
    {
        if (layers.Count != 1 || DestinationTree is not { } tree || tree.SavedRoot != group) return false;
        if (fade == null)
        {
            // AF10B0 sees the same child pointer beneath the new wrapper.
            // Keep its weights, mode, clip clocks and clone.
            var previous = DestinationModifiers;
            DestinationModifiers = activate(saved, this);
            tree.RefreshSync();
            if (previous != DestinationModifiers) previous?.Run(ModifierPass.Deactivate);
            return true;
        }
        if (entry != null || group != saved ||
            DestinationModifiers?.Saved is not { m_modifier: BSIsActiveModifier { m_enable: true } } wrapper ||
            wrapper.m_generator != saved ||
            fade is not { Timing: Timing.Independent, Live: null, StartFraction: 0,
                Reentry: Reentry.Continue, Root: RootSource.Blend }) return false;
        RefreshDescendants();
        var next = new Layer(null, 0, tree) { Fade = fade, TargetState = targetState };
        layers[0] = new(null, 0) { Modifiers = DestinationModifiers, UnwrappedBy = next };
        layers.Add(next);
        RefreshSync([]);
        return true;
    }

    internal void Transition(BlenderPlayer tree, Fade? fade, int targetState, StateModifiers? modifiers = null,
        MotionPlayer? carried = null)
    {
        // A newly activated blender doesn't restart its already live arm,
        // even with a zero-duration Blend effect on the incoming edge.
        bool mixedBlend = fade is { Timing: Timing.Independent, StartFraction: 0, Live: null, Reentry: Reentry.Blend }
            && ActiveGenerators.MixedMachinePair(tree.SavedRoot);
        if (tree.TookMachine && fade is { Timing: not Timing.Independent } ||
            layers[^1].TransferredOut && !CanTransfer(fade) && !mixedBlend)
            throw new NotSupportedException("A shared machine requires an independent stance transition.");
        if (tree.Rig != Rig || tree.ActiveClips.Any(c => IsActive(c) && !OwnsArm(c)) ||
            tree.Machines.Any(m => m.Player.ActiveLeaves.Any(IsActive)))
            throw new NotSupportedException("Expected disjoint machines on the same rig.");
        if (tree.Machines.Any(m => IsActive(m.Saved)))
            throw new NotSupportedException("Expected distinct active child machines.");
        if (fade != null && (!(fade.StartFraction >= 0 && fade.StartFraction <= 1) ||
            !Enum.IsDefined(fade.Curve) || !Enum.IsDefined(fade.Events) || !Enum.IsDefined(fade.Reentry)))
            throw new NotSupportedException("Invalid blending effect for a blender destination.");
        var next = new Layer(null, 0, tree) { Fade = fade, TargetState = targetState, Modifiers = modifiers,
            SeekOnEntry = fade?.Timing == Timing.Independent };
        var previous = layers.FindLast(l => l.Tree?.SavedRoot != null && ReferenceEquals(l.Tree.SavedRoot, tree.SavedRoot) &&
            l.Modifiers == modifiers);
        var shared = SharedArms(tree);
        if (fade is { Timing: Timing.Independent, StartFraction: not 0 } && (shared != null || tree.Machines.Length > 0))
            throw new NotSupportedException("Destination fraction seeks require a disjoint tree without machine arms.");
        if (previous != null)
        {
            bool independent = (fade == null || fade.Timing == Timing.Independent) && layers.All(l => l.Sync == null);
            // The new destination seeks the shared tree. The old occurrence
            // still consumes its pose, without a second clock or seek pass.
            bool synchronized = fade is { Timing: Timing.Markers, Reentry: Reentry.Default, Live: null } &&
                layers.All(l => l.Tree is { Machines.Length: 0, Sync.Loop: true } && l.Modifiers == null &&
                    (l.Fade == null || l.Sync != null));
            if (tree.SavedRoot is not hkbBlenderGenerator || !(independent || synchronized) ||
                (fade != null && previous == layers[^1]))
                throw new NotSupportedException($"Unsupported live blender return: {tree.SavedRoot?.m_name}.");
            // AF1732 stores each effect's child flags after descending into
            // the older effects. The newest edge to the same root wins.
            foreach (var layer in layers)
                if (layer == previous || layer.RepeatedBy == previous) layer.RepeatedBy = next;
        }
        if (previous != null && fade?.Reentry == Reentry.Reset)
        {
            tree.Reset(shared!, ActivationChanged);
            modifiers?.Run(ModifierPass.Deactivate);
            modifiers?.Run(ModifierPass.Activate);
        }
        if (fade == null)
        {
            Deactivate(layers.Count, shared);
            layers.Clear();
        }
        else if (fade.Timing != Timing.Independent) ConnectTree(next);
        if (fade != null) next.ClipPeer = carried?.layers[0];
        if (shared != null && carried != null) shared.SiblingControl = carried.Destination;
        Append(next, shared, notify: carried == null);
        if (previous != null && fade is { Reentry: not Reentry.Reset })
        {
            tree.Reenter(fade);
            // A second-pass return can be sampled before any other update.
            foreach (var layer in layers) layer.Tree?.Recompose(controlsChanged: true);
        }
    }

    private static void ConnectTree(Layer to)
    {
        if (to.Fade is not { Timing: Timing.Markers })
            throw new NotSupportedException("Expected synchronized trees.");
        // A synchronized tree can have an inactive publication on entry.
        // SyncPair tests both live frequencies again on every rebuild.
        to.Sync = new();
    }

    private void Append(Layer next, BlenderPlayer.SharedLeaves? shared = null, bool notify = true)
    {
        // AF7408: retire before the new effect reads the previous stack's clock.
        if (ActiveTransitions == limit)
        {
            int count = 1;
            if (layers[1].TargetState is int id)
                while (count < ActiveTransitions && layers[count + 1].TargetState == id) count++;
            Retire(count, shared);
        }
        RefreshDescendants();
        layers.Add(next);
        if (notify) NotifyInitial(next, shared);
        if (next.Fade == null) next.CarriedOverlay = null;
        if (shared != null)
        {
            for (int i = layers.Count - 1; i >= 0; i--) layers[i].Tree?.Join(shared);
            shared.Publish(ActivationChanged);
        }
        // A single event can select edges at both levels. AF10B0
        // synchronizes the surviving child first, then the parent once.
        if (nativeClocks && !PendingChildren) RefreshSync([]);
    }

    private void NotifyInitial(Layer initial, BlenderPlayer.SharedLeaves? shared = null)
    {
        var retained = initial.CarriedOverlay;
        while (initial.Nested is { } machine)
        {
            if (initial.Borrowed) return;
            if (machine.Player.previousParent is { } source)
            {
                // A cut (or a full effect stack) may already have retired
                // the former parent, but the control did not reactivate.
                if (!layers.Contains(source)) machine.Player.ForgetParent();
                return;
            }
            initial = machine.Player.layers[^1];
        }
        if (initial.Tree is { } tree)
        {
            tree.NotifyInitial(arm => NotifyInitial(arm.Player.layers[^1]),
                shared != null ? null : clip => { if (clip != retained) ActivationChanged?.Invoke(clip, true); });
            foreach (var (clip, seconds) in tree.ControlSeeks) Seeked?.Invoke(clip, seconds);
        }
        else if (!initial.Borrowed) ActivationChanged?.Invoke(initial.Clip, true);
    }

    private void RefreshDescendants()
    {
        foreach (var layer in layers)
        {
            foreach (var child in layer.Machines)
            {
                if (child.PendingRebuild) continue;
                child.Player.RefreshDescendants();
                child.Player.RefreshSync([]);
            }
            // Publish from leaves upwards. A second-pass rebuild after a
            // seek reads the actual control time, not the pre-update phase.
            layer.Tree?.RefreshSync();
        }
    }

    internal void DeactivateAll() => Deactivate(layers.Count);

    internal void SaveSelectorControls(Dictionary<MotionClip, BlenderPlayer.CarriedControl> previous)
    {
        for (int i = layers.Count-1; i >= 0; i--)
        {
            var layer = layers[i];
            if (layer.Borrowed || layer.RepeatedBy != null || layer.Modifiers != null || layer.Sync != null)
                throw new NotSupportedException("Expected unwrapped independent selector states.");
            if (layer.Tree is { SavedRoot: hkbManualSelectorGenerator selector } tree && ActiveGenerators.SelectsClips(selector))
                tree.SaveControls(previous);
            else if (layer.Leaf is { } clip && layer.Inputs == null)
                previous.Add(clip, new(layer.Clock!, clip.Travel(layer.Before, layer.Time,
                    layer.Clock!.Cycles - layer.BeforeCycles), layer.Speed));
            else throw new NotSupportedException("A selector can retain direct clips or clip selectors only.");
        }
    }

    internal void RestoreSelectorControls(Dictionary<MotionClip, BlenderPlayer.CarriedControl> previous)
    {
        var layer = layers.Single();
        if (layer.Modifiers != null)
            throw new NotSupportedException("Expected an unwrapped selector destination.");
        if (layer.Tree is { SavedRoot: hkbManualSelectorGenerator selector } tree && ActiveGenerators.SelectsClips(selector))
        {
            tree.RestoreControls(previous, publish: true);
            LastDelta = tree.LastDelta;
        }
        else if (layer.Leaf is { } clip && layer.Inputs == null)
        {
            if (!previous.TryGetValue(clip, out var control)) return;
            layer.Clock = control.Clock;
            layer.Time = control.Clock.Local;
            layer.Speed = control.Speed;
            LastDelta = control.Delta;
        }
        else throw new NotSupportedException("A selector can enter direct clips or clip selectors only.");
    }

    // The parent blender has not yet read its parameter when its child
    // updates. If the arm disappears, B2A21E retires the entire old list
    // destination first, including effects that completed on this step.
    private (int Count, float[] Steps, BlenderPlayer.SharedLeaves? Shared)? armRetirement;
    private MotionPlayer? outgoingBorrower;

    internal void ShareOutgoingMachine(MotionPlayer borrower) => outgoingBorrower = borrower;
    private float? sharedDestinationStep;

    internal void MapSharedDestination(MotionPlayer peer, float step, bool zeroGraphStep)
    {
        // AF175D replaces the effect's delta edge with the surviving
        // direct parent, even though we still visit this destination first.
        if (peer == outgoingBorrower && peer.ActiveTransitions == 0 && peer.Borrowed &&
            peer.DestinationMachine == DestinationMachine)
            sharedDestinationStep = zeroGraphStep ? 0 : peer.MapBorrowedStep(step);
    }

    // The parent synchronizes with the surviving layers on descent.
    // B2A21E deactivates the detached sources later, in old record order
    // relative to whole siblings that disappeared on this same update.
    internal Action? RetainArm()
    {
        if (armRetirement is not { } work) return null;
        armRetirement = null;
        if (outgoingBorrower is { } peer)
        {
            // Both arms have finished their updates. If only the first
            // retires, the old child moves to the remaining path intact.
            if (peer.armRetirement == null && peer.layers[0].Nested == layers[0].Nested)
                layers[0].TransferTo(peer.layers[0]);
            outgoingBorrower = null;
        }
        var retiring = layers.GetRange(0, work.Count);
        RemovePrefix(work.Count);
        RefreshSync(work.Steps);
        return () =>
        {
            Deactivate(retiring, retiring.Count, work.Shared);
            work.Shared?.Publish(ActivationChanged);
        };
    }

    private void Deactivate(int count, BlenderPlayer.SharedLeaves? shared = null) =>
        Deactivate(layers, count, shared);

    private void Deactivate(List<Layer> records, int count, BlenderPlayer.SharedLeaves? shared)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            var layer = records[i];
            if (layer.Nested is { } child)
            {
                if (!layer.Borrowed) child.Deactivate();
            }
            else if (layer.Tree is { } tree)
            {
                var peer = layer.ClipPeer;
                if (peer != null)
                {
                    // This source may already be detached from the new
                    // layer list. Validate its own control, not a rescan.
                    if (peer.ClipOwner != this || tree.SelectedControl(peer.Clip) != peer.Clock)
                        throw new NotSupportedException("Expected a single surviving direct clip.");
                    if (shared != null) shared.SiblingControl = peer.Clip;
                    peer.ClipOwner = null;
                }
                tree.Deactivate(shared, ActivationChanged, peer?.Leaf);
            }
            else if (!layer.Borrowed && !layer.RepeatedClip && layer.UnwrappedBy == null) ActivationChanged?.Invoke(layer.Clip, false);
            layer.OwnModifiers?.Run(ModifierPass.Deactivate);
        }
    }

    private void Retire(int count, BlenderPlayer.SharedLeaves? shared = null)
    {
        Deactivate(count, shared);
        RemovePrefix(count);
    }

    private void RemovePrefix(int count)
    {
        layers.RemoveRange(0, count);
        foreach (var layer in layers)
            if (layer.Nested?.Player is { previousParent: { } source } next && !layers.Contains(source))
                next.ForgetParent();
        layers[0].Sync = null;
        layers[0].Link = null;
        layers[0].Fade = null;
        layers[0].CarriedOverlay = null;
        layers[0].TransferredFromTree = false;
        layers[0].ClipPeer = null;
        layers[0].ControlSource = null;
        layers[0].SavedPose = layers[0].SourcePose = null;
        layers[0].CapturePose = false;
        layers[0].FixedWeight = null;
        layers[0].Master = -1;
    }

    /// <summary>AE 59398 → 59384. Oldest first. Unknown state IDs never imply equality.</summary>
    public static int RetiredPrefix(ReadOnlySpan<ActiveEffect> effects)
    {
        for (int i = effects.Length - 1; i >= 0; i--)
        {
            if (!effects[i].Done && (i + 1 == effects.Length || effects[i + 1].LinkedToPrevious)) continue;
            int count = i + 1;
            if (effects[i].TargetState is int id)
                while (count < effects.Length && effects[count].TargetState == id) count++;
            return count;
        }
        return 0;
    }

    private void Weights(ReadOnlySpan<float> steps)
    {
        double remaining = 1;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            Layer l = layers[i];
            float offset = i == 0 || steps.IsEmpty ? 0 : steps[i - 1];
            l.Weight = l.FixedWeight ?? (l.Fade is { } fade && (fade.Seconds > 0 || fade.Live != null)
                ? fade.PoseWeight(l.Age, fade.Remaining(l.Age), offset)
                : l.Fade?.Weight(l.Age + offset) ?? 1);
            l.Share = l.Weight * remaining;
            remaining *= 1 - l.Weight;
        }
    }

    // Work in seconds of the first clock of each linked group. Slopes
    // convert to each child's local seconds. Split at every marker so that
    // a large step and many small ones agree for constant blend weights.
    private void Advance(int first, int end, double dt)
    {
        if (end == first + 1)
        {
            var l = layers[first];
            l.Time += dt * l.Rate;
            if (!l.Clip.Loop) l.Time = Math.Min(l.Time, l.Clip.Duration);
            return;
        }
        int parts = 0;
        while (dt > 1e-12)
        {
            if (++parts > 10000) throw new InvalidOperationException("Excessive sync subdivisions.");
            double slope = 1, boundary = double.PositiveInfinity;
            double duration = 1 / layers[first].Rate;
            layers[first].Speed = 1;
            for (int i = first + 1; i < end; i++)
            {
                var l = layers[i];
                var segment = l.Link!.At(layers[i - 1].Time);
                boundary = Math.Min(boundary, segment.Remaining / slope);
                slope *= segment.Slope;
                l.Speed = slope;
                // AE 59960 uses linear progress for the sync weights, not
                // the blend curve used later by the pose generator.
                double w = l.Master >= 0 ? l.Master : l.FixedWeight ??
                    (l.Fade!.Seconds == 0 ? 0 : Math.Min(1, l.Age / l.Fade.Seconds));
                duration = duration * (1 - w) + w * slope / l.Rate;
            }
            double amount = Math.Min(dt / duration, boundary);
            for (int i = first; i < end; i++) layers[i].Time += amount * layers[i].Speed;
            dt -= amount * duration;
        }
    }

    // A clip has its own clock. An independent effect explicitly clears
    // its frequency (B1BEAF), even when its destination is a cyclic clip.
    private static GraphClock SourceClock(Layer source, IReadOnlyCollection<string>? markers) =>
        source.Fade == null ? source.Published(markers) : source.Sync?.Parent ?? GraphClock.Inactive;

    // AF14B1 reconciles controls across the whole dispatch. Sequential cuts
    // would release the first arm's clip before seeing a surviving borrower,
    // or activate the same destination twice on a simultaneous transition.
    private bool RebuildCuts(NestedMachine[] arms)
    {
        if (arms.Length < 2 || !arms.Any(a => a.ChangingState)) return false;
        var targets = new StateClip[arms.Length];
        Dictionary<MotionClip, (Layer Layer, BoneTransform Delta)> previous = [];
        for (int i = 0; i < arms.Length; i++)
        {
            var arm = arms[i];
            var player = arm.Player;
            if (player.DirectClip is not { } clip) return false;
            var old = player.layers[0];
            if (old.ClipOwner == null) previous.Add(clip, (old, player.LastDelta));
            if (!arm.ChangingState) targets[i] = new(clip, null, old.Rates);
            else if (arm.DirectCut() is { } cut) targets[i] = cut;
            else return false;
        }
        if (arms.Any(a => !previous.ContainsKey(a.Player.Destination!))) return false;

        Dictionary<MotionClip, MotionPlayer> owners = [];
        for (int i = 0; i < arms.Length; i++)
        {
            var arm = arms[i];
            var player = arm.Player;
            var (clip, _, rates) = targets[i];
            if (clip.Rig != player.Rig) throw new ArgumentException("Bind clips to the same rig.");
            if (owners.TryGetValue(clip, out var owner))
            {
                player.layers[0] = new(clip, 0) { Rates = rates };
                player.FollowControl(owner);
            }
            else
            {
                owners.Add(clip, player);
                if (previous.TryGetValue(clip, out var kept))
                {
                    (player.layers[0], player.LastDelta) = kept;
                    // This is a new enumeration, even without an intervening
                    // update. AE8DED republishes from the actual control.
                    player.RefreshSync([]);
                }
                else
                {
                    player.layers[0] = player.Create(clip, null, rates: rates);
                    player.LastDelta = BoneTransform.Identity;
                    player.ActivationChanged?.Invoke(clip, true);
                }
            }
            player.Seeked = Seeked;
            arm.FinishRebuild();
        }
        foreach (var clip in previous.Keys)
            if (!owners.ContainsKey(clip)) ActivationChanged?.Invoke(clip, false);
        return true;
    }

    internal void RebuildChildren(MotionPlayer root)
    {
        // AF10B0 visits the destination first. Only machines surviving the
        // parent edge can rebuild. Publish their common parent once.
        if (!PendingChildren) return;
        for (int i = 1; i < layers.Count; i++)
        {
            if (layers[i].CarriedOverlay != null &&
                (layers[i].Nested!.ChangingState || layers[i-1].Nested?.ChangingState == true) ||
                layers[i].ControlSource != null && layers[i-1].Nested?.ChangingState == true)
                throw new NotSupportedException("Changing a parent of a shared overlay during its fade.");
            if (layers[i].Nested is { Player.previousParent: { } source } next)
            {
                if (next.ChangingState || source.Nested!.ChangingState)
                    CutTransfer(source.Nested!, next);
                if (next.Player.armOwner is { } owner)
                    for (var path = next.Player; path != owner;)
                    {
                        if (path.layers is not [{ Nested: { ChangingState: false } link }])
                            throw new NotSupportedException("Changing a machine path during an arm transfer.");
                        path = link.Player;
                    }
            }
        }
        // A later destination can retain a machine that an earlier one
        // drops. Resolve these edges before retiring any of their sources.
        for (int i = layers.Count - 1; i >= 0 && layers.Count > 1; i--)
            if (layers[i] is { Borrowed: false, Nested: { ChangingState: true } returning })
                JoinMachine(i, returning);
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            if (RebuildCuts(layers[i].Machines)) continue;
            foreach (var child in layers[i].Machines)
            {
                // A previous destination may just have created this node.
                if (child.ChangingState && layers[i].Nested == child && i+1 < layers.Count) JoinMachine(i, child);
                if (child.PendingRebuild) child.Rebuild(this, root);
            }
        }
        // AF17C0 publishes every surviving parent's clock, even when its
        // child was already entered by a newer destination (AF14B1).
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            layers[i].Tree?.RefreshSync();
            layers[i].Tree?.Recompose();
        }
        RefreshSync([]);
    }

    // At ACE0D4 the machine and its child use the same record. Mapping
    // the phase back into that record can change its low bits. Preserve
    // the result until AD0EA0 has mapped the first update.
    internal GraphClock SeekMachine(float seconds, Action<MotionClip, float>? seeked, bool referenced)
    {
        var clock = PublishedClock with { Local = seconds };
        // The reference, graph and machine each traverse the aliased record.
        for (int i = 0; i < (referenced ? 3 : 1); i++)
            clock = clock with { Local = clock.MapTo(clock) };
        return Seek(layers.Count - 1, clock);

        GraphClock Seek(int index, GraphClock target)
        {
            var layer = layers[index];
            if (index > 0)
            {
                var pair = layer.Sync ?? throw new NotSupportedException("Cannot seek an unsynchronized inner effect.");
                var (source, destination) = pair.Seek(target.Local);
                pair.PublishSource(Seek(index - 1, source));
                target = destination;
            }
            var child = layer.SeekThroughWrappers(target);
            if (layer.Nested is { } nested)
                layer.SeekClocks![^1] = nested.Player.SeekMachine(child.Local, seeked, nested.Referenced);
            else if (layer.Tree is { } tree)
            {
                tree.SeekFromEffect(child.Local, seeked);
                layer.SeekClocks![^1] = tree.Sync;
            }
            else
            {
                seeked?.Invoke(layer.Clip, child.Local);
                layer.Seek(child.Local);
            }
            // A selector and its selected child alias the clock. The last
            // phase round trip becomes the effect's input for the next step.
            if (index == 0) return layer.SeekClocks![0];
            layer.Sync!.PublishDestination(layer.SeekClocks![0]);
            return layer.Sync.Parent;
        }
    }

    private void SeekDestination(Layer layer, GraphClock destination, float seek)
    {
        if (layer.Modifiers != null)
            seek = layer.SeekThroughWrappers(destination with { Local = seek }).Local;
        GraphClock published;
        if (layer.Nested is { } nested)
            published = nested.Player.SeekMachine(seek, Seeked, nested.Referenced);
        else if (layer.Tree is { } tree)
        {
            tree.SeekFromEffect(seek, Seeked);
            published = tree.Sync;
        }
        else
        {
            Seeked?.Invoke(layer.Clip, seek);
            layer.Seek(seek);
            return;
        }
        if (layer.SeekClocks is { } clocks) clocks[^1] = published;
        else layer.Sync?.PublishDestination(published);
    }

    // Rebuild and post-update both refresh sync info, children first.
    private void RefreshSync(ReadOnlySpan<float> steps)
    {
        // A fresh rebuild republishes leaf clocks from the live control,
        // even if the last seek has not yet been followed by an update.
        if (steps.IsEmpty) layers[0].SeekClocks = null;
        for (int i = 1; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer.Sync == null)
            {
                // B1C300 tests age on every rebuild. An independent seek
                // uses the destination's published period, after input copies.
                if (nativeClocks && layer.SeekOnEntry && layer.Age == 0 && layer.Fade!.CurrentFraction != 0)
                {
                    layer.SeekClocks = null;
                    var target = layer.Published(null);
                    if (target.Frequency != 0)
                        SeekDestination(layer, target, target.Period * layer.Fade.CurrentFraction);
                }
                if (layer.Fade?.Live is { UsesClock: true } timing)
                    timing.Publish(SourceClock(layers[i - 1], null), layer.Age);
                continue;
            }
            layer.SeekClocks = null;
            var source = SourceClock(layers[i - 1], layer.Sync.Markers);
            var destination = layer.Published(layer.Sync.Markers);
            // B1C300 tests age, not whether the effect was already activated.
            // A second rebuild before update can change the source and seek again.
            if (layer.Age == 0)
            {
                if (layer.Sync.Initialize(source, destination) is float seek)
                    SeekDestination(layer, destination, seek);
                layer.Fade!.Live?.Publish(layer.Sync.Parent, layer.Age);
                continue;
            }
            float remaining = steps.IsEmpty ? layer.Fade!.Remaining(layer.Age) : layer.Remaining;
            layer.Sync.Update(source, destination, steps.IsEmpty ? 0 : steps[i - 1], layer.Age, remaining);
            layer.Fade!.Live?.Publish(layer.Sync.Parent, layer.Age);
        }
    }

    public PoseFrame Step(double dt) => Step(dt, MachineClock, stackalloc float[ActiveTransitions]);

    internal PoseFrame Step(double dt, bool machine, Span<float> effectSteps, List<ClipUpdate>? updates = null,
        GraphClock? sharedClock = null, bool suppressAll = false, Action? updateMachine = null,
        bool retiringBranch = false, float? frameTime = null, bool deferRetirement = false,
        (MotionClip Clip, bool Muted)? overlaySuppressed = null, RetainedPath? retained = null)
    {
        if (!double.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        // 58383 walks the active list backwards: the outer effect supplies
        // different deltas to its destination and the entire previous stack.
        Span<float> clipSteps = stackalloc float[layers.Count];
        float propagated = (float)dt;
        // AD0F64 tests the original graph step for every record. A forced
        // zero update bypasses phase round trips, but a mapped zero during
        // a positive update still goes through the child clocks.
        bool zeroGraphStep = (frameTime ?? dt) == 0;
        if (!zeroGraphStep && layers[^1].Sync is { } top) propagated = top.Parent.ChildStep(top.Parent, propagated);
        for (int i = layers.Count - 1; i > 0; i--)
        {
            effectSteps[i - 1] = propagated;
            if (!zeroGraphStep && layers[i].Sync is { } pair) (propagated, clipSteps[i]) = pair.Steps(propagated);
            else clipSteps[i] = propagated;
        }
        clipSteps[0] = propagated;
        if (sharedDestinationStep is { } mapped)
        {
            clipSteps[^1] = mapped;
            sharedDestinationStep = null;
        }
        // AD0EA0: the returning destination is visited first. When the old
        // source feeds a synchronized child fade it retains the delta parent
        // (+78), even though the destination owns the event mask (+84).
        if (layers[0].RepeatedClip && layers[1].Nested != null)
            clipSteps[layers.IndexOf(layers[0].RepeatedBy!)] = propagated;
        Weights(effectSteps);
        Span<ActiveEffect> effects = stackalloc ActiveEffect[layers.Count - 1];
        for (int i = 1; i < layers.Count; i++)
        {
            var l = layers[i];
            // Predict the prefix that AF2690 will remove before the active-list
            // rebuild. Keep the start-of-step age for analytical phase mapping.
            if (l.FixedWeight == null) l.Remaining = l.Fade!.Remaining(l.Age) - effectSteps[i - 1];
            effects[i - 1] = new(l.TargetState, l.FixedWeight == null && l.Remaining <= 0);
        }
        int retire = RetiredPrefix(effects);
        foreach (var l in layers)
        {
            // A newly contributing ladder can seek a direct destination
            // during the preceding rebuild, after its own update.
            if (l.ControlSource != null) l.Time = l.Clock!.Local;
            if (l.TransferredOut && l.Leaf != null) l.BeforeCycles = l.Clock!.Cycles;
            l.Before = l.Time;
        }
        List<Crossing> events = [];
        List<(BlenderPlayer Owner, List<BlenderOperation> Order, List<Crossing> Events)>? deferred = null;
        Span<bool> suppressed = stackalloc bool[layers.Count];
        if (suppressAll) suppressed.Fill(true);
        else Suppression(suppressed);
        if (retained is { Step: null } path && path.Owner == this)
        {
            suppressed[0] = path.Muted;
            retained = null;
        }
        var shared = retiringBranch ? null : SharedArms();
        // Resolve every parent before updating a shared child. AD0FA4
        // follows the single delta parent published by the last rebuild.
        for (int i = layers.Count - 1; i >= 0 && nativeClocks; i--)
        {
            var layer = layers[i];
            if (layer.Borrowed && !layer.TransferredOut) continue;
            float step = clipSteps[i];
            if (!zeroGraphStep && machine && layers.Count == 1)
            {
                var info = sharedClock ?? beforeRestart ?? layer.Published(null);
                step = info.ChildStep(info, step);
                if (sharedClock.HasValue) effectSteps[0] = step;
            }
            if (layer.OwnModifiers is { } group)
                step = group.MapStep(step, layer.Nested?.Player.beforeRestart ??
                    (layers.Count == 1 ? beforeRestart : null) ?? layer.Published(null), layer.SeekClocks, zeroGraphStep);
            if (layer.Nested is { } nested) step = nested.MapReferenceStep(step, zeroGraphStep);
            layer.SeekClocks = null;
            clipSteps[i] = step;
            if (layer.Tree?.Effect != null) effectSteps[0] = step;
            // AF175D retains the synchronized modifier edge as +78, even
            // though the direct destination enumerates the shared tree first.
            if (layer.UnwrappedBy != null)
                layer.UnwrappedBy.Tree!.MapSteps(step, suppressed[i+1], overlaySuppressed, zeroGraphStep);
            else if (layer.RepeatedBy == null && (i == 0 || layers[i-1].UnwrappedBy != layer))
                layer.Tree?.MapSteps(retained?.Step ?? step, retained?.Muted ?? suppressed[i], overlaySuppressed, zeroGraphStep);
            if (layer.ClipPeer is { } peer)
            {
                // +78 and +84 refer to the direct sibling. Its clock
                // and mask override only the leaf, not the selector.
                var clock = peer.Published(null);
                layer.Tree!.MapSelectedControl(peer.Clock!, zeroGraphStep ? 0 : clock.ChildStep(clock, step), suppressAll);
            }
        }
        beforeRestart = null;
        // 59950 enumerates the destination before the source. 58329
        // consumes that active list in order, even on the retirement step.
        for (int i = layers.Count - 1; i >= 0 && nativeClocks; i--)
        {
            var layer = layers[i];
            var clock = layer.Clock!;
            if (layer.ClipOwner != null)
            {
                RequireControl(layer);
                layer.Time = clock.Local;
                continue;
            }
            if (layer.RepeatedClip)
            {
                layer.Time = layer.RepeatedBy!.Time;
                layer.BeforeCycles = layer.RepeatedBy.BeforeCycles;
                continue;
            }
            // A nested fixed blender is mapped when its parent is visited,
            // after the direct destination. Resolve its +78 step now.
            float step = layer.ControlSource?.DestinationStep ?? clipSteps[i];
            if (layer.ControlSource != null && layers[i-1].Nested is { } previous)
                step = zeroGraphStep ? 0 : previous.Player.MapBorrowedStep(clipSteps[i-1]);
            bool mutedLayer = suppressed[i], retiring = retiringBranch || i < retire;
            (MotionClip, bool)? overlayMute = layer.CarriedOverlay == null ? null : (layer.CarriedOverlay, suppressed[i-1]);
            bool mutedSource = i > 0 && suppressed[i-1];
            float? sourceStep = i > 0 && layers[i-1] is { TransferredOut: true, Modifiers: not null }
                ? clipSteps[i-1] : null;
            RetainedPath? retainedChild = retained?.Owner == this ? null : retained;
            if (layer.Nested?.Player.previousParent is { } parent)
            {
                int old = layers.IndexOf(parent);
                var next = layer.Nested.Player;
                retainedChild = next.armOwner != null ? new(next.armOwner, suppressed[old]) :
                    new(next, suppressed[old], zeroGraphStep ? 0 : parent.Nested!.Player.MapBorrowedStep(clipSteps[old]));
            }
            void AdvanceMachine(int j)
            {
                var child = layer.Machines[j];
                child.Player.Seeked = Seeked;
                // AF175D prefers the synchronized wrapper edge. AF1732
                // keeps the last parent's suppression on a transferred arm.
                float childStep = layer.Tree?.MachineStep(j, zeroGraphStep) ?? step;
                if (sourceStep.HasValue && child == layers[i-1].Nested) childStep = sourceStep.Value;
                bool mutedChild = MachineMask(i, j) == i ? mutedLayer : mutedSource;
                if (retained is { Step: { } sourceStepOverride } source)
                {
                    if (layer.Tree == null) childStep = sourceStepOverride;
                    mutedChild = source.Muted;
                }
                bool leaving = !retiring && layer.Tree?.LeavingSelectedMachine() == true;
                events.AddRange(child.Advance(childStep, frameTime ?? (float)dt, mutedChild, retiring || leaving,
                    updates, CueRaised, deferRetirement: layer.Tree != null, overlaySuppressed: overlayMute,
                    retained: retainedChild));
            }
            if (layer.Nested != null || layer.UnwrappedBy != null || layer.TransferredOut)
            {
                if (layer.Leaf != null)
                {
                    layer.Time = clock.Local;
                    continue;
                }
                if (layer.Machines.Length != 0) AdvanceMachine(0);
                ModifierRecord(i, suppressed, out bool muted)?.Run(ModifierPass.Update, muted);
                continue;
            }
            int firstEvent = events.Count;
            if (layer.Tree is { } owner)
            {
                // AF2690 sends change notifications before AF10B0 enters a
                // newly contributing arm. Its activation can write words
                // read by another tree: finish all previous records first.
                var (order, cues) = owner.Update(events, updates, frameTime ?? (float)dt, suppressed[i], CueRaised,
                    layer.Machines.Length == 0 ? null : AdvanceMachine);
                if (!retiringBranch && i >= retire) (deferred ??= []).Add((owner, order, cues));
            }
            else
            {
                updates?.Add(new(layer.Clip.Name, step));
                // AD0EA0 has already mapped the delta with the previous
                // publication. The local advance consumes this pass's inputs.
                layer.CopyInputs();
                layer.Rate = ClipClock.UpdateRate((float)layer.Rate);
                layer.Rates?.Write(layer.Clip, (float)layer.Rate);
                layer.BeforeCycles = clock.Cycles;
                if (layer.Fraction is float fraction) clock.SetFraction(fraction, events);
                else clock.Advance(step, (float)layer.Rate, events);
                layer.Time = clock.Local;
                layer.ControlSource?.UpdateDestination(clock, layer.Before, layer.BeforeCycles, frameTime ?? (float)dt);
            }
            if (layer.Tree == null) Emit(events, firstEvent, suppressed[i], CueRaised);
            ModifierRecord(i, suppressed, out bool blocked)?.Run(ModifierPass.Update, blocked);
        }
        for (int i = 0; i < layers.Count && !nativeClocks;)
        {
            int end = i + 1;
            while (end < layers.Count && layers[end].Link != null) end++;
            Advance(i, end, dt);
            i = end;
        }
        // AF2690 sends the state-change notification before B2A22F
        // deactivates the retiring subtree (which can enqueue events too).
        updateMachine?.Invoke();
        // The destination and all surviving sources rebuild in visit order.
        for (int i = 0; i < deferred?.Count; i++)
        {
            var work = deferred[i];
            if (work.Owner.FinishHandoff(frameTime ?? (float)dt, work.Order, work.Events, shared, ActivationChanged))
                continue;
            work.Owner.Finish(frameTime ?? (float)dt, work.Order, work.Events, shared, activation: ActivationChanged,
                entering: arm => NotifyInitial(arm.Player.layers[^1]));
            foreach (var (clip, seconds) in work.Owner.ControlSeeks) Seeked?.Invoke(clip, seconds);
        }
        var delta = BoneTransform.Identity;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            if (l.Fade != null && l.FixedWeight == null) l.Age += effectSteps[i - 1];
            if (l.ClipOwner != null)
            {
                delta = RequireControl(l).Tree?.LastDelta ?? l.ClipOwner.LastDelta;
                continue;
            }
            if (l.Nested != null || l.OutputTree != null)
            {
                if (i >= retire) delta = MotionClip.Blend(delta, l.Nested?.Player.LastDelta ?? l.OutputTree!.LastDelta, (float)l.Weight);
                continue;
            }
            var clip = l.Clip;
            long wraps = (l.Clock?.Cycles ?? 0) - l.BeforeCycles;
            l.Speed = dt == 0 ? 0 : (wraps * (double)clip.PlayDuration + l.Time - l.Before) / (frameTime ?? dt);
            if (l.Clock == null && clip.Cues.Count > 0)
            {
                double a = Math.Floor(l.Before / clip.Duration);
                double b = Math.Floor(l.Time / clip.Duration);
                if (b - a > 10000) throw new InvalidOperationException("Excessive cycle count.");
                for (double cycle = a; cycle <= b; cycle++)
                    foreach (var cue in clip.Cues)
                    {
                        if (cycle > 0 && (cue.Once || !clip.Loop)) continue;
                        double t = cycle * clip.Duration + cue.Time;
                        if (t > l.Before && t <= l.Time) events.Add(cue.Crossing(clip.Name, suppressed[i]));
                    }
            }
            var travel = l.Clock == null ? clip.Delta(l.Before, l.Time) : clip.Travel(l.Before, l.Time, wraps);
            delta = MotionClip.Blend(delta, travel, (float)l.Weight);
        }
        LastDelta = delta;
        root = MotionClip.Matrix(delta) * root;
        if (layers[0].Tree is { Effect.Retired: true } completed && !retiringBranch) EndEffect(completed);
        // The entire child will leave during the parent rebuild. Keep
        // the previous active order, including any retiring child effects.
        if (retiringBranch) return Snapshot(events);
        // ACC1C2 rebuilds only after the previous active list has updated.
        // Newly enabled children activate before retiring records deactivate.
        if (machine)
        {
            for (int i = layers.Count - 1; i >= retire; i--) layers[i].OwnModifiers?.Rebuild(true);
            for (int i = layers.Count - 1; i >= retire; i--) layers[i].OwnModifiers?.Rebuild(false);
        }
        if (deferRetirement && retire > 0)
            armRetirement = (retire, effectSteps[retire..].ToArray(), shared);
        else
        {
            if (retire > 0) Retire(retire, shared);
            shared?.Publish(ActivationChanged);
            RefreshSync(effectSteps[retire..]);
        }
        Time += dt;
        return Snapshot(events);
    }

    public PoseFrame Snapshot() => Snapshot([]);

    // AE8881 composes each leaf with the absolute input *before* AED200.
    // Blending deltas and composing once changes both translation and rotation.
    internal (BoneTransform World, BoneTransform Extracted) WrapperRoot(BoneTransform character)
    {
        var (world, delta) = WrapperTracks(character);
        // ACDE1C normalizes only the final graph output.
        return (world with { Rotation = MotionClip.Unit(world.Rotation) }, delta);
    }

    private (BoneTransform World, BoneTransform Extracted) WrapperTracks(BoneTransform character)
    {
        (BoneTransform, BoneTransform) Tracks(Layer layer)
        {
            if (layer.Modifiers?.GeneratedWorld != null)
                throw new NotSupportedException("Absolute publication requires a character-relative modifier track.");
            if (layer.Nested != null) return layer.Nested.Player.WrapperTracks(character);
            if (layer.OutputTree != null) return layer.OutputTree.WrapperRoot(character);
            var motion = layer.Clock!.Extracted;
            return (GeneratorBlend.Compose(character, motion), motion);
        }
        var (world, delta) = Tracks(layers[0]);
        for (int i = 1; i < layers.Count; i++)
        {
            var layer = layers[i];
            var (absolute, next) = Tracks(layer);
            float weight = (float)layer.Weight;
            world = GeneratorBlend.TransitionWorld(world, absolute, layer.Fade!, weight);
            delta = GeneratorBlend.BlendRoot(delta, next, weight);
        }
        return (world, delta);
    }

    internal static void Emit(List<Crossing> events, int first, bool suppressed, Action<Crossing>? cue)
    {
        for (int j = first; j < events.Count; j++)
        {
            if (suppressed) events[j] = events[j] with { Suppressed = true };
            if (!events[j].Suppressed) cue?.Invoke(events[j]);
        }
    }

    internal PoseFrame Snapshot(IReadOnlyList<Crossing> events)
    {
        Weights([]);
        var local = new BoneTransform[Rig.Count];
        bool[]? valid = null;
        BoneTransform world = default, motion = default;
        List<ClockSample> clocks = [];
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            if (l.ClipOwner != null) RequireControl(l);
            if (l.SourcePose != null)
            {
                // B29D02 replaces 48 bytes per bone, not the following
                // validity words. Only source-owned bones can contribute.
                l.SourcePose.CopyTo(local, 0);
            }
            var pose = (l.RepeatedBy ?? l).OutputTree?.Current.Pose ?? l.Nested?.Player.Snapshot();
            var bits = pose?.Valid ?? l.Leaf?.Valid;
            if (nativeClocks)
            {
                var delta = l.Modifiers?.GeneratedWorld ?? pose?.WorldFromIdentity ?? l.Clock!.Extracted;
                var extracted = pose?.Extracted ?? l.Clock!.Extracted;
                world = i == 0 ? delta : l.Fade!.Root switch
                {
                    RootSource.From => world,
                    RootSource.To => delta,
                    _ => MotionClip.Blend(world, delta, (float)l.Weight)
                };
                motion = i == 0 ? extracted : MotionClip.Blend(motion, extracted, (float)l.Weight);
            }
            if (pose != null || l.Modifiers?.ChangesPose == true ||
                i > 0 && (bits != null || valid != null || nativeClocks && (float)l.Weight == 1))
            {
                // Modify a private child output before the transition consumes
                // it. Snapshots can be repeated without mutating a tree pose.
                var child = pose?.Local ?? new BoneTransform[Rig.Count];
                if (pose == null) l.Clock!.Sample(child, 1);
                if (l.Modifiers?.ChangesPose == true)
                {
                    if (pose != null) child = child.ToArray();
                    if (bits != null) GeneratorPose.FillMissing(Rig, child, bits);
                    l.Modifiers.Modify(child);
                    bits = null;
                }
                if (i == 0)
                {
                    child.CopyTo(local, 0);
                    valid = bits?.ToArray();
                }
                else valid = GeneratorBlend.TransitionLocals(local, valid, child, bits, (float)l.Weight);
                if (l.Borrowed || l.RepeatedClip) continue;
                if (pose != null) clocks.AddRange(pose.Clocks.Select(c => c with { Weight = c.Weight * l.Share }));
                else clocks.Add(new(l.Clip.Name, l.Clock!.Local, l.Share, l.Speed));
                continue;
            }
            double time = l.Clock?.Local ?? l.Clip.Local(l.Time);
            if (i == 0) valid = bits?.ToArray();
            if (l.Clock != null) l.Clock.Sample(local, (float)l.Weight);
            else l.Clip.Sample(time, local, (float)l.Weight, resolved: true);
            if (!l.Borrowed && !l.RepeatedClip) clocks.Add(new(l.Clip.Name, time, l.Share, l.Speed));
        }
        var frame = Frame(Rig, Time, local, root, clocks.ToArray(), events, valid);
        // AED8CA: the effect keeps the hint only while both inputs are
        // additive. Retiring a normal prefix can therefore change the hint.
        if (mixerInput && layers.TrueForAll(l => l.Clip.Additive)) frame = frame with { Additive = true };
        if (!nativeClocks) return frame;
        return frame with { WorldFromIdentity = world, Extracted = motion };
    }

    internal static PoseFrame Frame(Skeleton rig, double time, BoneTransform[] local, Matrix4x4 root,
        ClockSample[] clocks, IReadOnlyList<Crossing> events, bool[]? valid = null)
    {
        var model = new Matrix4x4[rig.Count];
        for (int i = 0; i < rig.Count; i++)
        {
            if (valid != null && !valid[i]) local[i] = rig.Bones[i].ReferencePose;
            int parent = rig.Bones[i].ParentIndex;
            model[i] = MotionClip.Matrix(local[i]);
            if (parent >= 0) model[i] *= model[parent];
        }
        return new(time, local, model, root, clocks, events) { Valid = valid };
    }
}
