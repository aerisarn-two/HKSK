namespace HKSK.Simulation;

/// <summary>41EF20: equipped WEAP type, weapon data speed, and actor value
/// 85 (right) or 132 (left). A missing weapon is represented by null.</summary>
public readonly record struct ChannelWeapon(byte Type, float Speed, float ActorValue)
{
    internal float Multiplier()
    {
        float factor = ActorValue > .001f ? ActorValue : 1;
        if (Type is 5 or 6) factor *= 1.5f;
        return factor * Speed;
    }
}

/// <summary>Process is the middle-process record, not the mover command.
/// TimeScale is the resolved NPC timer multiplier at 8083D0.</summary>
public readonly record struct ActorChannelInput(MovementCommand Process, float TargetSpeed, float GlobalDelta,
    float TimeScale = 1, bool WantBlock = false, bool HeadTracking = false,
    ChannelWeapon? Right = null, ChannelWeapon? Left = null, bool Freeze = false, bool InhibitStop = false);

/// <summary>Raw movement samples retained at channel +20. Speed is in
/// process units, direction in turns and turn delta in degrees/s.</summary>
public readonly record struct ChannelHistory(float Speed, float Direction, float TurnDelta);

public readonly record struct GraphChannel(string Name, int Word);

/// <summary>Actions are ordered high-process +400 queue entries, not graph events.</summary>
public sealed record ChannelFrame(GraphChannel[] Channels, int[] Actions, ChannelHistory History);

/// <summary>BC0680, NPC channels in registration order. Preserve this
/// instance between samples, including frames reusing a predicted pose.</summary>
public sealed class ActorChannels
{
    private static readonly string[] Names = ["Speed", "TargetSpeed", "Pitch", "Roll", "Direction",
        "TurnDelta", "PitchDelta", "weaponSpeedMult", "leftWeaponSpeedMult", "iWantBlock",
        "bHeadTracking", "TimeDelta"];
    private readonly string[] order;
    public float Scale { get; }
    public ReadOnlySpan<string> Registered => order;
    public ChannelHistory History { get; private set; }

    public ActorChannels(float scale = 1, ChannelHistory initial = default, IEnumerable<string>? registered = null)
    {
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale));
        Scale = scale;
        History = initial;
        order = registered?.ToArray() ?? Names;
        if (order.Distinct().Count() != order.Length || order.Except(Names).Any())
            throw new NotSupportedException("Expected distinct Actor channels.");
    }

    // BC0B20 initializes the union of exposed channels via the actor's
    // attachment. A different wrapper can be the sole reason to bind.
    internal static ActorChannels Bind(GraphBinding[] graphs, ActorGraphWords? attached,
        float actorScale, IEnumerable<string>? offered)
    {
        string[] bound = (offered ?? Names).Where(name =>
            graphs.Any(g => g.Player.GraphWords.IndexOf(name) >= 0)).ToArray();
        ChannelHistory initial = default;
        float scale = 1;
        foreach (string name in bound)
        {
            if (name is not ("Speed" or "Direction" or "TurnDelta")) continue;
            float value = BitConverter.Int32BitsToSingle(attached?.Read(name) ?? 0);
            if (name == "Speed")
            {
                initial = initial with { Speed = value };
                scale = actorScale < 1.1920928955078125e-7f ? 1 : actorScale;
            }
            else if (name == "Direction") initial = initial with { Direction = value };
            else initial = initial with { TurnDelta = value };
        }
        return new(scale, initial, bound);
    }

    private static float Turns(float yaw)
    {
        if (yaw > MathF.Tau) yaw %= MathF.Tau;
        else if (yaw < 0) yaw = yaw % MathF.Tau + MathF.Tau;
        return yaw * .15915493667125702f;
    }

    /// <summary>Names in the manager's +28 list still produce output,
    /// but do not update history or enqueue threshold actions.</summary>
    public ChannelFrame Sample(ActorChannelInput input, IReadOnlySet<string>? suppressed = null)
    {
        const float degrees = 57.2957763671875f, radians = .01745329238474369f;
        var (speed, direction, turn) = History;
        var p = input.Process;
        List<int> actions = [];
        float Speed(bool commit)
        {
            if (input.Freeze) return speed / Scale;
            if (commit)
            {
                if (speed < 5 && p.Speed >= 5) actions.Add((int)ChannelAction.MoveStart);
                if (speed >= 5 && p.Speed < 5 && !input.InhibitStop) actions.Add((int)ChannelAction.MoveStop);
                speed = p.Speed;
            }
            return p.Speed / Scale;
        }
        float Direction(bool commit)
        {
            if (input.Freeze) return direction;
            float next = Turns(p.Direction.Z);
            if (commit)
            {
                static bool Forward(float v) => v < .25f || v >= .75f;
                static bool Right(float v) => v > 0 && v <= .5f;
                if (Forward(direction) != Forward(next))
                    actions.Add((int)(Forward(next) ? ChannelAction.MoveForward : ChannelAction.MoveBackward));
                if (Right(direction) != Right(next))
                    actions.Add((int)(Right(next) ? ChannelAction.StrafeRight : ChannelAction.StrafeLeft));
                direction = next;
            }
            return next;
        }
        float Turn(bool commit)
        {
            if (input.Freeze) return turn;
            float next = p.AngularRate.Z * -degrees;
            if (commit)
            {
                bool was = Math.Abs(turn) * radians >= radians;
                bool now = Math.Abs(next) * radians >= radians;
                if (was != now) actions.Add((int)(!now ? ChannelAction.TurnStop :
                    next > 0 ? ChannelAction.TurnLeft : ChannelAction.TurnRight));
                turn = next;
            }
            return next;
        }
        static int Real(float value) => float.IsFinite(value) ? BitConverter.SingleToInt32Bits(value)
            : throw new InvalidDataException("Nonfinite actor channel.");
        GraphChannel[] output = new GraphChannel[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            string name = order[i];
            bool commit = suppressed?.Contains(name) != true;
            int word = name switch
            {
                "Speed" => Real(Speed(commit)),
                "TargetSpeed" => Real(input.TargetSpeed),
                "Direction" => Real(Direction(commit)),
                "Pitch" => Real(p.Direction.X * degrees),
                "Roll" => Real(p.Direction.Y * degrees),
                "TurnDelta" => Real(Turn(commit)),
                "PitchDelta" => Real(p.AngularRate.X * degrees),
                "weaponSpeedMult" => Real(input.Right?.Multiplier() ?? 1),
                "leftWeaponSpeedMult" => Real(input.Left?.Multiplier() ?? 1),
                "iWantBlock" => input.WantBlock ? 1 : 0,
                "bHeadTracking" => input.HeadTracking ? 1 : 0,
                "TimeDelta" => Real(input.GlobalDelta * input.TimeScale),
                _ => throw new InvalidOperationException()
            };
            output[i] = new(name, word);
        }
        History = new(speed, direction, turn);
        return new(output, actions.ToArray(), History);
    }
}
