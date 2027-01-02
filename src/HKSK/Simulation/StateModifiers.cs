using System.Numerics;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct TimerUpdate(string Modifier, float Delta, float Elapsed, bool Reset,
    int? Alarm, bool Suppressed);
public readonly record struct RangeInputs(float InputValue, float LowerBound);
public readonly record struct RangeUpdate(string Modifier, RangeInputs Inputs, int Previous, int Active,
    int? Raised, bool Suppressed);
public enum ModifierPass { Activate, Update, Deactivate, Generate }
public readonly record struct ModifierWrite(string Modifier, ModifierPass Pass, string Variable, bool Value);
public readonly record struct ModifierEvent(string Modifier, int EventId, bool WasActive, bool Active);
public readonly record struct ModifierSignal(string Modifier, int? Input, int? Raised, int? Seen, int? Threshold);
public readonly record struct ModifierEdge(string Modifier, int Slot, bool Enabled, bool Value,
    bool Previous, bool Active, int? Raised, bool Suppressed);
public readonly record struct SpeedQuery(int State, float Direction, float GoalSpeed);
public readonly record struct SpeedWrite(string Modifier, ModifierPass Pass, string Variable,
    float Value, SpeedQuery? Query);
public readonly record struct DampingWrite(string Modifier, ModifierPass Pass, string Variable,
    float Value, float? RawValue, float ErrorSum, float PreviousError);
public readonly record struct VectorDampingWrite(string Modifier, ModifierPass Pass, string Variable,
    Vector4 Value, Vector4? RawVector, Vector4 ErrorSum, Vector4 PreviousError);
public readonly record struct InterpolationInput(float Source, float Target, float Gain, float Delta);
public readonly record struct TimeStepWrite(string Modifier, ModifierPass Pass, string Variable, float Value);
public readonly record struct InterpolationWrite(string Modifier, ModifierPass Pass, string Variable,
    float Value, InterpolationInput? Input);
public enum EnableOperation { Copy, Activate, Deactivate }
public readonly record struct ModifierEnable(string Modifier, EnableOperation Operation, bool Enabled);
public readonly record struct ExpressionUpdate(string Modifier, int Statement, int ResultBits,
    string? Variable, int? Word, int? Raised, bool Suppressed);

/// <summary>One activation of a state-local modifier generator. The saved nodes are immutable.</summary>
internal sealed class StateModifiers
{
    private readonly ModifierScope root;
    private readonly StateModifiers? inner;
    private float updateStep;
    internal hkbModifierGenerator Saved { get; }
    public int Depth { get; }
    private readonly List<(Twist Operation, float Angle)> twists = [];
    private RagdollControls? controls, inherited;
    private FootControlTrack? footTrack;
    private BoneTransform[]? childPose;
    private BoneTransform[]? solvedPose;
    private BoneTransform childWorld;
    public bool NeedsWorld { get; private set; }
    public bool HasGeneration => root.Generators.Count != 0 || inner?.HasGeneration == true;
    public BoneTransform? GeneratedWorld { get; private set; }
    // B2982F, BBF4E6 and B0D2EA complete track 2 only for active writers.
    // Get-up, invalid look-at and empty twist chains preserve its mask.
    public bool ChangesPose => solvedPose != null || twists.Count != 0 || inner?.ChangesPose == true;
    public readonly HashSet<hkbModifier> ExclusiveNodes = new(ReferenceEqualityComparer.Instance);

    // AF14A9/AF151C retain one active record when another wrapper reaches
    // an already live list. Only update-only assignments can use this path.
    private sealed class AssignmentList(Variables words)
    {
        public readonly HashSet<hkbModifier> Updated = new(ReferenceEqualityComparer.Instance);
        public readonly Variables Words = words;
        public int Owners;
    }
    private readonly AssignmentList? assignments;
    private StateModifiers(hkbModifierGenerator wrapper, StateModifiers source)
    {
        Saved = wrapper;
        Depth = 1;
        root = source.root;
        assignments = source.assignments;
        ExclusiveNodes = source.ExclusiveNodes;
    }

    public StateModifiers? ShareAssignments(hkbModifierGenerator wrapper, Variables words) =>
        assignments != null && ReferenceEquals(assignments.Words, words) && inner == null &&
        wrapper.m_generator is not hkbModifierGenerator && wrapper.m_variableBindingSet?.m_bindings.Count is not > 0 &&
        ReferenceEquals(wrapper.m_modifier, Saved.m_modifier) ? new(wrapper, this) : null;

    public bool HasSharedList => assignments is { Owners: > 1 };
    internal bool CanTransferArm { get; }
    public bool SharesList(StateModifiers? other) => assignments != null && assignments == other?.assignments;

    public StateModifiers(hkbModifierGenerator wrapper, Variables words, GraphEvents events,
        List<TimerUpdate> timers, List<ModifierWrite> writes, List<ExpressionUpdate> expressions,
        List<ModifierEnable> enables, ModifierContext? context = null, Skeleton? rig = null,
        StateModifiers? inner = null)
    {
        Saved = wrapper;
        this.inner = inner;
        Depth = 1 + (inner?.Depth ?? 0);
        if (wrapper.m_variableBindingSet?.m_bindings.Count > 0 || wrapper.m_modifier == null)
            throw new NotSupportedException($"Expected an unbound modifier generator: {wrapper.m_name}.");
        // B09AEA/B09AF0 require both the active bit and enable. With no
        // binding a disabled gate never enumerates its child or receives
        // events, even when activeByDefault is true.
        static bool Disabled(hkbEventDrivenModifier gate) =>
            !gate.m_enable && gate.m_variableBindingSet?.m_bindings.Count is not > 0;
        root = new(wrapper.m_modifier is hkbEventDrivenModifier top && !Disabled(top) ? top : null);
        // Adjacent gates may point to the same expression. An event statement
        // has activation history, unlike an assignment, so exclude it here.
        static bool Writer(hkbModifier? node) =>
            node is hkbEvaluateExpressionModifier { m_enable: true } writer &&
            writer.m_variableBindingSet?.m_bindings.Count is not > 0 &&
            writer.m_expressions?.m_expressionsData.All(s => Expression.Parse(s.m_expression)?.Effect.Target != null) == true;
        bool fixedWriters = context != null && (Writer(wrapper.m_modifier) ||
            wrapper.m_modifier is hkbModifierList { m_enable: true, m_variableBindingSet: null } fixedList &&
            fixedList.m_modifiers.All(Writer));
        bool latchList = wrapper.m_modifier is hkbModifierList { m_enable: true, m_variableBindingSet: null } latches &&
            latches.m_modifiers.All(m => m is BSIsActiveModifier { m_enable: true } &&
                m.m_variableBindingSet?.m_indexOfBindingToEnable is null or -1);
        CanTransferArm = inner == null && (fixedWriters || wrapper.m_modifier is BSIsActiveModifier);
        if (!fixedWriters && context != null && wrapper.m_modifier is hkbModifierList { m_enable: true, m_variableBindingSet: null } list &&
            list.m_modifiers.All(m => Writer(m) || m is hkbEventDrivenModifier gate && Writer(gate.m_modifier)))
            assignments = new(words);
        // Build the possible child operations once. ModifierScope applies
        // the live enable and gate inputs at activation and on each rebuild.
        void Include(hkbModifier parent, ModifierScope scope, ChildFlags flags = ChildFlags.All)
        {
            foreach (var edge in NodeChildren.Enumerate(parent, flags))
                Add((hkbModifier)edge.Node!, scope);
        }
        void Add(hkbModifier node, ModifierScope scope)
        {
            if (node is hkbEventDrivenModifier gate && Disabled(gate)) return;
            var leaves = scope.Leaves;
            var onEvent = scope.OnEvent;
            if (!ExclusiveNodes.Add(node) && !(assignments != null && node is hkbEvaluateExpressionModifier))
                throw new NotSupportedException($"Expected distinct modifiers: {node.m_name}.");
            var bindings = new Dictionary<string, int>();
            var gainProperties = new Dictionary<string, float>();
            bool? property = null;
            if (node.m_variableBindingSet is { } set)
            {
                if (set.m_indexOfBindingToEnable < -1 || set.m_indexOfBindingToEnable >= set.m_bindings.Count)
                    throw new NotSupportedException($"Invalid enable binding on {node.m_name}.");
                for (int i = 0; i < set.m_bindings.Count; i++)
                {
                    var b = set.m_bindings[i];
                    if ((set.m_indexOfBindingToEnable == i) != (b.m_memberPath == "enable") || b.m_bitIndex != -1)
                        throw new NotSupportedException($"Invalid binding {node.m_name}.{b.m_memberPath}.");
                    if (b.m_memberPath == "enable" && b.m_bindingType == (sbyte)BindingType.BINDING_TYPE_CHARACTER_PROPERTY)
                    {
                        if (context == null || words.PropertyNameOf(b.m_variableIndex) is not { } name ||
                            words.PropertyTypeOf(b.m_variableIndex) != VariableType.VARIABLE_TYPE_BOOL ||
                            !context.Properties.TryBool(name, out bool value))
                            throw new NotSupportedException($"Unresolved BOOL property on {node.m_name}.enable.");
                        property = value;
                        continue;
                    }
                    if (node is hkbFootIkControlsModifier &&
                        b.m_bindingType == (sbyte)BindingType.BINDING_TYPE_CHARACTER_PROPERTY &&
                        b.m_memberPath.StartsWith(FootControlRuntime.Prefix, StringComparison.Ordinal))
                    {
                        if (context == null || words.PropertyNameOf(b.m_variableIndex) is not { } gain ||
                            words.PropertyTypeOf(b.m_variableIndex) != VariableType.VARIABLE_TYPE_REAL ||
                            !context.Properties.TryReal(gain, out float real) || !gainProperties.TryAdd(b.m_memberPath, real))
                            throw new NotSupportedException($"Unresolved REAL property on {node.m_name}.{b.m_memberPath}.");
                        continue;
                    }
                    if (b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                        (uint)b.m_variableIndex >= words.Count ||
                        !bindings.TryAdd(b.m_memberPath, b.m_variableIndex))
                        throw new NotSupportedException($"Unsupported binding {node.m_name}.{b.m_memberPath}.");
                }
            }
            int Binding(string path, VariableType type)
            {
                if (!bindings.Remove(path, out int index)) return -1;
                if (words.TypeOf(index) != type)
                    throw new NotSupportedException($"Wrong variable type for {node.m_name}.{path}.");
                return index;
            }
            int enable = Binding("enable", node is BSEventEveryNEventsModifier
                ? VariableType.VARIABLE_TYPE_INT32 : VariableType.VARIABLE_TYPE_BOOL);
            bool bound = enable >= 0 || property.HasValue;
            bool container = enable >= 0 && ReferenceEquals(node, wrapper.m_modifier) &&
                node is hkbModifierList or hkbEventDrivenModifier;
            if (node is hkbEventDrivenModifier branch && !container)
            {
                if (property.HasValue || bindings.Count != 0 || branch.m_modifier == null ||
                    branch.m_activateEventId < -1 || branch.m_deactivateEventId < -1)
                    throw new NotSupportedException($"Unsupported inner gate: {node.m_name}.");
                var child = new ModifierScope(branch);
                if (bound)
                    child.Control = new(node, () => words.Bool(enable), enables, context, (pass, _, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) child.Reset();
                    });
                Include(branch, child);
                if (bound && child.Generators.Count != 0)
                    throw new NotSupportedException($"Unsupported dynamic generation container on {node.m_name}.");
                scope.Include(child);
                return;
            }
            if (node is hkbModifierList group)
            {
                if (enable >= 0 && !container && bindings.Count == 0 &&
                    context?.SkipUpdate(node) == true && !context.SkipGenerate(node) &&
                    group.m_modifiers.All(m => m is hkbTwistModifier))
                {
                    var child = new ModifierScope(generatedList: true)
                    {
                        Control = new(node, () => words.Bool(enable), enables, context, null)
                    };
                    Include(group, child);
                    scope.Include(child);
                    return;
                }
                if ((enable >= 0 && !container) || bindings.Count != 0)
                    throw new NotSupportedException($"Expected a fixed inner modifier list: {node.m_name}.");
                if (!bound)
                {
                    Include(group, scope, ChildFlags.Active);
                    return;
                }
            }
            if (node is BSModifyOnceModifier once && !bound && node.m_enable && bindings.Count == 0)
            {
                if (once.m_pOnActivateModifier == null && once.m_pOnDeactivateModifier == null)
                    throw new NotSupportedException($"Expected an entry or exit modifier on {node.m_name}.");
                // BBAEB0/BBAF10 call all three virtuals directly. The private
                // children do not join the graph's ordinary update traversal.
                void Once(hkbModifier? child, ModifierPass when)
                {
                    if (child == null) return;
                    if (!Writer(child))
                        throw new NotSupportedException($"Expected fixed assignments on {node.m_name}/{child.m_name}.");
                    var local = new ModifierScope();
                    Add(child, local);
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass != when) return;
                        local.Run(ModifierPass.Activate, 0, false);
                        local.Run(ModifierPass.Update, 0, false);
                        local.Run(ModifierPass.Deactivate, 0, false);
                    });
                }
                Once(once.m_pOnActivateModifier, ModifierPass.Activate);
                Once(once.m_pOnDeactivateModifier, ModifierPass.Deactivate);
                return;
            }
            // One lifecycle per leaf, including multi-output latches and expression arrays.
            ModifierAction? actions = null;
            void Timer(float alarm, hkbEventProperty signal, bool reset)
            {
                if (signal.m_id < -1)
                    throw new NotSupportedException($"Unsupported timer signal on {node.m_name}.");
                string? payload = GraphEvents.Payload(signal);
                int threshold = Binding("alarmTimeSeconds", VariableType.VARIABLE_TYPE_REAL);
                int repeat = node is BSTimerModifier ? Binding("resetAlarm", VariableType.VARIABLE_TYPE_BOOL) : -1;
                float elapsed = 0;
                actions += (pass, delta, suppressed, _) =>
                {
                    if (pass == ModifierPass.Activate) elapsed = 0;
                    if (pass != ModifierPass.Update) return;
                    float at = threshold == -1 ? alarm : words.Real(threshold);
                    if (!float.IsFinite(at)) throw new InvalidDataException($"Invalid alarm on {node.m_name}.");
                    bool repeating = repeat == -1 ? reset : words.Bool(repeat);
                    // B18FA0 / BBBD30: [old,new), one subtraction even for a large delta.
                    float before = elapsed;
                    elapsed += delta;
                    int? raised = null;
                    if (before <= at && at < elapsed)
                    {
                        if (signal.m_id != -1)
                        {
                            raised = signal.m_id;
                            if (!suppressed) events.Enqueue(signal.m_id, payload);
                        }
                        if (repeating) elapsed -= at;
                    }
                    timers.Add(new(node.m_name, delta, elapsed, repeating, raised, suppressed));
                };
            }
            switch (node)
            {
                case hkbEventsFromRangeModifier range when context != null:
                {
                    int input = Binding("inputValue", VariableType.VARIABLE_TYPE_REAL);
                    int lower = Binding("lowerBound", VariableType.VARIABLE_TYPE_REAL);
                    var entries = range.m_eventRanges?.m_eventData;
                    if (entries == null || entries.Count == 0) break;
                    // B09FC0 shares the range table, but leaves +50 and +54
                    // untouched. Only bound members get copied before update.
                    RangeInputs? initial = context.Cloned ? null : new(range.m_inputValue, range.m_lowerBound);
                    int active = -1;
                    actions = (pass, _, suppressed, _) =>
                    {
                        if (pass == ModifierPass.Activate) active = -1;
                        if (pass != ModifierPass.Update) return;
                        if (input < 0 || lower < 0)
                            initial ??= context.RangeCloneScratch?.Invoke(range) ??
                                throw new NotSupportedException($"Supply range clone scratch for {range.m_name}.");
                        float value = input < 0 ? initial!.Value.InputValue : words.Real(input);
                        float floor = lower < 0 ? initial!.Value.LowerBound : words.Real(lower);
                        int previous = active;
                        active = -1;
                        int? raised = null;
                        // B0A14B SETBE accepts an unordered lower comparison;
                        // B0A17F JB skips unordered upper comparisons. The
                        // first matching slot wins even if its event is -1.
                        if (!(floor > value))
                            for (int j = 0; j < entries.Count; j++)
                            {
                                var entry = entries[j];
                                if (!(entry.m_upperBound >= value)) continue;
                                active = j;
                                bool send = (EventRangeMode)entry.m_eventMode switch
                                {
                                    EventRangeMode.EVENT_MODE_SEND_ON_ENTER_RANGE => previous != j,
                                    EventRangeMode.EVENT_MODE_SEND_WHEN_IN_RANGE => true,
                                    _ => false
                                };
                                if (send && entry.m_event.m_id != -1)
                                {
                                    raised = entry.m_event.m_id;
                                    if (!suppressed) events.Notify(entry.m_event);
                                }
                                break;
                            }
                        context.RangeUpdates.Add(new(node.m_name, new(value, floor), previous, active, raised, suppressed));
                    };
                    break;
                }
                case BSIStateManagerModifier manager when !bound && node.m_enable && context?.Cloned == true:
                    actions = new StateManager(manager, words, context, Binding).Run;
                    break;
                case BSRagdollContactListenerModifier listener when !bound && node.m_enable && context?.Cloned == true:
                    actions = context.Contacts.Bind(listener, events);
                    break;
                case hkbFootIkControlsModifier writer when context != null && !context.SkipGenerate(node):
                {
                    var operation = new FootControlRuntime(writer, context.Cloned, Binding, gainProperties);
                    int error = Binding("errorOutTranslation", VariableType.VARIABLE_TYPE_VECTOR4);
                    // B0A580 copies the gains and initializes +A0 but never
                    // writes +90. B27910 only touches leg records. The output
                    // therefore reflects clone storage, not the driver's IK.
                    var translation = error < 0 || !context.Cloned ? writer.m_errorOutTranslation :
                        context.FootCloneScratch?.Invoke(writer) ?? throw new NotSupportedException(
                            $"Supply clone scratch for {writer.m_name}.errorOutTranslation.");
                    actions += (pass, _, suppressed, publish) =>
                    {
                        if (publish && error >= 0) words.SetVector(error, translation);
                        if (pass == ModifierPass.Deactivate) return;
                        operation.ReadDriver(context.FootDriver, pass == ModifierPass.Generate);
                        if (pass == ModifierPass.Update && !suppressed) operation.Raise(events);
                        if (pass != ModifierPass.Generate) return;
                        var sample = operation.Generate(wrapper.m_name, node.m_name, words);
                        footTrack = sample.Track;
                        context.FootWriters.Add(sample);
                    };
                    break;
                }
                case BSLimbIKModifier limb when context != null && rig != null &&
                    !context.SkipGenerate(node) && !context.SkipUpdate(node):
                {
                    NeedsWorld = true;
                    var operation = new LimbIk(rig, limb);
                    actions += (pass, delta, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) operation.Activate();
                        if (pass == ModifierPass.Deactivate) operation.Deactivate();
                        if (pass == ModifierPass.Update) operation.Update(delta);
                        if (pass != ModifierPass.Generate) return;
                        if (context.LimbScene == null)
                        {
                            context.Limbs.Add(new(node.m_name, operation.Delta, operation.Angle, false));
                            return;
                        }
                        var pose = childPose!.ToArray();
                        Modify(pose);
                        bool written = operation.Apply(pose, GeneratedWorld ?? childWorld, context.ModelUp, context.LimbScene);
                        context.Limbs.Add(new(node.m_name, operation.Delta, operation.Angle, written));
                        if (!written) return;
                        solvedPose = pose;
                        twists.Clear();
                    };
                    break;
                }
                case BSLookAtModifier look when context != null && rig != null &&
                    !context.SkipGenerate(node) && !context.SkipUpdate(node):
                {
                    NeedsWorld = true;
                    int LookBinding(string path, VariableType type)
                    {
                        if (path.EndsWith("/enabled", StringComparison.Ordinal) &&
                            bindings.TryGetValue(path, out int index) && words.TypeOf(index) == VariableType.VARIABLE_TYPE_INT32)
                            type = VariableType.VARIABLE_TYPE_INT32;
                        return Binding(path, type);
                    }
                    var operation = new LookRuntime(look, rig, words, LookBinding);
                    actions += (pass, delta, _, publish) =>
                    {
                        if (pass == ModifierPass.Activate) operation.Activate();
                        if (pass == ModifierPass.Deactivate) operation.Deactivate();
                        if (pass == ModifierPass.Update) operation.Update(delta);
                        if (pass == ModifierPass.Generate)
                        {
                            var pose = childPose!.ToArray();
                            Modify(pose);
                            var sample = operation.Generate(pose, GeneratedWorld ?? childWorld);
                            if (sample.Valid && look.m_bones.Count != 0)
                            {
                                solvedPose = pose;
                                twists.Clear();
                            }
                            context.Looks.Add(sample);
                            if (sample.Raised is int id) events.Enqueue(id, operation.Payload);
                        }
                        if (!publish || operation.Output < 0) return;
                        words.Set(operation.Output, operation.Outside ? 1 : 0);
                        writes.Add(new(node.m_name, pass, words.NameOf(operation.Output), operation.Outside));
                    };
                    break;
                }
                case hkbFootIkModifier foot:
                {
                    if (context?.CastFootRay is not { } cast || rig == null || !context.Cloned)
                        throw new NotSupportedException($"Expected a foot ray callback and cloned graph on {node.m_name}.");
                    NeedsWorld = true;
                    var operation = new FootRuntime(foot, rig, words, Binding, context.FootAxes);
                    actions += (pass, delta, suppressed, publish) =>
                    {
                        if (pass == ModifierPass.Activate) operation.Activate();
                        if (pass == ModifierPass.Deactivate) operation.Deactivate();
                        if (pass == ModifierPass.Update) operation.Update(delta, suppressed, events);
                        if (pass == ModifierPass.Generate)
                        {
                            var pose = childPose!.ToArray();
                            Modify(pose);
                            var sample = operation.Generate(pose, GeneratedWorld ?? childWorld, cast, context.FootScratch, footTrack);
                            // Cache the entire ordered prefix. Snapshots must never cast again.
                            solvedPose = pose;
                            twists.Clear();
                            GeneratedWorld = sample.Result.World;
                            context.Feet.Add(sample);
                        }
                        if (publish) operation.Publish();
                    };
                    break;
                }
                case hkbRotateCharacterModifier turn when context != null &&
                    !context.SkipGenerate(node) && !context.SkipUpdate(node):
                {
                    NeedsWorld = true;
                    int speed = Binding("degreesPerSecond", VariableType.VARIABLE_TYPE_REAL);
                    int multiplier = Binding("speedMultiplier", VariableType.VARIABLE_TYPE_REAL);
                    var a = turn.m_axisOfRotation;
                    var axis = new Vector3(a.X, a.Y, a.Z);
                    var operation = new CharacterTurn();
                    actions += (pass, delta, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) operation.Activate();
                        if (pass == ModifierPass.Update)
                            operation.Update(delta, speed < 0 ? turn.m_degreesPerSecond : words.Real(speed),
                                multiplier < 0 ? turn.m_speedMultiplier : words.Real(multiplier));
                        if (pass != ModifierPass.Generate) return;
                        float pending = operation.Pending;
                        var world = operation.Generate(BoneTransform.Identity, GeneratedWorld ?? childWorld, axis, context.ModelUp);
                        GeneratedWorld = world;
                        context.Turns.Add(new(node.m_name, pending, world));
                    };
                    break;
                }
                case hkbGetUpModifier getUp:
                {
                    if (context?.Ragdoll is not { } input || context.SkipGenerate(node) || context.SkipUpdate(node) ||
                        rig?.Count != input.Mapper.SourceCount)
                        throw new NotSupportedException($"Expected mapped ragdoll inputs, update and generation on {node.m_name}.");
                    NeedsWorld = true;
                    var operation = new GetUp(getUp, input);
                    actions += (pass, delta, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) operation.Activate();
                        if (pass == ModifierPass.Update) operation.Update(delta);
                        if (pass != ModifierPass.Generate) return;
                        float pending = operation.Pending;
                        // Only pose writers earlier in this list affect the initial
                        // matching frame. Never mutate the tree's child output.
                        var pose = childPose!;
                        if (operation.Initialize && ChangesPose)
                        {
                            pose = pose.ToArray();
                            Modify(pose);
                        }
                        var world = operation.Generate(pose, GeneratedWorld ?? childWorld, System.Numerics.Vector3.UnitZ);
                        GeneratedWorld = world;
                        context.GetUps.Add(new(node.m_name, operation.Elapsed, pending, operation.InitialAlignment, world));
                    };
                    break;
                }
                case hkbKeyframeBonesModifier or hkbRigidBodyRagdollControlsModifier or hkbPoweredRagdollControlsModifier:
                {
                    if (context?.RagdollBones is not int count || context.SkipGenerate(node))
                        throw new NotSupportedException($"Expected ragdoll size and current-pose generation on {node.m_name}.");
                    RagdollControls.Validate(node, count);
                    actions += (pass, _, _, _) =>
                    {
                        if (pass != ModifierPass.Generate) return;
                        if (controls == null)
                        {
                            controls = inherited?.CopyFor(wrapper.m_name) ?? new(wrapper.m_name, count);
                            context.Drives.Add(controls);
                        }
                        // B16150 clears isValid. No supported graph binding
                        // can repopulate these rows after activation.
                        controls.Apply(node, activate: true);
                    };
                    break;
                }
                case hkbTwistModifier twist when context != null && rig != null:
                {
                    if (context.SkipGenerate(twist))
                        throw new NotSupportedException($"Unsupported twist skip flag on {node.m_name}.");
                    var operation = new Twist(rig, twist);
                    int angle = Binding("twistAngle", VariableType.VARIABLE_TYPE_REAL);
                    actions += (pass, _, _, _) =>
                    {
                        if (pass != ModifierPass.Generate) return;
                        float degrees = angle < 0 ? twist.m_twistAngle : words.Real(angle);
                        if (!operation.Chain.IsEmpty) twists.Add((operation, degrees));
                        context.Twists.Add(new(node.m_name, degrees));
                    };
                    break;
                }
                case hkbDampingModifier damping when context != null:
                {
                    if (!(damping.m_enableVectorDamping || damping.m_enableScalarDamping) || context.SkipGenerate(damping))
                        throw new NotSupportedException($"Expected an active damping channel on {node.m_name}.");
                    int gain = Binding("kP", VariableType.VARIABLE_TYPE_REAL);
                    float Gain() => gain < 0 ? damping.m_kP : words.Real(gain);
                    if (damping.m_enableVectorDamping)
                    {
                        int source = Binding("rawVector", VariableType.VARIABLE_TYPE_VECTOR4);
                        int target = Binding("dampedVector", VariableType.VARIABLE_TYPE_VECTOR4);
                        if (target < 0) throw new NotSupportedException($"Expected bound dampedVector on {node.m_name}.");
                        Vector4 vector = default, integral = default, last = default;
                        actions += (pass, _, _, publish) =>
                        {
                            Vector4? input = null;
                            if (pass == ModifierPass.Activate) vector = integral = last = default;
                            if (pass == ModifierPass.Generate)
                            {
                                var sample = source < 0 ? damping.m_rawVector : words.Vector(source);
                                var error = sample - vector;
                                integral += error;
                                // B2786A adds the old value to the proportional term first.
                                vector = integral * damping.m_kI + (error * Gain() + vector) +
                                    (error - last) * damping.m_kD;
                                last = error;
                                input = sample;
                            }
                            if (!publish) return;
                            words.SetVector(target, vector);
                            context.VectorDampingWrites.Add(new(node.m_name, pass, words.NameOf(target),
                                vector, input, integral, last));
                        };
                    }
                    if (!damping.m_enableScalarDamping) break;
                    int raw = Binding("rawValue", VariableType.VARIABLE_TYPE_REAL);
                    int output = Binding("dampedValue", VariableType.VARIABLE_TYPE_REAL);
                    if (output < 0) throw new NotSupportedException($"Expected bound dampedValue on {node.m_name}.");
                    float value = 0, sum = 0, previous = 0;
                    actions += (pass, _, _, publish) =>
                    {
                        float? input = null;
                        if (pass == ModifierPass.Activate) value = sum = previous = 0;
                        if (pass == ModifierPass.Generate)
                        {
                            // 60055 is a discrete recurrence per modify call, independent of dt.
                            float sample = raw < 0 ? damping.m_rawValue : words.Real(raw);
                            float p = Gain();
                            float error = sample - value;
                            sum = error + sum;
                            value = sum * damping.m_kI + error * p + (error - previous) * damping.m_kD + value;
                            previous = error;
                            input = sample;
                        }
                        if (!publish) return;
                        words.Set(output, value);
                        context.DampingWrites.Add(new(node.m_name, pass, words.NameOf(output), value, input, sum, previous));
                    };
                    break;
                }
                case BSGetTimeStepModifier step when context != null:
                {
                    int output = Binding("timeStep", VariableType.VARIABLE_TYPE_REAL);
                    if (output < 0) break;
                    if (!ModifierContext.SavedSkipGenerate(step))
                        throw new NotSupportedException($"Expected generation skip on {node.m_name}.");
                    // BB8110 copies the stored value. Only BB80D0 replaces
                    // it, with this modifier record's own mapped update step.
                    float value = 0;
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) value = context.InitialOutput(step, step.m_timeStep);
                    });
                    actions += (pass, delta, _, publish) =>
                    {
                        if (pass == ModifierPass.Update)
                        {
                            value = delta;
                            context.SaveOutput(step, value);
                        }
                        if (!publish) return;
                        words.Set(output, value);
                        context.TimeStepWrites.Add(new(node.m_name, pass, words.NameOf(output), value));
                    };
                    break;
                }
                case BSInterpValueModifier interp when context != null:
                {
                    int source = Binding("source", VariableType.VARIABLE_TYPE_REAL);
                    int target = Binding("target", VariableType.VARIABLE_TYPE_REAL);
                    int gain = Binding("gain", VariableType.VARIABLE_TYPE_REAL);
                    int output = Binding("result", VariableType.VARIABLE_TYPE_REAL);
                    if (output < 0) throw new NotSupportedException($"Expected bound result on {node.m_name}.");
                    float value = 0;
                    // BB83AC copies result on cloning. BB8310 clears only timeStep.
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) value = context.InitialOutput(interp, interp.m_result);
                    });
                    actions += (pass, delta, _, publish) =>
                    {
                        InterpolationInput? input = null;
                        if (pass == ModifierPass.Update)
                        {
                            // 63244 reads both inputs before publishing result. In stock
                            // feedback bindings source and result name the same graph word.
                            float a = source < 0 ? interp.m_source : words.Real(source);
                            float b = target < 0 ? interp.m_target : words.Real(target);
                            float g = gain < 0 ? interp.m_gain : words.Real(gain);
                            input = new(a, b, g, delta);
                            float t = g * delta * 30f;
                            t = t >= 0 ? MathF.Min(t, 1) : 0;
                            value = t * (b - a) + a;
                            context.SaveOutput(interp, value);
                        }
                        if (!publish) return;
                        words.Set(output, value);
                        context.InterpolationWrites.Add(new(node.m_name, pass, words.NameOf(output), value, input));
                    };
                    break;
                }
                case BSSpeedSamplerModifier sampler when context != null:
                {
                    var speeds = context.Speeds ?? throw new NotSupportedException(
                        $"Supply SpeedData or explicit pass-through for {node.m_name}.");
                    int state = Binding("state", VariableType.VARIABLE_TYPE_INT32);
                    int direction = Binding("direction", VariableType.VARIABLE_TYPE_REAL);
                    int goal = Binding("goalSpeed", VariableType.VARIABLE_TYPE_REAL);
                    int output = Binding("speedOut", VariableType.VARIABLE_TYPE_REAL);
                    if (output < 0) throw new NotSupportedException($"Expected bound speedOut on {node.m_name}.");
                    float value = 0;
                    // BBBB22 copies the stored output on cloning. Lifecycle callbacks
                    // do nothing: activation and retirement publish the cached member.
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) value = context.InitialOutput(sampler, sampler.m_speedOut);
                    });
                    actions += (pass, _, _, publish) =>
                    {
                        SpeedQuery? query = null;
                        if (pass == ModifierPass.Update)
                        {
                            int key = state < 0 ? sampler.m_state : words.Int(state);
                            float heading = direction < 0 ? sampler.m_direction : words.Real(direction);
                            float speed = goal < 0 ? sampler.m_goalSpeed : words.Real(goal);
                            query = new(key, heading, speed);
                            value = speeds.Sample(key, heading, speed);
                            context.SaveOutput(sampler, value);
                        }
                        if (!publish) return;
                        words.Set(output, value);
                        context.SpeedWrites.Add(new(node.m_name, pass, words.NameOf(output), value, query));
                    };
                    break;
                }
                case BSEventOnFalseToTrueModifier rising when context != null:
                {
                    // This callback follows membership, not the enable lifecycle.
                    // A gate reopens with a fresh clone; a disabled leaf retains it.
                    bool[] previous = null!;
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass == ModifierPass.Activate) previous = context.EdgeHistory(rising);
                    });
                    void Slot(int slot, bool enabled, bool value, hkbEventProperty signal)
                    {
                        if (signal.m_id < -1)
                            throw new NotSupportedException($"Invalid edge event on {node.m_name}, slot {slot}.");
                        string? payload = GraphEvents.Payload(signal);
                        int gateIndex = Binding($"bEnableEvent{slot}", VariableType.VARIABLE_TYPE_BOOL);
                        int testIndex = Binding($"bVariableToTest{slot}", VariableType.VARIABLE_TYPE_BOOL);
                        actions += (pass, _, suppressed, _) =>
                        {
                            if (pass != ModifierPass.Update) return;
                            bool open = gateIndex < 0 ? enabled : words.Bool(gateIndex);
                            bool test = testIndex < 0 ? value : words.Bool(testIndex);
                            bool was = previous[slot - 1];
                            bool current = open && test;
                            int? raised = !was && current && signal.m_id != -1 ? signal.m_id : null;
                            if (raised.HasValue && !suppressed) events.Enqueue(raised.Value, payload);
                            previous[slot - 1] = current;
                            context.Edges.Add(new(node.m_name, slot, open, test, was, current, raised, suppressed));
                        };
                    }
                    Slot(1, rising.m_bEnableEvent1, rising.m_bVariableToTest1, rising.m_EventToSend1);
                    Slot(2, rising.m_bEnableEvent2, rising.m_bVariableToTest2, rising.m_EventToSend2);
                    Slot(3, rising.m_bEnableEvent3, rising.m_bVariableToTest3, rising.m_EventToSend3);
                    break;
                }
                case BSEventEveryNEventsModifier counter when bindings.Count == 0 && node.m_enable && context != null &&
                    (!bound || enable >= 0 && context.Cloned):
                {
                    int max = counter.m_numberOfEventsBeforeSend, min = counter.m_minimumNumberOfEventsBeforeSend;
                    var input = counter.m_eventToCheckFor;
                    var output = counter.m_eventToSend;
                    if (min < 1 || max < min || input.m_id < 0 || output.m_id < 0 || input.m_payload != null)
                        throw new NotSupportedException($"Invalid event counter or payload: {node.m_name}.");
                    string? payload = GraphEvents.Payload(output);
                    int NextThreshold()
                    {
                        // BB7065 initializes the fixed period. BB72F0 uses bits
                        // 13..31 of the graph RNG, including for a singleton range.
                        if (!counter.m_randomizeNumberOfEvents) return max;
                        uint draw = words.Space.NextRandom() ??
                            throw new NotSupportedException($"Random counter {node.m_name} requires a graph RNG state.");
                        return min + (int)((draw >> 13) % (uint)(max - min + 1));
                    }
                    int seen = 0, threshold = 0;
                    // BB73FB marks the clone as update-free. B1F43E converts
                    // the full INT32 on activation, even for zero (BB7090
                    // still draws the first threshold). Events use that copy.
                    var counterLife = new ModifierLifetime(node, bound ? () => words.Bool(enable) : null,
                        enables, context, (pass, _, _, _) =>
                    {
                        if (pass != ModifierPass.Activate) return;
                        seen = 0;
                        threshold = NextThreshold();
                        context.Signals.Add(new(node.m_name, null, null, seen, threshold));
                    });
                    leaves.Add(counterLife.Run);
                    onEvent.Add((id, _) =>
                    {
                        counterLife.Receive();
                        if (!counterLife.Enabled || id != input.m_id) return;
                        seen = (seen + 1) % threshold;
                        if (seen == 0)
                        {
                            events.Enqueue(output.m_id, payload);
                            threshold = NextThreshold();
                        }
                        context.Signals.Add(new(node.m_name, id, seen == 0 ? output.m_id : null, seen, threshold));
                    });
                    return;
                }
                case BSEventOnDeactivateModifier exit when !bound && bindings.Count == 0 && node.m_enable && context != null:
                {
                    if (exit.m_event.m_id < 0)
                        throw new NotSupportedException($"Invalid exit event: {node.m_name}.");
                    string? payload = GraphEvents.Payload(exit.m_event);
                    leaves.Add((pass, _, _) =>
                    {
                        if (pass != ModifierPass.Deactivate) return;
                        events.Enqueue(exit.m_event.m_id, payload);
                        context.Signals.Add(new(node.m_name, null, exit.m_event.m_id, null, null));
                    });
                    return;
                }
                case hkbEventDrivenModifier when container:
                case hkbModifierList:
                    break;
                case hkbEvaluateExpressionModifier evaluate:
                    var statements = evaluate.m_expressions?.m_expressionsData;
                    if (statements == null || statements.Count > 127)
                        throw new NotSupportedException($"Expected an expression array on {node.m_name}.");
                    for (int i = 0; i < statements.Count; i++)
                    {
                        int ordinal = i;
                        var data = statements[i];
                        var expression = Expression.Parse(data.m_expression);
                        var mode = (ExpressionEventMode)data.m_eventMode;
                        if (expression == null || expression.Effect == default || !Enum.IsDefined(mode))
                            throw new NotSupportedException($"Unsupported statement: {data.m_expression}.");
                        var target = expression.Effect.Target;
                        int index = target != null ? words.IndexOf(target) : words.EventIndex(expression.Effect.Event!);
                        if (index < 0)
                        {
                            // B081FA evaluates first, including RNG draws. The
                            // two -1 tests at B08213/B0823B skip only the sinks.
                            if (data.m_assignmentVariableIndex != -1 || data.m_assignmentEventIndex != -1)
                                throw new NotSupportedException($"Unresolved preassigned statement: {data.m_expression}.");
                            expression = expression.WithoutEffect();
                            target = null;
                        }
                        bool raised = false, previous = false;
                        actions += (pass, _, suppressed, _) =>
                        {
                            if (pass == ModifierPass.Activate) raised = previous = false;
                            if (pass != ModifierPass.Update) return;
                            if (!expression.TryEvaluate(words, out float value))
                                throw new NotSupportedException($"Unresolved statement: {expression}.");
                            // 59686 tests > 0, unlike a transition guard. Suppression
                            // discards the queued event, not the modifier's history.
                            bool positive = value > 0;
                            int? signal = null;
                            if (target == null && index >= 0 && (mode switch
                            {
                                ExpressionEventMode.EVENT_MODE_SEND_ONCE => positive && !raised,
                                ExpressionEventMode.EVENT_MODE_SEND_ON_TRUE => positive,
                                ExpressionEventMode.EVENT_MODE_SEND_ON_FALSE_TO_TRUE => positive && !previous,
                                ExpressionEventMode.EVENT_MODE_SEND_EVERY_FRAME_ONCE_TRUE => positive || raised,
                                _ => throw new InvalidOperationException()
                            }))
                            {
                                raised = true;
                                signal = index;
                                if (!suppressed) events.Enqueue(index);
                            }
                            previous = positive;
                            expressions.Add(new(node.m_name, ordinal, BitConverter.SingleToInt32Bits(value),
                                target, target == null ? null : words.Word(index), signal, suppressed));
                        };
                    }
                    break;
                case hkbTimerModifier t:
                    Timer(t.m_alarmTimeSeconds, t.m_alarmEvent, false);
                    break;
                case BSTimerModifier t:
                    Timer(t.m_alarmTimeSeconds, t.m_alarmEvent, t.m_resetAlarm);
                    break;
                case BSIsActiveModifier active:
                    bool[] inverted = [active.m_bInvertActive0, active.m_bInvertActive1, active.m_bInvertActive2,
                        active.m_bInvertActive3, active.m_bInvertActive4];
                    // BB8550 sets the five members once. 58522 copies them again
                    // after every update, and copies BB85A0's inverse on exit.
                    foreach (var binding in active.m_variableBindingSet?.m_bindings ?? [])
                    {
                        string path = binding.m_memberPath;
                        if (path == "enable") continue;
                        if (path.Length != 10 || !path.StartsWith("bIsActive", StringComparison.Ordinal)) break;
                        int slot = path[^1] - '0';
                        if ((uint)slot >= inverted.Length) break;
                        int index = Binding(path, VariableType.VARIABLE_TYPE_BOOL);
                        bool invert = inverted[slot];
                        actions += (pass, _, _, publish) =>
                        {
                            if (!publish) return;
                            bool value = (pass != ModifierPass.Deactivate) != invert;
                            words.Set(index, value ? 1 : 0);
                            writes.Add(new(node.m_name, pass, words.NameOf(index), value));
                        };
                    }
                    break;
                default:
                    throw new NotSupportedException($"Unsupported modifier {node.GetType().Name}: {node.m_name}.");
            }
            if (bindings.Count != 0 || gainProperties.Count != 0)
                throw new NotSupportedException($"Unsupported binding {node.m_name}.{bindings.Keys.Concat(gainProperties.Keys).First()}.");
            bool generates = node is hkbDampingModifier or hkbTwistModifier or hkbGetUpModifier or hkbRotateCharacterModifier or hkbKeyframeBonesModifier
                or hkbRigidBodyRagdollControlsModifier or hkbPoweredRagdollControlsModifier or hkbFootIkModifier
                or hkbFootIkControlsModifier or BSLookAtModifier or BSLimbIKModifier;
            if (!bound && node.m_enable && context?.SkipUpdate(node) != true && !generates)
            {
                if (fixedWriters && node is hkbEvaluateExpressionModifier writer)
                {
                    ExclusiveNodes.Remove(writer);
                    if (actions != null) leaves.Add((pass, dt, suppressed) =>
                    {
                        if (pass == ModifierPass.Update)
                            context!.Assign(writer, words, expressions, actions, dt, suppressed);
                    });
                }
                else if (assignments != null && node is hkbEvaluateExpressionModifier)
                    leaves.Add((pass, dt, suppressed) =>
                    {
                        if (pass == ModifierPass.Update && assignments.Updated.Add(node))
                            actions?.Invoke(pass, dt, suppressed, true);
                    });
                else if (context != null && node is BSIsActiveModifier latch &&
                    (ReferenceEquals(node, wrapper.m_modifier) || latchList))
                {
                    ExclusiveNodes.Remove(latch);
                    // B03E71 executes once per surviving wrapper, not per
                    // active modifier record. AEF0C8 copies its outputs again.
                    if (actions != null && !ModifierContext.SavedSkipGenerate(latch))
                        scope.Generators.Add(() =>
                        {
                            if (context.GenerateLatch(latch)) actions(ModifierPass.Generate, 0, false, true);
                        });
                    leaves.Add((pass, dt, suppressed) =>
                    {
                        if (context.PublishLatch(latch, pass)) actions?.Invoke(pass, dt, suppressed, true);
                    });
                }
                else if (actions != null) leaves.Add((pass, dt, suppressed) => actions(pass, dt, suppressed, true));
                return;
            }
            if (container)
            {
                // B09AC0 resets the gate's active bit on every activation.
                actions += (pass, _, _, _) =>
                {
                    if (pass == ModifierPass.Activate) scope.Reset();
                };
            }
            Func<bool>? read = bound ? () => property ?? words.Bool(enable) : null;
            var lifetime = new ModifierLifetime(node, read, enables, context, actions);
            if (generates) scope.Generators.Add(() => lifetime.Run(ModifierPass.Generate, 0, false));
            if (container)
            {
                scope.Control = lifetime;
                if (node is hkbModifierList listRoot) Include(listRoot, scope);
                return;
            }
            onEvent.Add((_, _) => lifetime.Receive());
            if (node is hkbModifierList list && property == true)
            {
                // AF131E is parent-first, but the active records are child-first.
                leaves.Add((pass, dt, suppressed) =>
                {
                    if (pass == ModifierPass.Activate) lifetime.Run(pass, dt, suppressed);
                });
                Include(list, scope);
                leaves.Add((pass, dt, suppressed) =>
                {
                    if (pass != ModifierPass.Activate) lifetime.Run(pass, dt, suppressed);
                });
            }
            else leaves.Add(lifetime.Run);
        }
        if (wrapper.m_modifier is hkbEventDrivenModifier driven && !Disabled(driven))
        {
            if (driven.m_modifier == null || driven.m_activateEventId < -1 || driven.m_deactivateEventId < -1)
                throw new NotSupportedException($"Invalid event gate: {driven.m_name}.");
            if (driven.m_variableBindingSet?.m_bindings.Count > 0) Add(driven, root);
            else ExclusiveNodes.Add(driven);
            Include(driven, root);
        }
        else Add(wrapper.m_modifier, root);
        if (fixedWriters) ExclusiveNodes.Remove(wrapper.m_modifier);
        if (root.Generators.Count != 0 && (root.Control != null || ExclusiveNodes.Any(n =>
            n is (hkbModifierList or hkbEventDrivenModifier) && context!.SkipGenerate(n))))
            throw new NotSupportedException($"Unsupported dynamic generation container on {wrapper.m_name}.");
        // B16660, B170B3 and B16DD3 return the original unbound node
        // with type 3. One active record, one modify call per owning list.
        if (context?.Cloned == true) ExclusiveNodes.RemoveWhere(RagdollControls.CanShare);
        if (inner != null)
        {
            if (ExclusiveNodes.Overlaps(inner.ExclusiveNodes))
                throw new NotSupportedException($"Shared modifier in wrapper chain on {wrapper.m_name}.");
            ExclusiveNodes.UnionWith(inner.ExclusiveNodes);
            NeedsWorld |= inner.NeedsWorld;
        }
    }

    public ModifierTracks Generate(BoneTransform[]? local = null, BoneTransform world = default,
        ModifierTracks childControls = default)
    {
        var child = inner?.Generate(local, world, childControls) ?? childControls;
        inherited = child.Drives;
        footTrack = child.Foot;
        twists.Clear();
        solvedPose = null;
        controls = null;
        GeneratedWorld = inner?.GeneratedWorld;
        childPose = local;
        childWorld = world;
        root.Generate();
        childPose = null;
        return new(controls ?? inherited, footTrack);
    }

    public void Modify(Span<BoneTransform> pose)
    {
        if (solvedPose != null) solvedPose.CopyTo(pose);
        else inner?.Modify(pose);
        foreach (var (operation, angle) in twists) operation.Apply(pose, angle);
    }

    // B09B60 changes membership, but AF10B0 applies it only after dispatch
    // to the old active list (including the state machine) has completed.
    public bool Receive(int id, List<ModifierEvent> trace)
    {
        bool changed = inner?.Receive(id, trace) == true;
        root.Receive(id, trace);
        return changed || root.Changed;
    }

    public void Rebuild(bool entering)
    {
        inner?.Rebuild(entering);
        root.Rebuild(entering);
    }

    // Explicit wrapper records already map their generator edge through +78.
    internal void SetUpdateStep(float dt) => updateStep = dt;

    // AD0EA0 descends the generator edges before ACBF23 runs the
    // active records in the opposite direction. Each modifier keeps
    // the incoming delta of its own wrapper.
    public float MapStep(float dt, GraphClock published, ReadOnlySpan<GraphClock> sought, bool zeroGraphStep = false)
    {
        updateStep = dt;
        float child = zeroGraphStep ? 0 : sought.IsEmpty ? published.ChildStep(published, dt) : sought[0].ChildStep(sought[1], dt);
        return inner == null ? child : inner.MapStep(child, published, sought.IsEmpty ? [] : sought[1..], zeroGraphStep);
    }

    // ACDFE0 stores every record before multiplying by the clip rate.
    // Reconstructing from animation time loses low bits.
    public static GraphClock[] Seek(GraphClock clock, int depth)
    {
        var clocks = new GraphClock[1 + depth];
        clocks[0] = clock;
        for (int i = 1; i < clocks.Length; i++)
        {
            clock = clock with { Local = clock.MapTo(clock) };
            clocks[i] = clock;
        }
        return clocks;
    }

    public void Run(ModifierPass pass, bool suppressed = false)
    {
        inner?.Run(pass, suppressed);
        if (assignments != null)
        {
            if (pass == ModifierPass.Activate && ++assignments.Owners > 1) return;
            if (pass == ModifierPass.Deactivate && --assignments.Owners > 0) return;
            if (pass == ModifierPass.Update) assignments.Updated.Clear();
        }
        if (pass == ModifierPass.Update)
        {
            twists.Clear();
            solvedPose = null;
            GeneratedWorld = null;
        }
        root.Run(pass, pass == ModifierPass.Update ? updateStep : 0, suppressed);
    }
}
