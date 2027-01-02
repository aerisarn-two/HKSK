using HKSK.Simulation;
using NIFSharp;

internal static class NifBlend
{
    [Flags]
    private enum BlendFlags : byte { ManagerControlled = 1, HighestWeightOnly = 2 }

    // FFD7F0 searches the literal ID table at +20CFB80. The serialized
    // controller stores these nine references in FFD880 slot order.
    private static readonly Dictionary<string, string> LightningFields = new(StringComparer.Ordinal)
    {
        ["Generation"] = "Interpolator 1: Generation", ["Mutation"] = "Interpolator 2: Mutation",
        ["Subdivision"] = "Interpolator 3: Subdivision", ["NumBranches"] = "Interpolator 4: Num Branches",
        ["NumBranchesVar"] = "Interpolator 5: Num Branches Var", ["Length"] = "Interpolator 6: Length",
        ["LengthVar"] = "Interpolator 7: Length Var", ["Width"] = "Interpolator 8: Width",
        ["ArcOffset"] = "Interpolator 9: Arc Offset"
    };

    private static NifItem? TargetInterpolator(NifModel model, NifItem controller, NifItem slot)
    {
        string id = model.GetString(slot, "Interpolator ID");
        if (controller.Name == "BSProceduralLightningController")
            return LightningFields.TryGetValue(id, out string? field) ? model.GetRef(controller, field) : null;
        // F9B7A0 uses _stricmp; F9B800 returns the scalar member only
        // for BirthRate. EmitterActive points to a different interpolator.
        if (controller.Name == "NiPSysEmitterCtlr")
        {
            if (id.Equals("EmitterActive", StringComparison.OrdinalIgnoreCase))
                return model.GetRef(controller, "Visibility Interpolator");
            if (!id.Equals("BirthRate", StringComparison.OrdinalIgnoreCase)) return null;
        }
        return model.GetRef(controller, "Interpolator");
    }

    internal static int? Resolve(NifModel model, NifItem? controller, NifItem slot, string type)
    {
        if (controller == null || TargetInterpolator(model, controller, slot) is not { } target ||
            target.Name != type || (BlendFlags)model.GetUInt(target, "Flags") != BlendFlags.ManagerControlled ||
            model.FindItem(target, "Weight Threshold")?.Value.ToFloat() != 0) return null;
        return model.IndexOf(target);
    }
}

/// <summary>One controlled block. The interpolator is upstream of the
/// target controller's blend slots, priorities and scene update.</summary>
internal sealed record NifFloat(int Block, int Controller, string Target, float Pose,
    SequenceFloatMode Mode, SequenceFloatKey[] Keys, int? Blend = null, byte Priority = 0)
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
            int? blend = NifBlend.Resolve(model, controller, slot, "NiBlendFloatInterpolator");
            result.Add(new(model.IndexOf(source), controller == null ? -1 : model.IndexOf(controller),
                model.GetString(slot, "Node Name"), F(source, "Value"), mode, [.. keys], blend,
                checked((byte)model.GetUInt(slot, "Priority"))));
        }
        return [.. result];
    }

    internal SequenceFloat Create() => new(Pose, Mode, Keys);

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    internal object Stream(int sequence) => new
    {
        sequence, Block, Blend, Priority, mode = (int)Mode, pose = Bits(Pose), keys = RawKeys()
    };

    private IEnumerable<IEnumerable<int>> RawKeys() => Keys.Select(k =>
    {
        float[] fields = Mode switch
        {
            SequenceFloatMode.Quadratic => [k.Time, k.Value, k.Forward, k.Backward],
            SequenceFloatMode.Tbc => [k.Time, k.Value, k.Tension, k.Bias, k.Continuity],
            _ => [k.Time, k.Value]
        };
        return fields.Select(Bits);
    });

    internal object Probe(string path, int sequence, float start, float end)
    {
        var curve = Create();
        float middle = start + (end - start) * .5f;
        float key = Keys.Length > 0 ? Keys[Keys.Length / 2].Time : middle;
        float[] times = [start, start - .125f, middle, middle, end, end + .125f, key, start, key, end];
        var samples = times.Select(time =>
        {
            var value = curve.Sample(time);
            return new { time = Bits(time), valid = value.HasValue, value = Bits(curve.Value),
                last = Bits(curve.LastTime), curve.Index };
        }).ToArray();
        return new { path, sequence, Block, Controller, Blend, Priority, mode = (int)Mode, pose = Bits(Pose), keys = RawKeys(), samples };
    }
}
