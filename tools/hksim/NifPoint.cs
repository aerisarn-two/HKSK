using System.Numerics;
using HKSK.Simulation;
using NIFSharp;

internal sealed record NifPoint(int Block, int Controller, int? Blend, byte Priority, Vector3 Pose,
    SequenceFloatMode Mode, SequencePointKey[] Keys)
{
    internal static NifPoint[] Read(NifModel model, NifItem sequence)
    {
        NifItem Field(NifItem parent, string name) => model.FindItem(parent, name)
            ?? throw new InvalidDataException($"Missing {parent.Name}.{name}.");
        Vector3 Point(NifItem parent, string name)
        {
            var p = Field(parent, name).Value.Get<NifVector3>();
            return new(p.X, p.Y, p.Z);
        }
        List<NifPoint> result = [];
        foreach (var slot in Field(sequence, "Controlled Blocks").Children)
        {
            if (model.GetRef(slot, "Interpolator") is not { Name: "NiPoint3Interpolator" } source) continue;
            var controller = model.GetRef(slot, "Controller");
            var mode = SequenceFloatMode.Pose;
            List<SequencePointKey> keys = [];
            if (model.GetRef(source, "Data") is { } data)
            {
                var group = Field(data, "Data");
                uint count = model.GetUInt(group, "Num Keys");
                if (count > 0)
                {
                    mode = (SequenceFloatMode)model.GetUInt(group, "Interpolation");
                    foreach (var k in Field(group, "Keys").Children)
                    {
                        var key = new SequencePointKey(Field(k, "Time").Value.ToFloat(), Point(k, "Value"));
                        if (mode == SequenceFloatMode.Quadratic)
                            key = key with { Forward = Point(k, "Forward"), Backward = Point(k, "Backward") };
                        if (mode == SequenceFloatMode.Tbc)
                        {
                            var tbc = Point(k, "TBC");
                            key = key with { Tension = tbc.X, Bias = tbc.Y, Continuity = tbc.Z };
                        }
                        keys.Add(key);
                    }
                    if (keys.Count != count) throw new InvalidDataException("Missing position keys.");
                }
            }
            result.Add(new(model.IndexOf(source), controller == null ? -1 : model.IndexOf(controller),
                NifBlend.Resolve(model, controller, slot, "NiBlendPoint3Interpolator"),
                checked((byte)model.GetUInt(slot, "Priority")), Point(source, "Value"), mode, [.. keys]));
        }
        return [.. result];
    }

    internal SequencePoint Create() => new(Pose, Mode, Keys);
    internal object Stream(int sequence) => new
    {
        sequence, Block, Blend, Priority, mode = (int)Mode, pose = Triple(Pose), keys = Keys.Select(RawKey)
    };
    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
    private static int[] Triple(Vector3 v) => [Bits(v.X), Bits(v.Y), Bits(v.Z)];
    private int[] RawKey(SequencePointKey k) => Mode switch
    {
        SequenceFloatMode.Quadratic => [Bits(k.Time), .. Triple(k.Value), .. Triple(k.Forward), .. Triple(k.Backward)],
        SequenceFloatMode.Tbc => [Bits(k.Time), .. Triple(k.Value), Bits(k.Tension), Bits(k.Bias), Bits(k.Continuity)],
        _ => [Bits(k.Time), .. Triple(k.Value)]
    };

    internal object Probe(string path, int sequence, float start, float end)
    {
        var curve = Create();
        float middle = start + (end - start) * .5f;
        float key = Keys.Length > 0 ? Keys[Keys.Length / 2].Time : middle;
        float[] times = [start, start - .125f, middle, middle, end, end + .125f, end + .25f,
            key, MathF.BitIncrement(key), key, start, end];
        var samples = times.Select(time =>
        {
            var value = curve.Sample(time);
            return new { time = Bits(time), valid = value.HasValue, value = Triple(curve.Value),
                last = Bits(curve.LastTime), curve.Index };
        }).ToArray();
        return new { path, sequence, Block, Controller, Blend, Priority, mode = (int)Mode, pose = Triple(Pose),
            keys = Keys.Select(RawKey), samples };
    }
}
