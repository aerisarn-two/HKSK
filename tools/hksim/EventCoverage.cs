using HKSK.Engine;
using HKSK.Simulation;
using HKX2;

/// <summary>Union of actual updates across independent runs of the same saved projects.</summary>
internal sealed class EventCoverage
{
    private readonly Dictionary<string, Project> projects = [];
    internal sealed class Project
    {
        public (string Name, int[] States)[]? Machines;
        public (string Name, string Animation)[]? Clips;
        public readonly HashSet<(int Machine, int Slot)> Updated = [];
        public readonly HashSet<int> Played = [];
        public readonly List<(string Schedule, string? Reason)> Failures = [];
        public int Completed, Frames;
    }

    internal sealed class Run(Project project, string schedule)
    {
        public Dictionary<string, hkbClipGenerator> Controls { get; } = [];
        private readonly Dictionary<hkbClipGenerator, int> indices = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<(int Machine, int Slot)> updated = [];
        private readonly HashSet<int> played = [];

        public void Attach(MachineDescriptors descriptors)
        {
            // Fresh loads have different pointers. Only join by discovery
            // position within one project, after checking the saved layout.
            var machines = descriptors.Ordered.Select(d => (Name: d.Machine.m_name,
                States: d.Machine.m_states.Select(s => s.m_stateId).ToArray())).ToArray();
            var clips = descriptors.OrdinaryClips.Select(c => (c.m_name, c.m_animationName)).ToArray();
            project.Machines ??= machines;
            project.Clips ??= clips;
            if (machines.Length != project.Machines.Length || !clips.SequenceEqual(project.Clips) ||
                machines.Where((m, i) => m.Name != project.Machines[i].Name ||
                    !m.States.SequenceEqual(project.Machines[i].States)).Any())
                throw new InvalidDataException("Saved descriptor layout changed across runs.");
            foreach (var descriptor in descriptors.Ordered)
                descriptor.UpdatingState += slot => updated.Add((descriptor.Index, slot));
            for (int i = 0; i < clips.Length; i++) indices.Add(descriptors.OrdinaryClips[i], i);
        }

        public void Record(ClipUpdate[] updates)
        {
            foreach (var update in updates)
            {
                if (!Controls.TryGetValue(update.Clip, out var saved) || !indices.TryGetValue(saved, out int index))
                    throw new InvalidDataException($"Unknown ordinary control: {update.Clip}.");
                played.Add(index);
            }
        }

        public void Finish(bool complete, int frames, string? reason)
        {
            if (!complete)
            {
                project.Failures.Add((schedule, reason));
                return;
            }
            project.Completed++;
            project.Frames += frames;
            project.Updated.UnionWith(updated);
            project.Played.UnionWith(played);
        }
    }

    public Run Begin(string name, string schedule)
    {
        if (!projects.TryGetValue(name, out var project)) projects.Add(name, project = new());
        return new(project, schedule);
    }

    public object Report()
    {
        var rows = projects.Select(pair =>
        {
            var p = pair.Value;
            if (p.Machines == null || p.Clips == null)
                throw new InvalidDataException($"No descriptor inventory for {pair.Key}: {p.Failures.First().Reason}");
            return new
            {
                project = pair.Key, p.Completed, p.Frames,
                failed = p.Failures.Select(f => new { f.Schedule, f.Reason }).ToArray(),
                machines = p.Machines.Length, updatedMachines = p.Updated.Select(s => s.Machine).Distinct().Count(),
                states = p.Machines.Sum(m => m.States.Length), updatedStates = p.Updated.Count,
                ordinaryClips = p.Clips.Length, updatedClips = p.Played.Count
            };
        }).ToArray();
        return new
        {
            scope = "Distinct saved machine, current state slot and ordinary clip updates in completed wrapper runs",
            nativeComparison = false, fullGraph = false, actors = rows.Length,
            completed = rows.Sum(r => r.Completed), failed = rows.Sum(r => r.failed.Length), frames = rows.Sum(r => r.Frames),
            machines = rows.Sum(r => r.machines), updatedMachines = rows.Sum(r => r.updatedMachines),
            states = rows.Sum(r => r.states), updatedStates = rows.Sum(r => r.updatedStates),
            ordinaryClips = rows.Sum(r => r.ordinaryClips), updatedClips = rows.Sum(r => r.updatedClips),
            projects = rows
        };
    }
}
