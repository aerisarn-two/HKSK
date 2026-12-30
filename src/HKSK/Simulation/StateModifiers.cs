using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct TimerUpdate(string Modifier, float Delta, float Elapsed, bool Reset,
    int? Alarm, bool Suppressed);
public enum ModifierPass { Activate, Update, Deactivate }
public readonly record struct ModifierWrite(string Modifier, ModifierPass Pass, string Variable, bool Value);
public readonly record struct ModifierEvent(string Modifier, int EventId, bool WasActive, bool Active);
public enum EnableOperation { Copy, Activate, Deactivate }
public readonly record struct ModifierEnable(string Modifier, EnableOperation Operation, bool Enabled);
public readonly record struct ExpressionUpdate(string Modifier, int Statement, int ResultBits,
    string? Variable, int? Word, int? Raised, bool Suppressed);

// Runtime node flag +30 survives active-record rebuilds and state re-entry.
internal sealed class ModifierContext(Properties properties)
{
    public Properties Properties { get; } = properties;
    public HashSet<hkbModifier> SkipUpdate { get; } = new(ReferenceEqualityComparer.Instance);
}

/// <summary>One activation of a state-local modifier generator. The saved nodes are immutable.</summary>
internal sealed class StateModifiers
{
    private readonly List<Action<ModifierPass, float, bool>> leaves = [];
    private readonly List<Action> onEvent = [];
    private readonly hkbEventDrivenModifier? gate;
    private bool active = true, requested = true;
    public readonly HashSet<hkbModifier> Nodes = new(ReferenceEqualityComparer.Instance);

    public StateModifiers(hkbModifierGenerator wrapper, Variables words, Queue<int> events,
        List<TimerUpdate> timers, List<ModifierWrite> writes, List<ExpressionUpdate> expressions,
        List<ModifierEnable> enables, ModifierContext? context = null)
    {
        if (wrapper.m_variableBindingSet?.m_bindings.Count > 0 || wrapper.m_modifier == null)
            throw new NotSupportedException($"Expected an unbound modifier generator: {wrapper.m_name}.");
        void Add(hkbModifier node)
        {
            if (!Nodes.Add(node))
                throw new NotSupportedException($"Expected distinct modifiers: {node.m_name}.");
            var bindings = new Dictionary<string, int>();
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
            int enable = Binding("enable", VariableType.VARIABLE_TYPE_BOOL);
            bool bound = enable >= 0 || property.HasValue;
            if (node is hkbModifierList group)
            {
                if (enable >= 0 || bindings.Count != 0)
                    throw new NotSupportedException($"Expected a fixed modifier list: {node.m_name}.");
                if (property == null)
                {
                    if (node.m_enable) foreach (var child in group.m_modifiers) Add(child);
                    return;
                }
            }
            // One lifecycle per leaf, including multi-output latches and expression arrays.
            Action<ModifierPass, float, bool>? actions = null;
            bool publish = true;
            void Timer(float alarm, hkbEventProperty signal, bool reset)
            {
                if (signal.m_payload != null || signal.m_id < -1)
                    throw new NotSupportedException($"Unsupported timer signal on {node.m_name}.");
                int threshold = Binding("alarmTimeSeconds", VariableType.VARIABLE_TYPE_REAL);
                int repeat = node is BSTimerModifier ? Binding("resetAlarm", VariableType.VARIABLE_TYPE_BOOL) : -1;
                float elapsed = 0;
                actions += (pass, delta, suppressed) =>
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
                            if (!suppressed) events.Enqueue(signal.m_id);
                        }
                        if (repeating) elapsed -= at;
                    }
                    timers.Add(new(node.m_name, delta, elapsed, repeating, raised, suppressed));
                };
            }
            switch (node)
            {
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
                        int mode = data.m_eventMode;
                        if (expression == null || expression.Effect == default || (uint)mode > 3)
                            throw new NotSupportedException($"Unsupported statement: {data.m_expression}.");
                        var target = expression.Effect.Target;
                        int index = target != null ? words.IndexOf(target) : words.EventIndex(expression.Effect.Event!);
                        if (index < 0)
                            throw new NotSupportedException($"Unresolved expression target: {data.m_expression}.");
                        bool raised = false, previous = false;
                        actions += (pass, _, suppressed) =>
                        {
                            if (pass == ModifierPass.Activate) raised = previous = false;
                            if (pass != ModifierPass.Update) return;
                            if (!expression.TryEvaluate(words, out float value))
                                throw new NotSupportedException($"Unresolved statement: {expression}.");
                            // 59686 tests > 0, unlike a transition guard. Suppression
                            // discards the queued event, not the modifier's history.
                            bool positive = value > 0;
                            int? signal = null;
                            if (target == null && (mode switch
                            {
                                0 => positive && !raised,
                                1 => positive,
                                2 => positive && !previous,
                                _ => positive || raised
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
                        actions += (pass, _, _) =>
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
            if (bindings.Count != 0)
                throw new NotSupportedException($"Unsupported binding {node.m_name}.{bindings.Keys.First()}.");
            if (!bound && node.m_enable)
            {
                if (actions != null) leaves.Add(actions);
                return;
            }
            bool enabled = node.m_enable, live = false;
            void Lifetime(bool entering, bool output)
            {
                live = entering;
                if (bound) enables.Add(new(node.m_name,
                    entering ? EnableOperation.Activate : EnableOperation.Deactivate, enabled));
                publish = output;
                actions?.Invoke(entering ? ModifierPass.Activate : ModifierPass.Deactivate, 0, false);
            }
            // 59310 uses the last copied member, without binding passes.
            onEvent.Add(() => { if (live != enabled) Lifetime(enabled, false); });
            void RunNode(ModifierPass pass, float delta, bool suppressed)
            {
                if (pass == ModifierPass.Deactivate && !live) return;
                if (pass == ModifierPass.Update && node is hkbModifierList && context!.SkipUpdate.Contains(node)) return;
                bool previous = enabled;
                if (bound)
                {
                    enabled = property ?? words.Bool(enable);
                    enables.Add(new(node.m_name, EnableOperation.Copy, enabled));
                }
                // AF131E activates even disabled leaves; AF133C gates only the output.
                if (pass == ModifierPass.Activate) Lifetime(true, enabled);
                else if (pass == ModifierPass.Deactivate) Lifetime(false, true);
                else if (enabled)
                {
                    if (!live) Lifetime(true, false);
                    publish = true;
                    // AD21E0: the default update sets bit 0; ACBF23 skips
                    // future updates (including input copies) for this node.
                    if (node is hkbModifierList) context!.SkipUpdate.Add(node);
                    actions?.Invoke(pass, delta, suppressed);
                }
                else if (live) Lifetime(false, previous); // AEF315 publishes only on a falling edge.
            }
            if (node is hkbModifierList list && property == true)
            {
                // AF131E is parent-first, but the active records are child-first.
                leaves.Add((pass, dt, suppressed) =>
                {
                    if (pass == ModifierPass.Activate) RunNode(pass, dt, suppressed);
                });
                foreach (var child in list.m_modifiers) Add(child);
                leaves.Add((pass, dt, suppressed) =>
                {
                    if (pass != ModifierPass.Activate) RunNode(pass, dt, suppressed);
                });
            }
            else leaves.Add(RunNode);
        }
        if (wrapper.m_modifier is hkbEventDrivenModifier driven)
        {
            if (!driven.m_enable || driven.m_modifier == null || driven.m_variableBindingSet?.m_bindings.Count > 0 ||
                driven.m_activateEventId < -1 || driven.m_deactivateEventId < -1)
                throw new NotSupportedException($"Expected an enabled, unbound event gate: {driven.m_name}.");
            gate = driven;
            Nodes.Add(driven);
            active = requested = driven.m_activeByDefault;
            Add(driven.m_modifier);
        }
        else Add(wrapper.m_modifier);
    }

    // B09B60 changes membership, but AF10B0 applies it only after dispatch
    // to the old active list (including the state machine) has completed.
    public bool Receive(int id, List<ModifierEvent> trace)
    {
        if (active) foreach (var action in onEvent) action();
        if (gate == null) return false;
        if (id == (active ? gate.m_deactivateEventId : gate.m_activateEventId)) requested = !active;
        trace.Add(new(gate.m_name, id, active, requested));
        return active != requested;
    }

    public void Rebuild(bool entering)
    {
        if (requested == active || entering != requested) return;
        if (entering) active = true;
        Run(entering ? ModifierPass.Activate : ModifierPass.Deactivate);
        active = requested;
    }

    public void Run(ModifierPass pass, float dt = 0, bool suppressed = false)
    {
        if (!active) return;
        foreach (var action in leaves) action(pass, dt, suppressed);
    }
}
