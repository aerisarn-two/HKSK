using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Character-space axes used by narrow quadruped alignment.</summary>
public readonly record struct FootAxes(Vector3 Forward, Vector3 Right)
{
    public static FootAxes FromCharacter(hkbCharacterData data) =>
        new(new(data.m_modelForwardMS.X, data.m_modelForwardMS.Y, data.m_modelForwardMS.Z),
            new(data.m_modelRightMS.X, data.m_modelRightMS.Y, data.m_modelRightMS.Z));
}

/// <summary>Optional scratch slots for the two lateral probes. A null slot is initially invalid.
/// Pass the same object again only to model reuse of the same native temporary storage.</summary>
public sealed class FootProbeScratch
{
    public Vector3? Right { get; set; }
    public Vector3? Left { get; set; }
}

/// <summary>AE 59747–59750. Fit the previous generation's support points.</summary>
internal static class FootAlignment
{
    private static Vector3 Unit(Vector3 v)
    {
        float d = Dot(v, v);
        return d == 0 ? default : v * ReciprocalRoot(d);
    }

    internal static Quaternion Correction(BoneTransform world, Vector3 up, ReadOnlySpan<Vector3> points, float gain,
        hkbFootIkModifier node, FootAxes? axes, Func<FootRay, FootRayHit?> cast, FootProbeScratch? scratch,
        ReadOnlySpan<Vector3> driverNormals = default)
    {
        var current = Rotate(Vector3.UnitZ, world.Rotation);
        bool driver = !driverNormals.IsEmpty;
        // AD4DE2 uses the previous contact normals, not a two-point plane.
        Vector3 target;
        if (driverNormals.Length != 2 && node.m_alignMode == 1)
            target = Narrow(world, up, points, node, axes ?? throw new NotSupportedException(
                $"Narrow foot alignment needs model forward and right axes on {node.m_name}."), cast, scratch, driverNormals);
        else
        {
            target = driverNormals.Length == 2 ? Unit(driverNormals[1] + driverNormals[0])
                : Plane(points, up) ?? current;
            if (driver && (node.m_forwardAlignFraction < 1 || node.m_sidewaysAlignFraction < 1))
                target = DriverTilt(world.Rotation, current, target, node, axes ??
                    throw new NotSupportedException("Partial driver alignment needs model forward and right axes."));
        }
        var from = Unit(current);
        var diff = Vector3.Abs(target - from);
        float tolerance = driver ? .001f : .1f;
        if (diff.X <= tolerance && diff.Y <= tolerance && diff.Z <= tolerance) return Quaternion.Identity;
        return PartialRotation(from, target, gain);
    }

    // AD5AC0 first aligns the entire character to the support normal.
    // The two fractions then tilt the horizontal axes independently.
    private static Vector3 DriverTilt(Quaternion world, Vector3 current, Vector3 target,
        hkbFootIkModifier node, FootAxes axes)
    {
        var from = Unit(current);
        var diff = Vector3.Abs(target - from);
        var aligned = world;
        if (diff.X > .001f || diff.Y > .001f || diff.Z > .001f)
        {
            var q = Align(from, target);
            if (Math.Abs(q.W) < 1) aligned = Multiply(q, world);
        }
        var right = Unit(Rotate(axes.Right, world));
        if (Math.Abs(right.Z) > .999969f) return current;
        var flat = Unit(Cross(Vector3.UnitZ, right));
        var forward = Tilt(flat, Rotate(axes.Forward, aligned), node.m_forwardAlignFraction);
        var side = Tilt(Cross(flat, Vector3.UnitZ), Rotate(axes.Right, aligned), node.m_sidewaysAlignFraction);
        return Unit(Math.Abs(Math.Abs(Dot(side, forward)) - 1) < .001f ? current : Cross(side, forward));
    }

    private static Quaternion PartialRotation(Vector3 from, Vector3 target, float gain)
    {
        var q = Align(from, target);
        float angle = 2 * (float)Math.Acos(Math.Min(Math.Abs(q.W), 1));
        if (angle <= 0 || angle * gain <= 0) return Quaternion.Identity;
        var axis = Unit(new(q.X, q.Y, q.Z));
        if (q.W < 0) axis = -axis;
        float half = angle * gain * .5f;
        return new(axis * (float)Math.Sin(half), (float)Math.Cos(half));
    }

    private static Vector3 Tilt(Vector3 from, Vector3 to, float fraction)
    {
        if (fraction >= 1) return to;
        var q = PartialRotation(from, to, fraction);
        return q == Quaternion.Identity ? from : Unit(Rotate(from, q));
    }

    private static Vector3 Narrow(BoneTransform world, Vector3 up, ReadOnlySpan<Vector3> points,
        hkbFootIkModifier node, FootAxes axes, Func<FootRay, FootRayHit?> cast, FootProbeScratch? scratch,
        ReadOnlySpan<Vector3> driverNormals)
    {
        bool driver = !driverNormals.IsEmpty;
        var right = Unit(Rotate(axes.Right, world.Rotation));
        var fitted = Line(points, right, Unit(Cross(up, right)), up, driver) ?? Rotate(axes.Forward, world.Rotation);
        // ACAEA0 supplies scene up, even when the fit used character up.
        var flat = Cross(Vector3.UnitZ, right);
        if (driver && Math.Abs(right.Z) > .999969f) return Rotate(Vector3.UnitZ, world.Rotation);
        if (Dot(flat, flat) < 1.1920929e-7f) return default;
        flat = Unit(flat);
        var forward = Tilt(flat, fitted, node.m_forwardAlignFraction);
        var side = Cross(flat, Vector3.UnitZ);
        if (driver && node.m_sidewaysSampleWidth == 0)
        {
            // AD53FB infers the lateral axis from the previous normals.
            Vector3 sum = default;
            foreach (var normal in driverNormals) sum += normal;
            var average = Unit(sum);
            if (Math.Abs(Dot(average, fitted)) > .999969f) return Rotate(Vector3.UnitZ, world.Rotation);
            side = Tilt(side, Unit(Cross(fitted, average)), node.m_sidewaysAlignFraction);
        }
        else if (node.m_sidewaysSampleWidth != 0)
        {
            Vector3? Probe(Vector3 center)
            {
                var ray = new FootRay(center + Vector3.UnitZ * node.m_raycastDistanceUp,
                    center - Vector3.UnitZ * node.m_raycastDistanceDown, node.m_collisionFilterInfo);
                return cast(ray) is { } hit ? ray.From + (ray.To - ray.From) * hit.Fraction : null;
            }
            var offset = side * node.m_sidewaysSampleWidth;
            // B0E60B skips both stores on a miss, including the validity byte.
            var a = Probe(world.Translation + offset) ?? scratch?.Right;
            var b = Probe(world.Translation - offset) ?? scratch?.Left;
            if (scratch != null) (scratch.Right, scratch.Left) = (a, b);
            side = a == null && b == null ? right : Tilt(side,
                Unit((a ?? world.Translation) - (b ?? world.Translation)), node.m_sidewaysAlignFraction);
        }
        float dot = Math.Abs(Dot(side, forward));
        return Unit((driver ? dot > .999969f : Math.Abs(dot - 1) < .001f)
            ? Rotate(Vector3.UnitZ, world.Rotation) : Cross(side, forward));
    }

    // B0F310 fits heights after projecting away the rotated model right.
    // Evaluate the fitted line at 0 and 1 before subtracting the intercept.
    private static Vector3? Line(ReadOnlySpan<Vector3> points, Vector3 right, Vector3 forward, Vector3 up, bool driver)
    {
        // AD6957 centers the projected points before the fit, unlike B0F310.
        Vector3 mean = default;
        if (driver)
        {
            foreach (var point in points) mean += point - right * Dot(right, point);
            mean *= 1f / points.Length;
        }
        float sx = 0, sy = 0, sxy = 0, sxx = 0;
        foreach (var point in points)
        {
            var p = point - right * Dot(right, point) - mean;
            float x = Dot(p, forward), y = Dot(p, up);
            sx += x;
            sy += y;
            sxy += y * x;
            sxx += x * x;
        }
        float det = points.Length * sxx - sx * sx;
        if (det == 0) return null;
        float inv = 1 / det;
        float intercept = -(inv * sx) * sxy + inv * sxx * sy;
        float slope = -(inv * sx) * sy + inv * points.Length * sxy;
        var dir = Unit(up * (slope + intercept) + forward - up * intercept);
        return Dot(dir, forward) < 0 ? -dir : dir;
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
