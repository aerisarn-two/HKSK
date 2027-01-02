using System.Text.Json;
using HKFBX.Model;
using HKSK.Engine;
using HKSK.Simulation;
using HKX2;

internal static class NativeTreeComparison
{
    public static int Verify()
    {
        var rig = new Skeleton { Name = "clock", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        int samples = 0, checks = 0;
        using var data = JsonDocument.Parse(Console.OpenStandardInput());
        foreach (var test in data.RootElement.EnumerateArray()) samples += test.GetProperty("rows").GetArrayLength();
        Run(data.RootElement, rig, (name, value, expected, _) =>
        {
            if (value != expected) throw new InvalidDataException($"{name}: {value} vs {expected}");
            checks++;
        });
        if (checks == 0) throw new InvalidDataException("Expected native tree samples.");
        Console.WriteLine($"{data.RootElement.GetArrayLength()} trees, {samples} snapshots, {checks} exact comparisons.");
        return 0;
    }

    public static void Selectors(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            sbyte kind = test.GetProperty("kind").GetSByte();
            var words = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new() { m_variableInfos = [new() { m_type = kind }] }
            });
            int[] slots = test.GetProperty("slots").Deserialize<int[]>()!;
            var arms = slots.Select(_ => new hkbClipGenerator()).ToArray();
            var node = new hkbManualSelectorGenerator
            {
                m_generators = slots.Select(i => (hkbGenerator)arms[i]).ToArray(),
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "selectedGeneratorIndex", m_bitIndex = -1 }]
                }
            };
            hkbGenerator? previous = null;
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (kind == 4) words.Set(0, row[0].GetSingle());
                else words.Set(0, row[0].GetInt32());
                var selection = ManualSelection.Read(node, words);
                var active = node.m_generators[selection.Current];
                check("60016 selector byte", selection.Selected, row[1].GetInt32(), 0);
                check("59555 selector slot", selection.Current, row[2].GetInt32(), 0);
                check("59546 selector rebuild", previous != null && !ReferenceEquals(active, previous) ? 1 : 0,
                    row[3].GetInt32(), 0);
                previous = active;
            }
        }
    }

    public static void Run(JsonElement cases, Skeleton rig, Action<string, double, double, double> check,
        string? pathLabel = null)
    {
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            var groups = test.GetProperty("groups").Deserialize<int[][]>()!;
            bool cyclic = test.TryGetProperty("cyclic", out var wrapper);
            bool durationBinding = cyclic && wrapper.TryGetProperty("boundDuration", out _);
            int compass = cyclic ? wrapper.TryGetProperty("compass", out var at) ? at.GetInt32() : 0 : -1;
            bool bones = test.TryGetProperty("switch", out var masks);
            bool masked = test.TryGetProperty("masks", out var descriptors);
            bool paths = test.TryGetProperty("switches", out var switches);
            bool keyed = test.TryGetProperty("keys", out var keys);
            bool IsSwitch(int i) => bones || paths && switches[i].ValueKind == JsonValueKind.Object;
            int clipBase = bones ? 0 : groups.Length + (durationBinding ? 1 : 0);
            var selectors = test.TryGetProperty("selectors", out var kinds) ? kinds.Deserialize<sbyte?[]>() : null;
            var flags = test.GetProperty("flags").Deserialize<short[]>()!;
            var masters = test.TryGetProperty("masters", out var masterIds) ? masterIds.Deserialize<short[]>() : null;
            var world = test.GetProperty("world").Deserialize<float[][]>()!;
            bool overlays = test.TryGetProperty("assets", out var assets) && assets.GetArrayLength() > 0;
            var skeleton = overlays ? NativeComparison.OverlayRig() : rig;
            var clips = test.GetProperty("specs").EnumerateArray().Select((s, i) =>
            {
                float duration = s[0].GetSingle();
                return new MotionClip(i.ToString(), skeleton, NativeComparison.BlendAsset(duration, overlays ? assets[i] : null),
                    loop: !test.TryGetProperty("loop", out var loop) || loop.GetBoolean(),
                    additive: overlays && assets[i].GetProperty("additive").GetBoolean(),
                    points: s[2].EnumerateArray().Select(p => new SyncPoint(p[0].ToString(), p[1].GetSingle())),
                    cues: test.GetProperty("cues").EnumerateArray().Select(c =>
                        new Cue((c[1].GetInt32() + i).ToString(), c[0].GetSingle())));
            }).ToArray();
            var words = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new()
                {
                    m_variableInfos = Enumerable.Range(0, clipBase + clips.Length*2).Select(i =>
                        new hkbVariableInfo { m_type = selectors?.ElementAtOrDefault(i) ?? 4 }).ToArray()
                }
            });
            void Set(JsonElement values)
            {
                int k = 0;
                foreach (var p in values[0].EnumerateArray())
                    if (selectors?[k] is null or 4) words.Set(k++, p.GetSingle());
                    else words.Set(k++, p.GetInt32());
                for (int i = 0; i < clips.Length; i++)
                {
                    words.Set(k++, values[1 + i%2][i].GetSingle());
                    words.Set(k++, values[2 - i%2][i].GetSingle());
                }
            }
            hkbVariableBindingSet Bind(int first, params string[] paths) => new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = paths.Select((p, i) => new hkbVariableBindingSetBinding
                {
                    m_memberPath = p, m_variableIndex = first+i, m_bitIndex = -1
                }).ToList()
            };
            var leaves = new hkbClipGenerator?[clips.Length];
            var branches = new hkbGenerator?[groups.Length];
            hkbGenerator Build(int id)
            {
                if (id >= 0)
                    return leaves[id] ??= new hkbClipGenerator
                    {
                        m_name = id.ToString(), m_playbackSpeed = 1, m_mode = 1,
                        m_variableBindingSet = Bind(clipBase + 2*id, id%2 == 0 ?
                            ["playbackSpeed", "startTime"] : ["startTime", "playbackSpeed"])
                    };
                int i = -1-id;
                return branches[i] ??= Branch(id, i);
            }
            hkbGenerator Branch(int id, int i)
            {
                if (IsSwitch(i))
                {
                    var skip = bones ? test.GetProperty("skipUpdate") : switches[i].GetProperty("skip");
                    var layers = bones ? masks.EnumerateArray().ToArray() : [switches[i].GetProperty("mask")];
                    return new BSBoneSwitchGenerator
                    {
                        m_userData = skip.GetBoolean() ? 1UL : 0UL,
                        m_name = id.ToString(), m_pDefaultGenerator = Build(groups[i][0]),
                        m_ChildrenA = layers.Select((mask, j) => new BSBoneSwitchGeneratorBoneData
                        {
                            m_pGenerator = Build(groups[i][j+1]), m_spBoneWeight = mask.ValueKind == JsonValueKind.Null ? null :
                                new() { m_boneWeights = mask.Deserialize<float[]>()! }
                        }).ToList()
                    };
                }
                if (selectors?[i] != null)
                    return new hkbManualSelectorGenerator
                    {
                        m_name = id.ToString(), m_generators = groups[i].Select(Build).ToArray(),
                        m_variableBindingSet = Bind(i, "selectedGeneratorIndex")
                    };
                bool fixedWeights = masked && descriptors[i].ValueKind == JsonValueKind.Array;
                var blend = new hkbBlenderGenerator
                {
                    m_name = id.ToString(), m_flags = flags[i], m_indexOfSyncMasterChild = masters?[i] ?? -1,
                    m_subtractLastChild = overlays && i == 1 && test.GetProperty("subtract").GetBoolean(),
                    m_variableBindingSet = fixedWeights || i == compass ? null : Bind(durationBinding ? i+1 : i, "blendParameter"),
                    m_maxCyclicBlendParameter = groups[i].Length,
                    m_children = groups[i].Select((child, j) => new hkbBlenderGeneratorChild
                    {
                        m_generator = Build(child), m_worldFromModelWeight = world[i][j],
                        m_weight = fixedWeights ? 1 : keyed ? keys[i][j].GetSingle() : j,
                        m_boneWeights = fixedWeights && descriptors[i][j].ValueKind == JsonValueKind.Array ?
                            new() { m_boneWeights = descriptors[i][j].Deserialize<float[]>()! } : null
                    }).ToList()
                };
                if (i != compass) return blend;
                return new BSCyclicBlendTransitionGenerator
                {
                    m_name = "cyclic", m_pBlenderGenerator = blend, m_variableBindingSet = durationBinding ?
                        Bind(i,"fBlendParameter","fTransitionDuration") : Bind(i,"fBlendParameter"),
                    m_EventToFreezeBlendValue = new() { m_id = 40 }, m_EventToCrossBlend = new() { m_id = 41 },
                    m_fTransitionDuration = wrapper.GetProperty("duration").GetSingle()
                };
            }
            Set(test.GetProperty("initial"));
            var root = Build(-1);
            var player = BlenderPlayer.FromGenerator(root, words, c => clips[int.Parse(c.m_name)]);
            int step = 0;
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (step > 0)
                {
                    var input = test.GetProperty("frames")[step-1];
                    Set(input[0]);
                    if (cyclic) player.StepEvents(input[1].GetSingle(),
                        wrapper.GetProperty("events")[step-1].Deserialize<int[]>()!, int.Parse);
                    else player.Step(input[1].GetSingle());
                }
                var result = player.Current;
                void Match<T>(string group, IEnumerable<T> actual, IEnumerable<T> expected)
                {
                    var a = actual.ToArray();
                    var e = expected.ToArray();
                    if (!a.SequenceEqual(e))
                        throw new InvalidDataException($"Tree {index}, step {step}, {group}: " +
                            $"native {JsonSerializer.Serialize(e)}, managed {JsonSerializer.Serialize(a)}.");
                    check(group, a.Length, e.Length, 0);
                }
                string label = pathLabel ?? (paths ? "switch paths" : keyed ? "sync paths" : masked ? "masked paths"
                    : bones ? "switch" : cyclic ? masters == null ? "cyclic" : "jump compass"
                    : selectors == null ? "tree" : "selector");
                if (row.TryGetProperty("parents", out var parents))
                    Match("AF175D active parents", player.ActiveParents, parents.EnumerateArray().Select(p =>
                        new BlenderParents(p[0].GetInt32(), p[1].GetInt32(), p[2].Deserialize<int?>(),
                            p[3].Deserialize<int?>(), p[4].GetBoolean())));
                if (row.TryGetProperty("cyclic", out var expectedState) != player.Cyclic.HasValue)
                    throw new InvalidDataException($"Cyclic membership {index}/{step}");
                if (player.Cyclic is { } state)
                {
                    var clock = result.Nodes.Single(n => n.Index == -1-groups.Length);
                    if (durationBinding)
                    {
                        Match("BB3E49 cyclic durations", new float?[] { clock.Inputs!.TransitionDuration, state.EffectDuration },
                            [row.GetProperty("duration").GetSingle(), row.TryGetProperty("latched", out var latched) ? latched.GetSingle() : null]);
                    }
                    Match("63132 cyclic state", new[] { (float)state.Mode, state.Parameter, state.Remaining, state.Age },
                        expectedState.Deserialize<float[]>()!);
                    if (clock.Cyclic != row.GetProperty("looping").GetBoolean())
                        throw new InvalidDataException($"Cyclic clock flag {index}/{step}");
                    Match("63140 cyclic points", clock.Points, row.GetProperty("points").EnumerateArray()
                        .Select(p => new SyncPoint((p[0].GetInt32()-70).ToString(), p[1].GetSingle())));
                }
                Match($"58510 {label} order", result.Order, row.GetProperty("log").EnumerateArray().Select(op =>
                {
                    var action = Enum.Parse<BlenderAction>(op[0].GetString()!);
                    int id = op[1].GetInt32();
                    if (action == BlenderAction.Update && id < 0) action = BlenderAction.Blend;
                    return new BlenderOperation(action, id, op[2].GetSingle());
                }));
                float[] Record(BlenderNodeState node)
                {
                    int id = node.Index;
                    if (id < 0 && IsSwitch(-1-id) || cyclic && id == -1-groups.Length) return [id, node.Frequency, node.SyncTime];
                    if (node.Selection is { } choice)
                        return [id, node.Frequency, node.SyncTime, choice.Selected, choice.Current];
                    if (id < 0) return [id, node.Frequency, node.SyncTime, .. node.Weights];
                    int j = Array.IndexOf(result.Active, id);
                    var clock = result.Pose.Clocks.First(c => c.Clip == id.ToString());
                    return [id, node.Frequency, node.SyncTime, (float)clock.Local,
                        result.Elapsed[j], result.Starts[id], result.Rates[id]];
                }
                Match(bones ? "58538 switch records" : cyclic ? "63140 cyclic records" : selectors == null ? "59530 tree records" : "59553 selector records", result.Nodes.SelectMany(Record),
                    row.GetProperty("active").Deserialize<float[][]>()!.SelectMany(r => r));
                IEnumerable<int> external = cyclic && step > 0 ? wrapper.GetProperty("events")[step-1].Deserialize<int[]>()! : [];
                Match($"58510 {label} events", external.Concat(result.Pose.Crossings.Select(c => int.Parse(c.Event))),
                    row.GetProperty("events").Deserialize<int[]>()!);
                Match($"65237 {label} entries", player.Collect(_ => null, .025f, bones ? .625f : 1, bones ? .75f : 1).SelectMany(e =>
                    new[] { e.Motion.Rate, e.PoseWeight, e.Motion.Weight, e.Motion.LocalTime }),
                    row.GetProperty("playing").Deserialize<float[][]>()!.SelectMany(r => r));
                if (overlays)
                {
                    if (row.TryGetProperty("selectorHints", out var aliases))
                        foreach (var alias in aliases.EnumerateArray())
                        {
                            var selector = result.Nodes.Single(n => n.Index == alias[0].GetInt32());
                            Match("59553 selected hint", new[] { selector.Additive }, [alias[1].GetBoolean()]);
                        }
                    if (row.TryGetProperty("hint", out var hint))
                    {
                        var group = result.Nodes.Single(n => n.Index == -2);
                        Match("59530 group hints", new[] { group.Additive, group.Subtracting },
                            [hint.GetBoolean(), row.GetProperty("difference").GetBoolean()]);
                    }
                    var output = row.GetProperty("pose");
                    ulong mask = output.GetProperty("valid").GetUInt64();
                    if (output.GetProperty("additive").GetBoolean() ||
                        (mask >> skeleton.Count & 1) != (result.Pose.Dense ? 1UL : 0UL))
                        throw new InvalidDataException($"Tree {index}/{step}: output flags mismatch.");
                    for (int i = 0; i < skeleton.Count; i++)
                    {
                        check(bones ? "63118 switch validity" : "59528 tree validity", result.Pose.Has(i) ? 1 : 0, (mask >> i) & 1, 0);
                        if (!result.Pose.Has(i)) continue;
                        var expected = NativeComparison.Read(output.GetProperty("tracks")[i+2]);
                        if (result.Pose.Local[i] != expected)
                            throw new InvalidDataException($"Tree {index}/{step}/{i}: {result.Pose.Local[i]} vs {expected}");
                        check(masked ? $"{(paths ? 63118 : 59528)} {label}" :
                            bones ? "63118 switch pose" : cyclic ? "63138 cyclic pose" : "59528 tree pose",
                            result.Pose.Local[i].Translation.X, expected.Translation.X, 0);
                    }
                }
                step++;
            }
            index++;
        }
    }
}
