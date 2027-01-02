using HKFBX.Model;

namespace HKSK.Simulation;

public sealed partial class BlenderPlayer
{
    // A selector can bypass a machine to reach the very same clip or
    // hand selector as one of its states. AF14B1 preserves the control,
    // even if the machine itself enters or leaves the active list.
    private bool TransfersControls { get; init; }
    private bool leavingMachine;

    internal bool LeavingSelectedMachine()
    {
        if (!TransfersControls) return false;
        // A retiring machine updates the old records but does not rebuild
        // its own selector. Check this prediction at the real input copy.
        var choice = root.Bindings!.Select(root.Selector!, null);
        return leavingMachine = root.Children[choice.Current] is not MachineArm;
    }

    internal readonly record struct CarriedControl(ClipClock Clock, BoneTransform Delta, double Speed);

    // AF14B1 looks up the control in the old active list. The departing
    // machine need not be a direct child of the incoming edge's parent.
    // Repeated dormant descriptors do not imply simultaneous ownership.
    private void BindActiveClip(MachineArm incoming, List<Node> next)
    {
        var target = incoming.Live!.Player;
        if (target.DirectClip is not { } clip) return;
        foreach (var node in next)
        {
            if (node == incoming || node is not MachineArm { Borrowed: false, Live: { } first } owner ||
                first.Player.DirectClip != clip || first.Player.Borrowed) continue;
            target.FollowControl(first.Player);
            incoming.ClockAlias = owner;
            return;
        }
        if (!incoming.Fresh && !target.Borrowed) return;
        foreach (var node in liveArms)
        {
            if (node == incoming || node.Live is not { } source || source.Player.Destination != clip ||
                source.Player.Borrowed || next.Contains(node)) continue;
            if (source.Player.DirectClip != clip)
                throw new NotSupportedException($"Expected a direct machine handoff of {clip.Name}.");
            target.TakeControl(source.Player);
            if (incoming.Fresh) incoming.RetainControl();
            return;
        }
    }

    // A direct effect destination can also occur under its outgoing
    // tree. AF14B1 keeps one control even if the selector only enters
    // this path partway through the fade. The last synchronized edge
    // supplies +78, but the effect still writes the destination's +84.
    private Leaf? directDestination;
    private MotionPlayer? switchOwner;

    // The default path publishes the leaf first. The overlay's selector
    // reads that sample, without taking the step, movement visit or cues.
    internal void BorrowSwitchControl(MotionPlayer owner)
    {
        if (root.Selector == null || directDestination != null ||
            root.Children[root.Slots[0]] is not Leaf { Independent: true, Alias: null, Wrapper: null } leaf ||
            owner.SwitchControl(leaf.Clip) is not { } clock)
            return;
        directDestination = leaf;
        switchOwner = owner;
        leaf.Clock = clock;
        leaf.Delta = owner.LastDelta;
        RefreshSync();
        Current = Publish(0, [], [], advance: false, restoreDelta: true);
    }

    internal bool CanYieldControl(MotionClip clip) => !TransfersControls && !HasCyclicTransition &&
        leaves.FirstOrDefault(l => l.Clip == clip) is { LadderControl: true, Wrapper: null, Alias: null };

    internal ClipClock? YieldControl(MotionClip clip, ClipClock fresh)
    {
        var leaf = leaves.Single(l => l.Clip == clip);
        directDestination = leaf;
        if (leaf.Active) return leaf.Clock;
        leaf.Clock = fresh;
        return null;
    }

    internal float? DestinationStep => directDestination is { Active: true } leaf ? leaf.Step : null;

    internal void UpdateDestination(ClipClock clock, double before, long cycles, float dt)
    {
        if (directDestination is not { } leaf || leaf.Clock != clock)
            throw new NotSupportedException("Changing the shared effect destination during a fade.");
        long wraps = clock.Cycles - cycles;
        leaf.Delta = leaf.Clip.Travel(before, clock.Local, wraps);
        leaf.Speed = dt == 0 ? 0 : (wraps * (double)leaf.Clip.PlayDuration + clock.Local - before) / dt;
    }

    internal void SaveControls(Dictionary<MotionClip, CarriedControl> result)
    {
        foreach (var leaf in active.OfType<Leaf>())
        {
            if (!leaf.Independent || leaf.Alias != null || leaf.Wrapper != null || leaf.Fraction.HasValue)
                throw new NotSupportedException($"Expected independent selector controls on {leaf.Name}.");
            result.Add(leaf.Clip, new(leaf.Clock, leaf.Delta, leaf.Speed));
        }
    }

    internal void RestoreControls(Dictionary<MotionClip, CarriedControl> previous, bool publish)
    {
        foreach (var leaf in active.OfType<Leaf>())
            if (previous.TryGetValue(leaf.Clip, out var saved))
            {
                if (!leaf.Independent || leaf.Alias != null || leaf.Wrapper != null || leaf.Fraction.HasValue)
                    throw new NotSupportedException($"Expected independent selector controls on {leaf.Name}.");
                (leaf.Clock, leaf.Delta, leaf.Speed) = saved;
            }
        RefreshSync();
        if (!publish) return;
        Current = Publish(0, [], [], advance: false, restoreDelta: true);
    }

    internal bool FinishHandoff(float dt, List<BlenderOperation> order, List<Crossing> events,
        SharedLeaves? shared, Action<MotionClip, bool>? activation)
    {
        if (!TransfersControls) return false;
        // The input copy is current, but AF1408 has not enumerated the
        // next active list yet. Slots still describe the old publication.
        bool entering = root.Children[root.Selection!.Value.Current] is MachineArm;
        if (Machines.Length != 0 && leavingMachine == entering)
            throw new NotSupportedException($"Machine update changed selector ownership on {root.Name}.");
        if (entering == (Machines.Length != 0)) return false;
        if (shared != null)
            throw new NotSupportedException("Cannot transfer selector controls across simultaneous parent trees.");

        Dictionary<MotionClip, CarriedControl> previous = [];
        if (entering) SaveControls(previous);
        else
        {
            var old = Machines[0].Player;
            old.SaveSelectorControls(previous);
            // Reconcile clip lifetimes once, in old record order, below.
            old.ActivationChanged = null;
        }
        Reconcile(order, null, null);
        if (entering)
        {
            Machines[0].Player.RestoreSelectorControls(previous);
            RefreshSync();
        }
        else RestoreControls(previous, publish: false);
        Current = Publish(dt, order, events);
        var next = ActiveClips.ToArray();
        foreach (var clip in next)
            if (!previous.ContainsKey(clip)) activation?.Invoke(clip, true);
        foreach (var clip in previous.Keys)
            if (!next.Contains(clip)) activation?.Invoke(clip, false);
        return true;
    }
}
