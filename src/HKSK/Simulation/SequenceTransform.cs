using System.Numerics;

namespace HKSK.Simulation;

/// <summary>NiQuatTransform. Each component can be absent independently.</summary>
public readonly record struct SequenceTransformValue(Vector3 Translation, Quaternion Rotation, float Scale)
{
    private static bool Present(float word) => word != float.MinValue && !float.IsNaN(word);
    public bool HasTranslation => Present(Translation.X);
    public bool HasRotation => Present(Rotation.X);
    public bool HasScale => Present(Scale);
    public bool Valid => HasTranslation || HasRotation || HasScale;
}

/// <summary>F63840: one NiTransformInterpolator cache, three independent
/// key indices. Only valid outputs publish a new time.</summary>
public sealed class SequenceTransform(SequenceTransformValue pose, SequencePoint? translation = null,
    SequenceRotation? rotation = null, SequenceFloat? scale = null)
{
    public SequenceTransformValue Value { get; private set; } = pose;
    public float LastTime { get; private set; } = float.MinValue;
    public int TranslationIndex => translation?.Index ?? 0;
    public int RotationIndex => rotation?.Index ?? 0;
    public int ScaleIndex => scale?.Index ?? 0;

    public SequenceTransformValue? Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (time != LastTime)
            Value = new(translation?.Evaluate(time) ?? pose.Translation,
                rotation?.Sample(time) ?? pose.Rotation, scale?.Evaluate(time) ?? pose.Scale);
        if (!Value.Valid) return null;
        LastTime = time;
        return Value;
    }
}
