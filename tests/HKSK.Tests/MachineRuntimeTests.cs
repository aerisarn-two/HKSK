using HKSK.Engine;
using HKX2;
using Xunit;
using Edge = HKX2.hkbStateMachineTransitionInfo;

namespace HKSK.Tests;

public sealed class MachineRuntimeTests
{
    private static hkbStateMachine Machine(params Edge[] local) => new()
    {
        m_maxSimultaneousTransitions = 3, m_syncVariableIndex = -1,
        m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 90 },
        m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
        m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
        m_states = Enumerable.Range(0, 3).Select(i => new hkbStateMachineStateInfo
        {
            m_stateId = i, m_enable = true, m_generator = new hkbClipGenerator(),
            m_transitions = i == 0 ? new() { m_transitions = local } : null,
            m_enterNotifyEvents = new() { m_events = [new() { m_id = 20 + i }] },
            m_exitNotifyEvents = new() { m_events = [new() { m_id = 30 + i }] }
        }).ToArray()
    };

    [Fact]
    public void ReadinessBeatsPriorityOnlyAcrossLists()
    {
        var waiting = new Edge { m_eventId = 1, m_toStateId = 1, m_priority = 5, m_flags = 2,
            m_initiateInterval = new() { m_enterEventId = 7, m_exitEventId = 8 } };
        var ready = new Edge { m_eventId = 1, m_toStateId = 2 };
        var same = new MachineRuntime(Machine(waiting, ready), Variables.Empty);
        Assert.Null(same.Dispatch(1));
        Assert.Null(same.Dispatch(7));
        Assert.Null(same.Dispatch(1));
        Assert.Same(waiting, same.Update(.1f));
        Assert.Equal(0, same.TimeInState);

        var graph = Machine(waiting);
        graph.m_wildcardTransitions = new() { m_transitions =
            [new() { m_eventId = 1, m_toStateId = 2, m_flags = 2048 }] };
        var split = new MachineRuntime(graph, Variables.Empty);
        Assert.Equal(2, split.Dispatch(1)!.m_toStateId);
        Assert.Equal(0, split.PendingCount);
    }

    [Fact]
    public void RepeatedEventsSeeTheNewStateAndLiveVariables()
    {
        var vars = Variables.Of(("Speed", 0));
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_condition = new hkbExpressionCondition { m_expression = "Speed > 10" } });
        graph.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 1, m_toStateId = 2 }] };
        var runtime = new MachineRuntime(graph, vars);
        Assert.Null(runtime.Dispatch(1));
        vars.Set("Speed", 20);
        runtime.Dispatch(1);
        runtime.Dispatch(1);
        runtime.Update(.1f);
        List<int> events = [];
        while (runtime.TryDequeue(out int id)) events.Add(id);
        Assert.Equal([20, 30, 21, 31, 22, 90], events);
        Assert.Equal(1, runtime.PreviousId);
        Assert.Equal(2, runtime.Current.m_stateId);
    }

    [Fact]
    public void MissingVariablesAndTimedGatesCannotSilentlyPass()
    {
        var edge = new Edge { m_eventId = 1, m_toStateId = 1,
            m_condition = new hkbExpressionCondition { m_expression = "Missing > 10" } };
        var runtime = new MachineRuntime(Machine(edge), Variables.Empty);
        Assert.Throws<NotSupportedException>(() => runtime.Dispatch(1));
        var timed = new Edge { m_eventId = 1, m_toStateId = 1, m_flags = 1,
            m_triggerInterval = new() { m_enterEventId = -1, m_exitEventId = -1, m_enterTime = .2f } };
        Assert.Throws<NotSupportedException>(() => new MachineRuntime(Machine(timed), Variables.Empty));
    }
}
