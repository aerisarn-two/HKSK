using System.Numerics;
using HKX2;
using static HKX2.MotionType;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Rigid-body motion at the time of the query. Use Swept for
/// dynamic bodies and instantaneous velocities for fixed/keyframed bodies.</summary>
public readonly record struct ProxyBody(Vector3 Center, Vector3 Linear, Vector3 Angular, MotionType MotionType)
{
    public static ProxyBody Swept(Vector3 start, Vector3 end, Vector3 angularDelta, float inverseDelta) =>
        new(end, (end - start) * inverseDelta, angularDelta * inverseDelta, MOTION_DYNAMIC);
}

public readonly record struct ProxyPoint(Vector3 Position, Vector3 Normal, float Distance, ProxyBody Body,
    int Layer = 1)
{
    public Vector3 SurfaceVelocity => Body.Linear + Cross(Body.Angular, Position - Body.Center);
}

public readonly record struct ProxySupport(ControllerContact Contact, bool TryStep, bool HasLayerTwo,
    int SupportCount, Vector3 SurfaceNormal, Vector3 SurfaceVelocity, ProxyPlane[] Constraints);

/// <summary>1067D50 on an unkeyed rigid body. The first nonzero material
/// locks the cache. Linear velocity excludes rotation and recovery.</summary>
public readonly record struct ProxySurface(uint MaterialId, int Layer, Vector3 LinearVelocity, bool OnStairs)
{
    public ProxySurface Observe(ProxyPoint point, uint materialId, Func<uint, bool> isStairs) =>
        MaterialId != 0 ? this : new(materialId, point.Layer, point.Body.Linear, isStairs(materialId));
}

/// <summary>1098E90 with an existing contact manifold and the Skyrim
/// 10976A0 listener. NormalThreshold and MaxSlopeCosine are independent.</summary>
public readonly record struct ProxyManifold(float NormalThreshold, float MaxSlopeCosine, float KeepDistance,
    float RecoverySpeed, float MaxSurfaceSpeed, float Static, float ExtraUp, float ExtraDown, float Dynamic)
{
    /// <summary>1097D28: controller +218 bit 12 preserves dynamic friction
    /// on accepted steps without taking the bit-11 ChaseBip path.</summary>
    public bool PreserveStepFriction { get; init; }

    public ProxyPlane Extract(ProxyPoint point, float timeTravelled = 0)
    {
        var body = point.Body;
        if (body.MotionType is not (MOTION_DYNAMIC or MOTION_KEYFRAMED or MOTION_FIXED))
            throw new NotSupportedException("Expected swept, keyframed or fixed rigid-body motion.");
        if (!float.IsFinite(point.Distance) || !float.IsFinite(timeTravelled) || timeTravelled < 0 ||
            !(MathF.Abs(Dot(point.Normal, point.Normal) - 1) <= .001f))
            throw new InvalidDataException("Invalid proxy contact.");
        var velocity = point.SurfaceVelocity;
        float offset = (point.Distance - KeepDistance) - Dot(point.Normal, velocity) * timeTravelled;
        if (offset < -1.1920929e-7f)
        {
            velocity += point.Normal * -(offset * RecoverySpeed);
            offset = 0;
        }
        return new(point.Normal, offset, velocity, Static, ExtraUp, ExtraDown, Dynamic,
            body.MotionType switch { MOTION_FIXED => 2, MOTION_KEYFRAMED => 1, _ => 0 });
    }

    private static Vector3 Normalize(Vector3 v)
    {
        float square = Dot(v, v);
        return square == 0 ? default : v * ReciprocalRoot(square);
    }

    // Both BA1790 and 1097CBF scale the fourth lane (distance) too.
    private static ProxyPlane Tilt(ProxyPlane plane, float z)
    {
        var n = plane.Normal with { Z = z };
        float square = Dot(n, n);
        if (square == 0) throw new NotSupportedException("Degenerate proxy slope plane.");
        float scale = ReciprocalRoot(square);
        return plane with { Normal = n * scale, Offset = plane.Offset * scale };
    }

    internal readonly record struct Prepared(List<ProxyPlane> Planes, bool TryStep, bool CanJump,
        bool LayerTwo, int Count, bool Veto, Vector3 Normal);

    internal Prepared Prepare(IReadOnlyList<ProxyPoint> points, ControllerMode mode, ControllerMode previousMode,
        bool moving, bool chaseBip, Func<int, bool>? canStep, float elapsed, bool fast,
        bool checkSupport = false, Action<int, bool>? onSupport = null)
    {
        if (!Enum.IsDefined(mode) || !Enum.IsDefined(previousMode) || !float.IsFinite(NormalThreshold) ||
            !float.IsFinite(MaxSlopeCosine) || !float.IsFinite(KeepDistance) || !float.IsFinite(RecoverySpeed))
            throw new InvalidDataException("Invalid proxy support input.");
        var planes = new List<ProxyPlane>(points.Count * 2 + 4);
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].Layer is not (1 or 2)) throw new NotSupportedException("Unverified proxy layer.");
            planes.Add(Extract(points[i], elapsed));
        }
        for (int i = 0; i < points.Count; i++)
        {
            float z = planes[i].Normal.Z;
            if (z > .01f && z < MaxSlopeCosine) planes.Add(Tilt(planes[i], 0));
        }

        int count = 0, added = 0, steepOnly = 0;
        bool tryStep = false, canJump = false, layerTwo = false;
        var normal = Vector3.UnitZ;
        for (int i = 0; i < points.Count; i++)
        {
            var plane = planes[i];
            if (points[i].Layer == 2)
            {
                layerTwo = true;
                if (points[i].Body.MotionType is MOTION_KEYFRAMED or MOTION_FIXED) plane = plane with { ExtraDown = .577f };
            }
            planes[i] = plane;
            float z = plane.Normal.Z;
            if (z < 0) continue;
            bool notify = false;
            if (z >= NormalThreshold)
            {
                notify = !checkSupport;
                canJump |= mode == previousMode;
                if (!moving) planes[i] = plane with { ExtraDown = 5.770000457763672f };
            }
            else if (canStep?.Invoke(i) ?? throw new InvalidDataException("Missing steep-contact step decision."))
            {
                notify = true;
                // 1097D15 skips the step edits above squared speed 500.
                if (!fast)
                {
                    tryStep = true;
                    canJump |= mode == previousMode;
                    plane = Tilt(plane, 1);
                    planes[i] = chaseBip || PreserveStepFriction ? plane : plane with { Dynamic = 0 };
                }
            }
            else
            {
                if (!chaseBip && added < 4)
                {
                    planes.Add(Tilt(plane, 0) with { Velocity = default });
                    added++;
                    if (z >= .2f) steepOnly++;
                }
                if (z < .2f) continue;
            }
            onSupport?.Invoke(i, notify);
            normal = count++ == 0 ? plane.Normal : normal + plane.Normal;
        }
        return new(planes, tryStep, canJump, layerTwo, count, count == steepOnly, Normalize(normal));
    }

    /// <summary>Supply the scene's 1067E90 decision for each steep contact.
    /// Layers 1 and 2, no mount. onSupport receives a point index and
    /// whether to notify the orientation before observing its material.
    /// checkSupport is bit 16; it suppresses ordinary slope notifications.</summary>
    public ProxySupport Check(IReadOnlyList<ProxyPoint> points, ControllerMode mode, ControllerMode previousMode,
        bool moving, bool chaseBip = false, Func<int, bool>? canStep = null, bool checkSupport = false,
        Action<int, bool>? onSupport = null)
    {
        var prepared = Prepare(points, mode, previousMode, moving, chaseBip, canStep, 0, false, checkSupport, onSupport);
        var planes = prepared.Planes;
        // B9D730 removes surface motion for the downward solve, then
        // averages the original velocities of the contributing planes.
        var stationary = planes.Select(p => p with { Velocity = default }).ToArray();
        var solve = ProxySimplex.Solve(default, -Vector3.UnitZ, 1f/60, 1f/60, MaxSurfaceSpeed, stationary);
        var surface = Classify(solve.Velocity);
        Vector3 axis = default, velocity = default;
        int touches = 0;
        if (surface != SurfaceSupport.Unsupported)
        {
            for (int i = 0; i < planes.Count; i++)
            {
                if (!solve.Interactions[i].Touched || planes[i].Normal.Z <= .08f) continue;
                axis += planes[i].Normal;
                velocity += planes[i].Velocity;
                touches++;
            }
            if (touches == 0) surface = SurfaceSupport.Unsupported;
            else velocity *= 1f / touches;
        }
        var contact = new ControllerContact(surface, prepared.Count > 0, prepared.Veto, prepared.Normal,
            NormalThreshold, prepared.CanJump);
        return new(contact, prepared.TryStep, prepared.LayerTwo, prepared.Count, Normalize(axis), velocity, planes.ToArray());
    }

    private SurfaceSupport Classify(Vector3 velocity)
    {
        var change = Vector3.Abs(velocity + Vector3.UnitZ);
        if (change.X <= .001f && change.Y <= .001f && change.Z <= .001f) return SurfaceSupport.Unsupported;
        if (Dot(velocity, velocity) < .001f) return SurfaceSupport.Supported;
        float z = Normalize(velocity).Z;
        return MaxSlopeCosine * MaxSlopeCosine <= 1 - z * z ? SurfaceSupport.Supported : SurfaceSupport.Sliding;
    }
}
