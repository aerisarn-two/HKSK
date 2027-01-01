using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.MovementArbiter;

namespace HKSK.Simulation;

/// <summary>B7D9F0 shares one event among the world (2) and bodies
/// (0, 1). The editable time is private to discovery; C9C4B1 publishes
/// the original cast time. The features are sorted for the listener.</summary>
public sealed class ToiDiscovery
{
    public ToiEvent Contact { get; }
    public CapsuleBoxFeatures? Features { get; }
    public float Time { get; set; }
    public bool Reject { get; set; }
    public int Source { get; internal set; }

    internal ToiDiscovery(ToiEvent contact, CapsuleBoxFeatures? features)
    {
        Contact = contact;
        Time = contact.Time;
        Features = features;
    }
}

/// <summary>Unkeyed C9B230 candidate, before material listeners.</summary>
public readonly record struct GskHit(float Time, float Speed, Vector3 Position, Vector4 Normal)
{
    public CapsuleBoxFeatures? Features { get; init; }

    /// <summary>B7E370 → B7D9F0 → 10D5BE0. A rejected candidate sends
    /// removal notices before returning false. Queue overflow does not.</summary>
    public bool Offer(ToiQueue queue, ToiPair pair, ContactMaterial first, ContactMaterial second)
    {
        var contact = Discover(pair,first,second);
        return contact != null && queue.TryAdd(pair,Time,contact.Speed,contact.Position,contact.Normal,contact.Properties.Span);
    }

    internal ToiEvent? Discover(ToiPair pair, ContactMaterial first, ContactMaterial second)
    {
        if (first.KeyCount != 0 || second.KeyCount != 0)
            throw new NotSupportedException("Expected unkeyed contact materials.");
        Span<byte> properties = stackalloc byte[60];
        properties.Clear();
        (properties[16],properties[17]) = first.Combine(second);
        BitConverter.TryWriteBytes(properties[24..],321f);
        var listeners = pair.Listeners;
        var contact = new ToiEvent(pair,Time,Speed,new(Position,0),Normal,properties);
        if (listeners.World.Count == 0 && listeners.First.Count == 0 && listeners.Second.Count == 0)
            return contact;
        var discovery = new ToiDiscovery(contact,Features);
        listeners.Discover(discovery);
        if (discovery.Reject)
        {
            listeners.RemoveToi(contact);
            return null;
        }
        return contact;
    }
}

/// <summary>Unkeyed contact manager for one predictive link. Process
/// receives nonempty collision output in solver order.</summary>
public sealed record GskManager(ContactMaterial First, ContactMaterial Second, ContactListeners Listeners,
    Func<ProxyClosestPoint,int> Add, Action<int> Remove, Action<IReadOnlyList<GskContact>> Process);

public readonly record struct GskSample(float Fraction, Vector4 LocalPlane, Vector3 Point);

/// <summary>Optional diagnostics for a single cast.</summary>
public sealed class GskCastTrace
{
    public List<float> Steps { get; } = [];
    public List<GskSample> Refinements { get; } = [];
    public List<float> AngularLimits { get; } = [];
    public bool AdjustedSpeed { get; internal set; }
}

/// <summary>Dispatcher settings for predictive capsules against fixed boxes.
/// The fixed sweep and both allowed penetrations are required for prediction.</summary>
public sealed record PredictiveSupports<T>(CollisionClass Class, float Levels, float MaxVelocity,
    float AllowedPenetration, Func<T,GskBody> Fixed) where T : class;

public sealed partial class RigidAgents<T> where T : class
{
    internal bool SupportsFixedSolve(T handle)
    {
        CheckMotionLinks(handle);
        var attached = links[handle];
        foreach (var e in attached)
        {
            if (e.Support?.Manager == null || e.Route.Quality != attached[0].Route.Quality ||
                e.Route.Quality is < CollisionClass.Discrete or > CollisionClass.Character)
                return false;
        }
        return true;
    }

    /// <summary>10D5280 for a standalone moving capsule. Process the
    /// current track in storage order, after all broadphase batches.</summary>
    public void ProcessFixedSupports(T handle, MotionSlot motion, float tolerance, GskDiscrete config,
        ToiQueue queue, bool fast = false, PredictiveSupports<T>? prediction = null)
    {
        var track = tracks[bodies[handle].Island];
        if (!SupportsFixedSolve(handle) || track.Count != links[handle].Count || track.Any(e =>
            !ReferenceEquals(e.First,handle) || e.Route.Quality != CollisionClass.Discrete && prediction?.Class != e.Route.Quality))
            throw new NotSupportedException("Expected a single-body track of material-backed fixed supports and matching prediction settings.");
        foreach (var e in track)
            ProcessFixedSupport(e,motion,tolerance,config,queue,fast,e.Route.Quality == CollisionClass.Discrete ? null : prediction);
    }

    /// <summary>10D6810 deferred class-1 recheck after SimpleToi freezes
    /// the moving body. Pass the interval from Queue.ResponseInterval.</summary>
    public void RecheckFixedSupport(RigidAgent<T> link, MotionSlot motion, float tolerance,
        GskDiscrete config, ToiQueue queue, bool fast = false)
    {
        if (link.Route.Quality != CollisionClass.SimpleToi || motion.Motion.Frame.Sweep?.InverseDelta != 0 ||
            queue != continuous || queue.ResponseInterval != config.Interval)
            throw new InvalidOperationException("Expected the frozen simple contact and current response interval.");
        ProcessFixedSupport(link,motion,tolerance,config,queue,fast,null);
    }

    /// <summary>10D7820 before the full response solve. Use the sampled
    /// transform and damped velocities, before shortening the sweep.</summary>
    public bool QueryFixedImpact(RigidAgent<T> link, MotionSlot motion, float tolerance,
        GskDiscrete config, ToiQueue queue, bool fast = false)
    {
        if (link.Route.Quality is < CollisionClass.FullToi or > CollisionClass.Character ||
            queue != continuous ||
            config.Interval.Duration != 0 || config.Interval.Start != queue.ResponseInterval?.Start)
            throw new InvalidOperationException("Expected a class-3–6 support at the current impact time.");
        ProcessFixedSupport(link,motion,tolerance,config,queue,fast,null,CollisionClass.Impact);
        return link.Support!.Manager!.Points.Count != 0;
    }

    /// <summary>10D8C84: visit the collidable's links before reading
    /// FixedMasters. Empty managers can attach and old contacts can detach.</summary>
    public bool QueryFixedImpacts(T handle, MotionSlot motion, float tolerance,
        GskDiscrete config, ToiQueue queue, bool fast = false)
    {
        if (!SupportsFixedSolve(handle)) throw new NotSupportedException("Expected fixed capsule supports.");
        foreach (var link in links[handle]) QueryFixedImpact(link,motion,tolerance,config,queue,fast);
        return FixedMasters(handle).Count != 0;
    }

    /// <summary>10D63D0 after publishing the shortened sweep. The moving
    /// collidable supplies link order, not the island's agent track.</summary>
    public void RecastFixedSupports(T handle, MotionSlot motion, float tolerance,
        GskDiscrete config, ToiQueue queue, PredictiveSupports<T> prediction, bool fast = false)
    {
        if (queue != continuous || queue.ResponseInterval != config.Interval ||
            prediction.Class is < CollisionClass.FullToi or > CollisionClass.Character ||
            !SupportsFixedSolve(handle) || links[handle].Any(e => e.Route.Quality != prediction.Class))
            throw new InvalidOperationException("Expected full-response links and the remaining impact interval.");
        foreach (var link in links[handle])
            ProcessFixedSupport(link,motion,tolerance,config,queue,fast,prediction);
    }

    private void ProcessFixedSupport(RigidAgent<T> link, MotionSlot motion, float tolerance,
        GskDiscrete config, ToiQueue queue, bool fast, PredictiveSupports<T>? prediction,
        CollisionClass fallback = CollisionClass.Discrete)
    {
        var first = GskBody.FromMotion(motion.Motion,motion.Settings.Radius,prediction?.AllowedPenetration ?? 0);
        GskQuality quality = prediction == null ? new(fallback,0,config.KeepDistance) :
            new(prediction.Class,prediction.Levels,config.KeepDistance) { MaxVelocity = prediction.MaxVelocity };
        ProcessCapsuleBox(link,first,prediction?.Fixed(link.Second) ?? default,config.Interval,tolerance,quality,
            config.CreateDistance,config.CreateDistance4,CapsuleBoxManager(link,motion.Toi,fast),queue);
    }

    /// <summary>Bind the current motion to a material-backed class-1–6
    /// link for one ProcessCapsuleBox visit. Refresh after a motion change.
    /// The manifold, delay and solver attachment belong to the link.</summary>
    public GskManager CapsuleBoxManager(RigidAgent<T> link, ToiMotion moving, bool fast = false)
    {
        if (link.Route is not { Slot: AgentSlot.Gsk, Quality: >= CollisionClass.Discrete and <= CollisionClass.Character } ||
            link.Support is not { Manager: { } manager } patch ||
            link.Island is JointRagdoll ||
            moving.Type != HKX2.MotionType.MOTION_BOX_INERTIA || moving.Motion.Frame.Sweep is not { } sweep ||
            Find(link.First,link.Second) != link)
            throw new NotSupportedException("Expected a live single-body material-backed capsule/box contact.");
        var a = bodies[link.First];
        var b = bodies[link.Second];
        var body = new ContactBody(sweep.End,moving.Motion.Linear,moving.Motion.Angular,moving.Inverse.W,default);
        return new(a.Material!.Value,b.Material!.Value,manager.Listeners!,
            p => AddPoint(link,p,body,default,fast),id => RemoveContact(link,id),points =>
            {
                Span<(ushort Id,ProxyClosestPoint Hit)> ordered = stackalloc (ushort,ProxyClosestPoint)[points.Count];
                for (int i = 0; i < points.Count; i++) ordered[i] = (points[i].Id,points[i].Point);
                Publish(ordered,patch,a,b);
            });
    }

    /// <summary>10D5280 for one unwelded capsule/box entry. Discovery
    /// precedes the endpoint manifold, but queue insertion follows Process.
    /// Pass class 1 for a deferred recheck or class 7 at full impact.
    /// Returns true on insertion.</summary>
    public bool ProcessCapsuleBox(RigidAgent<T> link, GskBody first, GskBody second, ToiInterval interval,
        float tolerance, GskQuality quality, float createDistance, float createDistance4,
        GskManager manager, ToiQueue queue)
    {
        if (!quality.Discrete && quality.Class != link.Route.Quality ||
            quality.Class == CollisionClass.Impact && (interval.Duration != 0 || link.Route.Quality < CollisionClass.FullToi) ||
            manager.First.KeyCount != 0 || manager.Second.KeyCount != 0)
            throw new NotSupportedException("Expected unkeyed materials and the link quality or a discrete recheck.");
        if (!quality.Discrete && (continuous ??= queue) != queue)
            throw new InvalidOperationException("Use one continuous queue per world.");
        ToiEvent? contact = null;
        GskPrediction prediction;
        if (quality.Discrete)
            prediction = PredictCapsuleBox(link,first,second,interval,tolerance,quality);
        else if (CastCapsuleBox(link,first,second,interval,tolerance,quality,out prediction) is { } hit)
        {
            var pair = new ToiPair(new(link.First,bodies[link.First].EntityId),
                new(link.Second,bodies[link.Second].EntityId),manager.Listeners,quality.Class == CollisionClass.SimpleToi)
                { Manager = link.ManagerIdentity };
            contact = hit.Discover(pair,manager.First,manager.Second);
        }
        var points = UpdateCapsuleBox(link,prediction.Path,tolerance,createDistance,createDistance4,
            manager.Add,manager.Remove);
        if (points.Count != 0) manager.Process(points);
        return contact != null && queue.TryAdd(contact.Pair,contact.Time,contact.Speed,
            contact.Position,contact.Normal,contact.Properties.Span);
    }

    /// <summary>Predict and, when requested, search a capsule/box
    /// link. Supply both angular deltas and the dispatcher maximum velocity.
    /// End-of-step manifold generation follows this stage independently.</summary>
    public GskHit? CastCapsuleBox(RigidAgent<T> link, GskBody first, GskBody second, ToiInterval interval,
        float tolerance, GskQuality quality, out GskPrediction prediction, GskCastTrace? trace = null)
    {
        if (!(quality.MaxVelocity > 0 && float.IsFinite(quality.MaxVelocity) && interval.Duration > 0 &&
            first.AllowedPenetration > 0 && second.AllowedPenetration > 0))
            throw new ArgumentException("Expected positive speed, duration and allowed penetration.");
        prediction = PredictCapsuleBox(link,first,second,interval,tolerance,quality);
        if (prediction.Search is not { } limits) return null;
        var cast = new GskCast(bodies[link.First].Geometry,bodies[link.Second].Geometry,first,second,
            interval,quality,limits,prediction.Travel.AsVector3(),trace);
        var plane = link.SeparatingNormal;
        var features = link.GskCache!.Value;
        var hit = cast.Search(ref plane,ref features);
        link.SetSeparation(interval.End,plane);
        link.GskCache = features;
        return hit;
    }
}

internal sealed partial class GskCast(RigidPrimitive left, RigidPrimitive right, GskBody a, GskBody b,
    ToiInterval step, GskQuality quality, GskThresholds limits, Vector3 travel, GskCastTrace? trace)
{
    private readonly Vector3 wa = a.AngularDelta*a.Fraction(step.Duration);
    private readonly Vector3 wb = b.AngularDelta*b.Fraction(step.Duration);
    private readonly float epsilon = limits.Allowed*(quality.TargetSlope*-.3f);
    private readonly float minStep = Math.Max(limits.Allowed*(5/quality.MaxVelocity),.005f/quality.MaxVelocity)
        *step.InverseDuration;
    private readonly float minTime = quality.MinimumSlope*(quality.Class < CollisionClass.Higher ? -2 : -1)/quality.MaxVelocity;
    private readonly ProxyCapsule capsule = new(left.Vertex0,left.End,left.Radius);
    private CapsuleBoxFeatures features;
    private bool changed;

    private (Matrix4x4 A,Matrix4x4 B) Frames(float fraction)
    {
        float offset = fraction*step.Duration;
        return (a.Sweep.SampleCollision(step.Start,offset),b.Sweep.SampleCollision(step.Start,offset));
    }

    private GskSample Sample(float fraction, Matrix4x4 frame, Matrix4x4 other, Vector3? reuse = null)
    {
        var box = new ProxyBox(other,right.Vertex0,right.Radius);
        if (reuse is Vector3 axis)
            return Locked(fraction,CapsuleBoxCache.Relative(frame,other),Rotate(axis,Matrix4x4.Transpose(frame)));
        var search = CapsuleBoxSearch.Select(capsule,frame,box,features);
        changed |= search.Change;
        features = search.Features;
        var result = features.Publish(capsule,frame,box,0,search.PenetrationAxis);
        var local = result.LocalPlane;
        var point = features.CountA == 1 ? left.Vertex(features.V0) : result.Edge ??
            (ProxyStep.Raised(CapsuleBoxCache.Relative(frame,other),right.Vertex(features.V2),0)+local.AsVector3()*local.W);
        return new(fraction,local,point);
    }

    // C987D0 when the solver did not replace the support set.
    private GskSample Locked(float fraction, Matrix4x4 relative, Vector3 axis)
    {
        var f = features;
        Vector3 Corner(int id) => ProxyStep.Raised(relative,right.Vertex(id),0);
        var point = left.Vertex(f.V0);
        var corner = Corner(f.CountA == 1 ? f.V1 : f.V2);
        var delta = point-corner;
        float distance = Dot(delta,axis);
        if (f.CountA == 1 && f.CountB == 1)
        {
            float square = Dot(delta,delta);
            if (distance*1000 >= square)
            {
                float inv = square == 0 ? 0 : ReciprocalRoot(square);
                axis = delta*inv;
                distance = square*inv;
            }
        }
        else if (f.CountB == 3)
        {
            var last = Corner(f.V3);
            var normal = Cross(last-Corner(f.V2),corner-last);
            float square = Dot(normal,normal);
            if (float.IsNegative(Dot(normal,axis))) normal = -normal;
            axis = square == 0 ? default : normal*ReciprocalRoot(square);
            distance = Dot(delta,axis);
        }
        else if (f.CountA == 2)
        {
            point = f.CountB == 1 ? corner+axis*distance :
                SegmentPair.Closest(point,left.Vertex(f.V1)-point,corner,Corner(f.V3)-corner).First;
        }
        return new(fraction,new(axis,distance),point);
    }

    internal GskHit? Search(ref Vector4 plane, ref CapsuleBoxFeatures cache)
    {
        features = cache;
        var hit = Advance(ref plane);
        if (changed) cache = features.Store(cache);
        return hit;
    }

    private GskHit? Advance(ref Vector4 plane)
    {
        float low = 0, high = 0, prior = plane.W;
        Vector3 previousAxis = default, boxNormal = default, boxPoint = default;
        bool disableLimit = false;
        while (plane.W > limits.Target+epsilon)
        {
            float remaining = 1-high;
            if (remaining <= 0) return null;
            var normal = plane.AsVector3();
            float linear = Dot(travel,normal);
            float angular = Length(Cross(wa,normal))*a.Radius+Length(Cross(wb,normal))*b.Radius;
            float closing = linear+angular;
            if (closing <= 0 || plane.W-closing*remaining > limits.Minimum) return null;
            float advance = (plane.W-limits.Minimum)/closing;
            if (advance < .2f && !disableLimit && high > 0 && linear < angular)
            {
                float limit = AngularLimit(high,boxNormal,boxPoint,closing);
                trace?.AngularLimits.Add(limit);
                disableLimit = advance*2 > limit-high;
                advance = Math.Max(advance,limit-high);
            }
            if (advance+high >= 1) return null;
            low = high;
            prior = plane.W;
            previousAxis = normal;
            high = Math.Min(1,high+Math.Max(advance,minStep));
            if (high == low) throw new InvalidDataException("Stalled predictive sweep.");
            trace?.Steps.Add(high);
            var (frame,other) = Frames(high);
            var sample = Sample(high,frame,other);
            var local = sample.LocalPlane;
            normal = Rotate(local.AsVector3(),frame);
            plane = new(normal,local.W-left.Radius-right.Radius);
            var relative = CapsuleBoxCache.Relative(frame,other);
            boxPoint = Rotate(sample.Point-local.AsVector3()*local.W-relative.Translation,Matrix4x4.Transpose(relative));
            boxNormal = Rotate(normal,Matrix4x4.Transpose(other));
        }
        if (high == low) throw new NotSupportedException("Expected a sweep starting above the TOI target.");
        return Refine(low,prior,high,plane.W,previousAxis);
    }

    private static float Length(Vector3 v) => MathF.Sqrt(Dot(v,v));

    private GskHit? Refine(float low, float prior, float high, float distance, Vector3 previousAxis)
    {
        float slope = (distance-prior)/(high-low);
        float radii = left.Radius+right.Radius;
        for (int i = 0; i < 10; i++)
        {
            float change = distance-prior;
            if (change > -epsilon)
            {
                high = low;
                change = .5f;
            }
            bool done = Math.Abs(distance-limits.Target) < epsilon;
            float t = Math.Clamp((limits.Target-prior)/change,.1f,.9f);
            float fraction = done ? high : (1-t)*low+t*high;
            var (frame,other) = Frames(fraction);
            var sample = Sample(fraction,frame,other,done || !changed ? previousAxis : null);
            trace?.Refinements.Add(sample);
            float gap = sample.LocalPlane.W-radii;
            if (done || Math.Abs(gap-limits.Target) < epsilon || low == high || i == 9)
            {
                float time = Math.Max(fraction*step.Duration,minTime)+step.Start;
                if (time >= step.End-minTime) return null;
                var axis = Rotate(sample.LocalPlane.AsVector3(),frame);
                var point = ProxyStep.Raised(frame,sample.Point,0)+axis*(-left.Radius-gap);
                return new GskHit(time,Speed(time,point,axis,slope),point,new(axis,gap))
                    { Features = features.Store(default) };
            }
            if (gap < limits.Target) (high,distance) = (fraction,gap);
            else (low,prior) = (fraction,gap);
        }
        throw new InvalidOperationException();
    }

    private float Speed(float time, Vector3 point, Vector3 normal, float slope)
    {
        Vector3 Arm(SweptBody body)
        {
            float t = (time-body.BaseTime)*body.InverseDelta;
            return point-(body.Start*(1-t)+body.End*t);
        }
        var first = Cross(wa,Arm(a.Sweep));
        var second = Cross(wb,Arm(b.Sweep));
        float speed = Dot(first-travel-second,normal);
        if (slope < speed)
        {
            if (slope > speed*1.2f) speed = slope;
            else
            {
                if (trace != null) trace.AdjustedSpeed = true;
                float x = Dot(first,normal), y = Dot(second,normal);
                speed = Math.Min(0,x*(x > 0 ? 1/1.2f : 1.2f)+Dot(-travel,normal)+y*(y < 0 ? -1/1.2f : -1.2f));
            }
        }
        return speed*step.InverseDuration;
    }
}
