using System.Buffers.Binary;
using System.Numerics;
using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Skyrim SE spline sampleTracks (C4CA00). Returns raw track-order
/// samples, before binding, pose normalization or reference motion.</summary>
public sealed class SplineSampler
{
    private readonly Curve[][] blocks;
    private readonly int stride;
    private readonly float inverse;
    public float Duration { get; }
    public float FrameDuration { get; }
    public int FrameCount { get; }
    public int TrackCount { get; }
    public int FloatCount { get; }

    public SplineSampler(hkaSplineCompressedAnimation animation)
    {
        Duration = animation.m_duration;
        FrameDuration = animation.m_frameDuration;
        FrameCount = animation.m_numFrames;
        TrackCount = animation.m_numberOfTransformTracks;
        FloatCount = animation.m_numberOfFloatTracks;
        inverse = animation.m_blockInverseDuration;
        stride = animation.m_maxFramesPerBlock - 1;
        int count = animation.m_numBlocks, size = animation.m_maskAndQuantizationSize;
        if (animation.m_endian != 0 || FrameCount < 2 || stride is < 1 or > 255 ||
            !(Duration > 0 && FrameDuration > 0 && inverse > 0 && float.IsFinite(Duration + FrameDuration + inverse)) ||
            count != 1 + (FrameCount-2)/stride || animation.m_blockOffsets.Count != count ||
            animation.m_floatBlockOffsets.Count != count || TrackCount < 1 || FloatCount < 0 ||
            size != ((4L*TrackCount + FloatCount + 3) & ~3L))
            throw new InvalidDataException("Invalid spline animation header.");
        var data = animation.m_data.ToArray();
        blocks = new Curve[count][];
        for (int i = 0; i < count; i++)
        {
            int start = checked((int)animation.m_blockOffsets[i]);
            int end = i+1 == count ? data.Length : checked((int)animation.m_blockOffsets[i+1]);
            if (start % 4 != 0 || end > data.Length || end-start < size)
                throw new InvalidDataException("Invalid spline block.");
            var reader = new Block(data.AsSpan(start, end-start), size);
            var curves = blocks[i] = new Curve[3*TrackCount + FloatCount];
            for (int j = 0; j < TrackCount; j++)
            {
                int p = start + j*4;
                if (data[p] != 0x45)
                    throw new NotSupportedException($"Unsupported spline quantization {data[p]:X2}.");
                curves[j*3] = reader.Vector(data[p+1], Vector4.Zero);
                curves[j*3+1] = reader.Rotation(data[p+2]);
                curves[j*3+2] = reader.Vector(data[p+3], Vector4.One);
            }
            if (reader.Position != animation.m_floatBlockOffsets[i])
                throw new InvalidDataException("Unexpected end of spline transform tracks.");
            for (int j = 0; j < FloatCount; j++)
            {
                int mask = data[start + TrackCount*4 + j];
                if (mask is not (2 or 3 or 18))
                    throw new NotSupportedException($"Unsupported float spline mask {mask:X2}.");
                curves[3*TrackCount+j] = reader.Vector(mask & 0xf9, Vector4.Zero);
            }
            if (end-start-reader.Position is < 0 or >= 16)
                throw new InvalidDataException("Unexpected end of spline block.");
        }
    }

    internal SampledAnimation Grid(short[] mapping, AnnotationTrack[] annotations, RootMotion root)
    {
        var values = new BoneTransform[checked(TrackCount*FrameCount)];
        var floats = new float[checked(FloatCount*FrameCount)];
        for (int i = 0; i < FrameCount; i++)
            Sample(i == FrameCount-1 ? Duration : Math.Min(i*FrameDuration, Duration),
                values.AsSpan(i*TrackCount, TrackCount), floats.AsSpan(i*FloatCount, FloatCount));
        return new()
        {
            TrackCount = TrackCount, FrameCount = FrameCount, FrameDuration = FrameDuration, Duration = Duration,
            Transforms = values, Floats = floats, TrackToBone = mapping.ToArray(), Annotations = annotations, RootMotion = root
        };
    }

    public void Sample(float time, Span<BoneTransform> transforms, Span<float> floats = default)
    {
        if (!(time >= 0 && time <= Duration) || transforms.Length != TrackCount ||
            (!floats.IsEmpty && floats.Length != FloatCount))
            throw new ArgumentOutOfRangeException();
        // C4CAA7..C4CB60: adjacent blocks overlap by one frame. Select the
        // block before converting the remaining frame fraction back to seconds.
        float frame = time / Duration * (FrameCount-1);
        int key = Math.Min((int)frame, FrameCount-2);
        int block = key / stride;
        float local = (key - block*stride + Math.Min(frame-key, 1)) * FrameDuration;
        byte knot = (byte)(local * inverse * stride);
        var curves = blocks[block];
        for (int i = 0; i < TrackCount; i++)
        {
            var t = curves[i*3].At(local, knot, FrameDuration);
            var q = curves[i*3+1].At(local, knot, FrameDuration);
            var s = curves[i*3+2].At(local, knot, FrameDuration);
            transforms[i] = new(new(t.X, t.Y, t.Z), new(q.X, q.Y, q.Z, q.W), new(s.X, s.Y, s.Z));
        }
        for (int i = 0; i < floats.Length; i++)
            floats[i] = curves[3*TrackCount+i].At(local, knot, FrameDuration).X;
    }

    private readonly record struct Curve(Vector4 Fixed, byte[] Knots, Vector4[] Points, int Degree)
    {
        public Vector4 At(float t, byte frame, float dt)
        {
            if (Degree == 0) return Fixed;
            // C4DF90 selects the knot span by integer frame, then evaluates
            // the basis using float seconds. Last frame retains the last span.
            int span = Degree, hi = Points.Length;
            while (hi-span > 1)
            {
                int mid = (span+hi)/2;
                if (frame < Knots[mid]) hi = mid;
                else span = mid;
            }
            float left = t - Knots[span]*dt, right = Knots[span+1]*dt - t;
            if (Degree == 1)
            {
                // C4E440 uses a direct quotient, not reciprocal multiplication.
                float w = left / (right + left);
                return Points[span-1]*(1-w) + Points[span]*w;
            }
            // C4E5B0: cubic basis, with no quaternion normalization here.
            float l2 = t - Knots[span-1]*dt, r2 = Knots[span+2]*dt - t;
            float l3 = t - Knots[span-2]*dt, r3 = Knots[span+3]*dt - t;
            float inv = 1 / (left + right);
            float a = (right*inv) / (l2+right), b = (left*inv) / (left+r2);
            float x = (a*right) / (l3+right);
            float y = (a*l2+b*r2) / (l2+r2);
            float z = (b*left) / (left+r3);
            return Points[span-3]*(x*right) + Points[span-2]*(x*l3+y*r2) +
                Points[span-1]*(y*l2+z*r3) + Points[span]*(z*left);
        }
    }

    private ref struct Block(ReadOnlySpan<byte> data, int start)
    {
        private readonly ReadOnlySpan<byte> bytes = data;
        public int Position { get; private set; } = start;

        private ReadOnlySpan<byte> Read(int length)
        {
            if (length > bytes.Length-Position) throw new InvalidDataException("Truncated spline curve.");
            Position += length;
            return bytes.Slice(Position-length, length);
        }

        private void Align() => Position = (Position+3) & ~3;

        private (int Count, int Degree, byte[] Knots) Header()
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(Read(2)) + 1;
            int degree = Read(1)[0];
            if (degree is not (1 or 3) || count <= degree)
                throw new NotSupportedException($"Unsupported spline: degree {degree}, {count} points.");
            var knots = Read(count+degree+1).ToArray();
            if (knots[degree] >= knots[count])
                throw new InvalidDataException("Invalid spline knots.");
            for (int i = 1; i < knots.Length; i++)
                if (knots[i] < knots[i-1]) throw new InvalidDataException("Unsorted spline knots.");
            return (count, degree, knots);
        }

        // Some paired animations contain NaN bounds. Preserve the raw result
        // here; a nonfinite pose cannot be admitted to MotionClip playback.
        private float Scalar() => BinaryPrimitives.ReadSingleLittleEndian(Read(4));

        public Curve Vector(int mask, Vector4 value)
        {
            int active = mask >> 4;
            if ((mask & 0x88) != 0 || (mask & active) != 0)
                throw new InvalidDataException("Invalid spline vector mask.");
            var (count, degree, knots) = active == 0 ? (0, 0, Array.Empty<byte>()) : Header();
            Align();
            Vector4 range = default;
            for (int i = 0; i < 3; i++)
            {
                if ((mask & (1 << i)) != 0) value[i] = Scalar();
                if ((active & (1 << i)) == 0) continue;
                value[i] = Scalar();
                range[i] = Scalar() - value[i];
            }
            if (count == 0) return new(value, [], [], 0);
            var points = new Vector4[count];
            for (int j = 0; j < count; j++)
            {
                points[j] = value;
                for (int i = 0; i < 3; i++)
                    if ((active & (1 << i)) != 0)
                    {
                        float fraction = BinaryPrimitives.ReadUInt16LittleEndian(Read(2)) * (1f/65535);
                        points[j][i] += fraction * range[i];
                    }
            }
            Align();
            return new(default, knots, points, degree);
        }

        public Curve Rotation(int mask)
        {
            if (mask == 0) return new(Vector4.UnitW, [], [], 0);
            var (count, degree, knots) = mask < 16 ? (1, 0, Array.Empty<byte>()) : Header();
            var points = new Vector4[count];
            for (int i = 0; i < count; i++)
            {
                // C537E0: three signed-offset 12-bit values, omitted axis
                // and sign. Subtract the squares in XYZW order.
                var packed = Read(5);
                uint low = BinaryPrimitives.ReadUInt32LittleEndian(packed);
                int omitted = (packed[4] >> 4) & 3;
                Vector4 q = default;
                const float unit = .0003454356628935784f;
                q[omitted == 0 ? 1 : 0] = ((int)(low & 4095)-2047) * unit;
                q[omitted <= 1 ? 2 : 1] = ((int)((low >> 12) & 4095)-2047) * unit;
                q[omitted <= 2 ? 3 : 2] = ((int)(low >> 24) + ((packed[4] & 15) << 8)-2047) * unit;
                float missing = MathF.Sqrt(1 - q.X*q.X - q.Y*q.Y - q.Z*q.Z - q.W*q.W);
                if (!float.IsFinite(missing)) throw new InvalidDataException("Invalid spline quaternion.");
                q[omitted] = (packed[4] & 64) == 0 ? missing : -missing;
                points[i] = q;
            }
            Align();
            return degree == 0 ? new(points[0], [], [], 0) : new(default, knots, points, degree);
        }
    }
}
