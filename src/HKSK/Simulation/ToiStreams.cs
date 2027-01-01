using System.Numerics;
using System.Runtime.InteropServices;

namespace HKSK.Simulation;

/// <summary>After C1AB60. Start is the byte offset in the priority
/// stream. Impulses covers the allocated prefix of the shared scratch.</summary>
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
    public ToiStreamPass? AfterStream { get; init; }

    /// <summary>Append one constraint header and its socket or contact
    /// rows. Use accumulator indices, including fixed slot zero.</summary>
    public void Append(int priority, ReadOnlySpan<JointRow> rows)
    {
        if (priority is < 3 or > 5 || rows.IsEmpty) throw new ArgumentException("Expected a priority 3–5 constraint.");
        var stream = streams[priority-3];
        int bytes = 32;
        var first = rows[0];
        if (first.First == first.Second || (uint)first.First >= solver.States.Length ||
            (uint)first.Second >= solver.States.Length) throw new ArgumentException("Invalid TOI body slots.");
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.First != first.First || row.Second != first.Second)
                throw new ArgumentException("All rows must use the constraint's accumulators.");
            if (row.Opcode is 5 or 6 or 17 or 19) bytes += 48;
            else if (row.Opcode == 21 && row.Coupling.HasValue && i+1 < rows.Length &&
                rows[i+1].Opcode == 21 && !rows[i+1].Coupling.HasValue &&
                rows[i+1].First == row.First && rows[i+1].Second == row.Second)
            {
                bytes += 112;
                i++;
            }
            else throw new NotSupportedException("Expected linear TOI rows and complete coupled pairs.");
        }
        stream.Bytes += bytes;
        foreach (var row in rows)
        {
            stream.Rows.Add(row);
            impulses.Add(default);
        }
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
        solver.Microstep(rows,scratch[..rows.Length],1.4f);
        AfterStream?.Invoke(index+3,incremental ? stream.Start : 0,solver.States,scratch);
        stream.Cursor = stream.Rows.Count;
        stream.Start = stream.Bytes;
    }
}
