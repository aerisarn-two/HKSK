using System.Text;
using HKSK.Behavior;
using HKSK.Cache;
using HKSK.Engine;
using HKSK.Model;
using HKX2;
using Xunit;

namespace HKSK.Tests;

/// <summary>Running the shipped graphs far enough to say what they are evaluating.</summary>
public sealed class ActiveGeneratorTests
{
    [CorpusFact]
    public void EveryProjectResolvesToASetOfActiveGenerators()
    {
        SkyrimCache cache = SkyrimCache.Load(Corpus.Root!);
        StringBuilder report = new();
        Dictionary<string, int> leaves = [];
        int projects = 0, reachedClips = 0, unresolved = 0;

        foreach (ProjectLocation at in cache.LocateSpeedProjects().Where(p => p.Found))
        {
            ProjectWalk walk = ProjectWalk.Of(at.ProjectFile!);

            hkbBehaviorGraph? graph = null;
            foreach (ProjectStep step in walk.Steps)
                if (step.Node is hkbBehaviorGraph found) { graph = found; break; }

            if (graph is null) { report.AppendLine($"{at.Name,-28} no graph"); continue; }

            Variables variables = Variables.Of(graph);
            IReadOnlyList<ActiveNode> active = ActiveGenerators.Under(graph, walk);
            int clips = active.Count(a => a.Generator is hkbClipGenerator or BSSynchronizedClipGenerator);

            projects++;
            if (clips > 0) reachedClips++;

            // A leaf here is a generator the walk selected nothing below: either a
            // clip, which is right, or a class the engine does not select through yet.
            HashSet<int> parents = [];
            for (int i = 1; i < active.Count; i++)
                for (int j = i - 1; j >= 0; j--)
                    if (active[j].Depth < active[i].Depth) { parents.Add(j); break; }

            for (int i = 0; i < active.Count; i++)
                if (!parents.Contains(i))
                {
                    string kind = active[i].Generator.GetType().Name;
                    leaves[kind] = leaves.GetValueOrDefault(kind) + 1;

                    // A machine whose chosen state was already reached elsewhere looks
                    // like a leaf without being one; only report the ones that chose nothing.
                    if (active[i].Generator is hkbStateMachine stuck &&
                        ActiveGenerators.StateOf(stuck, variables) is null)
                    {
                        unresolved++;
                        int bound = Bindings.VariableFor(stuck, "startStateId");
                        report.AppendLine(
                            $"    stuck: {at.Name} '{stuck.m_name}' startStateId={stuck.m_startStateId} " +
                            $"bound={(bound < 0 ? "no" : variables.NameOf(bound) + "=" + variables.AsInt(bound))} " +
                            $"sync={stuck.m_syncVariableIndex} mode={stuck.m_startStateMode} " +
                            $"states=[{string.Join(",", (stuck.m_states ?? []).Select(x => x.m_stateId))}]");
                    }
                }

            report.AppendLine(
                $"{at.Name,-28} vars {variables.Count,4}  active {active.Count,4}  clips {clips,3}");
        }

        report.AppendLine();
        report.AppendLine("leaves the walk ended on:");
        foreach ((string kind, int count) in leaves.OrderByDescending(p => p.Value))
            report.AppendLine($"{count,6}  {kind}");

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "active-report.txt"), report.ToString());
        Assert.Equal(49, projects);

        // Every state machine the walk reaches picks a state. Getting here needed two
        // things the file does not say: variable indices are per file, and the sync
        // variable is only consulted in START_STATE_MODE_SYNC.
        Assert.Equal(0, unresolved);

        // Every project resolves to at least one clip, so the walk selects all the
        // way down rather than stopping on a class it does not know.
        Assert.Equal(49, reachedClips);
    }

    /// <summary>What one creature's graph is evaluating, spelled out.</summary>
    [CorpusFact]
    public void DeerChain()
    {
        SkyrimCache cache = SkyrimCache.Load(Corpus.Root!);
        ProjectLocation at = cache.LocateSpeedProjects().First(p => p.Name == "DeerProject");
        ProjectWalk walk = ProjectWalk.Of(at.ProjectFile!);

        hkbBehaviorGraph graph = walk.Steps.Select(s => s.Node).OfType<hkbBehaviorGraph>().First();
        IReadOnlyList<ActiveNode> active = ActiveGenerators.Under(graph, walk);

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "deer-chain.txt"),
            string.Join("\n", active.Select(a => a.ToString())));
        Assert.NotEmpty(active);
    }

    /// <summary>The deer's iState follows its speed, through the expression pass.</summary>
    /// <remarks>
    /// <c>iMovementSpeed = cond((Speed &lt; 100), 0, 1)</c> and
    /// <c>iState = iState_DeerDefault + iMovementSpeed</c>: two expressions on a
    /// modifier, resolved by name because the file stores no index, deciding which
    /// locomotion block the creature is in. This is the join the speed tables need.
    /// </remarks>
    [CorpusFact]
    public void TheDeersStateFollowsItsSpeed()
    {
        SkyrimCache cache = SkyrimCache.Load(Corpus.Root!);
        ProjectLocation at = cache.LocateSpeedProjects().First(p => p.Name == "DeerProject");

        int Walking = StateAt(at.ProjectFile!, 0f), Running = StateAt(at.ProjectFile!, 300f);

        Assert.Equal(20, Walking);
        Assert.Equal(21, Running);
    }

    private static int StateAt(string projectHkx, float speed)
    {
        Evaluation run = ActiveGenerators.Of(projectHkx, tables =>
        {
            foreach (Variables variables in tables.Values) variables.Set("Speed", speed);
        });

        foreach (Variables variables in run.Variables.Values)
        {
            int at = variables.IndexOf("iState");
            if (at >= 0 && variables.AsInt(at) != 0) return variables.AsInt(at);
        }

        return 0;
    }

    /// <summary>An event carries the deer out of idle and into locomotion.</summary>
    [CorpusFact]
    public void MoveStartReachesLocomotion()
    {
        string project = Project("DeerProject");

        Assert.Equal(["CLIP_Idle_Default"], ClipsOf(project, Events.None, 0f));
        Assert.Equal(["WalkSlowForward"], ClipsOf(project, Moving, 0f));
        // The serialized keys descend from +90 to -90. AE 59535 sorts the indices.
        Assert.Equal(["WalkSlowForwardL", "WalkSlowForward"], ClipsOf(project, Moving, 0f, 45f));
        Assert.Equal(["WalkSlowForward", "WalkSlowForwardR"], ClipsOf(project, Moving, 0f, -45f));
    }

    /// <summary>
    /// iState picks the block and SpeedSampled picks the rung within it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two separate mechanisms, and the speed tables need both.
    /// <c>iMovementSpeed = cond((Speed &lt; 100), 0, 1)</c> moves the deer from the
    /// walk block to the run block at 100, through <c>iState</c>. Within a block a
    /// parametric blend picks the rung, and its parameter is <strong>not</strong>
    /// <c>Speed</c> but <c>SpeedSampled</c> -- the value
    /// <c>BSSpeedSamplerModifier</c> writes by looking the creature up in
    /// <c>speeddatasinglefile.txt</c>.
    /// </para>
    /// <para>
    /// So the engine reaches exactly the point the speed file exists to supply, and
    /// the ladder it indexes is the one the file records: the deer's run blend is
    /// knotted at 416.5 and 833.
    /// </para>
    /// </remarks>
    [CorpusFact]
    public void SpeedSampledPicksTheRung()
    {
        string project = Project("DeerProject");

        // With no table the sampler passes the goal through, so SpeedSampled is
        // Speed and the ladder is driven directly -- which is what isolates the
        // ladder from the table.
        Assert.Equal(["SlowRunForward"], ClipsOf(project, Moving, 300f));

        // The deer's run ladder is knotted at 416.5 and 833: between them both rungs
        // carry weight, past the top one only the faster does.
        Assert.Equal(["SlowRunForward", "RunForward"], ClipsOf(project, Moving, 600f));
        Assert.Equal(["RunForward"], ClipsOf(project, Moving, 1000f));
    }

    private static readonly Events Moving = Events.Of("moveStart", "moveForward");

    private static string Project(string name)
    {
        SkyrimCache cache = SkyrimCache.Load(Corpus.Root!);
        return cache.LocateSpeedProjects().First(p => p.Name == name).ProjectFile!;
    }

    private static string[] ClipsOf(string project, Events events, float speed, float? turn = null)
    {
        Evaluation run = ActiveGenerators.Of(project, tables =>
        {
            foreach (Variables variables in tables.Values)
            {
                variables.Set("Speed", speed);
                if (turn.HasValue) variables.Set("TurnDeltaDamped", turn.Value);
            }
        }, events);

        return [.. run.Active
            .Where(a => a.Generator is hkbClipGenerator or BSSynchronizedClipGenerator)
            .Where(a => a.Weight > 0f)
            .Select(a => a.Name ?? "")];
    }
}
