using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Runtime destinations, independent of the controller's file-local selector.</summary>
public enum SequenceShaderField
{
    BaseColor, BaseColorScale, FalloffStartAngle, FalloffStopAngle, FalloffStartOpacity, FalloffStopOpacity,
    EffectAlpha, RefractionStrength, EnvironmentMapScale, Glossiness, SpecularStrength, EmissiveMultiple,
    LightingAlpha, SpecularColor, EmissiveColor, AlphaTestReference, UOffset, UScale, VOffset, VScale
}

/// <summary>The controller writes the bank selected by +20D69D0 XOR +20D69D4.</summary>
public enum SequenceUvBank { First, Second }

/// <summary>Persistent controller-owned fields of one shader or alpha property.
/// A field remains unknown until written. UV offsets and scales
/// are double-buffered; the caller supplies the effective write bank.</summary>
public sealed class SequenceShader
{
    private readonly Dictionary<(SequenceShaderField, SequenceUvBank), float> numbers = [];
    private readonly Dictionary<SequenceShaderField, Vector3> colors = [];

    public static bool IsColor(SequenceShaderField field) => field is SequenceShaderField.BaseColor
        or SequenceShaderField.SpecularColor or SequenceShaderField.EmissiveColor;

    public static bool IsUv(SequenceShaderField field) => field is SequenceShaderField.UOffset
        or SequenceShaderField.UScale or SequenceShaderField.VOffset or SequenceShaderField.VScale;

    public Vector3? ApplyColor(SequenceShaderField field, Vector3? value)
    {
        if (!IsColor(field)) throw new ArgumentOutOfRangeException(nameof(field));
        if (value is { } rgb) colors[field] = rgb;
        return colors.TryGetValue(field, out var current) ? current : null;
    }

    public float? ApplyScalar(SequenceShaderField field, float? value, SequenceUvBank bank)
    {
        if (!Enum.IsDefined(field) || IsColor(field) || !Enum.IsDefined(bank))
            throw new ArgumentException("Expected a scalar shader field and valid UV bank.");
        var key = (field, IsUv(field) ? bank : SequenceUvBank.First);
        if (value is float input)
        {
            // Lighting alpha stores the raw value. Effect alpha goes through
            // slot 49, which clamps only the lower bound (152ADF0).
            numbers[key] = field switch
            {
                SequenceShaderField.EffectAlpha => input > 0 ? input : 0,
                SequenceShaderField.FalloffStartAngle or SequenceShaderField.FalloffStopAngle =>
                    MathF.Cos(input * (MathF.PI / 180)),
                SequenceShaderField.AlphaTestReference => (byte)Math.Clamp(input, 0, byte.MaxValue),
                _ => input
            };
        }
        return numbers.TryGetValue(key, out float current) ? current : null;
    }
}
