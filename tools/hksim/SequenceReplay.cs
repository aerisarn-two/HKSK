using HKFBX.Model;
using HKSK.Behavior;
using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;

/// <summary>Object behaviors without an actor AnimationData block. The plan
/// supplies controller metadata and text keys instead of an attached NIF.</summary>
internal static class SequenceReplay
{
    public sealed record Key(float Time, string Text);
    public sealed record Controller(float End, float Start = 0, float Frequency = 1, bool Loop = false, Key[]? Keys = null);
    public sealed record Plan(int Frames, Dictionary<string, Controller> Controllers, int Hz = 30,
        Dictionary<string, double>? Variables = null, Dictionary<int, Dictionary<string, double>>? VariableFrames = null,
        Dictionary<int, string[]>? Events = null, uint RandomState = 0, TransitionEvents? DefaultEvents = null);
    private enum Operation { Open, Missing, Sample, Stop }
    private sealed record Call(Operation Operation, string Sequence, float? Time = null, float? Weight = null);

    public static object Run(string path, Plan plan)
    {
        if (plan.Controllers == null || plan.Frames < 1 || plan.Hz is < 1 or > 1000 ||
            plan.Events?.Any(p => (uint)p.Key >= plan.Frames || p.Value == null) == true ||
            plan.VariableFrames?.Any(p => (uint)p.Key >= plan.Frames || p.Value == null) == true)
            throw new InvalidDataException("Supply controllers, positive frames, valid hz and in-range inputs.");
        var file = HavokFile.Load(Path.GetFullPath(path));
        var project = file.First<hkbProjectData>() is { } data ? new SkyrimProject(new ProjectFile(file, data)) : null;
        var editor = project?.Editor ?? new GraphEditor(file);
        if (editor.Graph.m_rootGenerator is not hkbStateMachine root)
            throw new NotSupportedException("Expected a state machine root.");
        List<Call> calls = [];
        SequenceBinding? Open(string name, float delta)
        {
            if (!plan.Controllers.TryGetValue(name, out var c))
            {
                calls.Add(new(Operation.Missing, name, delta));
                return null;
            }
            if (c == null || !(c.End > c.Start && c.Frequency > 0) || !float.IsFinite((c.End - c.Start) / c.Frequency))
                throw new InvalidDataException($"Invalid controller interval for {name}.");
            calls.Add(new(Operation.Open, name, delta));
            List<SequenceKey> keys = [];
            foreach (var key in c.Keys ?? [])
            {
                if (key?.Text == null || !float.IsFinite(key.Time)) throw new InvalidDataException($"Invalid key on {name}.");
                // 54CB50 checks the whole string first. 54CD25 passes
                // everything after the first dot, including an empty suffix.
                if (editor.EventIndex(key.Text) >= 0) keys.Add(new(key.Time, key.Text));
                else if (key.Text.IndexOf('.') is int dot && dot >= 0 && editor.EventIndex(key.Text[..dot]) >= 0)
                    keys.Add(new(key.Time, key.Text[..dot], key.Text[(dot + 1)..]));
            }
            return new(c.Start, c.End, c.Frequency, c.Loop, keys,
                (time, weight) => calls.Add(new(Operation.Sample, name, time, weight)),
                () => calls.Add(new(Operation.Stop, name)));
        }
        var rig = project?.Rig ?? new Skeleton { Name = "object", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer player;
        Variables words;
        if (project != null)
            (player, words) = project.Machine(null, plan.Variables ?? [], [], plan.RandomState,
                activation: GraphActivation.Skyrim, sequences: new(Open), defaultEvents: plan.DefaultEvents);
        else
        {
            words = Variables.Of(editor.Graph);
            words.Space.RandomState = plan.RandomState;
            foreach (var (name, value) in plan.Variables ?? []) SkyrimProject.SetInput(words, name, value);
            player = new MachinePlayer(root, words,
                clip => throw new NotSupportedException($"Supply the object project to bind {clip.m_name}."),
                editor.EventIndex, plan.DefaultEvents ?? TransitionEvents.Default, activation: GraphActivation.Skyrim,
                characterRig: rig, sequences: new(Open));
        }
        var initial = player.Sequences.ToArray();
        List<object> trace = [];
        for (int i = 0; i < plan.Frames; i++)
        {
            calls.Clear();
            List<DispatchResult> notifications = [];
            if (plan.VariableFrames?.TryGetValue(i, out var inputs) == true)
                foreach (var (name, value) in inputs) SkyrimProject.SetInput(words, name, value);
            if (plan.Events?.TryGetValue(i, out var external) == true)
                foreach (var name in external)
                {
                    int id = editor.EventIndex(name);
                    if (id < 0) throw new InvalidDataException($"Unknown graph event {name}.");
                    notifications.Add(player.Notify(id));
                }
            var frame = player.StepWrapper(1f / plan.Hz);
            RootProbe.Validate(frame.Pose, rig.Count);
            var state = player.Runtime.Current;
            trace.Add(new { frame = i, id = state.m_stateId, state = state.m_name, active = player.Sequences.ToArray(),
                notifications, frame.NestedUpdates,
                clips = player.ActiveClocks.Select(c => new { c.Clip, c.Local }).ToArray(),
                exports = frame.WrapperExports.Select(e => new { name = editor.Strings.m_eventNames[e.EventId], e.Payload }).ToArray(),
                calls = calls.ToArray(), passes = frame.WrapperPasses.Select(batch => batch.Select(e => new
                {
                    name = editor.Strings.m_eventNames[e.EventId], e.Payload, e.TargetState, e.Child
                }).ToArray()).ToArray() });
        }
        return new { scope = project == null ? "Object behavior with supplied sequence controllers and a single reference bone"
                : "Object project with supplied sequence controllers and character assets",
            fullGraph = false, bones = rig.Count, initial, trace };
    }
}
