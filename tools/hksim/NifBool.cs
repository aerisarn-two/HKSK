using HKSK.Simulation;
using NIFSharp;

internal sealed record NifBool(int Block, int Controller, int? Blend, byte Priority,
    SequenceBoolMode Mode, bool? Pose, SequenceBoolKey[] Keys)
{
    internal static NifBool[] Read(NifModel model, NifItem sequence)
    {
        NifItem Field(NifItem parent, string name) => model.FindItem(parent, name)
            ?? throw new InvalidDataException($"Missing {parent.Name}.{name}.");
        List<NifBool> result = [];
        foreach (var slot in Field(sequence, "Controlled Blocks").Children)
        {
            if (model.GetRef(slot, "Interpolator") is not
                { Name: "NiBoolInterpolator" or "NiBoolTimelineInterpolator" } source) continue;
            var mode = source.Name == "NiBoolInterpolator" ? SequenceBoolMode.Step : SequenceBoolMode.Timeline;
            var controller = model.GetRef(slot, "Controller");
            var blend = NifBlend.Resolve(model, controller, slot, "NiBlendBoolInterpolator");
            bool? pose = Field(source, "Value").Value.ToUInt() switch { 0 => false, 2 => null, _ => true };
            SequenceBoolKey[] keys = [];
            if (model.GetRef(source, "Data") is { } data)
            {
                var group = Field(data, "Data");
                uint count = model.GetUInt(group, "Num Keys");
                if (count > 0)
                {
                    if (model.GetUInt(group, "Interpolation") != (uint)SequenceFloatMode.Step)
                        throw new NotSupportedException("Expected step NiBoolData.");
                    keys = Field(group, "Keys").Children.Select(k => new SequenceBoolKey(
                        Field(k, "Time").Value.ToFloat(), Field(k, "Value").Value.ToBool())).ToArray();
                    if (keys.Length != count) throw new InvalidDataException("Missing boolean keys.");
                }
            }
            result.Add(new(model.IndexOf(source), controller == null ? -1 : model.IndexOf(controller),
                blend, checked((byte)model.GetUInt(slot, "Priority")), mode, pose, keys));
        }
        return [.. result];
    }

    internal SequenceBool Create() => new(Pose, Mode, Keys);

    internal object Probe(string path, int sequence, float start, float end)
    {
        var curve = Create();
        float middle = start + (end - start) * .5f;
        float key = Keys.Length > 0 ? Keys[Keys.Length / 2].Time : middle;
        float[] times = [start, end + .125f, end + .125f, start - .125f, middle, key,
            MathF.BitIncrement(key), key, end, start, end, middle];
        var samples = times.Select(time =>
        {
            var value = curve.Sample(time);
            return new { time, value, curve.LastTime, curve.Index, curve.PreviousIndex, curve.PreviousRaw };
        }).ToArray();
        return new { path, sequence, Block, Controller, Blend, Priority, Mode, Pose, Keys, samples };
    }
}
