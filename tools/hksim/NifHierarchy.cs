using HKSK.Simulation;
using NIFSharp;
using Kind = HKSK.Simulation.SequenceObjectKind;
using Update = HKSK.Simulation.SequenceUpdateFlags;

internal sealed class NifHierarchy
{
    private sealed record Source(int Id, string Type, uint Flags, int[] Controllers,
        int?[] Children, int? Shader, int? Alpha);
    private readonly Dictionary<int, Source> sources = [];
    private readonly List<int> avObjects = [];
    private readonly Dictionary<int, SequenceVisibility> fadeParents = [];
    private readonly SequenceObject root;
    internal SequenceObject Root => root;

    internal NifHierarchy(NifModel model)
    {
        Dictionary<int, SequenceObject> objects = [];
        SequenceObject Read(NifItem block, int depth, SequenceVisibility? fade = null)
        {
            int id = model.IndexOf(block);
            if (depth > 512) throw new InvalidDataException("Excessive NIF scene depth.");
            if (objects.TryGetValue(id, out var previous))
            {
                if (previous.Kind != Kind.Property) throw new InvalidDataException($"Shared NiAVObject {id}.");
                return previous;
            }
            if (sources.ContainsKey(id)) throw new InvalidDataException($"Cyclic scene at block {id}.");
            var kind = block.Name switch
            {
                "NiNode" or "NiBillboardNode" or "BSFadeNode" or "BSValueNode" or "BSBlastNode" or "BSOrderedNode" => Kind.Node,
                "BSDamageStage" => Kind.DamageStage,
                "NiCamera" => Kind.Leaf,
                "BSTriShape" or "NiTriShape" or "BSSubIndexTriShape" or "BSDynamicTriShape" => Kind.Geometry,
                "NiParticleSystem" or "BSStripParticleSystem" => Kind.Particle,
                "NiAlphaProperty" or "BSLightingShaderProperty" or "BSEffectShaderProperty" => Kind.Property,
                _ => throw new NotSupportedException($"Unknown scene dispatch for {block.Name}.")
            };
            int? Link(NifItem? target) => target == null ? null : model.IndexOf(target);
            var chain = new List<int>();
            HashSet<NifItem> seen = [];
            for (var c = model.GetRef(block, "Controller"); c != null; c = model.GetRef(c, "Next Controller"))
            {
                if (!seen.Add(c)) throw new InvalidDataException($"Cyclic controller chain on block {id}.");
                chain.Add(model.IndexOf(c));
            }
            int?[] children = model.FindItem(block, "Children")?.Children.Select(c => Link(model.GetBlock(c))).ToArray() ?? [];
            var source = new Source(id, block.Name, model.GetUInt(block, "Flags"), [.. chain], children,
                Link(model.GetRef(block, "Shader Property")), Link(model.GetRef(block, "Alpha Property")));
            sources.Add(id, source);
            if (kind != Kind.Property) avObjects.Add(id);
            var flags = (SequenceObjectFlags)source.Flags;
            if (block.Name == "BSOrderedNode")
            {
                // 157030B replaces bit 13 from the saved enable byte and radius.
                var b = model.FindItem(block, "Alpha Sort Bound")!.Value.Get<NifVector4>();
                flags = model.GetUInt(block, "Static Bound") != 0 && b.W != 0
                    ? flags | SequenceObjectFlags.StaticBound : flags & ~SequenceObjectFlags.StaticBound;
            }
            var visibility = SequenceVisibility.FromSaved(flags);
            if (block.Name == "BSFadeNode") fade = visibility;
            if (kind == Kind.Particle && fade != null) fadeParents.Add(id, fade);
            SequenceObject? Resolve(int? key) => key is int k ? Read(model.Blocks[k], depth + 1, fade) : null;
            var node = new SequenceObject(id, kind, visibility,
                source.Controllers, children.Select(Resolve).ToArray(), Resolve(source.Shader), Resolve(source.Alpha));
            objects.Add(id, node);
            return node;
        }
        root = Read(model.GetRefArray(model.Footer, "Roots").Single(), 0);
    }

    internal object SourceData => new { root = root.Id, objects = sources.Values };
    internal IReadOnlyList<int> AvObjects => avObjects;
    internal bool HasShader(int id) => sources[id].Shader != null;
    internal SequenceHierarchy Create() => new(root);

    internal HashSet<int> Attached() => sources.Values.SelectMany(o => o.Controllers).ToHashSet();
    internal void MarkParticleBoundTransition(int id) => fadeParents.GetValueOrDefault(id)?.MarkParticleBoundTransition();

    internal object Probe(string path)
    {
        object Run(Update input)
        {
            List<int> calls = [];
            List<int[]> entries = [];
            var output = new SequenceHierarchy(root).Update(input,
                (SequenceObject owner, int id, ref Update flags) => calls.Add(id),
                (node, culled) => entries.Add([node.Id, culled ? 1 : 0]));
            return new { input = (uint)input, output = (uint)output, entries, calls };
        }
        return new { path, root = root.Id, objects = sources.Values, steps = new[]
        {
            Run(Update.None), Run(Update.Controllers), Run(Update.Controllers | Update.DeferParticles),
            Run(Update.DeferParticles)
        } };
    }
}
