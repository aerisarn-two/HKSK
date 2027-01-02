using System.Numerics;
using HKSK.Simulation;
using NIFSharp;
using Field = HKSK.Simulation.SequenceShaderField;

internal sealed record NifShaderTarget(int Controller, int Blend, ushort Flags, int? Property,
    string Type, uint Selector, Field Field)
{
    // Serialized selectors are specific to each controller family.
    private enum Effect : uint
    {
        BaseColorScale, FalloffStartAngle, FalloffStopAngle, FalloffStartOpacity, FalloffStopOpacity,
        Alpha, UOffset, UScale, VOffset, VScale
    }
    private enum Lighting : uint
    {
        RefractionStrength = 0, EnvironmentMapScale = 8, Glossiness, SpecularStrength, EmissiveMultiple,
        Alpha, UOffset = 20, UScale, VOffset, VScale
    }
    private enum LightingColor : uint { Specular, Emissive }
    private enum EffectColor : uint { Base }

    private static Field Resolve(string type, uint selector) => type switch
    {
        "BSEffectShaderPropertyFloatController" => (Effect)selector switch
        {
            Effect.BaseColorScale => Field.BaseColorScale,
            Effect.FalloffStartAngle => Field.FalloffStartAngle,
            Effect.FalloffStopAngle => Field.FalloffStopAngle,
            Effect.FalloffStartOpacity => Field.FalloffStartOpacity,
            Effect.FalloffStopOpacity => Field.FalloffStopOpacity,
            Effect.Alpha => Field.EffectAlpha,
            Effect.UOffset => Field.UOffset, Effect.UScale => Field.UScale,
            Effect.VOffset => Field.VOffset, Effect.VScale => Field.VScale,
            _ => throw new NotSupportedException($"Effect shader scalar {selector}.")
        },
        "BSLightingShaderPropertyFloatController" => (Lighting)selector switch
        {
            Lighting.RefractionStrength => Field.RefractionStrength,
            Lighting.EnvironmentMapScale => Field.EnvironmentMapScale,
            Lighting.Glossiness => Field.Glossiness,
            Lighting.SpecularStrength => Field.SpecularStrength,
            Lighting.EmissiveMultiple => Field.EmissiveMultiple,
            Lighting.Alpha => Field.LightingAlpha,
            Lighting.UOffset => Field.UOffset, Lighting.UScale => Field.UScale,
            Lighting.VOffset => Field.VOffset, Lighting.VScale => Field.VScale,
            _ => throw new NotSupportedException($"Lighting shader scalar {selector}.")
        },
        "BSEffectShaderPropertyColorController" when (EffectColor)selector == EffectColor.Base => Field.BaseColor,
        "BSLightingShaderPropertyColorController" when (LightingColor)selector == LightingColor.Specular => Field.SpecularColor,
        "BSLightingShaderPropertyColorController" when (LightingColor)selector == LightingColor.Emissive => Field.EmissiveColor,
        "BSNiAlphaPropertyTestRefController" => Field.AlphaTestReference,
        _ => throw new NotSupportedException($"Unsupported {type} selector {selector}.")
    };

    internal static IEnumerable<NifShaderTarget> Read(NifModel model, IEnumerable<NifScene.Entry> entries,
        HashSet<int>? scheduled)
    {
        var inputs = entries.SelectMany(e => e.Floats.Select(f => (f.Controller, f.Blend))
            .Concat(e.Points.Select(p => (p.Controller, p.Blend))));
        foreach (var (index, blend) in inputs.DistinctBy(b => b.Controller))
        {
            if (index < 0 || scheduled != null && !scheduled.Contains(index)) continue;
            var c = model.Blocks[index];
            string? expected = c.Name switch
            {
                "BSEffectShaderPropertyFloatController" or "BSEffectShaderPropertyColorController" => "BSEffectShaderProperty",
                "BSLightingShaderPropertyFloatController" or "BSLightingShaderPropertyColorController" => "BSLightingShaderProperty",
                "BSNiAlphaPropertyTestRefController" => "NiAlphaProperty",
                _ => null
            };
            if (expected == null) continue;
            var property = model.GetRef(c, "Target");
            if (property?.Name != expected && !(property == null && expected == "NiAlphaProperty"))
                throw new NotSupportedException($"Expected {expected} on controller {index}.");
            ushort flags = checked((ushort)model.GetUInt(c, "Flags"));
            if (((NifControllerFlags)flags & NifControllerFlags.ManagerControlled) == 0 || blend == null)
                throw new NotSupportedException($"Expected manager-controlled {c.Name}.");
            uint selector = expected == "NiAlphaProperty" ? 0 : model.GetUInt(c,
                c.Name.EndsWith("ColorController", StringComparison.Ordinal) ? "Controlled Color" : "Controlled Variable");
            yield return new(index, blend.Value, flags, property == null ? null : model.IndexOf(property),
                c.Name, selector, Resolve(c.Name, selector));
        }
    }
}

internal sealed class NifShaderWrites(NifShaderTarget[] targets)
{
    private readonly Dictionary<int, SequenceShader> properties = [];
    private readonly Dictionary<int, NifShaderTarget> byController = targets.ToDictionary(t => t.Controller);
    private readonly List<object> writes = [];

    internal void Apply(int controller, SequenceUvBank bank, IReadOnlyDictionary<int, float?> numbers,
        IReadOnlyDictionary<int, Vector3?> points)
    {
        // 157CB10 checks for a null alpha property after sampling.
        if (!byController.TryGetValue(controller, out var t) || t.Property is not int id) return;
        if (!properties.TryGetValue(id, out var shader)) properties.Add(id, shader = new());
        if (SequenceShader.IsColor(t.Field))
        {
            var input = points.GetValueOrDefault(t.Blend);
            var output = shader.ApplyColor(t.Field, input);
            float[]? value = output is { } c ? [c.X, c.Y, c.Z] : null;
            writes.Add(new { t.Controller, written = input.HasValue, value });
        }
        else
        {
            var input = numbers.GetValueOrDefault(t.Blend);
            var value = shader.ApplyScalar(t.Field, input, bank);
            writes.Add(new { t.Controller, written = input.HasValue, value });
        }
    }

    internal object Finish(int frame, SequenceUvBank bank)
    {
        var row = new { frame, bank, writes = writes.ToArray() };
        writes.Clear();
        return row;
    }
}
