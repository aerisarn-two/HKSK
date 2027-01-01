using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Fixed controller dimensions, capsule endpoints and +C0 offset in Havok units.</summary>
public readonly record struct QuadrupedBody(ControllerGeometry Geometry, Vector3 EndA, Vector3 EndB,
    Vector3 Offset, ProxyManifold Settings, float Sensitivity, RotationFlags Rotation);

public readonly record struct ProxyBox(Matrix4x4 Frame, Vector3 HalfExtents, float ConvexRadius);

/// <summary>Optional live sweep for the caching phantom in LocalRays.
/// Supply the world's collision tolerance and proxy +AC separately from
/// KeepDistance (+A8). The callback supplies contacts in collector order.</summary>
public sealed record ProxyBroadphase(float WorldTolerance, float KeepContactTolerance,
    Func<FootRayShape, ProxyLinearCast, IEnumerable<ProxyCastHit>> Agent)
{
    /// <summary>Observe each cast, including those with no agents.</summary>
    public Action<ProxyLinearCast>? InspectCast { get; init; }

    private float Padding(float keepDistance, bool full)
    {
        if (!(WorldTolerance >= 0 && KeepContactTolerance >= 0 && keepDistance >= 0))
            throw new InvalidDataException("Invalid phantom tolerances.");
        float tolerance = WorldTolerance * .5f;
        if (!full) tolerance += KeepContactTolerance + keepDistance;
        return tolerance;
    }

    internal SweepBounds Bounds(QuadrupedBody body, Matrix4x4 frame, bool full) =>
        SweepBounds.Capsule(frame, body.EndA, body.EndB, body.Geometry.Radius, Padding(body.Settings.KeepDistance, full));

    /// <summary>Supply to ProxyIntegration.Step for a spherical phantom.
    /// Call StoreSphere with the accepted position after integration.</summary>
    public IEnumerable<ProxyCastHit> CastSphere(FootRayScene scene, float radius, float keepDistance, ProxySweep query) =>
        Cast(scene, SweepBounds.Sphere(query.Start, radius, Padding(keepDistance, false)),
            keepDistance, Matrix4x4.CreateTranslation(query.Start), query);

    public void StoreSphere(FootRayScene scene, float radius, float keepDistance, Vector3 position) =>
        scene.MovePhantom(SweepBounds.Sphere(position, radius, Padding(keepDistance, false)));

    /// <summary>Supply to ProxyIntegration.Step for a capsule with fixed orientation.
    /// Each prediction or recast supplies its own start position.</summary>
    public IEnumerable<ProxyCastHit> CastCapsule(FootRayScene scene, ProxyCapsule capsule, float keepDistance,
        Matrix4x4 frame, ProxySweep query)
    {
        frame.Translation = query.Start;
        var bounds = SweepBounds.Capsule(frame, capsule.Start, capsule.End, capsule.Radius, Padding(keepDistance, false));
        return Cast(scene, bounds, keepDistance, frame, query);
    }

    /// <summary>Publish the accepted capsule frame to the same cache after integration.</summary>
    public void StoreCapsule(FootRayScene scene, ProxyCapsule capsule, float keepDistance, Matrix4x4 frame) =>
        scene.MovePhantom(SweepBounds.Capsule(frame, capsule.Start, capsule.End, capsule.Radius,
            Padding(keepDistance, false)), frame);

    internal IEnumerable<ProxyCastHit> Cast(FootRayScene scene, QuadrupedBody body, Matrix4x4 frame, ProxySweep query) =>
        CastCapsule(scene, new(body.EndA, body.EndB, body.Geometry.Radius), body.Settings.KeepDistance, frame, query);

    private IEnumerable<ProxyCastHit> Cast(FootRayScene scene, SweepBounds box, float keepDistance,
        Matrix4x4 frame, ProxySweep query)
    {
        var path = query.End - query.Start;
        scene.MovePhantom(new(box.Min + Vector3.Min(Vector3.Zero, path), box.Max + Vector3.Max(Vector3.Zero, path)), frame);
        var square = path * path;
        var input = new ProxyLinearCast(frame, query, KeepContactTolerance + keepDistance,
            .01f, path, MathF.Sqrt(square.Z + (square.Y + square.X)));
        InspectCast?.Invoke(input);
        // Unlike 1096BD0, the linear cast does not sort a dirty list.
        var contacts = (FootPhantomContacts)scene.Phantom!;
        for (int i = contacts.Count-1; i >= 0; i--)
            foreach (var hit in Agent(contacts[i], input with { CapsuleBox = contacts.CapsuleBoxAt(i) })) yield return hit;
    }
}

/// <summary>External collision queries. GroundNormalZ returns a normal component;
/// TiltFraction returns a fraction along a ray. Both use null for a miss.</summary>
public sealed record ProxyScene(Vector3 Gravity, Func<ProxySweep, IEnumerable<ProxyCastHit>> Cast,
    Func<int, ProxyBox> Box, Func<int, uint> Material, Func<uint, bool> IsStairs,
    Func<Vector3, Vector3, float?> GroundNormalZ, Func<Vector3, Vector3, float?> TiltFraction)
{
    /// <summary>10CA8EB: separate cast service for controller bit 18.</summary>
    public Func<Vector3, Vector3, float?>? PhantomTiltFraction { get; init; }
    /// <summary>Optional attached phantom for NpcBody.Move. When supplied,
    /// use its local geometry in place of PhantomTiltFraction.</summary>
    public FootRayScene? LocalRays { get; init; }
    /// <summary>When set, use the attached agents instead of Cast.</summary>
    public ProxyBroadphase? Broadphase { get; init; }
    /// <summary>Optional persistent start-contact history for this controller.</summary>
    public ProxyCollectorHistory? History { get; init; }

    /// <summary>Apply a controller filter write to the current overlaps.
    /// Retain the returned scene for subsequent motion and local rays.</summary>
    public ProxyScene DispatchFilter(NpcControllerRoute route, uint flags, out ControllerFilterChange? change)
    {
        change = null;
        if (LocalRays is not { } local) return this;
        if (local.Phantom == null) throw new InvalidDataException("Expected an attached phantom.");
        change = ControllerFilterChange.Dispatch(local.ControllerFilter, route, flags);
        local = local.Apply(change.Value);
        return this with { LocalRays = local, PhantomTiltFraction = local.LocalTiltFraction };
    }

    internal void Store(QuadrupedBody body, Matrix4x4 frame, bool full)
    {
        if (Broadphase is { } sweep)
            (LocalRays ?? throw new InvalidDataException("Missing attached proxy scene."))
                .MovePhantom(sweep.Bounds(body, frame, full), frame);
    }

    // 1098800 with R8B set. B9DDA0 uses the rotated offset and includes
    // both proxy margins, unlike the preceding full rotation store.
    internal static void Place(ref Matrix4x4 frame, Vector3 target, Vector3 offset,
        ProxyScene? scene, QuadrupedBody body)
    {
        frame.Translation = target * CharacterJump.ToHavok + MovementArbiter.Rotate(offset, frame);
        scene?.Store(body, frame, false);
    }
}

public readonly record struct ProxySubstep(bool Refreshed, ControllerContact Contact, ControllerResult Dispatch,
    ProxyResult Integration, float?[] Heights);

public readonly record struct ProxyFrameResult(QuadrupedProxy State, ControllerPlan Plan,
    ProxySubstep[] Steps, MoveFinishResult? Finish);

/// <summary>Persistent quadruped, from controller input to move finish.
/// Start with the current phantom and manifold. Without a ground cache
/// the first step refreshes support. Retain State for subsequent frames.</summary>
public sealed record QuadrupedProxy(QuadrupedBody Body, Matrix4x4 Phantom, Vector3 Velocity,
    Vector3 PreviousDisplacement, IReadOnlyList<ProxyContact> Manifold, ControllerTilt Tilt, ControllerYaw Yaw = default)
{
    public float TiltTime { get; init; }
    public Vector3 Forward { get; init; }
    public ProxySurface Surface { get; private init; }
    public bool TryStep { get; init; }
    public ControllerImpulse Impulse { get; init; }
    public Vector3 RotationCenter { get; init; }
    public uint PushCount { get; init; }
    public ControllerState Controller { get; init; }
    public CharacterJump? Pending { get; private init; }
    private QuadrupedTilt? Orientation { get; init; }
    private ControllerContact Contact { get; init; }
    private Vector3 SurfaceVelocity { get; init; }
    private bool Supported { get; init; }

    /// <summary>Seed an existing ground controller before the first job.
    /// The stored anchors precede the new frame's phantom rotation. The
    /// resolved support bit is independent of surface and contact flags.</summary>
    public QuadrupedProxy WithGroundCache(ControllerContact contact, bool supported, Vector3 surfaceVelocity,
        QuadrupedTilt orientation)
    {
        if (Controller.Mode != ControllerMode.Grounded || !float.IsFinite(surfaceVelocity.LengthSquared()) ||
            !float.IsFinite(contact.Normal.LengthSquared()) || !Enum.IsDefined(contact.Surface))
            throw new InvalidDataException("Expected a grounded controller and finite cached support.");
        return this with { Contact = contact, Supported = supported, SurfaceVelocity = surfaceVelocity,
            Orientation = orientation.NextPass() };
    }

    /// <summary>10645E0 may run before a skipped movement job.</summary>
    public QuadrupedProxy RequestJump(CharacterJump request) => this with { Pending = request };

    // 1065A4B clears bit 12 after integration, including the movement bypass.
    internal uint IntegratedFlags(uint flags, bool still, bool hitPending)
    {
        uint result = flags & ~0x0100378cu;
        if (TryStep) result |= 4;
        if (!still) result |= 8;
        if (hitPending) result |= 128;
        if (Supported) result |= 256;
        if (Contact.Potential) result |= 512;
        if (Contact.CanJump) result |= 1024;
        if (Controller.Jumping) result |= 8192;
        if (Surface.OnStairs) result |= 1u << 24;
        return result;
    }

    public ProxyFrameResult Step(ControllerFrame frame, ProxyScene scene, MoveFinishActor actor,
        CharacterJump? request = null, float acrobatics = 0, Func<float, float>? adjustFallDamage = null)
    {
        if (frame.FixedBodyStep || frame.ChaseBip || (Body.Rotation & RotationFlags.Quadruped) == 0 ||
            (Body.Rotation & RotationFlags.NoSim) != 0 || actor.NoSim)
            throw new NotSupportedException("Expected a simulated quadruped proxy without ChaseBip.");
        var yaw = Yaw;
        var plan = (frame with { TryStep = TryStep || frame.TryStep }).Plan(ref yaw, Impulse.Rate);
        request ??= Pending;
        if (plan.Count == 0) return new(this with { Pending = request }, plan, [], null);
        var phantom = Phantom;
        if (ControllerRotation.Apply(ref phantom, plan.Rotation, Tilt, Body.Rotation))
            scene.Store(Body, phantom, true);
        var cast = scene.Cast;
        if (scene.Broadphase is { } sweep)
            cast = query =>
            {
                // B661EF stores the new start even for an intermediate
                // advance. A subsequent step test reads this transform.
                phantom.Translation = query.Start;
                return sweep.Cast(scene.LocalRays!, Body, phantom, query);
            };
        var change = Vector3.Abs(Forward - plan.Forward);
        float time = !plan.Still || Math.Max(change.X, Math.Max(change.Y, change.Z)) > .001f ? 5 : TiltTime;
        var surface = Surface with { MaterialId = 0, Layer = 0 };
        var orientation = Orientation?.NextPass();
        var (velocity, old, manifold) = (Velocity, PreviousDisplacement, Manifold);
        var (contact, speed, supported) = (Contact, SurfaceVelocity, Supported);
        var steps = new ProxySubstep[plan.Count];
        var geometry = Body.Geometry;
        var settings = frame.FollowRagdoll ? Body.Settings with { PreserveStepFriction = true } : Body.Settings;
        var controller = Controller;
        bool hit = false;
        bool CanStep(ProxyContact c)
        {
            var box = scene.Box(c.SurfaceId);
            var query = new ProxyStep(phantom, phantom.Translation, Body.EndA, Body.EndB, geometry.Radius,
                geometry.Rise, geometry.Reach, true);
            return query.CheckBox(c.Point.Position, c.Point.Normal, box.Frame, box.HalfExtents, box.ConvexRadius,
                () => scene.IsStairs(scene.Material(c.SurfaceId)), orientation).Allowed;
        }
        void Observe(ProxyContact c) => surface = surface.Observe(c.Point, scene.Material(c.SurfaceId), scene.IsStairs);

        for (int i = 0; i < steps.Length; i++)
        {
            var input = plan.InputVelocity(controller.Mode, velocity);
            bool refresh = plan.RefreshSupport(controller.Mode, input, contact.Normal);
            if (refresh)
            {
                orientation = new(geometry, phantom);
                // +204 remains grounded throughout the tested 1064D20 sequences.
                var support = settings.Check(manifold.Select(c => c.Point).ToArray(),
                    controller.Mode, ControllerMode.Grounded, !plan.Still,
                    canStep: j => CanStep(manifold[j]), checkSupport: true, onSupport: (j, notify) =>
                    {
                        if (notify) orientation.Observe(manifold[j].Point.Position);
                        Observe(manifold[j]);
                    });
                contact = support.Contact;
                speed = support.SurfaceVelocity;
            }
            var movement = new CharacterMovement(plan.Forward, plan.VelocityMod, speed, FollowRagdoll: frame.FollowRagdoll);
            var dispatch = controller.Step(contact, movement,
                ProxyMoveFinish.Position(phantom, Body.Offset), input, scene.Gravity, plan.StepDelta,
                request, scene.GroundNormalZ, acrobatics: acrobatics, initialVelocity: Impulse.Rate,
                velocityTime: Impulse.Time, cachedSupport: refresh ? null : supported);
            controller = dispatch.State;
            request = null;
            hit |= dispatch.Hit;
            supported = dispatch.Supported;
            var integration = ProxyIntegration.Step(settings, phantom.Translation, dispatch.State.Motion.Velocity,
                old, plan.StepDelta, Body.Sensitivity, cast, !plan.Still, frame.QuickSim, CanStep,
                manifold, Observe, orientation, controller.Mode, history: scene.History);
            steps[i] = new(refresh, contact, dispatch, integration, Enumerable.Range(0, 4).Select(orientation!.Height).ToArray());
            var last = integration.Advances[^1];
            contact = contact with
            {
                Normal = last.ControllerNormal,
                Potential = contact.Potential || integration.Advances.Any(a => a.PotentialSupport),
                CanJump = contact.CanJump || integration.Advances.Any(a => a.CanJump)
            };
            manifold = last.Manifold;
            phantom.Translation = integration.Position;
            scene.Store(Body, phantom, false);
            velocity = integration.Velocity;
            old = integration.PreviousDisplacement;
        }
        var tilt = orientation!.Update(Tilt, Body.Rotation.HasFlag(RotationFlags.CanPitch),
            Body.Rotation.HasFlag(RotationFlags.CanRoll), false, time, true, scene.TiltFraction);
        var finish = ProxyMoveFinish.Publish(phantom, Body.Offset, actor, hit, controller.Motion.FallStartZ, adjustFallDamage);
        var state = this with
        {
            Phantom = phantom, Velocity = velocity, PreviousDisplacement = old, Manifold = manifold,
            Impulse = Impulse.Advance(frame.Delta),
            RotationCenter = plan.Commanded && PushCount != 0 ? default : RotationCenter,
            PushCount = plan.Commanded ? 0 : PushCount,
            Tilt = tilt, Yaw = yaw, TiltTime = time > 0 ? time - frame.Delta : time, Forward = plan.Forward,
            Surface = surface, TryStep = steps[^1].Integration.Advances[^1].TryStep, Orientation = orientation,
            Contact = contact, SurfaceVelocity = speed, Supported = supported, Controller = controller, Pending = null
        };
        return new(state, plan, steps, finish);
    }
}
