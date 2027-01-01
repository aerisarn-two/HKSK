using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Local primitive geometry. Vertex zero is the origin of a
/// sphere, the positive corner of a box or the first capsule endpoint.</summary>
public readonly record struct RigidPrimitive(RigidShape Kind, float Radius, Vector3 Vertex0, Vector3 End = default)
{
    public SweepBounds Bounds(Matrix4x4 frame, float tolerance) => Kind switch
    {
        RigidShape.Sphere when Vertex0 == default => SweepBounds.Sphere(frame.Translation,Radius,tolerance),
        RigidShape.Box => SweepBounds.Box(new(frame,Vertex0,Radius),tolerance),
        RigidShape.Capsule => SweepBounds.Capsule(frame,Vertex0,End,Radius,tolerance),
        _ => throw new InvalidDataException("Expected a sphere, box or capsule.")
    };

    internal int Dimension => Kind switch
    {
        RigidShape.Sphere => 1, RigidShape.Box => 15, RigidShape.Capsule => 2,
        _ => throw new InvalidDataException()
    };

    internal int Support(Vector3 direction) => Kind switch
    {
        RigidShape.Sphere => 0,
        RigidShape.Box => CapsuleBoxCache.BoxSupport(direction),
        RigidShape.Capsule => CapsuleBoxCache.CapsuleSupport(new(Vertex0,End,Radius),direction),
        _ => throw new InvalidDataException()
    };

    internal Vector3 Vertex(int id) => Kind == RigidShape.Box ? CapsuleBoxFeatures.Corner(Vertex0,id) :
        id == 0 ? Vertex0 : End;

    internal ProxyClosestPoint? AgainstSphere(Vector3 center, float radius, Matrix4x4 frame, float tolerance)
    {
        if (Kind == RigidShape.Box) // C86710
            return ProxyClosestPoint.SphereBox(center,radius,new(frame,Vertex0,Radius),tolerance);
        if (Kind == RigidShape.Capsule) // C82B70
            return new ProxyCapsule(Vertex0,End,Radius).Sphere(center,radius,frame,tolerance);
        // C813F0 uses division by sqrt, not the refined reciprocal
        // used by the other agents. Equality at the threshold is a miss.
        var delta = center - frame.Translation;
        float square = RagdollMapper.Dot(delta,delta);
        float radii = radius + Radius, limit = radii + tolerance;
        if (square >= limit*limit) return null;
        float inverse = square > 0 ? 1f/MathF.Sqrt(square) : 0;
        var normal = square > 0 ? delta*inverse : Vector3.UnitX;
        return new(frame.Translation + normal*Radius, normal, square*inverse-radii);
    }
}

/// <summary>C2F390 → C95760 initialization, before any narrowphase query.</summary>
public readonly record struct RigidSupport(int First, int Second, int Dimensions)
{
    public static RigidSupport Seed(RigidCollidable a, RigidCollidable b)
    {
        var relative = CapsuleBoxCache.Relative(a.Frame(),b.Frame());
        var corner = ProxyStep.Raised(relative,b.Geometry.Vertex0,0);
        int first = a.Geometry.Support(corner-a.Geometry.Vertex0);
        var offset = corner-a.Geometry.Vertex(first);
        int second = b.Geometry.Support(-MovementArbiter.Rotate(offset,Matrix4x4.Transpose(relative)));
        return new(first,second,a.Geometry.Dimension | b.Geometry.Dimension << 4);
    }
}

/// <summary>Entry counts, excluding the ownership flags at +10A and +11C.
/// Include a child's parent joint in Masters and any existing child
/// joint pointers in Slaves.</summary>
public readonly record struct ConstraintCapacity(int Masters, int Slaves);

/// <summary>Primitive collidable. The registered copy follows its
/// active island when a queued merge is serviced.</summary>
public readonly record struct RigidCollidable(object Island, uint Filter, BodyQuality Quality, RigidPrimitive Geometry,
    Func<Matrix4x4> Frame)
{
    public RigidShape Shape => Geometry.Kind;
    public bool Fixed { get; init; }
    /// <summary>Motion +C0 for a timed capsule link, distinct from shape radius.</summary>
    public float? MotionRadius { get; init; }
    public ushort ProcessDelay { get; init; }
    /// <summary>Set the skeleton body index on a moving sphere or capsule and
    /// provide both materials for automatic discovery.</summary>
    public int? Body { get; init; }
    public ContactMaterial? Material { get; init; }
    public uint EntityId { get; init; }
    public ConstraintCapacity? Reserved { get; init; }
    /// <summary>Seed the reverse list with joints in child index order.</summary>
    public bool IncludeJointSlaves { get; init; }
}

/// <summary>B35320 quality matrix and C055D0 agent selection for the
/// stock dispatcher after the Skyrim extension (sphere, box, capsule).</summary>
public readonly record struct RigidAgentRoute(CollisionClass Quality, AgentSlot Slot, bool Flip, ChildAgent Child = ChildAgent.None)
{
    public AgentCommand Command => Slot switch
    {
        AgentSlot.Delegate => AgentCommand.Delegate,
        AgentSlot.Gsk => AgentCommand.CallWithTime,
        AgentSlot.BoxBox => AgentCommand.Call,
        _ => throw new InvalidDataException()
    };

    private static ReadOnlySpan<byte> Matrix =>
    [
        0,0,1,2,4,5,4,1,6,3,
        0,0,1,1,3,3,3,1,3,3,
        1,1,1,1,1,1,3,1,1,1,
        2,1,1,1,1,1,3,1,1,1,
        4,3,1,1,1,3,3,1,3,3,
        5,3,1,1,3,3,3,1,3,3,
        4,3,3,3,3,3,3,1,3,3,
        1,1,1,1,1,1,1,1,1,1,
        6,3,1,1,3,3,3,1,3,3,
        3,3,1,1,3,3,3,1,3,3
    ];

    public static CollisionClass PairQuality(BodyQuality a, BodyQuality b)
    {
        const int stride = (int)BodyQuality.KeyframedReporting + 1;
        if ((int)a >= stride || (int)b >= stride) throw new ArgumentOutOfRangeException();
        return (CollisionClass)Matrix[stride*(int)a+(int)b];
    }

    public static RigidAgentRoute? Select(RigidCollidable a, RigidCollidable b, bool continuousQualities)
    {
        var quality = PairQuality(a.Quality,b.Quality);
        if (quality == CollisionClass.Disabled) return null;
        if (!Enum.IsDefined(a.Shape) || !Enum.IsDefined(b.Shape))
            throw new NotSupportedException("Expected a sphere, box or capsule.");
        if (continuousQualities && quality != CollisionClass.Discrete) return new(quality,AgentSlot.Gsk,false);
        if (a.Shape == RigidShape.Box && b.Shape == RigidShape.Box) return new(quality,AgentSlot.BoxBox,false);
        // Slot 1 delegates orientation to the ordinary pair table.
        if (a.Shape == RigidShape.Sphere || b.Shape == RigidShape.Sphere)
        {
            bool flip = a.Shape != RigidShape.Sphere;
            var child = (flip ? a.Shape : b.Shape) switch
            {
                RigidShape.Sphere => ChildAgent.SphereSphere,
                RigidShape.Box => ChildAgent.SphereBox,
                _ => ChildAgent.SphereCapsule
            };
            return new(quality,AgentSlot.Delegate,flip,child);
        }
        if (a.Shape == RigidShape.Capsule && b.Shape == RigidShape.Capsule)
            return new(quality,AgentSlot.Delegate,false,ChildAgent.CapsuleCapsule);
        return new(quality,AgentSlot.Gsk,false);
    }
}

/// <summary>One persistent dispatcher entry. First/second are in agent
/// order, which can differ from the pair order that selected the island.</summary>
public sealed class RigidAgent<T> where T : class
{
    public T First { get; }
    public T Second { get; }
    public object Island { get; internal set; }
    public RigidAgentRoute Route { get; }
    public RigidSupport? InitialSupport { get; internal init; }
    /// <summary>Slot-10 capsule/box support IDs. Null until the first
    /// prediction, when InitialSupport supplies the seed.</summary>
    public CapsuleBoxFeatures? GskCache { get; internal set; }
    internal List<GskContact> StoredContacts { get; } = [];
    public IReadOnlyList<GskContact> GskContacts => StoredContacts;
    public GskContact? GskContact => StoredContacts.Count > 0 ? StoredContacts[0] : null;
    /// <summary>C9A310: remove in stored order before discarding the
    /// feature table. Also use from the link destruction callback.</summary>
    public void ClearGskContacts(Action<int> remove)
    {
        foreach (var contact in StoredContacts) remove(contact.Id);
        StoredContacts.Clear();
    }
    /// <summary>Command 4's separating-normal timestamp at +28. Supply
    /// the current cache value if another pass updated this agent.</summary>
    public float? SeparatingTime { get; private set; }
    public Vector4 SeparatingNormal { get; private set; }
    public void SetSeparation(float time, Vector4 normal)
    {
        SetSeparatingTime(time);
        SeparatingNormal = normal;
    }
    public void SetSeparatingTime(float time)
    {
        if (Route.Command != AgentCommand.CallWithTime || !float.IsFinite(time))
            throw new ArgumentException("Expected a finite slot-10 timestamp.");
        SeparatingTime = time;
    }
    public RagdollPatch? Support { get; internal set; }
    internal ContactManifold? PendingManager { get; set; }
    /// <summary>Dispatcher +8. Use the entry as the token when no
    /// material-backed manager was requested.</summary>
    public object ManagerIdentity => (object?)Support?.Manager ?? PendingManager ?? (object)this;
    public ushort ProcessCountdown => Support?.Manager?.ProcessCountdown ?? 0;
    public int FirstIndex { get; internal set; }
    public int SecondIndex { get; internal set; }
    public int TrackIndex { get; internal set; }
    /// <summary>Native slave slot including any initial joint pointers.</summary>
    public int ConstraintIndex { get; internal set; } = -1;
    internal readonly ushort[] Features;
    /// <summary>Ordinary agent IDs at +18. An empty feature is 65535.
    /// These are not dense manifold indices.</summary>
    public ReadOnlySpan<ushort> FeatureIds => Features;

    internal RigidAgent(T first, T second, object island, RigidAgentRoute route)
    {
        First = first;
        Second = second;
        Island = island;
        Route = route;
        if (route.Command == AgentCommand.CallWithTime) SeparatingTime = -1;
        Features = route.Child switch
        {
            ChildAgent.CapsuleCapsule => [ushort.MaxValue,ushort.MaxValue,ushort.MaxValue],
            ChildAgent.SphereSphere or ChildAgent.SphereCapsule or ChildAgent.SphereBox => [ushort.MaxValue],
            _ => []
        };
    }

    public T Opposite(T body) => ReferenceEquals(body,First) ? Second :
        ReferenceEquals(body,Second) ? First : throw new ArgumentException("Unrelated body.");
}

/// <summary>Serial entity/entity dispatcher for registered
/// primitives. Tracks are dense; each endpoint has a separate link list.
/// Observers must not change the dispatcher during delivery.</summary>
public sealed partial class RigidAgents<T>(SkyrimCollisionFilter filter, bool continuousQualities) where T : class
{
    private readonly Dictionary<T, RigidCollidable> bodies = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<T, List<RigidAgent<T>>> links = new(ReferenceEqualityComparer.Instance);
    private sealed class Storage(int count, int[] children, ConstraintCapacity capacity)
    {
        public RigidIsland<T>? Owner;
        public void Account(IslandUsage delta)
        {
            var island = Owner!;
            island.Usage = island.Usage.Combine(delta);
            if (delta.Constraints < 0) island.MarkSplit();
        }
        public int Masters = count;
        public readonly List<RigidAgent<T>> FixedMasters = [];
        public int MasterCapacity = capacity.Masters;
        public readonly int[] Children = children;
        public readonly List<RigidAgent<T>> Slaves = new(capacity.Slaves-children.Length);
        public int SlaveCount => Children.Length+Slaves.Count;
        public int SlaveCapacity => Children.Length+Slaves.Capacity;
    }

    private readonly Dictionary<T, Storage> constraints = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, List<RigidAgent<T>>> tracks = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<T, Dictionary<T,RagdollPatch>> supports = new(ReferenceEqualityComparer.Instance);
    private ToiQueue? continuous;
    /// <summary>Supply the world's queue for manually inserted TOIs.
    /// ProcessCapsuleBox binds it automatically on a predictive visit.</summary>
    public ToiQueue? Continuous { get => continuous; init => continuous = value; }
    /// <summary>Provide the shared world and body lists for each newly
    /// created automatic support manager, in manager order.</summary>
    public Func<T,T,ContactListeners?>? Listeners { get; init; }
    /// <summary>B35320 configuration +22 for predictive classes 2 and 3.</summary>
    public byte SimplePriority { get; init; } = 3;
    /// <summary>B35320 configuration +24 for predictive class 4.</summary>
    public byte HigherPriority { get; init; } = 4;
    /// <summary>B35320 configuration +26 for predictive classes 5 and 6.</summary>
    public byte CriticalPriority { get; init; } = 5;
    /// <summary>Exact-size relocation: endpoint, master (true) or slave
    /// (false), previous and new entry capacities, in allocation order.</summary>
    public Action<T,bool,int,int>? Growth { get; init; }
    /// <summary>B7F270 in track order, on time rebase or before the wake notification.
    /// Observers must not change the dispatcher during the visit.</summary>
    public Action<RigidAgent<T>,float,float>? Warped { get; init; }

    internal void Warp(object key, float oldTime, float newTime)
    {
        foreach (var e in tracks[key])
        {
            // C07189: exact match or invalidate. Slot 12 has no warp
            // callback; ordinary primitive child +50 is B3F890 (ret).
            if (e.SeparatingTime is float time) e.SetSeparatingTime(time == oldTime ? newTime : -1);
            Warped?.Invoke(e,oldTime,newTime);
        }
    }

    public void Register(T handle, RigidCollidable body)
    {
        ArgumentNullException.ThrowIfNull(body.Island);
        ArgumentNullException.ThrowIfNull(body.Frame);
        body.Geometry.Bounds(body.Frame(),0);
        int masters = !body.Fixed && body.Body is > 0 ? 1 : 0;
        int[] children = [];
        if (body.IncludeJointSlaves)
        {
            if (body.Fixed || body.Island is not JointRagdoll island || body.Body is not { } index ||
                (uint)index >= island.Motions.Length)
                throw new ArgumentException("Expected a skeleton body for joint pointers.");
            children = island.JointChildren(index);
        }
        var capacity = body.Reserved ?? new(masters,children.Length);
        if (capacity.Masters < masters || capacity.Masters > 0x3fff ||
            capacity.Slaves < children.Length || capacity.Slaves > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(body), "Invalid initial constraint storage.");
        bodies.Add(handle,body);
        links.Add(handle,[]);
        constraints.Add(handle,new(masters,children,capacity));
        if (!tracks.ContainsKey(body.Island)) tracks.Add(body.Island,[]);
    }

    public IReadOnlyList<RigidAgent<T>> Track(object island) => tracks[island];
    public IReadOnlyList<RigidAgent<T>> Links(T handle) => links[handle];
    public BodyQuality Quality(T handle) => bodies[handle].Quality;
    internal void CheckMotionLinks(T handle)
    {
        var body = bodies[handle];
        if (links[handle].Count != 0 && (body.Shape != RigidShape.Capsule || body.Fixed ||
            body.Island is JointRagdoll || links[handle].Any(e => !ReferenceEquals(e.First,handle) ||
                bodies[e.Second] is not { Fixed: true, Shape: RigidShape.Box or RigidShape.Capsule, Quality: BodyQuality.Fixed } ||
                body.Material != null && (e.Route.Slot != AgentSlot.Gsk || e.Support == null))))
            throw new NotSupportedException("Expected a moving capsule with fixed supports.");
    }

    internal void SetQuality(T handle, BodyQuality quality)
    {
        CheckMotionLinks(handle);
        bodies[handle] = bodies[handle] with { Quality = quality };
    }
    internal RigidCollidable Collidable(T handle) => bodies[handle];
    internal bool IsFixed(T handle) => bodies.TryGetValue(handle,out var body) && body.Fixed;
    internal void TrackUsage(RigidIsland<T> island)
    {
        if (island.Bodies.Any(b => constraints[b].Owner != null || links[b].Count != 0))
            throw new InvalidOperationException("Register an island once, before dispatch.");
        foreach (var b in island.Bodies) constraints[b].Owner = island;
    }

    // B60303 uses in-place tail swaps only if fewer than one eighth
    // of the bodies leave. Otherwise redistribute in original track order.
    internal void Partition(RigidIsland<T>[] parts, JointRagdoll? combined, Action<bool>? moved)
    {
        var home = parts[0];
        if (combined != null)
        {
            var old = tracks[combined];
            tracks.Remove(combined);
            tracks.Add(home.Key,old);
            foreach (var entry in old) entry.Island = home.Key;
        }
        var source = tracks[home.Key];
        foreach (var part in parts)
        {
            if (part != home) tracks.Add(part.Key,[]);
            int offset = combined == null ? 0 : bodies[part.Members[0]].Body!.Value;
            for (int j = 0; j < part.Members.Count; j++)
            {
                var body = part.Members[j];
                var current = bodies[body];
                // Separate has already rebased attached constraints.
                if (offset != 0)
                    foreach (var e in links[body])
                        if (ReferenceEquals(e.First,body) && e.ConstraintIndex < 0) e.Support!.Rebase(-offset);
                bodies[body] = current with { Island = part.Key, Body = current.Body-offset };
                var children = constraints[body].Children;
                for (int k = 0; k < children.Length; k++) children[k] -= offset;
                constraints[body].Owner = part;
            }
        }
        int total = parts.Sum(i => i.Members.Count);
        bool compact = 8*(total-home.Members.Count) < total;
        if (compact)
        {
            int j = 0;
            while (j < source.Count)
            {
                var e = source[j];
                if (Owner(e) == home.Key) { j++; continue; }
                source[j] = source[^1];
                source[j].TrackIndex = j;
                source.RemoveAt(source.Count-1);
                Move(e);
            }
        }
        else
        {
            var old = source.ToArray();
            source.Clear();
            foreach (var e in old) Move(e);
        }

        object Owner(RigidAgent<T> e) => bodies[bodies[e.First].Fixed ? e.Second : e.First].Island;
        void Move(RigidAgent<T> e)
        {
            e.Island = Owner(e);
            var track = tracks[e.Island];
            e.TrackIndex = track.Count;
            track.Add(e);
            moved?.Invoke(compact);
        }
    }

    // C05AA0: fill the partial 960-byte sector from the other track's
    // tail. Only then append whole sectors in their original order.
    internal void Absorb(RigidIsland<T> a, RigidIsland<T> b)
    {
        var survivor = a.Key;
        var retired = b.Key;
        var target = tracks[survivor];
        var source = tracks[retired];
        JointRagdoll? joined = null;
        if (survivor is JointRagdoll || retired is JointRagdoll)
        {
            bool Joins(RigidAgent<T> e)
            {
                var left = bodies[e.First].Island;
                var right = bodies[e.Second].Island;
                if (left == right) return e.Support is { Partner: not null, ObstacleId: not null };
                return e.PendingManager != null && ((left == survivor && right == retired) ||
                    (left == retired && right == survivor));
            }
            if (survivor is not JointRagdoll first || retired is not JointRagdoll second ||
                !target.All(Joins) || !source.All(Joins))
                throw new NotSupportedException("Expected internal or pending inter-rig agents on the joining tracks.");
            joined = JointRagdoll.Join(first,second);
            // Join moves the attached constraints. A miss can still
            // leave a live agent whose next hit must use the new slots.
            foreach (var entry in source)
                if (entry.ConstraintIndex < 0) entry.Support?.Rebase(a.Bodies.Count);
        }
        int remaining = source.Count;
        while (target.Count%6 != 0 && remaining > 0) Append(source[--remaining]);
        for (int i = 0; i < remaining; i++) Append(source[i]);
        source.Clear();
        tracks.Remove(retired);
        foreach (var handle in b.Bodies) constraints[handle].Owner = a;
        if (joined == null)
        {
            foreach (var handle in b.Bodies) bodies[handle] = bodies[handle] with { Island = survivor };
            return;
        }
        tracks.Remove(survivor);
        tracks.Add(joined,target);
        a.Key = joined;
        foreach (var handle in a.Bodies) bodies[handle] = bodies[handle] with { Island = joined };
        foreach (var handle in b.Bodies)
        {
            bodies[handle] = bodies[handle] with { Island = joined, Body = bodies[handle].Body+a.Bodies.Count };
            var children = constraints[handle].Children;
            for (int j = 0; j < children.Length; j++) children[j] += a.Bodies.Count;
        }
        foreach (var e in target)
        {
            e.Island = joined;
            if (e.Support != null) continue;
            var firstBody = bodies[e.First];
            var secondBody = bodies[e.Second];
            e.Support = new(firstBody.Body!.Value,1,e.PendingManager!)
                { ObstacleId = secondBody.EntityId, Partner = secondBody.Body };
            e.PendingManager = null;
        }

        void Append(RigidAgent<T> entry)
        {
            entry.Island = survivor;
            entry.TrackIndex = target.Count;
            target.Add(entry);
        }
    }
    /// <summary>Initial child joints at +110, before the contact pointers.</summary>
    public ReadOnlySpan<int> JointSlaves(T handle) => constraints[handle].Children;
    /// <summary>Contact portion of the slave list, in +110 order.</summary>
    public IReadOnlyList<RigidAgent<T>> Constraints(T obstacle) => constraints[obstacle].Slaves;
    /// <summary>Ordered master entries for single-body fixed box supports.
    /// Articulated islands expose their complete order through JointRagdoll.Masters.</summary>
    public IReadOnlyList<RigidAgent<T>> FixedMasters(T body) => constraints[body].FixedMasters;
    public ConstraintCapacity Capacity(T handle)
    {
        var storage = constraints[handle];
        return new(storage.MasterCapacity,storage.SlaveCapacity);
    }

    /// <summary>Reserve an island patch for one moving sphere against a
    /// fixed primitive. Bind before the first overlap. The patch manager
    /// supplies the pair's materials and must not be shared.</summary>
    public void BindSupport(T moving, T obstacle, RagdollPatch patch)
    {
        var a = bodies[moving];
        var b = bodies[obstacle];
        if (a.Fixed || !b.Fixed || a.Shape != RigidShape.Sphere || a.Island is not JointRagdoll island ||
            RigidAgentRoute.Select(a,b,continuousQualities) is not { Slot: AgentSlot.Delegate, Quality: CollisionClass.Discrete })
            throw new NotSupportedException("Expected a dynamic sphere and an ordinary fixed primitive.");
        if (!island.Owns(patch) || patch.Partner.HasValue ||
            patch.Manager == null || patch.Manager.Points.Count != 0 || Find(moving,obstacle) != null ||
            supports.Values.Any(list => list.Values.Any(p => p.Manager == patch.Manager)))
            throw new ArgumentException("Expected a dedicated, empty island patch before agent creation.");
        if (!supports.TryGetValue(moving,out var map))
            supports.Add(moving,map = new(ReferenceEqualityComparer.Instance));
        map.Add(obstacle,patch);
    }

    /// <summary>C066E0. Process the dense track after all islands have
    /// moved their bounds. The next positive solve consumes the results.</summary>
    public void Process(JointRagdoll island, float tolerance, bool fast = false, GskDiscrete? discrete = null)
    {
        if (!(tolerance >= 0 && float.IsFinite(tolerance))) throw new ArgumentOutOfRangeException(nameof(tolerance));
        Span<ProxyClosestPoint?> hits = stackalloc ProxyClosestPoint?[3];
        Span<(ushort Id,ProxyClosestPoint Hit)> ordered = stackalloc (ushort,ProxyClosestPoint)[4];
        foreach (var e in tracks[island])
        {
            var patch = e.Support ?? throw new NotSupportedException("Unbound narrowphase entry.");
            var a = bodies[e.First];
            var b = bodies[e.Second];
            int count = 0;
            if (e.Route.Slot == AgentSlot.Gsk)
            {
                if (discrete is not { } config || a.MotionRadius is not { } radius)
                    throw new ArgumentException("Timed support needs the collision interval, quality values and motion radius.");
                var moving = GskBody.FromMotion(island.Motions[patch.Body],radius,0);
                var result = PredictCapsuleBox(e,moving,default,config.Interval,tolerance,new(CollisionClass.Discrete,0,config.KeepDistance));
                var contacts = UpdateCapsuleBox(e,result.Path,tolerance,config.CreateDistance,config.CreateDistance4,
                    point => AddPoint(island,e,point,fast),id => RemoveContact(e,id));
                foreach (var contact in contacts) ordered[count++] = (contact.Id,contact.Point);
                Publish(ordered[..count],patch,a,b);
                continue;
            }
            if (e.Route.Child == ChildAgent.CapsuleCapsule)
            {
                var first = new ProxyCapsule(a.Geometry.Vertex0,a.Geometry.End,a.Geometry.Radius);
                var second = new ProxyCapsule(b.Geometry.Vertex0,b.Geometry.End,b.Geometry.Radius);
                first.Contacts(a.Frame(),second,b.Frame(),tolerance,hits);
            }
            else hits[0] = b.Geometry.AgainstSphere(a.Frame().Translation,a.Geometry.Radius,b.Frame(),tolerance);
            // C84CD0 visits all three features in order. A removal may
            // free an ID for a later feature in the same visit.
            for (int k = 0; k < e.Features.Length; k++)
            {
                int id = e.Features[k];
                if (hits[k] is not { } p)
                {
                    if (id != ushort.MaxValue) RemovePoint(e,k);
                    continue;
                }
                if (id == ushort.MaxValue) e.Features[k] = AddPoint(island,e,p,fast);
                if (e.Features[k] != ushort.MaxValue) ordered[count++] = (e.Features[k],p);
            }
            Publish(ordered[..count],patch,a,b);
        }
    }

    private ushort AddPoint(JointRagdoll island, RigidAgent<T> e, ProxyClosestPoint p, bool fast)
    {
        var patch = e.Support!;
        return AddPoint(e,p,island.ContactBody(patch.Body),
            patch.Partner is { } partner ? island.ContactBody(partner) : default,fast);
    }

    private ushort AddPoint(RigidAgent<T> e, ProxyClosestPoint p, ContactBody a, ContactBody b, bool fast)
    {
        var manager = e.Support!.Manager!;
        if (manager.Points.Count == 0) Attach(e);
        var id = manager.Add(new(p.Position,p.Normal,p.Distance),a,b,false,fast);
        if (manager.Points.Count == 0) Detach(e);
        return (ushort)id;
    }

    // B7D840 counts nonempty outputs only. Feature order, output order
    // and manager slots need not coincide.
    private static void Publish(ReadOnlySpan<(ushort Id,ProxyClosestPoint Hit)> ordered, RagdollPatch patch,
        RigidCollidable a, RigidCollidable b)
    {
        var manager = patch.Manager!;
        if (manager.Points.Count != ordered.Length) throw new InvalidDataException("Missing contact output.");
        if (ordered.IsEmpty) return;
        ContactOutput[]? output = null;
        if (manager.ProcessCountdown == 0)
        {
            if (manager.Listeners is { } listeners)
            {
                output = new ContactOutput[ordered.Length];
                for (int j = 0; j < ordered.Length; j++)
                    output[j] = new(manager.Points[manager.Slots[ordered[j].Id]],ordered[j].Hit);
                listeners.Process(output);
            }
            patch.RequestFullManifold = true;
            manager.ProcessCountdown = Math.Min(a.ProcessDelay,b.ProcessDelay);
        }
        else manager.ProcessCountdown--;
        for (int j = 0; j < ordered.Length; j++)
        {
            var point = manager.Points[manager.Slots[ordered[j].Id]];
            var p = output == null ? ordered[j].Hit : output[j].Hit;
            point.Geometry = point.Geometry with { Position = p.Position, Normal = p.Normal, Distance = p.Distance };
        }
    }

    private void RemovePoint(RigidAgent<T> e, int feature)
    {
        RemoveContact(e,e.Features[feature]);
        e.Features[feature] = ushort.MaxValue;
    }

    private void RemoveContact(RigidAgent<T> e, int id)
    {
        var manager = e.Support!.Manager!;
        manager.Remove(id);
        if (manager.Points.Count == 0) Detach(e);
    }

    private void Attach(RigidAgent<T> e)
    {
        var master = constraints[e.First];
        var reverse = constraints[e.Second];
        if (reverse.SlaveCount >= ushort.MaxValue) throw new NotSupportedException("Slave index exceeds the verified range.");
        // B83390 grows the 64-byte master entries before B82C75
        // reserves an eight-byte pointer in the opposite list.
        if (master.Masters == master.MasterCapacity)
        {
            int next = Math.Max(1,2*master.MasterCapacity);
            if (next > 0x3fff) throw new NotSupportedException("Master capacity exceeds the 14-bit field.");
            Growth?.Invoke(e.First,true,master.MasterCapacity,next);
            master.MasterCapacity = next;
        }
        if (e.Support!.ObstacleId.HasValue && e.Island is JointRagdoll island) island.AttachSupport(e.Support);
        else if (e.Island is not JointRagdoll && bodies[e.Second].Fixed)
        {
            // B82A45. Automatic contact constraint IDs are all UINT_MAX.
            // Insert after equal priority and opposite UID ties.
            var list = master.FixedMasters;
            int i = 0;
            while (i < list.Count && (list[i].Support!.Priority < e.Support.Priority ||
                list[i].Support!.Priority == e.Support.Priority &&
                bodies[list[i].Second].EntityId <= bodies[e.Second].EntityId)) i++;
            list.Insert(i,e);
        }
        if (master.Owner != null) e.Support.Manager!.Account = master.Account;
        master.Masters++;
        if (reverse.SlaveCount == reverse.SlaveCapacity)
        {
            int next = Math.Max(1,2*reverse.SlaveCount);
            Growth?.Invoke(e.Second,false,reverse.SlaveCapacity,next);
            reverse.Slaves.Capacity = next-reverse.Children.Length;
        }
        e.ConstraintIndex = reverse.SlaveCount;
        reverse.Slaves.Add(e);
    }

    private void Detach(RigidAgent<T> e)
    {
        var patch = e.Support!;
        // B82D55 swaps the slave tail; B82DEF shifts the master list.
        var storage = constraints[e.Second];
        var reverse = storage.Slaves;
        int slot = e.ConstraintIndex-storage.Children.Length;
        reverse[slot] = reverse[^1];
        reverse[slot].ConstraintIndex = e.ConstraintIndex;
        reverse.RemoveAt(reverse.Count-1);
        e.ConstraintIndex = -1;
        constraints[e.First].Masters--;
        if (e.Island is not JointRagdoll && bodies[e.Second].Fixed &&
            !constraints[e.First].FixedMasters.Remove(e))
            throw new InvalidDataException("Missing fixed master.");
        patch.Manager!.Account = null;
        if (patch.ObstacleId.HasValue && e.Island is JointRagdoll island) island.DetachSupport(patch);
        patch.RequestFullManifold = false;
    }

    // C07010 scans the shorter list; equal counts select the first body.
    private RigidAgent<T>? Find(T a, T b)
    {
        if (links[a].Count > links[b].Count) (a,b) = (b,a);
        foreach (var agent in links[a])
            if (ReferenceEquals(agent.Opposite(a),b)) return agent;
        return null;
    }

    internal void SetCapsuleRoute(T handle, (uint Filter,BodyQuality Quality) route)
    {
        var body = bodies[handle];
        if (body.Fixed || body.Shape != RigidShape.Capsule || route.Quality is < BodyQuality.Keyframed or > BodyQuality.KeyframedReporting ||
            route.Quality > BodyQuality.Debris && body.Island is JointRagdoll)
            throw new NotSupportedException("Expected a moving capsule with supported collision quality.");
        bodies[handle] = body with { Filter = route.Filter, Quality = route.Quality };
    }

    // B56FD0. The optional query uses already published integer
    // bounds, even if the previous addition batch ran out of memory.
    internal void RefreshFixed(T body, AxisSweep<T> sweep,
        Action<T,IReadOnlyList<RigidAgent<T>>,IReadOnlyList<SweepPair<T>>>? visit,
        Action<bool,SweepPair<T>>? listener, Action<bool,RigidAgent<T>>? lifetime,
        bool query = true, Action<RigidAgent<T>>? retained = null)
    {
        var first = bodies[body];
        var current = links[body];
        List<SweepPair<T>> candidates = query ? sweep.Query(body).Select(b => new SweepPair<T>(body,b)).ToList() : [];
        var attached = new List<SweepPair<T>>(current.Count);
        bool Supports(RigidCollidable other) => other.Fixed && other.Quality == BodyQuality.Fixed &&
            (first.Island is JointRagdoll ? other.Shape == RigidShape.Capsule && first.Quality <= BodyQuality.Debris :
             first.Material == null ? other.Shape is RigidShape.Box or RigidShape.Capsule :
             other.Shape == RigidShape.Box && other.Material != null);
        foreach (var e in current)
        {
            var other = bodies[e.Opposite(body)];
            if (!ReferenceEquals(body,e.First) || !Supports(other) ||
                e.Route is not ({ Slot: AgentSlot.Delegate, Child: ChildAgent.CapsuleCapsule } or { Slot: AgentSlot.Gsk }))
                throw new NotSupportedException("Expected capsule links with fixed partners.");
            if (query) attached.Add(new(e.First,e.Second));
        }
        // B572E4 cancels in this order; the residual attached list is
        // discarded. C05C10 preserves the primitive child and manifold.
        if (query) AxisSweep<T>.CancelPairs(attached,candidates);
        foreach (var pair in candidates)
        {
            var other = bodies[pair.Other];
            if (!filter.Allows(first.Filter,other.Filter)) continue;
            if (RigidAgentRoute.PairQuality(first.Quality,other.Quality) == CollisionClass.Disabled) continue;
            if (!Supports(other))
                throw new NotSupportedException("Expected only supported fixed partners after filtering.");
        }
        // B5744A destroys an invalid child directly, without a broadphase
        // removal notice. Retry its slot because C05960 moved the tail.
        for (int i = 0; i < current.Count;)
        {
            var entry = current[i];
            var other = bodies[entry.Opposite(body)];
            var quality = filter.Allows(first.Filter,other.Filter) ?
                RigidAgentRoute.PairQuality(first.Quality,other.Quality) : CollisionClass.Disabled;
            if (quality == entry.Route.Quality)
            {
                retained?.Invoke(entry);
                i++;
                continue;
            }
            // B57410 saves the original agent order after the unmatched
            // broadphase candidates, including when mode 1 skipped the query.
            if (quality != CollisionClass.Disabled) candidates.Add(new(entry.First,entry.Second));
            // B5744A uses B7EFF0. Ordinary broadphase removal at
            // B7B51C jumps straight to B7EF10 and skips this call.
            Continuous?.DiscardManager(entry.ManagerIdentity);
            Dispatch([new(entry.First,entry.Second)],[],lifetime:lifetime);
            constraints[body].Owner?.MarkSplit();
        }
        visit?.Invoke(body,current,candidates);
        Dispatch([],candidates,listener,lifetime:lifetime);
    }

    /// <summary>C042B0 then C04200. Supply one island's cancelled
    /// batches. All removals reach the listener, even for absent links.
    /// Only additions pass through the ordered Skyrim filter.</summary>
    public void Dispatch(IEnumerable<SweepPair<T>> removed, IEnumerable<SweepPair<T>> added,
        Action<bool,SweepPair<T>>? listener = null, Action<SweepPair<T>>? merge = null,
        Action<bool,RigidAgent<T>>? lifetime = null)
    {
        foreach (var pair in removed)
        {
            listener?.Invoke(false,pair);
            if (Find(pair.Moving,pair.Other) is not { } entry) continue;
            // B7EF4D marks dynamic islands even if the departing
            // agent never produced a contact constraint.
            if (!bodies[entry.First].Fixed && !bodies[entry.Second].Fixed)
            {
                var left = constraints[entry.First].Owner;
                var right = constraints[entry.Second].Owner;
                left?.MarkSplit();
                if (left != right) right?.MarkSplit();
            }
            lifetime?.Invoke(false,entry);
            if (entry.Support != null && entry.GskContact != null)
                entry.ClearGskContacts(id => RemoveContact(entry,id));
            for (int k = 0; k < entry.Features.Length; k++)
                if (entry.Features[k] != ushort.MaxValue) RemovePoint(entry,k);
            Unlink(entry.First,entry.FirstIndex);
            Unlink(entry.Second,entry.SecondIndex);
            var track = tracks[entry.Island];
            track[entry.TrackIndex] = track[^1];
            track[entry.TrackIndex].TrackIndex = entry.TrackIndex;
            track.RemoveAt(track.Count-1);
        }
        foreach (var pair in added)
        {
            var (a,b) = pair;
            var first = bodies[a];
            var second = bodies[b];
            if (!filter.Allows(first.Filter,second.Filter)) continue;
            listener?.Invoke(true,pair);
            if (RigidAgentRoute.Select(first,second,continuousQualities) is not { } route) continue;
            if (ReferenceEquals(a,b) || Find(a,b) != null)
                throw new InvalidDataException("Expected a new pair of distinct bodies.");
            if (first.Fixed) throw new NotSupportedException("Expected the moving body first.");
            if (!second.Fixed && !ReferenceEquals(first.Island,second.Island)) merge?.Invoke(pair);
            // B7EDA1 selects the island before C055D0. B7EE69 swaps
            // the collidables before constructing the contact manager.
            var owner = first.Island;
            if (route.Flip)
            {
                (a,b) = (b,a);
                (first,second) = (second,first);
            }
            var support = supports.GetValueOrDefault(a)?.GetValueOrDefault(b);
            ContactManifold? pending = null;
            if (support != null) support.Manager!.Restart();
            else if (route is { Slot: AgentSlot.Gsk, Quality: >= CollisionClass.Discrete and <= CollisionClass.Character } &&
                first is { Shape: RigidShape.Capsule, Body: null, Material: { } capsule } &&
                second is { Fixed: true, Shape: RigidShape.Box, Material: { } box })
            {
                if (capsule.KeyCount != 0 || box.KeyCount != 0 || owner is JointRagdoll ||
                    constraints[a].Owner is not { Bodies.Count: 1 })
                    throw new NotSupportedException("Expected a single registered capsule and an unkeyed fixed box.");
                var manager = new ContactManifold(capsule,box) { Listeners = Listeners?.Invoke(a,b) ?? new() };
                int priority = route.Quality switch
                {
                    CollisionClass.Discrete => 1,
                    CollisionClass.SimpleToi or CollisionClass.FullToi => SimplePriority,
                    CollisionClass.Higher => HigherPriority,
                    _ => CriticalPriority
                };
                support = new(0,priority,manager) { ObstacleId = second.EntityId, AgentQuality = route.Quality };
            }
            else if (!first.Fixed && !second.Fixed && !ReferenceEquals(first.Island,second.Island) &&
                first.Island is JointRagdoll && second.Island is JointRagdoll &&
                first.Material is { } left && second.Material is { } right)
            {
                if (route is not { Slot: AgentSlot.Delegate, Quality: CollisionClass.Discrete,
                    Child: ChildAgent.SphereSphere or ChildAgent.SphereCapsule or ChildAgent.CapsuleCapsule } ||
                    left.KeyCount != 0 || right.KeyCount != 0)
                    throw new NotSupportedException("Expected ordinary unkeyed spheres or capsules across islands.");
                pending = new(left,right) { Listeners = Listeners?.Invoke(a,b) };
            }
            else if ((first.Fixed || second.Fixed || ReferenceEquals(first.Island,second.Island)) &&
                first.Material is { } ma && second.Material is { } mb)
            {
                bool timed = route.Slot == AgentSlot.Gsk && first.Shape == RigidShape.Capsule &&
                    second is { Fixed: true, Shape: RigidShape.Box };
                if (first.Fixed || first.Island is not JointRagdoll island || first.Body is not { } body ||
                    (uint)body >= island.Motions.Length || route.Quality != CollisionClass.Discrete ||
                    !(timed || route.Slot == AgentSlot.Delegate && (first.Shape == RigidShape.Sphere || route.Child == ChildAgent.CapsuleCapsule)) ||
                    ma.KeyCount != 0 || mb.KeyCount != 0)
                    throw new NotSupportedException("Expected discrete unkeyed sphere, capsule-pair or fixed box support.");
                int? partner = null;
                if (!second.Fixed)
                {
                    if (route.Child is not (ChildAgent.SphereSphere or ChildAgent.SphereCapsule or ChildAgent.CapsuleCapsule) ||
                        second.Body is not { } index ||
                        (uint)index >= island.Motions.Length || index == body)
                        throw new NotSupportedException("Expected two distinct sphere or capsule bodies in one island.");
                    partner = index;
                }
                var manager = new ContactManifold(ma,mb) { Listeners = Listeners?.Invoke(a,b) };
                support = new(body,1,manager) { ObstacleId = second.EntityId, Partner = partner };
            }
            var track = tracks[owner];
            RigidAgent<T> entry = new(a,b,owner,route)
            {
                FirstIndex = links[a].Count, SecondIndex = links[b].Count, TrackIndex = track.Count,
                Support = support,
                PendingManager = pending,
                InitialSupport = route.Slot == AgentSlot.Gsk ? RigidSupport.Seed(bodies[a],bodies[b]) : null
            };
            links[a].Add(entry);
            links[b].Add(entry);
            track.Add(entry);
            lifetime?.Invoke(true,entry);
        }
    }

    // C05960 repairs the moved entry on whichever side owns this list.
    private void Unlink(T body, int index)
    {
        var list = links[body];
        var moved = list[^1];
        list[index] = moved;
        list.RemoveAt(list.Count-1);
        if (index == list.Count) return;
        if (ReferenceEquals(moved.First,body)) moved.FirstIndex = index;
        else moved.SecondIndex = index;
    }
}
