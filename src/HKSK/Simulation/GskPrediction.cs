using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Motion state +40, +9C, +A0 and collidable +68. Angle is
/// the scalar Delta.W, not the length of the angular velocity.</summary>
public readonly record struct GskBody(SweptBody Sweep, float Angle, float Radius, float AllowedPenetration)
{
    public Vector3 AngularDelta { get; init; }
    public static GskBody FromMotion(FreeMotion motion, float radius, float allowedPenetration) =>
        new(motion.Frame.Sweep ?? throw new ArgumentException("Missing collision sweep."),motion.Delta.W,
            radius,allowedPenetration) { AngularDelta = motion.Delta.AsVector3() };

    internal float Fraction(float duration) => duration*Sweep.InverseDelta;
}

/// <summary>B35320 quality record. Levels is the corresponding float
/// at configuration +10/+14/+18/+1C; classes 5 and 6 share +1C.</summary>
public readonly record struct GskQuality(CollisionClass Class, float Levels, float KeepDistance)
{
    public float MaxVelocity { get; init; }
    // B3548A copies class 1 to +2910 for 10D7820's impact pass.
    internal bool Discrete => Class is CollisionClass.Discrete or CollisionClass.Impact;
    internal float MinimumSlope => (Class >= CollisionClass.Critical ? -.6f : -.5f)/(Levels-1);
    internal float TargetSlope => (Class >= CollisionClass.Critical ? -.42f : -.35f)/(Levels-1);

    internal GskThresholds Thresholds(float allowed, float distance)
    {
        bool critical = Class >= CollisionClass.Critical;
        float min = Math.Min(allowed*(critical ? -.4f : -.5f),distance+allowed*MinimumSlope);
        float target = Math.Min(allowed*(critical ? -.2f : -.25f),distance+allowed*TargetSlope);
        return new(allowed,min,target);
    }
}

/// <summary>XMM1, XMM2 and XMM3 at C9B230.</summary>
public readonly record struct GskThresholds(float Allowed, float Minimum, float Target);

public enum GskPath { Separated, Keep, Manifold, SearchThenManifold }

/// <summary>Command-4 dispatch decision before TOI search and contact
/// generation. Bound is the conservative end distance, not a contact.</summary>
public readonly record struct GskPrediction(GskPath Path, bool Sampled, Vector4 Travel, float Bound,
    GskThresholds? Search = null);

/// <summary>One C99EB0 point, with the manager's ID and
/// features in stored order rather than solver order.</summary>
public readonly record struct GskContact(ushort Id, CapsuleBoxFeatures Features, ProxyClosestPoint Point);

/// <summary>Class-1 dispatcher values at +4, +8 and +C for an
/// articulated capsule against a fixed box.</summary>
public readonly record struct GskDiscrete(ToiInterval Interval, float CreateDistance4, float CreateDistance,
    float KeepDistance);

public sealed partial class RigidAgents<T> where T : class
{
    /// <summary>C05D80 → C2F850 → C2F410. Pass bodies in link order.
    /// Follow with UpdateCapsuleBox for persistent contacts. A discrete recheck can use
    /// class 1 even when the original pair quality was predictive.</summary>
    public GskPrediction PredictCapsuleBox(RigidAgent<T> link, GskBody first, GskBody second,
        ToiInterval interval, float tolerance, GskQuality quality, bool forceManifold = false)
    {
        if (link.InitialSupport is not { Dimensions: 0xf2 } seed || link.Route.Slot != AgentSlot.Gsk ||
            Find(link.First,link.Second) != link)
            throw new NotSupportedException("Expected a live slot-10 capsule/box link.");
        if (!(interval.Duration >= 0 && float.IsFinite(interval.Duration) && tolerance >= 0 && quality.KeepDistance >= 0 &&
            quality.Class is >= CollisionClass.Discrete and <= CollisionClass.Impact && (quality.Discrete || quality.Levels > 1) &&
            first.Angle >= 0 && second.Angle >= 0 && first.Radius >= 0 && second.Radius >= 0 &&
            first.AllowedPenetration >= 0 && second.AllowedPenetration >= 0))
            throw new ArgumentException("Invalid prediction interval or quality.");
        float a = first.Fraction(interval.Duration), b = second.Fraction(interval.Duration);
        var travel = new Vector4((first.Sweep.Start-first.Sweep.End)*a+(second.Sweep.End-second.Sweep.Start)*b,
            a*first.Angle*first.Radius+b*second.Angle*second.Radius);
        var features = link.GskCache ?? new CapsuleBoxFeatures(new CapsuleBoxCache(seed.First,seed.Second));
        var plane = link.SeparatingNormal;
        bool stale = link.SeparatingTime != interval.Start;
        if (stale && quality.Discrete)
        {
            const float invalid = -3.40282e38f;
            link.SetSeparation(interval.End,new(0,0,0,invalid));
            link.GskCache = features;
            return new(GskPath.Manifold,false,travel,invalid);
        }
        if (stale)
        {
            var left = bodies[link.First].Geometry;
            var right = bodies[link.Second].Geometry;
            ProxyCapsule capsule = new(left.Vertex0,left.End,left.Radius);
            var frame = first.Sweep.SampleCollision(interval.Start);
            ProxyBox box = new(second.Sweep.SampleCollision(interval.Start),right.Vertex0,right.Radius);
            var search = CapsuleBoxSearch.Select(capsule,frame,box,features);
            var solution = search.Features.Publish(capsule,frame,box,0,search.PenetrationAxis);
            var local = solution.LocalPlane;
            plane = new(MovementArbiter.Rotate(local.AsVector3(),frame),local.W-(left.Radius+right.Radius));
            if (search.Change) features = search.Features.Store(features);
        }
        link.GskCache = features;
        float projected = (travel.Z*plane.Z+travel.W)+(travel.Y*plane.Y+travel.X*plane.X);
        float bound = plane.W-projected;
        link.SetSeparation(interval.End,plane);
        if (bound >= tolerance)
        {
            link.SetSeparation(interval.End,plane with { W = bound });
            return new(GskPath.Separated,stale,travel,bound);
        }
        if (!quality.Discrete)
        {
            var limits = quality.Thresholds(Math.Min(first.AllowedPenetration,second.AllowedPenetration),plane.W);
            if (bound < limits.Minimum) return new(GskPath.SearchThenManifold,stale,travel,bound,limits);
        }
        if (bound <= quality.KeepDistance || forceManifold)
            return new(GskPath.Manifold,stale,travel,bound);
        link.SetSeparation(interval.End,plane with { W = bound });
        return new(GskPath.Keep,stale,travel,bound);
    }

    /// <summary>C9A890 with an empty manifold and no welding. Use after
    /// a manifold dispatch, even if the TOI search missed. The callback
    /// returns a contact manager ID or 65535 on rejection.</summary>
    public GskContact? FinishCapsuleBox(RigidAgent<T> link, float tolerance, float createDistance,
        float createDistance4, Func<ProxyClosestPoint,int> add)
    {
        if (link.GskContact != null) throw new InvalidOperationException("Expected an empty manifold.");
        UpdateCapsuleBox(link,GskPath.Manifold,tolerance,createDistance,createDistance4,add,
            _ => throw new InvalidOperationException("Unexpected retained point."));
        return link.GskContact;
    }

    /// <summary>Complete one prediction (including separated exits).
    /// Returns process output in solver order. The link keeps the
    /// manifold in feature order. Supply manager add and remove slots.</summary>
    public IReadOnlyList<GskContact> UpdateCapsuleBox(RigidAgent<T> link, GskPath path, float tolerance,
        float createDistance, float createDistance4, Func<ProxyClosestPoint,int> add, Action<int> remove,
        bool retryInvalid = false)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        if (link.GskCache is not { } cache || Find(link.First,link.Second) != link)
            throw new InvalidOperationException("Expected a live predicted capsule/box link.");
        if (path == GskPath.Separated)
        {
            link.ClearGskContacts(remove);
            return [];
        }
        if (path == GskPath.Keep && link.GskContact == null) return [];
        var left = bodies[link.First];
        var right = bodies[link.Second];
        ProxyCapsule capsule = new(left.Geometry.Vertex0,left.Geometry.End,left.Geometry.Radius);
        var frame = left.Frame();
        ProxyBox box = new(right.Frame(),right.Geometry.Vertex0,right.Geometry.Radius);
        bool retry = false;
        if (path == GskPath.Keep)
        {
            var retained = GskManifold.Retain(link.StoredContacts,left.Geometry,frame,right.Geometry,box.Frame,
                link.SeparatingNormal.AsVector3(),tolerance,remove,0,-1,out retry);
            // C2F7F4 rewinds the output but keeps any removals.
            if (!retry || !retryInvalid) return retained;
        }
        var search = CapsuleBoxSearch.Select(capsule,frame,box,cache);
        var solution = search.Features.Publish(capsule,frame,box,tolerance,search.PenetrationAxis);
        if (search.Change) cache = search.Features.Store(cache);
        link.GskCache = cache;
        var local = solution.LocalPlane;
        // C977D0 subtracts radii separately, unlike C2F850.
        var normal = MovementArbiter.Rotate(local.AsVector3(),frame);
        float gap = local.W-capsule.Radius-box.ConvexRadius;
        link.SetSeparation(link.SeparatingTime!.Value,new(normal,gap));
        if (solution.Hit is not { } point)
        {
            link.ClearGskContacts(remove);
            return [];
        }
        return GskManifold.Update(link.StoredContacts,cache,point,left.Geometry,frame,right.Geometry,box.Frame,
            tolerance,cache.CountA+cache.CountB == 4 ? createDistance4 : createDistance,add,remove,retry);
    }
}
