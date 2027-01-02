using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceMeshEmission { FaceCenter = 1, FaceSurface = 3 }
public enum SequenceMeshVelocity { Normals, Random, Direction }
public readonly record struct SequenceEmissionFace(ushort A, ushort B, ushort C);

/// <summary>The separate half-precision particle stream of a BSTriShape,
/// decoded to floats. Positions, normals and indices use the saved order.</summary>
public sealed class SequenceEmissionMesh
{
    private readonly Vector3[] positions, normals;
    private readonly SequenceEmissionFace[] faces;
    public SequenceEmissionMesh(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector3> normals,
        ReadOnlySpan<SequenceEmissionFace> faces)
    {
        if (positions.Length is 0 or > ushort.MaxValue || normals.Length != positions.Length
            || faces.Length is 0 or > ushort.MaxValue)
            throw new InvalidDataException("Invalid particle mesh dimensions.");
        foreach (var face in faces)
            if (face.A >= positions.Length || face.B >= positions.Length || face.C >= positions.Length)
                throw new InvalidDataException("Invalid particle mesh index.");
        this.positions = positions.ToArray();
        this.normals = normals.ToArray();
        this.faces = faces.ToArray();
    }

    // EDC130 builds two 128-entry mantissa tables. FB3BE8 uses the top
    // seven fraction bits and unbiased exponent parity, without refinement.
    private static readonly uint[] roots = Enumerable.Range(0, 256).Select(i =>
    {
        float value = BitConverter.UInt32BitsToSingle(0x3f800000u + ((uint)i << 16));
        return BitConverter.SingleToUInt32Bits(MathF.Sqrt(value)) & 0x7fffff;
    }).ToArray();

    private static float InverseLength(float square)
    {
        uint word = BitConverter.SingleToUInt32Bits(square);
        if (word == 0) return 0;
        int exponent = (int)(word >> 23) - 127;
        int index = (int)(word >> 16 & 127) | ((exponent & 1) << 7);
        uint result = (uint)((exponent >> 1) + 127) << 23 | roots[index];
        return 1 / BitConverter.UInt32BitsToSingle(result);
    }

    internal Vector3 Sample(SequenceMeshEmission mode, Func<int> draw, bool normalVelocity, ref Vector3 velocity)
    {
        var face = faces[draw() % faces.Length];
        var a = positions[face.A];
        var b = positions[face.B];
        var c = positions[face.C];
        if (normalVelocity)
        {
            var sum = normals[face.A] + normals[face.B] + normals[face.C];
            float square = (sum.Y*sum.Y + sum.X*sum.X + sum.Z*sum.Z) * ((1f/3) * (1f/3));
            float speed = MathF.Sqrt(velocity.X*velocity.X + velocity.Y*velocity.Y + velocity.Z*velocity.Z);
            velocity = sum * (1f/3) * InverseLength(square) * speed;
        }
        if (mode == SequenceMeshEmission.FaceCenter) return (a + b + c) * (1f/3);

        // FB3CD1 computes both edges relative to A, then adds the full
        // first edge to A + (second - first) * v * approximateSqrt(u).
        var first = b - a;
        var difference = (c - a) - first;
        float u = draw() * SequenceParticleEmitter.Unit;
        float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(u) >> 1));
        float root = (1.5f - u * .5f * inverse * inverse) * inverse * u;
        float weight = draw() * SequenceParticleEmitter.Unit * root;
        return difference * weight + a + first;
    }
}

public readonly record struct SequenceMeshInstance(SequenceEmissionMesh Mesh, SceneLocal Relative);

/// <summary>FB3860 selects a mesh for each successful reservation, including
/// a draw for a one-mesh array. FB3920 chooses a face by integer remainder.</summary>
public sealed class SequenceMeshSource : ISequenceEmissionSource
{
    private readonly SequenceMeshInstance[] instances;
    private readonly SequenceMeshEmission mode;
    private readonly SequenceMeshVelocity velocityType;
    private readonly Vector3 axis;

    public SequenceMeshSource(ReadOnlySpan<SequenceMeshInstance> instances, SequenceMeshEmission mode,
        SequenceMeshVelocity velocityType, Vector3 axis)
    {
        if (instances.Length is 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(instances));
        if (!Enum.IsDefined(mode) || !Enum.IsDefined(velocityType))
            throw new NotSupportedException($"Unsupported particle mesh mode {mode}/{velocityType}.");
        this.instances = instances.ToArray();
        this.mode = mode;
        this.velocityType = velocityType;
        this.axis = axis;
    }

    public Vector3 Place(SequenceBirthSettings settings, Func<int> draw, ref Vector3 velocity)
    {
        const float unit = SequenceParticleEmitter.Unit;
        int index = Math.Min((int)(draw() * unit * instances.Length), instances.Length - 1);
        var (mesh, relative) = instances[index];
        var point = mesh.Sample(mode, draw, velocityType == SequenceMeshVelocity.Normals, ref velocity);
        if (velocityType == SequenceMeshVelocity.Normals)
            velocity = SequenceWorld.Rotate(relative.Rigid, velocity);
        else
        {
            float Signed() => draw() * (2 * unit) - 1;
            var direction = velocityType == SequenceMeshVelocity.Random
                ? new Vector3(Signed(), Signed(), Signed()) : SequenceWorld.Rotate(relative.Rigid, axis);
            velocity = SequenceWorld.Normalize(direction, out _) * ((draw() * unit - .5f) * settings.SpeedVariation + settings.Speed);
        }
        return SequenceWorld.Rotate(relative.Rigid, point) * relative.Scale + relative.Rigid.Translation;
    }
}
