using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Runtime MOVT +28 or RACE override +8. X is walk, Y is run.</summary>
public readonly record struct MovementSpeeds(Vector2 Left, Vector2 Right, Vector2 Forward, Vector2 Back,
    Vector2 Rotation, float MovingRunRotation);

/// <summary>One resolved Movement::TypeData. The last three fields always
/// come from the MOVT, even if the race replaces all eleven speed fields.</summary>
public sealed record MovementProfile(string? Name, MovementSpeeds Speeds, Vector3 Interpolation)
{
    public static readonly MovementProfile Empty = new(null, default, new(float.MaxValue));
}

/// <summary>Loaded NPC, high process present. Load is the resolved nonnegative
/// 6BDDA0 value. Mode is Actor +CC bits 5..7; Status is high process +2D8.</summary>
public readonly record struct MovementTypeInput(float Scale, float SpeedMult, float Load, int Mode,
    short Status, bool Blocked = false, bool HasMessageInterface = true);

public readonly record struct MovementTypeChange(MovementProfile Previous, MovementProfile Next);

/// <summary>BCF2A6 callback. Source is the triggering wrapper. Read is the
/// selected wrapper, or null if no lookup ran. A store need not send a message.</summary>
public readonly record struct MovementTypeVisit(int Source, int? Read, bool Stored, MovementTypeChange? Message,
    int? State = null);

/// <summary>6B2320 → 6B5240. Keep one instance per NPC, updating Input
/// before each manager pass. Names represent canonical interned keys.</summary>
public sealed class MovementTypeRuntime
{
    private readonly Dictionary<string, MovementProfile> types = new(StringComparer.Ordinal);
    public MovementProfile Current { get; private set; }
    public MovementTypeInput Input { get; set; }

    public MovementTypeRuntime(IEnumerable<MovementProfile> profiles, MovementTypeInput input,
        IEnumerable<(MovementProfile Type, MovementSpeeds Speeds)>? overrides = null, MovementProfile? initial = null)
    {
        Input = input;
        Current = initial ?? MovementProfile.Empty;
        var race = overrides?.ToArray() ?? [];
        foreach (var profile in profiles)
        {
            ArgumentException.ThrowIfNullOrEmpty(profile.Name);
            var resolved = profile;
            foreach (var entry in race)
                if (ReferenceEquals(entry.Type, profile))
                {
                    resolved = profile with { Speeds = entry.Speeds };
                    break;
                }
            types.Add(profile.Name, resolved);
        }
    }

    internal MovementTypeVisit Visit(int source, int selected, GraphBinding[] graphs)
    {
        if (Input.Blocked) return new(source, null, false, null);
        MovementProfile next = MovementProfile.Empty;
        int? read = null, sampled = null;
        if ((uint)selected < graphs.Length)
        {
            read = selected;
            var graph = graphs[selected];
            var words = graph.Player.GraphWords;
            int slot = words.IndexOf("iState");
            if (slot >= 0) sampled = words.Word(slot);
            if (sampled is int state && (uint)state < graph.MovementNames.Count && graph.MovementNames[state] is string name &&
                types.TryGetValue(name, out var type))
                next = type;
        }
        // 6B52EB compares only the fixed-string identity. In particular,
        // resampling SpeedMult alone does not replace the cached data.
        if (Current.Name == next.Name) return new(source, read, false, null, sampled);
        var previous = Current;
        Current = next.Name == null ? next : next with { Speeds = Adjust(next.Speeds, Input) };
        return new(source, read, true, Input.HasMessageInterface ? new(previous, Current) : null, sampled);
    }

    private static MovementSpeeds Adjust(MovementSpeeds speeds, MovementTypeInput input)
    {
        if (!float.IsFinite(input.Scale) || !float.IsFinite(input.SpeedMult) ||
            !(input.Load >= 0 && float.IsFinite(input.Load)) || (uint)input.Mode > 7)
            throw new ArgumentException("Invalid movement profile inputs.", nameof(input));
        float factor = MathF.Abs(input.SpeedMult) * .01f;
        if (factor == 0) factor = 1;
        float penalty = 1 - Math.Min(150, input.Load) / 150 * (input.Mode >= 3 ? .4f : .3f);
        Vector2 Pair(Vector2 pair)
        {
            if (input.Scale >= 0) pair *= input.Scale;
            pair *= factor;
            return new(pair.X, input.Status == 7 ? pair.X : Math.Max(pair.X, pair.Y * penalty));
        }
        return new(Pair(speeds.Left), Pair(speeds.Right), Pair(speeds.Forward), Pair(speeds.Back),
            input.Status == 7 ? new(speeds.Rotation.X) : speeds.Rotation, speeds.MovingRunRotation);
    }
}
