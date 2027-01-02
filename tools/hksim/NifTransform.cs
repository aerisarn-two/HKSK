using System.Numerics;
using HKSK.Simulation;
using NIFSharp;

/// <summary>Read key groups in stream order; keep the same float words for native replay.</summary>
internal sealed class NifTransform(NifModel model, NifItem source)
{
    private readonly List<int> words = [];
    private static int Bits(float f) => BitConverter.SingleToInt32Bits(f);
    internal static int[] Raw(SequenceTransformValue v) =>
        [Bits(v.Translation.X), Bits(v.Translation.Y), Bits(v.Translation.Z), Bits(v.Rotation.W),
         Bits(v.Rotation.X), Bits(v.Rotation.Y), Bits(v.Rotation.Z), Bits(v.Scale)];
    private NifItem Field(NifItem parent, string name) => model.FindItem(parent, name)
        ?? throw new InvalidDataException($"Missing {parent.Name}.{name}.");

    private float Scalar(NifItem parent, string name)
    {
        float value = Field(parent, name).Value.ToFloat();
        words.Add(Bits(value));
        return value;
    }

    private Vector3 Point(NifItem parent, string name)
    {
        var value = Field(parent, name).Value.Get<NifVector3>();
        words.AddRange([Bits(value.X), Bits(value.Y), Bits(value.Z)]);
        return new(value.X, value.Y, value.Z);
    }

    private Quaternion Rotation(NifItem parent, string name)
    {
        var value = Field(parent, name).Value.Get<NifQuat>();
        words.AddRange([Bits(value.W), Bits(value.X), Bits(value.Y), Bits(value.Z)]);
        return value.ToNumerics();
    }

    private (int Count, int Mode) Header(NifItem group, bool rotation = false)
    {
        int count = checked((int)model.GetUInt(group, rotation ? "Num Rotation Keys" : "Num Keys"));
        if (count > ushort.MaxValue) throw new NotSupportedException("Transform key count exceeds native width.");
        words.Add(count);
        if (count == 0) return (0, 0);
        int mode = checked((int)model.GetUInt(group, rotation ? "Rotation Type" : "Interpolation"));
        words.Add(mode);
        return (count, mode);
    }

    private SequenceFloat FloatGroup(NifItem group, bool scale = false)
    {
        var (count, type) = Header(group);
        var mode = (SequenceFloatMode)type;
        List<SequenceFloatKey> keys = [];
        if (count > 0)
            foreach (var k in Field(group, "Keys").Children)
            {
                float time = Scalar(k, "Time"), value = Scalar(k, "Value");
                if (mode == SequenceFloatMode.Quadratic)
                    keys.Add(new(time, value, Scalar(k, "Forward"), Scalar(k, "Backward")));
                else
                {
                    var tbc = mode == SequenceFloatMode.Tbc ? Point(k, "TBC") : default;
                    keys.Add(new(time, value, Tension: tbc.X, Bias: tbc.Y, Continuity: tbc.Z));
                }
            }
        if (keys.Count != count) throw new InvalidDataException("Incomplete scalar group.");
        return scale ? SequenceFloat.TransformScale(mode, keys) : new(0, mode, keys);
    }

    private SequencePoint? PositionGroup(NifItem group)
    {
        var (count, type) = Header(group);
        if (count == 0) return null;
        var mode = (SequenceFloatMode)type;
        List<SequencePointKey> keys = [];
        foreach (var k in Field(group, "Keys").Children)
        {
            float time = Scalar(k, "Time");
            var value = Point(k, "Value");
            if (mode == SequenceFloatMode.Quadratic)
                keys.Add(new(time, value, Point(k, "Forward"), Point(k, "Backward")));
            else
            {
                var tbc = mode == SequenceFloatMode.Tbc ? Point(k, "TBC") : default;
                keys.Add(new(time, value, Tension: tbc.X, Bias: tbc.Y, Continuity: tbc.Z));
            }
        }
        if (keys.Count != count) throw new InvalidDataException("Incomplete position group.");
        return new(default, mode, keys);
    }

    private SequenceRotation? RotationGroup(NifItem data)
    {
        var (count, type) = Header(data, true);
        if (count == 0) return null;
        var mode = (SequenceRotationMode)type;
        if (mode == SequenceRotationMode.Xyz)
        {
            var axes = Field(data, "XYZ Rotations").Children;
            if (count != 1 || axes.Count != 3) throw new InvalidDataException("Expected one XYZ rotation group.");
            return new(FloatGroup(axes[0]), FloatGroup(axes[1]), FloatGroup(axes[2]));
        }
        List<SequenceRotationKey> keys = [];
        foreach (var k in Field(data, "Quaternion Keys").Children)
        {
            float time = Scalar(k, "Time");
            var value = Rotation(k, "Value");
            var tbc = mode == SequenceRotationMode.Tbc ? Point(k, "TBC") : default;
            keys.Add(new(time, value, tbc.X, tbc.Y, tbc.Z));
        }
        if (keys.Count != count) throw new InvalidDataException("Incomplete rotation group.");
        return new(mode, keys);
    }

    internal (SequenceTransform Sampler, int[] Pose, int[] Words) Read()
    {
        var saved = Field(source, "Transform");
        var pose = new SequenceTransformValue(Point(saved, "Translation"), Rotation(saved, "Rotation"), Scalar(saved, "Scale"));
        words.Clear();
        SequenceRotation? rotation = null;
        SequencePoint? position = null;
        SequenceFloat? scale = null;
        if (model.GetRef(source, "Data") is { } data)
        {
            rotation = RotationGroup(data);
            position = PositionGroup(Field(data, "Translations"));
            var scales = Field(data, "Scales");
            var curve = FloatGroup(scales, true);
            if (model.GetUInt(scales, "Num Keys") != 0) scale = curve;
        }
        return (new(pose, position, rotation, scale), Raw(pose), [.. words]);
    }

    internal object Probe(string path, NifScene.Entry entry)
    {
        var (sampler, pose, data) = Read();
        return Samples(path, entry.Block, model.IndexOf(source), entry.Data.Start, entry.Data.End, pose, data, sampler);
    }

    internal static IEnumerable<object> Controls()
    {
        var empty = new SequenceTransformValue(new(float.MinValue), new(new Vector3(float.MinValue), float.MinValue), float.MinValue);
        yield return Samples("<control>", -1, -1, 0, 2, empty, [], null, null, null);
        SequenceFloatKey[] scales = [new(0, float.NaN), new(.4f, float.PositiveInfinity),
            new(.7f, float.NegativeInfinity), new(1, float.MaxValue), new(2, -2)];
        List<int> scaleData = [0, 0, scales.Length, (int)SequenceFloatMode.Linear];
        foreach (var k in scales) scaleData.AddRange([Bits(k.Time), Bits(k.Value)]);
        yield return Samples("<control>", -1, -1, 0, 2, empty, scaleData, null, null,
            SequenceFloat.TransformScale(SequenceFloatMode.Linear, scales));
        SequenceRotationKey[] keys = [
            new(.1f, new(0, 0, 0, 1.01f)),
            new(.4f, new(-.5f, .5f, -.5f, -.5f), .125f, -.35f, .45f),
            new(.85f, new(.6f, 0, -.8f, 0), -.6f, .4f, -.1f),
            new(2, new(0, 0, -.8f, .6f))];
        foreach (var mode in new[] { SequenceRotationMode.Linear, SequenceRotationMode.Step,
            SequenceRotationMode.Quadratic, SequenceRotationMode.Tbc })
        {
            List<int> raw = [keys.Length, (int)mode];
            foreach (var k in keys)
            {
                var q = k.Value;
                raw.AddRange([Bits(k.Time), Bits(q.W), Bits(q.X), Bits(q.Y), Bits(q.Z)]);
                if (mode == SequenceRotationMode.Tbc)
                    raw.AddRange([Bits(k.Tension), Bits(k.Bias), Bits(k.Continuity)]);
            }
            raw.AddRange([0, 0]);
            yield return Samples("<control>", -1, -1, 0, 2, empty, raw, null, new(mode, keys), null);
            List<int> single = [1, (int)mode, .. raw.GetRange(2, mode == SequenceRotationMode.Tbc ? 8 : 5), 0, 0];
            yield return Samples("<control>", -1, -1, 0, 2, empty, single, null, new(mode, [keys[0]]), null);
        }
    }

    private static object Samples(string path, int sequence, int block, float start, float end,
        SequenceTransformValue pose, List<int> words, SequencePoint? position, SequenceRotation? rotation, SequenceFloat? scale)
    {
        return Samples(path, sequence, block, start, end, Raw(pose), [.. words], new(pose, position, rotation, scale));
    }

    private static object Samples(string path, int sequence, int block, float start, float end,
        int[] pose, int[] words, SequenceTransform sampler)
    {
        float length = end - start;
        float mid = start + length * .5f;
        float[] times = [start, start - .125f, start + length * .13f, mid, mid, end, end + .125f,
            end + .25f, start + length * .85f, start, end];
        var samples = times.Select(time =>
        {
            bool valid = sampler.Sample(time).HasValue;
            int[] indices = [sampler.TranslationIndex, sampler.RotationIndex, sampler.ScaleIndex,
                .. sampler.AxisIndices];
            return new { time = Bits(time), valid, last = Bits(sampler.LastTime), value = Raw(sampler.Value), indices };
        }).ToArray();
        return new { path, sequence, block, pose, words, samples };
    }
}
