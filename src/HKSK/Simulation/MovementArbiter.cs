using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Movement handler or arbiter output. Angles are in radians,
/// speed in game units/s and angular rates in radians/s.</summary>
public readonly record struct MovementCommand(Vector3 Direction, float Speed, Vector3 AngularRate);

/// <summary>Unsynced, unmounted NPC, ordinary loaded actor branch of 67C380.</summary>
public readonly record struct NpcMotion(float Delta, MovementCommand Selected, Vector3 Angles, Vector3 Displacement)
{
    public ActorFrame Frame(float tiltDelta, bool refresh = true, bool quickSim = false) =>
        new(Delta, Displacement, Angles.Z, tiltDelta, Selected.Speed, refresh, quickSim);
}

/// <summary>1231980, a fixed registry with 7AADC0 initialisation. All persistent
/// transforms are row-vector matrices. Actor angles are supplied each frame;
/// the handler command precedes arbitration, not a desired world-space delta.</summary>
public sealed class MovementArbiter
{
    private readonly Matrix4x4[] agents;
    public ReadOnlySpan<Matrix4x4> Agents => agents;
    public Matrix4x4 Agent => agents.Length == 1 ? agents[0] :
        throw new InvalidOperationException("Expected one registered tweener.");
    public Matrix4x4 Handler { get; private set; } = Matrix4x4.Identity;
    public Matrix4x4 Combined { get; private set; } = Matrix4x4.Identity;
    public Vector3 AnimationVelocity { get; private set; }
    public float AnimationYawRate { get; private set; }

    public MovementArbiter(Vector3 position, Vector3 angles, int agentCount = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(agentCount);
        if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(angles.LengthSquared()))
            throw new InvalidDataException("Invalid actor transform.");
        // 1230DD0 -> 1232870 -> 7AADC0 keeps just the decomposed yaw.
        var yaw = AnimationMovement.Euler(AnimationTweener.Rotation(angles)).Z;
        var start = AnimationTweener.Rotation(new(0, 0, yaw));
        start.Translation = position;
        agents = new Matrix4x4[agentCount];
        Array.Fill(agents, start);
    }

    private static bool Small(Vector3 v) =>
        Math.Abs(v.X) < .0001f && Math.Abs(v.Y) < .0001f && Math.Abs(v.Z) < .0001f;

    private static Vector3 Rotate(Vector3 v, Matrix4x4 m) =>
        new(v.X*m.M11 + v.Y*m.M21 + v.Z*m.M31, v.X*m.M12 + v.Y*m.M22 + v.Z*m.M32,
            v.X*m.M13 + v.Y*m.M23 + v.Z*m.M33);

    // 3059A0 and 1231B23 round the products individually.
    private static Matrix4x4 Append(Matrix4x4 frame, Matrix4x4 delta)
    {
        var x = Rotate(new(delta.M11, delta.M12, delta.M13), frame);
        var y = Rotate(new(delta.M21, delta.M22, delta.M23), frame);
        var z = Rotate(new(delta.M31, delta.M32, delta.M33), frame);
        var t = Rotate(delta.Translation, frame) + frame.Translation;
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1);
    }

    private static Vector3 Forward(Vector3 direction)
    {
        var m = AnimationTweener.Rotation(direction);
        return new(m.M21, m.M22, m.M23);
    }

    // EDBDC0 returns [0,2pi]. 123244C folds it back with fmodf.
    private static float Heading(Vector3 v)
    {
        float yaw = v.Y == 0 ? (v.X > 0 ? MathF.PI / 2 : 4.71238899230957f)
            : (float)Math.Atan(v.X / v.Y) + (v.Y < 0 ? MathF.PI : 0);
        if (yaw < 0) yaw += MathF.Tau;
        return yaw > MathF.PI ? (yaw + MathF.PI) % MathF.Tau - MathF.PI : yaw;
    }

    /// <summary>Advance the same registry entry once. SuppressTranslation is
    /// the resolved 6B1580 gate (controller +31D and nonzero +314).</summary>
    public NpcMotion Step(float dt, Vector3 actorAngles, MovementCommand command, TweenedMotion animation,
        bool suppressTranslation = false) =>
        StepAgents(dt, actorAngles, command, [animation.Transform], suppressTranslation);

    /// <summary>Supply one rigid delta per active agent in registration order.
    /// With an empty registry 12327EF forwards all seven command fields.</summary>
    public NpcMotion StepAgents(float dt, Vector3 actorAngles, MovementCommand command,
        ReadOnlySpan<Matrix4x4> deltas, bool suppressTranslation = false)
    {
        if (deltas.Length != agents.Length)
            throw new InvalidDataException("Movement registry changed during playback.");
        if (!(dt > 0 && float.IsFinite(dt) && float.IsFinite(1 / dt)) ||
            !float.IsFinite(command.Speed) || !float.IsFinite(command.Direction.LengthSquared()) ||
            !float.IsFinite(command.AngularRate.LengthSquared()) || !float.IsFinite(actorAngles.LengthSquared()))
            throw new InvalidDataException("Invalid movement command or delta.");
        if (deltas.IsEmpty) return Publish(dt, actorAngles, command, suppressTranslation);

        Vector3 local = default, angles = default;
        for (int i = 0; i < agents.Length; i++)
        {
            var transform = deltas[i];
            if (transform.M44 != 1 || !float.IsFinite(transform.Translation.LengthSquared()) ||
                !float.IsFinite(transform.GetDeterminant()))
                throw new InvalidDataException("Invalid tweener transform.");
            local += Rotate(transform.Translation, Append(agents[i], Handler));
            transform.Translation = default;
            if (!transform.IsIdentity) angles += AnimationMovement.Euler(transform);
        }
        var displacement = Rotate(local, Matrix4x4.Transpose(AnimationTweener.Rotation(actorAngles)));
        // 12320D4 thresholds the sum, not each contribution.
        if (Small(angles)) angles = default;
        var turn = AnimationTweener.Rotation(angles);
        float inverse = 1 / dt;
        var velocity = Rotate(displacement, Matrix4x4.Transpose(turn)) * inverse;
        var input = (Small(command.Direction) ? Vector3.UnitY : Forward(command.Direction)) * command.Speed;
        velocity += Rotate(input, Matrix4x4.Transpose(Combined));
        float horizontal = velocity.X * velocity.X + velocity.Y * velocity.Y;
        float square = horizontal + velocity.Z * velocity.Z;
        if (!float.IsFinite(square)) throw new InvalidDataException("Invalid arbitration velocity.");
        var direction = command.Direction;
        float speed = 0;
        if (square > .0001f)
        {
            speed = MathF.Sqrt(square);
            float pitch = (float)Math.Acos(Math.Min(1, MathF.Sqrt(horizontal) * (1 / speed)));
            direction = new(velocity.Z > 0 ? -pitch : pitch, 0, Heading(velocity));
        }
        var selected = new MovementCommand(direction, speed, angles * inverse + command.AngularRate);
        var result = Publish(dt, actorAngles, selected, suppressTranslation);
        var step = AnimationTweener.Rotation(command.AngularRate * dt);
        step.Translation = input * dt;
        Handler = Append(Handler, step);
        if (!Small(displacement) || !turn.IsIdentity)
        {
            turn.Translation = displacement;
            Combined = Append(Combined, turn);
        }
        for (int i = 0; i < agents.Length; i++)
        {
            var rotation = deltas[i];
            rotation.Translation = default;
            if (!Small(deltas[i].Translation) || !rotation.IsIdentity)
                agents[i] = Append(agents[i], deltas[i]);
        }
        AnimationVelocity = displacement * inverse;
        AnimationYawRate = angles.Z / dt;
        return result;
    }

    private static NpcMotion Publish(float dt, Vector3 actorAngles, MovementCommand selected, bool suppressTranslation)
    {
        // 67C774 reconstructs a displacement even though the arbiter just
        // measured a velocity. 6B1580 may veto it after the speed store.
        var move = suppressTranslation ? default : Forward(selected.Direction) * (selected.Speed * dt);
        var change = selected.AngularRate * dt;
        float yaw = actorAngles.Z + change.Z;
        if (!(Math.Abs(yaw) <= 10000)) throw new NotSupportedException("Large actor yaw.");
        while (yaw < 0) yaw += MathF.Tau;
        while (yaw > MathF.Tau) yaw -= MathF.Tau;
        var final = new Vector3(Math.Clamp(actorAngles.X + change.X, -MathF.PI / 2, MathF.PI / 2),
            actorAngles.Y, yaw);

        return new(dt, selected, final, move);
    }
}
