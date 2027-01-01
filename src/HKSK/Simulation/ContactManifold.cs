using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public readonly record struct ContactMaterial(ushort Rolling, float Friction, float Restitution, byte KeyCount)
{
    // B7E370 uses the same quantization for discrete and TOI contacts.
    internal (byte Friction, byte Restitution) Combine(ContactMaterial other)
    {
        if (!(Friction >= 0 && other.Friction >= 0 && Restitution is >= 0 and <= 1 &&
            other.Restitution is >= 0 and <= 1))
            throw new ArgumentException("Expected ordinary contact materials.");
        return (HavokByte.Encode(MathF.Sqrt(Friction*other.Friction)),(byte)(128*MathF.Sqrt(Restitution*other.Restitution)));
    }
}

/// <summary>Use the end-of-sweep center and current world velocities at
/// discovery, before accumulator creation. Keys are leaf to root.</summary>
public readonly record struct ContactBody(Vector3 Center, Vector3 Linear, Vector3 Angular,
    float InverseMass, ReadOnlyMemory<uint> Keys)
{
    internal Vector3 Velocity(Vector3 p) => Linear + Cross(Angular, p-Center);
}

public enum ContactChange { Attach, Add, Request, Remove, Detach }
public readonly record struct ContactOperation(ContactChange Change, int Id = -1, float Speed = 0);

/// <summary>One shared discovery event. On Add, listeners may edit
/// the point material, rejection and delay. Remove runs before compaction.</summary>
public sealed class ContactEdit(ContactManifold manager, ManifoldPoint point, float? speed)
{
    public ContactManifold Manager { get; } = manager;
    public ManifoldPoint Point { get; } = point;
    public float? Speed { get; } = speed;
    public bool Removing => Speed == null;
    public bool Reject { get; set; }
    public ushort Delay { get; set; } = manager.ProcessCountdown;
    /// <summary>2 = world, 0/1 = body in manager order.</summary>
    public int Source { get; internal set; }
}

/// <summary>One output record in feature order. Properties refer to the
/// persistent slot; Hit is copied into that slot only after all callbacks.</summary>
public sealed class ContactOutput(ManifoldPoint properties, ProxyClosestPoint hit)
{
    public ManifoldPoint Properties { get; } = properties;
    public ProxyClosestPoint Hit { get; set; } = hit;
}

/// <summary>One pre-solver callback shared by the world and both bodies.
/// Only fresh points expose writable separating velocity storage.</summary>
public sealed class ContactResponse(ManifoldPoint point, int slot, bool full, int count, float? speed)
{
    public bool IsToi { get; init; }
    public ManifoldPoint Point { get; } = point;
    public int Slot { get; } = slot;
    public bool Full { get; } = full;
    public bool First => Slot == 0;
    public bool Last => Slot == count-1;
    public int Source { get; internal set; }
    public float? Speed { get; private set; } = speed;

    public void SetSpeed(float value)
    {
        if (Speed == null) throw new InvalidOperationException("Retained point has no separating speed.");
        Speed = value;
    }
}

/// <summary>Discovery, processing and pre-solver virtuals of one listener. A
/// process-only listener still inhibits fast initialization on a body.</summary>
public sealed record ContactListener(Action<ContactEdit>? Edit = null,
    Action<IReadOnlyList<ContactOutput>>? Process = null,
    Action<ContactResponse>? Respond = null,
    Action<ToiResponse>? Confirm = null,
    Action<ToiEvent,int>? RemoveToi = null,
    Action<ToiDiscovery>? AddToi = null);

/// <summary>Share the corresponding lists among managers in the same
/// world or on the same body. Do not edit membership during dispatch.</summary>
public sealed class ContactListeners
{
    public List<ContactListener?> World { get; init; } = [];
    public List<ContactListener?> First { get; init; } = [];
    public List<ContactListener?> Second { get; init; } = [];

    private static void Notify<T>(List<ContactListener?> list, T value, Action<ContactListener,T> deliver)
    {
        for (int i = list.Count-1; i >= 0; i--)
            if (list[i] is { } listener) deliver(listener,value);
        list.RemoveAll(listener => listener == null);
    }

    internal void Dispatch(ContactEdit edit, bool flipped)
    {
        static void Send(ContactListener listener, ContactEdit e) => listener.Edit?.Invoke(e);
        edit.Source = 2;
        Notify(World,edit,Send);
        edit.Source = flipped ? 1 : 0;
        Notify(flipped ? Second : First,edit,Send);
        edit.Source = flipped ? 0 : 1;
        Notify(flipped ? First : Second,edit,Send);
    }

    internal void Process(ContactOutput[] output)
    {
        static void Send(ContactListener listener, ContactOutput[] points) => listener.Process?.Invoke(points);
        Notify(World,output,Send);
        Notify(First,output,Send);
        Notify(Second,output,Send);
    }

    internal void Respond(ContactResponse response)
    {
        static void Send(ContactListener listener, ContactResponse e) => listener.Respond?.Invoke(e);
        response.Source = 2;
        Notify(World,response,Send);
        response.Source = 0;
        Notify(First,response,Send);
        response.Source = 1;
        Notify(Second,response,Send);
    }

    internal void Discover(ToiDiscovery discovery)
    {
        static void Send(ContactListener listener, ToiDiscovery e) => listener.AddToi?.Invoke(e);
        discovery.Source = 2;
        Notify(World,discovery,Send);
        discovery.Source = 0;
        Notify(First,discovery,Send);
        discovery.Source = 1;
        Notify(Second,discovery,Send);
    }

    internal void Confirm(ToiResponse response)
    {
        static void Send(ContactListener listener, ToiResponse e) => listener.Confirm?.Invoke(e);
        response.Source = 2;
        Notify(World,response,Send);
        response.Source = 0;
        Notify(First,response,Send);
        response.Source = 1;
        Notify(Second,response,Send);
    }

    internal void RemoveToi(ToiEvent contact)
    {
        static void Send(ContactListener listener, (ToiEvent Contact,int Source) e) =>
            listener.RemoveToi?.Invoke(e.Contact,e.Source);
        Notify(World,(contact,2),Send);
        Notify(First,(contact,0),Send);
        Notify(Second,(contact,1),Send);
    }
}

/// <summary>Persistent point identity. Slots move, IDs are recycled
/// only after removal. Pairing belongs to the second point.</summary>
public sealed class ManifoldPoint
{
    public required int Id { get; init; }
    public required uint[] Keys { get; init; }
    public ContactNormal Geometry { get; set; }
    public ContactHistory History { get; set; }
    public byte Restitution { get; set; }
    public bool Paired { get; internal set; }
    public bool Fresh { get; internal set; } = true;
}

/// <summary>B7D190, B7D3B0 and B7D730 for one pair of collidables.
/// Supply discovered points, material data, the owner and world observer
/// decisions. The ID table starts inline and grows independently of the atom.</summary>
public sealed class ContactManifold
{
    private readonly List<ManifoldPoint> points = [];
    private readonly List<byte> slots = [];
    private readonly int firstKeys, secondKeys;
    private readonly byte restitution;
    private readonly float friction;
    public IReadOnlyList<ManifoldPoint> Points => points;
    public IReadOnlyList<byte> Slots => slots;
    public FrictionHistory Friction { get; internal set; }
    public bool CallbackPending { get; internal set; }
    public int Capacity { get; private set; } = 1;
    /// <summary>AA3780 with an exact-size hkArray allocator. Removal
    /// leaves the ID table at its high-water size.</summary>
    public int IdCapacity { get; private set; } = 8;
    public int Reserved { get; private set; }
    private int Stride => 64+4*(firstKeys+secondKeys);
    public int Limit => 16384/Stride;
    public int AtomBytes => (63+Capacity*Stride) & ~15;
    /// <summary>B8CC40 bucket for the TLS heap, including the header.</summary>
    public int AllocationBytes => AtomBytes switch
    {
        <= 128 => 128, <= 160 => 160, <= 192 => 192, <= 256 => 256,
        <= 320 => 320, <= 512 => 512, <= 640 => 640, <= 1024 => 1024,
        <= 2048 => 2048, <= 4096 => 4096, <= 8192 => 8192, var bytes => bytes
    };
    public int PeakSchemaBytes { get; private set; }
    public int SchemaBytes { get; private set; }
    public int ResultCount => points.Count + (points.Count > 1 ? 1 : 0);
    public Action<ContactOperation>? Observe { get; init; }
    internal Action<IslandUsage>? Account { get; set; }
    public ContactListeners? Listeners { get; init; }
    public ushort ProcessCountdown { get; internal set; }

    public ContactManifold(ContactMaterial a, ContactMaterial b)
    {
        firstKeys = a.KeyCount;
        secondKeys = b.KeyCount;
        if (firstKeys > 3 || secondKeys > 3)
            throw new ArgumentException("Expected at most three key slots per body.");
        Friction = new(0,3,0,0,0,0,0) { Rolling = new(Math.Max(a.Rolling,b.Rolling),0,0,0) };
        var coefficients = a.Combine(b);
        friction = HavokByte.Decode(coefficients.Friction);
        restitution = coefficients.Restitution;
    }

    // B7DE60 constructs a fresh manager on broadphase re-entry. Losing
    // only the last point within an existing agent does not reset it.
    internal void Restart()
    {
        if (points.Count != 0 || firstKeys != 0 || secondKeys != 0)
            throw new InvalidOperationException("Expected an empty, unkeyed contact manager.");
        slots.Clear();
        Capacity = 1;
        IdCapacity = 8;
        Reserved = 0;
        ProcessCountdown = 0;
        PeakSchemaBytes = SchemaBytes = 0;
        CallbackPending = false;
        Friction = new(0,3,0,0,0,0,0) { Rolling = new(Friction.Rolling.Coefficient,0,0,0) };
    }

    private static void CopyKeys(ReadOnlySpan<uint> source, Span<uint> destination)
    {
        if (source.Length > 1 && source[0] == uint.MaxValue) source = source[1..];
        source[..Math.Min(source.Length, destination.Length)].CopyTo(destination);
    }

    // B8CDF8: the second point reserves an extra 48 bytes for spin.
    private static int SchemaDelta(int n) => (n%2 == 0 ? 64 : 48) + (n == 2 ? 48 : 0);

    // The master entry carries the complete atom size, not the last
    // point delta or the island's historical maximum.
    public (int Schema,int Results,int Scratch) MasterSize()
    {
        if (points.Count == 0) throw new InvalidOperationException("Detached contact.");
        int rolling = (Friction.Rolling.Coefficient & 0x7fff) != 0 ? 1 : 0;
        int slots = points.Count+(points.Count > 1 ? 1 : 0);
        return (144+96*rolling+SchemaBytes,2+2*rolling+slots,3+3*rolling+slots);
    }

    // B70080 accounts for the empty atom at attachment. B8CE24 then
    // compares the point estimate and the full entry size separately.
    // The high-water mark never decreases on removal or rollback.
    private void AccountPoint(int n, int sign)
    {
        if (Account == null) return;
        int rolling = (Friction.Rolling.Coefficient & 0x7fff) != 0 ? 1 : 0;
        int header = 144+96*rolling;
        int peak = sign < 0 ? 0 : Math.Max(header+SchemaBytes,192+112*(n/2)+48*(n%2));
        int slots = n == 2 ? 2 : 1;
        int first = n == 1 ? 1 : 0;
        Account(new(peak,sign*(SchemaDelta(n)+first*header),sign*(slots+first*(2+2*rolling)),
            sign*(slots+first*(3+3*rolling)),sign*first));
    }

    /// <summary>B7D6F0. A positive delta reserves slots; release with
    /// a negative delta. Add checks the count but does not consume it.</summary>
    public bool TryReserve(int delta)
    {
        if (delta < -Reserved) throw new ArgumentOutOfRangeException(nameof(delta));
        if (delta > Limit-2-points.Count-Reserved) return false;
        Reserved += delta;
        return true;
    }

    /// <summary>Supply bodies in manager order. Flipped means the
    /// collision agent passed B first. Fast initialization requires
    /// collision input +89, no body listeners and zero restitution.</summary>
    public int Add(ContactNormal point, ContactBody a, ContactBody b, bool flipped, bool fast,
        bool reject = false)
    {
        int n = points.Count;
        if (n+Reserved > Limit-2) return ushort.MaxValue;
        if (point.Disabled || point.ImpulseLimit != null)
            throw new NotSupportedException("Expected an enabled uncapped point.");
        if (n == 0) Observe?.Invoke(new(ContactChange.Attach));
        if (n == Capacity) Capacity = Math.Min(Limit, 2*Math.Max(2,n));
        int id = slots.LastIndexOf(255);
        if (id < 0)
        {
            id = slots.Count;
            if (id == IdCapacity) IdCapacity *= 2;
            slots.Add((byte)n);
        }
        else slots[id] = (byte)n;
        uint[] keys = new uint[firstKeys+secondKeys];
        CopyKeys(a.Keys.Span, keys.AsSpan(0,firstKeys));
        CopyKeys(b.Keys.Span, keys.AsSpan(firstKeys));
        var entry = new ManifoldPoint
        {
            Id = id, Keys = keys, Geometry = point with { Coefficient = friction },
            Restitution = restitution, Paired = n > 0 && !points[^1].Paired && points[^1].Geometry.ImpulseLimit == null
        };
        points.Add(entry);
        Friction = Friction with { Flags = (ushort)(Friction.Flags | 4) };
        n++;
        SchemaBytes += SchemaDelta(n);
        PeakSchemaBytes = Math.Max(PeakSchemaBytes, 192+112*(n/2)+48*(n%2));
        AccountPoint(n,1);
        var relative = a.Velocity(point.Position)-b.Velocity(point.Position);
        float speed = Dot(flipped ? -relative : relative, point.Normal);
        Observe?.Invoke(new(ContactChange.Add, id, speed));
        ushort delay = ProcessCountdown;
        if (Listeners is { } listeners)
        {
            var edit = new ContactEdit(this,entry,speed) { Reject = reject };
            listeners.Dispatch(edit,flipped);
            reject = edit.Reject;
            delay = edit.Delay;
            fast &= listeners.First.Count == 0 && listeners.Second.Count == 0;
        }
        if (reject)
        {
            Remove(id);
            return ushort.MaxValue;
        }
        ProcessCountdown = delay;
        if (fast && entry.Restitution == 0)
        {
            float impulse = 1f / (a.InverseMass+b.InverseMass+1e-10f) * -.2f * speed;
            entry.History = new(new(impulse,0), point.Distance);
        }
        else
        {
            CallbackPending = true;
            Observe?.Invoke(new(ContactChange.Request));
        }
        return id;
    }

    public void Remove(int id)
    {
        if ((uint)id >= slots.Count || slots[id] == 255) throw new ArgumentOutOfRangeException(nameof(id));
        Observe?.Invoke(new(ContactChange.Remove,id));
        int slot = slots[id];
        // B7D730 uses the manager's bodies even on a flipped Add rollback.
        Listeners?.Dispatch(new(this,points[slot],null),false);
        slots[id] = 255;
        AccountPoint(points.Count,-1);
        SchemaBytes -= SchemaDelta(points.Count);
        if (2*points.Count <= Capacity) Capacity /= 2;
        points.RemoveAt(slot);
        if (slot < points.Count) points[slot].Paired = false;
        for (int i = slot; i < points.Count; i++) slots[points[i].Id] = (byte)i;
        Friction = Friction with { Flags = (ushort)(Friction.Flags | 5) };
        if (points.Count == 0)
        {
            CallbackPending = false;
            Observe?.Invoke(new(ContactChange.Detach));
        }
    }
}
