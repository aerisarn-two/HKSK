using System.Numerics;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Three positions in ragdoll bone order, after mapping from the animation skeleton.</summary>
public readonly record struct MatchPoints(Vector3 Root, Vector3 Other, Vector3 Another)
{
    public static MatchPoints Read(hkbPoseMatchingGenerator node, ReadOnlySpan<Vector3> positions)
    {
        int a = node.m_rootBoneIndex, b = node.m_otherBoneIndex, c = node.m_anotherBoneIndex;
        if (a == b || b == c || c == a || (uint)a >= positions.Length ||
            (uint)b >= positions.Length || (uint)c >= positions.Length)
            throw new InvalidDataException($"Invalid ragdoll indices on {node.m_name}.");
        return new(positions[a], positions[b], positions[c]);
    }
}

/// <summary>AE 59583 selection and child weights, given already mapped candidate
/// poses and live rigid body positions. One instance per generator activation.</summary>
public sealed class PoseMatcher
{
    private readonly hkbPoseMatchingGenerator node;
    private readonly Vector3 up;
    private readonly Quaternion[] keys;
    private readonly float[] weights;
    public ReadOnlySpan<Quaternion> Keys => keys;
    public ReadOnlySpan<float> Weights => weights;
    public int Current { get; private set; } = -1;
    public int Best { get; private set; } = -1;
    public float TimeSinceBetter { get; private set; }
    public float Error { get; private set; } = 1;
    public bool Playing { get; private set; }
    public bool ResetPending { get; private set; }
    internal void ResetConsumed() => ResetPending = false;

    public PoseMatcher(hkbPoseMatchingGenerator node, Vector3 up, IReadOnlyList<MatchPoints> candidates,
        MatchPoints world)
    {
        if (candidates.Count == 0 || !float.IsFinite(up.LengthSquared()) || MathF.Abs(up.LengthSquared()-1) > 1e-5f ||
            !float.IsFinite(node.m_worldFromModelRotation.LengthSquared()) ||
            MathF.Abs(node.m_worldFromModelRotation.LengthSquared()-1) > 1e-5f ||
            !(node.m_blendSpeed >= 0 && float.IsFinite(node.m_blendSpeed)) ||
            !float.IsFinite(node.m_minSpeedToSwitch) || !float.IsFinite(node.m_minSwitchTimeNoError) ||
            !float.IsFinite(node.m_minSwitchTimeFullError))
            throw new ArgumentException("Expected candidates, unit up and unit world-from-model rotation.");
        this.node = node;
        this.up = up;
        keys = candidates.Select(Key).ToArray();
        weights = new float[keys.Length];
        Update(0, world, default);
    }

    // The error feeds a strict time comparison. Even one ulp in a
    // self-match can change the first eligible frame. Use the Unicorn
    // RSQRT seed followed by Havok's single Newton refinement.
    private static float ReciprocalRoot(float length)
    {
        float r = 1 / MathF.Sqrt(length);
        return (.5f * r) * (3 - length * r * r);
    }

    private static Vector3 Unit(Vector3 v)
    {
        float square = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
        if (!float.IsFinite(square)) throw new InvalidDataException("Invalid pose matching frame.");
        return square == 0 ? Vector3.Zero : v * ReciprocalRoot(square);
    }

    // AA4730: select the trace or the dominant diagonal before scaling.
    private static Quaternion Frame(Vector3 x, Vector3 y, Vector3 z)
    {
        float trace = 1 + x.X + y.Y + z.Z;
        Quaternion q;
        float d;
        // The three SIMD masks have different strict comparisons. Equal
        // diagonals fall through to W even for the all-zero basis.
        if (trace <= 1 && x.X > y.Y && x.X >= z.Z)
            q = new(d = 1 + x.X - y.Y - z.Z, x.Y+y.X, x.Z+z.X, y.Z-z.Y);
        else if (trace <= 1 && y.Y >= x.X && y.Y > z.Z)
            q = new(x.Y+y.X, d = 1 - x.X + y.Y - z.Z, y.Z+z.Y, z.X-x.Z);
        else if (trace <= 1 && z.Z > x.X && z.Z >= y.Y)
            q = new(x.Z+z.X, y.Z+z.Y, d = 1 - x.X - y.Y + z.Z, x.Y-y.X);
        else
            q = new(y.Z-z.Y, z.X-x.Z, x.Y-y.X, d = trace);
        return q * (.5f * ReciprocalRoot(d));
    }

    // Vector3.Cross may contract to FMA. AE uses MULPS followed by SUBPS.
    private static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y*b.Z - a.Z*b.Y, a.Z*b.X - a.X*b.Z, a.X*b.Y - a.Y*b.X);

    private static Vector3 Rotate(Vector3 v, Quaternion q)
    {
        var u = new Vector3(q.X, q.Y, q.Z);
        float dot = u.X*v.X + u.Y*v.Y + u.Z*v.Z;
        var half = Cross(u, v) * q.W + ((q.W*q.W - .5f) * v + dot * u);
        return half + half;
    }

    // BF57D0 constructs the three columns. BF5A40 removes heading
    // about character up before BF54A0 compares the quaternion keys.
    private Quaternion Key(MatchPoints p)
    {
        var z = Unit(p.Other - p.Root);
        var normal = Unit(Cross(Unit(p.Another - p.Root), z));
        var x = Unit(Cross(normal, z));
        var q = Frame(x, Cross(z, x), z);
        var a = Vector3.Abs(up);
        var basis = a.Z >= MathF.Max(a.X, a.Y) ? Vector3.UnitX : a.Y >= a.X ? Vector3.UnitZ : Vector3.UnitY;
        var side = Unit(Cross(Rotate(basis, q), up));
        var heading = Frame(Cross(up, side), up, side);
        var h = new Vector3(-heading.X, -heading.Y, -heading.Z);
        var v = new Vector3(q.X, q.Y, q.Z);
        return new(Cross(h, v) + v * heading.W + h * q.W,
            heading.W*q.W - (h.X*v.X + h.Y*v.Y + h.Z*v.Z));
    }

    public void Dispatch(int eventId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(eventId);
        if (eventId == node.m_startPlayingEventId) Playing = true;
        else if (eventId == node.m_startMatchingEventId)
        {
            Playing = false;
            ResetPending = true;
        }
    }

    /// <summary>Velocity is the pelvis rigid body's linear velocity. Use
    /// zero for a missing body. Only its magnitude enters the speed gate.</summary>
    public void Update(float delta, MatchPoints? pose, Vector3 pelvisVelocity)
    {
        if (!(delta >= 0 && float.IsFinite(delta))) throw new ArgumentOutOfRangeException(nameof(delta));
        if (!Playing && pose is { } world)
        {
            var inverse = Quaternion.Conjugate(node.m_worldFromModelRotation);
            var query = Key(new(Rotate(world.Root, inverse), Rotate(world.Other, inverse), Rotate(world.Another, inverse)));
            int best = 0;
            Error = float.MaxValue;
            for (int i = 0; i < keys.Length; i++)
            {
                var k = keys[i];
                float dot = (k.X * query.X + k.Z * query.Z) + (k.Y * query.Y + k.W * query.W);
                float error = 1 - MathF.Abs(dot);
                if (error >= Error) continue;
                Error = error;
                best = i;
            }
            if (Current == -1)
            {
                Current = best;
                weights[best] = 1;
            }
            else
            {
                TimeSinceBetter = Best == best ? TimeSinceBetter + delta : 0;
                Best = best;
                float threshold = (1 - Error) * node.m_minSwitchTimeNoError + Error * node.m_minSwitchTimeFullError;
                float speed = node.m_pelvisIndex < 0 ? 0 : pelvisVelocity.Length();
                if (Best != Current && TimeSinceBetter > threshold && speed >= node.m_minSpeedToSwitch)
                {
                    Current = Best;
                    TimeSinceBetter = 0;
                }
            }
        }
        // B050B1 runs in both modes. Raw weights need not sum to one.
        float amount = delta * node.m_blendSpeed;
        for (int i = 0; i < weights.Length; i++)
            weights[i] = i == Current ? MathF.Min(1, weights[i] + amount) : MathF.Max(0, weights[i] - amount);
    }
}
