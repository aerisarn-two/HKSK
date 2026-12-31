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
        bool entering = root.Children[root.Slots[0]] is MachineArm;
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
