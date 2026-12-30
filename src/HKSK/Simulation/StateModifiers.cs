using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct TimerUpdate(string Modifier, float Delta, float Elapsed, bool Reset,
    int? Alarm, bool Suppressed);
public enum ModifierPass { Activate, Update, Deactivate }
public readonly record struct ModifierWrite(string Modifier, ModifierPass Pass, string Variable, bool Value);

/// <summary>One activation of a state-local modifier generator. The saved nodes are immutable.</summary>
internal sealed class StateModifiers
{
    private readonly List<Action<ModifierPass, float, bool>> actions = [];
    public readonly HashSet<hkbModifier> Nodes = new(ReferenceEqualityComparer.Instance);

    public StateModifiers(hkbModifierGenerator wrapper, Variables words, Queue<int> events,
        List<TimerUpdate> timers, List<ModifierWrite> writes)
    {
        if (wrapper.m_variableBindingSet?.m_bindings.Count > 0 || wrapper.m_modifier == null)
            throw new NotSupportedException($"Expected an unbound modifier generator: {wrapper.m_name}.");
        void Add(hkbModifier node)
        {
            if (!Nodes.Add(node) || !node.m_enable)
                throw new NotSupportedException($"Expected distinct enabled modifiers: {node.m_name}.");
            var bindings = new Dictionary<string, int>();
            if (node.m_variableBindingSet is { } set)
                foreach (var b in set.m_bindings)
                {
                    if (set.m_indexOfBindingToEnable != -1 || b.m_bitIndex != -1 ||
                        b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                        (uint)b.m_variableIndex >= words.Count ||
                        !bindings.TryAdd(b.m_memberPath, b.m_variableIndex))
                        throw new NotSupportedException($"Unsupported binding {node.m_name}.{b.m_memberPath}.");
                }
            int Binding(string path, VariableType type)
            {
                if (!bindings.Remove(path, out int index)) return -1;
                if (words.TypeOf(index) != type)
                    throw new NotSupportedException($"Wrong variable type for {node.m_name}.{path}.");
                return index;
            }
            void Timer(float alarm, hkbEventProperty signal, bool reset)
            {
                if (signal.m_payload != null || signal.m_id < -1)
                    throw new NotSupportedException($"Unsupported timer signal on {node.m_name}.");
                int threshold = Binding("alarmTimeSeconds", VariableType.VARIABLE_TYPE_REAL);
                int repeat = node is BSTimerModifier ? Binding("resetAlarm", VariableType.VARIABLE_TYPE_BOOL) : -1;
                float elapsed = 0;
                actions.Add((pass, delta, suppressed) =>
                {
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
                });
            }
            switch (node)
            {
                case hkbModifierList list:
                    foreach (var child in list.m_modifiers) Add(child);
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
                        if (path.Length != 10 || !path.StartsWith("bIsActive", StringComparison.Ordinal)) break;
                        int slot = path[^1] - '0';
                        if ((uint)slot >= inverted.Length) break;
                        int index = Binding(path, VariableType.VARIABLE_TYPE_BOOL);
                        bool invert = inverted[slot];
                        actions.Add((pass, _, _) =>
                        {
                            bool value = (pass != ModifierPass.Deactivate) != invert;
                            words.Set(index, value ? 1 : 0);
                            writes.Add(new(node.m_name, pass, words.NameOf(index), value));
                        });
                    }
                    break;
                default:
                    throw new NotSupportedException($"Unsupported modifier {node.GetType().Name}: {node.m_name}.");
            }
            if (bindings.Count != 0)
                throw new NotSupportedException($"Unsupported binding {node.m_name}.{bindings.Keys.First()}.");
        }
        Add(wrapper.m_modifier);
    }

    public void Run(ModifierPass pass, float dt = 0, bool suppressed = false)
    {
        foreach (var action in actions) action(pass, dt, suppressed);
    }
}
