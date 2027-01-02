using HKSK.Cache;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

[Flags]
internal enum ModifierFlags : ulong { None = 0, SkipUpdate = 1, SkipGenerate = 2 }

internal sealed class ModifierContext(Properties properties, bool cloneModifiers, SpeedProjectBlock? speeds,
    int? ragdollBones, RagdollInput? ragdoll, IEnumerable<int>? bodyMap)
{
    public RagdollContacts Contacts { get; } = new(bodyMap, ragdollBones);
    public bool Cloned => cloneModifiers;
    // An in-place graph leaves +80 on the saved machine after retirement.
    // A discarded clone leaves the original zero-initialized field alone.
    private readonly Dictionary<hkbStateMachine, int>? retiredStates =
        cloneModifiers ? null : new(ReferenceEqualityComparer.Instance);
    public void RetireState(hkbStateMachine machine, int id)
    {
        if (retiredStates != null) retiredStates[machine] = id;
    }
    public int SavedState(hkbStateMachine machine) => retiredStates?.GetValueOrDefault(machine) ?? 0;
    public List<MachineWrite> MachineWrites { get; } = [];
    public List<StateManager> StateManagers { get; } = [];
    public void EnterState(hkbStateMachine machine, int descriptor, int target)
    {
        foreach (var manager in StateManagers) manager.Enter(machine, descriptor, target);
    }
    public Properties Properties { get; } = properties;
    public List<ModifierSignal> Signals { get; } = [];
    public List<ModifierEdge> Edges { get; } = [];
    public SpeedProjectBlock? Speeds { get; } = speeds;
    public List<SpeedWrite> SpeedWrites { get; } = [];
    public List<DampingWrite> DampingWrites { get; } = [];
    public List<VectorDampingWrite> VectorDampingWrites { get; } = [];
    public List<TwistSample> Twists { get; } = [];
    public System.Numerics.Vector3 ModelUp { get; init; }
    public LimbScene? LimbScene { get; init; }
    public List<TurnSample> Turns { get; } = [];
    public List<LookSample> Looks { get; } = [];
    public List<LimbSample> Limbs { get; } = [];
    public Func<FootRay, FootRayHit?>? CastFootRay { get; init; }
    public FootAxes? FootAxes { get; init; }
    public FootProbeScratch? FootScratch { get; init; }
    public Func<hkbFootIkControlsModifier, System.Numerics.Vector4>? FootCloneScratch { get; init; }
    public List<FootSample> Feet { get; } = [];
    public LegFeedback[]? FootDriver { get; set; }
    public List<FootControlSample> FootWriters { get; } = [];
    public int? RagdollBones { get; } = ragdollBones;
    public RagdollInput? Ragdoll { get; } = ragdoll;
    public List<GetUpSample> GetUps { get; } = [];
    public List<RagdollControls> Drives { get; } = [];
    public List<InterpolationWrite> InterpolationWrites { get; } = [];
    public List<TimeStepWrite> TimeStepWrites { get; } = [];
    public Func<hkbEventsFromRangeModifier, RangeInputs>? RangeCloneScratch { get; init; }
    public List<RangeUpdate> RangeUpdates { get; } = [];
    private readonly Dictionary<BSIsActiveModifier, int> latchParents = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<BSIsActiveModifier> updatedLatches = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<BSIsActiveModifier> modifiedInPlace = new(ReferenceEqualityComparer.Instance);

    // AEEFE3 tests the original node even when ACE3B0 returned a clone.
    // AE6FF0 sets bit 1 only on the object passed to modify().
    public bool GenerateLatch(BSIsActiveModifier node) =>
        !SavedSkipGenerate(node) && (cloneModifiers || modifiedInPlace.Add(node));

    private readonly Dictionary<hkbEvaluateExpressionModifier, (Variables Words, int Start, int End)> writers =
        new(ReferenceEqualityComparer.Instance);

    public void BeginUpdate()
    {
        updatedLatches.Clear();
        writers.Clear();
    }

    // AF151C keeps the first update position across machine boundaries.
    // AF1732 takes the last parent's mask. For pure assignments this bit
    // affects only the trace, never the writes or random draws.
    public void Assign(hkbEvaluateExpressionModifier node, Variables words, List<ExpressionUpdate> trace,
        ModifierAction action, float dt, bool suppressed)
    {
        if (writers.TryGetValue(node, out var previous))
        {
            if (previous.Words != words)
                throw new NotSupportedException($"Shared writer in distinct variable scopes: {node.m_name}.");
            for (int i = previous.Start; i < previous.End; i++)
                trace[i] = trace[i] with { Suppressed = suppressed };
            return;
        }
        int start = trace.Count;
        action(ModifierPass.Update, dt, suppressed, true);
        writers.Add(node, (words, start, trace.Count));
    }

    // AF14A9 reuses a record by node identity, not by output variable.
    // A replacement wrapper can acquire it before its old parent retires.
    public bool PublishLatch(BSIsActiveModifier node, ModifierPass pass)
    {
        int parents = latchParents.GetValueOrDefault(node);
        switch (pass)
        {
            case ModifierPass.Activate:
                latchParents[node] = parents + 1;
                return parents == 0;
            case ModifierPass.Update:
                return updatedLatches.Add(node);
            case ModifierPass.Deactivate when parents > 1:
                latchParents[node] = parents - 1;
                return false;
            case ModifierPass.Deactivate when parents == 1:
                latchParents.Remove(node);
                updatedLatches.Remove(node);
                return true;
            default:
                throw new InvalidOperationException($"Unexpected latch pass {pass} on {node.m_name}.");
        }
    }

    private readonly Dictionary<hkbModifier, float> samples = new(ReferenceEqualityComparer.Instance);

    public float InitialOutput(hkbModifier node, float stored) =>
        cloneModifiers ? stored : samples.GetValueOrDefault(node, stored);

    public void SaveOutput(hkbModifier node, float value)
    {
        if (!cloneModifiers) samples[node] = value;
    }

    private readonly Dictionary<BSEventOnFalseToTrueModifier, bool[]> history = new(ReferenceEqualityComparer.Instance);

    // BB7E8D clears all three latches when a new clone is constructed.
    // Neither virtual activation nor deactivation clears an existing node.
    public bool[] EdgeHistory(BSEventOnFalseToTrueModifier node)
    {
        if (cloneModifiers) return new bool[3];
        if (!history.TryGetValue(node, out var saved)) history[node] = saved = new bool[3];
        return saved;
    }

    private readonly HashSet<hkbModifier> skipped = new(ReferenceEqualityComparer.Instance);

    // 58340 creates the clone maps. The base copy clears userData, then
    // B13445, B09A9E, B070EA and B194A8 set bit 0 before even the first update.
    // B15F34, B16A47, B16F71 also set bit 0 for the three control writers.
    public static bool DefaultUpdateOnly(hkbModifier node) =>
        node is hkbModifierList or hkbEventDrivenModifier or hkbDampingModifier or hkbTwistModifier
            or BSEventEveryNEventsModifier
            or hkbKeyframeBonesModifier or hkbRigidBodyRagdollControlsModifier or hkbPoweredRagdollControlsModifier;

    public bool SkipUpdate(hkbModifier node) => cloneModifiers
        ? DefaultUpdateOnly(node)
        : ((ModifierFlags)node.m_userData & ModifierFlags.SkipUpdate) != 0 || skipped.Contains(node);

    public static bool SavedSkipGenerate(hkbModifier node) =>
        ((ModifierFlags)node.m_userData & ModifierFlags.SkipGenerate) != 0;

    public bool SkipGenerate(hkbModifier node) => !cloneModifiers && SavedSkipGenerate(node);

    public void DefaultUpdate(hkbModifier node) => skipped.Add(node);
}

internal delegate void ModifierAction(ModifierPass pass, float delta, bool suppressed, bool publish);

/// <summary>Ordered actions below one gate. Child gates occupy their
/// list slot in every pass, including generation on the shared wrapper output.</summary>
internal sealed class ModifierScope(hkbEventDrivenModifier? gate = null, bool generatedList = false)
{
    public List<Action<ModifierPass, float, bool>> Leaves { get; } = [];
    public List<Action<int, List<ModifierEvent>>> OnEvent { get; } = [];
    public List<Action> Generators { get; } = [];
    private readonly List<ModifierScope> children = [];
    private bool active = true, requested = true;
    public ModifierLifetime? Control { get; set; }
    public bool Changed => active != requested || active && children.Any(c => c.Changed);
    public void Reset() => requested = gate?.m_activeByDefault ?? true;

    public void Include(ModifierScope child)
    {
        children.Add(child);
        Leaves.Add(child.Run);
        OnEvent.Add(child.Receive);
        if (child.Generators.Count != 0) Generators.Add(child.Generate);
    }

    public void Run(ModifierPass pass, float dt, bool suppressed)
    {
        if (pass == ModifierPass.Activate)
        {
            Reset();
            Control?.Run(pass, dt, suppressed);
            requested &= Control?.Enabled ?? true;
            active = requested;
        }
        if (active) foreach (var action in Leaves) action(pass, dt, suppressed);
        if (pass != ModifierPass.Activate && Control != null)
        {
            Control.Run(pass, dt, suppressed);
            requested &= Control.Enabled;
        }
    }

    public void Generate()
    {
        if (generatedList)
        {
            // AEF019 reads enable during generation even when AD21E0
            // suppressed update. Falling edges gate the call immediately.
            // A rising edge only exposes children at the next rebuild:
            // AEEFC3 cannot resolve a clone absent from the active list.
            Control!.Run(ModifierPass.Generate, 0, false);
            requested = Control.Enabled;
            if (!requested) return;
        }
        if (active) foreach (var action in Generators) action();
    }

    public void Receive(int id, List<ModifierEvent> trace)
    {
        if (active) foreach (var action in OnEvent) action(id, trace);
        Control?.Receive();
        if (gate == null || Control is { Enabled: false }) return;
        if (id == (active ? gate.m_deactivateEventId : gate.m_activateEventId)) requested = !active;
        trace.Add(new(gate.m_name, id, active, requested));
    }

    public void Rebuild(bool entering)
    {
        // AF10B0 adds new children before removing old active records.
        if (active == requested)
        {
            if (active) foreach (var child in children) child.Rebuild(entering);
        }
        else if (entering == requested)
        {
            foreach (var action in Leaves)
                action(entering ? ModifierPass.Activate : ModifierPass.Deactivate, 0, false);
            active = requested;
        }
    }
}

/// <summary>One active record. The graph word, copied enable member (+48)
/// and activation bit (+88) can all change at different times.</summary>
internal sealed class ModifierLifetime(hkbModifier node, Func<bool>? read,
    List<ModifierEnable> trace, ModifierContext? context, ModifierAction? action)
{
    private bool live;
    public bool Enabled { get; private set; } = node.m_enable;

    private void Lifetime(bool entering, bool publish)
    {
        live = entering;
        if (read != null) trace.Add(new(node.m_name,
            entering ? EnableOperation.Activate : EnableOperation.Deactivate, Enabled));
        action?.Invoke(entering ? ModifierPass.Activate : ModifierPass.Deactivate, 0, false, publish);
    }

    // 59310 uses the last copied member, without either binding pass.
    public void Receive()
    {
        if (live != Enabled) Lifetime(Enabled, false);
    }

    public void Run(ModifierPass pass, float delta, bool suppressed)
    {
        if (pass == ModifierPass.Deactivate && !live) return;
        if (pass == ModifierPass.Update && context?.SkipUpdate(node) == true) return;
        bool previous = Enabled;
        if (read != null)
        {
            Enabled = read();
            trace.Add(new(node.m_name, EnableOperation.Copy, Enabled));
        }
        // AF131E activates even disabled nodes; AF133C gates only the output.
        if (pass == ModifierPass.Activate) Lifetime(true, Enabled);
        else if (pass == ModifierPass.Deactivate) Lifetime(false, true);
        else if (Enabled)
        {
            if (!live) Lifetime(true, false);
            // AD21E0 sets bit 0; ACBF23 skips future updates and input copies.
            if (pass == ModifierPass.Update && ModifierContext.DefaultUpdateOnly(node))
                context!.DefaultUpdate(node);
            action?.Invoke(pass, delta, suppressed, true);
        }
        else if (live) Lifetime(false, previous); // AEF315 publishes only on a falling edge.
    }
}
