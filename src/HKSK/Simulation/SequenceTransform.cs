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

public interface ISequenceTransformSource
{
    SequenceTransformValue? Sample(float time);
}

/// <summary>F63840: one NiTransformInterpolator cache, three independent
/// key indices. Only valid outputs publish a new time.</summary>
public sealed class SequenceTransform(SequenceTransformValue pose, SequencePoint? translation = null,
    SequenceRotation? rotation = null, SequenceFloat? scale = null) : ISequenceTransformSource
{
    public SequenceTransformValue Value { get; private set; } = pose;
    public float LastTime { get; private set; } = float.MinValue;
    public int TranslationIndex => translation?.Index ?? 0;
    public int RotationIndex => rotation?.Index ?? 0;
    public int ScaleIndex => scale?.Index ?? 0;
    public IEnumerable<int> AxisIndices => rotation?.Axes.Select(axis => axis.Index) ?? [];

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

/// <summary>One NiMultiTargetTransformController. Preserve null slots and
/// bind by object identity after looking up the node in the manager palette.</summary>
public sealed class SequenceTransformController
{
    private readonly int?[] targets;
    private readonly SequenceTransformBlend?[] blends;

    public SequenceTransformController(IReadOnlyList<int?> extraTargets)
    {
        targets = [.. extraTargets];
        blends = new SequenceTransformBlend?[targets.Length];
    }

    // F5AAC6 searches the entire pointer array before reusing its first hole.
    public int Bind(int target)
    {
        int index = Array.IndexOf(targets, target);
        if (index < 0) index = Array.IndexOf(targets, null);
        if (index < 0) throw new NotSupportedException("No free transform target slot.");
        targets[index] = target;
        blends[index] ??= new();
        return index;
    }

    public SequenceTransformBlend Blend(int index) =>
        blends[index] ?? throw new InvalidOperationException("Unbound transform slot.");

    public int InputCount(int index) => blends[index]?.Count ?? 0;

    /// <summary>F5DB00 visits enabled objects in slot order. The caller owns
    /// the locals, which can also be consumed by SceneBones.Import.</summary>
    public void Update(Func<int, SequenceObjectFlags> flags, IDictionary<int, SceneLocal> locals,
        Action<int, int, SequenceTransformValue?>? visited = null)
    {
        for (int i = 0; i < targets.Length; i++)
        {
            if (targets[i] is not int id || (flags(id) & SequenceObjectFlags.UpdateTransform) == 0) continue;
            var value = blends[i]?.Sample();
            if (value is { } v)
            {
                var previous = locals[id];
                var rigid = v.HasRotation ? Matrix4x4.CreateFromQuaternion(v.Rotation) : previous.Rigid;
                rigid.Translation = v.HasTranslation ? v.Translation : previous.Rigid.Translation;
                locals[id] = new(rigid, v.HasScale ? MathF.Abs(v.Scale) : previous.Scale);
            }
            visited?.Invoke(i, id, value);
        }
    }
}
