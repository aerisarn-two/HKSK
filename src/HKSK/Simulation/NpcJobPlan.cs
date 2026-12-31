namespace HKSK.Simulation;

/// <summary>Actor +10 and +E8 flags, process +137, resolved slot +380,
/// scene parent +30 and cell +44/+10. Null CellState means no cell.</summary>
public readonly record struct NpcJobActor(uint FormFlags, uint ActorFlags, bool HasProcess, bool Blocked,
    bool HasRoot, bool HasParent, byte? CellState, uint CellFlags)
{
    internal bool Animate => (ActorFlags & 0x202) == 2 && (FormFlags & 0x200820) == 0 &&
        HasProcess && HasRoot && HasParent && CellState == 7;
}

/// <summary>319330: mode +58, nonempty string +28, pointer +A0, factor +6C.</summary>
public readonly record struct NpcTimeEffect(int Mode, bool Named, bool Linked, float Factor);

/// <summary>Global delta +3275608, time ratio +20CCACC / +20CCAC8 and
/// timer +20/+98/+30. Mode four scales movement only for the target,
/// but the animation worker always calls 8083D0.</summary>
public readonly record struct NpcJobTimer(float GlobalDelta, float Numerator = 1, float Denominator = 1,
    int Mode = 0, uint? Target = null, NpcTimeEffect? Effect = null, float Fallback = 1)
{
    public float TimeScale
    {
        get
        {
            float factor = 1;
            if (Mode == 4 && (Effect is not { } e || e.Mode != 3 && (!e.Named || e.Linked)))
                factor = Effect is { Factor: > 0 } active ? active.Factor : Fallback;
            return (Numerator / Denominator) * factor;
        }
    }

    public float AnimationDelta => GlobalDelta * TimeScale;
}

public enum NpcJobKind { Movement, Animation, Cell }

/// <summary>One submitted worker. Null Delta skips 67C380 or denotes
/// the separate 675E50 callback. Reset marks the high-process +1FC
/// write even when the movement worker does not call 67C380.</summary>
public readonly record struct NpcJob(uint Handle, NpcJobKind Kind, float? Delta, bool Reset = false);

/// <summary>Serial dispatch order of Main prepare render, excluding the
/// player. Supply stable handle resolutions and process-list +1E5/+1E6.
/// Duplicates are retained. The cell job only describes dispatch.</summary>
public static class NpcJobPlan
{
    /// <summary>Replay one complete serial plan. 6E5280 clears the shared
    /// foot database once between groups, even with no movement or animation
    /// jobs. Pass registry.ClearHits when using registered scene casters.</summary>
    public static void Dispatch(ReadOnlySpan<NpcJob> jobs, Action<NpcJob> run, Action clearFootHits)
    {
        int i = 0;
        while (i < jobs.Length && jobs[i].Kind == NpcJobKind.Movement) run(jobs[i++]);
        clearFootHits();
        for (; i < jobs.Length; i++) run(jobs[i]);
    }

    public static NpcJob[] Build(ReadOnlySpan<uint> handles, IReadOnlyDictionary<uint, NpcJobActor> actors,
        NpcJobTimer timer, bool movement = true, bool animation = true)
    {
        float delta = timer.AnimationDelta;
        if (!(timer.GlobalDelta >= 0 && float.IsFinite(timer.GlobalDelta) &&
              delta >= 0 && float.IsFinite(delta)))
            throw new InvalidDataException("Invalid NPC timer.");
        List<NpcJob> jobs = [];
        // 6E5100 passes zero, unlike the explicit delta at 744945.
        // 77C950 caps before resolving handles; 67BAC0 expands zero.
        if (movement)
            foreach (uint key in handles[..Math.Min(handles.Length, 128)])
            {
                if (!actors.TryGetValue(key, out var actor)) continue;
                float move = timer.Mode == 4 && timer.Target == key ? delta : timer.GlobalDelta;
                bool run = actor.HasProcess && !actor.Blocked && move > 0;
                jobs.Add(new(key, NpcJobKind.Movement, run ? move : null, actor.HasProcess));
            }
        if (animation)
        {
            // 78A2D0 partitions the entire array before 7836E0 queues
            // the normal group followed by the extra cell callbacks.
            List<NpcJob> cell = [];
            foreach (uint key in handles)
            {
                if (!actors.TryGetValue(key, out var actor) || !actor.Animate) continue;
                jobs.Add(new(key, NpcJobKind.Animation, delta));
                if ((actor.CellFlags & 0x2000) != 0) cell.Add(new(key, NpcJobKind.Cell, null));
            }
            jobs.AddRange(cell);
        }
        return jobs.ToArray();
    }
}
