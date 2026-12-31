using System.Numerics;
using HKSK.Engine;

namespace HKSK.Simulation;

/// <summary>Middle process +1B0, one stable wrapper and project name table.
/// BEC540/BEC3D0 cache slot addresses (including misses), not values.</summary>
public sealed class ActorGraphWords
{
    private readonly VariableSpace words;
    private readonly int capacity;
    private readonly Dictionary<string, bool> slots = new(StringComparer.Ordinal);
    public IEnumerable<string> CachedNames => slots.Keys;

    public ActorGraphWords(VariableSpace words, int capacity, bool cacheEnabled = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        this.words = words;
        this.capacity = capacity;
        CacheEnabled = cacheEnabled;
    }

    public bool CacheEnabled { get; set; }

    public int? Read(string name)
    {
        if (CacheEnabled)
        {
            if (capacity == 0) return null;
            if (slots.TryGetValue(name, out bool present))
                return present ? words.Word(name) : null;
            if (slots.Count < capacity) slots.Add(name, words.Has(name));
        }
        // A full cache falls back to direct lookup, as does a disabled cache.
        return words.Has(name) ? words.Word(name) : null;
    }
}

public enum MovementRoute { Bypass, Synced, MissingManager, Mover }

/// <summary>67C380 through Actor slot +640. SpeedOverride is the temporary
/// speed visible to the mover, before the final process stores.</summary>
public readonly record struct MovementSelection(MovementRoute Route, float? SpeedOverride, SyncedResult Output)
{
    public bool SetControllerBit12 => Route == MovementRoute.Bypass;
}

public static class NpcMovement
{
    /// <summary>2E6F30 → 3C65C0. Reference +98 is an unsigned percentage.
    /// Race is the base NPC's +158, independently of Actor +1F8 overrides.</summary>
    public static float ActorScale(ushort reference, float height, bool female, Vector2? raceHeights)
    {
        float race = raceHeights is { } pair ? (female ? pair.Y : pair.X) : 1;
        return (reference * .01f) * (race * height);
    }

    /// <summary>Loaded unmounted NPC without flight correction. The callback
    /// receives the process speed and returns the selected command after
    /// arbitration. Only the ordinary, manager-backed route calls it.</summary>
    public static MovementSelection Step(float dt, Vector3 angles, Vector2 tilt, MovementCommand process,
        SyncedMotion motion, ActorGraphWords? graph, bool hasManager, float actorScale,
        Func<float, MovementCommand> mover, NpcMovementState state = default, bool blocked = false,
        bool suppressTranslation = false, bool actorFlag4 = false, bool actorFlag31 = false)
    {
        state.Validate(allowKnockSix: true);
        if (!(dt > 0 && float.IsFinite(1 / dt)) || !float.IsFinite(dt) ||
            !float.IsFinite(angles.LengthSquared()) || !float.IsFinite(tilt.LengthSquared()))
            throw new InvalidDataException("Invalid actor movement.");

        MovementRoute route;
        float? speed = null;
        Vector3 move = default, change = default;
        if (state.Inhibited(actorFlag4, actorFlag31) || actorFlag4 || state.Knock == 6)
            route = MovementRoute.Bypass;
        else if ((graph?.Read("bIsSynced") ?? 0) != 0)
            return new(MovementRoute.Synced, null,
                motion.Step(dt, angles, tilt, process, state, blocked, suppressTranslation));
        else if (!hasManager)
            route = MovementRoute.MissingManager;
        else
        {
            route = MovementRoute.Mover;
            if ((graph?.Read("bSpeedSynced") ?? 0) != 0)
                speed = BitConverter.Int32BitsToSingle(graph!.Read("Speed") ?? 0) * actorScale;
            if (speed.HasValue && !float.IsFinite(speed.Value))
                throw new InvalidDataException("Invalid graph movement speed.");
            var selected = mover(speed ?? process.Speed);
            if (!float.IsFinite(selected.Direction.LengthSquared()) ||
                !float.IsFinite(selected.AngularRate.LengthSquared()) || !float.IsFinite(selected.Speed))
                throw new InvalidDataException("Invalid mover output.");
            // 67C70C skips both pitch writes for Fly 0/5. +C0 is not written.
            var d = selected.Direction;
            var w = selected.AngularRate;
            process = new(new(state.FullRotation ? d.X : process.Direction.X, d.Y, d.Z), selected.Speed,
                new(state.FullRotation ? w.X : process.AngularRate.X, process.AngularRate.Y, w.Z));
            move = MovementArbiter.Forward(d) * (selected.Speed * dt);
            change = w * dt;
        }
        return new(route, speed, motion.Finish(dt, angles, tilt, process, state, move, change, suppressTranslation));
    }
}
