using System.Numerics;
using System.Runtime.InteropServices;

namespace HKSK.Simulation;

/// <summary>After C1AB60. Start is the byte offset in the priority
/// stream. Each Total holds one native float in the allocated scratch,
/// including tangent, spin, fraction and reserved slots.</summary>
public delegate void ToiStreamPass(int priority, int start, ReadOnlySpan<SolverVelocities> velocities,
    ReadOnlySpan<AngularImpulse> impulses);

/// <summary>B8A470 with supplied linear schemas. Keep one instance
/// and one solver for an entire impact, including expansion waves.</summary>
public sealed class ToiStreams(SolverIsland solver)
{
    private sealed class Stream
    {
        internal readonly List<JointRow> Rows = [];
        internal int Cursor, Bytes, Start;
    }

    private readonly Stream[] streams = [new(),new(),new()];
    private readonly List<AngularImpulse> impulses = [];
    private AngularImpulse[] packed = [];
    public ToiStreamPass? AfterStream { get; init; }

    // B8A6F0 adds master estimates to actual cursors, including the
    // unused streams' terminators. Scratch uses reserved counts.
    internal bool Fits(ToiWorkspace w, ReadOnlySpan<int> bytes, int slots) =>
        w.Second-w.First >= streams[0].Bytes+bytes[0]+4 &&
        w.Third-w.Second >= streams[1].Bytes+bytes[1]+4 &&
        w.Results-w.Third >= streams[2].Bytes+bytes[2]+4 &&
        w.End-w.Results >= (impulses.Count+slots)*4;

    /// <summary>Append one constraint header and its socket or contact
    /// rows. Use accumulator indices, including fixed slot zero.</summary>
    public void Append(int priority, ReadOnlySpan<JointRow> rows, int reservedSlots = 0)
    {
        if (priority is < 3 or > 5 || rows.IsEmpty) throw new ArgumentException("Expected a priority 3–5 constraint.");
        var stream = streams[priority-3];
        int bytes = 32, slots = rows.Length;
        var first = rows[0];
        if (first.First == first.Second || (uint)first.First >= solver.States.Length ||
            (uint)first.Second >= solver.States.Length) throw new ArgumentException("Invalid TOI body slots.");
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.First != first.First || row.Second != first.Second)
                throw new ArgumentException("All rows must use the constraint's accumulators.");
            if (row.Friction is { Opcode: 23 or 24 } friction && i == rows.Length-1)
            {
                bytes += friction.Spin.HasValue ? 160 : 112;
                slots += friction.Spin.HasValue ? 3 : 2;
            }
            else if (row.Opcode is 5 or 6 or 17 or 19) bytes += 48;
            else if (row.Opcode == 21 && row.Coupling.HasValue && i+1 < rows.Length &&
                rows[i+1].Opcode == 21 && !rows[i+1].Coupling.HasValue &&
                rows[i+1].First == row.First && rows[i+1].Second == row.Second)
            {
                bytes += 112;
                i++;
            }
            else throw new NotSupportedException("Expected linear TOI rows and complete coupled pairs.");
        }
        if (reservedSlots != 0 && reservedSlots < slots) throw new ArgumentException("Insufficient impulse slots.");
        stream.Bytes += bytes;
        foreach (var row in rows) stream.Rows.Add(row);
        for (int i = 0; i < Math.Max(slots,reservedSlots); i++) impulses.Add(default);
    }

    /// <summary>10D807C visits only new rows. 10D8144 rewinds all
    /// stream cursors, without clearing the accumulated impulses.</summary>
    public void Solve(bool incremental)
    {
        for (int i = 0; i < streams.Length; i++) Visit(i,incremental);
    }

    /// <summary>10D817E through 10D82C8. After the full sweeps, reload
    /// pending bodies before each check. Map member indices to the
    /// solver's accumulator slots. A last failed check triggers a second,
    /// exhaustive scan without another pass or reload.</summary>
    public IReadOnlyList<ToiViolation> FinishCritical(ToiFrontier frontier, float duration,
        IReadOnlyList<ToiConstraint> constraints, Func<int,IReadOnlyList<LinearJacobian>> rows,
        ReadOnlySpan<int> slots, IReadOnlyList<FreeMotion> motions, ReadOnlySpan<Matrix4x4> axes,
        int retries = 4)
    {
        if (retries < 0) throw new ArgumentOutOfRangeException(nameof(retries));
        if (streams[2].Rows.Count == 0) return [];
        var velocities = new SolverVelocities[slots.Length];
        for (int attempt = 0; ; attempt++)
        {
            if (attempt != 0) Visit(2,false);
            for (int j = 0; j < slots.Length; j++) velocities[j] = solver.States[slots[j]];
            frontier.Reload(velocities,motions,axes);
            foreach (int j in frontier.Pending) solver.States[slots[j]] = velocities[j];
            if (frontier.CheckCritical(duration,constraints,rows,velocities,null)) return [];
            if (attempt == retries) break;
        }
        List<ToiViolation> reports = [];
        frontier.CheckCritical(duration,constraints,rows,velocities,reports);
        return reports;
    }

    private void Visit(int index, bool incremental)
    {
        var stream = streams[index];
        int start = incremental ? stream.Cursor : 0;
        if (start == stream.Rows.Count) return;
        var rows = CollectionsMarshal.AsSpan(stream.Rows)[start..];
        // B8A4EF loads +A8 for *every* nonempty stream. The schema
        // cursor may advance, but the result pointer always starts at zero.
        var scratch = CollectionsMarshal.AsSpan(impulses);
        // A tangent block occupies three or four adjacent floats. Another
        // stream may use any of them as independent scalar impulses.
        if (packed.Length < rows.Length) packed = new AngularImpulse[rows.Length];
        int cursor = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            packed[i] = scratch[cursor++];
            if (rows[i].Friction is not { } f) continue;
            float y = scratch[cursor++].Total;
            float z = f.Spin.HasValue ? scratch[cursor++].Total : 0;
            packed[i] = packed[i] with { TangentAndSpin = new(y,z), Fraction = scratch[cursor++].Total };
        }
        solver.Microstep(rows,packed.AsSpan(0,rows.Length),1.4f);
        cursor = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var value = packed[i];
            scratch[cursor++] = new(value.Total);
            if (rows[i].Friction is not { } f) continue;
            scratch[cursor++] = new(value.TangentAndSpin.X);
            if (f.Spin.HasValue) scratch[cursor++] = new(value.TangentAndSpin.Y);
            scratch[cursor++] = new(value.Fraction);
        }
        AfterStream?.Invoke(index+3,incremental ? stream.Start : 0,solver.States,scratch);
        stream.Cursor = stream.Rows.Count;
        stream.Start = stream.Bytes;
    }
}
