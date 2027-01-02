using HKSK.Engine;
using HKX2;
using static HKX2.ToGeneratorState;
using static HKSK.Engine.GeneratorEffectStage;

namespace HKSK.Simulation;

/// <summary>Current input members on the effect clone, before duration scaling.</summary>
public readonly record struct GeneratorEffectInputs(float BlendInDuration, float BlendOutDuration, bool SyncToGeneratorStartTime);

/// <summary>One live hkbGeneratorTransitionEffect, not its shared template.</summary>
internal sealed class GeneratorEffect(hkbGeneratorTransitionEffect saved, hkbGenerator source, hkbGenerator destination)
{
    public hkbGeneratorTransitionEffect Saved => saved;
    public hkbGenerator Source => source;
    public hkbGenerator Transition => saved.m_transitionGenerator!;
    public hkbGenerator Destination => destination;
    public Action<ClipEcho>? Echoed { get; set; }
    public BlenderBindings? DestinationInputs { get; set; }
    public float Age { get; private set; }
    public float Duration { get; private set; }
    public float Remaining => Duration - Age;
    public GeneratorEffectInputs Inputs { get; private set; } =
        new(saved.m_blendInDuration, saved.m_blendOutDuration, saved.m_syncToGeneratorStartTime);
    public float BlendInTime { get; private set; }
    public float BlendOutTime { get; private set; }
    public GeneratorEffectStage Stage { get; private set; }
    public ToGeneratorState Target { get; private set; } = STATE_INACTIVE;
    public bool Done => Age > 0 && Remaining <= 0 && Target == STATE_ACTIVE; // B1CFF0
    public bool Retired { get; private set; }
    public void Retire() => Retired = true;
    private Reentry Mode => (Reentry)saved.m_selfTransitionMode;
    private bool first = true;
    private bool echoTransition, echoDestination;
    private TransitionEvents events;

    public void Copy(GeneratorEffectInputs inputs)
    {
        Inputs = inputs;
        // B1C8F9–B1C90A copies +58/+5C to +80/+84 only at activation.
        // Subsequent ADBA30 writes leave the clock-scaled pair alone.
        if (!first) return;
        if (!float.IsFinite(inputs.BlendInDuration) || inputs.BlendInDuration < 0 ||
            !float.IsFinite(inputs.BlendOutDuration) || inputs.BlendOutDuration < 0)
            throw new InvalidDataException($"Invalid generator effect durations on {saved.m_name}.");
        BlendInTime = inputs.BlendInDuration;
        BlendOutTime = inputs.BlendOutDuration;
        Stage = BlendInTime == 0 ? Playing : BlendIn;
    }

    // B1C8A0 tests membership before the first active descent.
    public void Activate(Func<hkbGenerator, bool> active, TransitionEvents defaults)
    {
        echoTransition = active(Transition);
        echoDestination = active(destination);
        events = defaults;
    }

    // B29EF0 derives the second interval by subtraction after rounding the first.
    private (float In, float Out) Intervals()
    {
        float total = BlendInTime + BlendOutTime;
        if (total <= Duration) return (BlendInTime, BlendOutTime);
        float enter = Duration / total * BlendInTime;
        return (enter, Duration - enter);
    }

    // B1CAE0 is stateful. A movement visit can consume this request before
    // the next rebuild. Only an actual rebuild applies it to the child.
    public void Visit()
    {
        if (Stage == BlendOut && Target == STATE_READY_FOR_APPLY_SELF_TRANSITION_MODE && Mode == Reentry.Reset)
            Target = STATE_ACTIVE;
    }

    public ChildEdge[] Children()
    {
        if (Retired) return [new(2, Destination, Synchronized: true)];
        var before = Target;
        Visit();
        bool reset = Target != before && echoDestination;
        var edges = NodeChildren.Enumerate(saved, ChildFlags.Active | ChildFlags.GeneratorsOnly,
            new(Source: source, Destination: destination, DefaultEvents: events,
                Stage: Stage, ResetDestination: reset)).ToArray();
        // The compiled inputs keep their original slots when enumeration
        // drops the source or reverses the order of the last two edges.
        for (int i = 0; i < edges.Length; i++)
            edges[i] = edges[i] with { Slot = Stage switch { BlendIn => i, Playing => i + 1, _ => 2 - i } };
        return edges;
    }

    // B1D080: entering the exit interval only requests a seek. B1CDD0
    // needs the rebuilt destination record before it can perform that seek.
    private void PrepareDestination(bool looping, Action<float> echo)
    {
        if (Target == STATE_INACTIVE && Remaining < Intervals().Out)
            Target = STATE_READY_FOR_SET_LOCAL_TIME;
        else if (Target == STATE_READY_FOR_APPLY_SELF_TRANSITION_MODE && Mode != Reentry.Reset)
        {
            if (Mode == Reentry.Blend || Mode == Reentry.Default && !looping)
                echo(BlendOutTime); // B002BC -> B1D050, not the shortened interval
            Target = STATE_ACTIVE;
        }
    }

    public void Update(float dt, bool looping, Action<float> echo)
    {
        Age += dt;
        PrepareDestination(looping, echo);
        if (Duration == 0)
        {
            Stage = BlendInTime == 0 ? Playing : BlendIn;
            return;
        }
        var (enter, exit) = Intervals();
        var next = Age < enter ? BlendIn : Remaining < exit ? BlendOut : Playing;
        if (next > Stage) Stage = next; // B1CA5A
    }

    public void Synchronize(GraphClock clock, GraphClock target, Action<float> echo, Action<float> seek)
    {
        if (clock.Frequency != 0 && Duration != clock.Period)
        {
            if (Duration != 0)
            {
                float ratio = clock.Period / Duration;
                Age *= ratio;
                BlendInTime *= ratio;
                BlendOutTime *= ratio;
            }
            Duration = clock.Period;
        }
        if (first)
        {
            first = false;
            if (echoTransition) echo(Duration - clock.Local);
            PrepareDestination(target.Loop, echo);
        }
        if (Target != STATE_READY_FOR_SET_LOCAL_TIME) return;
        float exit = Intervals().Out;
        if (exit > 0 && target.Frequency != 0 && target.Loop && Inputs.SyncToGeneratorStartTime &&
            target.Period - exit > 0)
        {
            seek(target.Period - exit);
            Target = STATE_ACTIVE;
        }
        else Target = STATE_READY_FOR_APPLY_SELF_TRANSITION_MODE;
    }

    // B29E00 consumes the first two outputs in enumeration order. During
    // blend-out this means destination first, with the transition fading away.
    public float SecondWeight()
    {
        var (enter, exit) = Intervals();
        return Stage switch
        {
            BlendIn => enter == 0 ? 1 : Math.Min(Age / enter, 1),
            Playing => 0,
            BlendOut => exit == 0 ? 1 : Math.Max(Remaining, 0) / exit,
            _ => throw new InvalidOperationException()
        };
    }
}
