using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>AE 63118: copy the default output, then replace selected local
/// translations and rotations in descriptor order. Masks are gates.</summary>
public static class BoneSwitch
{
    public static GeneratorPose Generate(GeneratorPose basis, ReadOnlySpan<(GeneratorPose Pose, float[]? Mask)> layers)
    {
        int count = basis.Local.Length;
        if (basis.Additive || basis.Valid != null && basis.Valid.Length != count)
            throw new NotSupportedException("Expected a normal bone switch base with matching validity.");
        var local = basis.Local.ToArray();
        var valid = basis.Valid?.ToArray();
        bool changed = false;
        foreach (var (pose, mask) in layers)
        {
            if (pose.Additive || pose.Local.Length != count || pose.Valid != null && pose.Valid.Length != count)
                throw new NotSupportedException("Expected normal bone switch layers on the same rig.");
            // BBD63D: a short mask is ignored in full, including its prefix.
            if (mask == null || mask.Length < count) continue;
            for (int i = 0; i < count; i++)
            {
                if (!float.IsFinite(mask[i])) throw new InvalidDataException("Nonfinite bone switch mask.");
                if (mask[i] <= 0 || !pose.Has(i)) continue;
                var source = pose.Local[i];
                local[i] = new(source.Translation, source.Rotation, local[i].Scale);
                if (valid != null) valid[i] = true;
                changed = true;
            }
        }
        // BBD900 only rescans the dense bit after a successful write.
        if (changed && valid != null && Array.TrueForAll(valid, v => v)) valid = null;
        return basis with { Local = local, Valid = valid };
    }

    internal static float[]? Mask(BSBoneSwitchGeneratorBoneData child, Variables words, Properties? properties)
    {
        if (child.m_variableBindingSet is not { m_bindings.Count: > 0 } set)
        {
            if (child.m_spBoneWeight?.m_variableBindingSet?.m_bindings.Count > 0)
                throw new NotSupportedException("Dynamic bone switch mask entries are not verified.");
            return child.m_spBoneWeight?.m_boneWeights.ToArray();
        }
        if (set.m_indexOfBindingToEnable != -1 || set.m_bindings is not
            [{ m_memberPath: "spBoneWeight", m_bitIndex: -1,
               m_bindingType: (sbyte)BindingType.BINDING_TYPE_CHARACTER_PROPERTY } binding] ||
            properties == null || words.PropertyNameOf(binding.m_variableIndex) is not { } name ||
            words.PropertyTypeOf(binding.m_variableIndex) != VariableType.VARIABLE_TYPE_POINTER)
            throw new NotSupportedException("Expected a fixed character property for spBoneWeight.");
        return properties.BoneWeights(name);
    }
}
