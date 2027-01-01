using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Actor +C8 fields used by the unmounted NPC movement path, with
/// no mounted interaction, special yaw storage or registered flight correction.</summary>
public readonly record struct NpcMovementState(int SitSleep = 0, int Fly = 0, int Life = 0, int Knock = 0)
{
    internal bool FullRotation => Fly is not (0 or 5);

    // 687C20, including Actor slot +4C8 (6879A0 with DL=1).
    internal bool Inhibited(bool actorFlag4, bool actorFlag31) =>
        actorFlag31 || (!actorFlag4 && Life is 1 or 2 or 5) || Knock is not (0 or 6) || Life == 3;

    internal void Validate(bool allowKnockSix = false)
    {
        if (SitSleep is < 0 or > 8 || Fly is < 0 or > 6 || Life is < 0 or > 8 ||
            Knock is < 0 or > 7 || (Knock == 6 && !allowKnockSix))
            throw new NotSupportedException("Unsupported NPC movement state.");
    }

    // 6740B0 receives an absolute angle, including on the post-controller path.
    internal float SetYaw(float previous, float yaw)
    {
        if (Knock != 0 || !(Life is 0 or 4 or 7 or 8 || Life == 6 && SitSleep != 0)) return previous;
        if (!(Math.Abs(yaw) <= 10000)) throw new NotSupportedException("Large actor yaw.");
        while (yaw < 0) yaw += MathF.Tau;
        while (yaw > MathF.Tau) yaw -= MathF.Tau;
        return yaw;
    }

    // 67CE22, 67CF2E. Controller tilt consumes X/Y instead
    // of applying or even clamping the actor pitch on this update.
    internal Vector3 Turn(Vector3 angles, Vector3 delta, bool controllerTilt)
    {
        float yaw = SetYaw(angles.Z, angles.Z + delta.Z);
        float max = SitSleep is >= 1 and <= 4 ? 40 * .01745329238474369f : MathF.PI / 2;
        return new(controllerTilt ? angles.X : Math.Clamp(angles.X + delta.X, -MathF.PI / 2, max), angles.Y, yaw);
    }

    internal Vector3 Move(Vector3 displacement, float pitch)
    {
        if (SitSleep == 0) return displacement;
        var (sin, cos) = AnimationTweener.SinCos(pitch);
        return new(displacement.X, displacement.Y * cos + displacement.Z * sin,
            displacement.Z * cos - displacement.Y * sin);
    }
}

/// <summary>67D142. Process is the middle-process record; it is not a
/// handler command to integrate. Tilt contains controller pitch and roll.</summary>
public readonly record struct SyncedResult(SyncedMotion Next, MovementCommand Process,
    Vector3 Angles, Vector2 Tilt, Vector3 Displacement, float Delta)
{
    public ActorFrame Frame(float tiltDelta, bool refresh = true, bool quickSim = false) =>
        new(Delta, Displacement, Angles.Z, tiltDelta, Process.Speed, refresh, quickSim);
}

/// <summary>High-process +418/+424 and controller +218 bit 6. Deliver
/// BSTransformDeltaEvent separately from each bIsSynced movement update.</summary>
public readonly record struct SyncedMotion(Vector3 Translation, Vector3 Rotation, bool TiltPending = false)
{
    /// <summary>Receive the manager's transform publications in wrapper order.
    /// Transform subscriptions are separate from animation event selection.
    /// A reused output still publishes; an unsubscribed wrapper does not
    /// overwrite the actor's previously stored motion.</summary>
    public SyncedMotion Receive(ManagerFrame frame, ReadOnlySpan<bool> sources, Vector3 actorAngles,
        NpcMovementState state = default, bool noSim = false, bool blocked = false)
    {
        if (sources.Length != frame.Publications.Length)
            throw new ArgumentException("Supply one transform subscription per graph.", nameof(sources));
        var result = this;
        for (int i = 0; i < sources.Length; i++)
            if (sources[i] && frame.Publications[i].Output is { } output)
                result = result.Receive(output.World.Event, actorAngles, state, noSim, blocked);
        return result;
    }

    /// <summary>6B1AB0. Supply a row-vector event transform with translation
    /// in game units. Blocked is the process +137 gate at delivery time.</summary>
    public SyncedMotion Receive(Matrix4x4 transform, Vector3 actorAngles,
        NpcMovementState state = default, bool noSim = false, bool blocked = false)
    {
        if (blocked) return this;
        state.Validate(allowKnockSix: true);
        ProxyStep.CheckFrame(transform);
        if (!float.IsFinite(actorAngles.LengthSquared()))
            throw new InvalidDataException("Invalid actor or transform event.");
        var basis = state.FullRotation
            ? Matrix4x4.Transpose(AnimationTweener.Rotation(actorAngles))
            : AnimationTweener.Rotation(new(0, 0, -actorAngles.Z));
        var translation = MovementArbiter.Rotate(transform.Translation, basis);
        var angles = AnimationMovement.Euler(transform);
        // Only the full-orientation branch reloads XMM10 at 6B1C25.
        if (!noSim) angles = new(state.FullRotation ? angles.X : 0, Rotation.Y, angles.Z);
        return new(translation, angles, TiltPending || noSim);
    }

    /// <summary>67C7F6. Reads the stored delta again even if there was no
    /// event this frame. Only the controller tilt request is consumed.</summary>
    public SyncedResult Step(float dt, Vector3 actorAngles, Vector2 tilt, MovementCommand process,
        NpcMovementState state = default, bool blocked = false, bool suppressTranslation = false)
    {
        state.Validate();
        if (!(dt > 0 && float.IsFinite(dt) && float.IsFinite(1 / dt)) ||
            !float.IsFinite(actorAngles.LengthSquared()) || !float.IsFinite(tilt.LengthSquared()) ||
            !float.IsFinite(Translation.LengthSquared()) || !float.IsFinite(Rotation.LengthSquared()))
            throw new InvalidDataException("Invalid synchronized movement.");
        Vector3 move = default, change = default;
        if (!blocked)
        {
            move = Translation;
            change = Rotation;
            float inverse = 1 / dt;
            float length = MathF.Sqrt(RagdollMapper.Dot(move, move));
            if (length <= 1e-6f) length = 0;
            var n = length == 0 ? default : move * (1 / length);
            // 120E51D/120E5C6 subtract from the forward basis. Unary
            // negation would write -0 to the next graph's Pitch word.
            float heading = 0f - (float)Math.Atan2(n.X, n.Y);
            float pitch = 0f - (float)Math.Atan2(n.Z, MathF.Sqrt(n.X*n.X + n.Y*n.Y));
            process = new(new(pitch, 0, heading), length * inverse,
                new(change.X * inverse, process.AngularRate.Y, change.Z * inverse));
        }
        return Finish(dt, actorAngles, tilt, process, state, move, change, suppressTranslation);
    }

    internal SyncedResult Finish(float dt, Vector3 actorAngles, Vector2 tilt, MovementCommand process,
        NpcMovementState state, Vector3 move, Vector3 change, bool suppressTranslation)
    {
        if (TiltPending) tilt += new Vector2(change.X, change.Y);
        var angles = state.Turn(actorAngles, change, TiltPending);
        var displacement = suppressTranslation ? default : state.Move(move, angles.X);
        return new(this with { TiltPending = false }, process, angles, tilt, displacement, dt);
    }
}
