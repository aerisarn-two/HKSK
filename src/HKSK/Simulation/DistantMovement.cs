using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One resolved navmesh triangle in saved index order and game units.</summary>
public readonly record struct NavTriangle(Vector3 A, Vector3 B, Vector3 C)
{
    // 11E3A50 extrapolates the plane; no inside-triangle test here.
    public float Height(Vector2 point)
    {
        float determinant = (B.X-A.X)*(C.Y-A.Y) - (C.X-A.X)*(B.Y-A.Y);
        if (!(Math.Abs(determinant) > .01f && float.IsFinite(determinant)))
            throw new NotSupportedException("Unresolved navmesh plane height.");
        float inverse = 1 / determinant;
        var a = new Vector2(A.X, A.Y) - point;
        var b = new Vector2(B.X, B.Y) - point;
        var c = new Vector2(C.X, C.Y) - point;
        float zB = (a.Y*c.X - a.X*c.Y) * inverse * B.Z;
        float zA = (c.Y*b.X - b.Y*c.X) * inverse * A.Z;
        float zC = (a.X*b.Y - a.Y*b.X) * inverse * C.Z;
        float height = (zB + zA) + zC;
        if (!float.IsFinite(height)) throw new InvalidDataException("Invalid navmesh height.");
        return height;
    }

    public Vector3 Normal()
    {
        var a = B - A;
        var b = C - A;
        Vector3 n = new(a.Y*b.Z - b.Y*a.Z, b.X*a.Z - b.Z*a.X, b.Y*a.X - b.X*a.Y);
        float length = MathF.Sqrt((n.Y*n.Y + n.X*n.X) + n.Z*n.Z);
        return length > 1e-6f ? n * (1 / length) : default;
    }
}

public enum NpcControllerRoute { Simulate, Alternate, Navmesh }

/// <summary>Filter on the controller's collidable. A write to the same
/// word still invokes the world's refresh service when attached.</summary>
public readonly record struct ControllerFilterChange(uint Word, bool Written)
{
    /// <summary>6BE94B marks distant controllers. 689911 clears the mark
    /// before ordinary or alternate integration unless NoSim is set.</summary>
    public static ControllerFilterChange Dispatch(uint word, NpcControllerRoute route, uint flags,
        bool attached = true)
    {
        if (!attached) return new(word, false);
        bool controller = (word & 127) == 30;
        bool marked = (word & 0x8000) != 0;
        if (route == NpcControllerRoute.Navmesh)
            return new(controller ? word | 0x8000 : word, !controller || !marked);
        if (controller && marked && (flags & (1u << 17)) == 0)
            return new(word & ~0x8000u, true);
        return new(word, false);
    }
}

/// <summary>689370 for a loaded standing NPC with an attached proxy and world.
/// Visible is the supplied 14E68F0 scene test. TimerTarget requires mode 4,
/// a nonempty first entry at 806D70 and matching timer +98.</summary>
public readonly record struct NpcControllerScene(Vector3 Position, Vector3 Viewer, bool Visible,
    uint Flags, ControllerMode Mode, bool GraphEnabled, bool RaceFlag9 = false, bool StateFlag10 = false,
    bool CellFlag13 = false, bool TimerTarget = false, bool DistantEnabled = true,
    float VisibleLimit = 4096, float OtherLimit = 2048, bool Life9 = false)
{
    private bool Alternate => RaceFlag9 || Life9;
    public bool TestDistance => GraphEnabled && !Alternate && !StateFlag10 && !CellFlag13 && !TimerTarget;

    public bool QueryNavmesh
    {
        get
        {
            if (!TestDistance || !DistantEnabled || (Flags & (1u << 17)) != 0 || Mode != ControllerMode.Grounded)
                return false;
            float limit = Visible && (Flags & (1u << 18)) == 0 ? VisibleLimit : OtherLimit;
            var d = Position - Viewer;
            return (d.X*d.X + d.Y*d.Y) + d.Z*d.Z > limit * limit;
        }
    }

    /// <summary>Supply the current actor's 4D71A0 result, not a triangle
    /// selected by the destination. Failed lookup falls through to 1064D20.</summary>
    public NpcControllerRoute Route(bool resolved) => Alternate ? NpcControllerRoute.Alternate :
        QueryNavmesh && resolved ? NpcControllerRoute.Navmesh : NpcControllerRoute.Simulate;

    /// <summary>6BE2F0 with a resolved current triangle and a non-broadphase
    /// phantom. This path replaces normal controller integration.</summary>
    public DistantPlacement Place(NavTriangle triangle, Vector3 move, float yaw,
        Matrix4x4 phantom, Vector3 offset, ControllerTilt tilt, Vector3 previousNormal) =>
        PlaceCore(triangle, move, yaw, phantom, offset, tilt, previousNormal, null, default);

    /// <summary>6BE2F0 with persistent overlaps. Rotation and position
    /// stores precede the filter write. Retain the updated scene.</summary>
    public DistantPlacement Place(NavTriangle triangle, Vector3 move, float yaw,
        QuadrupedProxy proxy, Vector3 previousNormal, ref ProxyScene scene)
    {
        var result = PlaceCore(triangle, move, yaw, proxy.Phantom, proxy.Body.Offset, proxy.Tilt,
            previousNormal, scene, proxy.Body);
        scene = scene.DispatchFilter(NpcControllerRoute.Navmesh, Flags, out var filter);
        return result with { Filter = filter };
    }

    private DistantPlacement PlaceCore(NavTriangle triangle, Vector3 move, float yaw, Matrix4x4 phantom,
        Vector3 offset, ControllerTilt tilt, Vector3 previousNormal, ProxyScene? scene, QuadrupedBody body)
    {
        if (!QueryNavmesh) throw new InvalidOperationException("No distant placement on this frame.");
        ProxyStep.CheckFrame(phantom);
        if (!float.IsFinite(move.LengthSquared()) || !float.IsFinite(offset.LengthSquared()))
            throw new InvalidDataException("Invalid distant movement.");
        var (sin, cos) = AnimationTweener.SinCos(yaw);
        Vector2 xy = new(Position.X + (move.Y*sin + move.X*cos), Position.Y + (move.Y*cos - move.X*sin));
        Vector3 target = new(xy, triangle.Height(xy));
        Vector3 normal = previousNormal;
        bool rotate = (Flags & 0x46000001) != 0;
        if (rotate)
        {
            normal = triangle.Normal();
            var local = MovementArbiter.Rotate(normal, Matrix4x4.Transpose(phantom));
            const float limit = ControllerGeometry.AngleLimit;
            static float Filter(float old, float value) => old + (Math.Clamp(value, -limit, limit) - old)*.3f;
            var flags = (RotationFlags)Flags;
            if ((flags & RotationFlags.CanRoll) != 0) tilt = tilt with { Roll = Filter(tilt.Roll, -local.X) };
            if ((flags & RotationFlags.CanPitch) != 0) tilt = tilt with { Pitch = Filter(tilt.Pitch, local.Y) };
            if (ControllerRotation.Apply(ref phantom, ControllerRotation.Yaw(yaw), tilt, flags))
                scene?.Store(body, phantom, true);
        }
        ProxyScene.Place(ref phantom, target, offset, scene, body);
        return new(target, phantom, normal, tilt, rotate ? 5 : null, (target - Position) * CharacterJump.ToHavok);
    }
}

/// <summary>EventPosition is in game units. Controller +90 receives a
/// Havok displacement without division by time. 1098800 clears proxy
/// +70 and the manifold. Null TiltTime retains the previous timer.</summary>
public readonly record struct DistantPlacement(Vector3 EventPosition, Matrix4x4 Phantom, Vector3 Normal,
    ControllerTilt Tilt, float? TiltTime, Vector3 ControllerOutput)
{
    public ControllerFilterChange? Filter { get; init; }
}
