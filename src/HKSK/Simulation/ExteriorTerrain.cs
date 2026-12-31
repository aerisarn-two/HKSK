using System.Numerics;

namespace HKSK.Simulation;

/// <summary>2AEEF0 vertex indices within a single 17 by 17 quadrant.</summary>
public readonly record struct TerrainTriangle(int Quadrant, int A, int B, int C, bool Odd, bool Upper);

/// <summary>Runtime LAND +40. Samples are the four consecutive 17 by 17
/// arrays of relative float heights at +20, in X-fastest order. Preserve
/// the duplicated quadrant borders. BaseHeight is +49C0.</summary>
public sealed record TerrainLand(int X, int Y, float BaseHeight, ReadOnlyMemory<float> Samples)
{
    public (TerrainTriangle Triangle, float Height)? Sample(Vector2 point)
    {
        if (Samples.Length != 4*17*17) throw new InvalidDataException("Expected four LAND quadrants.");
        float x = 4096f * X, y = 4096f * Y;
        if (!(point.X >= x && point.Y >= y && point.X <= x+4096 && point.Y <= y+4096)) return null;

        // 2AF019 and 2AF134 test the truncated integer. E.g. 128.25
        // still selects the preceding patch and extrapolates its plane.
        static int Index(float offset, int width)
        {
            int whole = (int)offset;
            return whole / width - (whole != 0 && whole % width == 0 ? 1 : 0);
        }
        int qx = Index(point.X-x, 2048), qy = Index(point.Y-y, 2048);
        x += qx*2048;
        y += qy*2048;
        int col = Index(point.X-x, 128), row = Index(point.Y-y, 128);
        float dx = point.X - (x + col*128), dy = point.Y - (y + row*128);
        int corner = row*17 + col, quadrant = 2*qy + qx;
        bool odd = ((row+col) & 1) != 0;
        bool upper = odd ? dx + dy > 128 : dx <= dy;
        var triangle = odd
            ? new TerrainTriangle(quadrant, upper ? corner+18 : corner, corner+1, corner+17, true, upper)
            : new TerrainTriangle(quadrant, upper ? corner+17 : corner+1, corner, corner+18, false, upper);
        float Height(int vertex) => BaseHeight + Samples.Span[quadrant*289 + vertex];
        float a = Height(triangle.A), b = Height(triangle.B), c = Height(triangle.C);
        // 2B0527 adds the base before taking differences. The diagonal
        // and comparison direction also determine the float addition order.
        float z = !odd
            ? ((upper ? dy : dx) * ((a-b)/128) + b) + (upper ? dx : dy) * ((c-a)/128)
            : upper ? a - (((a-c)/128)*(128-dx) + ((a-b)/128)*(128-dy))
            : ((b-a)/128)*dx + a + ((c-a)/128)*dy;
        if (!float.IsFinite(z)) throw new InvalidDataException("Invalid LAND height.");
        return (triangle, z);
    }
}

/// <summary>Resolved exterior cell. DefaultHeight is the worldspace height
/// after following parent inheritance (30DE30). Null means no worldspace.</summary>
public readonly record struct TerrainCell(byte State, float? DefaultHeight, TerrainLand? Land,
    bool Interior = false, bool Disabled = false);

/// <summary>A missing triangle means the lookup returned false. The caller
/// still uses Height, including the initial -2048 sentinel.</summary>
public readonly record struct TerrainSample(float Height, TerrainTriangle? Triangle, Vector3? Target);

/// <summary>68A011 after 54ABE0. Supply the current exterior's cell
/// resolver in signed world grid coordinates. Omit for interior scenes.</summary>
public sealed record ExteriorTerrain(Func<int, int, TerrainCell?> Resolve)
{
    public TerrainSample? Query(Vector3 point, bool supported, bool preserveZ)
    {
        if (supported || preserveZ) return null;
        if (!float.IsFinite(point.LengthSquared())) throw new InvalidDataException("Invalid terrain position.");
        int x = checked((int)MathF.Floor(point.X)) >> 12, y = checked((int)MathF.Floor(point.Y)) >> 12;
        float height = -2048;
        TerrainTriangle? triangle = null;
        if (Resolve(x, y) is { State: >= 3 and <= 7, Interior: false, Disabled: false, DefaultHeight: float fallback } cell)
        {
            if (cell.Land?.Sample(new(point.X, point.Y)) is { } sample)
                (triangle, height) = sample;
            else height = fallback;
        }
        if (!float.IsFinite(height)) throw new InvalidDataException("Invalid terrain fallback.");
        return new(height, triangle, height - point.Z > 30 ? point with { Z = height } : null);
    }
}
