using System.Text.Json;
using HKFBX.Model;
using HKSK.Engine;
using HKSK.Simulation;
using HKX2;

internal static class NativeTreeComparison
{
    public static void Run(JsonElement cases, Skeleton rig, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            var groups = test.GetProperty("groups").Deserialize<int[][]>()!;
            var flags = test.GetProperty("flags").Deserialize<short[]>()!;
            var world = test.GetProperty("world").Deserialize<float[][]>()!;
            var clips = test.GetProperty("specs").EnumerateArray().Select((s, i) =>
            {
                float duration = s[0].GetSingle();
                return new MotionClip(i.ToString(), rig, new()
                {
                    Duration = duration, TrackCount = 1, FrameCount = 2,
                    FrameDuration = duration, Transforms = [BoneTransform.Identity, BoneTransform.Identity]
                }, points: s[2].EnumerateArray().Select(p => new SyncPoint(p[0].ToString(), p[1].GetSingle())),
                    cues: test.GetProperty("cues").EnumerateArray().Select(c =>
                        new Cue((c[1].GetInt32() + i).ToString(), c[0].GetSingle())));
            }).ToArray();
            var words = Variables.Of(Enumerable.Range(0, groups.Length + clips.Length*2).Select(i => ($"v{i}", 0f)).ToArray());
            void Set(JsonElement values)
            {
                int k = 0;
                foreach (var p in values[0].EnumerateArray()) words.Set(k++, p.GetSingle());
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
            hkbGenerator Build(int id)
            {
                if (id >= 0)
                    return new hkbClipGenerator
                    {
                        m_name = id.ToString(), m_playbackSpeed = 1, m_mode = 1,
                        m_variableBindingSet = Bind(groups.Length + 2*id, id%2 == 0 ?
                            ["playbackSpeed", "startTime"] : ["startTime", "playbackSpeed"])
                    };
                int i = -1-id;
                return new hkbBlenderGenerator
                {
                    m_name = id.ToString(), m_flags = flags[i], m_indexOfSyncMasterChild = -1,
                    m_variableBindingSet = Bind(i, "blendParameter"),
                    m_children = groups[i].Select((child, j) => new hkbBlenderGeneratorChild
                    {
                        m_generator = Build(child), m_weight = j, m_worldFromModelWeight = world[i][j]
                    }).ToList()
                };
            }
            Set(test.GetProperty("initial"));
            var player = BlenderPlayer.FromGenerator((hkbBlenderGenerator)Build(-1), words, c => clips[int.Parse(c.m_name)]);
            int step = 0;
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (step > 0)
                {
                    var input = test.GetProperty("frames")[step-1];
                    Set(input[0]);
                    player.Step(input[1].GetSingle());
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
                Match("58510 tree order", result.Order, row.GetProperty("log").EnumerateArray().Select(op =>
                {
                    var action = Enum.Parse<BlenderAction>(op[0].GetString()!);
                    int id = op[1].GetInt32();
                    if (action == BlenderAction.Update && id < 0) action = BlenderAction.Blend;
                    return new BlenderOperation(action, id, op[2].GetSingle());
                }));
                float[] Record(BlenderNodeState node)
                {
                    int id = node.Index;
                    if (id < 0) return [id, node.Frequency, node.SyncTime, .. node.Weights];
                    int j = Array.IndexOf(result.Active, id);
                    return [id, node.Frequency, node.SyncTime, (float)result.Pose.Clocks[j].Local,
                        result.Elapsed[j], result.Starts[id], result.Rates[id]];
                }
                Match("59530 tree records", result.Nodes.SelectMany(Record),
                    row.GetProperty("active").Deserialize<float[][]>()!.SelectMany(r => r));
                Match("58510 tree events", result.Pose.Crossings.Select(c => int.Parse(c.Event)),
                    row.GetProperty("events").Deserialize<int[]>()!);
                Match("65237 tree entries", player.Collect(_ => null, .025f).SelectMany(e =>
                    new[] { e.Motion.Rate, e.PoseWeight, e.Motion.Weight, e.Motion.LocalTime }),
                    row.GetProperty("playing").Deserialize<float[][]>()!.SelectMany(r => r));
                step++;
            }
            index++;
        }
    }
}
