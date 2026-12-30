using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using HKFBX.Model;
using HKSK.Simulation;

// Pre-graph input: a rig and named dense transforms with separate root curves.
internal sealed class MotionBank
{
    private sealed record Entry(bool Loop, string Sha256);
    private sealed record Index(string[] Bones, int[] Parents, float[][] Reference, Dictionary<string, Entry> Clips);
    private sealed record Keys(float Duration, float[][] Motion, float[][][] Frames);
    private readonly string folder;
    private readonly Index index;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public Skeleton Rig { get; }
    public string Digest { get; }
    public IEnumerable<string> Names => index.Clips.Keys;

    public MotionBank(string directory)
    {
        folder = directory;
        var data = File.ReadAllBytes(Path.Combine(folder, "bank.json"));
        Digest = Convert.ToHexStringLower(SHA256.HashData(data));
        index = JsonSerializer.Deserialize<Index>(data, Json)!;
        if (index.Bones.Length == 0 || index.Bones.Length != index.Parents.Length ||
            index.Reference.Length != index.Bones.Length || index.Bones.Distinct().Count() != index.Bones.Length ||
            index.Clips.Count == 0)
            throw new InvalidDataException("Invalid motion bank index.");
        Rig = new Skeleton
        {
            Name = Path.GetFileName(folder),
            Bones = index.Bones.Select((n, i) => new Bone(n, index.Parents[i], Transform(index.Reference[i]))).ToArray()
        };
    }

    private static BoneTransform Transform(float[] v)
    {
        if (v.Length != 7 || !v.All(float.IsFinite)) throw new InvalidDataException("Expected XYZ and XYZW.");
        var q = new Quaternion(v[3], v[4], v[5], v[6]);
        if (Math.Abs(q.LengthSquared() - 1) > .001f) throw new InvalidDataException("Invalid rotation.");
        return new(new(v[0], v[1], v[2]), q, Vector3.One);
    }

    public MotionClip Read(string name)
    {
        if (!index.Clips.TryGetValue(name, out var entry) || name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new InvalidDataException($"Unknown bank clip: {name}.");
        var data = File.ReadAllBytes(Path.Combine(folder, "clips", name + ".json"));
        if (Convert.ToHexStringLower(SHA256.HashData(data)) != entry.Sha256)
            throw new InvalidDataException($"Changed bank clip: {name}.");
        var keys = JsonSerializer.Deserialize<Keys>(data, Json)!;
        int frames = keys.Frames.Length;
        if (frames < 2 || keys.Motion.Length != frames || keys.Frames.Any(f => f.Length != Rig.Count))
            throw new InvalidDataException($"Mismatched motion and pose keys: {name}.");
        float Time(int i) => i == frames - 1 ? keys.Duration : keys.Duration * i / (frames - 1);
        var motion = keys.Motion.Select(Transform).ToArray();
        return new MotionClip(name, Rig, new SampledAnimation
        {
            Duration = keys.Duration, FrameCount = frames, TrackCount = Rig.Count,
            FrameDuration = keys.Duration / (frames - 1),
            Transforms = keys.Frames.SelectMany(f => f.Select(Transform)).ToArray(),
            RootMotion = new()
            {
                Duration = keys.Duration,
                Translations = motion.Select((m, i) => new TranslationKey(Time(i), m.Translation)).ToArray(),
                Rotations = motion.Select((m, i) => new RotationKey(Time(i), m.Rotation)).ToArray()
            }
        }, entry.Loop);
    }
}
