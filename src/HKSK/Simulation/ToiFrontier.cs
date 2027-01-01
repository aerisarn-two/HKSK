using System.Numerics;
using HKX2;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>Island-local body slots. Supply links in collidable encounter order.</summary>
public readonly record struct ToiLink(int First, int Second, int Quality);

/// <summary>Master is the owning body slot. Supply constraints in master
/// storage order. Factor is dispatcher +2784 indexed by priority.</summary>
public readonly record struct ToiConstraint(int First, int Second, int Master, int Priority,
    float AllowedPenetration, float Factor);

/// <summary>One successful 10D8B10 wave. Prepare the new accumulators
/// and compile the constraints in the returned order before expanding.</summary>
public readonly record struct ToiWave(int[] Added, int[] Constraints);

/// <summary>10D9400 includes point and property pointers only for
/// contact constraints. A socket still has a report, without a point.</summary>
public readonly record struct ToiViolation(int Constraint, int? Point);

public delegate void ToiExpansionCheck(int constraint, ReadOnlySpan<float> speeds, int slot);

/// <summary>10D8B10 traversal state. Expansion adds Marked to the current
/// state, including Selected after a refused wave.</summary>
[Flags]
public enum ToiBodyState : byte
{
    None = 0, Sampled = 1, Prepared = 2, Marked = 4, Selected = 8, Processed = 16
}

/// <summary>One 10D7A70 affected-body traversal. Use stable member,
/// link and constraint indices. This is the traversal only: the caller
/// services narrowphase, storage, compilation and solver passes.</summary>
public sealed class ToiFrontier
{
    private readonly MotionType[] types;
    private readonly ToiBodyState[] flags;
    private readonly uint[] ids;
    private readonly int minimum;
    private readonly List<int> pending = [], order = [];
    public ReadOnlySpan<ToiBodyState> Flags => flags;
    public IReadOnlyList<int> Pending => pending;
    public IReadOnlyList<int> Order => order;
    public int Boundary { get; private set; }
    public ToiExpansionCheck? AfterCheck { get; init; }

    public ToiFrontier(ReadOnlySpan<MotionType> kinds, ReadOnlySpan<uint> entityIds, ReadOnlySpan<int> prepared,
        int minimumPriority = 3)
    {
        types = kinds.ToArray();
        ids = entityIds.ToArray();
        flags = new ToiBodyState[types.Length];
        minimum = minimumPriority;
        if (types.Length != ids.Length || types.Any(t => t is not (MOTION_BOX_INERTIA or MOTION_KEYFRAMED or MOTION_FIXED)) ||
            ids.Distinct().Count() != ids.Length || minimum is < 3 or > 6)
            throw new NotSupportedException("Expected distinct entity IDs and type 3/4/5 TOI bodies.");
        foreach (int i in prepared)
        {
            if (flags[i] != ToiBodyState.None || types[i] == MOTION_FIXED)
                throw new ArgumentException("Expected distinct moving endpoints.");
            flags[i] = ToiBodyState.Prepared;
            if (types[i] == MOTION_BOX_INERTIA) pending.Add(i);
        }
    }

    private void Promote(int i)
    {
        (order[i],order[Boundary]) = (order[Boundary],order[i]);
        Boundary++;
    }

    /// <summary>Sample receives a body slot. Query receives the gathered
    /// link indices and may update constraints before the master walk.</summary>
    public ToiWave Gather(ReadOnlySpan<int> selected, IReadOnlyList<ToiLink> links,
        IReadOnlyList<ToiConstraint> constraints, Action<int> sample, Action<IReadOnlyList<int>> query) =>
        Gather(selected,links,constraints,sample,query,null,Boundary);

    internal ToiWave Gather(ReadOnlySpan<int> selected, IReadOnlyList<ToiLink> links,
        IReadOnlyList<ToiConstraint> constraints, Action<int> sample, Action<IReadOnlyList<int>> query,
        Func<ToiWave,bool>? accept, int previousBoundary)
    {
        List<int> agents = [], added = [], collected = [];
        void Sample(int j)
        {
            if (flags[j] != ToiBodyState.None) return;
            flags[j] = ToiBodyState.Sampled;
            sample(j);
        }
        foreach (int i in selected)
        {
            if (types[i] != MOTION_BOX_INERTIA ||
                flags[i] >= ToiBodyState.Selected && flags[i] != (ToiBodyState.Selected | ToiBodyState.Marked))
                throw new ArgumentException("Expected new dynamic selections.");
            Sample(i);
            flags[i] = ToiBodyState.Selected;
            for (int k = 0; k < links.Count; k++)
            {
                var link = links[k];
                if (link.Quality < minimum || link.First != i && link.Second != i) continue;
                int j = link.First == i ? link.Second : link.First;
                if (types[j] != MOTION_FIXED)
                {
                    if (flags[j] >= ToiBodyState.Selected) continue;
                    Sample(j);
                }
                agents.Add(k);
            }
        }
        query(agents);
        foreach (int i in selected)
        {
            flags[i] = ToiBodyState.Processed;
            void Visit(int k)
            {
                var c = constraints[k];
                int j = c.First == i ? c.Second : c.First;
                if (c.Priority < minimum || types[j] != MOTION_FIXED && flags[j] == ToiBodyState.Processed) return;
                collected.Add(k);
                if (types[j] == MOTION_FIXED || flags[j] >= ToiBodyState.Prepared) return;
                added.Add(j);
                Sample(j);
                flags[j] = ToiBodyState.Prepared;
            }
            for (int k = 0; k < constraints.Count; k++)
                if (constraints[k].Master == i) Visit(k);
            int first = collected.Count, body = added.Count;
            for (int k = 0; k < constraints.Count; k++)
            {
                var c = constraints[k];
                if (c.Master != i && (c.First == i || c.Second == i)) Visit(k);
            }
            // Only the suffix appended by this body's slave list is
            // sorted. Equal owners compare by the master entry address.
            collected.Sort(first,collected.Count-first,Comparer<int>.Create((a,b) =>
            {
                int cmp = ids[constraints[a].Master].CompareTo(ids[constraints[b].Master]);
                return cmp != 0 ? cmp : a.CompareTo(b);
            }));
            added.Sort(body,added.Count-body,Comparer<int>.Create((a,b) => ids[a].CompareTo(ids[b])));
        }
        var wave = new ToiWave(added.ToArray(),collected.ToArray());
        if (accept != null && !accept(wave))
        {
            // 10D80A7 rolls back the cursor, but not the entry swaps.
            // A rejected selection (8) can be marked again (12).
            foreach (int i in selected) flags[i] = ToiBodyState.Selected;
            foreach (int i in added) flags[i] = ToiBodyState.Sampled;
            Boundary = previousBoundary;
            return wave;
        }
        for (int i = 0; i < pending.Count; i++)
            if (flags[pending[i]] == ToiBodyState.Processed)
            {
                pending[i] = pending[^1];
                pending.RemoveAt(pending.Count-1);
                i--;
            }
        foreach (int j in added) if (types[j] == MOTION_BOX_INERTIA) pending.Add(j);
        int start = order.Count;
        order.AddRange(collected);
        // 10D9100, 10D91B0: swaps, not a stable partition.
        for (int i = start; i < order.Count; i++)
        {
            var c = constraints[order[i]];
            if (types[c.First] != MOTION_BOX_INERTIA || types[c.Second] != MOTION_BOX_INERTIA) Promote(i);
        }
        for (int i = Boundary; i < order.Count; i++)
        {
            var c = constraints[order[i]];
            if (flags[c.First] == ToiBodyState.Processed && flags[c.Second] == ToiBodyState.Processed) Promote(i);
        }
        return wave;
    }

    /// <summary>10D8690 temporarily substitutes swept velocities for
    /// pending bodies, including the unrotated angular delta. The live
    /// solver state is unchanged on return. Rows exclude angular and
    /// friction schemas; paired normals supply two linear rows.</summary>
    public int[] Expand(float duration, IReadOnlyList<ToiConstraint> constraints,
        Func<int,IReadOnlyList<LinearJacobian>> rows, ReadOnlySpan<SolverVelocities> solved,
        IReadOnlyList<FreeMotion> motions)
    {
        var velocities = solved.ToArray();
        foreach (int j in pending)
        {
            var m = motions[j];
            var s = m.Frame.Sweep ?? throw new ArgumentException("Missing candidate sweep.");
            velocities[j] = velocities[j] with { Linear = (s.End-s.Start)*s.InverseDelta,
                Angular = m.Delta.AsVector3()*s.InverseDelta };
        }
        List<int> next = [];
        Span<float> speeds = stackalloc float[256];
        for (int i = Boundary; i < order.Count; i++)
        {
            int k = order[i];
            var c = constraints[k];
            if (c.Priority < minimum) continue;
            int j = flags[c.First] == ToiBodyState.Processed ? c.Second : c.First;
            if ((flags[j]&ToiBodyState.Marked) == 0)
            {
                int slot = Project(k,c,rows(k),velocities,duration,speeds);
                if (slot < 0) continue;
                flags[j] |= ToiBodyState.Marked;
                next.Add(j);
            }
            Promote(i);
        }
        return next.ToArray();
    }

    private int Project(int k, ToiConstraint c, IReadOnlyList<LinearJacobian> block,
        ReadOnlySpan<SolverVelocities> velocities, float duration, Span<float> speeds)
    {
        if (block.Count > speeds.Length) throw new NotSupportedException("Oversized TOI projection block.");
        var values = speeds[..block.Count];
        for (int r = 0; r < values.Length; r++)
            values[r] = block[r].ToiSpeed(velocities[c.First],velocities[c.Second]);
        int slot = Violation(values,duration,c.Factor*c.AllowedPenetration);
        AfterCheck?.Invoke(k,values,slot);
        return slot;
    }

    // 10D93CC stops at the first failure unless a report list was supplied.
    internal bool CheckCritical(float duration, IReadOnlyList<ToiConstraint> constraints,
        Func<int,IReadOnlyList<LinearJacobian>> rows, ReadOnlySpan<SolverVelocities> velocities,
        List<ToiViolation>? reports)
    {
        Span<float> speeds = stackalloc float[256];
        foreach (int k in order)
        {
            var c = constraints[k];
            if (c.Priority != 5) continue;
            var block = rows(k);
            int slot = Project(k,c,block,velocities,duration,speeds);
            if (slot < 0) continue;
            if (reports == null) return false;
            reports.Add(new(k,block[slot].Opcode >= 17 ? slot : null));
        }
        return true;
    }

    internal static int Violation(ReadOnlySpan<float> speeds, float duration, float worst)
    {
        int slot = -1;
        for (int i = 0; i < speeds.Length; i++)
        {
            float distance = Math.Abs(speeds[i])*duration;
            if (distance > worst) (worst,slot) = (distance,i);
        }
        return slot;
    }

    /// <summary>10D9270 reloads only pending velocities before a
    /// critical check. Supply the saved accumulator axes in body order.</summary>
    public void Reload(Span<SolverVelocities> states, IReadOnlyList<FreeMotion> motions,
        ReadOnlySpan<Matrix4x4> axes)
    {
        foreach (int j in pending)
            states[j] = states[j] with { Linear = motions[j].Linear,
                Angular = MovementArbiter.Rotate(motions[j].Angular,axes[j]) };
    }
}
