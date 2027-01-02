using System.Numerics;
using HKFBX.Hkx;
using HKFBX.Model;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;
using static HKX2.MotionType;
using Xunit;

namespace HKSK.Tests;

public sealed class SimulationTests
{
    [Fact]
    public void SwimmingPlayerCanRequestAJumpAfterDispatchFailsUnlessTheGraphOwnsIt()
    {
        CharacterJump? Rejected(JumpActionTarget target, bool swim, bool graph = false) =>
            CharacterJump.FromAction(target, 1, swim, actionAccepted: false, forceJumpFromGraph: graph);
        var swim = CharacterJump.FromAnimation(1, true, false, false);
        Assert.NotNull(swim);
        Assert.Equal(swim, Rejected(JumpActionTarget.SelfPlayer, true));
        Assert.Null(Rejected(JumpActionTarget.SelfPlayer, true, graph: true));
        Assert.Null(Rejected(JumpActionTarget.SelfPlayer, false));
        Assert.Null(Rejected(JumpActionTarget.SelfNpc, true));
        Assert.Null(CharacterJump.FromAction(JumpActionTarget.OtherMount, 1, true, actionAccepted: true));
        Assert.Null(CharacterJump.FromAction(JumpActionTarget.SelfNpc, 1, false, true, gettingOnOffMount: true));
        Assert.Equal(swim, CharacterJump.FromAction(JumpActionTarget.SelfNpc, 1, true, actionAccepted: true));
    }

    [Fact]
    public void ControllerYawExpiresAfterItsLastPartialIntervalAndCancelsOnMovement()
    {
        var modifier = new ControllerYaw(1.25f, .02f);
        var frame = new ControllerFrame(.05f, new(.05f, 0, 0), 0);
        Assert.Equal(0, (frame with { Delta = .0001f }).Plan(ref modifier).Count);
        Assert.Equal(new ControllerYaw(1.25f, .02f), modifier);
        var plan = frame.Plan(ref modifier);
        Assert.Equal(.02f * 1.25f, plan.AdjustedYaw);
        Assert.Equal(new ControllerYaw(1.2f, .02f - .05f), modifier);
        Assert.Equal(0, frame.Plan(ref modifier).AdjustedYaw);
        Assert.Equal(0, modifier.Rate);
        modifier = new(1, 1);
        Assert.Equal(0, (frame with { Displacement = new(.051f, 0, 0) }).Plan(ref modifier).AdjustedYaw);
        Assert.Equal(default, modifier);
    }

    [Fact]
    public void PhantomUsesPriorTiltWithoutRotatingItsTranslationOrTheMovementForward()
    {
        var plan = new ControllerFrame(.03f, default, MathF.PI * .5f).Plan();
        var position = new Vector3(1, 2, 3);
        var frame = Matrix4x4.CreateTranslation(position);
        ControllerTilt tilt = new(.5f, 0, 1);
        Assert.False(ControllerRotation.Apply(ref frame, plan.Rotation, tilt, RotationFlags.None));
        Assert.Equal(Matrix4x4.CreateTranslation(position), frame);
        Assert.True(ControllerRotation.Apply(ref frame, plan.Rotation, tilt, RotationFlags.Quadruped));
        Assert.Equal(0, frame.M23);
        Assert.True(ControllerRotation.Apply(ref frame, plan.Rotation, tilt, RotationFlags.CanPitch));
        Assert.Equal(position, frame.Translation);
        Assert.InRange(frame.M23, -.48f, -.47f);
        Assert.Equal(0, plan.Forward.Z);
        Assert.InRange(plan.Forward.X, -1.00001f, -.99999f);
    }

    [Fact]
    public void QuadrupedCombinesOrderedContactHeightsAndProbesOnlyTheMissingEnd()
    {
        var geometry = new ControllerGeometry(.25f, 1.5f, .375f);
        Assert.Equal(.40572882f, geometry.Reach);
        var model = new QuadrupedTilt(geometry, Matrix4x4.Identity);
        model.Observe(new(-1, 1, 1));
        model.Observe(new(1, 1, 3));
        model.Observe(new(1, 1, 2.5f));
        Assert.Equal(2.25f, model.Height(0));
        Assert.Null(model.Height(1));
        Assert.Equal(1, model.Height(2));
        Assert.Equal(2.75f, model.Height(3));
        int casts = 0;
        var tilt = model.Update(new(0, 0, 1.5f), true, true, false, .03f, true, (from, to) =>
        {
            casts++;
            Assert.Equal(new Vector3(0, -.5f, .25f), from);
            Assert.Equal(new Vector3(0, -.5f, -2.25f), to);
            return null;
        });
        Assert.Equal(1, casts);
        Assert.Null(model.Height(1));
        Assert.Equal(new ControllerTilt(-.82030475f, .82030475f, 1), tilt);
    }

    [Fact]
    public void RejectedStepChangesPitchProbeOriginsBeyondTheCurrentContactPass()
    {
        var geometry = new ControllerGeometry(.25f, 1.5f, .375f);
        var tilt = new QuadrupedTilt(geometry, Matrix4x4.Identity);
        var query = new ProxyStep(Matrix4x4.Identity, default, new(0, .5f, .25f), new(0, -.5f, .25f),
            geometry.Radius, geometry.Rise, geometry.Reach, true);
        tilt.Observe(new(0, .5f, .1f));
        var rejected = query.CheckBox(new(.3f, .5f, .1f), Vector3.UnitX,
            Matrix4x4.CreateTranslation(.8f, 0, .3f), new(.475f), .025f, orientation: tilt);
        Assert.False(rejected.Allowed);
        Assert.Null(rejected.LocalRay);
        Assert.Equal(.1f, tilt.Height(0));
        tilt.ResetHeights();
        List<Vector3> origins = [];
        tilt.Update(new(0, 0, 1), true, true, false, .03f, true, (from, _) =>
        {
            origins.Add(from);
            return .5f;
        });
        Assert.Equal(new[] { .625f, .625f, .25f, .25f }, origins.Select(v => v.Z));
    }

    [Fact]
    public void QuadrupedTestsTheBoxFromTheNearestRaisedCapsuleEnd()
    {
        var query = new ProxyStep(Matrix4x4.Identity, default, new(0, .5f, .25f), new(0, -.5f, .25f),
            .25f, .3f, .125f, true);
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        ProxyPoint wall = new(new(.2f, .5f, .1f), -Vector3.UnitX, .05f, new(default, default, default, MOTION_FIXED));
        StepDecision Cast(float top) => query.CheckBox(wall.Position, wall.Normal,
            Matrix4x4.CreateTranslation(.7f, 0, top-.5f), new(.475f, 1, .475f), .025f);
        var low = Cast(.25f);
        var high = Cast(.8f);
        Assert.Equal(0, low.CapsuleEnd);
        Assert.Equal(.8f, low.LocalRay!.Value.Start.Z);
        Assert.True(low.Allowed);
        Assert.False(high.Allowed);
        Assert.Equal(.53333336f, high.LocalRay!.Value.Fraction);
        ProxySupport Support(StepDecision decision) => model.Check([wall], ControllerMode.Grounded,
            ControllerMode.Grounded, true, canStep: _ => decision.Allowed);
        Assert.True(Support(low).TryStep);
        Assert.False(Support(high).Contact.Potential);
    }

    [Fact]
    public void StairHitCanNotifyTheQuadrupedEvenWhenTheFloorOwnsTheMaterial()
    {
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var query = new ProxyStep(Matrix4x4.Identity, default, new(0, .5f, .25f), new(0, -.5f, .25f),
            .25f, .3f, .125f, true);
        ProxyBody body = new(default, Vector3.UnitX, Vector3.UnitZ, MOTION_KEYFRAMED);
        ProxyPoint floor = new(new(0, -.5f, 0), Vector3.UnitZ, .05f, body);
        ProxyPoint wall = new(new(.3f, .5f, .4f), -Vector3.UnitX, .05f, body, 2);
        var hit = query.CheckBox(wall.Position, wall.Normal, Matrix4x4.CreateTranslation(.8f, 0, .3f),
            new(.475f, 1, .475f), .025f, () => true);
        Assert.Equal(.8f, hit.LocalRay!.Value.Fraction);
        var tilt = new QuadrupedTilt(new(.25f, 1.5f, .3f), Matrix4x4.Identity);
        ProxySurface surface = default;
        ProxyPoint[] points = [floor, wall];
        var result = model.Check(points, ControllerMode.Grounded, ControllerMode.Grounded, true,
            canStep: _ => hit.Allowed, checkSupport: true, onSupport: (i, notify) =>
            {
                if (notify) tilt.Observe(points[i].Position);
                surface = surface.Observe(points[i], (uint)(i + 1), id => id == 2);
            });
        Assert.True(result.TryStep);
        Assert.Equal(new ProxySurface(1, 1, Vector3.UnitX, false), surface);
        Assert.Equal(.4f, tilt.Height(0));
        Assert.Null(tilt.Height(1));
    }

    [Fact]
    public void SteepContactCanSupportTheControllerWithoutPermittingAJump()
    {
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        ProxyBody body = new(default, default, default, MOTION_FIXED);
        ProxyPoint slope = new(default, new(.9797959f, 0, .2f), .05f, body);
        var blocked = model.Check([slope], ControllerMode.Grounded, ControllerMode.Grounded, true, canStep: _ => false);
        Assert.Equal(SurfaceSupport.Sliding, blocked.Contact.Surface);
        Assert.True(blocked.Contact.Veto);
        Assert.True(blocked.Contact.Resolve(false, default).Supported);
        Assert.False(blocked.Contact.CanJump);
        var step = model.Check([slope], ControllerMode.Grounded, ControllerMode.Grounded, true, canStep: _ => true);
        Assert.True(step.TryStep);
        Assert.True(step.Contact.CanJump);
        Assert.True(step.Contact.Normal.Z > .7f);
        var changed = model.Check([slope], ControllerMode.Grounded, ControllerMode.InAir, true, canStep: _ => true);
        Assert.True(changed.TryStep);
        Assert.False(changed.Contact.CanJump);
    }

    [Fact]
    public void MoveFinishUsesTheControllerForDistanceButActorZForImmersion()
    {
        var actor = new MoveFinishActor(new(0, 0, 10), 80, 100, PreserveZ: true);
        var frame = Matrix4x4.CreateTranslation(1, 0, 1);
        var offset = new Vector3(.25f, 0, .5f);
        var wet = ProxyMoveFinish.Publish(frame, offset, actor, true, 340);
        Assert.True(wet.EventPosition.Z > 34);
        Assert.Equal(10, wet.ActorPosition.Z);
        Assert.False(wet.HitPending);
        Assert.Equal(0, wet.Damage);
        var dry = ProxyMoveFinish.Publish(frame, offset, actor with { WaterLevel = 79 }, true, 340, d => d);
        Assert.InRange(dry.Damage, .31f, .33f);
        var unloaded = ProxyMoveFinish.Publish(frame, offset, actor with { Has3D = false }, true, 340);
        Assert.True(unloaded.HitPending);
        Assert.Equal(actor.Position, unloaded.ActorPosition);
        var flying = ProxyMoveFinish.Publish(frame, offset, actor with { Flies = true, WaterLevel = -10 }, true, 340);
        Assert.False(flying.HitPending);
        Assert.Equal(0, flying.Damage);
    }

    [Fact]
    public void RotatingSurfacesWithCloseNormalsCanHaveDistinctContactVelocities()
    {
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var start = new Vector3(.25f, -.5f, 1.25f);
        var floor = new ProxyHalfSpace(start, Vector3.UnitZ, .05f);
        var slope = new ProxyHalfSpace(start, new(0, .1f, MathF.Sqrt(.99f)), .05f);
        ProxyAdvance Advance(bool rotate)
        {
            var a = new ProxyBody(new(0, 0, 1), default, rotate ? new(0, 0, 2) : default, MOTION_KEYFRAMED);
            var b = new ProxyBody(new(.5f, -.25f, 1), default, rotate ? new(1, -.25f, -.5f) : default, MOTION_KEYFRAMED);
            return ProxyIntegration.Step(model, start, default, default, .125f, .25f,
                q => [floor.CastSphere(q, .075f, .25f, 0, a), slope.CastSphere(q, .075f, .25f, 1, b)],
                true, quick: true).Advances[0];
        }
        Assert.Equal(1, Assert.Single(Advance(false).Refreshed).SurfaceId);
        var rotating = Advance(true);
        Assert.Equal(2, rotating.Refreshed.Length);
        Assert.Equal(new Vector3(1, .5f, 0), rotating.Constraints[0].Velocity);
    }

    [Fact]
    public void SimultaneousFloorAndWallImpactRetainsTheWallAcrossFrames()
    {
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var start = new Vector3(.25f, -.5f, 1.25f);
        var floor = new ProxyHalfSpace(start, Vector3.UnitZ, .125f);
        var wall = new ProxyHalfSpace(start, -Vector3.UnitX, .125f);
        var body = new ProxyBody(default, default, default, MOTION_FIXED);
        IEnumerable<ProxyCastHit> Cast(ProxySweep q) =>
        [
            new(0, q.Start, floor.Normal, body, floor.Cast(q, .075f)),
            new(1, q.Start, wall.Normal, body, wall.Cast(q, .075f))
        ];
        var impact = ProxyIntegration.Step(model, start, new(2, 2, -2), default, .125f, .25f,
            Cast, true, canStep: _ => false);
        Assert.Equal(1, Assert.Single(impact.Advances[0].Manifold).SurfaceId);
        var previous = impact.Advances[^1].Manifold;
        Assert.Equal(new[] { 1, 0 }, previous.Select(c => c.SurfaceId));
        Assert.True(previous[0].Point.Distance > previous[1].Point.Distance);
        var slide = ProxyIntegration.Step(model, impact.Position, new(1, -2, -1), impact.PreviousDisplacement,
            .125f, .25f, Cast, true, canStep: _ => false, previous: previous);
        Assert.Equal(new[] { 1, 0 }, slide.Advances[0].Refreshed.Select(c => c.SurfaceId));
        Assert.Equal(impact.Position.X, slide.Position.X);
        Assert.True(slide.Position.Y < impact.Position.Y);
    }

    [Fact]
    public void CachedSupportKeepsOldAnchorsWhileThePhantomAndActorOffsetRotate()
    {
        var geometry = new ControllerGeometry(.25f, 1.5f, .375f);
        var settings = new ProxyManifold(geometry.NormalThreshold, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var body = new QuadrupedBody(geometry, new(0, .5f, .25f), new(0, -.5f, .25f), new(0, .25f, .375f),
            settings, 1, RotationFlags.Quadruped | RotationFlags.CanPitch);
        var start = new Vector3(0, 0, 1.25f);
        var floor = new ProxyHalfSpace(start, Vector3.UnitZ, .05f);
        var fixedBody = new ProxyBody(default, default, default, MOTION_FIXED);
        var scene = new ProxyScene(new(0, 0, -9.81f), q => [floor.CastSphere(q, .075f, .25f, 0, fixedBody)],
            _ => throw new InvalidOperationException(), _ => 1, _ => false,
            (_, _) => throw new InvalidOperationException(), (_, _) => .2f);
        var state = new QuadrupedProxy(body, Matrix4x4.CreateTranslation(start), default, default,
            [new(0, new(new(0, 0, .95f), Vector3.UnitZ, .05f, fixedBody))], new(0, 0, .25f));
        var actor = new MoveFinishActor(default, -500, 100);
        var first = state.Step(new(.03f, default, 0), scene, actor);
        var turn = new ControllerFrame(.03f, default, 1);
        var cached = first.State.Step(turn, scene, actor);
        var fresh = first.State.Step(turn with { ForceSupport = true }, scene, actor);
        Assert.False(cached.Steps[0].Refreshed);
        Assert.Equal(first.Steps[0].Integration.Advances[0].OrientationAnchors,
            cached.Steps[0].Integration.Advances[0].OrientationAnchors);
        Assert.NotEqual(cached.Steps[0].Integration.Advances[0].OrientationAnchors[0],
            fresh.Steps[0].Integration.Advances[0].OrientationAnchors[0]);
        Assert.Equal(start, cached.State.Phantom.Translation);
        Assert.NotEqual(first.Finish!.Value.ActorPosition, cached.Finish!.Value.ActorPosition);
    }

    [Fact]
    public void JumpSurvivesASkippedFrameThenLaunchesAndLandsOnIntegratedSupport()
    {
        var geometry = new ControllerGeometry(.25f, 1.5f, .375f);
        var settings = new ProxyManifold(geometry.NormalThreshold, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var body = new QuadrupedBody(geometry, new(0, .5f, .25f), new(0, -.5f, .25f),
            new(0, 0, .375f), settings, 1, RotationFlags.Quadruped);
        var start = new Vector3(0, 0, 1.25f);
        var plane = new ProxyHalfSpace(start, Vector3.UnitZ, .05f);
        var floor = new ProxyBody(default, default, default, MOTION_FIXED);
        var scene = new ProxyScene(new(0, 0, -9.81f), q => [plane.CastSphere(q, .075f, .25f, 0, floor)],
            _ => throw new InvalidOperationException(), _ => 1, _ => false, (_, _) => 1, (_, _) => null);
        var proxy = new QuadrupedProxy(body, Matrix4x4.CreateTranslation(start), default, default,
            [new(0, new(new(0, 0, .95f), Vector3.UnitZ, .05f, floor))], default);
        var actor = new MoveFinishActor(default, -500, 100);
        var request = CharacterJump.FromMovementMessage(64, true, false);
        var skip = proxy.Step(new(0, default, 0), scene, actor, request);
        Assert.Null(skip.Finish);
        Assert.Equal(request, skip.State.Pending);
        var takeoff = skip.State.Step(new(.05f, new(3, 1, 0), 0), scene, actor);
        Assert.Equal(ControllerMode.Jumping, takeoff.Steps[0].Dispatch.State.Mode);
        Assert.Equal(ControllerMode.InAir, takeoff.Steps[1].Dispatch.State.Mode);
        Assert.Null(takeoff.State.Pending);
        proxy = takeoff.State;
        int impacts = 0;
        float peak = start.Z;
        for (int i = 0; i < 60; i++)
        {
            var result = proxy.Step(new(1f / 30, default, 0), scene, actor);
            proxy = result.State;
            peak = Math.Max(peak, proxy.Phantom.Translation.Z);
            if (result.Steps[0].Dispatch.Hit)
            {
                impacts++;
                Assert.Equal(23, i);
                Assert.Equal(1.2445134f, proxy.Phantom.Translation.Z);
            }
            Assert.False(result.Finish!.Value.HitPending);
        }
        Assert.Equal(2.0598774f, peak);
        Assert.Equal(1, impacts);
        Assert.Equal(ControllerMode.Grounded, proxy.Controller.Mode);
        // Native penetration recovery approaches the keep distance over many frames.
        Assert.Equal(1.2497607f, proxy.Phantom.Translation.Z);
    }

    [Fact]
    public void ResidualVelocityEnablesSplittingWithoutCancellingYawOrRenewingATie()
    {
        var impulse = default(ControllerImpulse).Offer(new(0, 5, 0), .25f);
        Assert.Equal(impulse, impulse.Offer(new(0, -10, 0), .5f));
        var yaw = new ControllerYaw(.75f, .125f);
        var input = new ControllerFrame(.05f, new(.05f, 0, 0), 0, TryStep: true);
        var plan = input.Plan(ref yaw, impulse.Rate);
        Assert.Equal(2, plan.Count);
        Assert.False(plan.Commanded);
        Assert.False(plan.Still);
        Assert.Equal(.01875f, plan.AdjustedYaw);
        Assert.Equal(new ControllerYaw(.7f, .1f), yaw);
        var still = input.Plan(ref yaw, new(.001f, -.001f, .001f));
        Assert.True(still.Still);
        Assert.Equal(1, still.Count);
    }

    [Fact]
    public void BlockedJumpRequestsLandBeforeTheUnsupportedDropStarts()
    {
        var geometry = new ControllerGeometry(.25f, 1.5f, .375f);
        var settings = new ProxyManifold(geometry.NormalThreshold, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var body = new QuadrupedBody(geometry, new(0, .5f, .25f), new(0, -.5f, .25f),
            new(0, 0, .375f), settings, 1, RotationFlags.Quadruped);
        var scene = new ProxyScene(new(0, 0, -9.81f), _ => [], _ => throw new InvalidOperationException(),
            _ => 1, _ => false, (_, _) => null, (_, _) => null);
        var proxy = new QuadrupedProxy(body, Matrix4x4.CreateTranslation(0, 0, 2), default, default, [], default);
        var actor = new MoveFinishActor(default, -500, 100);
        var frame = new ActorFrame(.016f, default, 0, .025f, 1);
        var blocked = frame.Step(proxy, scene, actor, CharacterJump.FromMovementMessage(64, true, false));
        Assert.False(blocked.Proxy.Steps[0].Dispatch.Hit);
        Assert.Equal(new ActorAirRequest(ActorAirAction.Land, false, 0), blocked.Request);
        var drop = frame.Step(blocked.Proxy.State, scene, actor);
        Assert.Equal(ControllerMode.InAir, drop.Proxy.State.Controller.Mode);
        Assert.Null(drop.Request);
        var falling = frame.Step(drop.Proxy.State, scene, actor);
        Assert.Equal(new ActorAirRequest(ActorAirAction.Fall, false, null), falling.Request);
        Assert.Equal(falling.Request, frame.Step(falling.Proxy.State, scene, actor).Request);
    }

    [Fact]
    public void QuickProxyRetainsTheUnclippedProposalButPublishesOnlyAcceptedTravel()
    {
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var start = new Vector3(.25f, -.5f, 1.25f);
        var scene = new ProxyHalfSpace(start, Vector3.UnitZ, .125f);
        ProxyResult Run(bool quick, Vector3 previous = default) =>
            ProxyIntegration.Step(model, start, new(1, 0, -2), previous, .125f, scene.Normal,
                new(default, default, default, MOTION_FIXED), query => scene.Cast(query, .075f), true, quick);

        var quick = Run(true);
        Assert.Single(quick.Advances);
        Assert.Equal(new Vector3(.2875f, -.5f, 1.175f), quick.Position);
        Assert.Equal(new Vector3(.125f, 0, -.25f), quick.PreviousDisplacement);
        Assert.Equal(.0875f, quick.Remaining);
        var full = Run(false);
        Assert.Equal(2, full.Advances.Length);
        Assert.Equal(quick.Position, full.Advances[0].Position);
        Assert.Equal(0, full.Remaining);
        Assert.Equal(0, full.Velocity.Z);
        Assert.True(full.Position.X > quick.Position.X);
        Assert.Equal(quick.Position.Z, full.Position.Z);
        var predicted = Run(false, quick.PreviousDisplacement);
        Assert.Empty(full.Advances[0].Constraints);
        Assert.Single(predicted.Advances[0].Constraints);
        Assert.Equal(full.Position, predicted.Position);
    }

    [Fact]
    public void ProxyStopsAtFirstImpactBeforeResolvingTheRemainingSlide()
    {
        ProxyPlane floor = new(Vector3.UnitZ, 0, new(0, 0, .5f));
        Vector3 velocity = new(3, 0, -1.5f);
        var partial = ProxySimplex.Solve(new(0, 0, .125f), velocity, .125f, 0, 10, [floor]);
        Assert.Equal(.0625f, partial.Elapsed);
        Assert.Equal(velocity, partial.Velocity);
        Assert.False(partial.Interactions[0].Touched);
        var full = ProxySimplex.Solve(new(0, 0, .125f), velocity, .125f, .125f, 10, [floor]);
        Assert.Equal(new Vector3(.375f, 0, .0625f), full.Position);
        Assert.Equal(new Vector3(3, 0, .5f), full.Velocity);
        Assert.True(full.Interactions[0].Touched);
        Assert.Equal(.0625f, full.Interactions[0].Time);
    }

    [Fact]
    public void SlidingAlongTwoWallsCanEndInAMovingCorner()
    {
        ProxyPlane[] walls = [new(Vector3.UnitX, 0), new(Vector3.UnitY, 0)];
        var edge = ProxySimplex.Solve(default, new(-1, -2, -3), .125f, .125f, 10, walls);
        Assert.Equal(new Vector3(0, 0, -3), edge.Velocity);
        var corner = ProxySimplex.Solve(default, new(-1, -2, -3), .125f, .125f, 10,
            [.. walls, new(Vector3.UnitZ, 0, Vector3.UnitZ)]);
        Assert.Equal(Vector3.UnitZ, corner.Velocity);
        Assert.Equal(new Vector3(0, 0, .125f), corner.Position);
        Assert.All(corner.Interactions, c => Assert.Equal(.125f, c.Time));
    }

    [Fact]
    public void ControllerFrameSplitsAtFiftyMillisecondsWithoutDoublingVelocity()
    {
        var frame = new ControllerFrame(.05f, new(3, 1, 0), 0);
        var plan = frame.Plan();
        Assert.Equal(2, plan.Count);
        Assert.Equal(.025f, plan.StepDelta);
        Assert.Equal(new Vector3(1.5f, .5f, 0), plan.Displacement);
        Assert.Equal(-Vector3.UnitY, plan.Forward);
        var quick = (frame with { QuickSim = true }).Plan();
        Assert.Equal(1, quick.Count);
        Assert.Equal(quick.VelocityMod, plan.VelocityMod);
        Assert.Equal(1, (frame with { Delta = MathF.BitDecrement(.05f) }).Plan().Count);
        Assert.Equal(0, (frame with { Delta = .0001f }).Plan().Count);
        var small = frame with { Displacement = Vector3.UnitX };
        Assert.Equal(1, small.Plan().Count);
        Assert.Equal(2, (small with { TryStep = true }).Plan().Count);
        var idle = (frame with { FixedBodyStep = true, Displacement = Vector3.Zero }).Plan();
        Assert.Equal(.016f, idle.StepDelta);
        Assert.False(idle.RefreshSupport(ControllerMode.Grounded, new(1, -1, 4), Vector3.UnitZ));
        Assert.True(idle.RefreshSupport(ControllerMode.Grounded, new(1, 1, 4), Vector3.UnitZ));
    }

    [Fact]
    public void ControllerClearsBlockedRequestsAndDefersSupportAfterTakeoff()
    {
        var state = new ControllerState(ControllerMode.Grounded, default);
        var floor = new ControllerContact(SurfaceSupport.Supported, true, false, Vector3.UnitZ, .6f, true);
        var movement = new CharacterMovement(Vector3.UnitY, new(1, -3, 0), Vector3.Zero);
        var jump = CharacterJump.FromAnimation(1, false, false, false);
        ControllerResult Step(float vz, CharacterJump? request = null, bool canJump = true)
        {
            var result = state.Step(floor with { CanJump = canJump }, movement, new(0, 0, 2),
                new(0, 0, vz), new(0, 0, -9.81f), 1f/30, request);
            state = result.State;
            return result;
        }
        Assert.True(Step(0, jump, false).JumpPendingAtIntegration);
        Assert.Equal(ControllerMode.Grounded, Step(0).State.Mode);
        Assert.Equal(ControllerMode.Jumping, Step(0, jump).State.Mode);
        var takeoff = Step(0);
        Assert.Equal(ControllerMode.InAir, takeoff.State.Mode);
        Assert.Equal(3.794176f, takeoff.State.Motion.Velocity.Z);
        Assert.True(takeoff.BeforeDispatch.Supported);
        Assert.False(takeoff.Supported);
        Assert.True(Step(1).State.Jumping);
        var descending = Step(-1);
        Assert.False(descending.State.Jumping);
        Assert.False(descending.Supported);
        Assert.Equal(ControllerMode.InAir, descending.State.Mode);
        var landing = Step(-2);
        Assert.True(landing.Hit);
        Assert.Equal(ControllerMode.Grounded, landing.State.Mode);
        Assert.Equal(0, landing.State.Motion.FallTime);
    }

    [Fact]
    public void UnsupportedGroundCastsOnlyAfterTheRecoveryAnchorExpires()
    {
        var gravity = new Vector3(.125f, 0, -9.81f);
        var position = new Vector3(0, -2, 1.75f);
        var movement = new CharacterMovement(new(.6f, .8f, .25f), new(1, -3, 5), Vector3.Zero);
        var ground = new GroundInput(position, new(1.125f, -2.25f, 3.75f), Vector3.UnitZ, false, false, .6f,
            RecoveryPosition: position with { X = .9144f });
        int casts = 0;
        GroundResult Step(GroundInput input, float? hit = null, bool jump = false) =>
            movement.StepGround(input, gravity, 1f/30, jump, (from, to) =>
            {
                casts++;
                Assert.Equal(position, from);
                Assert.Equal(position - Vector3.UnitZ, to);
                return hit;
            }, gravityFactor: .875f);
        Assert.Equal(ground.RecoveryPosition, Step(ground).RecoveryPosition);
        var expired = Step(ground with { RecoveryPosition = position with { X = MathF.BitIncrement(.9144f) } });
        Assert.Null(expired.RecoveryPosition);
        Assert.Equal(GroundTransition.Grounded, expired.Transition);
        Assert.Equal(GroundTransition.JumpPending, Step(ground, jump: true).Transition);
        ground = ground with { RecoveryPosition = null };
        Assert.Equal(GroundTransition.Jumping, Step(ground with { CanJump = true }, jump: true).Transition);
        Assert.Equal(0, casts);
        Assert.False(Step(ground, .6f).AllowJumpNoContact);
        Assert.True(Step(ground, .5f).AllowJumpNoContact);
        var miss = Step(ground);
        Assert.Equal(3, casts);
        Assert.Equal(GroundTransition.Falling, miss.Transition);
        Assert.Equal(new Vector3(1.1299219f, -2.25f, -.38626876f), miss.Motion.Velocity);
        Assert.Equal(1f/30, miss.Motion.FallTime);
    }

    [Fact]
    public void GroundContactWinsOverAnotherJumpAndLongFallRecoveryUsesStrictThresholds()
    {
        var start = new JumpAirState(new(2, 1, -3), .1f, 1);
        var position = new Vector3(3, 5, 0);
        JumpAirResult Step(JumpAirState air, bool support = false, bool requested = false) =>
            air.Step(position, new(0, 0, -9.81f), 1, .05f, support, requested);
        var near = start with { FallStartZ = MathF.BitDecrement(.1f) };
        var late = near with { FallTime = MathF.BitIncrement(1) };
        Assert.Equal(JumpAirTransition.Airborne, Step(near).Transition);
        Assert.Equal(JumpAirTransition.Airborne, Step(late with { FallStartZ = .1f }).Transition);
        Assert.Equal(JumpAirTransition.Airborne, Step(late, requested: true).Transition);
        Assert.Equal(new JumpAirResult(late with { FallTime = 0 }, JumpAirTransition.Recovered, position), Step(late));
        Assert.Equal(new JumpAirResult(late with { FallTime = 0 }, JumpAirTransition.Supported),
            Step(late, support: true, requested: true));
        Assert.Equal(0, (late with { FallStartZ = 0 }).FallDistance(-10));
    }

    [Fact]
    public void JumpUsesTheAcceptedRequestHeightAndReplacesIncomingVerticalSpeed()
    {
        Assert.Null(CharacterJump.FromMovementMessage(16, false, false));
        Assert.Null(CharacterJump.FromAnimation(1, false, false, true));
        var path = CharacterJump.FromMovementMessage(16, true, false)!.Value;
        var animation = CharacterJump.FromAnimation(1, false, false, false)!.Value;
        var gravity = new Vector3(0, 0, -9.81f);
        var incident = new Vector3(-1.25f, 3.125f, -12);
        Assert.Null(path.LaunchFromGround(false, -2.75f, incident, gravity, 1));
        var launch = path.LaunchFromGround(true, -2.75f, incident, gravity, 1)!.Value;
        Assert.Equal(launch, path.LaunchFromGround(true, -2.75f, incident with { Z = 8 }, gravity, 1));
        Assert.Equal(new Vector3(-1.25f, 3.125f, 2.117813f), launch.Velocity);
        Assert.Equal(2 * launch.Velocity.Z, animation.LaunchFromGround(true, -2.75f, incident, gravity, 1)!.Value.Velocity.Z);
        Assert.Equal(-192.47594f, launch.FallStartZ);
        var same = launch.StepWithoutSupport(-2.75f, gravity, 1, .1f);
        var higher = launch.StepWithoutSupport(-2.5f, gravity, 1, .1f);
        Assert.True(same.Velocity.Z < higher.Velocity.Z);
        Assert.Equal(higher.FallStartZ, higher.StepWithoutSupport(-3, gravity, 1, .1f).FallStartZ);
    }

    private readonly Skeleton rig = new()
    {
        Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)]
    };

    private MotionClip Clip(string name, float duration = 1, float x = 0, SyncPoint[]? points = null,
        Cue[]? cues = null, RootMotion? motion = null, BoneTransform[]? keys = null)
    {
        var pose = new BoneTransform(new(x, 0, 0), Quaternion.Identity, Vector3.One);
        keys ??= [pose, pose];
        return new(name, rig, new()
        {
            Duration = duration, TrackCount = 1, FrameCount = keys.Length,
            FrameDuration = duration / (keys.Length - 1), Transforms = keys,
            RootMotion = motion ?? RootMotion.None
        }, points: points, cues: cues);
    }

    [CorpusFact]
    public void DragonTakeOffRepeatsOnlyEmbeddedMotionAndPublishesTheMissingBone()
    {
        var rig = HkxAnimationFile.ReadSkeleton(Corpus.Path_("actors", "dragon", "character assets", "skeleton.hkx"));
        var path = Corpus.Path_("actors", "dragon", "animations", "mttakeoff45.hkx");
        UncompressedAnimation.Read(path, out _, out var embedded, out var binding);
        var reference = Assert.IsType<hkaDefaultAnimatedReferenceFrame>(embedded);
        var clip = MotionClip.FromSpline("CLIP_TakeOff_Default", rig, binding!, false,
            reference: new(reference.m_duration, Vector3.UnitZ, reference.m_referenceFrameSamples))
            .WithCrop(.6666667f, 0).WithExtraction(ExtractionMode.ContinueAtEnd);
        Assert.False(clip.Generate(0, BoneTransform.Identity, BoneTransform.Identity).Has(83));
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(clip.CropStart, player.Snapshot().Clocks.Single().Local);
        for (int i = 0; i < 131; i++) player.Step(1d / 30);
        var final = player.Step(1d / 30).Publish(rig);
        Assert.Equal(5, final.Clocks.Single().Local);
        Assert.Equal(0, final.Clocks.Single().Rate);
        Assert.Equal(68.26709f, final.Extracted!.Value.Translation.Y);
        Assert.Equal(rig.Bones[83].ReferencePose.Translation, final.Local[83].Translation);
        Assert.Empty(final.Crossings);
        player.Transition(clip, new Fade(.1));
        var echo = player.Step(1d / 30);
        Assert.False(echo.Has(83));
        Assert.True(echo.Publish(rig).Has(83));
        Assert.Equal(rig.Bones[83].ReferencePose.Translation, echo.Local[83].Translation);
    }

    [CorpusFact]
    public void Draugr2GSIdleFillsTheLastBoneAfterCharacterScaling()
    {
        var skeleton = HkxAnimationFile.ReadSkeleton(Corpus.Path_("actors", "draugr", "character assets", "skeleton.hkx"));
        var path = Corpus.Path_("actors", "draugr", "animations", "2gsidle.hkx");
        UncompressedAnimation.Read(path, out _, out _, out var binding);
        var clip = MotionClip.FromSpline("2GS_Idle", skeleton, binding!, fillMissing: true).WithPlayback(.15, .8, []);
        Assert.Equal(83, clip.Spline!.TrackCount);
        var pose = clip.Generate(.15, BoneTransform.Identity, BoneTransform.Identity, .75f);
        Assert.True(pose.Has(83));
        Assert.Equal(skeleton.Bones[83].ReferencePose, pose.Local[83]);
        Assert.Equal(new Vector3(.75f), pose.Local[0].Scale);
        var frame = new MotionPlayer(clip, nativeClocks: true).Step(.1);
        Assert.Equal(skeleton.Bones[83].ReferencePose, frame.Local[83]);
    }

    [Fact]
    public void InterleavedBindingUsesTrackStrideAndExchangesOnlyAuthoredBones()
    {
        var rest = BoneTransform.Identity with { Translation = new(7, 0, 0) };
        var skeleton = new Skeleton { Name = "partial", Bones = [
            new Bone("root", -1, rest), new Bone("left", 0, rest), new Bone("right", 0, rest)] };
        var mirror = new BoneMirror(skeleton, new() { m_mirrorAxis = Vector4.UnitX, m_bonePairMap = [0, 2, 1] });
        var track = new SampledAnimation
        {
            Duration = 1, FrameCount = 2, FrameDuration = 1, TrackCount = 1, TrackToBone = [2],
            Transforms = [BoneTransform.Identity, rest with { Translation = new(4, 0, 0) }]
        };
        var partial = new MotionClip("right", skeleton, track).WithMirror(mirror);
        var current = new MotionPlayer(partial, nativeClocks: true).Step(.25);
        Assert.False(current.Has(2));
        Assert.True(current.Has(1));
        Assert.Equal(-1, current.Local[1].Translation.X);
        var full = new MotionClip("base", skeleton, track, fillMissing: true);
        var overlay = new MotionClip("delta", skeleton, track, additive: true).WithMirror(mirror);
        var delta = MotionPlayer.ForMixer(overlay);
        var blend = new MotionMixer([new(MotionPlayer.ForMixer(full), 1), new(delta, .5f, 0)]);
        var mixed = blend.Step(.5);
        Assert.Equal([7f, 6f, 2f], mixed.Local.Select(b => b.Translation.X));
        Assert.Throws<NotSupportedException>(() => delta.Snapshot().Publish(skeleton));
        Assert.Throws<InvalidDataException>(() => new MotionClip("bad", skeleton, track with { TrackToBone = [3] }));
    }

    [Fact]
    public void SinglePlaySyncKeepsTheHeadAndTailWhileTheParentClockWraps()
    {
        MotionClip Once(string name, float duration, double marker) => new(name, rig, Clip(name, duration).Animation,
            loop: false, points: [new("hit", marker)]);
        var player = new BlenderPlayer([new(Once("a", 1, .25), .5f), new(Once("b", 2, .5), .5f)], 1);
        var parent = player.Current.Nodes[^1];
        Assert.False(parent.Cyclic);
        Assert.Equal(.375, Assert.Single(parent.Points).Time);
        var hit = player.Step(.375f);
        Assert.Equal([.25, .5], hit.Pose.Clocks.Select(c => c.Local));
        player.Step(1.125f);
        var after = player.Step(.375f);
        Assert.Equal(.375f, after.SyncTime);
        Assert.Equal([1d, 2d], after.Pose.Clocks.Select(c => c.Local));
        Assert.Equal([1.25f, 2.5f], after.Elapsed);
    }

    [Fact]
    public void RepeatedSharedMarkersFollowTheFirstActiveChildAndCanAddAFullPeriod()
    {
        var a = Clip("a", points: [new("L", .25), new("R", .75), new("R", .75)]);
        var b = Clip("b", points: [new("L", .25), new("R", .75)]);
        var first = new BlenderPlayer([new(a, .5f), new(b, .5f)], flags: 1).Current;
        var second = new BlenderPlayer([new(b, .5f), new(a, .5f)], flags: 1).Current;
        Assert.Equal(.5f, first.Frequency);
        Assert.Equal([new SyncPoint("L", .5), new("R", 1), new("R", 2)], first.Nodes[^1].Points);
        Assert.Equal(1, second.Frequency);
        Assert.Equal([new SyncPoint("L", .5), new("R", 1)], second.Nodes[^1].Points);
    }

    [Fact]
    public void MixerReclassifiesAnInterruptedEffectWhenItsNormalSourceRetires()
    {
        var body = MotionPlayer.ForMixer(Clip("body", x: 10));
        var slot = MotionPlayer.ForMixer(Clip("absolute", x: 4), machineClock: true);
        MotionClip Delta(string name, float x) => new(name, rig, Clip(name, x: x).Animation, additive: true);
        var mixer = new MotionMixer([new(body, 1), new(slot, .5f, 0)]);
        slot.Transition(Delta("a", 2), new Fade(.5));
        mixer.Step(.25);
        slot.Transition(Delta("b", 6), new Fade(.5));
        Assert.False(slot.Snapshot().Additive);
        Assert.Equal(["body", "b", "a", "absolute"], mixer.CollectClips(_ => null, 0).Select(c => c.Clip));
        var pose = mixer.Step(.25);
        Assert.True(slot.Snapshot().Additive);
        Assert.Equal(12, pose.Local[0].Translation.X);
        Assert.Equal(13, mixer.Step(.25).Local[0].Translation.X);
        Assert.Throws<NotSupportedException>(() => slot.Snapshot().Publish(rig));
    }

    [Fact]
    public void AdditiveDurationIsExcludedFromSyncUnlessTheOverlayIsMaster()
    {
        var body = Clip("body", 1, 3);
        var overlay = new MotionClip("overlay", rig, Clip("delta", 2, 4).Animation, additive: true);
        BlenderChild[] inputs = [new(body, .25f), new(overlay, .75f, 0)];
        var automatic = new BlenderPlayer(inputs, flags: 1).Step(.125f);
        var explicitMaster = new BlenderPlayer(inputs, flags: 1, master: 1).Step(.125f);
        Assert.Equal(1, automatic.Frequency);
        Assert.Equal(.5f, explicitMaster.Frequency);
        Assert.Equal([.125, .25], automatic.Pose.Clocks.Select(c => c.Local));
        Assert.Equal([.0625, .125], explicitMaster.Pose.Clocks.Select(c => c.Local));
        Assert.Equal(6, automatic.Pose.Local[0].Translation.X);
        Assert.Equal(automatic.Pose.Local, explicitMaster.Pose.Local);
    }

    [Fact]
    public void SparseDeltaContributesValidityWhereADenseDeltaOnlyChangesValues()
    {
        var identity = BoneTransform.Identity;
        var value = identity with { Translation = new(0, 3, 0) };
        var reference = identity with { Translation = new(0, 10, 0) };
        GeneratorPose body = new(identity, identity, [identity, default, default], Valid: [true, false, false]);
        GeneratorPose delta = new(identity, identity, [value, value, value], Additive: true);
        GeneratorPose Blend(GeneratorPose overlay) => GeneratorBlend.Generate(
            [new(body, 1), new(overlay, .5f)], [reference, reference, reference]);
        var dense = Blend(delta);
        var partial = Blend(delta with { Valid = [false, true, false] });
        Assert.False(dense.Has(1));
        Assert.True(partial.Has(1));
        Assert.False(partial.Has(2));
        Assert.Equal(11.5f, partial.Local[1].Translation.Y);
        Assert.Equal(1.5f, dense.Local[0].Translation.Y);
    }

    [Fact]
    public void SparseSubtractionCanPopulateEveryBoneWithoutSettingTheDenseFlag()
    {
        var id = BoneTransform.Identity;
        var rest = id with { Translation = new(0, 10, 0) };
        var other = id with { Translation = new(0, 14, 0) };
        GeneratorPose body = new(id, id, [rest, default], Valid: [true, false]);
        GeneratorPose offset = new(id, id, [default, other], Valid: [false, true]);
        var difference = GeneratorBlend.Generate([new(body, 1), new(offset, .5f)], [rest, rest], subtractLast: true);
        Assert.True(difference.Additive);
        Assert.Equal(-2, difference.Local[1].Translation.Y);
        var parent = GeneratorBlend.Generate([new(body, 1), new(difference, .5f)], [rest, rest]);
        Assert.True(parent.Has(1));
        Assert.Equal(9, parent.Local[1].Translation.Y);
        var effect = GeneratorBlend.Transition(difference, difference, new(1), .5f, .5f);
        Assert.True(effect.Additive);
        Assert.Null(effect.Valid);
        Assert.False(GeneratorBlend.Transition(body, effect, new(1), 1, 0).Additive);
    }

    [Fact]
    public void WholeAnnotationWinsOverPayloadAndFallbackUsesOnlyTheFirstDot()
    {
        List<string> names = ["SoundPlay", "SoundPlay.NPCBearAttackB", "A", "A.B"];
        var merged = ClipTriggers.ResolveAnnotations(new(), 1,
            [(0, "SoundPlay.NPCBearAttackA"), (.2f, "SoundPlay.NPCBearAttackB"),
             (.3f, "A.B.C"), (.4f, "A."), (.5f, "Unknown.A")], names.IndexOf);
        Assert.Equal([0, 1, 2], merged.Select(t => t.Trigger.EventId));
        Assert.Equal(["NPCBearAttackA", null, "B.C"], merged.Select(t => t.Trigger.Payload));
    }

    [Fact]
    public void TrimKeepsLateAnnotationsAndFlag16OnlySkipsTheSlotEvents()
    {
        var saved = new hkbClipGenerator
        {
            m_cropStartAmountLocalTime = .125f, m_cropEndAmountLocalTime = .25f,
            m_triggers = new() { m_triggers = [
                new() { m_localTime = 0, m_relativeToEndOfClip = true, m_event = new() { m_id = 1 } },
                new() { m_localTime = .125f, m_event = new() { m_id = 2,
                    m_payload = new hkbStringEventPayload { m_data = "authored" } } }
            ] }
        };
        (float, int)[] annotations = [(.0625f, 3), (.25f, 4), (.75f, 5), (1, 6), (.25f, 2)];
        var merged = ClipTriggers.Resolve(saved, 1, annotations);
        Assert.Equal([2, 4, 2, 1, 5, 6], merged.Select(t => t.EventId));
        Assert.Equal("authored", merged[0].Payload);
        Assert.Null(merged[2].Payload);
        Assert.Equal([.125f, .125f, .125f, .625f, .625f, .625f], merged.Select(t => t.Time));
        saved.m_flags = 16;
        Assert.Equal([2, 1], ClipTriggers.Resolve(saved, 1, annotations).Select(t => t.EventId));
    }

    [Fact]
    public void FootSupportProjectsTheSecondPlaneWithoutClippingItToTheFirstRay()
    {
        var up = Vector3.UnitZ;
        var hit = FootPlacement.Cast(Vector3.Zero, new(4, 0, 0), up, 2, 2, 34,
            ray => ray.From.X == 0 ? new(.5f, up) : new(.5f, new(.6f, 0, .8f)));
        Assert.Equal(new FootSupport(new(0, 0, 3), new(.6f, 0, .8f)), hit);
        Assert.Null(FootPlacement.Cast(Vector3.Zero, Vector3.UnitX, up, 2, 2, null,
            ray => ray.From.X == 0 ? null : new(.5f, -up)));
    }

    [Fact]
    public void LowTargetsKeepTheFootLockWhileAMissDropsItAndFadesOut()
    {
        var up = Vector3.UnitZ;
        var plant = new FootPlant(new(Vector3.Zero, up, up, 0, 6, 16, 18, -3, 16, 12, true));
        var ankle = BoneTransform.Identity with { Translation = up * 4 };
        FootTarget Step(float? fraction) => plant.Step(BoneTransform.Identity, ankle, ankle,
            new(.5f, 1, 1, 1, 1, 1), true, null, _ => fraction is float t ? new(t, up) : null);
        Assert.True(Step(.75f).Locked);
        var low = Step(1);
        Assert.False(low.Hit);
        Assert.True(low.Locked);
        Assert.Equal(.25f, low.Weight);
        var miss = Step(null);
        Assert.False(miss.Locked);
        Assert.Equal(.125f, miss.Weight);
        Assert.NotNull(miss.Position);
        for (int i = 0; i < 4; i++) miss = Step(null);
        Assert.Null(miss.Position);
    }

    [Fact]
    public void LegSolveReachesTheGoalWithAFullBendAndRespectsThePerCallLimit()
    {
        var hip = BoneTransform.Identity with { Translation = new(1, 2, 22) };
        var knee = BoneTransform.Identity with { Translation = new(1, 6, 13) };
        var ankle = BoneTransform.Identity with { Translation = new(1, 2.125f, 6) };
        var leg = new FootLeg(hip, knee, ankle);
        var goal = new Vector3(1, 2.125f, 14);
        var target = new FootTarget(goal, Quaternion.Identity, 1, Vector3.UnitZ, 8, true, false);
        FootLeg Solve(float limit) => leg.Solve(target, ankle.Translation - knee.Translation,
            Vector3.UnitX, -.9998f, 1, limit);
        Assert.True(Vector3.Distance(goal, Solve(0).Ankle.Translation) < 1e-5f);
        var limited = Solve(5);
        Assert.True(Vector3.Distance(goal, limited.Ankle.Translation) > 1);
        var local = Quaternion.Conjugate(limited.Hip.Rotation) * limited.Knee.Rotation;
        Assert.Equal(MathF.Cos(MathF.PI / 72), local.W, 5);
    }

    [Fact]
    public void DenseSamplingNormalizesThroughTheLastInteriorSampleButCopiesTheEndpoint()
    {
        var key = BoneTransform.Identity with { Rotation = new(0, 0, 0, 1.01f) };
        var clip = Clip("endpoint", keys: [key, key]);
        Quaternion At(float time) => clip.Generate(time, BoneTransform.Identity, BoneTransform.Identity).Local[0].Rotation;
        Assert.Equal(Quaternion.Identity, At(0));
        Assert.Equal(Quaternion.Identity, At(MathF.BitDecrement(1)));
        Assert.Equal(key.Rotation, At(1));
    }

    [Theory]
    [InlineData(Timing.Independent, 37)]
    [InlineData(Timing.Duration, 49)]
    [InlineData(Timing.Markers, 17)]
    public void HbtWalkToSneakCrossings(Timing timing, int second)
    {
        var a = Clip("walk", 41f / 30, points: [new("R", 0)], cues: [new("R", 0)]);
        var b = Clip("sneak", 1.500709176f, points: [new("R", .55)], cues: [new("R", .55)]);
        var player = new MotionPlayer(a, 1.1);
        List<(string, int)> hits = [];
        for (int i = 0; i < 60; i++)
        {
            if (i == 4) player.Transition(b, new Fade(.5, timing, BlendCurve.BLEND_CURVE_LINEAR));
            foreach (var hit in player.Step(1d / 60).Crossings) hits.Add((hit.Clip, i + 1));
        }
        Assert.Equal([("walk", 17), ("sneak", second)], hits);
    }

    [Theory]
    [InlineData(2, 1f / 60)]
    [InlineData(3, 1f / 30)]
    public void EvictionCanRestoreSyncBeforeTheFirstUpdate(int capacity, float expected)
    {
        var player = new MotionPlayer(Clip("A"), capacity: capacity, nativeClocks: true);
        player.Step(1f / 30);
        player.Step(1f / 30);
        player.Transition(Clip("B", 2), new Fade(.5));
        player.Transition(Clip("C"), new Fade(.5, Timing.Markers));
        player.Transition(Clip("D", 2), new Fade(.5, Timing.Markers));
        var clocks = player.Step(1f / 30).Clocks;
        Assert.Equal(capacity + 1, clocks.Length);
        Assert.Equal(expected, clocks.Single(c => c.Clip == "C").Local);
    }

    [Theory]
    [InlineData(false, 17)]
    [InlineData(true, 89)]
    public void NativeSyncMeasuresPhaseRelativeToTheStoredStart(bool storedStart, int destinationHit)
    {
        var animation = Clip("walk", 41f / 30).Animation;
        var a = new MotionClip("walk", rig, animation, start: storedStart ? 1.1 : 0,
            points: [new("R", 0)], cues: [new("R", 0)]);
        var b = Clip("sneak", 1.500709176f, points: [new("R", .55)], cues: [new("R", .55)]);
        var player = new MotionPlayer(a, storedStart ? null : 1.1, nativeClocks: true);
        Dictionary<string, int> first = [];
        for (int i = 0; i < 96; i++)
        {
            if (i == 4) player.Transition(b, new Fade(.5, Timing.Markers));
            foreach (var hit in player.Step(1d / 60).Crossings) first.TryAdd(hit.Clip, i + 1);
        }
        Assert.Equal(17, first["walk"]);
        Assert.Equal(destinationHit, first["sneak"]);
    }

    [Fact]
    public void CyclicOrderAllowsRotationAndDropsExtrasButRejectsReversal()
    {
        var a = Clip("a", points: [new("L", .1), new("X", .2), new("R", .4), new("B", .8)]);
        var b = Clip("b", points: [new("B", .1), new("L", .2), new("R", .9)]);
        var map = new PhaseMap(1, a.Points, 1, b.Points);
        Assert.Equal(["L", "R", "B"], map.Shared);
        Assert.Equal(1.1, map.At(.8).Time, 9);
        Assert.Equal(1.2, map.At(1.1).Time, 9);
        Assert.Equal(7, PhaseMap.CompatibleSubsets(a, b).Count());
        var c = Clip("c", points: [new("L", .1), new("B", .4), new("R", .9)]);
        Assert.Throws<InvalidDataException>(() => new PhaseMap(1, a.Points, 1, c.Points));
        Assert.Equal(6, PhaseMap.CompatibleSubsets(a, c).Count());
        var duplicate = Clip("dup", points: [new("R", 0), new("R", .3)]);
        Assert.Throws<InvalidDataException>(() => new PhaseMap(1, a.Points, 1, duplicate.Points));
        Assert.Throws<InvalidDataException>(() => Clip("many", points:
            Enumerable.Range(0, 9).Select(i => new SyncPoint(i.ToString(), i / 10d)).ToArray()));
    }

    [Fact]
    public void ConstantWeightCrossesUnequalSegmentsAndWrapsWithoutStepDependence()
    {
        var a = Clip("a", points: [new("L", .1), new("R", .4)]);
        var b = Clip("b", 2, points: [new("R", .25), new("L", 1.5)]);
        var coarse = MotionPlayer.Blend(a, b, .35, Timing.Markers);
        var fine = MotionPlayer.Blend(a, b, .35, Timing.Markers);
        for (int i = 0; i < 173; i++) fine.Step(.02);
        var whole = coarse.Step(3.46);
        for (int i = 0; i < 2; i++)
            Assert.Equal(whole.Clocks[i].Local, fine.Snapshot().Clocks[i].Local, 9);
    }

    [Fact]
    public void ChangingWeightAndRateDoesNotSeekEitherClock()
    {
        var a = Clip("a");
        var b = Clip("b", 2, x: 8);
        var player = MotionPlayer.Blend(a, b, .5, Timing.Duration);
        var before = player.Step(.3);
        player.SetRate(b, 2);
        player.SetBlendWeight(.75);
        Assert.Equal(before.Clocks[1].Local, player.Snapshot().Clocks[1].Local);
        var after = player.Step(.1);
        Assert.Equal(.3, after.Clocks[0].Local, 9);
        Assert.Equal(.6, after.Clocks[1].Local, 9);
        Assert.Equal(6, after.World(0).X);
    }

    [Theory]
    [InlineData(.1f, 30, 3)]
    [InlineData(.5f, 120, 61)]
    [InlineData(2f, 30, 61)]
    public void NativeFloatCompletion(float duration, int hz, int steps)
    {
        var player = new MotionPlayer(Clip("a"));
        player.Transition(Clip("b"), new Fade(duration));
        for (int i = 1; i < steps; i++) player.Step(1d / hz);
        Assert.Equal(1, player.ActiveTransitions);
        Assert.Equal("b", Assert.Single(player.Step(1d / hz).Clocks).Clip);
    }

    [Fact]
    public void InterruptedSourceStillMovesAndShortOuterFadeRetiresTheChain()
    {
        var player = new MotionPlayer(Clip("a"));
        player.Transition(Clip("b", x: 8), new Fade(1, Curve: BlendCurve.BLEND_CURVE_LINEAR));
        player.Step(.25);
        player.Transition(Clip("c", x: 20), new Fade(.5));
        Assert.Equal(2, player.Snapshot().World(0).X);
        var half = player.Step(.25);
        Assert.Equal(12, half.World(0).X);
        Assert.Equal([.25, .25, .5], half.Clocks.Select(c => c.Weight));
        Assert.Equal("c", Assert.Single(player.Step(.25).Clocks).Clip);
    }

    [Fact]
    public void CyclicContinueDoesNotDuplicateCues()
    {
        var a = Clip("a", cues: [new("contact", 0)]);
        var player = new MotionPlayer(a, .95);
        player.Transition(a, new Fade(.5));
        var frame = player.Step(.1);
        Assert.Equal(.05, Assert.Single(frame.Clocks).Local, 9);
        Assert.Equal("contact", Assert.Single(frame.Crossings).Event);
    }

    [Fact]
    public void TurningRootCarriesTranslationThroughMultipleSeams()
    {
        var turn = Clip("turn", motion: new()
        {
            Duration = 1,
            Translations = [new(0, Vector3.Zero), new(1, Vector3.UnitX)],
            Rotations = [new(0, Quaternion.Identity), new(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2))]
        });
        var player = new MotionPlayer(turn);
        Assert.True(Vector3.Distance(new(1, 1, 0), player.Step(2).World(0)) < 1e-5);
        Assert.True(player.Step(2).World(0).Length() < 1e-5);
        var split = new MotionPlayer(turn, .8);
        for (int i = 0; i < 17; i++) split.Step(.1);
        var single = new MotionPlayer(turn, .8).Step(1.7);
        Assert.True(Vector3.Distance(single.World(0), split.Snapshot().World(0)) < 1e-5);
    }

    [Fact]
    public void AntipodalQuaternionKeysDoNotGenerateAngularImpulse()
    {
        var a = BoneTransform.Identity;
        var b = new BoneTransform(Vector3.Zero, -Quaternion.Identity, Vector3.One);
        var player = new MotionPlayer(Clip("a", keys: [a, b, a]));
        var measurements = new Continuity(player.Snapshot());
        for (int i = 0; i < 4; i++) measurements.Add(player.Step(.25));
        Assert.Equal(0, measurements.Bones[0].AngularSpeed.Value);
        Assert.Equal(0, measurements.Bones[0].AngularAcceleration.Value);
    }

    [Fact]
    public void MovementUsesTheCacheJoinAndNeverFallsBackToEmbeddedTravel()
    {
        var entry = new Cache.ClipGeneratorEntry { Name = "launch", CacheIndex = 42 };
        var data = new Cache.AnimationDataProject
        {
            Name = "test", Block = new() { Clips = [entry] },
            Movements = new() { Movements = [
                new() { CacheIndex = 0 },
                new() { CacheIndex = 42, Duration = 1, Translations = [new(1, new(0, 100, 0))] }
            ] }
        };
        var clip = new MotionClip("launch", rig, Clip("launch").Animation, loop: false,
            reference: new(1, Vector3.UnitZ, [Vector4.Zero, new(80, 0, 0, 0)]));
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(new Vector3(20, 0, 0), player.Step(.25).Extracted!.Value.Translation);
        var binding = AnimationMovement.Resolve(data, entry);
        Assert.Equal(1, binding.DenseIndex);
        var playing = player.Playing(CacheSampler.FromBlock(binding.Movement!), 0);
        Assert.Equal(new Vector3(0, 25, 0), AnimationMovement.Request([playing], .25f).Translation);
        entry.CacheIndex = 0;
        var stationary = CacheSampler.FromBlock(AnimationMovement.Resolve(data, entry).Movement!);
        var zero = AnimationMovement.Request([player.Playing(stationary, 0)], .25f);
        Assert.True(zero.Available);
        Assert.Equal(Vector3.Zero, zero.Translation);
        entry.CacheIndex = 1;
        Assert.Null(AnimationMovement.Resolve(data, entry).Movement);
        Assert.False(AnimationMovement.Request([player.Playing(null, 0)], .25f).Available);
    }

    [Fact]
    public void EndpointIsDrawnBeforeWrapAndTriggersAreQueuedInSegmentOrder()
    {
        var clip = Clip("loop", cues: [new("start", 0), new("end", 1), new("once", .9, true)]);
        var player = new MotionPlayer(clip, .75, nativeClocks: true);
        var last = player.Step(.25);
        Assert.Equal(1, last.Clocks.Single().Local);
        Assert.Empty(last.Crossings);
        var capped = player.Step(1.125);
        Assert.Equal(1, capped.Clocks.Single().Local);
        Assert.Equal(["end", "start", "once"], capped.Crossings.Select(c => c.Event));
        Assert.Equal(["end", "start"], player.Step(.125).Crossings.Select(c => c.Event));
    }

    [Fact]
    public void EnforcedDurationRetimesRegularCuesButNotElapsedEventsOrTheVisitorRate()
    {
        var saved = new hkbClipGenerator
        {
            m_enforcedDuration = .5f,
            m_triggers = new() { m_triggers = [
                new() { m_localTime = -.125f, m_relativeToEndOfClip = true, m_event = new() { m_id = 1 } },
                new() { m_localTime = .375f, m_acyclic = true, m_event = new() { m_id = 2 } }
            ] }
        };
        var merged = ClipTriggers.ResolveWithSync(saved, 1, []);
        Assert.Equal(.875f, merged[0].SyncTime);
        var clip = new MotionClip("fast", rig, Clip("source").Animation, start: .125,
            cues: merged.Select(c => new Cue(c.Trigger.EventId.ToString(), c.Trigger.Time, c.Trigger.Acyclic)),
            enforcedDuration: saved.m_enforcedDuration);
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(.25, player.Snapshot().Clocks.Single().Local);
        Assert.Empty(player.Step(.125).Crossings);
        Assert.Equal("2", Assert.Single(player.Step(.125).Crossings).Event);
        Assert.Equal("1", Assert.Single(player.Step(.125).Crossings).Event);
        Assert.Equal(1, player.Playing(null, 0).Rate);
        Assert.Equal(1, player.Playing(null, 0).LocalTime);
    }

    [Fact]
    public void MirrorExchangesDestinationBonesAfterTrackBindingAndKeepsTheEndMarker()
    {
        var skeleton = new Skeleton { Name = "bilateral", Bones = [
            new("root", -1, BoneTransform.Identity), new("left", 0, BoneTransform.Identity),
            new("right", 0, BoneTransform.Identity)] };
        var left = new BoneTransform(new(1, 2, 3), new(0, 0, .6f, .8f), new(2, 1, 1));
        var right = BoneTransform.Identity with { Translation = new(-4, 5, 6) };
        var clip = new MotionClip("turn", skeleton, new() {
            Duration = 1, TrackCount = 3, FrameCount = 2, FrameDuration = 1, TrackToBone = [2, 0, 1],
            Transforms = [right, BoneTransform.Identity, left, right, BoneTransform.Identity, left]
        }, points: [new("SyncLeft", .375), new("SyncRight", 1)])
            .WithMirror(new(skeleton, new() { m_mirrorAxis = Vector4.UnitX, m_bonePairMap = [0, 2, 1] }));
        var pose = clip.Generate(1, BoneTransform.Identity, BoneTransform.Identity);
        Assert.Equal(new Vector3(4, 5, 6), pose.Local[1].Translation);
        Assert.Equal(new BoneTransform(new(-1, 2, 3), new(0, 0, -.6f, .8f), new(2, 1, 1)), pose.Local[2]);
        Assert.Equal(1, clip.Points[^1].Time);
    }

    [Fact]
    public void MirrorReflectsTrajectoryExtractedMotionAndAgentRequestOnceEach()
    {
        var source = Clip("source", motion: new() { Duration = 1,
            Translations = [new(0, Vector3.Zero), new(1, new(8, 4, 0))] });
        var cache = new CacheSampler(source.RootMotion, false, false);
        var clip = new MotionClip("stride", rig, source.Animation, cache: cache,
            reference: new(1, Vector3.UnitZ, [Vector4.Zero, new(12, 0, 0, 0)]))
            .WithMirror(new(rig, new() { m_mirrorAxis = Vector4.UnitX, m_bonePairMap = [] }))
            .WithPlayback(0, 1, []);
        var player = new MotionPlayer(clip, nativeClocks: true);
        var pose = player.Step(.25);
        Assert.Equal(new Vector3(-2, 1, 0), pose.World(0));
        Assert.Equal(-3, pose.Extracted!.Value.Translation.X);
        var entry = Assert.Single(player.Collect(c => c.Cache, 0)).Motion;
        Assert.True(entry.Mirrored);
        Assert.Equal(new Vector3(-2, 1, 0), AnimationMovement.Request([entry], .25f).Translation);
        Assert.Equal(new Vector3(2, 1, 0), cache.Translation(.25f));
    }

    [Fact]
    public void PingPongReflectsMotionWithoutReversingThePublishedSpeed()
    {
        var source = Clip("stride", motion: new() { Duration = 1,
            Translations = [new(0, Vector3.Zero), new(1, new(8, 0, 0))] });
        var clip = new MotionClip("return", rig, source.Animation, loop: false,
            cues: [new("head", 0), new("tail", 1)], reference: new(1, Vector3.UnitZ,
                [Vector4.Zero, new(8, 0, 0, 0)])).WithPingPong(PingPongMode.RoundTrip);
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(8, player.Step(1).World(0).X);
        var back = player.Step(.25);
        Assert.Equal("tail", Assert.Single(back.Crossings).Event);
        Assert.Equal(6, back.World(0).X);
        Assert.Equal(-2, back.Extracted!.Value.Translation.X);
        Assert.Equal(-1, back.Clocks.Single().Rate);
        Assert.Equal(1, player.Playing(null, 0).Rate);
        Assert.Equal(0, player.Step(.75).World(0).X);
        Assert.Equal(["head", "head"], player.Step(.25).Crossings.Select(c => c.Event));
    }

    [Theory]
    [InlineData(PingPongMode.RoundTrip, .375)]
    [InlineData(PingPongMode.OneLeg, .875)]
    public void PingPongFractionSeeksIntoThePublishedPeriod(PingPongMode mode, double expected)
    {
        var source = Clip("source");
        var destination = new MotionClip("destination", rig, source.Animation, loop: false).WithPingPong(mode);
        var player = new MotionPlayer(source, nativeClocks: true);
        player.Transition(destination, new(.5, StartFraction: .75));
        Assert.Equal(expected, player.Step(.125).Clocks.Single(c => c.Clip == destination.Name).Local);
    }

    [Fact]
    public void ReverseWalkKeepsBothRightMarkersAndTransportsTheRootBackAcrossTheSeam()
    {
        SyncPoint[] points = [new("left", .375), new("right", .875), new("right", .875)];
        var clip = Clip("reverse", cues: points.Select(p => new Cue(p.Name, p.Time)).ToArray(),
            motion: new() { Duration = 1, Translations = [new(0, Vector3.Zero), new(1, new(8, 0, 0))] })
            .WithPlayback(0, -1, points);
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(1, player.Playing(null, 0).LocalTime);
        var first = player.Step(.125);
        Assert.Equal(["right", "right"], first.Crossings.Select(c => c.Event));
        Assert.Equal(-1, first.World(0).X);
        Assert.Equal(0, player.Step(.875).Clocks.Single().Local);
        var wrapped = player.Step(.125);
        Assert.Equal(.875, wrapped.Clocks.Single().Local);
        Assert.Equal(-9, wrapped.World(0).X);
        Assert.Equal(-1, wrapped.Clocks.Single().Rate);
        Assert.Throws<InvalidDataException>(() => new PhaseMap(1, clip.Points, 1, points));
    }

    [Fact]
    public void ZeroRateActivatesAtTheHeadThenPublishesTheNegativeMinimum()
    {
        var clip = new MotionClip("mound", rig, Clip("source").Animation, loop: false, rate: 0);
        var player = new MotionPlayer(clip, nativeClocks: true);
        Assert.Equal(0, player.Playing(null, 0).LocalTime);
        Assert.Equal(0, player.Step(.25).Clocks.Single().Local);
        Assert.Equal(-.001f, player.Playing(null, 0).Rate);
        player.SetRate(clip, 1);
        Assert.Equal(.25, player.Step(.25).Clocks.Single().Local);
    }

    [Fact]
    public void TrimmedLoopSplitsCuesAtPlayDurationButTransportsOnlyTheTrimmedPath()
    {
        var clip = Clip("stride", cues: [new("head", 0), new("late", .5), new("tail", .625)],
            motion: new() { Duration = 1, Translations = [new(0, Vector3.Zero), new(1, new(8, 0, 0))] })
            .WithCrop(.125f, .25f);
        var player = new MotionPlayer(clip, .625, nativeClocks: true);
        var end = player.Step(.125);
        Assert.Equal(.75, end.Clocks.Single().Local);
        Assert.Equal(["late"], end.Crossings.Select(c => c.Event));
        var next = player.Step(.125);
        Assert.Equal(.25, next.Clocks.Single().Local);
        Assert.Equal(["late", "tail", "head"], next.Crossings.Select(c => c.Event));
        Assert.Equal(2, next.World(0).X);
        Assert.Equal(1, next.Clocks.Single().Rate);
        Assert.Equal(7, player.Step(.625).World(0).X);
    }

    [Fact]
    public void SinglePlayReentryFadesTheOldPoseButCollectsOneNewClock()
    {
        var keys = Clip("a", keys: [BoneTransform.Identity, new(new(8, 0, 0), Quaternion.Identity, Vector3.One)]);
        var clip = new MotionClip("a", rig, keys.Animation, loop: false, cues: [new("start", 0)]);
        var player = new MotionPlayer(clip, .5, nativeClocks: true);
        player.Transition(clip, new(.5));
        var pose = player.Step(.125);
        Assert.Equal(.125, pose.Clocks.Single().Local);
        Assert.Equal("start", Assert.Single(pose.Crossings).Event);
        Assert.Equal(4, pose.Local[0].Translation.X);
        Assert.Equal(.125f, player.Playing(null, 0).LocalTime);
        player.Transition(clip, new(.5, Reentry: Reentry.Reset));
        Assert.Equal(1, player.Step(.125).Local[0].Translation.X);
    }

    [Fact]
    public void SceneBoneWritesPreserveNodeScaleAndResolveAliasesInPoseOrder()
    {
        var id = BoneTransform.Identity;
        var last = new BoneTransform(Vector3.UnitX, new(0, 0, 2, 0), new(4, 5, 6));
        SceneLocal[] scene = [new(Matrix4x4.Identity, .75f), new(Matrix4x4.Identity, 2)];
        SceneBones.Write([id, id, last, last], [0, -1, 0, 1], scene, 3);
        Assert.Equal(-Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitY, scene[0].Rigid));
        Assert.Equal(Vector3.UnitX, scene[0].Rigid.Translation);
        Assert.Equal(.75f, scene[0].Scale);
        Assert.Equal(new SceneLocal(Matrix4x4.Identity, 2), scene[1]);
    }

    [Fact]
    public void ActorForceIsConsumedBeforeAZeroBoneFramePublishesOnlyMotion()
    {
        var id = BoneTransform.Identity;
        GraphCadence graph = new(id, 3);
        GraphFrame scene = new(.03125f, null, 2, RootOffset: new(0, 0, 2));
        ActorUpdateInput data = new((1 << 8) | (1 << 17), false, 0, false, true, true, false,
            null, false, false, true, true);
        var first = ActorUpdate.Prepare(default, 0, data);
        var next = ActorUpdate.Prepare(default, 0, data with { Flags = first.NextFlags });
        Assert.True(next.Enabled);
        var start = graph.Step(first.Apply(scene), float.MaxValue, (_, _) => new(id, id, [id, id, id]));
        Assert.Equal(3, start.Requested);
        var moved = id with { Translation = Vector3.UnitX };
        var hidden = graph.Step(next.Apply(scene), float.MaxValue, (_, _) => new(moved, moved, []));
        Assert.Empty(hidden.Output!.Pose.Local);
        Assert.Equal(Vector3.UnitX, hidden.Output.World.Event.Translation);
        var outside = graph.Step(next.Apply(scene with { RootOffset = new(0, 0, 2.01f) }),
            float.MaxValue, (_, _) => new(moved, id, [id]));
        Assert.Single(outside.Output!.Pose.Local);
    }

    [Fact]
    public void GraphCadenceCanPublishMotionWithoutCallingTheGenerator()
    {
        var id = BoneTransform.Identity;
        GraphCadence graph = new(id, 1);
        GraphFrame frame = new(.025f, new Vector3(800, 0, 0), 80);
        GeneratorPose At(float x) => new(id with { Translation = new(x, 0, 0) }, id, [id]);
        var start = graph.Step(frame, float.MaxValue, (_, _) => At(0));
        Assert.Equal(frame.Delta, start.Update);
        var predicted = graph.Step(frame, float.MaxValue, (_, _) => At(10));
        Assert.Equal(.25f, predicted.Update);
        var reused = graph.Step(frame, float.MaxValue, (_, _) => throw new InvalidOperationException());
        Assert.Null(reused.Update);
        Assert.Equal(predicted.Buffer, reused.Buffer);
        Assert.InRange(reused.Output!.World.Event.Translation.X, .99999f, 1.00001f);
        var forced = graph.Step(frame with { Force = true }, float.MaxValue, (_, _) => At(11));
        Assert.Equal(0f, forced.Update);
        Assert.NotEqual(reused.Buffer, forced.Buffer);
    }

    [Fact]
    public void GraphDeadlineUsesRawControlTimeAndAsymmetricTriggerEquality()
    {
        ClipHorizon forward = new(.5f, 1, 1, 0, true, false, [new("cue", .5f)]);
        Assert.Equal(0, forward.Deadline());
        Assert.Equal(1, (forward with { Speed = -1 }).Deadline());
        Assert.Equal(float.MaxValue, (forward with { Speed = 0 }).Deadline());
        Assert.Equal(-.25f, (forward with { Loop = false, Speed = 2, EnforcedDuration = .25f,
            Local = .75f, PlayDuration = .25f }).Deadline());
    }

    [Fact]
    public void BufferedPublicationUsesTheRequestedPrefixOnlyDuringInterpolation()
    {
        var id = BoneTransform.Identity;
        var end = id with { Translation = new(8, 0, 0) };
        GeneratorPose a = new(id, id, [id, id]);
        GeneratorPose b = new(end, id, [end, end, end]);
        var p = PosePublication.Publish(id, a, b, new(.75f, -.25f), 1);
        Assert.True(p.Interpolated);
        Assert.Equal(2, Assert.Single(p.Pose.Local).Translation.X);
        Assert.Equal(2, p.World.Event.Translation.X);
        var skipped = PosePublication.Publish(p.World.Character, a, b, new(-.25f, .75f), 0, p.Weights);
        Assert.Empty(skipped.Pose.Local);
        Assert.Equal(p.Weights, skipped.Weights);
        Assert.Equal(6, skipped.World.Event.Translation.X);
        var copied = PosePublication.Publish(id, a, b, new(0, .1f), 1, skipped.Weights);
        Assert.False(copied.Interpolated);
        Assert.Equal(Vector2.UnitX, copied.Weights);
        Assert.Equal(b.Local, copied.Pose.Local);
    }

    [Fact]
    public void BufferedEndpointSelectsRootAndLocalQuaternionSignsDifferently()
    {
        var id = BoneTransform.Identity;
        var end = id with { Rotation = -Quaternion.Identity };
        var p = PosePublication.Publish(id, new(id, id, [id]), new(end, end, [end]), new(-1, 0), 1);
        Assert.True(p.Interpolated);
        Assert.Equal(-Quaternion.Identity, p.Pose.World.Rotation);
        Assert.Equal(Quaternion.Identity, p.Pose.Local[0].Rotation);
    }

    [Fact]
    public void WorldPublicationSubtractsPositionsBeforeTheActorAppliesInverseYaw()
    {
        var old = new BoneTransform(new(10, -5, .25f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2), Vector3.One);
        var publication = WorldPublication.Publish(old, old with { Translation = old.Translation + Vector3.UnitX });
        Assert.Equal(Vector3.UnitX, publication.Event.Translation);
        var received = default(SyncedMotion).Receive(publication.Event, new(0, 0, MathF.PI / 2));
        Assert.True(Vector3.Distance(Vector3.UnitY, received.Translation) < 1e-6f);
        var idle = WorldPublication.Publish(publication.Character, publication.Character);
        Assert.Equal(Vector3.Zero, idle.Event.Translation);
    }

    [Fact]
    public void SuppressedChannelsWriteLiveValuesButKeepTheirThresholdHistory()
    {
        ActorChannels channels = new(2, registered: ["Speed", "TurnDelta"]);
        ActorChannelInput input = new(new(default, 10, Vector3.UnitZ), 0, .03125f);
        var first = channels.Sample(input, new HashSet<string> { "Speed" });
        Assert.Equal(5, BitConverter.Int32BitsToSingle(first.Channels[0].Word));
        Assert.Equal([99], first.Actions);
        Assert.Equal(0, first.History.Speed);
        var next = channels.Sample(input);
        Assert.Equal([97], next.Actions);
        var frozen = channels.Sample(input with { Freeze = true, Process = default });
        Assert.Equal(next.Channels, frozen.Channels);
        Assert.Empty(frozen.Actions);
        Assert.Equal([98, 101], channels.Sample(input with { Process = default }).Actions);
    }

    [Fact]
    public void SyncedMovementSkipsTheRegistryAndSpeedSyncOnlySeedsTheMover()
    {
        var words = new HKSK.Engine.VariableSpace();
        words.Set("bIsSynced", 1);
        words.Set("bSpeedSynced", 256);
        words.Set("Speed", BitConverter.SingleToInt32Bits(20));
        ActorGraphWords graph = new(words, 1);
        MovementArbiter arbiter = new(default, default);
        MovementSelection Step(bool manager) => NpcMovement.Step(.125f, default, default, default,
            new(Vector3.UnitX, default), graph, manager, .75f, speed =>
                arbiter.SelectAgents(.125f, default, new(default, speed, default),
                    [Matrix4x4.CreateTranslation(0, 1, 0)]));
        Assert.Equal(Vector3.UnitX, Step(false).Output.Displacement);
        words.Set("bIsSynced", 0);
        Assert.Equal(MovementRoute.MissingManager, Step(false).Route);
        Assert.Equal(Matrix4x4.Identity, arbiter.Agent);
        var ordinary = Step(true);
        Assert.Equal(15, ordinary.SpeedOverride);
        Assert.Equal(23, ordinary.Output.Process.Speed);
        Assert.Equal(Vector3.UnitY, arbiter.Agent.Translation);
        Assert.Equal(["bIsSynced"], graph.CachedNames);
    }

    [Fact]
    public void SyncedDeltaPersistsButControllerTiltIsConsumedOnlyOnce()
    {
        var transform = AnimationTweener.Compose(new(Vector3.UnitX, new(.3f, -.4f, .5f), 1));
        var motion = default(SyncedMotion).Receive(transform, default, noSim: true);
        Assert.True(motion.TiltPending);
        var first = motion.Step(.25f, default, default, default);
        Assert.False(first.Next.TiltPending);
        Assert.Equal(0, first.Angles.X);
        Assert.Equal(motion.Rotation.X, first.Tilt.X);
        Assert.Equal(motion.Rotation.Y, first.Tilt.Y);
        var second = first.Next.Step(.25f, first.Angles, first.Tilt, first.Process);
        Assert.Equal(first.Tilt, second.Tilt);
        Assert.Equal(motion.Rotation.X, second.Angles.X);
        Assert.Equal(first.Displacement, second.Displacement);
        Assert.Equal(2 * first.Angles.Z, second.Angles.Z);
    }

    [Fact]
    public void SyncedGroundEventZerosPitchAndPreservesRollAndSubthresholdTravel()
    {
        var transform = AnimationTweener.Compose(new(new(0, 0, 1e-6f), new(.3f, -.4f, .5f), 1));
        SyncedMotion previous = new(Vector3.One, new(1, .2f, .1f));
        var motion = previous.Receive(transform, default);
        Assert.Equal(0, motion.Rotation.X);
        Assert.Equal(.2f, motion.Rotation.Y);
        var step = motion.Step(.25f, default, default, default);
        Assert.Equal(0, step.Process.Speed);
        Assert.Equal(transform.Translation, step.Displacement);
        Assert.Equal(previous, previous.Receive(transform, default, blocked: true));
    }

    [Fact]
    public void EmptyRegistryForwardsSlowCommandsThatASilentAgentWouldDrop()
    {
        MovementCommand slow = new(default, .01f, default);
        var empty = new MovementArbiter(default, default, 0);
        var active = new MovementArbiter(default, default);
        Assert.Equal(slow, empty.StepAgents(.25f, default, slow, []).Selected);
        Assert.Equal(0, active.StepAgents(.25f, default, slow, [Matrix4x4.Identity]).Selected.Speed);
    }

    [Fact]
    public void RegistryThresholdsTheSumOfTurnsAndKeepsSeparateAgentFrames()
    {
        var arbiter = new MovementArbiter(default, default, 2);
        var a = AnimationTweener.Compose(new(Vector3.UnitX, new(.00006f, 0, 0), 1));
        var b = AnimationTweener.Compose(new(-Vector3.UnitX, new(.000061f, 0, 0), 1));
        var result = arbiter.StepAgents(.1f, default, default, [a, b]);
        Assert.Equal(Vector3.Zero, result.Displacement);
        Assert.InRange(result.Angles.X, .0001209f, .0001211f);
        Assert.Equal(Vector3.UnitX, arbiter.Agents[0].Translation);
        Assert.Equal(-Vector3.UnitX, arbiter.Agents[1].Translation);
        Assert.Throws<InvalidDataException>(() => arbiter.StepAgents(.1f, default, default, [a]));
    }

    [Fact]
    public void NpcMovementVetoPreservesSelectionAndTurnButRemovesControllerSpeed()
    {
        var arbiter = new MovementArbiter(default, default);
        var silent = new AnimationTweener().Step([], .25f);
        var frame = arbiter.Step(.25f, default, new(default, 24, new(0, 0, -1)), silent, true);
        Assert.Equal(24, frame.Selected.Speed);
        Assert.Equal(MathF.Tau - .25f, frame.Angles.Z);
        Assert.Equal(6, arbiter.Handler.Translation.Y);
        var input = frame.Frame(.016f).Input(false, false);
        Assert.Equal(Vector3.Zero, input.Displacement);
        Assert.Equal(0, input.MovementSpeed);
        Assert.Equal(frame.Angles.Z, input.Yaw);
    }

    [Fact]
    public void NpcMovementRetainsTinyTurnInAgentOnly()
    {
        var arbiter = new MovementArbiter(default, default);
        MovementRequest request = new(Vector3.UnitY, new(0, 0, .00002f), 1);
        var frame = arbiter.Step(.125f, default, default,
            new(request, AnimationTweener.Compose(request), false, false));
        Assert.NotEqual(0, arbiter.Agent.M21);
        Assert.Equal(0, arbiter.Combined.M21);
        Assert.Equal(0, frame.Angles.Z);
        Assert.Equal(Vector3.UnitY, frame.Displacement);
    }

    [Fact]
    public void AnimationTweenerCanRetainAnUnavailableRequestButCannotRearmAfterRelease()
    {
        var cache = new CacheSampler(new RootMotion
        {
            Duration = 1, Translations = [new(1, new(0, 8, 0))]
        }, true, true);
        PlayingClip entry = new("forward", 0, new(cache, 1, 1, 0));
        var agent = new AnimationTweener();
        var silent = agent.Step([entry], .25f);
        Assert.False(silent.Request.Available);
        Assert.True(silent.AnimationDrivenMotion);
        var active = entry with { PoseWeight = 1, Motion = entry.Motion with { Weight = 1 } };
        var released = agent.Step([active], .25f, controllerPitch: .3f);
        Assert.False(released.AnimationDrivenMotion);
        Assert.Equal(new Vector3(0, 2, 0), released.Request.Translation);
        Assert.InRange(released.Transform.Translation.Z, -.592f, -.59f);
        var held = agent.Step([active with { PoseWeight = .5f }], .25f);
        Assert.True(held.RetainMotion);
        Assert.False(held.AnimationDrivenMotion);
        Assert.Equal(released.Request.Translation, held.Transform.Translation);
    }

    [Fact]
    public void MovementBlendsResolvedWeightsAndClampsBothSamplesAtTheSeam()
    {
        var cache = new CacheSampler(new RootMotion
        {
            Duration = 1, Translations = [new(1, new(8, 0, 0))]
        }, true, true);
        var motion = new PlayingMotion(cache, 1.125f, 1, 1);
        var a = AnimationMovement.Collect(motion, 0, .5f, .5f)!.Value.Motion;
        var b = AnimationMovement.Collect(motion with { Mirrored = true }, 0, .75f, 1)!.Value.Motion;
        var r = AnimationMovement.Request([a, b, new(null, 1, 1, 1)], .25f, 2);
        Assert.Equal(1, r.TotalWeight);
        Assert.Equal(new Vector3(-1, 0, 0), r.Translation);
    }

    [Fact]
    public void InterruptedFadeKeepsSeparatePoseMovementAndEventChoices()
    {
        MotionClip Source(string name) => Clip(name, cues: [new("strike", .125)]);
        var player = new MotionPlayer(Source("a"), nativeClocks: true) { DefaultEvents = TransitionEvents.IgnoreFrom };
        player.Transition(Source("b"), new(1, Root: RootSource.From));
        player.Transition(Source("c"), new(1, Events: TransitionEvents.IgnoreTo));
        var entries = player.Collect(_ => null, .5f);
        Assert.Equal(["c", "b", "a"], entries.Select(e => e.Clip));
        Assert.Equal([.5f, .25f, .25f], entries.Select(e => e.PoseWeight));
        Assert.Equal([.5f, 0f, .5f], entries.Select(e => e.Motion.Weight));
        var cues = player.Step(.25).Crossings;
        Assert.Equal(3, cues.Count);
        Assert.Equal("b", Assert.Single(cues, c => !c.Suppressed).Clip);
    }

    [Fact]
    public void RetirementComparesStateIdsEvenWhenTheClipIsShared()
    {
        Assert.Equal(2, MotionPlayer.RetiredPrefix([new(5, true), new(5, false), new(6, false)]));
        Assert.Equal(1, MotionPlayer.RetiredPrefix([new(null, true), new(null, false)]));
        Assert.Equal(1, MotionPlayer.RetiredPrefix([new(1, false), new(2, false, false)]));
    }

    [Fact]
    public void LargeMappedStepCapsThePredictionButNotElapsedTime()
    {
        var clock = new ClipClock(Clip("loop", cues:
            [new("start", 0), new("end", 1), new("late", 2, true)]), .75);
        List<Crossing> events = [];
        clock.Advance(2.5f, 1, events);
        Assert.Equal(1, clock.Local);
        Assert.Equal(1, clock.Cycles);
        Assert.Equal(2.5f, clock.Elapsed);
        Assert.Equal(["end", "start", "late"], events.Select(e => e.Event));
        events.Clear();
        clock.Advance(.125f, 1, events);
        Assert.Equal(.125f, clock.Local);
        Assert.Equal(["end", "start"], events.Select(e => e.Event));
    }

    private static hkbVariableBindingSet Bind(string path, int index) => new()
    {
        m_indexOfBindingToEnable = -1,
        m_bindings = [new() { m_bitIndex = -1, m_memberPath = path, m_variableIndex = index }]
    };

    [Fact]
    public void BoneSwitchUsesLastValidOverrideAndLeavesBaseScaleAndMotionIntact()
    {
        var basis = new GeneratorPose(BoneTransform.Identity, BoneTransform.Identity,
            [BoneTransform.Identity, BoneTransform.Identity], Valid: [true, false]);
        var a = new BoneTransform(Vector3.UnitX, Quaternion.Identity, new(2));
        var b = new BoneTransform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .5f), new(3));
        var first = new GeneratorPose(a, a, [a, a]);
        var last = new GeneratorPose(b, b, [b, b], Valid: [true, false]);
        var output = BoneSwitch.Generate(basis, [(first, [1, 1]), (last, [.001f, 1]), (first, [1])]);
        Assert.Null(output.Valid);
        Assert.Equal(Vector3.UnitY, output.Local[0].Translation);
        Assert.Equal(b.Rotation, output.Local[0].Rotation);
        Assert.Equal(Vector3.UnitX, output.Local[1].Translation);
        Assert.All(output.Local, t => Assert.Equal(Vector3.One, t.Scale));
        Assert.Equal(basis.World, output.World);
        Assert.Equal(basis.Extracted, output.Extracted);
        Assert.False(basis.Has(1));
        Assert.Equal(BoneTransform.Identity, basis.Local[0]);
    }

    [Fact]
    public void CyclicFreezeHoldsDirectionButNotClocksAndTheVisitorDoesNotUsePoseFadeWeights()
    {
        var words = HKSK.Engine.Variables.Of(("Direction", 0));
        var compass = new hkbBlenderGenerator
        {
            m_flags = 49, m_indexOfSyncMasterChild = -1, m_maxCyclicBlendParameter = 2,
            m_children = [new() { m_generator = new hkbClipGenerator { m_name = "left" }, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "right" }, m_weight = 1, m_worldFromModelWeight = 1 }]
        };
        var player = BlenderPlayer.FromGenerator(new BSCyclicBlendTransitionGenerator
        {
            m_pBlenderGenerator = compass, m_variableBindingSet = Bind("fBlendParameter", 0),
            m_EventToFreezeBlendValue = new() { m_id = 40 }, m_EventToCrossBlend = new() { m_id = 41 },
            m_fTransitionDuration = .5f
        }, words, c => Clip(c.m_name, x: c.m_name == "left" ? 0 : 8));
        words.Set("Direction", 1);
        player.StepEvents(.125f, [40], int.Parse);
        Assert.Equal(.25, Assert.Single(player.Step(.125f).Pose.Clocks).Local);
        Assert.Equal(CyclicMode.Frozen, player.Cyclic!.Value.Mode);
        Assert.Equal([0], player.StepEvents(.125f, [41], int.Parse).Active);
        var fade = player.Step(.125f);
        Assert.Equal([1, 0], fade.Active);
        Assert.Equal(1.25f, fade.Pose.Local[0].Translation.X);
        Assert.Equal([1f, 1f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        for (int i = 0; i < 3; i++) player.Step(.125f);
        Assert.Equal(CyclicMode.Tracking, player.Cyclic.Value.Mode);
        Assert.Equal([1], player.Current.Active);
        Assert.Equal(0, compass.m_blendParameter);
    }

    [Fact]
    public void ManualSelectorKeepsAliasedArmsAndFinishesTheOutgoingUpdateBeforeSwitching()
    {
        var words = HKSK.Engine.Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_INT32 }] }
        });
        var left = new hkbClipGenerator { m_name = "left" };
        var right = new hkbClipGenerator { m_name = "right" };
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [left, right, left, right], m_variableBindingSet = Bind("selectedGeneratorIndex", 0)
        };
        var player = BlenderPlayer.FromGenerator(selector, words, g => g == left
            ? Clip("left", x: 8, cues: [new("touch", .15)]) : Clip("right", x: 4));
        player.Step(.0625f);
        words.Set(0, 2);
        var alias = player.Step(.0625f);
        Assert.Equal(2, alias.Nodes[^1].Selection!.Value.Current);
        Assert.Empty(alias.Activated);
        Assert.Empty(alias.Deactivated);
        Assert.Equal(.125, Assert.Single(alias.Pose.Clocks).Local);
        words.Set(0, 16777217); // Low byte 1; float32 would lose it.
        var change = player.Step(.0625f);
        Assert.Equal("touch", Assert.Single(change.Pose.Crossings).Event);
        Assert.Equal([0], change.Deactivated);
        Assert.Equal([1], change.Activated);
        Assert.Equal(0, Assert.Single(change.Elapsed));
        Assert.Equal(4, change.Pose.Local[0].Translation.X);
        words.Set(0, 127);
        Assert.Equal(3, player.Step(.0625f).Nodes[^1].Selection!.Value.Current);
        words.Set(0, 128);
        var back = player.Step(.0625f);
        Assert.Equal(new HKSK.Engine.ManualSelection(-128, 0), back.Nodes[^1].Selection);
        Assert.Equal(8, back.Pose.Local[0].Translation.X);
        Assert.Equal(0, selector.m_currentGeneratorIndex);
    }

    [Fact]
    public void SwitchingBetweenOneAndBothHandsRetainsTheSelectedHandClock()
    {
        var words = HKSK.Engine.Variables.Of(("slot", 0));
        var left = new hkbManualSelectorGenerator { m_generators = [new hkbClipGenerator { m_name = "left" }] };
        var right = new hkbManualSelectorGenerator { m_generators = [new hkbClipGenerator { m_name = "right" }] };
        var both = new BSBoneSwitchGenerator
        {
            m_pDefaultGenerator = right,
            m_ChildrenA = [new() { m_pGenerator = left, m_spBoneWeight = new() { m_boneWeights = [1] } }]
        };
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [right, both, left], m_variableBindingSet = Bind("selectedGeneratorIndex", 0)
        };
        var player = BlenderPlayer.FromGenerator(selector, words, g => Clip(g.m_name, x: g.m_name == "left" ? 2 : 1));
        words.Set("slot", 1);
        var enter = player.Step(.125f);
        Assert.Equal([.125, 0], enter.Pose.Clocks.Select(c => c.Local));
        Assert.Equal(2, enter.Pose.Local[0].Translation.X);
        Assert.Equal([1f, 0f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        words.Set("slot", 2);
        var leave = player.Step(.125f);
        Assert.Empty(leave.Activated);
        Assert.Equal(.125, Assert.Single(leave.Pose.Clocks).Local);
        Assert.Equal(1, Assert.Single(player.Collect(_ => null, 0)).Motion.Weight);
    }

    [Fact]
    public void RepeatedClipUsesBothDescriptorMasksButOnlyTheFirstMovementWeight()
    {
        var shared = new hkbClipGenerator { m_name = "shared" };
        var root = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = shared, m_weight = 1, m_worldFromModelWeight = .25f,
                    m_boneWeights = new() { m_boneWeights = [1] } },
                new() { m_generator = new hkbClipGenerator { m_name = "base" }, m_weight = 1 },
                new() { m_generator = shared, m_weight = 1, m_worldFromModelWeight = .75f,
                    m_boneWeights = new() { m_boneWeights = [0] } }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, HKSK.Engine.Variables.Empty, g => g == shared
            ? Clip("shared", x: 8, cues: [new("touch", .1)]) : Clip("base"));
        var step = player.Step(.125f);
        Assert.Equal([0, 1], step.Active);
        Assert.Equal("touch", Assert.Single(step.Pose.Crossings).Event);
        Assert.Equal(4, step.Pose.Local[0].Translation.X);
        Assert.Equal([.125, .125], step.Pose.Clocks.Where(c => c.Clip == "shared").Select(c => c.Local));
        Assert.Equal([.25f, 0f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
    }

    [Fact]
    public void DirectAndMaskedAttackUseOneControlEvenWhenTheDirectPathLeaves()
    {
        var attack = new hkbClipGenerator { m_name = "attack" };
        var pair = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = attack, m_weight = 1, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "walk" }, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var split = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = Bind("blendParameter", 0),
            m_children = [
                new() { m_generator = attack, m_weight = 0, m_worldFromModelWeight = 1 },
                new() { m_generator = pair, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var words = HKSK.Engine.Variables.Of(("speed", 0f));
        var player = BlenderPlayer.FromGenerator(split, words, g => g == attack
            ? Clip("attack", cues: [new("hit", .2)]) : Clip("walk"));
        words.Set(0, .25f);
        var moving = player.Step(.125f);
        Assert.Equal([.125, .125, 0], moving.Pose.Clocks.Select(c => c.Local));
        Assert.Equal([.75f, .25f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        words.Set(0, 1f);
        var masked = player.Step(.125f);
        Assert.Empty(masked.Deactivated);
        Assert.Equal("hit", Assert.Single(masked.Pose.Crossings).Event);
        Assert.Equal(0, masked.Frequency);
        words.Set(0, 0f);
        var direct = player.Step(.125f);
        Assert.Empty(direct.Activated);
        Assert.Equal([1], direct.Deactivated);
        Assert.Equal(.375, Assert.Single(direct.Pose.Clocks).Local);
        // The unmarked parent has no new marker count to restore its frequency.
        Assert.Equal(0, direct.Frequency);
    }

    [Fact]
    public void AddingAStaffOverlayKeepsTheSynchronizedTurnAndItsCueStream()
    {
        var words = HKSK.Engine.Variables.Of(("slot", 0));
        var turns = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_blendParameter = -30,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "fast" }, m_weight = -60, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "slow" }, m_weight = -20, m_worldFromModelWeight = 1 }
            ]
        };
        var staff = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = turns, m_weight = 1, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "staff" }, m_weight = 1,
                    m_boneWeights = new() { m_boneWeights = [1] } }
            ]
        };
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [turns, staff], m_variableBindingSet = Bind("selectedGeneratorIndex", 0)
        };
        var player = BlenderPlayer.FromGenerator(selector, words, g => Clip(g.m_name,
            cues: g.m_name == "slow" ? [new("step", .2)] : []));
        player.Step(.125f);
        words.Set("slot", 1);
        var enter = player.Step(.125f);
        Assert.Equal([2], enter.Activated);
        Assert.Empty(enter.Seeks);
        Assert.Equal([.25, .25, 0], enter.Pose.Clocks.Select(c => c.Local));
        Assert.Equal("step", Assert.Single(enter.Pose.Crossings).Event);
        Assert.Equal([.25f, .75f, 0f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        words.Set("slot", 0);
        var leave = player.Step(.125f);
        Assert.Equal([2], leave.Deactivated);
        Assert.Empty(leave.Seeks);
        Assert.Equal([.375, .375], leave.Pose.Clocks.Select(c => c.Local));
    }

    [Fact]
    public void SelectingASynchronizedBlenderSeeksTheRetainedFollowerWithoutReactivation()
    {
        var words = HKSK.Engine.Variables.Of(("slot", 0));
        var follower = new hkbClipGenerator { m_name = "follower" };
        var blend = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = 1,
            m_children = [
                new() { m_generator = follower, m_weight = 1, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "master" }, m_weight = 1 }
            ]
        };
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [follower, blend], m_variableBindingSet = Bind("selectedGeneratorIndex", 0)
        };
        var player = BlenderPlayer.FromGenerator(selector, words, g => Clip(g.m_name));
        player.Step(.125f);
        words.Set("slot", 1);
        var enter = player.Step(.125f);
        Assert.Equal([1], enter.Activated);
        // The first input donates phase even with an explicit second master.
        Assert.Equal(new BlenderDelta(0, .25f), Assert.Single(enter.Seeks));
        Assert.Equal([.25, 0], enter.Pose.Clocks.Select(c => c.Local));
        var advance = player.Step(.125f);
        Assert.Empty(advance.Seeks);
        Assert.Equal([.375, .375], advance.Pose.Clocks.Select(c => c.Local));
        words.Set("slot", 0);
        var leave = player.Step(.125f);
        Assert.Equal([1], leave.Deactivated);
        Assert.Equal(.5, Assert.Single(leave.Pose.Clocks).Local);
    }

    [Fact]
    public void ManualSelectorChecksInactiveArmsAndDoesNotTreatPoseMatchingAsOrdinaryBlending()
    {
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [new hkbClipGenerator { m_name = "clip" }, new hkbPoseMatchingGenerator
            {
                m_name = "matcher", m_indexOfSyncMasterChild = -1,
                m_children = [new() { m_weight = 1, m_generator = new hkbClipGenerator { m_name = "pose" } },
                    new() { m_generator = new hkbClipGenerator { m_name = "other" } }]
            }]
        };
        Assert.Throws<NotSupportedException>(() =>
            BlenderPlayer.FromGenerator(selector, HKSK.Engine.Variables.Empty, g => Clip(g.m_name)));
    }

    [Fact]
    public void SpeedChangeUsesPublishedSyncStepThenCopiesTheNewRate()
    {
        var words = HKSK.Engine.Variables.Of(("rate", 1), ("direction", 0));
        var root = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_variableBindingSet = Bind("blendParameter", 1),
            m_children = Enumerable.Range(0, 2).Select(i => new hkbBlenderGeneratorChild
            {
                m_generator = new hkbClipGenerator { m_name = $"clip{i}", m_variableBindingSet = Bind("playbackSpeed", 0) },
                m_weight = i, m_worldFromModelWeight = 1
            }).ToList()
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => Clip(g.m_name));
        words.Set("rate", 2);
        var faster = player.Step(.125f);
        Assert.Equal([2f, 1f], faster.Rates);
        Assert.Equal(.25, faster.Pose.Clocks[0].Local);
        Assert.Equal(2, faster.Frequency);
        words.Set("direction", 1);
        words.Set("rate", .5f);
        var swap = player.Step(.125f);
        Assert.Equal(.5f, Assert.Single(player.Collect(_ => null, 0)).Motion.Rate);
        Assert.Equal([.5f, .5f], swap.Rates);
        Assert.Equal([BlenderAction.Copy, BlenderAction.Update, BlenderAction.Copy, BlenderAction.Blend,
            BlenderAction.Copy, BlenderAction.Activate, BlenderAction.Seek, BlenderAction.Copy, BlenderAction.Deactivate],
            swap.Order.Select(o => o.Action));
        Assert.Equal([2f, 1f], faster.Rates);
    }

    [Fact]
    public void ZeroFrequencySiblingDoesNotOverrideTheMasterOrSeekItsIndependentClips()
    {
        var words = HKSK.Engine.Variables.Of(("weight", 0));
        var independent = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "left" }, m_weight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "right" }, m_weight = 1 }
            ]
        };
        var root = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = 0,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "master" }, m_weight = 1 },
                new() { m_generator = independent, m_variableBindingSet = Bind("weight", 0) }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => Clip(g.m_name, g.m_name == "master" ? 2 : 1));
        player.Step(.25f);
        words.Set("weight", 1);
        var entry = player.Step(.25f);
        Assert.Equal(.5f, entry.Frequency);
        Assert.Empty(entry.Seeks);
        Assert.Equal([.5, 0, 0], entry.Pose.Clocks.Select(c => c.Local));
        Assert.Equal([.75, .25, .25], player.Step(.25f).Pose.Clocks.Select(c => c.Local));
    }

    [Fact]
    public void LiveDifferenceFollowsMembershipAndOnlyNormalArmsSetTheParentPeriod()
    {
        var words = HKSK.Engine.Variables.Of(("weight", 0));
        var branch = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = -1, m_subtractLastChild = true,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "pose" }, m_weight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "rest" }, m_variableBindingSet = Bind("weight", 0) }
            ]
        };
        var root = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "body" }, m_weight = 1 },
                new() { m_generator = branch, m_weight = 1 }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => g.m_name switch
        {
            "pose" => Clip("pose", 2, 8),
            "rest" => Clip("rest", 4, 3),
            _ => Clip("body", 1, 2)
        });
        Assert.Equal(5, player.Current.Pose.Local[0].Translation.X);
        Assert.Equal(2f/3, player.Current.Frequency);
        words.Set("weight", 1);
        var difference = player.Step(.1f);
        var node = difference.Nodes.Single(n => n.Index == -2);
        Assert.True(node.Subtracting && node.Additive);
        Assert.Equal(.5f, node.Frequency);
        Assert.Equal(1, difference.Frequency);
        Assert.Equal(7, difference.Pose.Local[0].Translation.X);
        words.Set("weight", 0);
        var normal = player.Step(.1f);
        Assert.False(normal.Nodes.Single(n => n.Index == -2).Additive);
        Assert.Equal(5, normal.Pose.Local[0].Translation.X);
    }

    [Fact]
    public void SelectorChangesTheSubtrahendHintEvenWhenTheArmPositionStaysFixed()
    {
        var words = HKSK.Engine.Variables.Of(("choice", 0));
        var rest = new hkbClipGenerator { m_name = "rest" };
        var selector = new hkbManualSelectorGenerator
        {
            m_generators = [rest, new hkbClipGenerator { m_name = "delta" }, rest],
            m_variableBindingSet = Bind("selectedGeneratorIndex", 0)
        };
        var difference = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1, m_subtractLastChild = true,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "pose" }, m_weight = 1 },
                new() { m_generator = selector, m_weight = 1 }
            ]
        };
        var root = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "body" }, m_weight = 1 },
                new() { m_generator = difference, m_weight = 1 }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => g.m_name switch
        {
            "pose" => Clip("pose", x: 8),
            "rest" => Clip("rest", x: 3),
            "delta" => new MotionClip("delta", rig, Clip("delta", x: 2).Animation, additive: true),
            _ => Clip("body", x: 4)
        });
        Assert.Equal(9, player.Current.Pose.Local[0].Translation.X);
        words.Set("choice", 1);
        var mixed = player.Step(.1f);
        Assert.True(mixed.Nodes.Single(n => n.Index == -3).Additive);
        Assert.False(mixed.Nodes.Single(n => n.Index == -2).Subtracting);
        Assert.Equal(7, mixed.Pose.Local[0].Translation.X);
        words.Set("choice", 2);
        Assert.Equal(9, player.Step(.1f).Pose.Local[0].Translation.X);
    }

    [Fact]
    public void SharedMarkerSegmentsWithZeroTimingWeightHaveNoFiniteNativeClock()
    {
        SyncPoint[] points = [new("left", .1), new("right", .6)];
        var body = Clip("body", points: points);
        var overlay = new MotionClip("overlay", rig, body.Animation, additive: true, points: points);
        Assert.Throws<NotSupportedException>(() => new BlenderPlayer([new(body, 0), new(overlay, 1)], flags: 9));
    }

    [Fact]
    public void SyncedGroupSeeksItsLeavesAgainAndRetiringChildrenCanStillFire()
    {
        var words = HKSK.Engine.Variables.Of(("pace", 1), ("start", .125f));
        var left = new hkbClipGenerator { m_name = "left", m_variableBindingSet = Bind("startTime", 1) };
        var branch = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_blendParameter = .5f,
            m_children = [
                new() { m_generator = left, m_weight = 0, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "right" }, m_weight = 1, m_worldFromModelWeight = 0 }
            ]
        };
        var root = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_variableBindingSet = Bind("blendParameter", 0),
            m_children = [
                new() { m_generator = branch, m_weight = 0, m_worldFromModelWeight = .5f },
                new() { m_generator = new hkbClipGenerator { m_name = "trot" }, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => g.m_name switch
        {
            "left" => Clip("left", x: 8, cues: [new("touch", .3)]),
            "right" => Clip("right", x: 4),
            _ => Clip("trot")
        });
        words.Set("pace", .5f);
        var entry = player.Step(.125f);
        Assert.Equal([0, 1, 1, 0], entry.Seeks.Select(d => d.Child));
        Assert.Equal([.25, .125, .125], entry.Pose.Clocks.Select(c => c.Local));
        Assert.Equal(3, entry.Pose.Local[0].Translation.X);
        Assert.Equal([.125f, 0f, .5f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        words.Set("pace", 1);
        var outgoing = player.Step(.125f);
        Assert.Equal("touch", Assert.Single(outgoing.Pose.Crossings).Event);
        Assert.Equal([0, 1], outgoing.Deactivated);
        Assert.Equal([2], outgoing.Active);
        Assert.Equal(0, outgoing.Pose.Local[0].Translation.X);
        root.m_children[1].m_generator = left;
        var shared = BlenderPlayer.FromGenerator(root, words, g => Clip(g.m_name));
        words.Set("pace", .5f);
        var both = shared.Step(.125f);
        Assert.Equal([0, 1], both.Active);
        Assert.Equal([1], both.Activated);
        Assert.Equal(0, Assert.Single(both.Updates).Child);
        Assert.Equal(new BlenderParents(0, 2, -1, -1, true), shared.ActiveParents.First());
        words.Set("pace", 0);
        Assert.Empty(shared.Step(.125f).Deactivated);
        Assert.Equal(new BlenderParents(0, 1, -2, -2, true), shared.ActiveParents.First());
    }

    [Fact]
    public void BoundBlenderPublishesTheNewWorldWeightOnlyAfterUpdate()
    {
        var words = HKSK.Engine.Variables.Of(("gate", 0), ("motion", .5f));
        var root = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "a" }, m_weight = 1,
                    m_variableBindingSet = Bind("worldFromModelWeight", 1) },
                new() { m_generator = new hkbClipGenerator { m_name = "b" }, m_worldFromModelWeight = 1,
                    m_variableBindingSet = Bind("weight", 0) }
            ]
        };
        var player = BlenderPlayer.FromGenerator(root, words, g => Clip(g.m_name));
        words.Set("gate", 1);
        words.Set("motion", 0);
        Assert.Equal(.5f, Assert.Single(player.Collect(_ => null, 0)).Motion.Weight);
        Assert.Equal([1], player.Step(.1f).Activated);
        Assert.Equal([0f, 1f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));
        Assert.Throws<ArgumentException>(() => player.Step(.1f, weights: [1, 0]));
        root.m_children[1].m_variableBindingSet = Bind("unknown", 0);
        Assert.Throws<NotSupportedException>(() => BlenderPlayer.FromGenerator(root, words, g => Clip(g.m_name)));
    }

    [Fact]
    public void LiveBlenderUpdatesOutgoingChildrenButGeneratesTheNewPose()
    {
        var a = Clip("walk", cues: [new("outgoing", .08)]);
        var b = Clip("trot", 2, 8, cues: [new("incoming", 0)]);
        var player = new BlenderPlayer([new(a, 0), new(b, 1)], flags: 16);
        var swap = player.Step(.1f, 1);
        Assert.Equal("outgoing", Assert.Single(swap.Pose.Crossings).Event);
        Assert.Equal(0, Assert.Single(swap.Updates).Child);
        Assert.Equal(8, swap.Pose.Local[0].Translation.X);
        Assert.Equal(0, Assert.Single(swap.Pose.Clocks).Local);
        Assert.Equal("incoming", Assert.Single(player.Step(.1f, 1).Pose.Crossings).Event);
        Assert.Equal(0, Assert.Single(player.Step(.1f, 0).Pose.Clocks).Local);
    }

    [Theory]
    [InlineData(17, .4f, 0)]
    [InlineData(25, .4f, .4f)]
    [InlineData(16, 0, 0)]
    [InlineData(24, .2f, .2f)]
    public void LiveBlenderSeparatesSynchronizedSeekFromElapsedPlayback(int flags, float local, float elapsed)
    {
        var player = new BlenderPlayer([new(Clip("walk"), 0), new(Clip("trot", 2), 1)], flags);
        player.Step(.1f);
        var blend = player.Step(.1f, .5f);
        Assert.Equal(local, blend.Pose.Clocks[1].Local, 6);
        Assert.Equal(elapsed, blend.Elapsed[1], 6);
        Assert.Equal(flags == 17, blend.Seeks.Length != 0);
    }

    [Fact]
    public void ZeroWorldWeightStillContributesToPose()
    {
        var a = new MotionPlayer(Clip("a", x: 8), nativeClocks: true);
        var b = new MotionPlayer(Clip("b"), nativeClocks: true);
        var mixer = new MotionMixer([new(a, .75f, 0), new(b, .25f)]);
        Assert.Equal(6, mixer.Step(.1).Local[0].Translation.X);
        Assert.Equal([0f, .25f], mixer.Collect(_ => null, 0).Select(e => e.Weight));
    }

    [Fact]
    public void FootControlFeedbackOnlyReachesEnabledModifiersAtZeroOffset()
    {
        var driver = new LegFeedback(Vector4.UnitZ, .5f, true, true);
        var child = new FootControlTrack(new float[12], .5f);
        var control = new FootControl(true, Enumerable.Repeat(1f, 12).ToArray(), new LegFeedback[2]);
        var disabled = new FootControl(false, new float[12], new LegFeedback[2]);
        Assert.Same(child, FootControls.Apply(child, [control], [driver], .1f));
        Assert.Equal(default, control.Legs[0]);
        var output = FootControls.Apply(child, [control, disabled], [driver]);
        Assert.Equal(1, output.Gains[0]);
        Assert.Equal(driver, control.Legs[0]);
        Assert.Equal(default, control.Legs[1]);
        Assert.Equal(default, disabled.Legs[0]);
    }
}
