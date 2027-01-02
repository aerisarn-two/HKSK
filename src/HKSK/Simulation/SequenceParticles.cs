using System.Numerics;

namespace HKSK.Simulation;

/// <summary>F05630 counts active particles, F055E0 consumes the world total once.</summary>
public sealed class SequenceParticleBudget
{
    public uint Total { get; private set; }
    public float Factor { get; private set; } = 1;
    public void Add(uint active) => Total = unchecked(Total + active);
    public float Reset(uint limit)
    {
        float factor = Total > limit ? (float)limit / Total : 1;
        Total = 0;
        return Factor = factor * factor;
    }
}

[Flags]
public enum SequenceParticleChannels { None = 0, Color = 1, Radius = 2, Size = 4, Image = 8, Spin = 16, Axis = 32 }
public enum SequenceVolume { Box, Cylinder, Sphere }
public readonly record struct SequenceParticle(int Index, Vector3 Position, Vector3 Velocity, float Age,
    float LifeSpan, float Born, Vector4? Color, float? Radius, float? Size, byte? Image,
    SequenceParticleSpin? Spin = null, Vector3? Axis = null, SequenceAtlasCursor? Atlas = null, ushort Generation = 0);

public readonly record struct SequenceSpawnVisit(int Particle, float Time, float EventTime, int Draws);

/// <summary>NiPSysSpawnModifier slot 42 on SE 1.7.104. FB987C tail-calls
/// rand; even on success the callback does not allocate another row.</summary>
public readonly record struct SequenceParticleSpawn(ushort Generations, float Probability)
{
    public SequenceSpawnVisit Visit(SequenceParticle particle, float time, float eventTime, float factor, Func<int>? draw)
    {
        int count = 0;
        if (particle.Generation < Generations)
        {
            ArgumentNullException.ThrowIfNull(draw);
            count++;
            float value = SequenceParticleEmitter.CheckedDraw(draw) * SequenceParticleEmitter.Unit;
            if (!(value > factor * Probability))
            {
                SequenceParticleEmitter.CheckedDraw(draw);
                count++;
            }
        }
        return new(particle.Index, time, eventTime, count);
    }
}

/// <summary>FA3E20 reserves a contiguous new-particle range after the active
/// records. Systems may have multiple emitters sharing this storage.</summary>
public sealed class SequenceParticleBatch(ushort capacity, ushort active, SequenceParticleChannels channels,
    uint imageCount = 0)
{
    public ushort Capacity { get; } = capacity;
    public ushort Active { get; private set; } = active <= capacity ? active : throw new ArgumentOutOfRangeException(nameof(active));
    public SequenceParticleChannels Channels { get; } = channels;
    public uint ImageCount { get; } = channels.HasFlag(SequenceParticleChannels.Image) && imageCount == 0
        ? throw new ArgumentOutOfRangeException(nameof(imageCount)) : imageCount;
    public ushort First { get; private set; }
    public ushort Count { get; private set; }

    internal int Reserve()
    {
        if (Count == 0) First = Active;
        if (First + Count >= Capacity) return -1;
        return First + Count++;
    }

    // FAB490 temporarily includes the gap, then dispatches slot 39 on
    // successive holes. Pending rows therefore fill them in reverse order.
    internal void Commit(Action<int> remove)
    {
        if (Active < First)
        {
            int hole = Active;
            Active = checked((ushort)(First + Count));
            while (hole < First && Active > First) remove(hole++);
            if (hole < First) Active = (ushort)hole;
        }
        else Active += Count;
        First = Active;
        Count = 0;
    }

    internal int RemoveLast() => --Active;
    internal void Clear() => Active = Count = First = 0;
}

public readonly record struct SequenceBirthSettings(float Speed, float SpeedVariation, float Declination,
    float DeclinationVariation, float PlanarAngle, float PlanarVariation, Vector4 Color, float Radius,
    float RadiusVariation, float LifeSpan, float LifeVariation, float RadiusScale = 1);

/// <summary>NiPSysEmitter slot 43. The supplied draw function is checked
/// and shares the same CRT stream as slot 42 and the initializers.</summary>
public interface ISequenceEmissionSource
{
    Vector3 Place(SequenceBirthSettings settings, Func<int> draw, ref Vector3 velocity);
}

/// <summary>FC0620 expresses the emitter object in particle system space.
/// This path uses a transpose, unlike the general skin inverse.</summary>
public readonly record struct SequenceEmissionVolume(SequenceVolume Shape, Vector3 Dimensions, SceneLocal Relative)
    : ISequenceEmissionSource
{
    public static SceneLocal RelativeTo(SceneLocal system, SceneLocal? emitter)
    {
        if (emitter == null) return new(Matrix4x4.Identity, 1);
        var m = system.Rigid;
        Vector3 t = -m.Translation;
        m.Translation = Vector3.Zero;
        m = Matrix4x4.Transpose(m);
        float scale = 1 / system.Scale;
        m.Translation = SequenceWorld.Rotate(m, t) * scale;
        return SequenceWorld.Compose(new(m, scale), emitter.Value);
    }

    public Vector3 Place(SequenceBirthSettings settings, Func<int> draw, ref Vector3 velocity)
    {
        const float unit = SequenceParticleEmitter.Unit;
        float Half() => draw() * unit - .5f;
        (float Sin, float Cos) Angle() => SequenceParticleEmitter.RandomDirection(draw());
        Vector3 point;
        switch (Shape)
        {
            case SequenceVolume.Box: // FA96E0 draws Z first.
                float z = Half() * Dimensions.Z, y = Half() * Dimensions.Y;
                point = new(Half() * Dimensions.X, y, z);
                break;
            case SequenceVolume.Cylinder: // F9F770
                float radial = draw() * Dimensions.X * unit;
                var a = Angle();
                point = new(radial * a.Cos, radial * a.Sin, Half() * Dimensions.Y);
                break;
            case SequenceVolume.Sphere: // FB9E30
                float distance = draw() * Dimensions.X * unit;
                var phi = Angle();
                var theta = Angle();
                float ring = distance * theta.Sin;
                point = new(ring * phi.Cos, ring * phi.Sin, distance * theta.Cos);
                break;
            default: throw new NotSupportedException($"Unsupported emitter volume {Shape}.");
        }
        velocity = SequenceWorld.Rotate(Relative.Rigid, velocity);
        return SequenceWorld.Rotate(Relative.Rigid, point) * Relative.Scale + Relative.Rigid.Translation;
    }
}

/// <summary>NiPSysEmitter slot 42. The draw source supplies Skyrim CRT rand()
/// results in call order. The sink receives particles before slot 38 modifiers.</summary>
public sealed class SequenceParticleEmitter(float remainder = .5f)
{
    // Both FA07E4 and FA08B5 start with half a particle.
    public float Remainder { get; private set; } = remainder is >= 0 and < 1 ? remainder
        : throw new ArgumentOutOfRangeException(nameof(remainder));
    internal const float Unit = 1f / short.MaxValue;
    private const int TableSize = 512;
    private static readonly (float Sin, float Cos)[] angles = Table();

    private static (float, float)[] Table()
    {
        // EF2CA0 repeatedly adds the rounded step. Multiplication by
        // the index gives a different direction for most angles.
        var result = new (float, float)[TableSize];
        float a = 0;
        for (int i = 0; i < result.Length; i++, a += MathF.Tau / TableSize)
            result[i] = AnimationTweener.SinCos(a);
        return result;
    }

    private static (float Sin, float Cos) Direction(float angle) =>
        angles[(int)(angle * (TableSize / MathF.Tau)) & (TableSize - 1)];

    internal static int CheckedDraw(Func<int> random)
    {
        int value = random();
        return (uint)value <= short.MaxValue ? value : throw new InvalidDataException("Expected a 15-bit CRT draw.");
    }

    internal static (float Sin, float Cos) RandomDirection(int draw, bool half = false) =>
        angles[(int)(draw * ((half ? TableSize / 2 : TableSize) * Unit)) & (TableSize - 1)];

    public void Emit(SequenceEmission request, SequenceBirthSettings settings, ISequenceEmissionSource volume,
        SequenceParticleBatch batch, float factor, float radiusScale, Func<int> random, Action<SequenceParticle> publish)
    {
        if (!(factor >= 0 && factor <= 1)) throw new ArgumentOutOfRangeException(nameof(factor));
        float scaled = request.Ages.Length * factor + Remainder;
        int count = (int)scaled;
        Remainder = scaled - count;
        if (count > request.Ages.Length) throw new InvalidDataException("Missing particle ages after scaling.");
        int Draw() => CheckedDraw(random);
        float Half() => Draw() * Unit - .5f;
        float Signed() => Draw() * (2 * Unit) - 1;
        Func<int> checkedDraw = Draw;

        for (int i = 0; i < count; i++)
        {
            float age = request.Ages[i];
            float life = Half() * settings.LifeVariation + settings.LifeSpan;
            if (!(life > 0)) life = 1e-6f;
            if (age > life) continue;
            int slot = batch.Reserve();
            if (slot < 0) break;
            float speed = Half() * settings.SpeedVariation + settings.Speed;
            var polar = Direction(Signed() * settings.DeclinationVariation + settings.Declination);
            var azimuth = Direction(Signed() * settings.PlanarVariation + settings.PlanarAngle);
            Vector3 velocity = new(polar.Sin * azimuth.Cos * speed, polar.Sin * azimuth.Sin * speed, polar.Cos * speed);
            var position = volume.Place(settings, checkedDraw, ref velocity);
            var channels = batch.Channels;
            float? radius = channels.HasFlag(SequenceParticleChannels.Radius)
                ? (Signed() * settings.RadiusVariation + settings.Radius) * settings.RadiusScale * radiusScale : null;
            byte? image = channels.HasFlag(SequenceParticleChannels.Image) ? (byte)(Draw() % batch.ImageCount) : null;
            publish(new(slot, position, velocity, age, life, request.Time - age,
                channels.HasFlag(SequenceParticleChannels.Color) ? settings.Color : null,
                radius, channels.HasFlag(SequenceParticleChannels.Size) ? 1 : null, image));
        }
    }
}
