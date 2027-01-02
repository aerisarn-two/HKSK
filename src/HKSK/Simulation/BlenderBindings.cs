using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Published scalar input members, before smoothing or parametric selection.</summary>
public sealed record BlenderInputs(float Threshold, float Parameter, float[] Keys, float[] WorldWeights)
{
    public float TransitionDuration { get; init; }
}

internal readonly record struct StateClip(MotionClip Clip, BlenderBindings? Inputs, ClipRates? Rates);

// AE82CF writes playbackSpeed into the runtime generator. Without clone
// maps this survives B2A24B; keep writes local to this graph, not the asset.
internal sealed class ClipRates
{
    private readonly Dictionary<MotionClip, float> writes = [];
    public float Read(MotionClip clip) => writes.GetValueOrDefault(clip, (float)clip.Rate);
    public void Write(MotionClip clip, float rate)
    {
        if (rate == (float)clip.Rate) writes.Remove(clip);
        else writes[clip] = rate;
    }
}

/// <summary>AE 58522 → 59467 → 60016. Resolve paths once, then read the live word table
/// in binding-set order, including descriptors for inactive children.</summary>
public sealed class BlenderBindings
{
    private readonly Variables variables;
    private readonly List<(int Index, string Path, int Child)> copies = [];
    private readonly List<(int Index, string Path)>[] clipCopies;
    private readonly Dictionary<int, float> fractions = [];
    public IEnumerable<int> Indices => copies.Where(c => c.Path != "boneWeights").Select(c => c.Index)
        .Concat(clipCopies.SelectMany(list => list.Select(c => c.Index)));

    internal float[]?[] Masks { get; } = [];

    internal BlenderBindings(hkbGenerator generator, Variables variables, Properties? properties = null)
    {
        this.variables = variables;
        void Add(hkbBindable? target, int child, params string[] paths)
        {
            if (target?.m_variableBindingSet is not { } set || set.m_bindings.Count == 0) return;
            HashSet<string> seen = [];
            foreach (var b in set.m_bindings)
            {
                int index = b.m_variableIndex;
                if (target is hkbBlenderGeneratorChild && b.m_memberPath == "boneWeights" &&
                    set.m_indexOfBindingToEnable == -1 && seen.Add(b.m_memberPath))
                {
                    // B1F0A3 replaces even a non-null placeholder. Resolve the
                    // immutable pointer once, retaining its slot in the copy pass.
                    Masks[child] = Properties.BoundBoneWeights(b, variables, properties);
                    copies.Add((index, b.m_memberPath, child));
                    continue;
                }
                var type = target is hkbGeneratorTransitionEffect && b.m_memberPath == "syncToGeneratorStartTime"
                    ? VariableType.VARIABLE_TYPE_BOOL : VariableType.VARIABLE_TYPE_REAL;
                if (!paths.Contains(b.m_memberPath) || !seen.Add(b.m_memberPath) ||
                    set.m_indexOfBindingToEnable != -1 || b.m_bitIndex != -1 ||
                    b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                    (uint)index >= variables.Count || variables.TypeOf(index) != type)
                    throw new NotSupportedException($"Unsupported live binding {target.GetType().Name}.{b.m_memberPath}.");
                if (target is hkbClipGenerator) clipCopies[child].Add((index, b.m_memberPath));
                else copies.Add((index, b.m_memberPath, child));
            }
        }
        void Clip(hkbClipGenerator clip, int slot)
        {
            if (clip.m_mode == 2)
            {
                fractions.Add(slot, clip.m_userControlledTimeFraction);
                Add(clip, slot, "playbackSpeed", "startTime", "userControlledTimeFraction");
            }
            else Add(clip, slot, "playbackSpeed", "startTime");
        }
        if (generator is hkbGeneratorTransitionEffect effect)
        {
            clipCopies = [];
            Add(effect, -1, "blendInDuration", "blendOutDuration", "syncToGeneratorStartTime");
            return;
        }
        if (generator is BGSGamebryoSequenceGenerator sequence)
        {
            clipCopies = [];
            Add(sequence, -1, "fPercent");
            return;
        }
        if (generator is BSOffsetAnimationGenerator offset)
        {
            clipCopies = [[]];
            Add(offset, -1, "fOffsetVariable");
            if (NodeChildren.Enumerate(offset, ChildFlags.Active).Single().Generator is hkbClipGenerator basis) Clip(basis, 0);
            return;
        }
        if (generator is BSBoneSwitchGenerator bones)
        {
            Add(bones, -1);
            clipCopies = new List<(int, string)>[bones.m_ChildrenA.Count + 1];
            Masks = new float[]?[clipCopies.Length];
            if (bones.m_pDefaultGenerator == null)
                throw new NotSupportedException($"Expected a default bone switch generator on {bones.m_name}.");
            foreach (var edge in NodeChildren.Enumerate(bones, ChildFlags.GeneratorsOnly))
            {
                int i = edge.Slot;
                clipCopies[i] = [];
                if (i > 0) Masks[i] = BoneSwitch.Mask(bones.m_ChildrenA[i-1], variables, properties);
                if (edge.Generator is hkbClipGenerator clip) Clip(clip, i);
            }
            return;
        }
        if (generator is BSCyclicBlendTransitionGenerator cyclic)
        {
            clipCopies = [];
            Add(cyclic, -1, "fBlendParameter", "fTransitionDuration");
            return;
        }
        if (generator is hkbClipGenerator direct)
        {
            clipCopies = [[]];
            Clip(direct, 0);
            return;
        }
        if (generator is hkbManualSelectorGenerator selector)
        {
            clipCopies = selector.m_generators.Select(_ => new List<(int, string)>()).ToArray();
            if (selector.m_variableBindingSet is { m_bindings.Count: > 0 } set)
            {
                var b = set.m_bindings[0];
                int index = b.m_variableIndex;
                if (set.m_bindings.Count != 1 || set.m_indexOfBindingToEnable != -1 ||
                    b.m_memberPath != "selectedGeneratorIndex" || b.m_bitIndex != -1 ||
                    b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                    (uint)index >= variables.Count || variables.TypeOf(index) is
                        < VariableType.VARIABLE_TYPE_BOOL or > VariableType.VARIABLE_TYPE_REAL)
                    throw new NotSupportedException($"Unsupported manual selector binding on {selector.m_name}.");
                copies.Add((index, b.m_memberPath, -1));
            }
            foreach (var edge in NodeChildren.Enumerate(selector, ChildFlags.GeneratorsOnly))
                if (edge.Generator is hkbClipGenerator clip) Clip(clip, edge.Slot);
            return;
        }
        var root = (hkbBlenderGenerator)generator;
        Masks = new float[]?[root.m_children.Count];
        clipCopies = root.m_children.Select(_ => new List<(int, string)>()).ToArray();
        bool parametric = ((BlenderFlags)root.m_flags & BlenderFlags.Parametric) != 0;
        // ADBA30 still copies blendParameter on a fixed-weight blender.
        // Only the parametric resolver uses it to select descriptors.
        Add(root, -1, "referencePoseWeightThreshold", "blendParameter");
        foreach (var edge in NodeChildren.Enumerate(root, ChildFlags.GeneratorsOnly))
        {
            int i = edge.Slot;
            var child = root.m_children[i];
            Add(child, i, parametric ? ["worldFromModelWeight"] : ["weight", "worldFromModelWeight"]);
            if (Masks[i] == null)
            {
                Add(child.m_boneWeights, i);
                Masks[i] = child.m_boneWeights?.m_boneWeights.ToArray();
            }
            if (edge.Generator is hkbClipGenerator clip) Clip(clip, i);
        }
    }

    internal ManualSelection Select(hkbManualSelectorGenerator node, List<BlenderOperation>? order)
    {
        if (copies.Count != 0) order?.Add(new(BlenderAction.Copy, copies[0].Index));
        return ManualSelection.Read(node, variables);
    }

    internal GeneratorEffectInputs Copy(GeneratorEffectInputs inputs, List<BlenderOperation> order)
    {
        foreach (var (index, path, _) in copies)
        {
            order.Add(new(BlenderAction.Copy, index));
            inputs = path switch
            {
                "blendInDuration" => inputs with { BlendInDuration = variables.Real(index) },
                "blendOutDuration" => inputs with { BlendOutDuration = variables.Real(index) },
                "syncToGeneratorStartTime" => inputs with { SyncToGeneratorStartTime = variables.Bool(index) },
                _ => throw new InvalidOperationException(path)
            };
        }
        return inputs;
    }

    internal float? CopyClip(int slot, ref float rate, ref float start, float duration, List<BlenderOperation>? order)
    {
        float? fraction = fractions.TryGetValue(slot, out var stored) ? stored : null;
        foreach (var (index, path) in clipCopies[slot])
        {
            float value = variables.Real(index);
            if (path == "playbackSpeed")
            {
                // Activation sees the raw word. Only AE82BD, on update,
                // applies the signed minimum (including zero -> -.001).
                if (!float.IsFinite(value))
                    throw new NotSupportedException($"Nonfinite bound playback speed for child {slot}.");
                rate = value;
            }
            else if (path == "userControlledTimeFraction") fraction = value;
            else
            {
                if (!(value >= 0 && value <= duration))
                    throw new NotSupportedException($"Expected a bound start within the clip for child {slot}.");
                start = value;
            }
            order?.Add(new(BlenderAction.Copy, index));
        }
        return fraction;
    }

    internal BlenderInputs Copy(BlenderInputs previous, List<BlenderOperation> order)
    {
        float threshold = previous.Threshold, parameter = previous.Parameter, duration = previous.TransitionDuration;
        float[] keys = [.. previous.Keys], world = [.. previous.WorldWeights];
        foreach (var (index, path, child) in copies)
        {
            if (path == "boneWeights")
            {
                order.Add(new(BlenderAction.CopyProperty, index));
                continue;
            }
            order.Add(new(BlenderAction.Copy, index));
            float value = variables.Real(index);
            if (!float.IsFinite(value)) throw new InvalidDataException($"Invalid binding value for {path}.");
            switch (path)
            {
                case "referencePoseWeightThreshold": threshold = value; break;
                case "blendParameter" or "fBlendParameter" or "fOffsetVariable" or "fPercent": parameter = value; break;
                case "fTransitionDuration": duration = value; break;
                case "weight": keys[child] = value; break;
                case "worldFromModelWeight": world[child] = value; break;
            }
        }
        if (threshold < 0 || world.Any(w => w is < 0 or > 1))
            throw new InvalidDataException("Invalid bound threshold or world weight.");
        return new(threshold, parameter, keys, world) { TransitionDuration = duration };
    }
}
