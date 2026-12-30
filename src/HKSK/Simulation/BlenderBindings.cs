using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Published scalar input members, before smoothing or parametric selection.</summary>
public sealed record BlenderInputs(float Threshold, float Parameter, float[] Keys, float[] WorldWeights);

/// <summary>AE 58522 → 59467 → 60016. Resolve paths once, then read the live word table
/// in binding-set order, including descriptors for inactive children.</summary>
public sealed class BlenderBindings
{
    private readonly Variables variables;
    private readonly List<(int Index, string Path, int Child)> copies = [];
    private readonly int[] rateIndices;
    public IEnumerable<int> Indices => copies.Select(c => c.Index).Concat(rateIndices.Where(i => i >= 0));

    internal BlenderBindings(hkbBlenderGenerator root, Variables variables)
    {
        this.variables = variables;
        rateIndices = Enumerable.Repeat(-1, root.m_children.Count).ToArray();
        if (root.m_subtractLastChild)
            throw new NotSupportedException("Live subtraction is not supported.");
        void Add(hkbBindable? target, int child, params string[] paths)
        {
            if (target?.m_variableBindingSet is not { } set || set.m_bindings.Count == 0) return;
            HashSet<string> seen = [];
            foreach (var b in set.m_bindings)
            {
                int index = b.m_variableIndex;
                if (!paths.Contains(b.m_memberPath) || !seen.Add(b.m_memberPath) ||
                    set.m_indexOfBindingToEnable != -1 || b.m_bitIndex != -1 ||
                    b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                    (uint)index >= variables.Count || variables.TypeOf(index) != VariableType.VARIABLE_TYPE_REAL)
                    throw new NotSupportedException($"Unsupported live binding {target.GetType().Name}.{b.m_memberPath}.");
                if (b.m_memberPath == "playbackSpeed") rateIndices[child] = index;
                else copies.Add((index, b.m_memberPath, child));
            }
        }
        bool parametric = (root.m_flags & 16) != 0;
        Add(root, -1, parametric ? ["referencePoseWeightThreshold", "blendParameter"] : ["referencePoseWeightThreshold"]);
        HashSet<hkbGenerator> seen = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < root.m_children.Count; i++)
        {
            var child = root.m_children[i];
            if (child.m_generator is not hkbClipGenerator clip || !seen.Add(clip))
                throw new NotSupportedException("Saved live blenders require distinct direct clip generators.");
            Add(child, i, parametric ? ["worldFromModelWeight"] : ["weight", "worldFromModelWeight"]);
            Add(child.m_boneWeights, i);
            Add(clip, i, "playbackSpeed");
        }
    }

    internal void CopyRate(int child, float[] rates, List<BlenderOperation> order)
    {
        int index = rateIndices[child];
        if (index < 0) return;
        float rate = variables.Real(index);
        if (!(rate >= .001f && float.IsFinite(rate)))
            throw new NotSupportedException($"Expected a bound playback speed >= .001 for child {child}.");
        order.Add(new(BlenderAction.Copy, index));
        rates[child] = rate;
    }

    internal BlenderInputs Copy(BlenderInputs previous, List<BlenderOperation> order)
    {
        float threshold = previous.Threshold, parameter = previous.Parameter;
        float[] keys = [.. previous.Keys], world = [.. previous.WorldWeights];
        foreach (var (index, path, child) in copies)
        {
            order.Add(new(BlenderAction.Copy, index));
            float value = variables.Real(index);
            if (!float.IsFinite(value)) throw new InvalidDataException($"Invalid binding value for {path}.");
            switch (path)
            {
                case "referencePoseWeightThreshold": threshold = value; break;
                case "blendParameter": parameter = value; break;
                case "weight": keys[child] = value; break;
                case "worldFromModelWeight": world[child] = value; break;
            }
        }
        if (threshold < 0 || world.Any(w => w is < 0 or > 1))
            throw new InvalidDataException("Invalid bound threshold or world weight.");
        return new(threshold, parameter, keys, world);
    }
}
