using System.Numerics;
using System.Text.Json;
using HKSK.Simulation;

// Skin data is supplied by the caller. Keep the NIF reader, species, support
// groups and the decision about acceptable slip outside the simulation core.
internal sealed class Material
{
    private sealed record Skin(string[] Bones, float[][] Bind, float[][] Vertices);
    internal readonly record struct Influence(int Bone, Vector3 Point, float Weight);
    internal sealed record Point(int Vertex, Influence[] Influences)
    {
        public Vector3 Position(Matrix4x4[] model, Matrix4x4 root)
        {
            Vector3 p = default;
            foreach (var i in Influences)
                p += Vector3.Transform(i.Point, model[i.Bone]) * i.Weight;
            p = Vector3.Transform(p, root);
            if (!float.IsFinite(p.LengthSquared())) throw new InvalidDataException("Nonfinite skin.");
            return p;
        }
    }
    private readonly Dictionary<string, Point[]> groups = [];
    public float Contact { get; }
    public IReadOnlyDictionary<string, Point[]> Groups => groups;

    public Material(Surface surface, string[] bones)
    {
        var skin = JsonSerializer.Deserialize<Skin>(File.ReadAllText(surface.Path),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        if (!bones.SequenceEqual(skin.Bones) || skin.Bind.Length != bones.Length ||
            surface.Groups.Count == 0 || !float.IsFinite(surface.Contact))
            throw new InvalidDataException("Mismatched skin, empty supports or invalid height.");
        Contact = surface.Contact;
        var bind = skin.Bind.Select(m => m.Length == 16 && m.All(float.IsFinite) ?
            new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]) :
            throw new InvalidDataException("Invalid bind transform.")).ToArray();
        var points = skin.Vertices.Select((v, index) =>
        {
            if (v.Length != 11 || !v.All(float.IsFinite)) throw new InvalidDataException($"Vertex {index}");
            float sum = v[3] + v[4] + v[5] + v[6];
            if (Math.Abs(sum - 1) > .001f) throw new InvalidDataException($"Weight sum at {index}");
            var influences = new List<Influence>();
            for (int j = 0; j < 4; j++)
            {
                int id = (int)v[7 + j];
                float w = v[3 + j];
                if (id < 0 || id >= bind.Length || id != v[7 + j] || w < 0)
                    throw new InvalidDataException($"Invalid influence at {index}");
                if (w > 0) influences.Add(new(id, Vector3.Transform(new Vector3(v[0], v[1], v[2]), bind[id]), w / sum));
            }
            return new Point(index, influences.ToArray());
        }).ToArray();
        foreach (var (group, members) in surface.Groups)
        {
            var ids = members.Select(m => Array.IndexOf(bones, m)).ToHashSet();
            if (ids.Contains(-1)) throw new InvalidDataException($"Unknown bone in {group}");
            groups[group] = points.Where(p => p.Influences.Any(i => ids.Contains(i.Bone))).ToArray();
            if (groups[group].Length == 0) throw new InvalidDataException($"No vertices in {group}");
        }
    }
}

internal sealed class MaterialTrack(Material material)
{
    internal sealed class Support(int count)
    {
        public int Count => count;
        public float MinZ { get; set; } = float.PositiveInfinity;
        public int MinFrame { get; set; }
        public int LoadedSteps { get; set; }
        public Peak? Slip { get; set; }
        public int? Vertex { get; set; }
        internal Vector3[] Previous { get; } = new Vector3[count];
    }

    public Dictionary<string, Support> Results { get; } =
        material.Groups.ToDictionary(p => p.Key, p => new Support(p.Value.Length));

    private int? last;

    public void Add(Matrix4x4[] model, Matrix4x4 root, int frame)
    {
        if (last.HasValue && frame != last + 1) throw new InvalidDataException("Nonconsecutive frames.");
        foreach (var (group, vertices) in material.Groups)
        {
            var support = Results[group];
            bool loaded = false;
            for (int j = 0; j < vertices.Length; j++)
            {
                var vertex = vertices[j];
                var p = vertex.Position(model, root);
                if (p.Z < support.MinZ)
                {
                    support.MinZ = p.Z;
                    support.MinFrame = frame;
                }
                var prev = support.Previous[j];
                support.Previous[j] = p;
                if (!last.HasValue || p.Z >= material.Contact || prev.Z >= material.Contact) continue;
                loaded = true;
                float travel = new Vector2(p.X - prev.X, p.Y - prev.Y).Length();
                if (support.Slip == null || travel > support.Slip.Value.Value)
                {
                    support.Slip = new Peak(travel, frame);
                    support.Vertex = vertex.Vertex;
                }
            }
            if (loaded) support.LoadedSteps++;
        }
        last = frame;
    }

    private sealed record Captured(int Frame, float[][] World);
    private sealed record Capture(string[] Bones, Captured[] Frames);

    // Independent check of skin reconstruction with measured transforms.
    // Rebase all frames to one XY origin and the floor before converting to float.
    public static void Replay(Surface surface, JsonSerializerOptions json)
    {
        var capture = JsonSerializer.Deserialize<Capture>(Console.OpenStandardInput(), json)!;
        if (capture.Frames.Length < 2) throw new InvalidDataException("Expected at least two frames.");
        var track = new MaterialTrack(new Material(surface, capture.Bones));
        foreach (var frame in capture.Frames)
        {
            if (frame.World.Length != capture.Bones.Length) throw new InvalidDataException("Wrong bone count.");
            var world = frame.World.Select(m => m.Length == 12 && m.All(float.IsFinite)
                ? new Matrix4x4(m[0], m[1], m[2], 0, m[3], m[4], m[5], 0,
                    m[6], m[7], m[8], 0, m[9], m[10], m[11], 1)
                : throw new InvalidDataException("Invalid world transform.")).ToArray();
            track.Add(world, Matrix4x4.Identity, frame.Frame);
        }
        Console.WriteLine(JsonSerializer.Serialize(track.Results, json));
    }
}

internal sealed record Surface(string Path, float Contact, Dictionary<string, string[]> Groups);
