using HKSK.Simulation;
using NIFSharp;
using System.Numerics;
using static NifTransformWrites;

/// <summary>Bind the persistent world slots to the same locals used by slot 39.</summary>
internal sealed class NifWorld
{
    [Flags]
    private enum ValueNodeFlags : byte { BillboardWorldZ = 1 }
    private sealed record Slot(SceneLocal Local, SequenceWorldMode Mode, SequenceWorld World);
    private readonly Dictionary<int, Slot> slots = [];
    private readonly NifTransformWrites? transforms;
    internal List<object> Source { get; } = [];
    internal SceneLocal? ParentWorld { get; set; }
    internal static SceneLocal Parent(float[] a)
    {
        if (a is not { Length: 13 } || !a.All(float.IsFinite) || a[12] == 0)
            throw new InvalidDataException("Expected 13 finite NiTransform components with nonzero scale.");
        return new(new(a[0], a[3], a[6], 0, a[1], a[4], a[7], 0, a[2], a[5], a[8], 0,
            a[9], a[10], a[11], 1), a[12]);
    }
    internal SceneLocal Current(int id) => slots[id].World.Current;
    internal SceneLocal Local(int id) => transforms?.Resolve(id, slots[id].Local) ?? slots[id].Local;
    private readonly List<object> visits = [];

    internal NifWorld(NifModel model, NifHierarchy hierarchy, NifTransformWrites? transforms)
    {
        this.transforms = transforms;
        foreach (int id in hierarchy.AvObjects)
        {
            var node = model.Blocks[id];
            var local = ReadLocal(model, node);
            var valueFlags = checked((byte)model.GetUInt(node, "Value Node Flags"));
            bool worldSpace = model.GetUInt(node, "World Space") != 0;
            var mode = node.Name switch
            {
                "NiBillboardNode" => SequenceWorldMode.Billboard,
                "BSValueNode" when ((ValueNodeFlags)valueFlags & ValueNodeFlags.BillboardWorldZ) != 0
                    => SequenceWorldMode.BillboardWorldZ,
                "NiParticleSystem" or "BSStripParticleSystem" when worldSpace => SequenceWorldMode.WorldSpaceParticle,
                _ => SequenceWorldMode.Ordinary
            };
            slots.Add(id, new(local, mode, new()));
            Source.Add(new { id, local = Raw(local), valueFlags, worldSpace });
        }
    }

    internal void Update(SequenceObject node, SequenceObject? parent, SequenceUpdateFlags flags, uint counter)
    {
        var slot = slots[node.Id];
        var local = Local(node.Id);
        var world = slot.World;
        world.Update(local, parent == null ? ParentWorld : slots[parent.Id].World.Current, node.Visibility.Flags,
            flags, counter, slot.Mode);
        visits.Add(new { node.Id, world.Stamp, current = Raw(world.Current), previous = Raw(world.Previous) });
    }

    internal object Finish(int frame, uint counter)
    {
        var row = new { frame, counter, parent = ParentWorld is { } p ? Raw(p) : null, visits = visits.ToArray() };
        visits.Clear();
        return row;
    }

    internal static IEnumerable<object> Controls()
    {
        static SceneLocal Transform(float angle, float scale, float offset)
        {
            var m = Matrix4x4.CreateFromYawPitchRoll(angle, angle * .3f, -angle);
            m.Translation = new(offset, 7.3f * offset, -.1f * offset);
            return new(m, scale);
        }
        foreach (var mode in Enum.GetValues<SequenceWorldMode>())
        foreach (bool attached in new[] { false, true })
        foreach (float initial in new[] { 1f, 1.00009f, 1.0001f, .8f })
        {
            var current = Transform(.3f, 1.7f, 2);
            var previous = new SceneLocal(Matrix4x4.Identity, initial);
            var world = new SequenceWorld(current, previous, 4);
            uint[] counters = [3, 4, 5, 5, 5, 5, 0, 0, uint.MaxValue, 1, 0];
            var steps = counters.Select((counter, i) =>
            {
                var local = Transform(i * -.4f, i - 2.5f, i * .53f);
                SceneLocal? parent = attached ? Transform(i * .15f, .75f, i + 1) : null;
                var flags = i is 1 or 2 ? SequenceObjectFlags.CopyParentWorld : SequenceObjectFlags.None;
                var context = i == 3 ? SequenceUpdateFlags.DeferParticles : SequenceUpdateFlags.Controllers;
                bool reset = i == 4;
                if (reset) world.ResetPrevious = true;
                world.Update(local, parent, flags, context, counter, mode);
                var a = new SequenceBound(new(i * .25f, -.3f, .4f), i % 3 + .5f);
                var b = new SequenceBound(i switch
                {
                    1 => a.Center,
                    2 => a.Center + new Vector3(.0000005f, 0, 0),
                    _ => new(i * -.4f, .1f, 1)
                }, i == 2 ? a.Radius : initial);
                var state = new SequenceVisibility(SequenceObjectFlags.BoundUnchanged |
                    (i == 6 ? SequenceObjectFlags.StaticBound : SequenceObjectFlags.None));
                var before = (uint)state.Flags;
                var geometry = a.Geometry(world.Current, b, state);
                return new { counter, local = Raw(local), parent = parent is { } p ? Raw(p) : null,
                    flags = (uint)flags, context = (uint)context, reset, world.ResetPrevious, world.Stamp,
                    current = Raw(world.Current), previous = Raw(world.Previous),
                    inverse = Raw(SequenceWorld.Inverse(world.Current)), before, after = (uint)state.Flags,
                    a = NifBounds.Raw(a), b = NifBounds.Raw(b), merged = NifBounds.Raw(a.Merge(b)),
                    geometry = NifBounds.Raw(geometry) };
            }).ToArray();
            yield return new { mode, current = Raw(current), previous = Raw(previous), stamp = 4, steps };
        }
    }
}
