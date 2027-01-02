using HKSK.Havok;
using HKSK.Simulation;
using NIFSharp;

/// <summary>Bind the project and controller manager attached to one SE scene root.</summary>
internal sealed record NifScene(string Project, int? Manager, NifScene.Entry[] Controllers)
{
    internal sealed record Entry(int Block, string Name, SequenceReplay.Controller Data);
    private static readonly Lazy<NifXmlDatabase> Schema = new(NifXmlDatabase.LoadEmbedded);
    private enum Cycle : uint { Loop, Reverse, Clamp }

    internal static NifScene Load(string path) => Read(NifModel.Load(path, Schema.Value));

    private static NifScene Read(NifModel model)
    {
        if (model.Version != 0x14020007 || model.BSVersion is not (83 or 100))
            throw new NotSupportedException($"Expected a Skyrim NIF, got {model.Version:X8}/{model.BSVersion}.");
        var root = model.GetRefArray(model.Footer, "Roots").Single();
        var extra = model.GetRefArray(root, "Extra Data List").SingleOrDefault(b => b.Name == "BSBehaviorGraphExtraData")
            ?? throw new InvalidDataException("No behavior project on the scene root.");
        string project = model.GetString(extra, "Behaviour Graph File");
        if (string.IsNullOrWhiteSpace(project)) throw new InvalidDataException("Empty behavior project path.");
        // EEB7A0 follows the controller chain, not every manager in the file.
        HashSet<NifItem> seen = [];
        var manager = model.GetRef(root, "Controller");
        while (manager != null && !model.BlockInherits(manager, "NiControllerManager"))
        {
            if (!seen.Add(manager)) throw new InvalidDataException("Cyclic NiTimeController chain.");
            manager = model.GetRef(manager, "Next Controller");
        }
        if (manager == null) return new(project, null, []);

        float Number(NifItem block, string field) => model.FindItem(block, field)?.Value.ToFloat()
            ?? throw new InvalidDataException($"Missing {block.Name}.{field}.");
        List<Entry> controllers = [];
        HashSet<NifItem> linked = [];
        foreach (var sequence in model.GetRefArray(manager, "Controller Sequences"))
        {
            if (!linked.Add(sequence)) continue;
            if (!model.BlockInherits(sequence, "NiControllerSequence") || model.GetRef(sequence, "Manager") != manager)
                throw new InvalidDataException($"Invalid controller sequence at block {model.IndexOf(sequence)}.");
            var cycle = (Cycle)model.GetUInt(sequence, "Cycle Type");
            if (!Enum.IsDefined(cycle)) throw new InvalidDataException($"Unknown cycle type {cycle}.");
            var keys = model.GetRef(sequence, "Text Keys");
            SequenceTextKey[] text = keys == null ? [] : model.FindItem(keys, "Text Keys")?.Children
                .Select(k => new SequenceTextKey(Number(k, "Time"), model.GetString(k, "Value"))).ToArray()
                ?? throw new InvalidDataException("Missing NiTextKeyExtraData array.");
            controllers.Add(new(model.IndexOf(sequence), model.GetName(sequence),
                new(Number(sequence, "Stop Time"), Number(sequence, "Start Time"),
                    Number(sequence, "Frequency"), cycle == Cycle.Loop, text)));
        }
        return new(project, model.IndexOf(manager), [.. controllers]);
    }

    internal object Play(string meshes, SequenceReplay.Plan plan, SequenceReplay.Summary? summary = null)
    {
        if (plan.Controllers != null) throw new InvalidDataException("The NIF supplies the controllers.");
        string? path = HavokPath.Resolve(meshes, Project);
        if (path == null && HavokPath.Resolve(meshes, Path.ChangeExtension(Project, ".hkt")) != null)
            throw new NotSupportedException($"Missing {Project}; only an HKT tagfile was found.");
        if (path == null) throw new FileNotFoundException($"Missing project: {Project}.");
        return SequenceReplay.Run(path, plan, this, summary);
    }

    internal static object Probe(string meshes, string directory)
    {
        const int frames = 30;
        List<object> scenes = [];
        int complete = 0;
        foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .Where(p => p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.AsSpan().IndexOf("BSBehaviorGraphExtraData"u8) < 0 ||
                bytes.AsSpan().IndexOf("NiControllerManager"u8) < 0) continue;
            NifScene? scene = null;
            SequenceReplay.Summary summary = new();
            string? error = null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                scene = Read(NifModel.Load(stream, Schema.Value));
                scene.Play(meshes, new(frames), summary);
                complete++;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                error = ex.Message;
            }
            scenes.Add(new { path = Path.GetRelativePath(directory, path), scene?.Project, scene?.Manager,
                controllers = scene?.Controllers.Length, keys = scene?.Controllers.Sum(c => c.Data.Keys!.Length),
                summary, error });
        }
        if (scenes.Count == 0) throw new InvalidDataException("No NIFs with behavior and manager blocks found.");
        return new { scope = "SE NIF controller clocks, text keys and object HKX startup; no target interpolation",
            fullGraph = false, nativeComparison = false, frames, hz = 30, complete, scenes };
    }
}
