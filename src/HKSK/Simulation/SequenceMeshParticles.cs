using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One externally linked NiMeshPSysData child. Its downward
/// pass can replace the local transform and the world-space sphere.</summary>
public sealed class SequenceMeshParticleChild(SceneLocal local, SequenceVisibility visibility)
{
    public SceneLocal Local { get; set; } = local;
    public SequenceVisibility Visibility { get; } = visibility;
    public SequenceBound WorldBound { get; set; }
}

/// <summary>NiPSysMeshUpdateModifier and the NiMeshPSysData bound path.
/// The caller owns the live child slots, including clone/pool replacement.</summary>
public sealed class SequenceMeshParticles
{
    private SequenceBound[] history;
    public ReadOnlySpan<SequenceBound> History => history;
    public int Cursor { get; private set; }
    public short UpdateSkip { get; private set; }
    public ushort Capacity { get; }
    public SequenceBound NodeBound { get; private set; }
    public SequenceBound DataBound { get; private set; }

    public SequenceMeshParticles(ushort capacity, short updateSkip = -1,
        SequenceBound nodeBound = default, SequenceBound dataBound = default)
    {
        Capacity = capacity;
        UpdateSkip = updateSkip;
        NodeBound = nodeBound;
        DataBound = dataBound;
        history = new SequenceBound[Math.Max(1, (int)updateSkip)];
    }

    // FA3690 runs before the usual pending-range commit.
    public static void Reveal(ReadOnlySpan<SequenceMeshParticleChild?> pending)
    {
        var flags = SequenceUpdateFlags.None;
        foreach (var child in pending) child?.Visibility.Apply(true, ref flags);
    }

    // FA1BE0 writes only the position and absolute scale if either
    // rotation array is absent. Saved axes are not normalized here.
    public static void Update(ReadOnlySpan<SequenceParticle> active, ReadOnlySpan<SequenceMeshParticleChild> children,
        Action<SequenceMeshParticleChild, float, SequenceUpdateFlags> downward)
    {
        if (active.Length > children.Length) throw new ArgumentException("Missing particle children.", nameof(children));
        for (int i = 0; i < active.Length; i++)
        {
            var p = active[i];
            var child = children[i];
            var m = child.Local.Rigid;
            if (p.Spin is { } spin && p.Axis is { } axis)
            {
                var (s, c) = AnimationTweener.SinCos(spin.Angle);
                float x = axis.X, y = axis.Y, z = axis.Z, k = 1 - c;
                float xy = x*y*k, yz = y*z*k, xz = x*z*k;
                m = new(x*x*k+c, xy-s*z, xz+s*y, 0,
                    xy+s*z, y*y*k+c, yz-s*x, 0,
                    xz-s*y, yz+s*x, z*z*k+c, 0, 0, 0, 0, 1);
            }
            m.Translation = p.Position;
            child.Local = new(m, MathF.Abs(Size(p)));
            downward(child, p.Age, SequenceUpdateFlags.Controllers);
        }
    }

    private static float Size(SequenceParticle p) => p.Size * p.Radius
        ?? throw new InvalidOperationException("Mesh particles require size and radius.");

    // FA8580 writes only the attached node. FA84B3 still publishes the
    // independent data sphere to the particle system after this returns.
    public SequenceBound UpdateBound(ReadOnlySpan<SequenceParticle> active, ReadOnlySpan<SequenceMeshParticleChild> children)
    {
        if (active.Length > Capacity || active.Length > children.Length)
            throw new ArgumentException("Missing mesh particle storage.", nameof(children));
        if (active.IsEmpty)
        {
            Cursor = 0;
            return DataBound = default;
        }
        if (UpdateSkip == -1)
        {
            UpdateSkip = (short)(1 + Capacity / 20);
            history = new SequenceBound[UpdateSkip];
        }
        int stride = Math.Min(history.Length, 1 + active.Length / 20);
        var bound = children[0].WorldBound;
        for (int i = Cursor; i < active.Length; i += stride)
            bound = bound.Merge(children[i].WorldBound);
        history[Cursor] = bound;
        Array.Clear(history, stride, history.Length - stride);
        for (int i = 1; i < stride; i++)
            if (history[i].Radius != 0 && !float.IsNaN(history[i].Radius)) bound = bound.Merge(history[i]);
        if (bound.Radius == 0 || float.IsNaN(bound.Radius)) bound = bound with { Radius = Size(active[0]) };
        NodeBound = bound;
        if (++Cursor >= stride) Cursor = 0;
        return DataBound;
    }
}
