using HKSK.Simulation;
using NIFSharp;

/// <summary>Bind the root manager's palette to an existing multi-target controller.</summary>
internal sealed class NifTransformWrites
{
    private readonly Dictionary<int, SequenceTransformBlock[]> blocks = [];
    private readonly Dictionary<int, SceneLocal> locals = [];
    private readonly Dictionary<int, SequenceObjectFlags> flags = [];
    private readonly SequenceTransformController controller;
    private readonly int id;
    private readonly NifControllerFlags control;
    private readonly List<object> visits = [];
    internal object Source { get; }

    // EE05FE -> EDFAE0 reads nine consecutive words. SceneLocal uses the
    // transposed row-vector convention shared with SceneBones.
    internal static int[] Raw(SceneLocal local)
    {
        var m = local.Rigid;
        float[] values = [m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, m.M13, m.M23, m.M33,
            m.M41, m.M42, m.M43, local.Scale];
        return Array.ConvertAll(values, BitConverter.SingleToInt32Bits);
    }

    internal static SceneLocal ReadLocal(NifModel model, NifItem node)
    {
        var saved = model.GetTransform(node);
        var rigid = new NIFSharp.NifTransform(saved.Translation, saved.Rotation, 1).ToMatrix();
        return new(rigid, saved.Scale);
    }

    internal SceneLocal Resolve(int index, SceneLocal saved) => locals.GetValueOrDefault(index, saved);

    internal NifTransformWrites(NifModel model, NifScene scene, NifItem multi)
    {
        var manager = model.Blocks[scene.Manager!.Value];
        if (model.GetUInt(manager, "Cumulative") != 0)
            throw new NotSupportedException("Cumulative transform managers need root motion.");
        var palette = model.GetRef(manager, "Object Palette")
            ?? throw new InvalidDataException("Missing transform palette.");
        var entries = model.FindItem(palette, "Objs")?.Children
            ?? throw new InvalidDataException("Missing object palette entries.");
        Dictionary<string, int> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in entries)
        {
            if (model.GetRef(item, "AV Object") is not { } target) continue;
            string key = model.GetString(item, "Name");
            int index = model.IndexOf(target);
            if (names.TryGetValue(key, out int other) && other != index)
                throw new NotSupportedException($"Ambiguous palette entry '{key}'.");
            names[key] = index;
        }
        id = model.IndexOf(multi);
        control = (NifControllerFlags)checked((ushort)model.GetUInt(multi, "Flags"));
        var targets = model.FindItem(multi, "Extra Targets")?.Children.Select(t =>
            model.GetBlock(t) is { } b ? (int?)model.IndexOf(b) : null).ToArray()
            ?? throw new InvalidDataException("Missing transform target array.");
        controller = new(targets);
        void Local(int index)
        {
            if (locals.ContainsKey(index)) return;
            var node = model.Blocks[index];
            locals.Add(index, ReadLocal(model, node));
            flags[index] = SequenceVisibility.FromSaved((SequenceObjectFlags)model.GetUInt(node, "Flags")).Flags;
        }
        foreach (var target in targets)
            if (target is int index) Local(index);

        List<object> streams = [];
        Dictionary<int, ISequenceTransformSource> sources = [];
        List<object> curves = [];
        foreach (var entry in scene.Controllers)
        {
            List<SequenceTransformBlock> attached = [];
            var slots = model.FindItem(model.Blocks[entry.Block], "Controlled Blocks")?.Children
                ?? throw new InvalidDataException("Missing controlled blocks.");
            foreach (var slot in slots)
            {
                if (model.GetString(slot, "Controller Type") != "NiTransformController") continue;
                var input = model.GetRef(slot, "Interpolator");
                if (input?.Name is not ("NiTransformInterpolator" or "NiPathInterpolator") || model.GetRef(slot, "Controller") != multi)
                    throw new NotSupportedException($"Unsupported transform source: {input?.Name}.");
                int block = model.IndexOf(input);
                var name = model.GetString(slot, "Node Name");
                byte priority = checked((byte)model.GetUInt(slot, "Priority"));
                int? selected = null;
                if (names.TryGetValue(name, out int target))
                {
                    Local(target);
                    selected = controller.Bind(target);
                    flags[target] |= SequenceObjectFlags.TransformTarget;
                    if (!sources.TryGetValue(block, out var curve))
                    {
                        var reader = new NifTransform(model, input);
                        if (input.Name == "NiPathInterpolator")
                        {
                            var path = reader.ReadPath();
                            curves.Add(path.Stream);
                            curve = path.Sampler;
                        }
                        else
                        {
                            var data = reader.Read();
                            curves.Add(new { block, data.Pose, data.Words });
                            curve = data.Sampler;
                        }
                        sources.Add(block, curve);
                    }
                    attached.Add(new(controller.Blend(selected.Value), curve, priority));
                }
                streams.Add(new { sequence = entry.Block, block, name, priority, selected });
            }
            blocks.Add(entry.Block, [.. attached]);
        }
        Source = new { controller = id, flags = (ushort)control, targets, streams,
            palette = names.Where(p => locals.ContainsKey(p.Value)).ToDictionary(),
            objects = locals.Select(p => new { id = p.Key, local = Raw(p.Value) }).ToArray(),
            curves };
    }

    internal SequenceTransformBlock[] Blocks(int sequence) => blocks[sequence];

    internal void Apply(int current)
    {
        if (current != id || (control & NifControllerFlags.Active) == 0) return;
        controller.Update(index => flags[index], locals, (slot, target, value) =>
        {
            visits.Add(new { slot, target, inputs = controller.InputCount(slot),
                value = value is { } v ? NifTransform.Raw(v) : null, local = Raw(locals[target]) });
        });
    }

    internal object Finish(int frame)
    {
        var row = new { frame, visits = visits.ToArray() };
        visits.Clear();
        return row;
    }
}
