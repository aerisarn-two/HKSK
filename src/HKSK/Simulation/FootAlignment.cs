using System.Numerics;
using static HKSK.Simulation.FootPlacement;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>AE 59747–59749. Fit the previous generation's support plane.</summary>
internal static class FootAlignment
{
    private static Vector3 Unit(Vector3 v)
    {
        float d = Dot(v, v);
        return d == 0 ? default : v * ReciprocalRoot(d);
    }

    internal static Quaternion Correction(Quaternion world, Vector3 up, ReadOnlySpan<Vector3> points, float gain)
    {
        var current = Rotate(Vector3.UnitZ, world);
        var target = Plane(points, up) ?? current;
        var from = Unit(current);
        var diff = Vector3.Abs(target - from);
        if (diff.X <= .1f && diff.Y <= .1f && diff.Z <= .1f) return Quaternion.Identity;
        var q = FootPlant.Align(from, target);
        float angle = 2 * (float)Math.Acos(Math.Min(Math.Abs(q.W), 1));
        if (angle <= 0) return Quaternion.Identity;
        var axis = Unit(new(q.X, q.Y, q.Z));
        if (q.W < 0) axis = -axis;
        float half = angle * gain * .5f;
        return new(axis * (float)Math.Sin(half), (float)Math.Cos(half));
    }

    private static Vector3? Plane(ReadOnlySpan<Vector3> points, Vector3 up)
    {
        // B0EC71/B0ECD0 both compare against X, including the second choice.
        var seed = up.X > up.Z ? Vector3.UnitZ : up.X > up.Y ? Vector3.UnitY : Vector3.UnitX;
        var y = Unit(Cross(seed, up));
        var x = Unit(Cross(up, y));
        Vector3 mean = default;
        foreach (var point in points) mean += point;
        mean *= 1f / points.Length;
        Span<float> matrix = stackalloc float[9];
        matrix.Clear();
        matrix[8] = points.Length;
        Vector3 rhs = default;
        foreach (var point in points)
        {
            var p = point - mean;
            float u = Dot(x, p), v = Dot(y, p), z = Dot(up, p);
            matrix[0] += u*u;
            matrix[1] += u*v;
            matrix[2] += u;
            matrix[4] += v*v;
            matrix[5] += v;
            rhs += new Vector3(u*z, v*z, z);
        }
        matrix[3] = matrix[1];
        matrix[6] = matrix[2];
        matrix[7] = matrix[5];
        if (!Invert(matrix)) return null;
        var coefficients = new Vector3(
            (rhs.X*matrix[0] + rhs.Y*matrix[3]) + rhs.Z*matrix[6],
            (rhs.X*matrix[1] + rhs.Y*matrix[4]) + rhs.Z*matrix[7],
            (rhs.X*matrix[2] + rhs.Y*matrix[5]) + rhs.Z*matrix[8]);
        var origin = up * coefficients.Z;
        var dx = Unit(up * (coefficients.Z + coefficients.X) + x - origin);
        var dy = Unit(up * (coefficients.Z + coefficients.Y) + y - origin);
        var normal = Unit(Cross(dy, dx));
        return Dot(normal, up) < 0 ? -normal : normal;
    }

    // BF73A0, specialized to the three columns of the centered plane fit.
    // Each SIMD lane first takes its own maximum. BF7754 compares the
    // next magnitude to the selected lane *index*, not to its magnitude.
    private static bool Invert(Span<float> a)
    {
        Span<int> rows = stackalloc int[3], columns = stackalloc int[3];
        int used = 0;
        for (int step = 0; step < 3; step++)
        {
            int row = -1, col = 0;
            for (int j = 0; j < 3; j++)
            {
                if ((used & (1 << j)) != 0) continue;
                float best = 0;
                int candidate = -1;
                for (int i = 0; i < 3; i++)
                {
                    if ((used & (1 << i)) != 0) continue;
                    float value = Math.Abs(a[3*i+j]);
                    if (value > best) (best, candidate) = (value, i);
                }
                if (best > col) (row, col) = (candidate, j);
            }
            if (row < 0) return false;
            rows[step] = row;
            columns[step] = col;
            used |= 1 << col;
            for (int j = 0; j < 3; j++)
                (a[3*col+j], a[3*row+j]) = (a[3*row+j], a[3*col+j]);
            float inv = 1 / a[4*col];
            a[4*col] = 1;
            for (int j = 0; j < 3; j++) a[3*col+j] *= inv;
            for (int i = 0; i < 3; i++)
            {
                if (i == col) continue;
                float scale = -a[3*i+col];
                a[3*i+col] = 0;
                for (int j = 0; j < 3; j++) a[3*i+j] += scale * a[3*col+j];
            }
        }
        for (int step = 2; step >= 0; step--)
            for (int i = 0; i < 3; i++)
            {
                int x = 3*i+rows[step], y = 3*i+columns[step];
                (a[x], a[y]) = (a[y], a[x]);
            }
        return true;
    }
}
