using System.Security.Cryptography;
using System.Text.Json;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

/// <summary>Replay a prefix of a version 1 HLE subject stream. Only named
/// actor inputs are imported. State and clip observations are assertions.</summary>
internal static class HleReplay
{
    internal sealed record Inputs(int Steps, uint? RandomState, string[] Channels, string[] External,
        Dictionary<ChannelAction,string> Actions, string[] Outputs, Dictionary<int,string>? ExternalAt = null,
        float[]? FootCloneScratch = null);
    private enum NodeKind { Machine = 1, Clip = 2 }
    private const string Skyrim17104 = "30af638e6b0fa0d310985eb71e97e77bd5a0c3b22a6bf47baffcd59ed1a12ac7";
    private readonly record struct Visit(string Machine, int Local, int? Target);

    public static object Compare(string meshes, string path, Inputs plan)
    {
        if (plan.Steps <= 0 || plan.Channels == null || plan.External == null || plan.Actions == null ||
            plan.Outputs == null || plan.Outputs.Intersect(plan.Channels).Any())
            throw new InvalidDataException("Specify steps, channels, external events, actions and independent outputs.");
        using var rows = File.ReadLines(path).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("Empty HLE recording.");
        var hello = JsonSerializer.Deserialize<JsonElement>(rows.Current);
        if (hello.GetProperty("type").GetString() != "hello" || hello.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("Expected HLE graph stream v1.");
        if (!hello.GetProperty("builds").GetProperty("SkyrimSE.exe.unpacked.exe").ValueEquals(Skyrim17104))
            throw new InvalidDataException("Expected Skyrim SE 1.7.104.");
        var name = hello.GetProperty("project").GetString()!;
        var actor = SkyrimCache.Load(meshes).OpenActor(name) ?? throw new InvalidDataException($"Missing {name}.");
        var root = actor.Graph.Root as hkbStateMachine ?? throw new NotSupportedException("Expected root machine.");
        var files = hello.GetProperty("files").EnumerateArray().ToArray();
        var sources = files.SelectMany((f,i) => f.GetProperty("nodes").EnumerateArray().Select(n => (Owner:i+1, Node:n))).ToArray();
        Dictionary<string,int> owners = [];
        Dictionary<string,string> assets = [];
        var eventNames = files.Select(f => f.GetProperty("events").Deserialize<string[]>()!).ToArray();
        for (int j = 0; j < files.Length; j++)
        {
            var file = files[j];
            string key = file.GetProperty("path").GetString()!;
            var behavior = actor.Behaviors.Single(b => ("meshes/" + Path.GetRelativePath(meshes,b.File.Path))
                .Replace('\\','/').Equals(key,StringComparison.OrdinalIgnoreCase));
            byte[] data = File.ReadAllBytes(behavior.File.Path);
            if (!file.GetProperty("hash").ValueEquals(Convert.ToHexStringLower(SHA256.HashData(data))) ||
                (j == 0) != (behavior == actor.Graph.RootFile) ||
                (j == 0) != file.GetProperty("path").ValueEquals(hello.GetProperty("entry").GetString()) ||
                behavior.File.First<hkbBehaviorGraph>()?.m_data?.m_stringData?.m_eventNames is not { } names ||
                !eventNames[j].SequenceEqual(names))
                throw new InvalidDataException($"Source mismatch: {key}");
            CheckIndex(data,file);
            foreach (var m in behavior.File.All<hkbStateMachine>()) owners.Add(m.m_name,j+1);
            foreach (var c in behavior.Clips)
            {
                owners.Add(c.m_name,j+1);
                assets.Add(c.m_name,c.m_animationName);
            }
        }
        var project = new SkyrimProject(actor);
        uint seed = plan.RandomState ?? ReadSeed(path);
        var (player,words) = project.Machine(null,[],[],seed,Path.Combine(meshes,SkyrimCache.SpeedDataFileName),
            activation: GraphActivation.Skyrim, footCloneScratch: plan.FootCloneScratch);
        var channels = plan.Channels.Select(n => words.IndexOf(n)).ToArray();
        if (channels.Any(i => i < 0 || words.TypeOf(i) is < VariableType.VARIABLE_TYPE_BOOL or > VariableType.VARIABLE_TYPE_REAL))
            throw new InvalidDataException("Expected named scalar channels in the root.");
        var outputs = plan.Outputs.Select(n => words.IndexOf(n)).ToArray();
        if (outputs.Any(i => i < 0) || outputs.Intersect(channels).Any()) throw new InvalidDataException("Invalid root output.");
        foreach (int i in channels.Concat(outputs))
        {
            var variable = files[0].GetProperty("variables")[i];
            if (!variable.GetProperty("name").ValueEquals(words.NameOf(i)) ||
                variable.GetProperty("type").GetInt32() != (int)words.TypeOf(i))
                throw new InvalidDataException($"Variable mismatch: {words.NameOf(i)}.");
        }
        var external = plan.External.Concat(plan.Actions.Values).ToDictionary(n => n,project.EventId);
        if (external.Any(e => e.Value >= eventNames[0].Length) || plan.Actions.Keys.Any(k => !Enum.IsDefined(k)))
            throw new InvalidDataException("Expected root notifications and known channel actions.");
        Queue<Visit> pending = [];
        Dictionary<int,string> clones = [], entering = [];
        var manager = new GraphManager(new GraphBinding(player,eventNames[0]) { NotificationSink = Expect });
        var actionIds = plan.Actions.ToDictionary(p => p.Value,p => (int)p.Key);
        var actionList = plan.Actions.Keys.ToArray();
        var actions = new NpcActions(new Dictionary<string,IReadOnlyList<ActionIdle?>>
        {
            [name] = actionList.Select(k => new ActionIdle(plan.Actions[k])).ToArray()
        }, id => Array.IndexOf(actionList,(ChannelAction)id));
        int deliveries = 0, visits = 0, transitions = 0, randomWords = 0, scheduled = 0;
        Dictionary<(string Actor,int Token,int Step),JsonElement> random = [];
        string? form = null;
        int token = 0, order = 0, steps = 0, states = 0, clocks = 0, notifications = 0, zeros = 0;
        bool complete = false;
        float peak = 0;
        while (rows.MoveNext())
        {
            var row = JsonSerializer.Deserialize<JsonElement>(rows.Current);
            var type = row.GetProperty("type").GetString();
            if (type == "end")
            {
                complete = row.GetProperty("complete").GetBoolean() && row.GetProperty("clock").GetInt32() == order;
                break;
            }
            if (row.GetProperty("order").GetInt32() != ++order)
                throw new InvalidDataException($"Missing HLE publication {order}.");
            if (type == "signal")
            {
                if (steps < plan.Steps && row.GetProperty("kind").ValueEquals("randomState"))
                    random.Add((row.GetProperty("actor").GetString()!,row.GetProperty("clone").GetInt32(),
                        row.GetProperty("key").GetInt32()),row);
                if (form != null && row.GetProperty("actor").ValueEquals(form) && row.GetProperty("kind").ValueEquals("event")
                    && (steps < plan.Steps || pending.Count > 0))
                {
                    string eventName = row.GetProperty("name").GetString()!;
                    int id = row.GetProperty("key").GetInt32();
                    int owner = row.GetProperty("owner").GetInt32();
                    if (eventNames[owner-1][id] != eventName) throw new InvalidDataException("Local event ID mismatch.");
                    bool immediate = plan.ExternalAt?.ContainsKey(order) == true;
                    if (immediate && (pending.Count > 0 || plan.ExternalAt![order] != eventName))
                        throw new InvalidDataException($"Publication {order}: expected an immediate {plan.ExternalAt![order]}.");
                    if (immediate) scheduled++;
                    if (pending.Count == 0 && (external.ContainsKey(eventName) || immediate))
                    {
                        if (actionIds.TryGetValue(eventName,out int action))
                        {
                            actions.Enqueue([action]);
                            actions.Drain(new(manager,name,null,false));
                        }
                        else manager.Notify(eventName);
                        notifications++;
                    }
                    int clone = row.GetProperty("clone").GetInt32();
                    int before = row.GetProperty("before").GetInt32(), after = row.GetProperty("after").GetInt32();
                    if (!pending.TryDequeue(out var v))
                        throw new InvalidDataException($"Step {steps}, publication {order}: unexpected native event {eventName} ({owner}:{id}).");
                    if (owners[v.Machine] != owner || v.Local != id ||
                        (v.Target ?? before) != after)
                        throw new InvalidDataException($"Step {steps}, publication {order}: observed {eventName} ({owner}:{id}) {before}->{after}, simulated {v}.");
                    if (!clones.ContainsKey(clone)) entering.TryAdd(clone,v.Machine);
                    if ((clones.GetValueOrDefault(clone) ?? entering[clone]) != v.Machine)
                        throw new InvalidDataException($"Publication {order}: wrong machine for {eventName}, expected {v.Machine}.");
                    visits++;
                    if (before != after) transitions++;
                }
                continue;
            }
            if (type != "frame") throw new InvalidDataException($"Unexpected record {type}.");
            if (!row.GetProperty("subject").GetBoolean())
            {
                random.Remove((row.GetProperty("actor").GetString()!,row.GetProperty("graph").GetInt32(),row.GetProperty("step").GetInt32()));
                continue;
            }
            if (pending.Count != 0) throw new InvalidDataException($"Step {steps}: extra delivery {pending.Peek()}.");
            if (steps == plan.Steps)
            {
                // A notification on the last pump may already reach a
                // newly activated clone. Identify it without stepping again.
                if (entering.Count != 0)
                {
                    if (!row.GetProperty("actor").ValueEquals(form) || token != row.GetProperty("graph").GetInt32() ||
                        row.GetProperty("step").GetInt32() != steps+1)
                        throw new InvalidDataException("Missing adjacent frame for entering machines.");
                    foreach (var n in row.GetProperty("nodes").EnumerateArray())
                        if ((NodeKind)n.GetProperty("kind").GetInt32() == NodeKind.Machine &&
                            entering.Remove(n.GetProperty("clone").GetInt32(),out var label) &&
                            !sources[n.GetProperty("source").GetInt32()-1].Node.GetProperty("name").ValueEquals(label))
                            throw new InvalidDataException($"Step {steps}: wrong entering machine {label}.");
                    if (entering.Count != 0) throw new InvalidDataException("Unresolved entering machine.");
                }
                continue;
            }
            form ??= row.GetProperty("actor").GetString();
            if (steps == 0) token = row.GetProperty("graph").GetInt32();
            if (token <= 0 || !row.GetProperty("actor").ValueEquals(form) || token != row.GetProperty("graph").GetInt32() ||
                row.GetProperty("step").GetInt32() != ++steps || row.GetProperty("owner").GetInt32() != 1 ||
                row.GetProperty("omitted").GetInt32() != 0)
                throw new InvalidDataException($"Expected one complete root generation at order {order}.");
            var values = row.GetProperty("words");
            foreach (int i in channels)
            {
                if (i >= values.GetArrayLength())
                    throw new InvalidDataException($"Missing input {words.NameOf(i)}.");
                words.Space.Set(words.NameOf(i),unchecked((int)values[i].GetUInt32()));
            }
            float dt = row.GetProperty("dt").GetSingle();
            if (dt == 0) zeros++;
            var frame = player.StepWrapper(dt,() => Observe(row));
            foreach (var delivery in frame.After)
            {
                Expect(delivery);
                deliveries++;
            }
        }
        if (scheduled != (plan.ExternalAt?.Count ?? 0))
            throw new InvalidDataException("A scheduled notification did not match a subject delivery in the requested prefix.");
        if (!complete || rows.MoveNext() || steps != plan.Steps || pending.Count != 0 || entering.Count != 0 ||
            (randomWords != 0 || plan.RandomState == null) && randomWords != steps)
            throw new InvalidDataException("Incomplete HLE recording or step range.");
        return new { project = name, form, token, steps, zeros, notifications, deliveries, visits, transitions, states, clocks,
            seed, randomWords, outputWords = steps*outputs.Length, peak, fullGraph = false };

        void Expect(DispatchResult d)
        {
            void Children(ChildDispatch? child)
            {
                while (child is { } c)
                {
                    Children(c.Child);
                    pending.Enqueue(new(c.Machine,c.LocalEventId,c.TargetState));
                    child = c.Sibling;
                }
            }
            Children(d.Child);
            if (!d.SkippedRoot) pending.Enqueue(new(root.m_name,d.EventId,d.TargetState));
        }

        void Observe(JsonElement row)
        {
            clones.Clear();
            if (random.Remove((form!,token,steps),out var rng))
            {
                if (rng.GetProperty("before").GetUInt32() != seed || rng.GetProperty("owner").GetInt32() != 1 ||
                    rng.GetProperty("after").GetUInt32() != words.Space.RandomState)
                    throw new InvalidDataException($"Step {steps}: graph RNG {words.Space.RandomState}, expected {rng.GetProperty("after")}.");
                randomWords++;
            }
            foreach (int i in outputs)
                if (unchecked((uint)words.Word(i)) != row.GetProperty("words")[i].GetUInt32())
                    throw new InvalidDataException($"Step {steps}: wrong output {words.NameOf(i)}.");
            Dictionary<string,(int Id,float Time)> machines = new()
            {
                [root.m_name] = (player.Runtime.Current.m_stateId,player.Runtime.TimeInState)
            };
            void Visit(NestedState? n)
            {
                for (; n != null; n = n.Sibling)
                {
                    machines.Add(n.Machine,(n.Id,n.TimeInState));
                    Visit(n.Child);
                }
            }
            Visit(player.Nested);
            var clips = new Queue<(string Clip, float Local)>(player.ActiveClocks);
            foreach (var n in row.GetProperty("nodes").EnumerateArray())
            {
                var kind = (NodeKind)n.GetProperty("kind").GetInt32();
                if (kind is not (NodeKind.Machine or NodeKind.Clip)) continue;
                int source = n.GetProperty("source").GetInt32();
                if (source < 1 || source > sources.Length) throw new InvalidDataException("Unresolved active source.");
                var (owner,node) = sources[source-1];
                string label = node.GetProperty("name").GetString()!;
                if (owners[label] != owner || !node.GetProperty("type").ValueEquals(
                    kind == NodeKind.Machine ? nameof(hkbStateMachine) : nameof(hkbClipGenerator)))
                    throw new InvalidDataException($"Step {steps}: wrong source for {label}.");
                float actual;
                if (kind == NodeKind.Machine)
                {
                    clones.Add(n.GetProperty("clone").GetInt32(),label);
                    if (!machines.Remove(label,out var state) || state.Id != n.GetProperty("value").GetInt32())
                        throw new InvalidDataException($"Step {steps}: expected {label} state {n.GetProperty("value")}.");
                    actual = state.Time;
                    states++;
                }
                else
                {
                    int slot = n.GetProperty("value").GetInt32();
                    if (!actor.Character!.AnimationNames[slot].Replace('\\','/').Equals(
                        assets[label].Replace('\\','/'),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Step {steps}: wrong binding {slot} for {label}.");
                    if (!clips.TryDequeue(out var clip) || clip.Clip != label)
                        throw new InvalidDataException($"Step {steps}: expected {label}, got {clip.Clip ?? "no clip"}.");
                    actual = clip.Local;
                    clocks++;
                }
                float expected = n.GetProperty("time").GetSingle();
                peak = Math.Max(peak,Math.Abs(actual-expected));
                if (actual != expected)
                    throw new InvalidDataException($"Step {steps}: {label} clock {actual:R}, expected {expected:R}.");
            }
            if (machines.Count != 0 || clips.Count != 0)
                throw new InvalidDataException($"Step {steps}: extra machine or clip.");
            foreach (var (clone,label) in entering)
                if (clones.GetValueOrDefault(clone) != label)
                    throw new InvalidDataException($"Step {steps}: unresolved entering machine {label}.");
            entering.Clear();
        }
    }

    // The generator's original seed is the only random input. Its current
    // word, including the first frame's draws, remains an independent check.
    private static uint ReadSeed(string path)
    {
        Dictionary<(string Actor,int Token),uint> seeds = [];
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var row = JsonSerializer.Deserialize<JsonElement>(line);
            if (row.TryGetProperty("kind",out var kind) && kind.ValueEquals("randomState"))
                seeds[(row.GetProperty("actor").GetString()!,row.GetProperty("clone").GetInt32())] =
                    row.GetProperty("before").GetUInt32();
            if (row.TryGetProperty("subject",out var subject) && subject.GetBoolean())
            {
                if (seeds.TryGetValue((row.GetProperty("actor").GetString()!,row.GetProperty("graph").GetInt32()),out uint seed))
                    return seed;
                break;
            }
        }
        throw new InvalidDataException("No graph RNG signal. Supply randomState for older captures.");
    }

    // HLE sources use section-relative offsets, not the order of the
    // deserializer's object walk. Check the name fixup and virtual class
    // at each indexed machine and clip against the hashed SE packfile.
    private static void CheckIndex(byte[] data, JsonElement file)
    {
        int Word(int i) => BitConverter.ToInt32(data,i);
        string Text(int i) => System.Text.Encoding.UTF8.GetString(data,i,Array.IndexOf(data,(byte)0,i)-i);
        int start = Word(180), local = Word(184), global = Word(188), virt = Word(192), end = Word(196);
        Dictionary<int,int> pointers = [], types = [];
        for (int i = start+local; i+8 <= start+global && Word(i) >= 0; i += 8)
            pointers.Add(Word(i),Word(i+4));
        for (int i = start+virt; i+12 <= start+end && Word(i) >= 0; i += 12)
            types.Add(Word(i),Word(i+8));
        HashSet<int> seen = [];
        foreach (var n in file.GetProperty("nodes").EnumerateArray())
        {
            int offset = n.GetProperty("offset").GetInt32();
            if (n.GetProperty("type").GetString() is not (nameof(hkbStateMachine) or nameof(hkbClipGenerator))) continue;
            if (!seen.Add(offset) || !n.GetProperty("type").ValueEquals(Text(Word(84)+types[offset])) ||
                !n.GetProperty("name").ValueEquals(Text(start+pointers[offset+56])))
                throw new InvalidDataException($"Invalid HLE source at offset {offset}.");
        }
    }
}
