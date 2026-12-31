namespace HKSK.Simulation;

/// <summary>Inputs to the ordinary NPC update-data virtual. Flags is Actor
/// +204. StampAge is the unsigned difference between the current counter
/// and the process stamp, or null when the stamp is absent. Keyword and
/// HasExtraA9 supply the results of the two external actor queries.</summary>
public readonly record struct ActorUpdateInput(uint Flags, bool BaseFlag8, int WeaponState, bool Keyword,
    bool Loaded, bool SceneFlag20, bool RaceFlag7, uint? StampAge, bool Interacting, bool HasExtraA9,
    bool JobsEnabled, bool PredictionEnabled, ushort SeatedLimit = 5, float RecentThreshold = .06666667f);

/// <summary>2FCB40 → 6B6300. Read before channel writes. Carry NextFlags
/// forward even when 553FC0 skips the graph. WrapperFlag is the +2E byte
/// copied to +249; Jobs is a request, not a worker-completion signal.</summary>
public readonly record struct ActorUpdate(uint NextFlags, ushort BoneLimit, bool Force, bool AllowPrediction,
    bool UseDistance, bool Jobs, bool WrapperFlag, int PredictionReads)
{
    public bool Enabled => (NextFlags & (1u << 8)) != 0;

    public GraphFrame Apply(GraphFrame scene) => scene with
    {
        BoneLimit = BoneLimit, Force = Force, AllowPrediction = AllowPrediction, UseDistance = UseDistance,
        WrapperFlag = WrapperFlag
    };

    public static ActorUpdate Prepare(ActionActor actor, int selected, ActorUpdateInput input)
    {
        actor.State.Validate(allowKnockSix: true);
        if ((uint)input.WeaponState > 15 || !float.IsFinite(input.RecentThreshold))
            throw new ArgumentException("Invalid actor update data.", nameof(input));
        uint flags = input.Flags;
        bool distance = input.Loaded && (input.RaceFlag7 || !input.SceneFlag20) ||
            input.StampAge is uint age && input.RecentThreshold > (float)age;
        bool inhibited = actor.State.Inhibited(actor.ActorFlag4, actor.ActorFlag31);
        bool force = input.BaseFlag8 || (flags & ((1u << 17) | (1u << 29))) != 0 ||
            input.Keyword && input.WeaponState == 9;
        ushort limit = inhibited ? ushort.MaxValue : actor.State.SitSleep == 3 ? input.SeatedLimit :
            (flags & (1u << 23)) != 0 ? (ushort)3 : (ushort)0;

        // 6B13D0 uses the manager's selected graph directly, not the
        // actor getter cache. Missing names leave the initial false intact.
        bool predict = input.PredictionEnabled && actor.State.SitSleep == 0;
        int reads = 0;
        if (predict && actor.Manager?.SelectedWords(selected) is { } words)
        {
            bool Set(string name)
            {
                reads++;
                return words.Has(name) && words.Word(name) != 0;
            }
            predict = !Set("bIsSynced") && !Set("bSpeedSynced") && !Set("bDisableInterp");
        }
        bool wrapper = !input.Interacting && ((flags & 2) != 0 || !input.HasExtraA9);
        return new(flags & ~(1u << 17), limit, force, predict, distance, input.JobsEnabled && !inhibited,
            wrapper, reads);
    }
}
