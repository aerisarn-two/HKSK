namespace HKSK.Simulation;

/// <summary>One active Jacobian with its two accumulator indices.
/// Slot zero is the fixed accumulator. Runtime skips have no row.</summary>
public readonly record struct JointRow
{
    public int First { get; }
    public int Second { get; }
    public AngularJacobian Angular { get; }
    public LinearJacobian Linear { get; }
    public ContactFriction? Friction { get; }
    public RollingFriction? Rolling { get; }
    /// <summary>Only present on the first row of a two-point block.</summary>
    public float? Coupling { get; internal init; }
    public bool IsLinear => Linear.Opcode != 0;
    public byte Opcode => Rolling != null ? (byte)25 : Friction?.Opcode ?? (IsLinear ? Linear.Opcode : Angular.Opcode);

    public JointRow(int first, int second, AngularJacobian row) =>
        (First, Second, Angular) = (first, second, row);
    public JointRow(int first, int second, LinearJacobian row) =>
        (First, Second, Linear) = (first, second, row);
    public JointRow(int first, int second, ContactFriction block) =>
        (First, Second, Friction) = (first, second, block);
    public JointRow(int first, int second, RollingFriction block) =>
        (First, Second, Rolling) = (first, second, block);

    public AngularResult Export(AngularImpulse impulse, SolverVelocities[] states, float duration,
        int steps, float exportScale, bool? firstInStream = null, ulong? properties = null)
    {
        if (Friction != null || Rolling != null) throw new InvalidOperationException("Export friction through the manifold history.");
        return IsLinear
            ? Linear.Export(impulse.Total, states[First], states[Second], duration, steps, exportScale, firstInStream, properties)
            : Angular.Export(impulse, states[First], states[Second], duration, steps);
    }
}

/// <summary>One C12E20 solve. Supply prepared accumulators including
/// fixed slot zero and damping in slot order. Preserve scratch across
/// microsteps. The final velocities feed both Export and WriteBack.</summary>
public sealed class SolverIsland
{
    private readonly VelocityAccumulator[] bodies;
    private readonly SolverDamping[] damping;
    private readonly SolverIteration loop;
    public SolverVelocities[] States { get; }
    public System.Numerics.Quaternion[] Orientations { get; }
    public int Iteration { get; private set; }
    public int Pass { get; private set; }

    public SolverIsland(SolverIteration loop, VelocityAccumulator[] bodies, SolverDamping[] damping)
    {
        if (bodies.Length == 0 || bodies[0] != VelocityAccumulator.Fixed || bodies.Length != damping.Length)
            throw new ArgumentException("Expected accumulators and damping including fixed slot zero.");
        (this.bodies, this.damping, this.loop) = (bodies, damping, loop);
        States = new SolverVelocities[bodies.Length];
        Orientations = new System.Numerics.Quaternion[bodies.Length];
        for (int i = 0; i < States.Length; i++) States[i] = loop.Begin(bodies[i], out Orientations[i]);
    }

    /// <summary>B88D70, for already resolved lists with no callbacks.
    /// Preserve encounter order among equal owners and deferred entries.</summary>
    public static IEnumerable<T> Order<T>(IEnumerable<T> entries, Func<T, int> owner, Func<T, int> priority) =>
        entries.OrderBy(item => priority(item) >= 4).ThenBy(owner);

    public void Microstep(ReadOnlySpan<JointRow> rows, Span<AngularImpulse> scratch, float velocityDamping)
    {
        if (Iteration >= loop.Steps) throw new InvalidOperationException("Solve already finished.");
        if (rows.Length != scratch.Length) throw new ArgumentException("Expected one scratch entry per active row.");
        for (int j = 0; j < rows.Length; j++)
        {
            ref readonly var row = ref rows[j];
            int a = row.First, b = row.Second;
            if (a == b) throw new NotSupportedException("A joint must connect distinct accumulators.");
            var ia = bodies[a].Inverse;
            var ib = bodies[b].Inverse;
            if (row.Rolling is { } rolling)
            {
                scratch[j] = rolling.Apply(ref States[a], ref States[b], ia, ib, scratch[j]);
                continue;
            }
            if (row.Friction is { } friction)
            {
                scratch[j] = friction.Apply(ref States[a], ref States[b], ia, ib, scratch[j]);
                continue;
            }
            if (row.Opcode == 21)
            {
                if (row.Coupling is not { } cross || j+1 == rows.Length || rows[j+1].Opcode != 21 ||
                    rows[j+1].Coupling != null || rows[j+1].First != a || rows[j+1].Second != b)
                    throw new ArgumentException("Expected adjacent rows from the same contact pair.");
                var pair = new ContactPair(row.Linear, rows[j+1].Linear, cross);
                pair.Apply(ref States[a], ref States[b], ia, ib, ref scratch[j], ref scratch[j+1]);
                j++;
                continue;
            }
            scratch[j] = row.IsLinear
                ? new(row.Linear.Apply(ref States[a], ref States[b], ia, ib, scratch[j].Total))
                : row.Angular.Apply(ref States[a], ref States[b], ia, ib, scratch[j], Pass == 0,
                    velocityDamping, loop.InverseScale);
        }
        Pass++;
    }

    public void EndIteration()
    {
        if (Iteration >= loop.Steps) throw new InvalidOperationException("Solve already finished.");
        for (int i = 0; i < States.Length; i++) States[i] = loop.End(bodies[i], damping[i], Iteration, States[i]);
        Iteration++;
        Pass = 0;
    }
}
