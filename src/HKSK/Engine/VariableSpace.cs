using System.Numerics;
using HKX2;

namespace HKSK.Engine;

/// <summary>One character's variables, shared by name across its behaviour files.</summary>
/// <remarks>
/// <para>
/// Indices are per file and values are not. Ten creatures share
/// <c>quadrupedbehavior.hkx</c>, and the expression that decides their movement
/// state -- <c>iState = iState_DeerDefault + iMovementSpeed</c> -- lives in that
/// shared file. If each file kept its own values, every quadruped would come out
/// with the same <c>iState</c>: the shared file declares
/// <c>iState_DeerDefault</c> as 10 while the deer's own file declares it as 20,
/// and it is the deer's that the speed tables are numbered by.
/// </para>
/// <para>
/// So a name is one variable per character, and the file that declares it first --
/// the root, which the visit reaches first -- gives it its initial value.
/// </para>
/// </remarks>
public sealed class VariableSpace
{
    private readonly Dictionary<string, int> _words = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VariableType> _types = new(StringComparer.Ordinal);
    private readonly HashSet<string> _rootQuads = new(StringComparer.Ordinal);
    private Vector4[] _quads = [];
    private readonly HashSet<string> _pinned = new(StringComparer.Ordinal);
    private readonly List<(MachineRuntime Owner, int Value, int Priority)> tags = [];

    /// <summary>Active state listeners in character order, highest priority first.</summary>
    public IEnumerable<(MachineRuntime Owner, int Value, int Priority)> ActiveStateTags => tags.AsReadOnly();

    // BCA490/BCA620: compare the previous winning *tag*, not the word.
    // A competing graph write survives changes below the winner.
    internal int? StateTag(MachineRuntime owner, BSiStateTaggingGenerator tag, bool entering)
    {
        int previous = tags.Count == 0 ? 0 : tags[0].Value;
        var item = (owner, tag.m_iStateToSetAs, tag.m_iPriority);
        if (entering)
        {
            // BCA510 stops at the first equal midpoint (not a stable sort).
            int low = 0, high = tags.Count - 1;
            while (low <= high)
            {
                int mid = low + (high - low) / 2;
                int priority = tags[mid].Priority;
                if (priority == tag.m_iPriority) { low = mid; break; }
                if (priority < tag.m_iPriority) high = mid - 1;
                else low = mid + 1;
            }
            tags.Insert(low, item);
        }
        else if (!tags.Remove(item)) throw new InvalidOperationException("Missing active state tag.");
        int next = tags.Count == 0 ? 0 : tags[0].Value;
        if (next == previous && tags.Count != (entering ? 1 : 0)) return null;
        Set("iState", next);
        return next;
    }

    /// <summary>Current graph RNG word (graph +78 → +4). Set explicitly
    /// for reproducible random calls; null refuses to guess the engine seed.</summary>
    public uint? RandomState { get; set; }

    internal uint? NextRandom()
    {
        if (RandomState is not uint state) return null;
        return RandomState = unchecked(state * 1664525u + 1013904223u);
    }

    /// <summary>Declares a name, keeping the first declaration's value and type.</summary>
    public void Declare(string name, int word, VariableType type)
    {
        if (_words.ContainsKey(name)) return;

        _words[name] = word;
        _types[name] = type;
    }

    /// <summary>Whether the character has such a variable at all.</summary>
    public bool Has(string name) => _words.ContainsKey(name);

    // B1ECB0 resolves the local symbol into the root value set before
    // B1F0A8 follows its word. A child-only index cannot identify a root quad.
    internal void RootQuads(Vector4[] quads)
    {
        _quads = quads;
        foreach (var (name,type) in _types)
            if (type is VariableType.VARIABLE_TYPE_VECTOR4 or VariableType.VARIABLE_TYPE_QUATERNION) _rootQuads.Add(name);
    }

    internal ref Vector4 Vector(string name, VariableType type = VariableType.VARIABLE_TYPE_VECTOR4)
    {
        int slot = Word(name);
        if (!_rootQuads.Contains(name) || TypeOf(name) != type || (uint)slot >= _quads.Length)
            throw new NotSupportedException($"Expected a root {(type == VariableType.VARIABLE_TYPE_VECTOR4 ? "VECTOR4" : "QUATERNION")} slot for {name}.");
        return ref _quads[slot];
    }

    /// <summary>The raw slot.</summary>
    public int Word(string name) => _words.TryGetValue(name, out int word) ? word : 0;

    /// <summary>How the slot is read.</summary>
    public VariableType TypeOf(string name) =>
        _types.TryGetValue(name, out VariableType type) ? type : VariableType.VARIABLE_TYPE_INT32;

    /// <summary>Writes a slot, unless the name is pinned.</summary>
    public void Set(string name, int word)
    {
        if (!_pinned.Contains(name)) _words[name] = word;
    }

    /// <summary>
    /// Holds a variable at its current value, so the graph reads it but cannot
    /// write it.
    /// </summary>
    /// <remarks>
    /// In play <c>iState</c> is an output: an expression computes it from the
    /// character's speed and stance. Building a table is the other way round -- the
    /// question is what the graph does <em>in</em> a given state -- so the state is
    /// held and the graph is read under it. Without this the modifier pass
    /// recomputes it and every state samples the same one.
    /// </remarks>
    public void Pin(string name) => _pinned.Add(name);

    /// <summary>Whether a name is held.</summary>
    public bool Pinned(string name) => _pinned.Contains(name);

    /// <summary>Every name the character declares.</summary>
    public IEnumerable<string> Names => _words.Keys;
}
