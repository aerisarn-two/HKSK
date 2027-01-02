using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceParticleModifier
{
    AgeDeath, Lod, Emitter, Spawn, Position, BoundUpdate, SimpleColor, Scale, Rotation, SubTexture, Gravity, Drag, Bomb,
    InheritVelocity, Recycle, Wind, ColliderManager
}

/// <summary>A resolved slot-37 field. Repeated occurrences may use different
/// origins and settings, and each reads the preceding modifier's writes.</summary>
public interface ISequenceParticleField
{
    SequenceParticleModifier Kind { get; }
    void Apply(Span<SequenceParticle> active, float time, Func<int>? draw);
}
public interface ISequenceParticleForce : ISequenceParticleField { }
public readonly record struct SequenceParticleLod(float Begin, float End, float Emission, float Radius);
public readonly record struct SequenceParticleView(float Distance, bool IgnoreDistance);

/// <summary>Ordinary NiPSysData with a persistent particle array, one bound
/// updater and an ordered slot-37 schedule. Death spawning and strip data
/// require different retirement paths.</summary>
public sealed class SequenceParticleSystem
{
    private readonly SequenceParticle[] records;
    private SequenceBound[] history;
    private readonly SequenceParticleBatch batch;
    public ReadOnlySpan<SequenceParticle> Active => records.AsSpan(0, batch.Active);
    public ReadOnlySpan<SequenceParticle> Pending => records.AsSpan(batch.First, batch.Count);
    public ushort First => batch.First;
    public float Time { get; private set; } = float.MinValue;
    public float Scale { get; private set; } = 1;
    public float PreviousScale { get; private set; } = 1;
    public float RadiusScale { get; private set; } = 1;
    public SequenceBound Bound { get; private set; }
    public SequenceBound DataBound { get; private set; }
    public ReadOnlySpan<SequenceBound> History => history;
    public short UpdateSkip { get; private set; }
    public int Cursor { get; private set; }
    public bool BoundPresenceChanged { get; private set; }
    public SequenceParticleLod? Lod { get; init; }
    public SequenceParticleColor? ColorCurve { get; init; }
    public SequenceParticleScale? SizeCurve { get; init; }
    public SequenceParticleRotation? Rotation { get; set; }
    public SequenceParticleAtlas? Atlas { get; init; }
    public SceneRandom? Random { get; init; }
    public SequenceInheritedVelocity? Inheritance { get; init; }

    public SequenceParticleSystem(ushort capacity, SequenceParticleChannels channels, uint imageCount = 0,
        short updateSkip = -1, SequenceBound initialBound = default)
    {
        batch = new(capacity, 0, channels, imageCount);
        records = new SequenceParticle[capacity];
        UpdateSkip = updateSkip;
        Bound = initialBound;
        history = new SequenceBound[Math.Max(1, (int)updateSkip)];
    }

    public SequenceParticleFrame Frame(float? rateScratch = null) => new(Time, Scale, PreviousScale, rateScratch);

    public void Emit(SequenceParticleEmitter emitter, SequenceEmission request, SequenceBirthSettings settings,
        SequenceEmissionVolume volume, SequenceParticleBudget budget, Func<int> random)
    {
        emitter.Emit(request, settings, volume, batch, budget.Factor, RadiusScale, random, p =>
        {
            if (Inheritance != null)
                p = Inheritance.Initialize(p, Random ?? throw new InvalidOperationException("Missing scene random stream."));
            records[p.Index] = Rotation?.Initialize(p, batch.Channels, random) ?? p;
        });
    }

    // F99510 admits pending rows before checking the reset flag. A false
    // modifier result ends traversal even when later modifiers are active.
    public int Update(float time, ReadOnlySpan<SequenceParticleModifier> modifiers, SequenceParticleBudget budget,
        SequenceParticleView? view = null, bool reset = false, Action? resetControllers = null,
        ReadOnlySpan<ISequenceParticleField> forces = default, Func<int>? draw = null, Vector3? inheritPosition = null,
        IReadOnlyList<SequenceParticleCollider[]>? colliders = null, Action<SequenceParticleImpact>? impact = null)
    {
        batch.Commit();
        bool hadRadius = BitConverter.SingleToInt32Bits(Bound.Radius) != 0;
        if (reset || Time > time)
        {
            batch.Clear();
            Time = float.MinValue;
            Bound = default;
            Inheritance?.Reset();
            resetControllers?.Invoke();
        }
        if (Time == float.MinValue) Time = time;
        Bound = default;
        int visited = 0, field = 0, manager = 0;
        foreach (var modifier in modifiers)
        {
            visited++;
            switch (modifier)
            {
                case SequenceParticleModifier.AgeDeath: Age(time); break;
                case SequenceParticleModifier.ColliderManager:
                    if (colliders == null || manager >= colliders.Count)
                        throw new InvalidOperationException("Missing particle collider chain.");
                    Collide(time, colliders[manager++], impact);
                    break;
                case SequenceParticleModifier.Lod:
                    if (view is { } camera) UpdateLod(camera);
                    break;
                case SequenceParticleModifier.Emitter:
                    if (batch.Active == 0) goto Done;
                    break;
                case SequenceParticleModifier.Spawn: break; // FB9810, no death callback attached
                case SequenceParticleModifier.InheritVelocity:
                    (Inheritance ?? throw new InvalidOperationException("Missing velocity initializer."))
                        .Update(time, inheritPosition);
                    break;
                case SequenceParticleModifier.Gravity:
                case SequenceParticleModifier.Drag:
                case SequenceParticleModifier.Bomb:
                case SequenceParticleModifier.Recycle:
                case SequenceParticleModifier.Wind:
                    if (field == forces.Length || forces[field].Kind != modifier)
                        throw new InvalidOperationException($"Missing {modifier} field at slot {field}.");
                    forces[field++].Apply(records.AsSpan(0, batch.Active), time, draw);
                    break;
                case SequenceParticleModifier.SubTexture:
                    if (batch.Active != 0 && batch.Channels.HasFlag(SequenceParticleChannels.Image))
                    {
                        var atlas = Atlas ?? throw new InvalidOperationException("Missing particle atlas.");
                        var random = Random ?? throw new InvalidOperationException("Missing scene random stream.");
                        for (int i = 0; i < batch.Active; i++) records[i] = atlas.Update(records[i], random);
                    }
                    break;
                case SequenceParticleModifier.Rotation:
                    if (batch.Channels.HasFlag(SequenceParticleChannels.Spin))
                        for (int i = 0; i < batch.Active; i++)
                        {
                            var p = records[i];
                            var spin = p.Spin ?? throw new InvalidOperationException("Missing particle spin initializer.");
                            records[i] = p with { Spin = spin.Advance(time - p.Born) };
                        }
                    break;
                case SequenceParticleModifier.SimpleColor:
                    if (batch.Channels.HasFlag(SequenceParticleChannels.Color))
                    {
                        var colors = ColorCurve ?? throw new InvalidOperationException("Missing particle colors.");
                        for (int i = 0; i < batch.Active; i++)
                        {
                            var p = records[i];
                            records[i] = p with { Color = colors.Sample(p.Age / p.LifeSpan) };
                        }
                    }
                    break;
                case SequenceParticleModifier.Scale:
                    if (batch.Channels.HasFlag(SequenceParticleChannels.Size))
                    {
                        var sizes = SizeCurve ?? throw new InvalidOperationException("Missing particle scales.");
                        for (int i = 0; i < batch.Active; i++)
                        {
                            var p = records[i];
                            records[i] = p with { Size = sizes.Sample(p.Age / p.LifeSpan) };
                        }
                    }
                    break;
                case SequenceParticleModifier.Position: Move(time); break;
                case SequenceParticleModifier.BoundUpdate: UpdateBound(); break;
                default: throw new NotSupportedException($"Unsupported particle modifier {modifier}.");
            }
        }
    Done:
        Time = time;
        BoundPresenceChanged = hadRadius != (BitConverter.SingleToInt32Bits(Bound.Radius) != 0);
        budget.Add(batch.Active);
        return visited;
    }

    // 157E280: a missing property leaves all three words alone.
    private void UpdateLod(SequenceParticleView view)
    {
        var lod = Lod ?? throw new InvalidOperationException("Missing particle LOD settings.");
        PreviousScale = Scale;
        Scale = RadiusScale = 1;
        if (view.IgnoreDistance || !(view.Distance > lod.Begin)) return;
        if (view.Distance > lod.End)
        {
            Scale = lod.Emission;
            RadiusScale = lod.Radius;
            return;
        }
        float fraction = (view.Distance - lod.Begin) / (lod.End - lod.Begin);
        Scale = (lod.Emission - 1) * fraction + 1;
        RadiusScale = (lod.Radius - 1) * fraction + 1;
    }

    private static float Delta(float time, SequenceParticle p)
    {
        float dt = time - p.Born;
        return dt > 0 ? dt : 0;
    }

    // FA68E0 without a death-spawn callback. The tail has already been
    // aged when FAB3C0 copies it into an expired particle's slot.
    private void Age(float time)
    {
        for (int i = batch.Active - 1; i >= 0; i--)
        {
            var p = records[i];
            float age = Delta(time, p) + p.Age;
            if (age > p.LifeSpan)
            {
                Remove(i);
            }
            else records[i] = p with { Age = age };
        }
    }

    private void Remove(int index)
    {
        int tail = batch.RemoveLast();
        if (index != tail) records[index] = records[tail] with { Index = index };
    }

    // FA9E10 starts every ray at the system's previous time, not the
    // particle's birth. FC1FAA may tail-swap before FA9F17 stamps the slot;
    // that replacement then skips the rest of the collision pass.
    private void Collide(float time, SequenceParticleCollider[] chain, Action<SequenceParticleImpact>? impact)
    {
        for (int i = 0; i < batch.Active; i++)
        {
            var hit = SequenceParticleCollider.Query(chain, records[i], Time, time);
            if (hit is { } h)
            {
                impact?.Invoke(h);
                if (h.Die) Remove(i);
                else records[i] = records[i] with { Position = h.Position, Velocity = h.Velocity };
            }
            records[i] = records[i] with { Born = hit?.Time ?? Time };
        }
    }

    // FB74C0 refreshes +14 (initially birth time); the age pass does not.
    private void Move(float time)
    {
        batch.Commit();
        for (int i = 0; i < batch.Active; i++)
        {
            var p = records[i];
            records[i] = p with { Position = p.Velocity * Delta(time, p) + p.Position, Born = time };
        }
    }

    // FA80D0 seeds the extents with position zero, samples a rotating
    // residue class and merges cached spheres starting at slot one.
    private void UpdateBound()
    {
        if (batch.Active == 0)
        {
            DataBound = Bound = default;
            Cursor = 0;
            return;
        }
        if (records[0].Radius == null || records[0].Size == null)
            throw new NotSupportedException("Particle bounds require radius and size arrays.");
        if (UpdateSkip == -1)
        {
            UpdateSkip = (short)(1 + batch.Capacity / 50);
            history = new SequenceBound[UpdateSkip];
        }
        int stride = Math.Min(history.Length, 1 + batch.Active / 50);
        Vector3 min = records[0].Position, max = min;
        for (int i = Cursor; i < batch.Active; i += stride)
        {
            var p = records[i];
            var r = new Vector3(p.Size!.Value * p.Radius!.Value);
            // MINSS/MAXSS leave the previous extent on an unordered
            // comparison (including a nonfinite collider response).
            var lo = p.Position - r;
            var hi = p.Position + r;
            min = new(lo.X < min.X ? lo.X : min.X, lo.Y < min.Y ? lo.Y : min.Y, lo.Z < min.Z ? lo.Z : min.Z);
            max = new(hi.X > max.X ? hi.X : max.X, hi.Y > max.Y ? hi.Y : max.Y, hi.Z > max.Z ? hi.Z : max.Z);
        }
        var d = max - min;
        history[Cursor] = new((max + min) * .5f, MathF.Sqrt(d.Y*d.Y + d.X*d.X + d.Z*d.Z) * .5f);
        Array.Clear(history, stride, history.Length - stride);
        var bound = history[Cursor];
        for (int i = 1; i < stride; i++)
            if (history[i].Radius != 0 && !float.IsNaN(history[i].Radius)) bound = bound.Merge(history[i]);
        if (bound.Radius == 0 || float.IsNaN(bound.Radius))
            bound = bound with { Radius = records[0].Size!.Value * records[0].Radius!.Value };
        DataBound = Bound = bound;
        if (++Cursor >= stride) Cursor = 0;
    }
}
