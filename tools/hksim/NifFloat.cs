using HKSK.Simulation;
using NIFSharp;

/// <summary>One controlled block. The interpolator is upstream of the
/// target controller's blend slots, priorities and scene update.</summary>
internal sealed record NifFloat(int Block, int Controller, string Target, float Pose,
    SequenceFloatMode Mode, SequenceFloatKey[] Keys)
{
    internal static NifFloat[] Read(NifModel model, NifItem sequence)
    {
        NifItem Field(NifItem parent, string name) => model.FindItem(parent, name)
            ?? throw new InvalidDataException($"Missing {parent.Name}.{name}.");
        float F(NifItem parent, string name) => Field(parent, name).Value.ToFloat();
        List<NifFloat> result = [];
        foreach (var slot in Field(sequence, "Controlled Blocks").Children)
        {
            if (model.GetRef(slot, "Interpolator") is not { Name: "NiFloatInterpolator" } source) continue;
            var controller = model.GetRef(slot, "Controller");
            var mode = SequenceFloatMode.Pose;
            List<SequenceFloatKey> keys = [];
            if (model.GetRef(source, "Data") is { } data)
            {
                var group = Field(data, "Data");
                if (model.GetUInt(group, "Num Keys") != 0)
                {
                    mode = (SequenceFloatMode)model.GetUInt(group, "Interpolation");
                    foreach (var k in Field(group, "Keys").Children)
                    {
                        var key = new SequenceFloatKey(F(k, "Time"), F(k, "Value"));
                        if (mode == SequenceFloatMode.Quadratic)
                            key = key with { Forward = F(k, "Forward"), Backward = F(k, "Backward") };
                        if (mode == SequenceFloatMode.Tbc)
                        {
                            var tbc = Field(k, "TBC").Value.Get<NifVector3>();
                            key = key with { Tension = tbc.X, Bias = tbc.Y, Continuity = tbc.Z };
                        }
                        keys.Add(key);
                    }
                    if (keys.Count != model.GetUInt(group, "Num Keys")) throw new InvalidDataException("Missing scalar keys.");
                }
            }
            result.Add(new(model.IndexOf(source), controller == null ? -1 : model.IndexOf(controller),
                model.GetString(slot, "Node Name"), F(source, "Value"), mode, [.. keys]));
        }
        return [.. result];
    }

    internal SequenceFloat Create() => new(Pose, Mode, Keys);

    internal object Probe(string path, int sequence, float start, float end)
    {
        var curve = Create();
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        float middle = start + (end - start) * .5f;
        float key = Keys.Length > 0 ? Keys[Keys.Length / 2].Time : middle;
        float[] times = [start, start - .125f, middle, middle, end, end + .125f, key, start, key, end];
        var samples = times.Select(time =>
        {
            var value = curve.Sample(time);
            return new { time = Bits(time), valid = value.HasValue, value = Bits(curve.Value),
                last = Bits(curve.LastTime), curve.Index };
        }).ToArray();
        return new { path, sequence, Block, mode = (int)Mode, pose = Bits(Pose), keys = Keys.Select(k =>
        {
            float[] fields = Mode switch
            {
                SequenceFloatMode.Quadratic => [k.Time, k.Value, k.Forward, k.Backward],
                SequenceFloatMode.Tbc => [k.Time, k.Value, k.Tension, k.Bias, k.Continuity],
                _ => [k.Time, k.Value]
            };
            return fields.Select(Bits);
        }), samples };
    }
}
