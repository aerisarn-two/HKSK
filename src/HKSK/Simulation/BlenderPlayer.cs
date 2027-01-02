using System.Numerics;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public sealed record BlenderChild(MotionClip Clip, float Key, float WorldWeight = 1, float[]? Mask = null);
[Flags]
public enum BlenderFlags
{
    None = 0, Synchronize = 1, SmoothWeights = 4, KeepActive = 8, Parametric = 16, Cyclic = 32
}
public readonly record struct BlenderDelta(int Child, float Seconds);
/// <summary>Incoming edges on a live blender-tree record, using the
/// same node IDs as BlenderOperation. The root has no local parent.</summary>
public readonly record struct BlenderParents(int Index, int References, int? Delta, int? Events, bool Synchronized);
public enum BlenderAction { Copy, Update, Blend, Activate, Deactivate, Seek, Select, CopyProperty }
/// <summary>Copy indexes variables, CopyProperty local character properties. Other actions index leaves from 0, groups from −1 down.</summary>
public readonly record struct BlenderOperation(BlenderAction Action, int Index, float Seconds = 0);
public sealed record BlenderNodeState(int Index, string Name, float Frequency, float SyncTime,
    int[] Children, float[] Weights, BlenderInputs? Inputs)
{
    public ManualSelection? Selection { get; init; }
    public MatchState? Match { get; init; }
    public bool Additive { get; init; }
    public bool Subtracting { get; init; }
    public bool Cyclic { get; init; }
    public IReadOnlyList<SyncPoint> Points { get; init; } = [];
}
public sealed record BlenderFrame(PoseFrame Pose, int[] Active, float[] Weights, float[] Elapsed,
    int[] Activated, int[] Deactivated, BlenderDelta[] Updates, BlenderDelta[] Seeks,
    float Frequency, float SyncTime, float[] Rates, BlenderOperation[] Order,
    float[] Starts, BlenderNodeState[] Nodes);

/// <summary>Persistent tree of blenders and manual selectors with clip leaves.</summary>
public sealed partial class BlenderPlayer
{
    internal abstract class Node(int index, string name) : IMovementNode
    {
        public readonly int Index = index;
        public readonly string Name = name;
        private GraphClock clock = GraphClock.Inactive;
        // B03820 flattens selector aliases. Another branch may subsequently
        // seek the selected control without visiting this selector again.
        public Node? ClockAlias;
        public ref GraphClock Sync => ref (ClockAlias ?? this).clock;
        public bool Active, Fresh, SharedPath;
        public Node? DeltaParent, EventParent;
        public int References;
        public bool SynchronizedEdge, EdgeSuppressed, ZeroDelta;
        public bool Additive => this is Leaf l ? l.Clip.Additive : this is Branch { DeltaOutput: true };
        public Node? Mirror;
        public bool Suppressed;
        public float Step;
        public hkbModifierGenerator? Wrapper => (this as Branch)?.Saved as hkbModifierGenerator;
        public StateModifiers? Modifiers;
        public ModifierTracks Controls;
        public abstract void Copy(List<BlenderOperation> order);

        IEnumerable<MovementEdge> IMovementNode.Movement(MovementVisit visit, MovementPath path)
        {
            if (this is Leaf leaf)
            {
                yield return new(leaf.Clock, path with { Rate = leaf.Rate });
                yield break;
            }
            if (this is MachineArm arm)
            {
                yield return new(arm.Live!.Player, path);
                yield break;
            }
            var group = (Branch)this;
            group.Effect?.Visit();
            if (group.Participant is { } participant) visit.Add(participant, path);
            foreach (var edge in group.Edges)
            {
                int i = edge.Slot;
                var child = group.Children[i];
                var incoming = path;
                if (group.Switch)
                {
                    // C43D72 forwards the default path. C43D94 clears
                    // only movement for each override, not its pose weight.
                    if (i != 0) incoming = path with { Motion = 0 };
                }
                else if (group.Saved == null || group.Saved?.GetType() == typeof(hkbBlenderGenerator))
                {
                    // C438EE checks the exact class. C43976 skips a zero
                    // master before lookup, except for KeepActive.
                    float weight = group.Weights[i];
                    if (weight == 0 && !group.KeepActive) continue;
                    incoming = new(path.Pose * weight, path.Motion * (weight * group.Inputs.WorldWeights[i]));
                }
                // C4436D/C4442B and C44653 forward the path unchanged
                // through the other active generator edges, including matchers.
                yield return new(child.Mirror ?? child, incoming);
            }
        }

        public void ValidateDeltaModifiers()
        {
            static bool Supported(hkbModifier? node) => node switch
            {
                hkbTwistModifier or hkbDampingModifier or BSLookAtModifier or hkbGetUpModifier or
                hkbFootIkModifier or hkbFootIkControlsModifier or
                hkbRigidBodyRagdollControlsModifier or hkbPoweredRagdollControlsModifier or hkbKeyframeBonesModifier => true,
                hkbModifierList list => list.m_modifiers.All(Supported),
                hkbEventDrivenModifier gate => Supported(gate.m_modifier),
                _ => false
            };
            if (Wrapper is { } w && !Supported(w.m_modifier))
                throw new NotSupportedException($"Unsupported modifier on difference or additive input {Name}.");
        }
    }

    private sealed class Leaf(int index, MotionClip clip, BlenderBindings? bindings, int slot) : Node(index, clip.Name)
    {
        public readonly MotionClip Clip = clip;
        public ClipRates? Rates;
        public float Rate = (float)clip.Rate, Start = (float)clip.Start;
        public float? Fraction;
        public ClipClock Clock = null!;
        public BoneTransform Delta;
        public double Speed;
        public bool Independent = true, CueSuppressed, LadderControl;
        public Leaf? Alias;

        public void Inherit(Leaf owner, bool sameGroup = false)
        {
            if (!sameGroup && (!Independent || !owner.Independent))
                throw new NotSupportedException($"Shared clip requires independent blender paths: {Name}.");
            Clock = owner.Clock;
            Rate = owner.Rate;
            Start = owner.Start;
            Fraction = owner.Fraction;
            Delta = owner.Delta;
            Speed = owner.Speed;
            Sync = owner.Sync;
        }

        public override void Copy(List<BlenderOperation> order) =>
            Fraction = bindings?.CopyClip(slot, ref Rate, ref Start, Clip.AssetDuration, order);
    }

    // AF14A9 reuses an existing record, AF151C counts another parent.
    // The first path owns the update and visitor entry. Both paths still
    // consume the generated pose, each through its own mask and wrappers.
    internal sealed class SharedLeaves
    {
        private readonly Dictionary<MotionClip, Leaf> previous = [];
        private readonly Dictionary<MotionClip, Leaf> next = [];
        private readonly Dictionary<hkbGenerator, Node> oldGroups = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<hkbGenerator, Node> groups = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Node, StateModifiers?> oldNodes = [];
        private readonly HashSet<StateModifiers> retained = [];
        private readonly List<StateModifiers> retiring = [];
        // The direct sibling keeps this control live outside these trees.
        public MotionClip? SiblingControl { get; set; }
        private bool resetting;
        public bool RebuildAfterReset => resetting && next.Count != 0;

        public void Reset(Node node, Action<MotionClip, bool>? activation)
        {
            resetting = true;
            if (node is Leaf leaf && previous.Remove(leaf.Clip))
                activation?.Invoke(leaf.Clip, false);
            if (node.Modifiers is { } group && retained.Add(group))
                group.Run(ModifierPass.Deactivate);
        }

        public void Remember(BlenderPlayer tree)
        {
            foreach (var node in tree.active)
            {
                if (node.Mirror != null) continue;
                oldNodes.Add(node, node.Modifiers);
                if (node is Leaf leaf) previous.TryAdd(leaf.Clip, leaf);
                if (node is Branch { SharedKey: { } key }) oldGroups.TryAdd(key, node);
            }
        }

        public Node? Previous(hkbGenerator key) => oldGroups.GetValueOrDefault(key);
        public bool WasActive(Node node) => oldNodes.ContainsKey(node);
        public StateModifiers? Modifiers(Node node) => oldNodes[node];
        public Node? Published(hkbGenerator key) => groups.GetValueOrDefault(key);
        public void Retire(StateModifiers group) => retiring.Add(group);

        // AF14B1 and AF11D8 resolve the control before B03FA4 copies it
        // into a parent. Waiting until the entire tree has synchronized
        // leaves that parent with a fresh clock on a retained control.
        public void ResolveControl(Node node)
        {
            if (node is not Leaf leaf) return;
            leaf.Alias = next.GetValueOrDefault(leaf.Clip);
            var source = leaf.Alias ?? previous.GetValueOrDefault(leaf.Clip);
            if (source == null || source == leaf || source.Clock == leaf.Clock) return;
            leaf.Inherit(source);
            leaf.Active = true;
        }

        public bool Include(BlenderPlayer tree)
        {
            bool inherited = false;
            foreach (var node in tree.active)
            {
                if (node.Modifiers != null) retained.Add(node.Modifiers);
                if (node.Mirror != null) continue;
                if (node is not Branch { SharedKey: { } key } branch) continue;
                if (!groups.TryAdd(key, branch))
                {
                    tree.Mirror(branch, (Branch)groups[key]);
                    inherited = true;
                }
            }
            foreach (var leaf in tree.active.OfType<Leaf>())
            {
                leaf.Alias = null;
                if (!next.TryAdd(leaf.Clip, leaf)) leaf.Alias = next[leaf.Clip];
                var owner = leaf.Alias ?? previous.GetValueOrDefault(leaf.Clip);
                if (owner == null || owner == leaf) continue;
                if (leaf.Clock != owner.Clock) leaf.Inherit(owner);
                inherited = true;
            }
            return inherited;
        }

        public void Publish(Action<MotionClip, bool>? activation)
        {
            foreach (var group in retiring)
                if (!retained.Contains(group)) group.Run(ModifierPass.Deactivate);
            foreach (var clip in next.Keys)
                if (clip != SiblingControl && !previous.ContainsKey(clip)) activation?.Invoke(clip, true);
            foreach (var clip in previous.Keys)
                if (clip != SiblingControl && !next.ContainsKey(clip)) activation?.Invoke(clip, false);
        }
    }

    // The descriptor is persistent; AF10B0 creates a live machine only
    // when the slot contributes. AF7339 can precede that by several frames.
    private sealed class MachineArm(int index, hkbStateMachine saved,
        NestedMachine.Factory create, int? entry) : Node(index, saved.m_name)
    {
        public NestedMachine? Live { get; private set; }
        public bool Borrowed { get; private set; }
        public MachineArm? Previous { get; private set; }
        public bool Retained { get; private set; }
        public Action<NestedMachine>? OnRelease;
        public Action? RetireSources;
        public hkbStateMachine Saved => saved;

        public void TakeOver(NestedMachine target)
        {
            if (entry != null || Live != null || !ReferenceEquals(saved, target.Saved))
                throw new NotSupportedException($"Expected an unforced transfer of {Name}.");
            Live = target;
            Retained = true;
        }

        public NestedMachine Release()
        {
            if (Borrowed || Live == null) throw new InvalidOperationException($"Missing owner of {Name}.");
            Borrowed = true;
            return Live;
        }

        public void TakeOver(MachineArm old)
        {
            TakeOver(old.Release());
            // Transfers start from a stable layer. Its predecessor has
            // retired; don't retain every earlier blender through this arm.
            old.Previous = null;
            Previous = old;
        }
        public void BorrowSwitchTarget(NestedMachine owner)
        {
            if (owner.Player.DestinationMachine is not { } target || !ReferenceEquals(saved, target.Saved)) return;
            if (entry != null || MachineRuntime.Playback(owner.Runtime.Current) is not (hkbStateMachine or
                hkbModifierGenerator { m_modifier: hkbRotateCharacterModifier, m_generator: hkbStateMachine }))
                throw new NotSupportedException($"Expected an unforced direct or turn-wrapped bone switch target {Name}.");
            Live = target;
            Borrowed = true;
        }
        public void Enter(NestedMachine.Published published, NestedMachine.Lookup? reuse)
        {
            Live ??= create(saved, entry, published, reuse: reuse);
            entry = null;
        }
        public void Leave()
        {
            OnRelease?.Invoke(Live!);
            OnRelease = null;
            if (!Borrowed) Live!.Deactivate();
            Live = null;
            Retained = false;
        }
        public void RetainControl() => Retained = true;
        public override void Copy(List<BlenderOperation> order) { }
    }

    private sealed class Branch(int index, string name, BlenderFlags flags, int master, float minimum, float maximum,
        BlenderInputs inputs, BlenderBindings? bindings) : Node(index, name)
    {
        public readonly BlenderBindings? Bindings = bindings;
        // B21EDC and B2276A read the incoming descriptor's mask.
        public float[]?[] Masks = bindings?.Masks ?? [];
        public hkbGenerator? Saved;
        public bool Terminal => Saved is hkbReferencePoseGenerator or BGSGamebryoSequenceGenerator or BSSynchronizedClipGenerator;
        public SynchronizedService? Service;
        public SynchronizedProgress? Progress;
        public Queue<GraphEvent>? Queue;
        public SynchronizedClipPlayer? Participant;
        public GeneratorPose? PrivatePose;
        public Func<GamebryoSequence>? CreateSequence;
        public GamebryoSequence? Sequence;
        public hkbGenerator? SharedKey;
        public hkbManualSelectorGenerator? Selector;
        public Func<OffsetAnimation>? CreateOffset;
        public OffsetAnimation? Offset;
        public bool Switch;
        public bool SkipSwitchUpdate;
        public CyclicBlend? Cyclic;
        public GeneratorEffect? Effect;
        public int[] PreviousSlots = [];
        public PoseMatcher? Matcher;
        public hkbPoseMatchingGenerator? Matching;
        public bool CandidateGroup;
        public bool DeltaOutput, Subtracting;
        public bool SubtractLast => Saved is hkbBlenderGenerator { m_subtractLastChild: true };
        public RagdollInput? Bodies;
        public MatchPoints[] Candidates = [];
        public MatchState? State => Matcher is { } m ? new(Name, Children[m.Current].Name, m.Current,
            m.Best, m.Error, m.TimeSinceBetter, m.Playing, m.ResetPending, m.Weights.ToArray()) : null;
        public bool Frozen;
        public bool RestartSync;
        public ManualSelection? Selection;
        public BlenderInputs Inputs = inputs;
        public Node[] Children = [];
        public ChildEdge[] Edges = [];
        public int[] Slots = [];
        public float[] Weights = [];
        public bool Synchronized => (flags & BlenderFlags.Synchronize) != 0;
        public bool KeepActive => (flags & BlenderFlags.KeepActive) != 0;
        public bool Parametric => (flags & BlenderFlags.Parametric) != 0;
        public int Master => master;

        public void Validate(bool needsSync)
        {
            if (Terminal) return;
            if ((needsSync || master >= 0 || Synchronized) && Matching != null)
                throw new NotSupportedException($"Expected an independent pose matcher: {Name}.");
            if (Selector != null)
            {
                if (Children.Length is < 1 or > 128)
                    throw new NotSupportedException($"Expected 1–128 selector slots on {Name}.");
                return;
            }
            if (Children.Length == 0 || master < -1 || master >= Children.Length ||
                !(Inputs.Threshold >= 0 && float.IsFinite(Inputs.Threshold)) ||
                Inputs.WorldWeights.Any(w => !(w >= 0 && w <= 1)))
                throw new ArgumentException("Expected valid blender children, master, threshold and world weights.");
            const BlenderFlags supported = BlenderFlags.Synchronize | BlenderFlags.SmoothWeights |
                BlenderFlags.KeepActive | BlenderFlags.Parametric | BlenderFlags.Cyclic;
            if ((flags & ~supported) != 0 || !Parametric && (flags & BlenderFlags.Cyclic) != 0)
                throw new NotSupportedException($"Unsupported blender flags {flags}.");
        }

        public override void Copy(List<BlenderOperation> order)
        {
            if (Effect != null) Effect.Copy(Bindings!.Copy(Effect.Inputs, order));
            else if (Selector != null) Selection = Bindings!.Select(Selector, order);
            else if (Bindings != null) Inputs = Bindings.Copy(Inputs, order);
        }

        public void Enumerate()
        {
            // AF1408 reads membership on descent, after binding and
            // activation. Only the returned edges enter the new records.
            Edges = Effect?.Children() ?? (Saved == null
                ? NodeChildren.Blend(null, Children.Length, flags, master, Weights).ToArray()
                : NodeChildren.Enumerate(Saved, ChildFlags.Active | ChildFlags.GeneratorsOnly, new(Selection?.Current ?? 0, Weights,
                    Frozen: Cyclic?.Frozen)).ToArray());
            Slots = Array.ConvertAll(Edges, edge => edge.Slot);
        }

        public void ResolveWeights()
        {
            if (Terminal || Effect != null) return;
            if (CreateOffset != null)
            {
                Offset ??= CreateOffset();
                Offset.Update(Inputs.Parameter);
                Weights = [1];
                return;
            }
            if (Cyclic != null)
            {
                Cyclic.Resolve(this);
                return;
            }
            if (Matcher != null) Inputs = Inputs with { Keys = Matcher.Weights.ToArray() };
            if (Selection is { } choice)
            {
                Weights = new float[Children.Length];
                Weights[choice.Current] = 1;
                return;
            }
            var (_, at, keys, _) = Inputs;
            if (keys.Length != Children.Length || !keys.All(float.IsFinite) || !float.IsFinite(at))
                throw new ArgumentException("Supply one finite key per child and a finite parameter.");
            bool cyclic = (flags & BlenderFlags.Cyclic) != 0;
            Weights = Parametric
                ? GeneratorBlend.Parametric(keys, at, cyclic ? minimum : null, cyclic ? maximum : null)
                : keys.Select(v => GeneratorBlend.Weight(v, (flags & BlenderFlags.SmoothWeights) != 0)).ToArray();
            if (Weights.All(w => w == 0))
                throw new NotSupportedException("A material replay requires a contributing child.");
        }

        public void ResolveHint()
        {
            if (Terminal) return;
            // B023E0/B023F8 read the resolved record's additive bit,
            // including aliases and wrapper copies, without a class test.
            // B0242C: only the last *descriptor* can be the subtrahend.
            // Zero-weight keep-active arms still count as active records.
            int normals = Slots.Count(i => !Children[i].Additive);
            Subtracting = SubtractLast && normals > 1 && Slots[^1] == Children.Length - 1 && !Children[^1].Additive;
            DeltaOutput = Subtracting || normals == 0;
            if (DeltaOutput && Wrapper != null) ValidateDeltaModifiers();
        }

        public void UpdateMatch(bool entering)
        {
            if (Bodies == null || Matching == null) return;
            var points = Bodies.Points(Matching);
            if (entering) Matcher = new(Matching, Bodies.Up, Candidates, points);
            else Matcher!.Update(Step, points, Bodies.Velocity(Matching));
        }
    }

    private Branch root;
    private readonly MachineArm[] arms;
    private MachineArm[] liveArms = [];
    internal bool IndependentMachinePair => !root.Switch && !root.Synchronized && root.Master < 0 &&
        root.Selector == null && arms.Length == 2 && root.Children is [MachineArm, MachineArm];
    internal NestedMachine[] Machines { get; private set; } = [];
    internal bool TookMachine => liveArms.Any(arm => arm.Previous?.Live != null);
    internal bool Transferred(int index) => liveArms[index].Previous?.Live != null;
    internal void NotifyInitial(Action<NestedMachine> activate, Action<MotionClip>? clip) =>
        NotifyEntries(active, activate, clip, freshOnly: false);

    private void NotifyEntries(List<Node> records, Action<NestedMachine>? activate, Action<MotionClip>? clip, bool freshOnly)
    {
        foreach (var node in records)
        {
            if (freshOnly && !node.Fresh || node.Mirror != null) continue;
            if (node is MachineArm { Borrowed: false, Retained: false, Live: { } child }) activate?.Invoke(child);
            else if (node is Leaf leaf && leaf != directDestination) clip?.Invoke(leaf.Clip);
        }
    }
    // Machine and ordinary leaf seeks interleave on the same descent.
    // BlenderFrame.Seeks only addresses this tree's own indexed leaves.
    internal List<(MotionClip Clip, float Seconds)> ControlSeeks { get; } = [];
    private void RecordSeek(MotionClip clip, float seconds) => ControlSeeks.Add((clip, seconds));
    private readonly Func<hkbModifierGenerator, Skeleton, StateModifiers>? createModifiers;
    private readonly HashSet<hkbModifier> exclusive = new(ReferenceEqualityComparer.Instance);
    internal bool SharesModifiers(StateModifiers group) => exclusive.Overlaps(group.ExclusiveNodes);
    private readonly Leaf[] leaves;
    private Skeleton? resolvedRig;
    private Skeleton rig => resolvedRig ??
        throw new NotSupportedException("Supply the character rig before activating a generator without a live pose source.");
    private readonly BoneTransform[] reference;
    private List<Node> active = [];
    private Matrix4x4 trajectory = Matrix4x4.Identity;
    private double time;
    public BlenderBindings? Bindings => root.Bindings;
    public IReadOnlyList<int> VariableIndices { get; private set; } = [];
    public BlenderInputs Inputs => root.Inputs;
    public BlenderFrame Current { get; private set; }
    public PoseMatcher? Matcher => root.Matcher;
    public bool HasCyclicTransition { get; private set; }
    public CyclicState? Cyclic => HasCyclicTransition ?
        (active.Find(n => n is Branch { Cyclic: not null }) as Branch)?.Cyclic?.State : null;
    internal IEnumerable<CyclicState> CyclicTransitions =>
        active.OfType<Branch>().Where(b => b.Cyclic != null).Select(b => b.Cyclic!.State)
            .Concat(Machines.SelectMany(m => m.Player.CyclicTransitions));
    public IEnumerable<SequenceState> Sequences => active.OfType<Branch>()
        .Where(b => b.Sequence != null && b.Mirror == null).Select(b => b.Sequence!.State)
        .Concat(Machines.SelectMany(m => m.Player.Sequences));
    public IEnumerable<SynchronizedClipPlayer> Participants => active.OfType<Branch>()
        .Where(b => b.Mirror == null).Select(b => b.Participant).OfType<SynchronizedClipPlayer>()
        .Concat(Machines.SelectMany(m => m.Player.Participants));
    public IEnumerable<MatchState> Matches => Machines.SelectMany(m => m.Player.Matches)
        .Concat(active.OfType<Branch>().Select(b => b.State).OfType<MatchState>());
    internal Skeleton Rig => rig;
    internal hkbGenerator? SavedRoot { get; private set; }
    internal GraphClock Sync => root.Sync;
    internal GeneratorEffect? Effect => root.Effect;
    internal Action<MotionClip>? Resetting { get; init; }
    internal Node MovementRoot => root.Mirror ?? root;
    public IEnumerable<BlenderParents> ActiveParents => active.Select(node =>
        new BlenderParents(node.Index, node.References, node.DeltaParent?.Index, node.EventParent?.Index,
            node.SynchronizedEdge));
    // A borrowed arm still resolves for nested guards and cascading exits.
    // Machines only lists owners for update, dispatch and retirement.
    internal MachineRuntime? ResolveArm(hkbStateMachine saved) =>
        Array.Find(arms, a => ReferenceEquals(a.Saved, saved))?.Live?.Runtime;
    private MachineArm? NestedArm { get; init; }
    internal NestedMachine? Machine => NestedArm?.Live;
    internal IEnumerable<MotionClip> Clips => reachable.Select(c => c.Clip);
    // Keep diagnostic slot numbers stable when a live subtree becomes the root.
    private Leaf[] reachable = [];
    private IEnumerable<T> Ordered<T>(Func<MotionPlayer,IEnumerable<T>> machines, Func<Leaf,T> clip, bool primary)
    {
        foreach (var node in active)
            if (node is MachineArm { Borrowed: false, Live: { } live })
            {
                foreach (var item in machines(live.Player)) yield return item;
            }
            else if (node is Leaf leaf && leaf != directDestination && (!primary || leaf.Alias == null)) yield return clip(leaf);
    }
    internal IEnumerable<MotionClip> ActiveClips => Ordered(m => m.ActiveLeaves,c => c.Clip,false);
    internal IEnumerable<(string Clip, ClipClock Clock, float Rate)> ActiveControls =>
        Ordered(m => m.ActiveControls,c => (c.Name, c.Clock, c.Rate),true);
    internal MotionClip ClipAt(int index) => leaves[index].Clip;
    internal ClipClock? SelectedControl(MotionClip clip) =>
        root.Selector != null && root.Children[root.Slots[0]] is Leaf { Alias: null } leaf &&
        leaf.Clip == clip ? leaf.Clock : null;
    internal NestedMachine? SelectedMachine =>
        root.Selector != null && root.Children[root.Slots[0]] is MachineArm { Borrowed: false } arm
            ? arm.Live : null;
    internal void MapSelectedControl(ClipClock clock, float step, bool suppressed)
    {
        if (root.Children[root.Slots[0]] is not Leaf leaf || leaf.Clock != clock)
            throw new NotSupportedException($"Changing the shared selector input during a handoff: {root.Name}.");
        leaf.Step = step;
        leaf.CueSuppressed = suppressed;
    }
    internal bool Primary(int index) => leaves[index] != directDestination && leaves[index].Alias == null;
    internal bool HasFixedControl(MotionClip clip) =>
        clip.Loop && SavedRoot is hkbBlenderGenerator group && ActiveGenerators.FixedSlots(group) &&
        group.m_children.All(c => c.m_generator is hkbStateMachine or hkbClipGenerator { m_variableBindingSet: null }) &&
        reachable is [{ Active: true, Independent: true, Alias: null, SharedPath: false } leaf] &&
        leaf.Clip == clip && directDestination == null;
    internal BoneTransform LastDelta { get; private set; }
    internal ModifierTracks GeneratedTracks => root.Controls;

    // Independent fixed pairs can keep the second control across a change
    // of owning machine. Leave masks and movement weights on each descriptor.
    private Leaf? FixedOverlay => ActiveGenerators.IndependentPair(SavedRoot) &&
        SavedRoot is hkbBlenderGenerator { m_children: [_, { m_generator: hkbClipGenerator
            { m_variableBindingSet: null, m_mode: 0 or 1 } }] } &&
        root.Children is [Leaf or MachineArm, Leaf { Active: true, Additive: false, Alias: null } leaf] ? leaf : null;

    internal bool InheritOverlay(BlenderPlayer source, MotionClip clip)
    {
        if (FixedOverlay is not { } target || source.FixedOverlay is not { } old ||
            old.Clip != clip || target.Clip != clip || ReferenceEquals(SavedRoot, source.SavedRoot)) return false;
        target.Inherit(old);
        old.Alias = target;
        // A cue can enter the new tree after the update. Its first pose
        // already uses the carried time, even before the next MapSteps.
        RefreshSync();
        Current = Publish(0, [.. Current.Order], [], advance: false);
        return true;
    }

    public BlenderPlayer(BlenderChild[] children, int flags = 0, float parameter = 0,
        int master = -1, float minimum = -1, float maximum = 1, float threshold = 0)
        : this(Direct(children, flags, parameter, master, minimum, maximum, threshold)) { }

    private static Branch Direct(BlenderChild[] children, int flags, float parameter,
        int master, float minimum, float maximum, float threshold) =>
        new(-1, "root", (BlenderFlags)flags, master, minimum, maximum, new(threshold, parameter,
            children.Select(c => c.Key).ToArray(), children.Select(c => c.WorldWeight).ToArray()), null)
        {
            Children = children.Select((c, i) => new Leaf(i, c.Clip, null, i)).ToArray(),
            Masks = children.Select(c => c.Mask).ToArray()
        };

    public static BlenderPlayer FromGenerator(hkbBlenderGenerator root, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve) => FromGenerator((hkbGenerator)root, variables, resolve);

    /// <summary>Isolated matching root. Candidates are mapped ragdoll positions
    /// in child order; live input is in world coordinates.</summary>
    public static BlenderPlayer FromPoseMatching(hkbPoseMatchingGenerator node,
        Func<hkbClipGenerator, MotionClip> resolve, Vector3 up, IReadOnlyList<MatchPoints> candidates,
        MatchPoints world)
    {
        if (node.m_children.Count != candidates.Count)
            throw new NotSupportedException($"Expected one mapped candidate per unbound independent child on {node.m_name}.");
        var branch = new SavedVisit(resolve, Variables.Empty) { SuppliedCandidates = true }.Compile(node);
        branch.Matcher = new(node, up, candidates, world);
        return new(branch);
    }

    internal static bool IsTree(hkbGenerator? node) =>
        node is hkbManualSelectorGenerator or hkbBlenderGenerator or BSCyclicBlendTransitionGenerator or
            BSBoneSwitchGenerator or BSOffsetAnimationGenerator or hkbReferencePoseGenerator or BGSGamebryoSequenceGenerator
            or BSSynchronizedClipGenerator;

    internal static bool TransfersMachine(BlenderPlayer old, hkbGenerator next) =>
        !ReferenceEquals(old.SavedRoot, next) && next is hkbBlenderGenerator to && ActiveGenerators.FixedSlots(to) &&
        old.SavedRoot is hkbBlenderGenerator from && ActiveGenerators.FixedSlots(from) &&
        to.m_children.Any(c => old.Machines.Any(m => ReferenceEquals(m.Saved, ActiveGenerators.Unwrap(c.m_generator))));

    internal NestedMachine? ReleaseMachine(hkbStateMachine next)
    {
        if (!(IndependentMachinePair && liveArms.Length == 2 ||
              ActiveGenerators.MixedMachinePair(SavedRoot) && liveArms.Length == 1) ||
            Array.Find(liveArms, a => a.Saved == next) is not { } arm) return null;
        var child = arm.Release();
        RefreshMachines();
        return child;
    }

    // The destination reuses the saved generator, including the wrapper
    // itself. Leave its pose visible to the blender, but move the modifier
    // lifetime and the single child visit to the new machine path.
    internal NestedMachine? ReleaseArm(hkbGenerator saved, out StateModifiers? modifiers, Action<NestedMachine>? onRelease = null)
    {
        modifiers = null;
        if (SavedRoot is not hkbBlenderGenerator group || !ActiveGenerators.FixedSlots(group) ||
            liveArms is not [{ SharedPath: false, Live: { Referenced: false } } arm] ||
            !group.m_children.Any(c => ReferenceEquals(c.m_generator, saved))) return null;
        if (arm.DeltaParent is Branch { Wrapper: { } wrapper } parent)
        {
            if (wrapper != saved || parent.Modifiers is not { CanTransferArm: true } groupModifiers) return null;
            modifiers = groupModifiers;
            exclusive.ExceptWith(modifiers.ExclusiveNodes);
            parent.Modifiers = null;
        }
        else if (arm.Saved != saved) return null;
        arm.OnRelease = onRelease;
        var child = arm.Release();
        RefreshMachines();
        return child;
    }

    public static BlenderPlayer FromGenerator(hkbGenerator root, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve, RagdollInput? ragdoll = null, Properties? properties = null,
        Func<hkbClipGenerator, OffsetBinding>? offsetBinding = null, Skeleton? characterRig = null,
        SequenceService? sequences = null) =>
        FromState(root, variables, resolve, ragdoll, null, null, properties: properties, offsetBinding: offsetBinding,
            characterRig: characterRig, sequences: sequences, rates: new());

    internal static BlenderPlayer FromState(hkbGenerator root, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve, RagdollInput? ragdoll,
        NestedMachine.Factory? create, int? entry,
        Func<hkbModifierGenerator, Skeleton, StateModifiers>? modifiers = null, MotionPlayer? owner = null,
        Properties? properties = null, BehaviorLinks? links = null, Func<hkbClipGenerator, OffsetBinding>? offsetBinding = null,
        Skeleton? characterRig = null, SequenceService? sequences = null, ClipRates? rates = null,
        SynchronizedService? synchronized = null, Queue<GraphEvent>? queue = null,
        Dictionary<BSSynchronizedClipGenerator, SynchronizedProgress>? inPlaceProgress = null,
        hkbStateMachine? targetMachine = null, GeneratorEffect? effect = null, Action<MotionClip>? resetting = null)
    {
        if (!IsTree(root) && effect == null)
            throw new NotSupportedException($"Unsupported live tree root: {root.m_name}.");
        var visit = new SavedVisit(resolve, variables)
        {
            Ragdoll = ragdoll, Properties = properties, Links = links, Create = create, Target = targetMachine, Effect = effect,
            Entry = entry, WithModifiers = modifiers != null, OffsetBinding = offsetBinding, Sequences = sequences,
            Rates = rates, Synchronized = synchronized, Queue = queue, InPlaceProgress = inPlaceProgress
        };
        var top = visit.Compile(root);
        var machines = visit.Machines;
        if (effect != null)
        {
            if (owner == null || top.Children[0] is not Leaf source || source.Clip != owner.Destination ||
                machines.Count != 0 || owner.Borrowed)
                throw new NotSupportedException("Generator transitions require a direct source and machine-free inputs.");
            source.Clock = owner.DestinationClock!;
            source.Rate = owner.ActiveControls.Single().Rate;
            source.Start = owner.DestinationStart;
            source.Active = true;
            source.Delta = owner.LastDelta;
            effect.Activate(node => node == effect.Source, owner.DefaultEvents);
        }
        if (owner is { ActiveTransitions: 0, DestinationTree: { } old } && TransfersMachine(old, root))
        {
            // Same saved machine, possibly a different descriptor index.
            // Keep the live subtree; the two poses still use separate masks.
            foreach (var arm in machines)
                if (old.liveArms.SingleOrDefault(a => ReferenceEquals(a.Saved, arm.Saved)) is { } source)
                    arm.TakeOver(source);
            old.RefreshMachines();
        }
        else if (owner != null && entry == null && (ActiveGenerators.IndependentPair(root) &&
            ActiveGenerators.ParallelMachines(root) || ActiveGenerators.MixedMachinePair(root)))
        {
            foreach (var arm in machines)
                if (owner.ReleaseMachine(arm.Saved) is { } direct) arm.TakeOver(direct);
        }
        bool transfer = root is hkbManualSelectorGenerator manual && machines.Count == 1 &&
            manual.m_generators.Contains(targetMachine!) && !manual.m_generators.Any(g => ActiveGenerators.OverlayBasis(g) != null) &&
            targetMachine!.m_states.Any(s =>
                s.m_generator is hkbClipGenerator or hkbManualSelectorGenerator && visit.Published(s.m_generator));
        return new(top, modifiers, machines.ToArray(), owner, transfer, characterRig ?? owner?.Rig)
        {
            SavedRoot = root,
            Resetting = resetting,
            NestedArm = machines.Find(a => ReferenceEquals(a.Saved, targetMachine))
        };
    }

    private BlenderPlayer(Branch root, Func<hkbModifierGenerator, Skeleton, StateModifiers>? modifiers = null,
        MachineArm[]? machineArms = null, MotionPlayer? owner = null, bool transfersControls = false,
        Skeleton? characterRig = null)
    {
        this.root = root;
        TransfersControls = transfersControls;
        createModifiers = modifiers;
        arms = machineArms ?? [];
        IndexTree();
        leaves = reachable;
        // Only a live edge may activate a machine, draw its start state or
        // enqueue entry events. Let descent supply a missing character rig.
        resolvedRig = leaves.FirstOrDefault()?.Clip.Rig ?? characterRig;
        if (leaves.Any(c => c.Clip.Rig != rig) || leaves.Select(c => c.Clip).Distinct().Count() != leaves.Length)
            throw new ArgumentException("Expected distinct clips on a common rig.");
        List<BlenderOperation> order = [];
        Reconcile(order, owner?.SharedArms(this), null);
        reference = rig.Bones.Select(b => b.ReferencePose).ToArray();
        Current = Publish(0, order, []);
    }

    private void IndexTree()
    {
        bool hasCyclic = false;
        List<int> indices = [];
        HashSet<(Branch, bool, bool)> validated = [];
        HashSet<Leaf> controls = [];
        void Validate(Branch b, bool needsSync = false, bool independent = true)
        {
            if (!validated.Add((b, needsSync, independent))) return;
            b.Validate(needsSync);
            hasCyclic |= b.Cyclic != null;
            if (b.Children.OfType<Leaf>().Any(l => l.Clip.Additive))
            {
                if (b.Switch || b.Matching != null || b.Children.Any(c => c is Branch { Matching: not null }))
                    throw new NotSupportedException($"Expected additive clips under a blender or selector: {b.Name}.");
                if (b.CandidateGroup && !(b.Children is [Leaf { Clip.Additive: false }, Leaf { Clip.Additive: true }] &&
                    b.Inputs.Keys[0] > 1.1920929e-7f && b.Inputs.WorldWeights[1] == 0))
                    throw new NotSupportedException($"Expected an additive overlay on a fixed two-child candidate: {b.Name}.");
            }
            if (b.Bindings != null) indices.AddRange(b.Bindings.Indices);
            if (independent && (b.Terminal || b.Wrapper != null ||
                b.Saved is hkbBlenderGenerator && b.Matching == null && !b.CandidateGroup))
                b.SharedKey = b.Saved;
            independent &= !b.Synchronized && b.Master < 0 && b.Matching == null;
            needsSync |= b.Synchronized || b.Master >= 0;
            // The private cyclic clone references the very same descendants.
            var children = b.Cyclic == null ? b.Children : b.Children[..1];
            foreach (var child in children)
            {
                if (child is Branch group) Validate(group, needsSync, independent);
                else if (child is Leaf c)
                {
                    c.Independent &= independent;
                    controls.Add(c);
                }
            }
        }
        Validate(root);
        reachable = controls.OrderBy(l => l.Index).ToArray();
        HasCyclicTransition = hasCyclic;
        VariableIndices = indices.Distinct().ToArray();
    }

    public BlenderFrame Step(float dt, float? parameter = null, float[]? weights = null)
    {
        if (Matcher != null && root.Bodies == null) throw new InvalidOperationException("Supply the live pose through StepMatching.");
        if (root.Bodies != null && (weights != null || parameter.HasValue))
            throw new InvalidOperationException("Matching weights come from the ragdoll pose.");
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        if ((parameter.HasValue && !root.Parametric) || (weights != null && root.Parametric))
            throw new ArgumentException("Use parameter for fixed keys or weights for ordinary children.");
        if (Bindings != null && (weights != null || parameter != null))
            throw new ArgumentException("Supply saved blender controls through graph variables.");
        if (weights != null || parameter != null)
            root.Inputs = Inputs with { Keys = weights?.ToArray() ?? Inputs.Keys, Parameter = parameter ?? Inputs.Parameter };
        return Evaluate(dt);
    }

    public BlenderFrame StepMatching(float dt, MatchPoints world, Vector3 pelvisVelocity, IEnumerable<int> events)
    {
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        if (root.Bodies != null) throw new InvalidOperationException("Publish the sample through RagdollInput.");
        var matcher = Matcher ?? throw new InvalidOperationException("Expected a pose matching root.");
        foreach (int id in events) matcher.Dispatch(id);
        matcher.Update(dt, world, pelvisVelocity);
        return Evaluate(dt);
    }

    /// <summary>Run both event passes for an isolated tree with live inputs.
    /// Clip events go to the post-update membership, after synchronization.</summary>
    public BlenderFrame StepEvents(float dt, IEnumerable<int> external, Func<string, int> eventIndex)
    {
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        if (Matcher != null && root.Bodies == null) throw new InvalidOperationException("Use StepMatching.");
        foreach (int id in external) Dispatch(id);
        var frame = Evaluate(dt);
        if (frame.Pose.Crossings.Count == 0) return frame;
        foreach (var cue in frame.Pose.Crossings) Dispatch(eventIndex(cue.Event));
        return Current = frame with { Nodes = frame.Nodes.Select((n, i) =>
            active[i] is Branch { Matcher: not null } b ? n with { Match = b.State } : n).ToArray() };
    }

    internal bool Dispatch(int eventId, List<ModifierEvent>? trace = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(eventId);
        bool changed = false;
        foreach (var node in active)
        {
            if (node.Mirror != null || node.Suppressed) continue;
            if (node is Branch branch)
            {
                branch.Matcher?.Dispatch(eventId);
                branch.Cyclic?.Dispatch(eventId, branch.Inputs.TransitionDuration);
            }
            if (node.Modifiers != null) changed |= node.Modifiers.Receive(eventId,
                trace ?? throw new InvalidOperationException("Arm modifiers require machine event dispatch."));
        }
        return changed;
    }

    internal void RebuildModifiers(bool entering)
    {
        if (exclusive.Count != 0)
            foreach (var node in active)
                if (node.Mirror == null) node.Modifiers?.Rebuild(entering);
    }

    /// <summary>65237 on published controls, before supplying the next frame's inputs.</summary>
    public PlayingClip[] Collect(Func<MotionClip, CacheSampler?> cache, float offset) => Collect(cache, offset, 1, 1);

    /// <summary>Visit this subtree with independent incoming pose and movement weights.</summary>
    public PlayingClip[] Collect(Func<MotionClip, CacheSampler?> cache, float offset, float poseWeight, float motionWeight)
    {
        if (!float.IsFinite(offset)) throw new ArgumentOutOfRangeException(nameof(offset));
        if (!float.IsFinite(poseWeight)) throw new ArgumentOutOfRangeException(nameof(poseWeight));
        if (!float.IsFinite(motionWeight)) throw new ArgumentOutOfRangeException(nameof(motionWeight));
        return new MovementVisit(cache, offset).Collect(MovementRoot, poseWeight, motionWeight);
    }

    // Independent blenders pass through the parent step. The wrapper
    // immediately above the machine maps it using the child's last clock.
    internal float MachineStep(int index, bool zeroGraphStep = false)
    {
        var arm = liveArms[index];
        if (arm.Previous is { SynchronizedEdge: true, Live: not null } previous) arm = previous;
        return arm.Live!.MapReferenceStep(arm.Step, zeroGraphStep);
    }

    internal void SetSuppression(bool suppressed)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            var node = active[i];
            var record = node.Mirror ?? node;
            // Descendants follow this path's event parent, including a
            // mirrored parent whose live record is in another tree.
            node.Suppressed = suppressed || node.EdgeSuppressed || node.EventParent?.Suppressed == true;
            record.Suppressed = node.Suppressed;
            // An unshared wrapper keeps its own suppression even when its
            // clip's last parent is on the other side of the effect.
            if (record is Leaf leaf) (leaf.Alias ?? leaf).CueSuppressed = record.Suppressed;
        }
    }

    // AD0EA0 walks the published records backwards. No binding has been copied yet.
    internal void MapSteps(float dt, bool suppressed, (MotionClip Clip, bool Muted)? overlay = null, bool zeroGraphStep = false)
    {
        SetSuppression(suppressed);
        if (overlay is { } retained) leaves.Single(c => c.Clip == retained.Clip).CueSuppressed = retained.Muted;
        root.Step = dt;
        for (int j = active.Count - 1; j >= 0; j--)
        {
            var node = active[j];
            if (node.Mirror != null) continue;
            node.Modifiers?.SetUpdateStep(node.Step);
            // AF175D replaces the independent descriptor with the later
            // machine as +78. Map the selector's clock once before its turn
            // in the reverse active list, even though its first path owns it.
            if (node is MachineArm { Live.Player.SharedGroup: Branch { Selector: not null } shared } arm)
                shared.Step = zeroGraphStep ? 0 : arm.Live.Player.MapBorrowedStep(arm.Step);
            if (node is Leaf { Alias: { } primary, DeltaParent.Wrapper: not null })
                primary.Step = node.Step;
            if (node is Branch b)
                foreach (int i in b.Slots)
                {
                    var child = b.Children[i];
                    if (child.DeltaParent != b) continue;
                    // B03820 aliases the clock, but B03600 doesn't mark the
                    // arm synchronized. AD0FF6 passes the selector step through.
                    // B04CAC freezes the children on the previous sync pass.
                    child.Step = zeroGraphStep || b.Frozen || child.ZeroDelta ? 0 : child.SynchronizedEdge
                        ? b.Sync.ChildStep(child.Sync, b.Step) : b.Step;
                }
        }
        // A machine edge is published when that machine returns. A later
        // synchronized blender edge can replace it before AD0EA0 runs.
        foreach (var arm in liveArms)
        {
            var player = arm.Live!.Player;
            if (!player.Borrowed || player.DestinationMachine is not { } target) continue;
            float wrapped = player.MapBorrowedStep(arm.Step);
            foreach (var earlier in liveArms)
            {
                if (earlier == arm) break;
                if (earlier.Live == target && !earlier.SynchronizedEdge) earlier.Step = wrapped;
                earlier.Live!.Player.MapSharedDestination(player, arm.Step, zeroGraphStep);
            }
        }
        // Every direct machine edge is synchronized. AF177E selects the
        // final edge for the clip, independently of each machine's own dt.
        foreach (var arm in liveArms)
            if (arm.ClockAlias is MachineArm owner)
                owner.Live!.Player.SetControlStep(arm.Step);
    }

    // ACDFE0 and ACE230 mark the target and propagate marks down the
    // reverse active list. Shared descendants receive just one callback.
    private static IEnumerable<Node> Descendants(Node target, List<Node> records)
    {
        if (target is not Branch)
        {
            yield return target;
            yield break;
        }
        HashSet<Node> pending = [target];
        for (int j = records.Count - 1; j >= 0 && pending.Count != 0; j--)
        {
            var node = records[j];
            if (!pending.Remove(node)) continue;
            yield return node;
            if (node is Branch b)
                foreach (int i in b.Slots) pending.Add(b.Children[i]);
        }
        if (pending.Count != 0) throw new InvalidOperationException("Missing active generator records.");
    }

    // ACE0F2 reads +78 even when that parent is outside the selected subtree.
    private static void Seek(Node target, float seconds, List<BlenderOperation> order, List<Node> records,
        Action<MotionClip, float>? record = null)
    {
        foreach (var node in Descendants(target, records))
        {
            float time = seconds;
            if (node != target)
            {
                var parent = node.DeltaParent!.Sync;
                time = parent.Frequency == 0 || node.Sync.Frequency == 0
                    ? parent.Local : parent.MapTo(node.Sync);
            }
            SeekRecord(node, time, order, record);
        }
    }

    private static void SeekRecord(Node node, float syncTime, List<BlenderOperation> order,
        Action<MotionClip, float>? record)
    {
        node.Sync = node.Sync with { Local = syncTime };
        if (node is Leaf c)
        {
            order.Add(new(BlenderAction.Seek, c.Index, syncTime));
            record?.Invoke(c.Clip, syncTime);
            c.Clock.Seek(syncTime, c.Rate, c.Start);
            return;
        }
        if (node is MachineArm machine && record != null)
        {
            var control = machine.ClockAlias as MachineArm ?? machine;
            node.Sync = control.Live!.Player.SeekMachine(syncTime, record, false);
            return;
        }
        if (node is MachineArm)
            throw new NotSupportedException("Effect seeks through a synchronized machine blender are not verified.");
        var b = (Branch)node;
        b.Sequence?.Seek(syncTime);
        if (b.Cyclic?.Crossing == true)
            throw new NotSupportedException("External seeks during a cyclic cross-blend are not verified.");
    }

    // A group reached through two descriptors has one set of children,
    // clocks and wrappers. Keep descriptor indices and masks path-local.
    private void Inherit(Node node, Node source, StateModifiers? modifiers)
    {
        node.ClockAlias = null;
        node.Sync = source.Sync;
        node.Modifiers = modifiers;
        if (modifiers != null) exclusive.UnionWith(modifiers.ExclusiveNodes);
        if (node is Leaf leaf) leaf.Inherit((Leaf)source, sameGroup: true);
        else if (node is Branch { Matching: null } branch && source is Branch group)
        {
            if (group.Participant != null)
                throw new NotSupportedException($"Transferring a live synchronized participant: {group.Name}.");
            branch.Inputs = group.Inputs;
            branch.Selection = group.Selection;
            branch.Weights = group.Weights;
            branch.Edges = group.Edges;
            branch.Slots = group.Slots;
            branch.PreviousSlots = group.PreviousSlots;
            branch.RestartSync = group.RestartSync;
            branch.DeltaOutput = group.DeltaOutput;
            branch.Subtracting = group.Subtracting;
        }
        else throw new NotSupportedException($"Cannot share a matcher or machine arm: {node.Name}.");
    }

    private void Mirror(Node node, Node owner) =>
        new ActiveVisit(this, [], [], null, copyOnly: true).Visit(node, new(null, owner));

    private readonly record struct Incoming(Node? Previous, Node? Mirror, bool Reset = false);

    private sealed class ActiveVisit(BlenderPlayer tree, List<Node> next, List<BlenderOperation> order,
        SharedLeaves? shared, bool copyOnly = false) : GraphVisitor<Node, Incoming, Node>
    {
        protected override IEnumerable<ChildEdge> Enter(Node node, ref Incoming path)
        {
            Node? mirror = path.Mirror ?? (shared == null ? node.Mirror : null);
            if (mirror == null && shared != null && node is Branch { SharedKey: { } key })
            {
                mirror = shared.Published(key);
                path = path with { Previous = shared.Previous(key) ?? path.Previous };
            }
            if (mirror != null)
            {
                path = new(null, mirror);
                node.Mirror = mirror;
                tree.Inherit(node, mirror, mirror.Modifiers);
            }
            else
            {
                if (path.Reset && node.Active)
                {
                    if (node is not Leaf leaf)
                        throw new NotSupportedException($"Reset of a live composite generator: {node.Name}.");
                    // AF1277 retires the previous instance before AF131E
                    // activates it again, including during an update.
                    tree.Resetting?.Invoke(leaf.Clip);
                    order.Add(new(BlenderAction.Deactivate, leaf.Index));
                    node.Active = false;
                }
                tree.EnterRecord(node, next, order, shared, path.Previous);
                if (node is Branch group) group.Enumerate();
            }
            return node is Branch branch ? branch.Edges : Array.Empty<ChildEdge>();
        }

        protected override Node Resolve(Node node, Incoming path, ChildEdge edge, out Incoming incoming)
        {
            incoming = new((path.Previous as Branch)?.Children[edge.Slot], (path.Mirror as Branch)?.Children[edge.Slot],
                path.Reset || edge.Reset);
            return ((Branch)node).Children[edge.Slot];
        }

        protected override void Connect(ref Incoming path, Node? child)
        {
            if (!copyOnly) child!.References++;
        }

        protected override Node Finish(Node node, Incoming path)
        {
            if (!copyOnly)
            {
                node.DeltaParent = node.EventParent = null;
                node.References = 0;
                node.SynchronizedEdge = false;
                node.ZeroDelta = true;
                node.EdgeSuppressed = false;
                next.Add(node); // AF1593, after every child
            }
            return node;
        }

        protected override void Publish(Node node, Incoming path)
        {
            if (copyOnly) return;
            if (node is Branch branch) IndexParents(branch);
            if (path.Mirror == null) tree.SynchronizeRecord(node, next, order);
        }
    }

    private void EnterRecord(Node node, List<Node> next, List<BlenderOperation> order,
        SharedLeaves? shared, Node? prior)
    {
        if (prior != null && prior != node && shared!.WasActive(prior))
        {
            Inherit(node, prior, shared.Modifiers(prior));
            node.Step = active.Count == 0 ? 0 : prior.Step;
            node.Active = true;
        }
        shared?.ResolveControl(node);
        node.Mirror = null;
        node.ClockAlias = null;
        node.Fresh = !node.Active;
        if (node.Fresh && node != directDestination)
        {
            // ACE5D0 removes a retired clone. A new clone starts from
            // the saved speed before ADBA30 copies any bound override.
            if (node is Leaf fresh)
                fresh.Rate = fresh.Rates?.Read(fresh.Clip) ?? (float)fresh.Clip.Rate;
            node.Copy(order);
            order.Add(new(BlenderAction.Activate, node.Index));
            if (node is Branch group)
            {
                group.Offset = null;
                group.Sequence = group.CreateSequence?.Invoke();
                if (group.Saved is BSSynchronizedClipGenerator sync)
                {
                    if (group.Service == null || group.Queue == null)
                        throw new NotSupportedException($"Supply a synchronized scene service and event queue for {sync.m_name}.");
                    group.Participant = group.Service.Activate(sync, rig, group.Progress);
                }
                group.UpdateMatch(entering: true);
                group.ResolveWeights();
            }
            else if (node is MachineArm machine)
            {
                NestedMachine? Published(hkbStateMachine target)
                {
                    foreach (var record in next)
                        if (record is MachineArm { Live: { } live } &&
                            (live.Saved == target || live.Player.DestinationMachine?.Saved == target))
                            return live;
                    return null;
                }
                MotionPlayer? Reuse(hkbStateMachine parent, hkbGenerator saved)
                {
                    if (parent != machine.Saved) return null;
                    if (next.Find(n => n is Branch { Master: -1, Synchronized: false } b &&
                        (ReferenceEquals(b.SharedKey, saved) ||
                         ReferenceEquals(b.Selector, saved)))
                        is not Branch group) return null;
                    return new(this, group, machine.Saved.m_maxSimultaneousTransitions);
                }
                // A switch's default may already own the override directly
                // or under a turn wrapper. Keep that path's active position.
                if (root.Switch && Published(machine.Saved) is { } owner)
                    machine.BorrowSwitchTarget(owner);
                machine.Enter(Published, root is { Synchronized: false, Master: -1 } && next.Count > 0 ? Reuse : null);
                resolvedRig ??= machine.Live!.Player.Rig;
            }
            else
            {
                var leaf = (Leaf)node;
                leaf.Clock = new(leaf.Clip, leaf.Fraction is float fraction ? ClipClock.ControlledStart(leaf.Clip, fraction)
                    : ClipClock.FreshStart(leaf.Clip, leaf.Start, leaf.Rate));
                leaf.Delta = BoneTransform.Identity;
                leaf.Speed = 0;
            }
        }
    }

    private static void Echo(GeneratorEffect effect, Node target, float seconds, List<Node> records)
    {
        foreach (var node in Descendants(target, records))
        {
            if (node is Branch { Saved: hkbBlenderGenerator } branch) branch.RestartSync = true; // B02500
            else if (node is Leaf leaf)
            {
                effect.Echoed?.Invoke(new(leaf.Name, seconds));
                if (leaf.Fraction == null) // AE9248
                    leaf.Clock.Reenter(Reentry.Blend, seconds, leaf.Start, leaf.Rate);
            }
            else if (node is not Branch { Saved: hkbManualSelectorGenerator or hkbModifierGenerator })
                throw new NotSupportedException($"Unverified echo callback on {node.Name}.");
        }
    }

    private void SynchronizeEffect(Branch group, List<Node> next, List<BlenderOperation> order)
    {
        var effect = group.Effect!;
        var transition = group.Children[1];
        var target = group.Children[2];
        if (!effect.Retired)
            effect.Synchronize(transition.Sync, target.Sync,
                seconds => Echo(effect, transition, seconds, next), seconds => Seek(target, seconds, order, next, RecordSeek));
        group.Sync = effect.Retired ? target.Sync : transition.Sync;
        group.Weights = new float[group.Children.Length];
        float second = effect.Retired ? 0 : effect.SecondWeight();
        group.Weights[group.Slots[0]] = 1 - second;
        if (group.Slots.Length > 1) group.Weights[group.Slots[1]] = second;
    }

    internal (MotionClip Clip, ClipClock Clock, float Rate, float Start, double Speed, ClipRates? Rates) EffectDestination()
    {
        var leaf = (Leaf)root.Children[2];
        return (leaf.Clip, leaf.Clock, leaf.Rate, leaf.Start, leaf.Speed, leaf.Rates);
    }

    private void SynchronizeRecord(Node node, List<Node> next, List<BlenderOperation> order)
    {
        if (node is Leaf c)
            c.Sync = GraphClock.From(c.Clip, c.Clock.Local, rate: c.Rate, start: c.Start, returning: c.Clock.Returning);
        else if (node is MachineArm live)
        {
            if (live.Live!.Player.SharedGroup is { } group)
            {
                if (!next.Contains(group))
                    throw new NotSupportedException($"Changing the owner of shared group {group.Name}.");
                // AD04EE may have selected a dormant descriptor. Only the
                // current descent can supply its live cascade target.
                var runtime = live.Live.Runtime;
                var target = runtime.Target(runtime.PlaybackState);
                runtime.Nested = (next.Find(n => n is MachineArm a && ReferenceEquals(a.Saved, target))
                    as MachineArm)?.Live?.Runtime;
            }
            if (live.Borrowed && root.Switch &&
                !next.Exists(n => n is MachineArm owner && owner.Live!.Player.DestinationMachine == live.Live))
                throw new NotSupportedException($"Changing the default owner of a shared bone switch arm: {live.Name}.");
            if (!live.Borrowed) live.RetireSources = live.Live!.Player.RetainArm();
            if (!live.Borrowed && live.Previous == null) BindActiveClip(live, next);
            if (live.ClockAlias == null) live.Sync = live.Live!.PublishedClock;
        }
        else if (node is Branch b)
        {
            b.ResolveHint();
            if (b == root && b.DeltaOutput)
                throw new NotSupportedException($"Live additive overlays require an active normal base: {b.Name}.");
            if (b.Matcher is { } matcher)
            {
                b.Frozen = !matcher.Playing;
                if (b.Frozen)
                    foreach (int i in b.Slots)
                    {
                        var child = b.Children[i];
                        child.Sync = GraphClock.Inactive;
                        if (i != matcher.Current || !matcher.ResetPending) continue;
                        // B04CD7 -> ACDFE0 visits the selected subtree in
                        // reverse record order, preserving elapsed times.
                        void Reset(Leaf leaf)
                        {
                            order.Add(new(BlenderAction.Seek, leaf.Index));
                            RecordSeek(leaf.Clip, 0);
                            leaf.Clock.Seek(0);
                        }
                        if (child is Leaf direct) Reset(direct);
                        else if (child is Branch group)
                        {
                            var selected = group.Slots.Select(slot => group.Children[slot]).ToHashSet();
                            for (int j = next.Count - 1; j >= 0; j--)
                                if (selected.Contains(next[j])) Reset((Leaf)next[j]);
                        }
                        matcher.ResetConsumed();
                    }
            }
            if (b.Effect != null) SynchronizeEffect(b, next, order);
            else if (b.Wrapper != null) b.Sync = b.Children[0].Sync; // B03FA4 copies 0x50 bytes
            else if (b.Cyclic != null) b.Cyclic.Synchronize(b, order, next, RecordSeek);
            else if (b.Selector != null)
            {
                var selected = b.Children[b.Slots[0]];
                b.ClockAlias = selected.ClockAlias ?? selected;
            }
            else if (b.Synchronized)
            {
                // AE902F publishes the binding hint at sync +4F. B02085
                // ignores additive durations unless an explicit master wins.
                // B02094 excludes the final descriptor even when B0242C
                // cannot subtract because it is the only normal child.
                // They still participate in marker intersection and seeks.
                var weights = b.Slots.Select(i => b.Master >= 0 ? (i == b.Master ? 1f : 0f) :
                    b.Children[i].Additive || b.SubtractLast && i == b.Children.Length - 1 ? 0f : b.Weights[i]).ToArray();
                b.Sync = GraphClock.Blend(b.Slots.Select(i => b.Children[i].Sync).ToArray(), weights,
                    b.Fresh || b.RestartSync ? null : b.Sync.Advanced(b.Step), b.Inputs.Threshold);
                b.RestartSync = false;
                // B021B7/B021BD skip the initial seek if either clock is
                // inactive, even when AE82BD will clamp a zero rate on update.
                if (!b.KeepActive && b.Sync.Frequency != 0)
                    foreach (int i in b.Slots)
                    {
                        var child = b.Children[i];
                        // B021B0 reads the descriptor's previous membership.
                        // A newly selected blender starts empty even if its
                        // non-master child stayed live on the previous path.
                        if ((b.Fresh || !b.PreviousSlots.Contains(i)) &&
                            i != b.Master && child.Sync.Frequency != 0)
                        {
                            float seconds = b.Sync.MapTo(child.Sync);
                            Seek(child, seconds, order, next, RecordSeek);
                        }
                    }
            }
            else b.Sync = b.Master < 0 ? GraphClock.Inactive : b.Children[b.Master].Sync;
            if (b.Synchronized) b.PreviousSlots = b.Slots;
        }
        if (node.Fresh && node.Wrapper != null)
        {
            var group = node.Modifiers ?? createModifiers!(node.Wrapper, rig);
            if (SharesModifiers(group))
                throw new NotSupportedException($"Expected disjoint modifiers on blender arm {node.Wrapper.m_name}.");
            exclusive.UnionWith(group.ExclusiveNodes);
            node.Modifiers = group;
            group.Run(ModifierPass.Activate);
        }
    }

    // Pose clocks describe contributions, not generation jobs. Two incoming
    // clip descriptors can report different weights for the same sample.
    private sealed class PoseTrace(Leaf? direct, float[] weights, List<ClockSample> clocks)
        : GraphVisitor<Node, float, Node>
    {
        public readonly Dictionary<Node, ClockSample[]> Nested = [];

        private void Record(Node node, float weight)
        {
            if (node is Leaf leaf)
            {
                weights[leaf.Index] += weight;
                if (leaf != direct) clocks.Add(new(leaf.Name, leaf.Clock.Local, weight, leaf.Speed));
            }
            else if (node is MachineArm && Nested.TryGetValue(node, out var samples))
                foreach (var sample in samples) clocks.Add(sample with { Weight = weight * sample.Weight });
        }

        protected override IEnumerable<ChildEdge> Enter(Node node, ref float weight)
        {
            if (node is Branch branch) return branch.Edges;
            Record(node, weight);
            return [];
        }

        protected override Node Resolve(Node node, float weight, ChildEdge edge, out float incoming)
        {
            var branch = (Branch)node;
            incoming = weight * branch.Weights[edge.Slot];
            return branch.Children[edge.Slot];
        }

        protected override void Repeat(float weight, Node? result) => Record(result!, weight);
        protected override Node Finish(Node node, float weight) => node;
    }

    private (GeneratorPose Pose, BoneTransform Delta) Generate(float[] weights, List<ClockSample> clocks,
        bool generateModifiers = false, ReadOnlySpan<BoneTransform> characterPose = default)
    {
        // ACF637 advances one active-record cursor. ACF90B fetches each
        // generator input from the output table, even on a repeated edge.
        Dictionary<Node, (GeneratorPose Pose, BoneTransform Delta)> outputs = new(active.Count);
        var trace = new PoseTrace(directDestination, weights, clocks);
        foreach (var node in active)
        {
            if (generateModifiers && node is MachineArm arm)
            {
                if (!arm.Borrowed) arm.Controls = arm.Live!.Player.GenerateModifiers(characterPose);
                else if (!root.Switch) arm.Controls = arm.Live!.Player.GeneratedTracks;
            }
            var (pose, delta) = ChildPose(node, outputs, trace, generateModifiers);
            if (generateModifiers && node.Mirror != null) node.Controls = node.Mirror.Controls;
            if (generateModifiers && node.Modifiers is { HasGeneration: true } modifiers)
            {
                // ACF9EF runs this wrapper before its parent consumes the pose.
                if (pose.Valid != null) GeneratorPose.FillMissing(rig, pose.Local, pose.Valid);
                if (node.Mirror == null) node.Controls = modifiers.Generate(pose.Local, pose.World, node.Controls);
                if (modifiers.ChangesPose)
                {
                    modifiers.Modify(pose.Local);
                    pose = pose with { Valid = null };
                }
                if (modifiers.GeneratedWorld is { } world) pose = pose with { World = world };
            }
            outputs.Add(node, (pose, delta));
        }
        trace.Visit(root, 1);
        return outputs[root];
    }

    // The local pose and track 1 are independent of the character frame.
    // Rebuild only track 0, with the single-slot bypass in GeneratorBlend.Generate.
    internal (BoneTransform World, BoneTransform Extracted) WrapperRoot(BoneTransform character)
    {
        BoneTransform TerminalWorld(Branch b) => b.Participant == null ? character :
            b.Participant.AbsoluteWorld ? b.PrivatePose!.World : GeneratorBlend.Compose(character, b.PrivatePose!.Extracted);
        if (root.Terminal) return (TerminalWorld(root), Current.Pose.Extracted!.Value);
        GeneratorBlend.Sum sum = default;
        var extracted = Current.Pose.Extracted!.Value;
        foreach (int i in root.Slots)
        {
            if (root.Children[i] is Branch { Terminal: true } terminal)
            {
                var absolute = TerminalWorld(terminal);
                if (root.Slots.Length == 1) return (root.Selector == null && root.Inputs.WorldWeights[i] == 0
                    ? character : absolute, extracted);
                if (root.Weights[i] > 1.1920929e-7f) sum.Add(absolute, root.Weights[i] * root.Inputs.WorldWeights[i]);
                continue;
            }
            if (root.Children[i] is not Leaf leaf || leaf.Clip.Additive)
                throw new NotSupportedException("Expected normal clip arms for a wrapper blender.");
            float w = root.Inputs.WorldWeights[i];
            var world = GeneratorBlend.Compose(character, leaf.Clock.Extracted);
            if (root.Slots.Length == 1) return (w == 0 ? character : world, extracted);
            if (root.Weights[i] > 1.1920929e-7f) sum.Add(world, root.Weights[i] * w);
        }
        return (sum.Finish(character, 0), extracted);
    }

    private (GeneratorPose Pose, BoneTransform Delta) ChildPose(Node node,
        Dictionary<Node, (GeneratorPose Pose, BoneTransform Delta)> outputs, PoseTrace trace, bool generateModifiers)
    {
        if (node is Leaf c)
        {
            if (generateModifiers) node.Controls = default;
            var local = new BoneTransform[rig.Count];
            c.Clock.Sample(local, 1);
            return (c.Clip.Output(GeneratorBlend.Compose(BoneTransform.Identity, c.Clock.Extracted),
                c.Clock.Extracted, local), c.Delta);
        }
        if (node is MachineArm machine)
        {
            var player = machine.Live!.Player;
            if (player.SharedGroup is { } group)
            {
                if (generateModifiers) machine.Controls = group.Controls;
                return outputs[group];
            }
            // A dormant descriptor can refer to a sibling's active clip.
            // Check for simultaneous ownership only after reconciliation.
            var other = active.OfType<Leaf>().Select(l => l.Clip);
            if (player.Rig != rig || player.ActiveLeaves.Intersect(other).Any())
                throw new NotSupportedException($"Expected disjoint blender arms on the same rig: {root.Name}.");
            var frame = player.Snapshot();
            if (!machine.Borrowed) trace.Nested.Add(machine, frame.Clocks);
            return (new(frame.WorldFromIdentity!.Value, frame.Extracted!.Value, frame.Local, Valid: frame.Valid), player.LastDelta);
        }
        var b = (Branch)node;
        if (b.Effect is { } effect)
        {
            var first = outputs[b.Children[b.Slots[0]]];
            if (effect.Retired || effect.Stage == GeneratorEffectStage.Playing) return first;
            var second = outputs[b.Children[b.Slots[1]]];
            float t = effect.SecondWeight();
            return (GeneratorBlend.BlendOutputs(first.Pose, second.Pose, t), MotionClip.Blend(first.Delta, second.Delta, t));
        }
        if (b.Participant is { } participant)
        {
            // Finish builds diagnostic frames before the event pump can
            // retire this node. Only surviving descriptors run BB11F0.
            if (!generateModifiers && b.PrivatePose == null)
                return (participant.Preview(), BoneTransform.Identity);
            b.PrivatePose ??= participant.Generate(BoneTransform.Identity,
                participant.Local == null ? b.Service!.PendingOutput?.Invoke(participant.Node) : null,
                b.Service!.PredictionOffset);
            var pose = b.PrivatePose;
            if (pose.Local.Length != rig.Count || pose.Valid != null && pose.Valid.Length != rig.Count)
                throw new InvalidDataException($"Invalid synchronized output width for {b.Name}.");
            return (pose with { Local = pose.Local.ToArray(), Valid = pose.Valid?.ToArray() }, BoneTransform.Identity);
        }
        // B05310 copies every local and sets all validity bits, including
        // the dense bit. Modifiers must never edit the rig's reference array.
        if (b.Terminal)
        {
            // BAF5B2 clears the validity words. The reference values are
            // inspection defaults, never contributions to a parent blend.
            bool[]? valid = b.Saved is BGSGamebryoSequenceGenerator ? new bool[rig.Count] : null;
            return (new(BoneTransform.Identity, BoneTransform.Identity, reference.ToArray(), Valid: valid), BoneTransform.Identity);
        }
        if (b.Switch)
        {
            var basis = outputs[b.Children[0]];
            var layers = new (GeneratorPose, float[]?)[b.Children.Length-1];
            for (int i = 1; i < b.Children.Length; i++)
                layers[i-1] = (outputs[b.Children[i]].Pose, b.Masks[i]);
            if (generateModifiers) b.Controls = b.Children[0].Controls;
            return (BoneSwitch.Generate(basis.Pose, layers), basis.Delta);
        }
        // 59551 forwards the selected output without another blend/normalization.
        if (b.Cyclic is { Crossing: true } cyclic)
        {
            var to = outputs[b.Children[0]];
            var from = outputs[b.Children[1]];
            return (GeneratorBlend.Transition(from.Pose, to.Pose, cyclic.Effect, cyclic.Age, cyclic.Remaining),
                MotionClip.Blend(from.Delta, to.Delta, b.Weights[0]));
        }
        if (b.Selector != null || b.Cyclic != null || b.Offset != null || b.Wrapper != null)
        {
            var selected = b.Children[b.Slots[0]];
            var output = outputs[selected];
            if (generateModifiers) b.Controls = selected.Controls;
            // B03DA4 -> AECA70 copies into the wrapper's output before
            // AEEF80 writes it. Never edit a sibling's input or a machine's
            // published pose, even for an otherwise single-use wrapper.
            if (generateModifiers && b.Modifiers?.HasGeneration == true)
                return (output.Pose with { Local = output.Pose.Local.ToArray(), Valid = output.Pose.Valid?.ToArray() },
                    output.Delta);
            return b.Offset == null ? output : (b.Offset.Generate(output.Pose), output.Delta);
        }
        var inputs = new BlendChild[b.Slots.Length];
        var deltas = new BoneTransform[inputs.Length];
        bool controls = false;
        for (int j = 0; j < inputs.Length; j++)
        {
            int i = b.Slots[j];
            var child = b.Children[i];
            var output = outputs[child];
            var mask = b.Masks.Length == 0 ? null : b.Masks[i];
            inputs[j] = new(output.Pose, b.Weights[i], b.Inputs.WorldWeights[i], mask);
            deltas[j] = output.Delta;
            controls |= child.Controls != default;
        }
        if (generateModifiers && b.Mirror == null)
        {
            b.Controls = controls ? ModifierTracks.Blend(b.Slots.Select(i =>
                (b.Children[i].Controls, b.Weights[i])).ToArray(), b.Inputs.Threshold,
                inputs.Select(c => c.Pose.Additive).ToArray(), b.Subtracting) : default;
        }
        return (GeneratorBlend.Generate(inputs, reference, b.Inputs.Threshold, b.Subtracting),
            GeneratorBlend.Trajectory(inputs, deltas, b.Inputs.Threshold, b.Subtracting));
    }

    internal void RefreshSync()
    {
        // A graph rebuild on event dispatch recomputes sync without an update.
        foreach (var node in active) node.Step = 0;
        new ActiveVisit(this, [], [], null).Visit(root, default);
    }

    // B1B81D forces enumeration with current bindings, including changed
    // slots. A fresh synchronized parent seeks every contributing child.
    internal void Reset(SharedLeaves shared, Action<MotionClip, bool>? activation)
    {
        foreach (var node in active)
        {
            shared.Reset(node, activation);
            if (node is Branch { Mirror: null } branch) DeactivateResources(branch);
            node.Active = false;
        }
        var old = active;
        active = [];
        exclusive.Clear();
        Finish(0, [], [], advance: false);
        foreach (var node in old)
            if (!node.Active) node.Modifiers = null;
    }

    // B00296 chooses once from the destination generator's published
    // cyclic bit. ACE230 visits its active descendants, not every saved arm.
    internal void Reenter(Fade fade)
    {
        var mode = fade.Reentry == Reentry.Default ? Sync.Loop ? Reentry.Continue : Reentry.Blend : fade.Reentry;
        if (mode == Reentry.Continue) return;
        foreach (var node in active)
        {
            // B02500 sets +9C. B02103 consumes it on the next sync pass;
            // the first mapped update still uses the old publication.
            if (node is Branch branch) branch.RestartSync = true;
            if (node is Leaf { Fraction: null, Alias: null } c) c.Clock.Reenter(mode, fade.CurrentSeconds, c.Start, c.Rate);
        }
    }

    internal void SeekFromEffect(float seconds, Action<MotionClip, float>? seeked)
    {
        // The parent records these seeks through its callback. Keep only
        // the subtree's own activation seeks for NotifyInitial to replay.
        List<BlenderOperation> order = [];
        Seek(root, seconds, order, active);
        foreach (var seek in order) seeked?.Invoke(ClipAt(seek.Index), seek.Seconds);
        Current = Publish(0, [.. Current.Order], []);
    }

    internal void Deactivate(SharedLeaves? shared, Action<MotionClip, bool>? activation, MotionClip? retained)
    {
        // B2A21E walks the previous records, not the machine table.
        // An ordinary clip can precede a machine in the same blender.
        List<BlenderOperation> order = [];
        foreach (var node in active)
        {
            if (node is MachineArm arm) arm.Leave();
            else if (shared == null && node is Leaf leaf && Primary(leaf.Index) && leaf.Clip != retained)
                activation?.Invoke(leaf.Clip, false);
            Retire(node, order, shared);
        }
    }

    private void Retire(Node node, List<BlenderOperation> order, SharedLeaves? shared)
    {
        node.Copy(order);
        if (node is Branch { Mirror: null } branch) DeactivateResources(branch);
        if (node.Modifiers is { } group)
        {
            if (node.Mirror == null)
            {
                if (shared == null) group.Run(ModifierPass.Deactivate);
                else shared.Retire(group);
            }
            exclusive.ExceptWith(group.ExclusiveNodes);
            node.Modifiers = null;
        }
        node.Mirror = null;
        if (node is Leaf leaf && !node.Active) leaf.Alias = null;
    }

    private static void DeactivateResources(Branch branch)
    {
        branch.Offset?.Deactivate();
        branch.Sequence?.Deactivate();
        branch.Sequence = null;
        branch.Participant?.Deactivate();
        branch.Participant = null;
        branch.PrivatePose = null;
    }

    private BlenderFrame Evaluate(float dt)
    {
        MapSteps(dt, false);
        var (order, events) = Update(null, null, dt, false, null);
        return Finish(dt, order, events);
    }

    internal (List<BlenderOperation> Order, List<Crossing> Events) Update(List<Crossing>? graphEvents,
        List<ClipUpdate>? updates, float frameTime, bool suppressed, Action<Crossing>? cue, Action<int>? advanceMachine = null)
    {
        List<BlenderOperation> order = [];
        List<Crossing> events = [];
        int machineIndex = 0, forwarded = 0;
        // ACBFBC: even children of a retiring group update before the root.
        foreach (var node in active)
        {
            if (node == directDestination && switchOwner != null)
            {
                if (switchOwner.SwitchControl(directDestination.Clip) != directDestination.Clock)
                    throw new NotSupportedException($"Changing the default owner of shared switch clip {node.Name}.");
                directDestination.Delta = switchOwner.LastDelta;
            }
            if (node.Mirror != null || node == directDestination) continue;
            if (node is MachineArm arm)
            {
                // ACBF23 visits machines and ordinary controls in the
                // same list. Keep the FIFO and crossing trace interleaved.
                if (!arm.Borrowed && advanceMachine != null)
                {
                    while (forwarded < events.Count) graphEvents!.Add(events[forwarded++]);
                    advanceMachine(machineIndex++);
                }
                continue;
            }
            if (node is Leaf { Alias: { } primary } alias)
            {
                alias.Inherit(primary);
                continue;
            }
            // ACBF23 skips the entire callback after AD21E0 sets userData bit 0.
            // This does not skip the switch's independently updated children.
            if (node is Branch { Switch: true } bones)
            {
                if (!bones.SkipSwitchUpdate)
                {
                    order.Add(new(BlenderAction.Blend, bones.Index, bones.Step));
                    bones.SkipSwitchUpdate = true;
                }
                continue;
            }
            node.Copy(order);
            if (node is Branch b)
            {
                if (b.Effect is { } effect)
                {
                    var target = b.Children[2];
                    effect.Update(b.Step, target.Sync.Loop, seconds => Echo(effect, target, seconds, active));
                    continue;
                }
                if (b.Participant is { } participant)
                {
                    // BB1750 operates on the graph's actual FIFO. Keep
                    // the private crossing trace out of the ordinary sink.
                    participant.Update(b.Step, b.Service!.Character, b.Queue!, node.Suppressed, events);
                    b.PrivatePose = null;
                }
                else if (b.Sequence is { } sequence)
                {
                    int start = events.Count;
                    sequence.Update(b.Step, b.Inputs.Parameter, events);
                    MotionPlayer.Emit(events, start, node.Suppressed, cue);
                }
                else if (!b.Terminal && b.Wrapper == null)
                    order.Add(new(b.Selector != null ? BlenderAction.Select : BlenderAction.Blend, b.Index, b.Step));
                b.UpdateMatch(entering: false);
                b.ResolveWeights();
                b.Modifiers?.Run(ModifierPass.Update, node.Suppressed);
                continue;
            }
            var c = (Leaf)node;
            order.Add(new(BlenderAction.Update, c.Index, c.Step));
            updates?.Add(new(c.Name, c.Step));
            double before = c.Clock.Local;
            long cycles = c.Clock.Cycles;
            int first = events.Count;
            c.Rate = ClipClock.UpdateRate(c.Rate);
            c.Rates?.Write(c.Clip, c.Rate);
            if (c.Fraction is float fraction) c.Clock.SetFraction(fraction, events);
            else c.Clock.Advance(c.Step, c.Rate, events);
            // The next sibling may immediately read a word written here.
            MotionPlayer.Emit(events, first, c.CueSuppressed, cue);
            long wraps = c.Clock.Cycles - cycles;
            c.Delta = c.Clip.Travel(before, c.Clock.Local, wraps);
            c.Speed = frameTime == 0 ? 0 : (wraps * (double)c.Clip.PlayDuration + c.Clock.Local - before) / frameTime;
        }
        if (graphEvents != null)
            while (forwarded < events.Count) graphEvents.Add(events[forwarded++]);
        return (order, events);
    }

    internal BlenderFrame Finish(float frameTime, List<BlenderOperation> order, List<Crossing> events,
        SharedLeaves? shared = null, bool advance = true, Action<MotionClip, bool>? activation = null,
        Action<NestedMachine>? entering = null)
    {
        Reconcile(order, shared, activation, entering);
        return Current = Publish(frameTime, order, events, advance);
    }

    private void Reconcile(List<BlenderOperation> order, SharedLeaves? shared, Action<MotionClip, bool>? activation,
        Action<NestedMachine>? entering = null)
    {
        List<Node> next = [];
        ControlSeeks.Clear();
        // AF8C70 now returns the destination itself. Keep its membership
        // history, controls and modifiers; retire the rest in old list order.
        if (root.Effect is { Retired: true } effect && root.Children[2] is Branch target)
        {
            root = target;
            SavedRoot = effect.Destination;
            IndexTree();
        }
        new ActiveVisit(this, next, order, shared).Visit(root, default);
        // AF10B0 enters each new record once in descent order, before
        // B2A21E retires old records. A repeated edge is not a second entry.
        NotifyEntries(next, entering, shared != null || activation == null ? null : clip => activation(clip, true),
            freshOnly: true);
        foreach (var node in active) node.Active = false;
        foreach (var node in next) node.Active = true;
        foreach (var node in active)
            if (!node.Active)
            {
                if (node is MachineArm machine) machine.Leave();
                else if (shared == null && node is Leaf leaf && Primary(leaf.Index)) activation?.Invoke(leaf.Clip, false);
                Retire(node, order, shared); // B2A21E, in the old record order
                order.Add(new(BlenderAction.Deactivate, node.Index));
            }
            else if (node is MachineArm { RetireSources: { } retire } arm)
            {
                arm.RetireSources = null;
                retire();
            }
        active = next;
        if (switchOwner != null && !directDestination!.Active)
            throw new NotSupportedException($"Changing the selected shared switch clip {directDestination.Name}.");
        if (arms.Length > 0)
        {
            RefreshMachines();
            foreach (var arm in liveArms)
            {
                if (!arm.Fresh) continue;
                foreach (var earlier in liveArms)
                {
                    if (earlier == arm) break;
                    if (root.Switch) arm.Live!.Player.ShareSwitchControl(earlier.Live!.Player);
                    else if (!arm.SynchronizedEdge) arm.Live!.Player.ShareDirectClip(earlier.Live!.Player);
                }
            }
            if (Machines.Length > 1)
            {
                HashSet<MotionClip> seen = [];
                foreach (var machine in Machines)
                    if (machine.Player.ActiveLeaves.Any(c => !seen.Add(c)))
                        throw new NotSupportedException($"Shared clips in simultaneous machine arms: {root.Name}.");
            }
        }
        shared?.Include(this);
    }

    // AF10B0 appends a record after its children, then visits every
    // incoming edge in descriptor order before the sync call at AF17C0.
    // A later parent may replace +78 after an earlier seek has used it.
    private static void IndexParents(Branch parent)
    {
        foreach (var edge in parent.Edges)
        {
            var child = parent.Children[edge.Slot];
            child.ZeroDelta &= edge.ZeroDelta; // AF1520–AF154A: all incoming paths must request it
            child.EdgeSuppressed = edge.Suppressed;
            child.EventParent = parent; // AF173D
            if (!edge.Synchronized && child.DeltaParent != null) continue;
            child.DeltaParent = parent; // AF175D / AF177E
            child.SynchronizedEdge = edge.Synchronized;
        }
    }

    private void RefreshMachines()
    {
        var owned = active.OfType<MachineArm>().Where(a => !a.Borrowed);
        if (owned.SequenceEqual(liveArms) && liveArms.Select(a => a.Live).SequenceEqual(Machines)) return;
        liveArms = owned.ToArray();
        Machines = Array.ConvertAll(liveArms, a => a.Live!);
    }

    internal void Join(SharedLeaves shared)
    {
        if (shared.RebuildAfterReset)
        {
            Finish(0, [], [], shared, advance: false);
            return;
        }
        if (!shared.Include(this)) return;
        RefreshSync();
        Current = Publish(0, [.. Current.Order], [], advance: false);
    }

    // A child event or modifier pass changes the private pose, not the
    // measured trajectory, elapsed clocks or blender membership.
    internal ModifierTracks Recompose(bool generateModifiers = false, bool controlsChanged = false,
        ReadOnlySpan<BoneTransform> characterPose = default)
    {
        if (!controlsChanged && Machines.Length == 0 && arms is not [{ Borrowed: true }] &&
            !(generateModifiers && active.Exists(n => n.Modifiers?.HasGeneration == true ||
                n is Branch { Participant: not null, PrivatePose: null })))
            return default;
        List<ClockSample> clocks = [];
        var (pose, _) = Generate(new float[leaves.Length], clocks, generateModifiers, characterPose);
        var frame = MotionPlayer.Frame(rig, time, pose.Local, trajectory, clocks.ToArray(), Current.Pose.Crossings, pose.Valid);
        Current = Current with { Pose = frame with { WorldFromIdentity = pose.World, Extracted = pose.Extracted } };
        return generateModifiers ? root.Controls : default;
    }

    private BlenderFrame Publish(float frameTime, List<BlenderOperation> order, List<Crossing> events,
        bool advance = true, bool restoreDelta = false)
    {
        float[] weights = new float[leaves.Length];
        List<ClockSample> samples = [];
        var (pose, delta) = Generate(weights, samples);
        if (HasCyclicTransition && Machines.Length == 0 && samples.Count != active.Count(n => n is Leaf))
            samples = active.OfType<Leaf>().Select(c =>
                new ClockSample(c.Name, c.Clock.Local, weights[c.Index], c.Speed)).ToList();
        if (advance)
        {
            trajectory = MotionClip.Matrix(delta) * trajectory;
            time += frameTime;
        }
        if (advance || restoreDelta) LastDelta = delta;
        var frame = MotionPlayer.Frame(rig, time, pose.Local, trajectory, samples.ToArray(), events, pose.Valid) with
            { WorldFromIdentity = pose.World, Extracted = pose.Extracted };
        int[] Changed(BlenderAction action) => order.Where(o => o.Action == action && o.Index >= 0)
            .Select(o => o.Index).ToArray();
        BlenderDelta[] Steps(BlenderAction action) => order.Where(o => o.Action == action)
            .Select(o => new BlenderDelta(o.Index, o.Seconds)).ToArray();
        var nodes = active.Select(n => new BlenderNodeState(n.Index, n.Name, n.Sync.Frequency, n.Sync.Local,
            n is Branch b ? b.Children.Select(child => child.Index).ToArray() : [],
            (n as Branch)?.Weights ?? [], n is Branch { Selector: null } blend ? blend.Inputs : null)
            { Selection = (n as Branch)?.Selection, Match = (n as Branch)?.State,
                Cyclic = n.Sync.Loop, Points = Array.AsReadOnly(n.Sync.Points),
                Additive = n.Additive, Subtracting = n is Branch { Subtracting: true } }).ToArray();
        return new(frame, active.OfType<Leaf>().Select(c => c.Index).ToArray(), weights,
            active.OfType<Leaf>().Select(c => c.Clock.Elapsed).ToArray(),
            Changed(BlenderAction.Activate), Changed(BlenderAction.Deactivate),
            Steps(BlenderAction.Update), Steps(BlenderAction.Seek), root.Sync.Frequency, root.Sync.Local,
            leaves.Select(c => c.Rate).ToArray(), order.ToArray(), leaves.Select(c => c.Start).ToArray(), nodes);
    }
}
