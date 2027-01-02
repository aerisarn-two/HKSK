using System.Numerics;
using HKSK.Simulation;
using static NifTransformWrites;
using static HKSK.Simulation.SequenceParticleModifier;

internal static class ParticleProbe
{
    internal static int[] Words(params float[] values) => Array.ConvertAll(values, BitConverter.SingleToInt32Bits);

    internal static IEnumerable<object> MeshChildren()
    {
        const ushort capacity = 83;
        SceneLocal initial = new(Matrix4x4.CreateRotationX(.17f), 1);
        SequenceBound node = new(new(1, -3, 5), 4), data = new(new(4, 1, 0), 2);
        foreach (short skip in new short[] { -1, 0, 1, 3, 7 })
        for (int mode = 0; mode < 4; mode++)
        {
            bool angles = (mode & 1) != 0, axes = (mode & 2) != 0;
            var mesh = new SequenceMeshParticles(capacity, skip, node, data);
            var children = Enumerable.Range(0, capacity).Select(_ => new SequenceMeshParticleChild(initial,
                new(SequenceObjectFlags.AppCulled | SequenceObjectFlags.UpdateTransform))).ToArray();
            List<object> frames = [];
            foreach (int count in new[] { 1, 19, 20, 40, 60, 83, 80, 83, 21, 2, 0, 1, 41, 63, 0 })
            {
                int frame = frames.Count;
                SceneLocal parent = new(Matrix4x4.CreateRotationY(frame * .31f), .71f + .01f * frame);
                var active = new SequenceParticle[count];
                SequenceBound model = new(new(.3f, -.2f, .8f), count == 1 ? 0 : .28f);
                for (int j = 0; j < count; j++)
                    active[j] = new(j, new(j * .17f, frame * -.5f, (j+frame)%9), default, .02f * (j-frame),
                        2, 0, null, j % 3 == 0 ? -.8f : .52f, .9f + j * .01f, null,
                        angles ? new(.41f * (j-frame), 0) : null, axes ? new(.29f, -.34f, j * .021f) : null);
                SequenceMeshParticles.Reveal(new ReadOnlySpan<SequenceMeshParticleChild?>(children, 0, count));
                List<object> outputs = [];
                SequenceMeshParticles.Update(active, children, (child, age, flags) =>
                {
                    var world = SequenceWorld.Compose(parent, child.Local);
                    child.WorldBound = child.WorldBound.Geometry(world, model, child.Visibility);
                    outputs.Add(new { local = Raw(child.Local), world = Raw(world), age, flags = (uint)flags,
                        visible = child.Visibility.Visible, sphere = NifBounds.Raw(child.WorldBound) });
                });
                var system = mesh.UpdateBound(active, children);
                frames.Add(new { parent = Raw(parent), model = NifBounds.Raw(model), rows = active.Select(Record), outputs,
                    mesh.Cursor, mesh.UpdateSkip, history = mesh.History.ToArray().Select(NifBounds.Raw),
                    system = NifBounds.Raw(system), data = NifBounds.Raw(mesh.DataBound), node = NifBounds.Raw(mesh.NodeBound) });
            }
            yield return new { capacity, skip, angles, axes, initial = Raw(initial), node = NifBounds.Raw(node),
                data = NifBounds.Raw(data), frames };
        }
    }

    internal static IEnumerable<object> MeshSamples()
    {
        var rng = new Random(0x3920);
        const float speed = -1.3f, variation = 8.7f;
        var settings = default(SequenceBirthSettings) with { Speed = speed, SpeedVariation = variation };
        foreach (var mode in Enum.GetValues<SequenceMeshEmission>())
        foreach (var velocity in Enum.GetValues<SequenceMeshVelocity>())
        for (int i = 0; i < 12; i++)
        {
            var axis = i % 4 == 0 ? Vector3.Zero : new Vector3(.73f, -2.13f, .29f);
            var matrix = Matrix4x4.CreateRotationZ(.092f * i);
            matrix.Translation = new(7, -2, i);
            SceneLocal system = new(matrix, .88f);
            List<SequenceMeshInstance> instances = [];
            List<object> entries = [];
            for (int j = 0; j <= i % 3; j++)
            {
                var m = Matrix4x4.CreateFromYawPitchRoll(.21f * j, .072f * i, -.14f);
                m.Translation = new(-5.4f, j * 2.5f, i - j);
                SceneLocal world = new(m, 1 + .17f * j);
                List<ushort> data = [];
                Vector3[] Pack(params Vector3[] values)
                {
                    float HalfWord(float x)
                    {
                        var h = (Half)x;
                        data.Add(BitConverter.HalfToUInt16Bits(h));
                        return (float)h;
                    }
                    return Array.ConvertAll(values, v => new Vector3(HalfWord(v.X), HalfWord(v.Y), HalfWord(v.Z)));
                }
                var positions = Pack(new(0, -1.1f, 4), new(1, .32f, 1e-6f), new(3, -7, .125f), new(-11, 0, 3));
                var normals = Pack(Vector3.UnitX, -Vector3.UnitX, i % 2 == 0 ? Vector3.Zero : new(.43f, .7f, -.2f),
                    new(-.74f, .63f, .6f));
                SequenceEmissionFace[] faces = [new(0, 1, 2), new(0, 2, 3), new(3, 1, 2)];
                foreach (var face in faces) data.AddRange([face.A, face.B, face.C]);
                instances.Add(new(new(positions, normals, faces), SequenceEmissionVolume.RelativeTo(system, world)));
                entries.Add(new { origin = j, flags = 0, world = Raw(world), data, vertices = positions.Length, triangles = faces.Length });
            }
            var source = new SequenceMeshSource([.. instances], mode, velocity, axis);
            List<object> samples = [];
            for (int j = 0; j < 32; j++)
            {
                List<int> draws = [];
                int Draw()
                {
                    int r = j switch { 0 => 0, 1 => short.MaxValue, _ => rng.Next(32768) };
                    draws.Add(r);
                    return r;
                }
                var v = new Vector3(i - .35f, 13.57f, j * .035f);
                var input = Words(v.X, v.Y, v.Z);
                var p = source.Place(settings, Draw, ref v);
                samples.Add(new { draws, input, output = Words(p.X, p.Y, p.Z, v.X, v.Y, v.Z) });
            }
            yield return new { i, system = Raw(system), speed, variation, samples,
                mesh = new { velocity = (int)velocity, mode = (int)mode, axis = Words(axis.X, axis.Y, axis.Z), entries } };
        }
    }

    internal static IEnumerable<object> RandomStreams()
    {
        foreach (uint seed in new uint[] { 0, 1, 0x85e2a41f, uint.MaxValue })
        {
            var random = new SceneRandom(seed);
            yield return new { seed, words = Enumerable.Range(0, 1874).Select(_ => random.NextWord()).ToArray() };
        }
    }

    internal static int[]? AtlasSettings(SequenceParticleAtlas? atlas) => atlas is { } a
        ? Words(a.Start, a.StartVariation, a.End, a.LoopStart, a.LoopVariation, a.Count, a.CountVariation) : null;

    internal static object GravitySettings(SequenceParticleGravity g) =>
        new { type = (int)g.Type, g.WorldAligned, values = Words(g.Axis.X, g.Axis.Y, g.Axis.Z,
            g.Decay, g.Strength, g.Turbulence, g.TurbulenceScale) };

    internal static int[] DragSettings(SequenceParticleDrag d) =>
        Words(d.Axis.X, d.Axis.Y, d.Axis.Z, d.Percentage, d.Range, d.Falloff);

    internal static int[] RecycleSettings(SequenceParticleRecycle r) =>
        Words(r.Offset.X, r.Offset.Y, r.Offset.Z, r.Extent.X, r.Extent.Y, r.Extent.Z);

    internal static object WindSettings(SequenceWind wind, Vector3 value) =>
        new { wind.Speed, wind.Angle, vector = Words(value.X, value.Y, value.Z) };

    internal static object BombSettings(SequenceParticleBomb b) => new { decay = (int)b.DecayType,
        symmetry = (int)b.Symmetry, values = Words(b.Axis.X, b.Axis.Y, b.Axis.Z, b.Decay, b.DeltaV) };

    internal static int[]? InheritSettings(SequenceInheritedVelocity? v) =>
        v == null ? null : Words(v.Chance, v.Multiplier, v.Variation);

    internal static int[]? InheritState(SequenceInheritedVelocity? v) => v == null ? null :
        Words(v.Position.X, v.Position.Y, v.Position.Z, v.Velocity.X, v.Velocity.Y, v.Velocity.Z, v.Time);

    internal static int[] Settings(SequenceBirthSettings s) =>
        Words(s.Speed, s.SpeedVariation, s.Declination, s.DeclinationVariation, s.PlanarAngle,
            s.PlanarVariation, s.Color.X, s.Color.Y, s.Color.Z, s.Color.W,
            s.Radius, s.RadiusVariation, s.LifeSpan, s.LifeVariation, s.RadiusScale);

    internal static object? RotationSettings(SequenceParticleRotation? rotation, SequenceParticleChannels channels) =>
        rotation is { } r ? new { r.RandomAxis, r.RandomSign, spin = channels.HasFlag(SequenceParticleChannels.Spin),
            axis = channels.HasFlag(SequenceParticleChannels.Axis),
            values = Words(r.Speed, r.SpeedVariation, r.Angle, r.AngleVariation, r.Axis.X, r.Axis.Y, r.Axis.Z) } : null;

    internal static object Record(SequenceParticle p)
    {
        var v = p.Velocity;
        return new { p.Index, position = Words(p.Position.X, p.Position.Y, p.Position.Z),
            info = Words(v.X, v.Y, v.Z, p.Age, p.LifeSpan, p.Born),
            spin = p.Spin is { } spin ? Words(spin.Angle, spin.Speed) : null,
            axis = p.Axis is { } axis ? Words(axis.X, axis.Y, axis.Z) : null,
            p.Atlas,
            color = p.Color is { } c ? Words(c.X, c.Y, c.Z, c.W) : null,
            radius = p.Radius is float r ? BitConverter.SingleToInt32Bits(r) : (int?)null, p.Size, p.Image };
    }

    internal static object[]? StripState(SequenceParticleSystem system)
    {
        if (system.StripSettings == null) return null;
        static int[] Section(SequenceStripSection s) => Words(s.Left.X, s.Left.Y, s.Left.Z, s.Right.X, s.Right.Y, s.Right.Z,
            s.Top.X, s.Top.Y, s.Top.Z, s.Bottom.X, s.Bottom.Y, s.Bottom.Z);
        static object Point(SequenceStripPoint p) => new
        {
            position = Words(p.Position.X, p.Position.Y, p.Position.Z),
            values = Words(p.Size, p.Radius, p.Time),
            color = p.Color is { } c ? Words(c.X, c.Y, c.Z, c.W) : null,
            axes = p.Section == null ? null : Words(p.Tangent.X, p.Tangent.Y, p.Tangent.Z, p.Up.X, p.Up.Y, p.Up.Z,
                p.Side.X, p.Side.Y, p.Side.Z),
            section = p.Section is { } s ? Section(s) : null,
            original = p.Original is { } o ? Section(o) : null
        };
        return system.Strips.ToArray().Select(s => (object)new
        {
            s.Peak, s.First, s.Next, clock = Words(s.LastUpdate, s.LastAppend),
            points = Enumerable.Range(0, s.Count).Select(i => Point(s[i])).ToArray()
        }).ToArray();
    }

    internal static object SpawnState(SequenceSpawnVisit visit) =>
        new { visit.Particle, visit.Draws, clocks = Words(visit.Time, visit.EventTime) };

    internal enum Schedule { Life, Feedback, Rotation, Atlas, Gravity, Drag, Bomb, Inherit, Recycle, Wind, Colliders, Strips, Spawns, Gaps }

    internal static IEnumerable<object> Life(Schedule schedule)
    {
        bool rotate = schedule is Schedule.Rotation or Schedule.Atlas or Schedule.Inherit or Schedule.Colliders or Schedule.Gaps;
        var rng = new Random(0x1217);
        for (int i = 0; i < 36; i++)
        {
            bool clocked = schedule != Schedule.Life && (schedule != Schedule.Inherit || i % 4 != 0);
            var shape = (SequenceVolume)(i % 3);
            var channels = SequenceParticleChannels.Radius | SequenceParticleChannels.Size;
            if ((i & 1) != 0) channels |= SequenceParticleChannels.Color;
            if ((i & 2) != 0) channels |= SequenceParticleChannels.Image;
            ushort capacity = (ushort)(i % 5 == 0 ? 13 : 126);
            short skip = new short[] { -1, 0, 1, 2, 4 }[(i / 3) % 5];
            const uint imageCount = 8;
            var budget = new SequenceParticleBudget();
            var emitter = new SequenceParticleEmitter();
            SequenceParticleLod lod = new(3.75f, 9.5f, .34f, 1.77f);
            SequenceParticleRotation? rotation = null;
            if (rotate)
            {
                if (i % 4 != 0) channels |= SequenceParticleChannels.Spin;
                if (i % 3 != 0) channels |= SequenceParticleChannels.Axis;
                float turns = 5 * MathF.Tau;
                float angle = (i / 4) switch
                {
                    0 => MathF.Tau, 1 => turns, 2 => MathF.BitIncrement(turns), 3 => -turns, _ => 1.75f
                };
                rotation = new(i < 16 ? 0 : 132, i < 16 ? 0 : 58, angle, i < 16 ? 0 : 14,
                    new(2, -.125f, 4), (i & 4) != 0, (i & 2) != 0);
            }
            SequenceParticleAtlas? atlas = null;
            SceneRandom? random = null;
            if (schedule is Schedule.Atlas or Schedule.Inherit)
            {
                if (i % 7 != 0) channels |= SequenceParticleChannels.Image;
                random = new SceneRandom((uint)i * 0x70b1321u);
                atlas = new(1, i % 2 == 0 ? 0 : 6, 6, .75f, i % 3 == 0 ? 0 : 3.125f,
                    new float[] { 0, 8, 63, 40000 }[i % 4], i % 5 == 0 ? 0 : 14);
            }
            SequenceInheritedVelocity? inheritance = schedule == Schedule.Inherit
                ? new(new float[] { 0, .5f, 27, 100, 101 }[i % 5], .25f + i / 37f, i % 3 * .71f) : null;
            bool linked = inheritance != null && i % 11 != 0;
            SequenceStripSettings? strip = schedule == Schedule.Strips || schedule == Schedule.Gaps && i % 2 == 0
                ? new((ushort)(2 + i % 8), i % 3 == 0 ? 0 : .033333f) : null;
            static SequenceParticleSpawn Callback(int sample) => new((ushort)(sample % 5 == 0 ? 0 : 1),
                new float[] { 0, .39f, 1 }[sample % 3]);
            var particles = new SequenceParticleSystem(capacity, channels, imageCount, skip, strip: strip)
                { Lod = lod, Rotation = rotation, Atlas = atlas, Random = random, Inheritance = inheritance,
                    DeathSpawn = schedule == Schedule.Spawns && i % 4 != 2 ? Callback(i) : null };
            float frequency = new float[] { 1, .73f, 0, -.5f }[(i / 3) % 4];
            float phase = (i % 5) * .083f;
            bool loop = i % 2 == 0;
            var controller = new SequenceParticleClock(frequency, phase);
            SequenceParticleModifier[] modifiers = (i % 4) switch
            {
                0 => [AgeDeath, Lod, Emitter, Spawn, Position, BoundUpdate],
                1 => [AgeDeath, Position, Lod, BoundUpdate],
                2 => [Position, AgeDeath, BoundUpdate, Lod],
                _ => [AgeDeath, Lod, Spawn, BoundUpdate, Position]
            };
            if (rotate)
            {
                int at = Array.IndexOf(modifiers, Position) + (i % 5 == 0 ? 1 : 0);
                modifiers = [.. modifiers[..at], Rotation, .. modifiers[at..]];
            }
            if (atlas != null) modifiers = [.. modifiers, SubTexture];
            if (strip != null)
            {
                if (i % 3 == 0) frequency = .25f;
                controller = new(frequency, phase);
                modifiers = i % 2 == 0 ? [AgeDeath, Lod, Emitter, Position, BoundUpdate, StripUpdate]
                    : [AgeDeath, Lod, Position, StripUpdate, BoundUpdate];
                if (rotate) modifiers = [Rotation, .. modifiers];
            }
            if (inheritance != null)
            {
                int at = i % 2 == 0 ? 0 : Array.IndexOf(modifiers, Rotation);
                modifiers = [.. modifiers[..at], InheritVelocity, .. modifiers[at..]];
            }
            var identity = new SceneLocal(Matrix4x4.Identity, 1);
            var system = identity;
            List<ISequenceParticleField> forces = [];
            List<object> sources = [];
            if (schedule is Schedule.Gravity or Schedule.Drag or Schedule.Bomb or Schedule.Recycle)
            {
                static SceneLocal Transform(float a, float scale)
                {
                    var m = Matrix4x4.CreateFromYawPitchRoll(a, -.73f * a, .31f * a);
                    m.Translation = new(3.1f * a, 2.4f, -7.5f * a);
                    return new(m, scale);
                }
                system = Transform(.08f * i, i % 2 == 0 ? 1 : .79f);
                int at = Array.IndexOf(modifiers, Position) + (schedule == Schedule.Recycle || i % 7 == 0 ? 1 : 0);
                for (int j = 0; j <= i % 3; j++)
                {
                    var world = Transform(1.7f + .2f * j, 1.03f);
                    var local = Transform(-.25f * j, .54f);
                    int mode = i + j;
                    var g = new SequenceParticleGravity(mode % 11 == 0 ? Vector3.Zero : new(.3f, -.71f, 1.2f),
                        (mode & 2) != 0 ? .013f : 0, j == 1 ? -37.65f : 13.15f,
                        (mode & 1) != 0 ? SequenceGravityType.Spherical : SequenceGravityType.Planar,
                        (mode & 4) != 0 ? .13f : 0, .9f, (mode & 8) != 0);
                    var kind = schedule switch
                    {
                        Schedule.Recycle => Recycle, Schedule.Bomb => Bomb,
                        Schedule.Drag when j != 1 => Drag, _ => Gravity
                    };
                    if (kind == Recycle)
                    {
                        SequenceParticleRecycle recycle = new(new(-3, j, .41f), new(.21f, 4, 17.1f),
                            i % 11 == 0 ? null : world with { Scale = i % 2 == 0 ? .7f : 1.33f });
                        forces.Add(recycle);
                        sources.Add(new { world = recycle.World is { } w ? Raw(w) : null,
                            local = Raw(local), settings = RecycleSettings(recycle) });
                    }
                    else if (kind == Gravity)
                    {
                        forces.Add(g.Resolve(system, world, local));
                        sources.Add(new { world = Raw(world), local = Raw(local), settings = GravitySettings(g) });
                    }
                    else if (kind == Drag)
                    {
                        SequenceParticleDrag drag = new(new(.3f, -.71f, 1.2f),
                            new float[] { 0, -.2f, .045f, .91f, 2.45f }[mode % 5],
                            new float[] { 0, 2, 14, float.MaxValue }[mode % 4], mode % 6 == 0 ? 0 : 20);
                        forces.Add(drag.Resolve(system, world));
                        sources.Add(new { world = Raw(world), local = Raw(local), settings = DragSettings(drag) });
                    }
                    else
                    {
                        SequenceParticleBomb bomb = new(new(.3f, -.71f, 1.2f), mode % 2 == 0 ? 9 : 50, j == 0 ? 41 : -13,
                            (SequenceBombDecay)(mode % 3), (SequenceBombSymmetry)(mode / 3 % 3));
                        SceneLocal? origin = i < 9 && j == 0 ? null : world;
                        forces.Add(bomb.Resolve(system, origin));
                        sources.Add(new { world = origin == null ? null : Raw(world), local = Raw(local), settings = BombSettings(bomb) });
                    }
                    modifiers = [.. modifiers[..at], kind, .. modifiers[at..]];
                    at++;
                }
            }
            var fields = forces.ToArray();
            List<object>? colliders = null;
            SequenceParticleCollider[][]? managers = null;
            if (schedule is Schedule.Colliders or Schedule.Spawns)
            {
                int at = Array.IndexOf(modifiers, Position);
                modifiers = [.. modifiers[..at], ColliderManager, .. modifiers[at..]];
                colliders = [];
                List<SequenceParticleCollider> chain = [];
                for (int j = 0; j <= i % 4; j++)
                {
                    var m = Matrix4x4.CreateFromYawPitchRoll(.17f * i, .31f * j, .43f * i);
                    m.Translation = new(.13f * j, .27f, -.05f * j);
                    SceneLocal world = new(m, 1 + .21f * j);
                    float bounce = new float[] { 0, .35f, 1, 1.7f }[(i + j) % 4];
                    bool die = (i + j) % 5 == 0;
                    NifParticleCollider c = (i / 4 + j) % 2 == 0
                        ? new(j, 0, bounce, die, .3f + .2f * j)
                        : new(j, 0, bounce, die, 0, new(1.7f, 4), Vector3.UnitX, Vector3.UnitY);
                    if (schedule == Schedule.Spawns && j != 2) c = c with { Spawn = Callback(i + j + 1) };
                    chain.Add(c.Resolve(system, world));
                    colliders.Add(c.Source(Raw(world)));
                }
                managers = [[.. chain]];
            }
            float strength = (i % 7 - 2) * .51f;
            if (schedule == Schedule.Wind)
            {
                int at = Array.IndexOf(modifiers, Position) + i % 2;
                modifiers = [.. modifiers[..at], Wind, .. modifiers[at..]];
                sources.Add(new { world = (int[]?)null, settings = Words(strength) });
                fields = new ISequenceParticleField[1];
            }
            var settings = new SequenceBirthSettings(7, 3, 1.57f, 1, 0, 3, new(.5f, 1, .84f, 1),
                .9f, i % 3 == 2 ? 1.3f : .45f, .51f, .57f);
            var volume = new SequenceEmissionVolume(shape, new(3, 4, .45f), identity);
            List<object> visits = [];
            for (int frame = 0; frame < 38; frame++)
            {
                float time = frame switch { 12 => 11 / 30f, 19 => 1.75f, 35 => 3, 36 => 3, 37 => 3.25f, _ => frame / 30f };
                float clock = clocked && particles.Time != float.MinValue
                    ? particles.Time + .033f : time + (frame % 4 == 2 ? .14f : -.01f);
                bool reset = frame == 30 && i % 3 == 1;
                SequenceParticleView? view = frame % 9 == 0 ? null :
                    new(new float[] { 0, 3.75f, 4.77f, 9.5f, 11 }[frame % 5], frame % 7 == 0);
                uint limit = frame % 6 == 5 ? 41u : 150u;
                var factor = budget.Reset(limit);
                float[] ages = Enumerable.Range(0, frame == 0 || frame >= 34 ? 0 : 15)
                    .Select(j => j * .004f).ToArray();
                List<int> draws = [];
                int Draw()
                {
                    int r = rng.Next(32768);
                    draws.Add(r);
                    return r;
                }
                int carried = particles.Pending.Length;
                particles.Emit(emitter, new(clock, ages), settings, volume, budget, Draw);
                var pending = particles.Pending[carried..].ToArray().Select(Record).ToArray();
                var first = particles.First;
                int count = particles.Pending.Length;
                List<int>? retire = null;
                if (schedule == Schedule.Gaps)
                {
                    retire = [];
                    int attempts = (frame % 5) switch { 0 => 0, 1 => 2, 2 => count, 3 => count + 5, _ => 1 };
                    for (int j = 0; j < attempts && !particles.Active.IsEmpty; j++)
                    {
                        int index = (i + 13 * j) % particles.Active.Length;
                        retire.Add(index);
                        particles.Retire(index);
                    }
                }
                bool enabled = frame != 6, force = frame == 12 || frame == 23;
                bool published = !clocked || controller.Advance(time, loop ? settings.LifeSpan : null, enabled, force);
                int birthDraws = draws.Count;
                object? wind = null;
                if (schedule == Schedule.Wind)
                {
                    SequenceWind input = new((frame % 6 - 1) * .32f,
                        frame switch { 0 => 0, 1 => -.00001f, 2 => .0001220703125f, _ => (frame - 9) * (i + 1) * .37f });
                    var vector = input.Resolve();
                    wind = WindSettings(input, vector);
                    fields[0] = new SequenceParticleWind(strength, vector);
                }
                Vector3? source = linked ? new Vector3(frame * .37f, i - frame * frame * .006f, frame % 3) : null;
                List<object>? impacts = managers == null ? null : [];
                List<object>? spawns = schedule == Schedule.Spawns ? [] : null;
                int visited = published ? particles.Update(clocked ? controller.ScaledTime : time, modifiers, budget,
                    view, reset, forces: fields, draw: Draw, inheritPosition: source, colliders: managers,
                    impact: impacts == null ? null : h => impacts.Add(NifParticleCollider.Impact(h)),
                    spawn: spawns == null ? null : s => spawns.Add(SpawnState(s))) : 0;
                visits.Add(new { time = clock, ages, draws, first, count, particles = pending,
                    emitter.Remainder, limit, factor, birthDraws, update = new { time, reset, view, visited, particles.First, retire,
                        enabled, force, published, pending = particles.Pending.Length, systemTime = particles.Time,
                        sceneDraws = random?.Draws, wind, impacts, spawns, strips = StripState(particles),
                        inheritance = InheritState(inheritance), source = source is { } pos ? Words(pos.X, pos.Y, pos.Z) : null,
                        clock = Words(controller.StartTime, controller.LastTime, controller.Accumulated, controller.ScaledTime),
                        changed = published && particles.BoundPresenceChanged,
                        particles.Cursor, particles.UpdateSkip, bound = NifBounds.Raw(particles.Bound),
                        dataBound = NifBounds.Raw(particles.DataBound), history = particles.History.ToArray().Select(NifBounds.Raw),
                        scales = Words(particles.Scale, particles.PreviousScale, particles.RadiusScale),
                        active = particles.Active.ToArray().Select(Record) } });
            }
            yield return new { i, shape, skip, modifiers, clocked, frequency, phase, loop, strip, particles.DeathSpawn,
                rotation = RotationSettings(rotation, channels),
                atlas = AtlasSettings(atlas), sceneSeed = random?.Seed,
                inheritance = InheritSettings(inheritance), linked,
                channels = (int)channels, capacity, active = 0, imageCount,
                restored = false, radiusScale = 1, system = Raw(system), relative = Raw(identity), node = (int?)null,
                forces = sources, colliders, boundaries = colliders != null && i == 0 ? ColliderBoundaries(identity) : null,
                lod = Words(lod.Begin, lod.End, lod.Emission, lod.Radius), dimensions = Words(3, 4, .45f),
                settings = Settings(settings), visits };
        }
    }

    private static IEnumerable<object> ColliderBoundaries(SceneLocal identity)
    {
        NifParticleCollider plane = new(0, 0, .5f, false, 0, new(2, 2), Vector3.UnitX, Vector3.UnitY);
        NifParticleCollider sphere = new(1, 0, 1, false, 1);
        NifParticleCollider[][] chains = [[plane], [sphere], [plane, sphere], [sphere, plane],
            [plane, plane with { Bounce = 2 }], [sphere, sphere with { Bounce = 2 }], []];
        foreach (var chain in chains)
        {
            var resolved = Array.ConvertAll(chain, c => c.Resolve(identity, identity));
            List<object> rays = [];
            foreach (float x in new[] { 0, MathF.BitDecrement(1), 1, MathF.BitIncrement(1) })
            foreach (float z in new[] { -2, -1, -.001f, MathF.BitIncrement(-.001f), 0,
                         MathF.BitDecrement(.001f), .001f, 1, 2 })
            foreach (float end in new[] { 1, 1.5f, 2, MathF.BitIncrement(2) })
            {
                float speed = z < 0 ? 2 : -2;
                var p = new SequenceParticle(0, new(x, 0, z), new(0, 0, speed), 0, 3, 0, null, null, null, null);
                var hit = SequenceParticleCollider.Query(resolved, p, 1, end);
                rays.Add(new { input = Words(x, z, speed, end), impacts = hit is { } h
                    ? new[] { NifParticleCollider.Impact(h) } : Array.Empty<object>() });
            }
            yield return new { colliders = chain.Select(c => c.Source(Raw(identity))), rays };
        }
    }

    internal static IEnumerable<object> Controls()
    {
        var rng = new Random(0x4127);
        foreach (var shape in Enum.GetValues<SequenceVolume>())
        for (int i = 0; i < 128; i++)
        {
            var channels = (SequenceParticleChannels)(i % 16);
            ushort capacity = (ushort)(i % 4 == 0 ? 2 : 23);
            ushort active = (ushort)(i % 3);
            const uint imageCount = 13;
            var batch = new SequenceParticleBatch(capacity, active, channels, imageCount);
            bool restored = i < 64;
            var emitter = restored ? new SequenceParticleEmitter(0) : new SequenceParticleEmitter();
            var budget = new SequenceParticleBudget();
            var basis = Matrix4x4.CreateFromYawPitchRoll(.137f * i, .63f, -.34f);
            basis.Translation = new(-5.3f, .32f, 4.9f);
            var system = new SceneLocal(basis, .73f);
            var origin = Matrix4x4.CreateRotationZ(i * .05f);
            origin.Translation = new(3.2f, -.45f, .7f);
            SceneLocal? node = i % 5 == 0 ? null : new(origin, i % 3 == 0 ? -1.15f : .45f);
            var volume = new SequenceEmissionVolume(shape, new(3.25f, 1.31f, .13f),
                SequenceEmissionVolume.RelativeTo(system, node));
            var settings = new SequenceBirthSettings(-.8f * i, .93f, -i * .043f, 1.35f,
                i * .009f, .31f, new(.1f, 1.3f, .9f, .85f), 1.43f, 2.77f, i % 7 == 0 ? -.3f : .66f, .5f, .93f);
            const float radiusScale = 1.15f;
            List<object> visits = [];
            for (int step = 0; step < 5; step++)
            {
                ushort[] totals = [(ushort)(i % 17), (ushort)(step * 3)];
                foreach (ushort total in totals) budget.Add(total);
                uint limit = step == 2 ? 0u : (uint)(7 + i % 7);
                var factor = budget.Reset(limit);
                int[] draws = Enumerable.Range(0, 144).Select(j =>
                    (i + j) % 17 == 0 ? 32767 : (i + j) % 23 == 0 ? 0 : rng.Next(32768)).ToArray();
                float[] ages = Enumerable.Range(0, step == 4 ? 0 : 7 + i % 9)
                    .Select(j => j == 1 ? 1e-6f : j * .074f).ToArray();
                float time = .75f * step + .215f;
                int consumed = 0;
                List<object> particles = [];
                emitter.Emit(new(time, ages), settings, volume, batch, factor, radiusScale, () => draws[consumed++],
                    p => particles.Add(Record(p)));
                visits.Add(new { totals, limit, factor, draws, consumed, time, ages, emitter.Remainder,
                    batch.First, batch.Count, particles });
            }
            yield return new { shape, i, restored, channels = (int)channels, capacity, active, imageCount, radiusScale,
                system = Raw(system), node = node is { } n ? Raw(n) : null, relative = Raw(volume.Relative),
                dimensions = Words(volume.Dimensions.X, volume.Dimensions.Y, volume.Dimensions.Z),
                settings = Settings(settings), visits };
        }
    }
}
