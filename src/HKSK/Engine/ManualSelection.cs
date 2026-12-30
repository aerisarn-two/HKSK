using HKX2;

namespace HKSK.Engine;

/// <summary>AE 59545/59546. The bound signed byte and the actual slot are separate members.</summary>
public readonly record struct ManualSelection(sbyte Selected, int Current)
{
    public static ManualSelection Read(hkbManualSelectorGenerator node, Variables words, Properties? properties = null)
    {
        int count = node.m_generators.Count;
        if (count is < 1 or > 128)
            throw new NotSupportedException($"Expected 1–128 selector slots on {node.m_name}.");
        int index = Bindings.VariableFor(node, "selectedGeneratorIndex");
        // 60016 copies the low byte directly for integer words. A conversion
        // through float would lose low bits on large INT32 values.
        int value = (uint)index < words.Count ? words.TypeOf(index) switch
        {
            VariableType.VARIABLE_TYPE_BOOL => words.Bool(index) ? 1 : 0,
            VariableType.VARIABLE_TYPE_REAL => Expression.Truncate(words.Real(index)),
            _ => words.Word(index)
        } : Bindings.IntOf(node, "selectedGeneratorIndex", node.m_selectedGeneratorIndex, words, properties);
        sbyte selected = unchecked((sbyte)value);
        return new(selected, Math.Clamp((int)selected, 0, count - 1));
    }
}
