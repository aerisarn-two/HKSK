using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public enum TriangleWeldMode { Anticlockwise = 0, Clockwise = 4, TwoSided = 5, None = 6 }
public enum TriangleWeldStatus { Rejected, Modified, Unchanged }

/// <summary>B43D80 scratch output. Closest-point dispatch only copies XYZ
/// from the modified normal, not its projected distance.</summary>
public readonly record struct TriangleWeldResult(TriangleWeldStatus Status, Vector3 Normal, float Distance);

/// <summary>Three packed five-bit edge codes and the triangle's welding mode.
/// Uses the B4DFA0 world defaults for the C05380 angle table.</summary>
public readonly record struct TriangleWelding(ushort Info, TriangleWeldMode Mode)
{
    private static readonly float[] table = BuildTable();
    public static ReadOnlySpan<float> DefaultTable => table.AsSpan(0, 31*6);

    private static float[] BuildTable()
    {
        const float allowed = .524f, cap = .698f;
        // The last row is not initialized. Mode 5 can still read it.
        var rows = new float[32*6];
        for (int i = 0; i < 31; i++)
        {
            float angle = i * .20943951606750488f - MathF.PI;
            int j = i*6;
            if (angle < 0)
            {
                float back = MathF.PI - MathF.Abs(angle);
                float inner = MathF.Max(0, back - allowed);
                rows[j] = 1;
                rows[j+2] = (float)Math.Cos(MathF.Min(inner, cap));
                rows[j+3] = (float)Math.Cos(inner);
                rows[j+4] = (float)Math.Cos(back);
                rows[j+5] = (float)Math.Sin(back);
            }
            else
            {
                float inner = MathF.Min(MathF.PI, angle + allowed);
                rows[j] = (float)Math.Cos(angle);
                rows[j+1] = (float)Math.Sin(angle);
                rows[j+2] = (float)Math.Cos(inner);
                rows[j+3] = (float)Math.Cos(MathF.Max(inner, MathF.PI - cap));
                rows[j+4] = -1;
            }
        }
        return rows;
    }

    internal TriangleWeldResult Apply(ProxyTriangle triangle, Matrix4x4 frame, TriangleFeature feature,
        ProxyClosestPoint point, Vector3 center)
    {
        TriangleWeldResult Keep(TriangleWeldStatus status) => new(status, point.Normal, point.Distance);
        if (Mode == TriangleWeldMode.None || feature.Count == 3) return Keep(TriangleWeldStatus.Unchanged);
        int index = feature.A;
        if (feature.Count == 2 && (index+1)%3 != feature.B) index = feature.B;
        int code = (Info >> (5*index)) & 31;
        Vector3 Edge(int i) => i switch
        {
            0 => triangle.B - triangle.A,
            1 => triangle.C - triangle.B,
            _ => triangle.A - triangle.C
        };
        var face = CapsuleTriangleAgent.Unit(Cross(Edge(0), Edge(1)));
        var local = MovementArbiter.Rotate(point.Normal, Matrix4x4.Transpose(frame));
        float score = Dot(face, local);
        var row = table.AsSpan(code*6, 6);
        bool two = Mode == TriangleWeldMode.TwoSided;
        int side = (int)Mode;
        if (two)
        {
            if (score >= row[0] || score < row[4]) return Keep(TriangleWeldStatus.Unchanged);
            if (feature.Count == 1 || score < row[2] && score >= row[3]) return Keep(TriangleWeldStatus.Rejected);
            side = score >= row[2] ? 0 : 4;
        }
        else
        {
            if (side is not (0 or 4)) throw new NotSupportedException("Unknown triangle welding mode.");
            if (code == 31 || (side == 0 ? score >= row[0] : score <= row[4]))
                return Keep(TriangleWeldStatus.Unchanged);
        }
        var edge = CapsuleTriangleAgent.Unit(Edge(index));
        var n = CapsuleTriangleAgent.Unit(Cross(edge, face)*row[side+1] + face*row[side]);
        if (two) n = CapsuleTriangleAgent.Unit(n * Dot(n, local) + edge * Dot(edge, local));
        var world = MovementArbiter.Rotate(n, frame);
        if (!two && !float.IsNegative(Dot(point.Position - center, world)))
            return Keep(TriangleWeldStatus.Rejected);
        return new(TriangleWeldStatus.Modified, world, MathF.Abs(score) * point.Distance);
    }
}
