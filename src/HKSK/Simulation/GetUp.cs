using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public readonly record struct GetUpSample(string Modifier, float Elapsed, float Pending,
    BoneTransform? InitialAlignment, BoneTransform World);

/// <summary>AE 59762/63/66. One instance per active get-up modifier.
/// The caller supplies the current child's world track for every generation.</summary>
public sealed class GetUp
{
    private readonly hkbGetUpModifier node;
    private readonly RagdollInput input;
    public float Elapsed { get; private set; }
    public float Pending { get; private set; }
    public bool Initialize { get; private set; } = true;
    public BoneTransform? InitialAlignment { get; private set; }

    public GetUp(hkbGetUpModifier node, RagdollInput input)
    {
        if (!float.IsFinite(node.m_duration) || !float.IsFinite(node.m_alignWithGroundDuration) ||
            !float.IsFinite(node.m_groundNormal.LengthSquared()) || !float.IsFinite(input.Up.LengthSquared()) ||
            MathF.Abs(input.Up.LengthSquared() - 1) > 1e-5f)
            throw new ArgumentException("Expected finite get-up settings and unit model up.");
        this.node = node;
        this.input = input;
    }

    public void Activate()
    {
        Elapsed = Pending = 0;
        Initialize = true;
        InitialAlignment = null;
    }

    public void Update(float delta)
    {
        if (!(delta >= 0 && float.IsFinite(delta))) throw new ArgumentOutOfRangeException(nameof(delta));
        Elapsed += delta;
        Pending += delta;
    }

    // BF55D0 returns two transforms. B10367 uses the full relative
    // rotation, not the twist-only result or a heading-free matching key.
    internal static BoneTransform Align(MatchPoints model, MatchPoints world)
    {
        var a = PoseMatcher.Orientation(world);
        var b = PoseMatcher.Orientation(model);
        var u = new Vector3(a.X, a.Y, a.Z);
        var v = new Vector3(b.X, b.Y, b.Z);
        var rotation = new Quaternion(Cross(v, u) - a.W * v + b.W * u,
            (a.X*b.X + a.Z*b.Z) + (a.Y*b.Y + a.W*b.W));
        return new(world.Root - Rotate(model.Root, rotation), rotation, Vector3.One);
    }

    private static Quaternion Tilt(Quaternion current, Vector3 modelUp, Vector3 target, float fraction)
    {
        var up = Rotate(modelUp, current);
        float dot = up.X*target.X + up.Y*target.Y + up.Z*target.Z;
        float angle = MathF.Acos(Math.Clamp(dot, -1, 1));
        const float tolerance = .004363323f;
        if (angle <= tolerance) return current;
        if (angle >= MathF.PI - tolerance) return Quaternion.Identity;
        var axis = Cross(up, target);
        float size = axis.X*axis.X + axis.Y*axis.Y + axis.Z*axis.Z;
        axis = size == 0 ? Vector3.Zero : axis * ReciprocalRoot(size);
        return Multiply(Quaternion.CreateFromAxisAngle(axis, angle * fraction), current);
    }

    public BoneTransform Generate(ReadOnlySpan<BoneTransform> local, BoneTransform world,
        Vector3 worldUp, bool driverAvailable = true)
    {
        InitialAlignment = null;
        if (!driverAvailable) return world;
        if (!float.IsFinite(worldUp.LengthSquared()) || MathF.Abs(worldUp.LengthSquared() - 1) > 1e-5f)
            throw new ArgumentException("Expected unit world up.");
        if (Initialize)
        {
            int a = node.m_rootBoneIndex, b = node.m_otherBoneIndex, c = node.m_anotherBoneIndex;
            int n = input.Mapper.TargetCount;
            if ((uint)a < n && (uint)b < n && (uint)c < n && a != b && b != c && c != a)
            {
                var mapped = input.Mapper.Map(local);
                var points = input.Points(a, b, c, node.m_name);
                world = Align(new(mapped[a].Translation, mapped[b].Translation, mapped[c].Translation), points);
                InitialAlignment = world;
            }
            Initialize = false;
        }
        var g = node.m_groundNormal;
        bool ground = Elapsed <= node.m_alignWithGroundDuration &&
            (MathF.Abs(g.X) > .001f || MathF.Abs(g.Y) > .001f || MathF.Abs(g.Z) > .001f || MathF.Abs(g.W) > .001f);
        float end = ground ? node.m_alignWithGroundDuration : node.m_duration;
        float fraction = end > Elapsed ? MathF.Min(Pending / (end - Elapsed), 1) : 1;
        Pending = 0;
        return world with { Rotation = Tilt(world.Rotation, input.Up,
            ground ? new(g.X, g.Y, g.Z) : worldUp, fraction) };
    }
}
