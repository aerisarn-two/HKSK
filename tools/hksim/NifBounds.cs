using HKSK.Simulation;
using NIFSharp;

/// <summary>Bind model spheres and live skin palettes; keep world bounds between visits.</summary>
internal sealed class NifBounds
{
    private readonly Dictionary<int, SequenceBound> current = [];
    private readonly Dictionary<int, SequenceBound> models = [];
    private readonly Dictionary<int, SequenceSkinBounds> skins = [];
    private readonly Func<int, SceneLocal> world;
    internal List<object> Source { get; } = [];
    internal SequenceBound Model(int id) => models[id];
    internal void SetParticleModel(int id, SequenceBound bound) => models[id] = bound;
    private readonly List<object> visits = [];
    private SequenceBound outer;

    internal static int[] Raw(SequenceBound b) =>
        [BitConverter.SingleToInt32Bits(b.Center.X), BitConverter.SingleToInt32Bits(b.Center.Y),
            BitConverter.SingleToInt32Bits(b.Center.Z), BitConverter.SingleToInt32Bits(b.Radius)];

    internal NifBounds(NifModel model, NifHierarchy hierarchy, NifWorld worlds)
    {
        world = worlds.Current;
        NifItem Field(NifItem o, string name) => model.FindItem(o, name)
            ?? throw new InvalidDataException($"Missing {o.Name}.{name}.");
        SequenceBound Sphere(NifItem source)
        {
            var sphere = Field(source, "Bounding Sphere");
            var center = Field(sphere, "Center").Value.Get<NifVector3>().ToNumerics();
            return new(center, Field(sphere, "Radius").Value.ToFloat());
        }
        foreach (int id in hierarchy.AvObjects) current.Add(id, default);
        int Target(NifItem node)
        {
            int id = model.IndexOf(node);
            return current.ContainsKey(id) ? id : throw new NotSupportedException($"External skin target {id}.");
        }
        foreach (int id in hierarchy.AvObjects)
        {
            var node = model.Blocks[id];
            if (node.Name == "BSOrderedNode")
            {
                var b = Field(node, "Alpha Sort Bound").Value.Get<NifVector4>();
                SequenceBound bound = new(new(b.X, b.Y, b.Z), b.W);
                bool enabled = model.GetUInt(node, "Static Bound") != 0;
                if (enabled && bound.Radius != 0) models.Add(id, bound);
                Source.Add(new { id, ordered = Raw(bound), enabled });
                continue;
            }
            if (node.Name is not ("BSTriShape" or "NiTriShape" or "BSSubIndexTriShape" or "BSDynamicTriShape"
                or "NiParticleSystem" or "BSStripParticleSystem")) continue;
            bool legacy = node.Name == "NiTriShape";
            var source = legacy ? model.GetRef(node, "Data") ?? throw new InvalidDataException("Missing geometry data.") : node;
            var saved = Sphere(source);
            if (!legacy && (float.IsNaN(saved.Center.X) || float.IsNaN(saved.Center.Y) ||
                float.IsNaN(saved.Center.Z) || float.IsNaN(saved.Radius))) saved = default;
            models.Add(id, saved);
            object? skin = null;
            if (model.GetRef(node, legacy ? "Skin Instance" : "Skin") is { } instance)
            {
                if (legacy || node.Name != "BSTriShape" || instance.Name is not ("NiSkinInstance" or "BSDismemberSkinInstance"))
                    throw new NotSupportedException($"Unsupported skin on {node.Name}.");
                var data = model.GetRef(instance, "Data") ?? throw new InvalidDataException("Missing skin data.");
                int root = Target(model.GetRef(instance, "Skeleton Root") ?? throw new InvalidDataException("Missing skin root."));
                var modelFromRoot = NifTransformWrites.ReadLocal(model, Field(data, "Skin Transform"));
                var links = Field(instance, "Bones").Children;
                var list = Field(data, "Bone List").Children;
                if (list.Count == 0 || links.Count != list.Count) throw new InvalidDataException("Invalid skin palette.");
                var bones = list.Select((b, i) => new SequenceBoneBound(
                    model.GetBlock(links[i]) is { } target ? Target(target) : null, Sphere(b))).ToArray();
                skins.Add(id, new(root, modelFromRoot, bones));
                skin = new { root, transform = NifTransformWrites.Raw(modelFromRoot),
                    bones = bones.Select(b => new { b.Target, sphere = Raw(b.Bound) }).ToArray() };
            }
            Source.Add(new { id, sphere = Raw(saved), skin });
        }
    }

    internal void Update(SequenceObject obj)
    {
        int id = obj.Id;
        var bound = current[id];
        int[]? skinModel = null;
        switch (obj.Kind)
        {
            case SequenceObjectKind.Node:
            case SequenceObjectKind.DamageStage:
                if (models.TryGetValue(id, out var ordered)) bound = ordered.Transform(world(id));
                else if ((obj.Visibility.Flags & SequenceObjectFlags.StaticBound) == 0)
                    bound = bound.Collect(obj.Children, child => current[child]);
                break;
            case SequenceObjectKind.Leaf:
                bound = bound with { Center = world(id).Rigid.Translation };
                break;
            case SequenceObjectKind.Geometry:
            case SequenceObjectKind.Particle:
                if (bound.Held(obj.Visibility)) break;
                var model = models[id];
                if (skins.TryGetValue(id, out var skin))
                {
                    model = skin.Model(world);
                    skinModel = Raw(model);
                }
                bound = bound.Geometry(world(id), model, obj.Visibility);
                break;
            default:
                throw new NotSupportedException($"Unsupported bound for {obj.Kind}.");
        }
        current[id] = bound;
        visits.Add(new { id, sphere = Raw(bound), skinModel,
            unchanged = (obj.Visibility.Flags & SequenceObjectFlags.BoundUnchanged) != 0 });
    }

    internal object Finish(int frame, SequenceObject? attachedRoot)
    {
        // EE0956 -> EE28E0 visits the external NiNode after the subtree.
        if (attachedRoot != null) outer = outer.Collect([attachedRoot], id => current[id]);
        var step = new { frame, parent = attachedRoot == null ? null : Raw(outer), visits = visits.ToArray() };
        visits.Clear();
        return step;
    }
}
