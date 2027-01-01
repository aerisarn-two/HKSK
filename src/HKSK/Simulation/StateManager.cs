using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One live BSIStateManagerModifier clone. The saved listener
/// resolves its owner in the graph's clone map on each state entry.</summary>
internal sealed class StateManager
{
    private readonly BSIStateManagerModifier node;
    private readonly Variables words;
    private readonly ModifierContext context;
    private readonly int output;
    private readonly int[] inputs, values;
    private int current;
    private bool pending;

    public StateManager(BSIStateManagerModifier node, Variables words, ModifierContext context,
        Func<string,VariableType,int> bind)
    {
        this.node = node;
        this.words = words;
        this.context = context;
        current = node.m_iStateVar;
        output = bind("iStateVar", VariableType.VARIABLE_TYPE_INT32);
        inputs = new int[node.m_stateData.Count];
        values = new int[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            inputs[i] = bind($"stateData:{i}/iStateToSetAs", VariableType.VARIABLE_TYPE_INT32);
            values[i] = node.m_stateData[i].m_iStateToSetAs;
        }
    }

    public void Enter(hkbStateMachine machine, int descriptor, int target)
    {
        // BE5360 installs listeners only on listed descriptors. BB2D8B
        // uses the newest effect destination for the separate row lookup.
        bool attached = false;
        int match = -1;
        for (int i = 0; i < values.Length; i++)
        {
            var row = node.m_stateData[i];
            if (!ReferenceEquals(row.m_pStateMachine, machine)) continue;
            if (row.m_StateID == descriptor) attached = true;
            if (row.m_StateID == target && match < 0) match = i;
        }
        if (!attached) return;
        // BB2DB4 clears the skip-update bit even if the lookup misses.
        // The listener sees the previous input copy, not current graph words.
        pending = true;
        if (match >= 0) current = values[match];
    }

    public void Run(ModifierPass pass, float delta, bool suppressed, bool publish)
    {
        // BB2F3A sets both skip bits. AD21E0 restores the update bit
        // after a listener wakes the clone for one publication.
        if (pass == ModifierPass.Update && !pending) return;
        if (pass == ModifierPass.Activate) context.StateManagers.Add(this);
        if (pass == ModifierPass.Deactivate) context.StateManagers.Remove(this);
        pending = false;
        for (int i = 0; i < inputs.Length; i++)
            if (inputs[i] >= 0) values[i] = words.Int(inputs[i]);
        if (!publish || output < 0) return;
        words.Set(output, current);
        context.MachineWrites.Add(new(node.m_name, pass, "iStateVar", words.NameOf(output), current));
    }
}
