using System.Numerics;
using System.Text;
using System.Xml.Linq;
using HKFBX.Model;
using HKSK.Simulation;
using HKX2;

// Narrow reader for the original HBT 6.6 SyncPointTest. The sample actually
// ships a Havok 5.5 character and 4.0 animations. Neither is Skyrim format.
internal sealed class LegacySample
{
    private readonly XElement[] items;
    private readonly string folder;
    public Skeleton Rig { get; }
    public int Capacity { get; }
    public Fade Effect { get; }

    public LegacySample(string path)
    {
        folder = path;
        var doc = XDocument.Load(Path.Combine(path, "Behaviors", "6.0_SyncPointTest.hkb"));
        items = doc.Root!.Elements("HBT_ITEM").ToArray();
        Rig = new Pack(Path.Combine(path, "Characters", "Swat_Hi.hkx"), "Havok-5.5.0-r1").Rig();
        Capacity = (int)Item("Top Node").Element("MaxSimultaneousTransitions")!;
        // All four edges in this fixture must actually use the same effect.
        Effect = items.Where(x => (string?)x.Attribute("type") == "HavokTools.hkTransition")
            .Select(x =>
            {
                string name = Ref(x, "hkCustomTransitionEffect");
                var args = Item(name).Element("ParameterList")!;
                var fields = args.Element("Names")!.Elements().Zip(args.Element("Values")!.Elements())
                    .ToDictionary(p => p.First.Value, p => p.Second);
                if (fields["m_flags"].Value != "FLAG_SYNC" || fields["m_endMode"].Value != "END_MODE_NONE")
                    throw new InvalidDataException(name);
                return new Fade((double)fields["m_duration"], Timing.Markers,
                    Enum.Parse<BlendCurve>(fields["m_blendCurve"].Value));
            }).Distinct().Single();
    }

    private XElement Item(string name) =>
        items.Single(x => (string?)x.Attribute("name") == name).Elements().Single();

    private static string Ref(XElement item, string type) => item.Descendants("string")
        .Single(x => x.Value.Contains($":HavokTools.{type}:")).Value.Split(':')[2];

    public MotionClip Read(string name)
    {
        var clip = Item(name);
        string file = Ref(clip, "hkAnimation");
        if (file != Path.GetFileName(file) || (string?)clip.Element("PlaybackMode") != "Looping")
            throw new InvalidDataException(name);
        var anim = new Pack(Path.Combine(folder, "Animations", file), "Havok-4.0.0-r1").Animation();
        var trigger = Item(Ref(clip, "hkEventTrigger"));
        string tag = Ref(trigger, "hkEvent");
        var ev = Item(tag);
        double t = (double)trigger.Element("Time")!;
        if (!(bool)ev.Element("SyncPoint")! || (bool)trigger.Element("UseRelativeToEnd")!)
            throw new InvalidDataException(tag);
        return new(name, Rig, anim, rate: (double)clip.Element("PlaybackSpeedMultiplier")!,
            points: [new(tag, t)], cues: (bool)ev.Element("Silent")! ? [] : [new(tag, t)]);
    }

    private sealed class Pack
    {
        private readonly byte[] data;
        private readonly Dictionary<int, int> fixups = [];
        private readonly Dictionary<int, string> types = [];

        public Pack(string path, string version)
        {
            byte[] b = File.ReadAllBytes(path);
            int Word(int i) => BitConverter.ToInt32(b, i);
            if (!BitConverter.IsLittleEndian || BitConverter.ToUInt32(b) != 0x57e0e057 ||
                Word(16) != 0x01000104 || Word(20) != 3 || Text(b, 40) != version)
                throw new InvalidDataException(path);
            int section = Word(24), header = 64 + 48 * section;
            if (Text(b, header) != "__data__" || Text(b, 64) != "__classnames__")
                throw new InvalidDataException(path);
            int start = Word(header + 20), names = Word(84);
            int local = Word(header + 24), global = Word(header + 28);
            int objects = Word(header + 32), end = Word(header + 36);
            data = b[start..checked(start + local)];
            for (int p = local; p + 8 <= global && Word(start + p) >= 0; p += 8)
                fixups.Add(Word(start + p), Word(start + p + 4));
            for (int p = global; p + 12 <= objects && Word(start + p) >= 0; p += 12)
                if (Word(start + p + 4) == section)
                    fixups.Add(Word(start + p), Word(start + p + 8));
            for (int p = objects; p + 12 <= end && Word(start + p) >= 0; p += 12)
                types.Add(Word(start + p), Text(b, checked(names + Word(start + p + 8))));
        }

        private static string Text(byte[] b, int i) =>
            Encoding.ASCII.GetString(b, i, Array.IndexOf(b, (byte)0, i) - i);
        private int Object(string name) => types.Single(p => p.Value == name).Key;
        private int Int(int i) => BitConverter.ToInt32(data, i);
        private float F(int i) => BitConverter.ToSingle(data, i);
        private Vector3 V(int i) => new(F(i), F(i + 4), F(i + 8));
        private BoneTransform Transform(int i) =>
            new(V(i), new Quaternion(V(i + 16), F(i + 28)), V(i + 32));

        public Skeleton Rig()
        {
            int s = Object("hkaSkeleton"), count = Int(s + 16);
            if (count != 52 || Int(s + 8) != count || Int(s + 24) != count)
                throw new InvalidDataException("Expected Swat_Hi skeleton.");
            var bones = new Bone[count];
            for (int i = 0; i < count; i++)
            {
                string name = Text(data, fixups[fixups[fixups[s + 12] + 4 * i]]);
                bones[i] = new(name, BitConverter.ToInt16(data, fixups[s + 4] + 2 * i),
                    Transform(fixups[s + 20] + 48 * i));
            }
            return new() { Name = Text(data, fixups[s]), Bones = bones };
        }

        public SampledAnimation Animation()
        {
            int a = Object("hkInterleavedSkeletalAnimation"), bind = Object("hkAnimationBinding");
            int tracks = Int(a + 12), count = Int(a + 32);
            float duration = F(a + 8);
            if (tracks != 52 || Int(bind + 8) != tracks || fixups[bind] != a ||
                count < tracks * 2 || count % tracks != 0 || count > data.Length / 48)
                throw new InvalidDataException("Invalid legacy track table.");
            int frames = count / tracks;
            int r = Object("hkDefaultAnimatedReferenceFrame"), keys = Int(r + 56);
            if (fixups[a + 16] != r || F(r + 48) != duration || V(r + 16) != Vector3.UnitZ ||
                keys < 2 || keys > data.Length / 16)
                throw new InvalidDataException("Unsupported extracted motion.");
            var translations = new TranslationKey[keys];
            var rotations = new RotationKey[keys];
            for (int i = 0; i < keys; i++)
            {
                int p = fixups[r + 52] + 16 * i;
                float t = duration * i / (keys - 1);
                translations[i] = new(t, V(p));
                rotations[i] = new(t, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, F(p + 12)));
            }
            return new()
            {
                TrackCount = tracks, FrameCount = frames, Duration = duration, FrameDuration = duration / (frames - 1),
                TrackToBone = Enumerable.Range(0, tracks).Select(i => BitConverter.ToInt16(data, fixups[bind + 4] + i * 2)).ToArray(),
                Transforms = Enumerable.Range(0, count).Select(i => Transform(fixups[a + 28] + 48 * i)).ToArray(),
                RootMotion = new() { Duration = duration, Translations = translations, Rotations = rotations }
            };
        }
    }
}
