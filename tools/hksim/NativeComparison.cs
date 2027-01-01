using System.Numerics;
using System.Text.Json;
using HKFBX.Model;
using SpeedDataFile = HKSK.Cache.SpeedDataFile;
using SpeedProjectBlock = HKSK.Cache.SpeedProjectBlock;
using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;

internal static class NativeComparison
{
    private static hkbStateMachineEventPropertyArray Notify(int id) =>
        new() { m_events = [new() { m_id = id }, new() { m_id = id + 20 }] };

    private static void InstallPayloads(hkbStateMachine machine, JsonElement payloads)
    {
        var slots = machine.m_states.SelectMany(s => s.m_enterNotifyEvents!.m_events
            .Concat(s.m_exitNotifyEvents!.m_events)).Cast<hkbEventBase>()
            .Append(machine.m_eventToSendWhenStateOrTransitionChanges);
        int j = 0;
        foreach (var slot in slots)
        {
            var value = payloads[j++];
            slot.m_id = value[0].GetInt32();
            if (value[1].GetString() is string text)
                slot.m_payload = new hkbStringEventPayload { m_data = text };
        }
    }

    private static hkbGenerator Wrap(hkbGenerator child, JsonElement spec, int index)
    {
        hkbEventProperty Signal(int id, int? slot = null)
        {
            var signal = new hkbEventProperty { m_id = id };
            if (spec.TryGetProperty("strings", out var strings) &&
                strings[slot.HasValue ? 3*index + slot.Value : index].GetString() is string text)
                signal.m_payload = new hkbStringEventPayload { m_data = text };
            return signal;
        }
        static hkbVariableBindingSet Binding(string path) => new()
        {
            m_indexOfBindingToEnable = -1,
            m_bindings = [new() { m_bitIndex = -1, m_memberPath = path, m_variableIndex = 0 }]
        };
        hkbModifierGenerator Wrapped(hkbModifier modifier)
        {
            if (spec.TryGetProperty("gate", out var gate))
                modifier = new hkbEventDrivenModifier
                {
                    m_enable = true, m_modifier = modifier,
                    m_name = (spec.TryGetProperty("branches", out _) ? 3*index : index).ToString(),
                    m_activateEventId = gate[0].GetInt32(), m_deactivateEventId = gate[1].GetInt32(),
                    m_activeByDefault = gate[2].GetBoolean()
                };
            return new hkbModifierGenerator { m_generator = child, m_modifier = modifier };
        }
        if (spec.TryGetProperty("turn", out var axes))
        {
            var axis = axes[index];
            var bindings = new hkbVariableBindingSet
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "degreesPerSecond", m_variableIndex = 0, m_bitIndex = -1 }]
            };
            if (spec.GetProperty("dynamic").GetBoolean())
                bindings.m_bindings.Add(new() { m_memberPath = "speedMultiplier", m_variableIndex = 1, m_bitIndex = -1 });
            if (spec.GetProperty("enableLeaf").GetBoolean())
            {
                bindings.m_indexOfBindingToEnable = 0;
                bindings.m_bindings.Insert(0, new() { m_memberPath = "enable", m_variableIndex = 4, m_bitIndex = -1 });
            }
            return Wrapped(new hkbRotateCharacterModifier
            {
                m_name = index.ToString(), m_enable = true, m_variableBindingSet = bindings,
                m_degreesPerSecond = 90, m_speedMultiplier = 1,
                m_axisOfRotation = new(axis[0].GetSingle(), axis[1].GetSingle(), axis[2].GetSingle(), 0)
            });
        }
        if (spec.TryGetProperty("look", out var continuation))
        {
            int bone = spec.GetProperty("bone").GetInt32();
            bool enabled = spec.GetProperty("enableLeaf").GetBoolean();
            string[] paths = ["lookAtTarget", "targetLocation", bone switch
            {
                0 or 3 => "bones:0/enabled", 4 => "bones:0/onGain", _ => "onGain"
            }, "targetOutsideLimits", "enable"];
            return Wrapped(new BSLookAtModifier
            {
                m_name = index.ToString(), m_enable = true, m_continueLookOutsideOfLimit = continuation.GetBoolean(),
                m_bones = [new() { m_index = 0, m_enabled = true, m_fwdAxisLS = Vector4.UnitY,
                    m_limitAngleDegrees = 45, m_onGain = .2f, m_offGain = .4f }],
                m_limitAngleDegrees = 50+index*5, m_limitAngleThresholdDegrees = 10,
                m_onGain = .2f, m_offGain = .3f, m_useBoneGains = bone == 4,
                m_targetOutOfLimitEvent = Signal(70+index),
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = enabled ? 4 : -1,
                    m_bindings = paths.Take(enabled ? 5 : 4).Select((path, j) => new hkbVariableBindingSetBinding
                        { m_memberPath = path, m_variableIndex = j, m_bitIndex = -1 }).ToList()
                }
            });
        }
        if (spec.TryGetProperty("interp", out var storedValues))
        {
            var bindings = new hkbVariableBindingSet
                { m_indexOfBindingToEnable = -1, m_bindings = new List<hkbVariableBindingSetBinding>() };
            void Bind(string path, int word) => bindings.m_bindings.Add(new()
                { m_memberPath = path, m_variableIndex = word, m_bitIndex = -1 });
            Bind("source", spec.GetProperty("feedback").GetBoolean() ? 3 : 0);
            Bind("target", 1);
            Bind("result", 3);
            if (spec.GetProperty("dynamic").GetBoolean()) Bind("gain", 2);
            if (spec.GetProperty("enableLeaf").GetBoolean())
            {
                bindings.m_indexOfBindingToEnable = bindings.m_bindings.Count;
                Bind("enable", 4);
            }
            return Wrapped(new BSInterpValueModifier
            {
                m_enable = true, m_name = index.ToString(), m_userData = 2, m_variableBindingSet = bindings,
                m_source = storedValues[0].GetSingle(), m_target = storedValues[1].GetSingle(),
                m_result = storedValues[2].GetSingle(), m_gain = storedValues[3].GetSingle()
            });
        }
        if (spec.TryGetProperty("damping", out var gains))
        {
            var bindings = new hkbVariableBindingSet
                { m_indexOfBindingToEnable = -1, m_bindings = new List<hkbVariableBindingSetBinding>() };
            void Bind(string path, int word) => bindings.m_bindings.Add(new()
                { m_memberPath = path, m_variableIndex = word, m_bitIndex = -1 });
            if (spec.GetProperty("enableLeaf").GetBoolean())
            {
                bindings.m_indexOfBindingToEnable = 0;
                Bind("enable", 4);
            }
            if (spec.GetProperty("dynamic").GetBoolean()) Bind("kP", 1);
            bool vector = spec.TryGetProperty("vector", out _);
            bool scalar = !vector || spec.GetProperty("scalar").GetBoolean();
            Bind(vector ? "rawVector" : "rawValue", 0);
            Bind(vector ? "dampedVector" : "dampedValue", 3);
            if (vector && scalar) Bind("dampedValue", 2);
            var leaf = new hkbDampingModifier
            {
                m_enable = true, m_enableScalarDamping = scalar, m_enableVectorDamping = vector, m_name = index.ToString(),
                m_rawValue = vector ? -2.8125f : 0, m_dampedVector = new(1, 2, 3, 4),
                m_kP = gains[0].GetSingle(), m_kI = gains[1].GetSingle(), m_kD = gains[2].GetSingle(),
                m_userData = spec.GetProperty("userData").GetUInt64(), m_variableBindingSet = bindings,
                m_dampedValue = spec.TryGetProperty("stock", out _) ? 0 : 11
            };
            if (!spec.TryGetProperty("reverse", out var reverseList)) return Wrapped(leaf);
            hkbModifier feedback = spec.TryGetProperty("twist", out _) ? new hkbTwistModifier
            {
                m_enable = true, m_userData = 1, m_name = $"twist{index}", m_isAdditive = true,
                m_axisOfRotation = index % 2 == 0 ? Vector4.UnitZ : -Vector4.UnitZ,
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = 1,
                    m_bindings = [
                        new() { m_memberPath = "twistAngle", m_variableIndex = 3, m_bitIndex = -1 },
                        new() { m_memberPath = "enable", m_variableIndex = 4, m_bitIndex = -1 }]
                }
            } : new hkbDampingModifier
            {
                m_enable = true, m_enableScalarDamping = true, m_name = $"feedback{index}",
                m_kP = .5f, m_userData = 1, m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = new[] { "rawValue", "dampedValue" }.Select(path => new hkbVariableBindingSetBinding
                        { m_memberPath = path, m_variableIndex = 3, m_bitIndex = -1 }).ToList()
                }
            };
            if (spec.TryGetProperty("stack", out var stack) && stack.GetBoolean())
            {
                child = new hkbModifierGenerator { m_generator = child, m_modifier = reverseList.GetBoolean() ? feedback : leaf };
                return Wrapped(reverseList.GetBoolean() ? leaf : feedback);
            }
            return Wrapped(new hkbModifierList
            {
                m_enable = true, m_userData = 1,
                m_modifiers = reverseList.GetBoolean() ? [feedback, leaf] : [leaf, feedback]
            });
        }
        if (spec.TryGetProperty("speed", out _))
        {
            bool stored = spec.GetProperty("stored").GetBoolean();
            bool enable = spec.GetProperty("enableLeaf").GetBoolean();
            string[] paths = ["state", "direction", "goalSpeed", "speedOut", "enable"];
            var bindings = paths.Select((path, j) => new hkbVariableBindingSetBinding
                { m_memberPath = path, m_variableIndex = j, m_bitIndex = -1 })
                .Take(enable ? 5 : 4).Skip(stored ? 1 : 0).ToList();
            return Wrapped(new BSSpeedSamplerModifier
            {
                m_enable = true, m_name = index.ToString(), m_state = new[] { 0, 7, -3, 99 }[index],
                m_speedOut = -10-index, m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = enable ? bindings.Count-1 : -1, m_bindings = bindings
                }
            });
        }
        if (spec.TryGetProperty("contactBones", out var indices))
        {
            int id = spec.GetProperty("contactEvent").GetInt32();
            return Wrapped(new BSRagdollContactListenerModifier
            {
                m_enable = true, m_name = index.ToString(),
                m_bones = new() { m_boneIndices = indices.Deserialize<short[]>()! },
                m_contactEvent = Signal(id < 0 ? -1 : id + index)
            });
        }
        if (spec.TryGetProperty("edgeSlots", out var slots))
        {
            var set = new hkbVariableBindingSet { m_indexOfBindingToEnable = -1, m_bindings = new List<hkbVariableBindingSetBinding>() };
            void Bind(string path, int word) =>
                set.m_bindings.Add(new() { m_memberPath = path, m_bitIndex = -1, m_variableIndex = word });
            for (int j = 0; j < slots.GetArrayLength(); j++)
            {
                if (spec.GetProperty("dynamic").GetBoolean()) Bind($"bEnableEvent{j+1}", 3+j);
                Bind($"bVariableToTest{j+1}", j);
            }
            if (spec.GetProperty("enableLeaf").GetBoolean())
            {
                set.m_indexOfBindingToEnable = set.m_bindings.Count;
                Bind("enable", 6);
            }
            int Id(int j) => j >= slots.GetArrayLength() || slots[j].GetInt32() == -1 ? -1 : slots[j].GetInt32() + 10*index;
            return Wrapped(new BSEventOnFalseToTrueModifier
            {
                m_enable = true, m_name = index.ToString(), m_variableBindingSet = set,
                m_bEnableEvent1 = true, m_EventToSend1 = Signal(Id(0), 0),
                m_bEnableEvent2 = slots.GetArrayLength() > 1, m_EventToSend2 = Signal(Id(1), 1),
                m_bEnableEvent3 = slots.GetArrayLength() > 2, m_EventToSend3 = Signal(Id(2), 2)
            });
        }
        if (spec.TryGetProperty("counter", out var counter))
        {
            bool stance = spec.TryGetProperty("stance", out _);
            return Wrapped(new hkbModifierList
            {
                m_enable = true,
                m_modifiers =
                [
                    new BSEventEveryNEventsModifier
                    {
                        m_name = index.ToString(), m_enable = true,
                        m_variableBindingSet = stance ? new()
                        {
                            m_indexOfBindingToEnable = 0,
                            m_bindings = [new() { m_bitIndex = -1, m_memberPath = "enable", m_variableIndex = 0 }]
                        } : null,
                        m_eventToCheckFor = new() { m_id = 5 },
                        m_eventToSend = new() { m_id = spec.GetProperty("send").GetInt32() + index,
                            m_payload = stance ? new hkbStringEventPayload { m_data = spec.GetProperty("growl").GetString()! } : null },
                        m_numberOfEventsBeforeSend = counter[0].GetSByte(),
                        m_minimumNumberOfEventsBeforeSend = counter[1].GetSByte(),
                        m_randomizeNumberOfEvents = counter[2].GetBoolean()
                    },
                    new BSEventOnDeactivateModifier
                    {
                        m_name = index.ToString(), m_enable = true, m_event = new() { m_id = 60 + index,
                            m_payload = stance ? new hkbStringEventPayload { m_data = "exit" } : null }
                    }
                ]
            });
        }
        float at = spec.GetProperty("alarm").GetSingle();
        int signal = index == 0 ? spec.GetProperty("event").GetInt32() : 60 + index;
        if (spec.TryGetProperty("single", out var single) && single.GetBoolean())
            return Wrapped(new hkbTimerModifier
            {
                m_name = index.ToString(), m_enable = true, m_alarmTimeSeconds = at,
                m_alarmEvent = new() { m_id = signal },
                m_variableBindingSet = spec.GetProperty("bound").GetBoolean() ? Binding("alarmTimeSeconds") : null
            });
        int slot = spec.GetProperty("slot").GetInt32();
        bool invert = index % 2 != 0 && !(spec.TryGetProperty("same", out var same) && same.GetBoolean());
        var latch = new BSIsActiveModifier
        {
            m_name = $"latch{index}", m_enable = true,
            m_bInvertActive0 = invert, m_bInvertActive1 = invert, m_bInvertActive2 = invert,
            m_bInvertActive3 = invert, m_bInvertActive4 = invert,
            m_variableBindingSet = Binding($"bIsActive{slot}")
        };
        if (spec.TryGetProperty("latch", out var only) && only.GetBoolean()) return Wrapped(latch);
        hkbModifier timer = index == 0 ? new hkbTimerModifier
        {
            m_alarmTimeSeconds = at, m_alarmEvent = Signal(signal)
        } : new BSTimerModifier
        {
            m_alarmTimeSeconds = at, m_alarmEvent = Signal(signal),
            m_variableBindingSet = Binding("resetAlarm")
        };
        timer.m_enable = true;
        timer.m_name = index.ToString();
        var list = new hkbModifierList
        {
            m_enable = true, m_name = $"list{index}",
            m_modifiers = spec.GetProperty("reverse").GetBoolean() ? [timer, latch] : [latch, timer]
        };
        if (spec.TryGetProperty("branches", out var branches))
            for (int j = 0; j < 2; j++)
                list.m_modifiers[j] = new hkbEventDrivenModifier
                {
                    m_enable = true, m_modifier = list.m_modifiers[j],
                    m_name = ((spec.TryGetProperty("gate", out _) ? 3*index+1 : 2*index) + j).ToString(),
                    m_activateEventId = branches[j][0].GetInt32(), m_deactivateEventId = branches[j][1].GetInt32(),
                    m_activeByDefault = branches[j][2].GetBoolean()
                };
        if (spec.TryGetProperty("disabled", out _)) timer.m_enable = latch.m_enable = false;
        if (spec.TryGetProperty("depth", out var depth))
        {
            int childCount = child is hkbStateMachine ? 1 :
                spec.TryGetProperty("children", out var count) ? count.GetInt32() : 4;
            foreach (var modifier in list.m_modifiers)
                child = new hkbModifierGenerator { m_generator = child, m_modifier = modifier };
            for (int j = 0; j < depth.GetInt32()-2; j++)
            {
                int extra = index*(depth.GetInt32()-2) + j;
                child = new hkbModifierGenerator
                {
                    m_generator = child, m_modifier = new hkbTimerModifier
                    {
                        m_enable = true, m_name = (childCount + extra).ToString(), m_alarmTimeSeconds = .0625f*(j+1),
                        m_alarmEvent = new() { m_id = 80 + extra }
                    }
                };
            }
            return child;
        }
        var wrapped = Wrapped(list);
        if (spec.TryGetProperty("enable", out var targets))
        {
            foreach (var target in targets.EnumerateArray())
            {
                hkbModifier node = target.GetString() switch
                {
                    "timer" => timer, "latch" => latch, "list" => list, "gate" => wrapped.m_modifier!,
                    "branch0" => list.m_modifiers[0], "branch1" => list.m_modifiers[1],
                    _ => throw new InvalidDataException()
                };
                node.m_enable = spec.GetProperty("stored").GetInt32() != 0;
                if (spec.TryGetProperty("userData", out var flags)) node.m_userData = flags.GetUInt64();
                var set = node.m_variableBindingSet ??= new();
                int position = spec.GetProperty("first").GetBoolean() ? 0 : set.m_bindings.Count;
                set.m_indexOfBindingToEnable = position;
                set.m_bindings = set.m_bindings.ToList();
                bool prop = spec.TryGetProperty("property", out var property);
                set.m_bindings.Insert(position, new()
                {
                    m_memberPath = "enable", m_bitIndex = -1,
                    m_bindingType = (sbyte)(prop ? BindingType.BINDING_TYPE_CHARACTER_PROPERTY : BindingType.BINDING_TYPE_VARIABLE),
                    m_variableIndex = prop ? property.GetProperty("slot").GetInt32() : spec.GetProperty("shared").GetBoolean() ? 0 : 1
                });
            }
        }
        return wrapped;
    }

    private static bool Loop(JsonElement test, int index)
    {
        var loop = test.GetProperty("loop");
        return (loop.ValueKind == JsonValueKind.Array ? loop[index] : loop).GetBoolean();
    }

    private static void Graphs(JsonElement cases, Skeleton rig, Action<string, double, double, double> check,
        SpeedProjectBlock? speedBlock = null)
    {
        foreach (var test in cases.EnumerateArray())
        {
            var starts = test.GetProperty("starts").Deserialize<float[]>();
            int cycle = test.TryGetProperty("cycle", out var period) ? period.GetInt32() : 4;
            var enforced = test.TryGetProperty("enforced", out var lengths) ? lengths.Deserialize<float[]>() : null;
            bool ping = test.TryGetProperty("pingPong", out var pingFlags) && pingFlags.ValueKind == JsonValueKind.Number;
            float seconds = test.GetProperty("seconds").GetSingle();
            var sync = test.GetProperty("sync");
            bool synchronized = sync.ValueKind == JsonValueKind.Array;
            var flags = test.GetProperty("flags").Deserialize<ushort[]>();
            bool bound = test.TryGetProperty("direct", out var direct) && direct.ValueKind == JsonValueKind.Object;
            bool durationInput = bound && direct.TryGetProperty("effect", out _);
            int[] effectFields = durationInput && direct.TryGetProperty("effectFields", out var fieldsIn)
                ? fieldsIn.Deserialize<int[]>()! : [80];
            int endMode = durationInput && direct.TryGetProperty("endMode", out var end) ? end.GetInt32() : 0;
            hkbBlendingTransitionEffect? Effect(int i) => seconds == 0 ? null : new()
            {
                m_variableBindingSet = !durationInput ? null : new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = effectFields.Select((field, j) => new hkbVariableBindingSetBinding
                    {
                        m_memberPath = field == 80 ? "duration" : "toGeneratorStartTimeFraction",
                        m_variableIndex = effectFields.Length * i + j, m_bitIndex = -1
                    }).ToList()
                },
                m_endMode = (sbyte)endMode, m_duration = seconds, m_eventMode = test.GetProperty("mode").GetSByte(),
                m_selfTransitionMode = test.GetProperty("reentry").GetSByte(),
                m_flags = flags?[i] ?? (ushort)(synchronized ? 2 : 0),
                m_toGeneratorStartTimeFraction = test.GetProperty("fraction").GetSingle()
            };
            var nodes = Enumerable.Range(0, starts?.Length ?? 4).Select(_ => new hkbClipGenerator()).ToArray();
            if (ping) foreach (var node in nodes)
            {
                node.m_mode = 3;
                node.m_flags = pingFlags.GetSByte();
            }
            var variables = Variables.Empty;
            hkbGenerator[] states = nodes;
            bool controlled = bound && direct.TryGetProperty("controlled", out _);
            if (bound)
                variables = Variables.Of(direct.GetProperty("initial").EnumerateArray()
                    .Select((value, j) => ($"v{j}", value.GetSingle())).ToArray());
            if (bound && !durationInput)
            {
                string[] fields = controlled ? ["userControlledTimeFraction"] :
                    direct.GetProperty("start").GetBoolean() ? ["playbackSpeed", "startTime"] : ["playbackSpeed"];
                for (int j = 0; j < nodes.Length; j++)
                {
                    if (controlled) nodes[j].m_mode = 2;
                    nodes[j].m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = fields.Select((path, k) => new hkbVariableBindingSetBinding
                            { m_memberPath = path, m_variableIndex = fields.Length * j + k, m_bitIndex = -1 }).ToList()
                    };
                }
            }
            bool nested = test.TryGetProperty("nested", out var hierarchy) && hierarchy.ValueKind == JsonValueKind.Object;
            bool parallel = nested && hierarchy.TryGetProperty("parallel", out _);
            bool switchMachines = parallel && hierarchy.GetProperty("parallel").TryGetProperty("switch", out _);
            bool commonChild = parallel && hierarchy.GetProperty("parallel").TryGetProperty("common", out _);
            bool defaultTurn = switchMachines && hierarchy.GetProperty("parallel").TryGetProperty("defaultTurn", out _);
            bool directDefault = defaultTurn && hierarchy.GetProperty("parallel").TryGetProperty("directDefault", out _);
            bool sharedMachine = parallel && hierarchy.GetProperty("parallel").TryGetProperty("shared", out _);
            bool selectedMachine = parallel && hierarchy.GetProperty("parallel").TryGetProperty("selector", out _);
            bool mixedMachine = selectedMachine && hierarchy.GetProperty("parallel").TryGetProperty("mixed", out _);
            bool mixedSwitch = switchMachines && hierarchy.GetProperty("parallel").TryGetProperty("mixed", out _);
            bool mixedBlend = parallel && !selectedMachine && !switchMachines &&
                hierarchy.GetProperty("parallel").TryGetProperty("mixed", out _);
            bool blendLatch = mixedBlend && hierarchy.GetProperty("parallel").TryGetProperty("latch", out _);
            bool splitMachine = mixedBlend && hierarchy.GetProperty("parallel").TryGetProperty("split", out _);
            bool unwrap = splitMachine && hierarchy.GetProperty("parallel").TryGetProperty("unwrap", out _);
            bool directional = parallel && hierarchy.GetProperty("parallel").TryGetProperty("directions", out _);
            string? transfer = blendLatch && hierarchy.GetProperty("parallel").TryGetProperty("transfer", out var path)
                ? path.GetString() : null;
            bool sharedOverlay = nested && hierarchy.TryGetProperty("sharedOverlay", out _);
            bool selectedOverlay = selectedMachine && hierarchy.GetProperty("parallel").TryGetProperty("overlay", out _);
            bool repeatedMachine = selectedMachine && hierarchy.GetProperty("parallel").TryGetProperty("repeated", out _);
            string? hands = parallel && hierarchy.GetProperty("parallel").TryGetProperty("hands", out var handLayout)
                ? handLayout.GetString() : null;
            int[]? linked = nested && hierarchy.TryGetProperty("link", out var map) ? map.Deserialize<int[]>() : null;
            JsonElement childPayloads = default;
            bool linkedNotifications = nested && hierarchy.TryGetProperty("payloads", out childPayloads);
            bool guardedGlobal = nested && hierarchy.TryGetProperty("wild", out var globalSpec) &&
                globalSpec.TryGetProperty("guards", out _);
            bool competing = nested && hierarchy.TryGetProperty("wild", out var globalPair) &&
                globalPair.TryGetProperty("other", out _);
            bool nestedTarget = nested && hierarchy.TryGetProperty("wild", out var globalTarget) &&
                globalTarget.TryGetProperty("nestedTarget", out _);
            bool wrappedGlobals = competing && hierarchy.GetProperty("wild").TryGetProperty("latches", out _);
            bool parentEffects = guardedGlobal && hierarchy.GetProperty("wild").TryGetProperty("overrides", out _);
            bool eventless = guardedGlobal && hierarchy.GetProperty("wild").GetProperty("edges")[0][0].GetInt32() == -1;
            bool interruptGlobal = nested && hierarchy.TryGetProperty("wild", out var globalTiming) &&
                globalTiming.TryGetProperty("interrupt", out _);
            BehaviorLinks? links = null;
            JsonElement machineWords = default;
            bool outputWords = nested && hierarchy.TryGetProperty("machineWords", out machineWords);
            test.TryGetProperty("modifiers", out var spec);
            bool innerControls = nested && hierarchy.GetProperty("wrapper").ValueKind == JsonValueKind.Null &&
                hierarchy.GetProperty("timers").ValueKind == JsonValueKind.Object;
            if (nested) spec = hierarchy.GetProperty(innerControls ? "timers" : "wrapper");
            bool wrapped = spec.ValueKind == JsonValueKind.Object;
            bool generateLatch = wrapped && spec.TryGetProperty("generateLatch", out _);
            bool armModifiers = wrapped && spec.TryGetProperty("arms", out _);
            int armOutput = armModifiers && spec.TryGetProperty("armOutput", out var output) ? output.GetInt32() : -1;
            bool damping = wrapped && spec.TryGetProperty("damping", out _);
            bool vectorDamping = damping && spec.TryGetProperty("vector", out _);
            bool look = wrapped && spec.TryGetProperty("look", out _);
            bool interp = wrapped && spec.TryGetProperty("interp", out _);
            bool speed = wrapped && spec.TryGetProperty("speed", out _);
            bool turn = wrapped && spec.TryGetProperty("turn", out _);
            bool scalar = speed || damping || interp || turn;
            bool stacked = wrapped && spec.TryGetProperty("depth", out _);
            float[] elapsed = new float[armModifiers ? spec.GetProperty("arms").GetArrayLength() :
                stacked ? 4 * (spec.GetProperty("depth").GetInt32()-1) : 4];
            bool trees = test.TryGetProperty("tree", out var tree) && tree.ValueKind == JsonValueKind.Object;
            var selectors = trees && tree.TryGetProperty("selectors", out var kinds) ? kinds.Deserialize<bool[]>() : null;
            if (trees)
            {
                var groups = tree.GetProperty("groups").Deserialize<int[][]>()!;
                if (tree.TryGetProperty("controlled", out _))
                {
                    controlled = true;
                    nodes[1].m_mode = nodes[2].m_mode = 2;
                    nodes[2].m_userControlledTimeFraction = .375f;
                    nodes[1].m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_bitIndex = -1, m_memberPath = "userControlledTimeFraction", m_variableIndex = 1 }]
                    };
                }
                if (tree.TryGetProperty("rates", out var rates) && rates.GetBoolean())
                    for (int j = 0; j < nodes.Length; j++)
                        nodes[j].m_variableBindingSet = new()
                        {
                            m_indexOfBindingToEnable = -1,
                            m_bindings = [new() { m_bitIndex = -1, m_memberPath = "playbackSpeed",
                                m_variableIndex = groups.Length + j }]
                        };
                variables = Variables.Of(tree.GetProperty("initial").EnumerateArray()
                    .Select((value, j) => ($"v{j}", value.GetSingle())).ToArray());
                if (armOutput >= 0)
                {
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new() { m_variableInfos = Enumerable.Range(0, armOutput + 1)
                            .Select(j => new hkbVariableInfo { m_type = (sbyte)(j == armOutput ? 0 : 4) }).ToArray() }
                    });
                    for (int j = 0; j < armOutput; j++) variables.Set(j, tree.GetProperty("initial")[j].GetSingle());
                }
                var blends = groups.Select((_, j) => selectors?[j] == true ? (hkbGenerator)new hkbManualSelectorGenerator
                {
                    m_name = $"selector{j}",
                    m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_bitIndex = -1, m_memberPath = "selectedGeneratorIndex", m_variableIndex = j }]
                    }
                } : new hkbBlenderGenerator
                {
                    m_name = $"group{j}", m_flags = tree.TryGetProperty("groupFlags", out var overrides) &&
                        overrides.TryGetProperty(j.ToString(), out var custom) ? custom.GetInt16() : tree.GetProperty("blendFlags").GetInt16(),
                    m_subtractLastChild = tree.TryGetProperty("subtract", out var diff) && diff.GetInt32() == j,
                    m_indexOfSyncMasterChild = -1,
                    m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_bitIndex = -1, m_memberPath = "blendParameter",
                            m_variableIndex = scalar ? 3 : j }]
                    }
                }).ToArray();
                hkbGenerator Node(int id) => id < 0 ? blends[-1-id] : nodes[id];
                for (int j = 0; j < groups.Length; j++)
                    if (blends[j] is hkbManualSelectorGenerator selector)
                        selector.m_generators = groups[j].Select(Node).ToArray();
                    else
                        ((hkbBlenderGenerator)blends[j]).m_children = groups[j].Select((child, k) => new hkbBlenderGeneratorChild
                            { m_generator = Node(child), m_weight = k, m_worldFromModelWeight = k == 0 ? .7f : 1 }).ToList();
                if (armModifiers)
                {
                    int slot = 0;
                    foreach (var arm in spec.GetProperty("arms").EnumerateArray())
                    {
                        var descriptor = ((hkbBlenderGenerator)blends[arm[0].GetInt32()]).m_children[arm[1].GetInt32()];
                        descriptor.m_generator = Wrap(descriptor.m_generator!, spec, slot);
                        if (armOutput >= 0)
                            descriptor.m_generator = new hkbModifierGenerator
                            {
                                m_generator = descriptor.m_generator,
                                m_modifier = new BSIsActiveModifier
                                {
                                    m_enable = true, m_name = $"latch{slot}", m_bInvertActive0 = slot % 2 == 1,
                                    m_variableBindingSet = new()
                                    {
                                        m_indexOfBindingToEnable = -1,
                                        m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = armOutput }]
                                    }
                                }
                            };
                        slot++;
                    }
                }
                states = tree.GetProperty("states").Deserialize<int[]>()!.Select(Node).ToArray();
            }
            bool evaluate = wrapped && spec.TryGetProperty("expressions", out _);
            bool enables = wrapped && spec.TryGetProperty("enable", out _);
            bool container = wrapped && spec.TryGetProperty("container", out _);
            bool signals = wrapped && spec.TryGetProperty("counter", out _);
            bool stanceCounter = signals && spec.TryGetProperty("stance", out _);
            bool modifierStrings = wrapped && spec.TryGetProperty("strings", out _);
            bool edges = wrapped && spec.TryGetProperty("edgeSlots", out _);
            bool contacts = wrapped && spec.TryGetProperty("contactBones", out _);
            bool sharedDrives = wrapped && spec.TryGetProperty("sharedDrives", out _);
            bool driveArms = sharedDrives && trees;
            hkbModifierGenerator[] driveWrappers = [];
            bool clone = blendLatch ? hierarchy.GetProperty("parallel").GetProperty("clone").GetBoolean() :
                wrappedGlobals ? hierarchy.GetProperty("wild").GetProperty("clone").GetBoolean() :
                wrapped && spec.TryGetProperty("clone", out var copy) && copy.GetBoolean();
            Properties? properties = null;
            if (evaluate)
            {
                var types = spec.GetProperty("types").Deserialize<sbyte[]>()!;
                hkbVariableValue[] Bounds(int n) => !spec.GetProperty("limits").GetBoolean() ? [] :
                    types.Select(kind => new hkbVariableValue
                    {
                        m_value = kind == 4 ? BitConverter.SingleToInt32Bits(n) : n
                    }).ToArray();
                variables = Variables.Of(new hkbBehaviorGraph
                {
                    m_data = new()
                    {
                        m_stringData = new()
                        {
                            m_variableNames = spec.GetProperty("variables").Deserialize<string[]>()!,
                            m_eventNames = spec.GetProperty("events").Deserialize<string[]>()!
                        },
                        m_variableInfos = types.Select(t => new hkbVariableInfo { m_type = t }).ToArray(),
                        m_wordMinVariableValues = Bounds(-3), m_wordMaxVariableValues = Bounds(5)
                    }
                });
                hkbEvaluateExpressionModifier Writer(int j) => new()
                {
                    m_enable = true, m_name = j.ToString(),
                    m_variableBindingSet = !spec.TryGetProperty("enableIndex", out var index) ? null : new()
                    {
                        m_indexOfBindingToEnable = 0,
                        m_bindings = [new() { m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = index.GetInt32() }]
                    },
                    m_expressions = new()
                    {
                        m_expressionsData = spec.GetProperty("expressions")[j].EnumerateArray()
                            .Select(v => new hkbExpressionData
                            {
                                m_expression = v[0].GetString()!, m_eventMode = v[1].GetSByte(),
                                m_assignmentVariableIndex = -1, m_assignmentEventIndex = -1
                            }).ToArray()
                    }
                };
                hkbModifier Modifier(int j)
                {
                    if (!spec.TryGetProperty("once", out var value)) return Writer(j);
                    int which = value.GetInt32();
                    var once = new BSModifyOnceModifier
                    {
                        m_enable = true, m_name = $"once{j}",
                        m_pOnActivateModifier = (which & 1) != 0 ? Writer(j) : null,
                        m_pOnDeactivateModifier = (which & 2) != 0 ? Writer(j+4) : null
                    };
                    return spec.GetProperty("listed").GetBoolean()
                        ? new hkbModifierList { m_enable = true, m_userData = 1, m_modifiers = [once] } : once;
                }
                states = nodes.Select((node, j) => new hkbModifierGenerator
                {
                    m_generator = node, m_modifier = Modifier(j)
                }).ToArray();
                if (spec.TryGetProperty("lists", out var lists))
                {
                    var wrappers = states.Cast<hkbModifierGenerator>().ToArray();
                    var groups = new hkbModifierList[2];
                    for (int j = 0; j < groups.Length; j++)
                    {
                        hkbEventDrivenModifier Gate(int slot) => new()
                        {
                            m_name = (2*j + slot).ToString(), m_enable = true,
                            m_activateEventId = 7 + slot, m_deactivateEventId = 9 + slot,
                            m_modifier = wrappers[2*j + 1].m_modifier,
                            m_variableBindingSet = new()
                            {
                                m_indexOfBindingToEnable = 0,
                                m_bindings = [new() { m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = slot }]
                            }
                        };
                        groups[j] = new() { m_enable = true, m_userData = 1,
                            m_modifiers = [wrappers[2*j].m_modifier!, Gate(0), Gate(1)] };
                        variables.Set(j, spec.GetProperty("initial")[j].GetInt32());
                    }
                    for (int j = 0; j < wrappers.Length; j++) wrappers[j].m_modifier = groups[lists[j].GetInt32()];
                }
            }
            else if (wrapped)
            {
                if (look || vectorDamping)
                {
                    sbyte bone = look ? spec.GetProperty("bone").GetSByte() : (sbyte)-1;
                    sbyte[] types = look ? [0, 7, bone < 0 ? (sbyte)4 : bone, 0, 0] : [7, 4, 4, 7, 0];
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new()
                        {
                            m_variableInfos = types.Select(t => new hkbVariableInfo { m_type = t }).ToArray(),
                            m_variableInitialValues = new()
                            {
                                m_wordVariableValues = (look ? new[] { 0, 2, 0, 0, 1 } :
                                    [2, BitConverter.SingleToInt32Bits(.2f), 0, 1, 1])
                                    .Select(w => new hkbVariableValue { m_value = w }).ToArray(),
                                m_quadVariableValues = look ? [new(-10, -20, -30, -40), new(12, 21, 33, 44), new(4, 5, 6, 7)] :
                                    [new(0, 1, 2, 3), new(4, 5, 6, 7), new(8, 9, 10, 11)]
                            }
                        }
                    });
                }
                else if (scalar)
                {
                    sbyte[] types = speed ? [3, 4, 4, 4, 0] : [4, 4, 4, 4, 0];
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new()
                        {
                            m_stringData = new() { m_variableNames = damping ? ["raw", "p", "unused", "out", "enabled"]
                                : turn ? ["TurnDelta", "multiplier", "unused", "out", "IsFirstPerson"]
                                : interp ? ["source", "target", "gain", "out", "enabled"]
                                : ["state", "heading", "speed", "out", "enabled"] },
                            m_variableInfos = types.Select(t =>
                                new hkbVariableInfo { m_type = t }).ToArray()
                        }
                    });
                    if (speed) variables.Set(0, 7);
                    variables.Set(1, speed ? .125f : .2f);
                    variables.Set(2, speed ? 6f : 0);
                    variables.Set(3, .25f);
                    variables.Set(4, 1);
                }
                else if (edges)
                {
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new() { m_variableInfos = Enumerable.Range(0, 7).Select(_ =>
                            new hkbVariableInfo { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }).ToArray() }
                    });
                    for (int j = 0; j < variables.Count; j++) variables.Set(j, spec.GetProperty("initial")[j].GetInt32());
                }
                else if (signals)
                {
                    variables = stanceCounter ? Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_INT32 }] }
                    }) : Variables.Of();
                    if (stanceCounter) variables.Set(0, spec.GetProperty("stance").GetInt32());
                    variables.Space.RandomState = spec.GetProperty("seed").GetUInt32();
                }
                else if (spec.TryGetProperty("property", out var prop))
                {
                    var character = prop.GetProperty("character");
                    static hkbVariableInfo[] Infos(JsonElement kinds) => kinds.EnumerateArray()
                        .Select(k => new hkbVariableInfo { m_type = k.GetSByte() }).ToArray();
                    properties = Properties.Of(new hkbCharacterData
                    {
                        m_stringData = new() { m_characterPropertyNames = character[0].Deserialize<string[]>()! },
                        m_characterPropertyInfos = Infos(character[2]),
                        m_characterPropertyValues = new()
                        {
                            m_wordVariableValues = character[1].EnumerateArray()
                                .Select(v => new hkbVariableValue { m_value = v.GetInt32() }).ToArray()
                        }
                    });
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new()
                        {
                            m_stringData = new() { m_characterPropertyNames = prop.GetProperty("local").Deserialize<string[]>()! },
                            m_characterPropertyInfos = Infos(prop.GetProperty("localTypes")),
                            m_variableInfos = [new() { m_type = 0 }, new() { m_type = 0 }]
                        }
                    });
                }
                else if (!trees)
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new() { m_variableInfos = Enumerable.Range(0, enables ? 2 : 1).Select(_ =>
                            new hkbVariableInfo { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }).ToArray() }
                    });
                if (enables) variables.Set(1, spec.GetProperty("initial").GetInt32());
                if (sharedDrives)
                {
                    var writers = spec.GetProperty("writers").EnumerateObject().ToDictionary(p => p.Name, p =>
                    {
                        var writer = DriveSample.Writer(p.Value);
                        writer.m_enable = true;
                        writer.m_userData = 1;
                        return writer;
                    });
                    driveWrappers = states.Select((node, j) =>
                    {
                        var list = writers.Where(pair => spec.GetProperty("sharedDrives")[j].EnumerateArray()
                            .Any(tag => tag.GetString() == pair.Key)).Select(pair => pair.Value).ToList();
                        if (driveArms && spec.GetProperty("foot")[j] is { ValueKind: JsonValueKind.Array } gains)
                            list.Add(new hkbFootIkControlsModifier
                            {
                                m_enable = true, m_userData = 1, m_name = $"foot{j}",
                                m_controlData = new() { m_gains = Gains(gains.Deserialize<float[]>()!) }
                            });
                        return new hkbModifierGenerator
                        {
                            m_generator = node, m_name = j.ToString(),
                            m_modifier = new hkbModifierList { m_enable = true, m_userData = 1, m_modifiers = list }
                        };
                    }).ToArray();
                    if (!driveArms) states = driveWrappers;
                }
                else if (!nested && !armModifiers)
                {
                    states = states.Select((node, j) => Wrap(node, spec, j)).ToArray();
                    if (spec.TryGetProperty("latchOwners", out var owners))
                    {
                        var latches = states.Cast<hkbModifierGenerator>().Select(w => w.m_modifier).ToArray();
                        for (int j = 0; j < states.Length; j++)
                            ((hkbModifierGenerator)states[j]).m_modifier = latches[owners[j].GetInt32()];
                    }
                }
                if (trees && tree.TryGetProperty("repeatWrapper", out var repeat) && repeat.GetBoolean())
                    states[3] = states[1];
            }
            MotionClip Resolve(hkbClipGenerator node)
            {
                int index = Array.FindIndex(nodes, n => ReferenceEquals(n, node));
                float duration = synchronized ? sync[index][0].GetSingle() : test.GetProperty("duration").GetSingle();
                var pose = parallel || sharedOverlay ? new BoneTransform(index * Vector3.UnitX, Quaternion.Identity, Vector3.One) :
                    damping && trees && index % 2 == 1
                    ? new BoneTransform(Vector3.UnitX, Quaternion.Identity, Vector3.One) : BoneTransform.Identity;
                var clip = new MotionClip(index.ToString(), rig, new()
                {
                    Duration = duration, TrackCount = 1, FrameCount = 2,
                    FrameDuration = duration, Transforms = [pose, pose]
                }, loop: Loop(test, index), start: starts?[index] ?? 0,
                    rate: synchronized ? sync[index][1].GetSingle() : test.GetProperty("rate").GetSingle(),
                    points: synchronized ? sync[index][2].EnumerateArray().Select(p =>
                    {
                        int id = p[0].GetInt32();
                        if (linked != null && index is 1 or 2) id = linked[70 + id] - 70;
                        return new SyncPoint(id.ToString(), p[1].GetSingle());
                    })
                        : test.GetProperty("markers").EnumerateArray().Select((t, i) => new SyncPoint(i.ToString(), t.GetSingle())),
                    cues: test.GetProperty("cues").EnumerateArray().Select((c, j) =>
                    {
                        int id = c[1].GetInt32() + (seconds == 0 ? 0 : index);
                        string name = (linked != null && index is 1 or 2 ? linked[id] : id).ToString();
                        if (!linkedNotifications || index is not (1 or 2)) return new Cue(name, c[0].GetSingle());
                        var value = childPayloads[5 + 2*(index-1) + j];
                        if (value[0].GetInt32() != id) throw new InvalidDataException("Trigger slot.");
                        return new Cue(name, c[0].GetSingle(), j == 1) { Payload = value[1].GetString() };
                    }).Concat(synchronized ? sync[index][2].EnumerateArray().Select(p =>
                        new Cue((70 + p[0].GetInt32()).ToString(), p[1].GetSingle()) { Silent = true }) :
                        test.GetProperty("markers").EnumerateArray().Select((t, i) =>
                            new Cue((70 + i).ToString(), t.GetSingle()) { Silent = true })),
                    enforcedDuration: enforced?[index] ?? 0,
                    additive: driveArms && index == 4 && spec.TryGetProperty("additive", out _) ||
                        damping && spec.TryGetProperty("deltaClips", out var deltas) &&
                        deltas.EnumerateArray().Any(v => v.GetInt32() == index));
                if (ping) clip = clip.WithPingPong(node.m_flags == 2 ? PingPongMode.OneLeg : PingPongMode.RoundTrip);
                return test.TryGetProperty("trims", out var trims) && trims.ValueKind == JsonValueKind.Array
                    ? clip.WithCrop(trims[index][0].GetSingle(), trims[index][1].GetSingle()) : clip;
            }
            var graph = new hkbStateMachine
            {
                m_syncVariableIndex = -1, m_returnToPreviousStateEventId = 11, m_randomTransitionEventId = -1,
                m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 99 },
                m_maxSimultaneousTransitions = test.GetProperty("capacity").GetSByte(),
                m_states = Enumerable.Range(0, 4).Select(i => new hkbStateMachineStateInfo
                {
                    m_stateId = i, m_enable = true, m_generator = states[starts == null ? 0 : i],
                    m_transitions = new() { m_transitions = new List<hkbStateMachineTransitionInfo>
                        { new() { m_toStateId = (i + 1) % cycle, m_eventId = 1, m_transition = Effect(i) } } },
                    m_enterNotifyEvents = Notify(20 + i), m_exitNotifyEvents = Notify(30 + i)
                }).ToArray()
            };
            if (nested)
            {
                hkbStateMachine Inner(string name, int change, int notify, int trigger, bool fade,
                    hkbGenerator first, hkbGenerator second) => new()
                {
                    m_name = name, m_startStateId = 22, m_maxSimultaneousTransitions = 3,
                    m_syncVariableIndex = -1, m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
                    m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                    m_eventToSendWhenStateOrTransitionChanges = new() { m_id = change },
                    m_states = Enumerable.Range(0, 2).Select(j => new hkbStateMachineStateInfo
                    {
                        m_enable = true, m_stateId = 22 + 10*j, m_generator = j == 0 ? first : second,
                        m_enterNotifyEvents = new() { m_events = [new() { m_id = notify+j }] },
                        m_exitNotifyEvents = new() { m_events = [new() { m_id = notify+2+j }] },
                        m_transitions = new() { m_transitions = [new()
                        {
                            m_eventId = trigger, m_toStateId = 32 - 10*j, m_transition = fade ? Effect(3) : null
                        }] }
                    }).ToArray()
                };
                var child = Inner("child", 98, 60, 2, hierarchy.GetProperty("childFade").GetBoolean(),
                    trees && !hierarchy.TryGetProperty("arm", out _) ? states[1] : nodes[1], trees ? states[2] : nodes[2]);
                if (linkedNotifications) InstallPayloads(child, childPayloads);
                if (hierarchy.TryGetProperty("wild", out var wild))
                {
                    if (guardedGlobal)
                        variables = Variables.Of(new hkbBehaviorGraph { m_data = new()
                        {
                            m_stringData = new() { m_variableNames = ["state"] },
                            m_variableInfos = [new() { m_type = 3 }]
                        }});
                    graph.m_wildcardTransitions = new() { m_transitions =
                        [new() { m_eventId = 47, m_toStateId = 2, m_flags = 0x500 }] };
                    graph.m_states[0].m_transitions!.m_transitions[0].m_priority = wild.GetProperty("parent").GetInt16();
                    if (parentEffects)
                    {
                        var overrides = wild.GetProperty("overrides");
                        for (int j = 0; j < 2; j++)
                        {
                            var edge = j == 0 ? graph.m_states[0].m_transitions!.m_transitions[0] :
                                graph.m_wildcardTransitions.m_transitions[0];
                            edge.m_toStateId = 1;
                            edge.m_priority = overrides[j][0].GetInt16();
                            edge.m_flags = overrides[j][1].GetInt16();
                            edge.m_fromNestedStateId = 22;
                            edge.m_triggerInterval = new() { m_enterEventId = 44, m_exitEventId = 45 };
                            edge.m_condition = new hkbExpressionCondition { m_expression = overrides[j][3].GetString()! };
                        }
                    }
                    child.m_wildcardTransitions = new()
                    {
                        m_transitions = wild.GetProperty("edges").EnumerateArray().Select((e, k) => new hkbStateMachineTransitionInfo
                        {
                            m_eventId = e[0].GetInt32(), m_toStateId = e[1].GetInt32(), m_priority = e[2].GetInt16(),
                            m_toNestedStateId = nestedTarget ? wild.GetProperty("nestedTarget").GetInt32() : -1,
                            m_initiateInterval = wild.TryGetProperty("initiate", out var gate) ?
                                new() { m_enterEventId = gate[0].GetInt32(), m_exitEventId = gate[1].GetInt32() } : new(),
                            m_condition = guardedGlobal ? new hkbExpressionCondition
                                { m_expression = wild.GetProperty("texts")[k].GetString()! } : null,
                            m_flags = e[3].GetInt16(), m_transition = wild.GetProperty("fade").GetBoolean() ? Effect(3) : null
                        }).ToArray()
                    };
                }
                if (outputWords)
                {
                    List<string> wordNames = ["active", "state", "childActive", "childState"];
                    if (parallel) wordNames.AddRange(["secondActive", "secondState"]);
                    else wordNames.Add("start");
                    if (selectedMachine) wordNames.Add("slot");
                    if (splitMachine) wordNames.Add("speed");
                    if (directional) wordNames.AddRange(["speed", "direction"]);
                    if (repeatedMachine) wordNames.Add("weight");
                    if (hands != null) wordNames.AddRange(["outer", "inner"]);
                    variables = Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new()
                        {
                            m_stringData = new() { m_variableNames = wordNames },
                            m_variableInfos = parallel ? Enumerable.Range(0, wordNames.Count).Select(k =>
                                new hkbVariableInfo { m_type = (sbyte)(k >= 6 ? 4 : k % 2 * 3) }).ToArray() :
                                [new() { m_type = 0 }, new() { m_type = 3 }, new() { m_type = 0 },
                                new() { m_type = 3 }, new() { m_type = 3 }]
                        }
                    });
                    variables.Set(3, -1);
                    if (parallel) variables.Set(5, -1);
                    else variables.Set(4, 32);
                    static hkbVariableBindingSet Outputs(int first, string[] fields) => new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = fields.Select(field => new hkbVariableBindingSetBinding
                        {
                            m_memberPath = field, m_bitIndex = -1,
                            m_variableIndex = field switch { "isActive" => first, "currentStateId" => first+1, _ => 4 }
                        }).ToArray()
                    };
                    graph.m_variableBindingSet = Outputs(0, ["isActive", "currentStateId"]);
                    child.m_variableBindingSet = Outputs(2, machineWords.GetProperty("fields").Deserialize<string[]>()!);
                    if (parallel)
                    {
                        var config = hierarchy.GetProperty("parallel");
                        var other = Inner("sibling", 97, 64, config.GetProperty("event").GetInt32(),
                            config.GetProperty("fade").GetBoolean(), nodes[3], nodes[4]);
                        other.m_variableBindingSet = Outputs(4, ["isActive", "currentStateId"]);
                        if (directDefault) child.m_states[0].m_generator = other;
                        else if (sharedMachine)
                            (defaultTurn ? child : other).m_states[0].m_generator = new hkbModifierGenerator
                            {
                                m_generator = defaultTurn ? other : child, m_modifier = new hkbRotateCharacterModifier
                                {
                                    m_enable = true, m_axisOfRotation = Vector4.UnitZ,
                                    m_degreesPerSecond = 90, m_speedMultiplier = 1
                                }
                            };
                        if (commonChild)
                        {
                            var common = Inner("common", 96, 68, 17, config.GetProperty("fade").GetBoolean(), nodes[1], nodes[2]);
                            foreach (var parent in new[] { child, other })
                            {
                                parent.m_states[0].m_generator = common;
                                parent.m_states[0].m_transitions = null;
                            }
                        }
                        BSBoneSwitchGenerator Overlay(hkbGenerator layer, string key) => new()
                        {
                            m_userData = 1, m_pDefaultGenerator = child,
                            m_ChildrenA = [new() { m_pGenerator = layer,
                                m_spBoneWeight = new() { m_boneWeights = [config.GetProperty(key).GetSingle()] } }]
                        };
                        hkbGenerator hand = nodes[3];
                        if (hands != null)
                        {
                            hkbManualSelectorGenerator Select(int slot, params hkbGenerator[] arms) => new()
                            {
                                m_generators = arms, m_variableBindingSet = new()
                                {
                                    m_indexOfBindingToEnable = -1,
                                    m_bindings = [new() { m_memberPath = "selectedGeneratorIndex",
                                        m_variableIndex = slot, m_bitIndex = -1 }]
                                }
                            };
                            int firstSlot = selectedMachine ? 7 : 6;
                            var innerSelector = Select(firstSlot+1, nodes[4], nodes[3]);
                            hkbGenerator secondSlot = hands == "dual" ? new BSBoneSwitchGenerator
                            {
                                m_userData = 1, m_pDefaultGenerator = nodes[3],
                                m_ChildrenA = [new() { m_pGenerator = innerSelector, m_spBoneWeight = new() { m_boneWeights = [.25f] } }]
                            } : innerSelector;
                            hand = Select(firstSlot, nodes[3], secondSlot, innerSelector);
                            if (hands is "shared" or "dual") child.m_states[0].m_generator = hand;
                            if (hands == "sharedBase") child.m_states[0].m_generator = nodes[4];
                            if (hands is "masked" or "sharedBase")
                                hand = new BSBoneSwitchGenerator
                                {
                                    m_userData = 1, m_pDefaultGenerator = nodes[4],
                                    m_ChildrenA = [new() { m_pGenerator = hand, m_spBoneWeight = new() { m_boneWeights = [.25f] } }]
                                };
                        }
                        if (switchMachines) graph.m_states[1].m_generator = Overlay(mixedSwitch ? hand : other, "switch");
                        else if (selectedMachine)
                        {
                            var selector = (hkbManualSelectorGenerator)states[1];
                            selector.m_variableBindingSet!.m_bindings[0].m_variableIndex = 6;
                            hkbGenerator alternative = selectedOverlay ? Overlay(nodes[3], "overlay") : hand;
                            hkbGenerator primary = child;
                            if (repeatedMachine)
                            {
                                bool sharedBase = config.GetProperty("repeated").GetBoolean();
                                hkbGenerator basis = nodes[sharedBase ? 3 : 4];
                                if (config.GetProperty("pair").GetBoolean())
                                    basis = new hkbBlenderGenerator
                                    {
                                        m_indexOfSyncMasterChild = -1,
                                        m_children = [
                                            new() { m_generator = basis, m_weight = 1, m_worldFromModelWeight = 1 },
                                            new() { m_generator = nodes[sharedBase ? 4 : 3], m_weight = 1 }
                                        ]
                                    };
                                primary = new hkbBlenderGenerator
                                {
                                    m_indexOfSyncMasterChild = -1,
                                    m_children = Enumerable.Range(0, 3).Select(j => new hkbBlenderGeneratorChild
                                    {
                                        m_generator = j == 0 ? basis : child,
                                        m_weight = 1, m_worldFromModelWeight = j == 0 ? 1 : 0,
                                        m_boneWeights = new() { m_boneWeights = [config.GetProperty("masks")[j].GetSingle()] },
                                        m_variableBindingSet = j != 1 ? null : new()
                                        {
                                            m_indexOfBindingToEnable = -1,
                                            m_bindings = [new() { m_memberPath = "weight", m_variableIndex = 7, m_bitIndex = -1 }]
                                        }
                                    }).ToList()
                                };
                            }
                            selector.m_generators = mixedMachine
                                ? selector.m_generators.Select(g => ReferenceEquals(g, nodes[1]) ? primary : alternative).ToArray()
                                : [child, other];
                        }
                        else if (directional)
                        {
                            var speedBlend = (hkbBlenderGenerator)states[1];
                            var compass = (hkbBlenderGenerator)speedBlend.m_children[1].m_generator!;
                            speedBlend.m_variableBindingSet!.m_bindings[0].m_variableIndex = 6;
                            speedBlend.m_children[0].m_worldFromModelWeight = 1;
                            compass.m_variableBindingSet!.m_bindings[0].m_variableIndex = 7;
                            compass.m_maxCyclicBlendParameter = 1;
                            variables.Space.RandomState = config.GetProperty("seed").GetUInt32();
                            child.m_startStateMode = 2;
                            child.m_states[0].m_probability = 1;
                            child.m_states[1].m_probability = config.GetProperty("probability").GetSingle();
                            foreach (var state in child.m_states) state.m_transitions = null;
                            for (int j = 0; j < compass.m_children.Count; j++)
                            {
                                var arm = Inner($"direction{j}", 97-j, 64+j*4, 16, false, nodes[3+j], nodes[3+j]);
                                arm.m_states = [arm.m_states[0]];
                                arm.m_states[0].m_transitions = null;
                                arm.m_variableBindingSet = Outputs(4, ["isActive"]);
                                var desc = compass.m_children[j];
                                desc.m_generator = arm;
                                desc.m_weight = config.GetProperty("directions")[j].GetSingle();
                                desc.m_worldFromModelWeight = 1;
                            }
                        }
                        else if (splitMachine)
                        {
                            var blend = (hkbBlenderGenerator)states[1];
                            blend.m_variableBindingSet!.m_bindings[0].m_variableIndex = 6;
                            blend.m_children[0].m_worldFromModelWeight = 1;
                            blend.m_children[1].m_generator = new hkbBlenderGenerator
                            {
                                m_indexOfSyncMasterChild = -1,
                                m_children = Enumerable.Range(0, 2).Select(j => new hkbBlenderGeneratorChild
                                {
                                    m_generator = j == 0 ? child : nodes[3],
                                    m_weight = 1, m_worldFromModelWeight = 1,
                                    m_boneWeights = new() { m_boneWeights = [config.GetProperty("masks")[j].GetSingle()] }
                                }).ToList()
                            };
                        }
                        else
                        {
                            var blend = (hkbBlenderGenerator)states[1];
                            blend.m_variableBindingSet = null;
                            blend.m_indexOfSyncMasterChild = config.GetProperty("master").GetInt16();
                            blend.m_children[0].m_weight = 1;
                            blend.m_children[0].m_worldFromModelWeight = mixedBlend ? config.GetProperty("world").GetSingle() : 0;
                            blend.m_children[1].m_generator = mixedBlend ? nodes[3] : other;
                            for (int j = 0; j < 2; j++)
                                blend.m_children[j].m_boneWeights = new() { m_boneWeights = [config.GetProperty("masks")[j].GetSingle()] };
                        }
                    }
                    graph.m_selfTransitionMode = child.m_selfTransitionMode = machineWords.GetProperty("mode").GetSByte();
                }
                if (hierarchy.TryGetProperty("grand", out var grand))
                {
                    var inner = Inner("grand", 97, 64, grand.GetProperty("event").GetInt32(),
                        grand.GetProperty("fade").GetBoolean(), nodes[1], nodes[4]);
                    if (grand.TryGetProperty("pairs", out _))
                    {
                        foreach (var state in child.m_states)
                        {
                            var pair = (hkbBlenderGenerator)state.m_generator!;
                            pair.m_variableBindingSet = null;
                            pair.m_children[0].m_weight = pair.m_children[0].m_worldFromModelWeight = 1;
                            pair.m_children[0].m_generator = inner;
                        }
                    }
                    else child.m_states[0].m_generator = inner;
                    if (child.m_wildcardTransitions != null && !nestedTarget)
                    {
                        inner.m_wildcardTransitions = child.m_wildcardTransitions;
                        child.m_wildcardTransitions = null;
                    }
                    var into = child.m_states[1].m_transitions!.m_transitions[0];
                    var away = child.m_states[0].m_transitions!.m_transitions[0];
                    into.m_toNestedStateId = grand.GetProperty("target").GetInt32();
                    if (into.m_toNestedStateId >= 0) into.m_flags = 8192;
                    away.m_fromNestedStateId = grand.GetProperty("guard").GetInt32();
                    if (away.m_fromNestedStateId >= 0) away.m_flags = 4096;
                    if (grand.TryGetProperty("reverse", out var reverse) && reverse.GetBoolean())
                    {
                        child.m_states = child.m_states.Reverse().ToArray();
                        inner.m_states = inner.m_states.Reverse().ToArray();
                    }
                }
                if (hierarchy.TryGetProperty("timers", out var timers) && timers.ValueKind == JsonValueKind.Object)
                    for (int j = 0; j < child.m_states.Count; j++)
                        child.m_states[j].m_generator = Wrap(nodes[j+1], timers, j);
                if (selectedMachine || switchMachines)
                    graph.m_states[2].m_generator = nodes[5];
                else if (hierarchy.TryGetProperty("arm", out _))
                {
                    var owner = (hkbBlenderGenerator)states[1];
                    if (hierarchy.TryGetProperty("depth", out var levels))
                        for (int j = 1; j < levels.GetInt32(); j++)
                            owner = (hkbBlenderGenerator)owner.m_children[0].m_generator!;
                    if (driveArms)
                    {
                        driveWrappers[0].m_generator = child;
                        var descriptor = owner.m_children[1];
                        if (spec.TryGetProperty("differenceSlot", out var slot))
                        {
                            var difference = (hkbBlenderGenerator)descriptor.m_generator!;
                            difference.m_subtractLastChild = true;
                            descriptor = difference.m_children[slot.GetInt32()];
                        }
                        driveWrappers[3].m_generator = descriptor.m_generator;
                        for (int j = 0; j < child.m_states.Count; j++)
                        {
                            driveWrappers[j+1].m_generator = nodes[j+1];
                            child.m_states[j].m_generator = driveWrappers[j+1];
                        }
                        owner.m_children[0].m_generator = driveWrappers[0];
                        descriptor.m_generator = driveWrappers[3];
                    }
                    else if (blendLatch || unwrap)
                    {
                        var latch = new hkbModifierGenerator
                        {
                            m_generator = unwrap ? owner : child, m_modifier = new BSIsActiveModifier
                            {
                                m_name = "ready", m_enable = true,
                                m_userData = unwrap ? 2UL : hierarchy.GetProperty("parallel").GetProperty("userData").GetUInt64(),
                                m_bInvertActive0 = !unwrap && hierarchy.GetProperty("parallel").GetProperty("latch").GetBoolean(),
                                m_variableBindingSet = new()
                                {
                                    m_indexOfBindingToEnable = -1,
                                    m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = 4 }]
                                }
                            }
                        };
                        if (unwrap)
                        {
                            owner.m_children[0].m_generator = child;
                            graph.m_states[1].m_generator = latch;
                        }
                        else owner.m_children[0].m_generator = latch;
                    }
                    else owner.m_children[0].m_generator = wrapped ? Wrap(child, spec, 0) : child;
                    graph.m_states[2].m_generator = unwrap ? owner : nodes[directional ? 0 : parallel ? 5 : 3];
                    if (transfer != null)
                    {
                        var next = (hkbBlenderGenerator)states[5];
                        graph.m_states[2].m_generator = next;
                        next.m_variableBindingSet = null;
                        next.m_children[0].m_weight = next.m_children[0].m_worldFromModelWeight = 1;
                        for (int j = 0; j < 2; j++)
                            next.m_children[j].m_boneWeights = owner.m_children[1-j].m_boneWeights;
                        var wrapper = (hkbModifierGenerator)owner.m_children[0].m_generator!;
                        next.m_children[0].m_generator = transfer is "out" or "direct" ? child :
                            new hkbModifierGenerator { m_modifier = wrapper.m_modifier, m_generator = child };
                        if (transfer is "in" or "direct") owner.m_children[0].m_generator = child;
                    }
                }
                else if (sharedDrives)
                {
                    graph.m_states[0].m_generator = nodes[0];
                    ((hkbModifierGenerator)states[0]).m_generator = child;
                    graph.m_states[1].m_generator = states[0];
                    graph.m_states[2].m_generator = states[3];
                    for (int j = 0; j < child.m_states.Count; j++) child.m_states[j].m_generator = states[j+1];
                }
                else
                {
                    graph.m_states[1].m_generator = wrapped && !innerControls ? Wrap(child, spec, 0) : child;
                    graph.m_states[2].m_generator = nodes[3];
                }
                var enter = graph.m_states[0].m_transitions!.m_transitions[0];
                var leave = graph.m_states[1].m_transitions!.m_transitions[0];
                if (unwrap)
                {
                    var effect = (hkbBlendingTransitionEffect)leave.m_transition!;
                    effect.m_duration = hierarchy.GetProperty("parallel").GetProperty("unwrap").GetSingle();
                    effect.m_selfTransitionMode = 1;
                }
                enter.m_toNestedStateId = hierarchy.GetProperty("target").GetInt32();
                if (enter.m_toNestedStateId >= 0) enter.m_flags = 8192;
                leave.m_fromNestedStateId = hierarchy.GetProperty("guard").GetInt32();
                if (leave.m_fromNestedStateId >= 0) leave.m_flags = 4096;
                leave.m_eventId = hierarchy.GetProperty("event").GetInt32();
                if (hierarchy.TryGetProperty("self", out var self))
                {
                    leave.m_toStateId = 1;
                    leave.m_toNestedStateId = self.GetInt32();
                    leave.m_flags = (short)(leave.m_toNestedStateId >= 0 ? 0x2100 : 0x100);
                    if (hierarchy.GetProperty("missing").GetBoolean()) child.m_states[0].m_transitions = null;
                    if (hierarchy.TryGetProperty("later", out var later))
                    {
                        var blend = Effect(2)!;
                        blend.m_selfTransitionMode = 3;
                        graph.m_states[1].m_transitions!.m_transitions = [leave, new()
                        {
                            m_eventId = 7, m_toStateId = 1, m_toNestedStateId = later.GetInt32(),
                            m_flags = (short)(later.GetInt32() >= 0 ? 0x2100 : 0x100), m_transition = blend
                        }];
                    }
                }
                var back = graph.m_states[2].m_transitions!.m_transitions[0];
                back.m_eventId = 3;
                back.m_toStateId = 0;
                if (linked != null)
                {
                    int[] order = hierarchy.TryGetProperty("rates", out var rates) ? rates.Deserialize<int[]>()! : [];
                    hkbBehaviorGraph File(hkbStateMachine machine, IEnumerable<int> ids, int[] order) => new()
                    {
                        m_rootGenerator = machine, m_data = new()
                        {
                            m_stringData = new()
                            {
                                m_eventNames = ids.Select(i => i.ToString()).ToArray(),
                                m_variableNames = guardedGlobal ? ["state"] : order.Select(i => $"v{i}").ToArray()
                            },
                            m_variableInfos = guardedGlobal ? [new() { m_type = 3 }] :
                                order.Select(_ => new hkbVariableInfo { m_type = 4 }).ToArray()
                        }
                    };
                    var reference = new hkbBehaviorReferenceGenerator { m_behaviorName = "child.hkx" };
                    graph.m_states[1].m_generator = wrapped ? Wrap(reference, spec, 0) : reference;
                    links = new(File(graph, Enumerable.Range(0, 100), [.. Enumerable.Range(0, order.Length)]),
                        _ => File(child, linked, order));
                    for (int j = 0; j < order.Length; j++) links.Words.Set(j, variables.Real(j));
                    variables = links.Words;
                }
                if (hierarchy.TryGetProperty("sibling", out var sibling))
                {
                    var other = Inner("sibling", 97, 64, sibling.GetProperty("event").GetInt32(),
                        sibling.GetProperty("fade").GetBoolean(), nodes[3], nodes[4]);
                    if (interruptGlobal)
                    {
                        enter.m_flags = hierarchy.GetProperty("wild").GetProperty("interrupt").GetInt16();
                        leave.m_priority = hierarchy.GetProperty("wild").GetProperty("overridePriority").GetInt16();
                        other.m_wildcardTransitions = child.m_wildcardTransitions;
                        child.m_wildcardTransitions = null;
                    }
                    if (competing)
                    {
                        var pair = hierarchy.GetProperty("wild");
                        var e = pair.GetProperty("other");
                        other.m_wildcardTransitions = new() { m_transitions = [new()
                        {
                            m_eventId = e[0].GetInt32(), m_toStateId = e[1].GetInt32(), m_priority = e[2].GetInt16(),
                            m_flags = e[3].GetInt16(), m_transition = pair.GetProperty("otherFade").GetBoolean() ? Effect(3) : null,
                            m_condition = guardedGlobal ? new hkbExpressionCondition
                                { m_expression = pair.GetProperty("texts")[1].GetString()! } : null
                        }] };
                    }
                    if (sharedOverlay)
                    {
                        var config = hierarchy.GetProperty("sharedOverlay");
                        for (int j = 0; j < 2; j++)
                        {
                            var blend = (hkbBlenderGenerator)states[1+2*j];
                            blend.m_variableBindingSet = null;
                            for (int k = 0; k < 2; k++)
                            {
                                var slot = blend.m_children[k];
                                slot.m_weight = 1;
                                slot.m_worldFromModelWeight = config.GetProperty("world")[j][k].GetSingle();
                                slot.m_boneWeights = new() { m_boneWeights = [config.GetProperty("masks")[j][k].GetSingle()] };
                            }
                            if (j+1 == config.GetProperty("machine").GetInt32())
                                blend.m_children[0].m_generator = Inner("common", 96, 80, 18, false, nodes[1+2*j], nodes[4]);
                        }
                        other.m_states[0].m_generator = states[3];
                        graph.m_states[2].m_generator = other;
                        graph.m_states[3].m_generator = nodes[3];
                    }
                    else if (trees)
                    {
                        ((hkbBlenderGenerator)states[3]).m_children[0].m_generator = other;
                        graph.m_states[2].m_generator = states[3];
                        graph.m_states[3].m_generator = nodes[3];
                    }
                    else graph.m_states[2].m_generator = other;
                    if (wrappedGlobals)
                    {
                        armOutput = 4;
                        variables = Variables.Of(new hkbBehaviorGraph
                        {
                            m_data = new() { m_variableInfos = Enumerable.Range(0, 5)
                                .Select(j => new hkbVariableInfo { m_type = (sbyte)(j == 4 ? 0 : 4) }).ToArray() }
                        });
                        enter.m_toStateId = 3;
                        enter.m_transition = null;
                        graph.m_states[3].m_generator = Inner("source", 96, 80, 17, false, nodes[5], nodes[0]);
                        var latches = Enumerable.Range(0, 3).Select(j => new BSIsActiveModifier
                        {
                            m_enable = true, m_bInvertActive0 = j == 1, m_name = $"latch{j}",
                            m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                                m_bindings = [new() { m_memberPath = "bIsActive0", m_variableIndex = 4, m_bitIndex = -1 }] }
                        }).ToArray();
                        for (int j = 0; j < latches.Length; j++)
                        {
                            var state = graph.m_states[j+1];
                            state.m_generator = new hkbModifierGenerator { m_generator = state.m_generator,
                                m_modifier = latches[hierarchy.GetProperty("wild").GetProperty("latches")[j].GetInt32()] };
                        }
                    }
                    leave.m_toNestedStateId = sibling.GetProperty("target").GetInt32();
                    if (leave.m_toNestedStateId >= 0) leave.m_flags |= 8192;
                    back.m_fromNestedStateId = sibling.GetProperty("guard").GetInt32();
                    if (back.m_fromNestedStateId >= 0) back.m_flags |= 4096;
                }
            }
            else if (seconds == 0 && !(trees && tree.TryGetProperty("stayOnEntry", out var stay) && stay.GetBoolean()))
                graph.m_states[1].m_transitions!.m_transitions.Add(new() { m_eventId = 21, m_toStateId = 3 });
            bool notifications = test.TryGetProperty("payloads", out var payloads);
            if (notifications) InstallPayloads(graph, payloads);
            var player = new MachinePlayer(graph, variables, Resolve, int.Parse, properties: properties,
                cloneModifiers: clone, speeds: speed && spec.GetProperty("speed").GetString() != "active"
                    ? new SpeedProjectBlock() : speedBlock,
                ragdollBoneCount: sharedDrives ? 3 : null,
                ragdollBodyMap: contacts ? spec.GetProperty("bodyMap").Deserialize<int[]>() : null, links: links);
            bool onceExpressions = evaluate && spec.TryGetProperty("once", out _);
            if (onceExpressions)
            {
                var initial = test.GetProperty("rows")[0][13][5];
                var evaluated = player.InitialExpressions;
                if (!evaluated.Where(e => e.Statement == 0).Select(e => int.Parse(e.Modifier))
                        .SequenceEqual(initial[0].Deserialize<int[]>()!) ||
                    !evaluated.Select(e => (variables.IndexOf(e.Variable!), unchecked((uint)e.Word!.Value)))
                        .SequenceEqual(initial[1].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetUInt32()))) ||
                    !Enumerable.Range(0, variables.Count).Select(k => unchecked((uint)variables.Word(k)))
                        .SequenceEqual(initial[2].Deserialize<uint[]>()!) ||
                    !evaluated.Select(e => e.ResultBits).SequenceEqual(initial[3].Deserialize<int[]>()!))
                    throw new InvalidDataException($"Initial expressions {spec}: native {initial}, managed " +
                        JsonSerializer.Serialize(evaluated));
                check("BBAEB0 initial statements", evaluated.Count, initial[3].GetArrayLength(), 0);
            }
            int i = 0;
            bool deadlines = test.TryGetProperty("horizons", out var horizons);
            void Scan()
            {
                var sample = horizons[i];
                var controls = player.ActiveHorizons.Where(c => c.Horizon.Cues.Count > 0).Select(c =>
                    (int.Parse(c.Clip), c.Horizon.Local, c.Horizon.Speed)).ToArray();
                float deadline = player.Deadline();
                if (!controls.SequenceEqual(sample[1].EnumerateArray().Select(c =>
                        (c[0].GetInt32(), c[1].GetSingle(), c[2].GetSingle()))) || deadline != sample[0].GetSingle())
                    throw new InvalidDataException($"Graph deadline {i}: {deadline} [{string.Join(", ", controls)}] vs {sample}.");
                check("BE03D0 live deadline", deadline, sample[0].GetSingle(), 0);
            }
            if (deadlines) Scan();
            foreach (var frame in test.GetProperty("frames").EnumerateArray())
            {
                if (look)
                {
                    var v = frame[2][1];
                    variables.Set(0, frame[2][0].GetInt32());
                    variables.SetVector(1, new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle(), v[3].GetSingle()));
                    variables.Set(2, frame[2][2].GetSingle());
                    variables.Set(4, frame[2][3].GetInt32());
                }
                else if (damping || turn)
                {
                    var raw = frame[2][0];
                    if (vectorDamping)
                        variables.SetVector(0, new(raw[0].GetSingle(), raw[1].GetSingle(), raw[2].GetSingle(), raw[3].GetSingle()));
                    else variables.Set(0, raw.GetSingle());
                    variables.Set(1, frame[2][1].GetSingle());
                    variables.Set(4, frame[2][2].GetInt32());
                }
                else if (selectedMachine || hands != null || splitMachine || directional)
                {
                    for (int j = 6; j < variables.Count; j++) variables.Set(j, frame[2][j-6].GetSingle());
                }
                else if (bound || trees && !scalar && !parallel)
                    for (int j = 0; j < variables.Count && j != armOutput; j++) variables.Set(j, frame[2][j].GetSingle());
                else if (speed || interp)
                {
                    if (speed) variables.Set(0, frame[2][0].GetInt32());
                    else variables.Set(0, frame[2][0].GetSingle());
                    variables.Set(1, frame[2][1].GetSingle());
                    variables.Set(2, frame[2][2].GetSingle());
                    variables.Set(4, frame[2][3].GetInt32());
                }
                else if (edges)
                    for (int j = 0; j < variables.Count; j++) variables.Set(j, frame[2][j].GetInt32());
                else if (evaluate)
                {
                    if (frame[2].ValueKind == JsonValueKind.Array)
                        for (int j = 0; j < variables.Count; j++) variables.Set(j, frame[2][j].GetSingle());
                    else variables.Set(0, frame[2].GetSingle());
                }
                else if (enables)
                {
                    variables.Set(0, frame[2][0].GetInt32());
                    variables.Set(1, frame[2][1].GetInt32());
                }
                else if (guardedGlobal || stanceCounter || wrapped && !nested && !signals && !contacts && !sharedDrives)
                    variables.Set(0, frame[2].GetInt32());
                // Plain timer/latch schedules stop after ADAE70. ParallelJob
                // also runs C41730, so its writes include the generation pass.
                bool generate = look ? frame[2][4].GetSingle() == 0 :
                    damping || turn ? frame[2][3].GetSingle() == 0 :
                    parallel || sharedDrives || generateLatch || !wrappedGlobals && !wrapped;
                var result = player.Step(frame[1].GetSingle(), frame[0].Deserialize<int[]>()!, 0,
                    generateModifiers: generate,
                    contacts: contacts ? frame[2].EnumerateArray().Select(c =>
                        new RagdollContact(c[0].GetInt32(), c[1].GetInt32(), c[2].GetSingle())).ToArray() : null);
                var row = test.GetProperty("rows")[i++];
                if (deadlines) Scan();
                bool state = player.Runtime.Current.m_stateId == row[0].GetInt32() &&
                    player.Runtime.TimeInState == row[1].GetSingle();
                var clocks = trees ? player.ActiveClocks.Select(c => (int.Parse(c.Clip), c.Local)).ToArray() :
                    result.Pose.Clocks.Reverse().Select(c => (int.Parse(c.Clip), (float)c.Local)).ToArray();
                bool clock = clocks.SequenceEqual(row[2].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetSingle())));
                if (ping) check("59253 ping-pong graph", clock ? 1 : 0, 1, 0);
                else if (enforced != null) check("59253 enforced graph", clock ? 1 : 0, 1, 0);
                else if (test.TryGetProperty("trims", out var trim) && trim.ValueKind == JsonValueKind.Array)
                    check("59253 trimmed graph", clock ? 1 : 0, 1, 0);
                bool queued = result.Queued.SequenceEqual(row[3].Deserialize<int[]>()!);
                bool before = result.Before.Select(e => e.EventId).SequenceEqual(row[4].Deserialize<int[]>()!);
                bool after = result.After.Select(e => e.EventId).SequenceEqual(row[5].Deserialize<int[]>()!);
                if (notifications || linkedNotifications || stanceCounter || modifierStrings)
                {
                    var observed = linkedNotifications ? row[14][5] : stanceCounter ? row[13][4] :
                        modifierStrings ? row[13][row[13].GetArrayLength()-1] : row[13];
                    var delivered = result.Before.Concat(result.After).SelectMany(e =>
                        Enumerable.Repeat(e.Payload, (e.SkippedRoot ? 0 : 1) + (e.Child.HasValue ? 1 : 0))).ToArray();
                    if (!delivered.SequenceEqual(observed[0].Deserialize<string?[]>()!) ||
                        !result.PendingEvents.Select(e => e.Payload).SequenceEqual(observed[1].Deserialize<string?[]>()!))
                        throw new InvalidDataException($"Notification step {i}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { delivered, result.PendingEvents }));
                    check(linkedNotifications ? "AF2940 linked payloads" : stanceCounter ? "BB71B8 counter and exit payloads" :
                        modifierStrings ? (look ? "BBEF36 look payloads" : contacts ? "BB2433 contact payloads" :
                            edges ? "BB7A6E edge payloads" : "B1908D alarm payloads") :
                        "AF2940 notification payloads", delivered.Length,
                        observed[0].GetArrayLength(), 0);
                }
                var entered = result.Activated.Select(int.Parse).ToArray();
                var exited = result.Deactivated.Select(int.Parse).ToArray();
                var updates = result.ClipUpdates.Select(e => int.Parse(e.Clip)).ToArray();
                bool order = updates.SequenceEqual(row[8].Deserialize<int[]>()!) &&
                    updates.SequenceEqual(result.Entries.Select(e => int.Parse(e.Clip)));
                var deltas = result.ClipUpdates.Select(c => c.Delta).ToArray();
                bool clipSteps = deltas.SequenceEqual(row[11].Deserialize<float[]>()!);
                bool effectSteps = result.NestedUpdates.SelectMany(u => u.EffectSteps).Concat(result.EffectSteps)
                    .SequenceEqual(row[12].Deserialize<float[]>()!);
                bool targets = player.Runtime.ActiveTargets.SequenceEqual(row[9].Deserialize<int[]>()!);
                bool ages = player.Runtime.ActiveAges.SequenceEqual(row[10].Deserialize<float[]>()!);
                if (durationInput)
                {
                    var effects = player.Runtime.ActiveDurations.Zip(player.Runtime.ActiveRemaining).ToArray();
                    var timings = row[row.GetArrayLength() - 2];
                    if (effects.Length != timings.GetArrayLength()) throw new InvalidDataException($"Effect count at step {i}: native {row}, managed {effects.Length}.");
                    for (int j = 0; j < effects.Length; j++)
                    {
                        var (duration, remaining) = effects[j];
                        check(nested ? "AF4A70 global duration" : "B1B750 duration", duration, timings[j][0].GetSingle(), 0);
                        if (remaining != timings[j][1].GetSingle())
                            throw new InvalidDataException($"Step {i} effect {j} mode {endMode} sync {sync}, frame {frame}: native {row}, managed remaining {remaining:R}.");
                        check($"B1C160 remaining {endMode}", remaining, timings[j][1].GetSingle(), 0);
                        if (effectFields.Contains(84))
                            check("B1BF8D bound fraction", player.Runtime.ActiveStartFractions.ElementAt(j), timings[j][2].GetSingle(), 0);
                    }
                }
                bool enter = entered.SequenceEqual(row[6].Deserialize<int[]>()!);
                bool exit = exited.SequenceEqual(row[7].Deserialize<int[]>()!);
                if (!(enter && exit && state && clock && queued && before && after && order && targets && ages && clipSteps && effectSteps))
                    throw new InvalidDataException($"Graph step {i}, tree {(trees ? tree.ToString() : "-")}, capacity {graph.m_maxSimultaneousTransitions}, " +
                        $"reentry {test.GetProperty("reentry")}, flags {test.GetProperty("flags")}, cues {test.GetProperty("cues")}, " +
                        $"loop {test.GetProperty("loop")}, rate {test.GetProperty("rate")}, " +
                        $"markers {test.GetProperty("markers")}, sync {sync}, frame {frame}: native {row}, managed " +
                        JsonSerializer.Serialize(new object[] { player.Runtime.Current.m_stateId, player.Runtime.TimeInState,
                            clocks.Select(c => new[] { c.Item1, c.Item2 }), result.Queued, result.Before.Select(e => e.EventId),
                            result.After.Select(e => e.EventId), entered, exited, updates, player.Runtime.ActiveTargets,
                            player.Runtime.ActiveAges, deltas, result.NestedUpdates.SelectMany(u => u.EffectSteps).Concat(result.EffectSteps),
                            result.Entries.Select(e => e.Clip) }));
                var seekRow = row[row.GetArrayLength() - 1];
                if (test.TryGetProperty("traceModes", out var traceModes) && traceModes.GetBoolean())
                {
                    var samples = player.ActiveControls.ToArray();
                    var expected = row[row.GetArrayLength() - 2];
                    if (samples.Length != expected.GetArrayLength()) throw new InvalidDataException("Mode control count.");
                    for (int j = 0; j < samples.Length; j++)
                    {
                        var c = samples[j];
                        var v = expected[j];
                        var echoes = v[1].EnumerateArray().Select(e =>
                            new PoseEcho(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle()));
                        if (!c.Echoes.SequenceEqual(echoes) || c.Elapsed != v[0].GetSingle() || c.Finished != v[2].GetBoolean() ||
                            c.WrapParity != v[3].GetBoolean() || c.Returning != (ping && c.WrapParity) ||
                            c.Clip != row[2][j][0].ToString())
                            throw new InvalidDataException($"Mode graph step {i}, sync {sync}: {c} vs {v}.");
                        check(cycle < 4 || defaultTurn ? "59253 returning clip" : "59253 synchronized modes", c.Elapsed, v[0].GetSingle(), 0);
                    }
                }
                var seeks = seekRow.EnumerateArray().Select(v => new ClipSeek(v[0].ToString(), v[1].GetSingle()));
                if (!result.Seeks.SequenceEqual(seeks))
                    throw new InvalidDataException($"Graph step {i}, sync {sync}, fraction {test.GetProperty("fraction")}, " +
                        $"seeks: native {seekRow}, managed {JsonSerializer.Serialize(result.Seeks)}.");
                if (nested)
                {
                    var observed = row[14];
                    if (wrappedGlobals)
                    {
                        var values = observed[5][3].Deserialize<int[]>()!;
                        if (!result.Writes.Select(w => w.Value ? 1 : 0).SequenceEqual(values) ||
                            variables.Word(4) != observed[5][2].GetInt32())
                            throw new InvalidDataException($"Global latch step {i}, {hierarchy}: native {observed}, managed {JsonSerializer.Serialize(result.Writes)}");
                        check("ACFFDC sibling latch writes", result.Writes.Length, values.Length, 0);
                    }
                    if (competing)
                    {
                        var attempts = result.Before.Concat(result.After).SelectMany(e => e.GlobalAttempts ?? []).ToArray();
                        var forced = attempts.Where(a => a.EntryState.HasValue)
                            .Select(a => (Level(a.Owner), (a.EntryState!.Value - 22)/10));
                        if (!forced.SequenceEqual(observed[6].EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetInt32()))) ||
                            guardedGlobal && !attempts.Select(a => a.Condition!.Value).SequenceEqual(observed[5].Deserialize<bool[]>()!))
                            throw new InvalidDataException($"Competing globals {i}: native {observed}, managed {JsonSerializer.Serialize(attempts)}");
                        check("ACFFDC competing owners", forced.Count(), observed[6].GetArrayLength(), 0);
                    }
                    else if (guardedGlobal)
                    {
                        var decisions = result.Before.Concat(result.After).Where(e => e.GlobalCondition.HasValue)
                            .Select(e => e.GlobalCondition!.Value).ToArray();
                        if (!decisions.SequenceEqual(observed[5].Deserialize<bool[]>()!))
                            throw new InvalidDataException($"Global guard step {i}, {hierarchy}: native {observed[5]}, managed {JsonSerializer.Serialize(decisions)}");
                        check("ACFFB3 global decisions", decisions.Length, observed[5].GetArrayLength(), 0);
                    }
                    if (outputWords)
                    {
                        var copies = observed[5];
                        var machineCopies = copies[0].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetInt32()));
                        if (blendLatch || unwrap)
                        {
                            var values = machineCopies.Where(c => c.Item1 == 4).Select(c => c.Item2);
                            if (!result.Writes.Select(w => w.Value ? 1 : 0).SequenceEqual(values) ||
                                result.Writes.Count(w => w.Pass == ModifierPass.Generate) != copies[5].GetInt32())
                                throw new InvalidDataException($"Arm latch step {i}, {hierarchy}: native {copies}, managed {JsonSerializer.Serialize(result.Writes)}");
                            check("BB8550 blender arm latch", result.Writes.Length, values.Count(), 0);
                            machineCopies = machineCopies.Where(c => c.Item1 != 4);
                        }
                        if (!result.MachineWrites.Select(w => (variables.IndexOf(w.Variable), w.Value)).SequenceEqual(
                                machineCopies) ||
                            !Enumerable.Range(0, parallel ? 6 : 4).Select(variables.Word).SequenceEqual(copies[1].Deserialize<int[]>()!))
                            throw new InvalidDataException($"Machine outputs step {i}, {machineWords}: native {copies}, " +
                                $"managed {JsonSerializer.Serialize(result.MachineWrites)}.");
                        check("ADBA30 machine outputs", result.MachineWrites.Length, machineCopies.Count(), 0);
                        if (directional && variables.Space.RandomState != copies[5].GetUInt32())
                            throw new InvalidDataException($"Directional RNG step {i}: native {copies[5]}, managed {variables.Space.RandomState}.");
                        if (parallel) check(hands != null ? "65198 machine selector pose" :
                            directional ? "65198 directional machine pose" :
                            unwrap ? "65198 unwrapped machine pose" :
                            splitMachine ? "65198 split machine pose" :
                            repeatedMachine ? "65198 repeated machine pose" :
                            transfer != null ? "65198 transferred machine pose" : mixedBlend ? "65198 mixed blender pose" :
                            switchMachines ? "65198 switch machine pose" : mixedMachine ? "65198 mixed selector pose" :
                            selectedMachine ? "65198 selected machine pose" : "65198 parallel pose",
                            result.Pose.Local[0].Translation.X, copies[2].GetSingle(), 0);
                        if (sharedMachine)
                        {
                            if (!result.Turns.Select(t => t.Radians).SequenceEqual(copies[4].Deserialize<float[]>()!))
                                throw new InvalidDataException($"Shared turn {i}: native {copies[4]}, managed {JsonSerializer.Serialize(result.Turns)}");
                            var q = copies[3].Deserialize<float[]>()!;
                            var rotation = new Quaternion(q[0], q[1], q[2], q[3]);
                            check("65198 shared machine world", (result.Pose.WorldFromIdentity!.Value.Rotation - rotation).Length(), 0, 0);
                        }
                    }
                    var child = player.Nested;
                    if (hierarchy.TryGetProperty("wild", out var route) && route.TryGetProperty("initiate", out _) &&
                        !(child?.Pending ?? []).SequenceEqual(observed[6].Deserialize<int[]>()!))
                        throw new InvalidDataException($"Child pending targets step {i}: native {observed[6]}, managed {JsonSerializer.Serialize(child)}.");
                    bool siblings = selectedMachine || hierarchy.TryGetProperty("sibling", out _);
                    static int Level(string name) => name switch
                    {
                        "child" => 1, "grand" or "sibling" or "direction0" => 2,
                        "common" or "source" or "direction1" => 3, "direction2" => 4,
                        _ => throw new InvalidDataException(name)
                    };
                    static IEnumerable<(int, int EventId)> Delivery(DispatchResult e)
                    {
                        for (var c = e.Child; c is { } item; c = item.Sibling)
                        {
                            if (item.Child is { } grand) yield return (Level(grand.Machine), grand.LocalEventId);
                            yield return (Level(item.Machine), item.LocalEventId);
                        }
                        if (!e.SkippedRoot) yield return (0, e.EventId);
                    }
                    var deliveries = result.Before.Concat(result.After).SelectMany(Delivery);
                    static bool Matches(NestedState? c, JsonElement r) => c == null ? r.ValueKind == JsonValueKind.Null :
                        r.ValueKind == JsonValueKind.Array && c.Id == r[0].GetInt32() &&
                        c.TimeInState == r[1].GetSingle() && c.PreviousId == r[2].GetInt32() &&
                        c.Active.Zip(c.Ages).SequenceEqual(r[3].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetSingle())));
                    var second = siblings ? (child?.Machine == "sibling" ? child : null) :
                        parallel && !defaultTurn ? child?.Sibling : child?.Child;
                    if (sharedOverlay)
                    {
                        check("65198 shared overlay pose", result.Pose.Local[0].Translation.X, observed[5][0].GetSingle(), 0);
                        var parent = hierarchy.GetProperty("sharedOverlay").GetProperty("machine").GetInt32() == 1
                            ? (second == null ? child : second.Sibling) : second;
                        if (observed[0].GetArrayLength() > 2 && !Matches(parent?.Child, observed[0][2]))
                            throw new InvalidDataException($"Overlay arm step {i}: native {observed}, managed {parent?.Child}.");
                    }
                    bool MatchSiblings()
                    {
                        var live = child;
                        // State 3 is the oldest source, then 1, then 2.
                        foreach (int level in directional ? new[] { 1, 2, 3, 4 } : new[] { 2, 1, 3 })
                        {
                            if (observed[0][level-1].ValueKind == JsonValueKind.Null) continue;
                            if (live == null || Level(live.Machine) != level || !Matches(live, observed[0][level-1])) return false;
                            live = live.Sibling;
                        }
                        return live == null;
                    }
                    if ((wrappedGlobals || directional ? !MatchSiblings() : !Matches(siblings && second != null ? second.Sibling : child, observed[0][0])) ||
                        (!wrappedGlobals && !directional && observed[0].GetArrayLength() > 1 && !Matches(second, observed[0][1])) ||
                        (commonChild && (!Matches(child?.Child, observed[0][2]) || second?.Child != null)) ||
                        !deliveries.SequenceEqual(observed[1].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetInt32()))) ||
                        !result.NestedUpdates.Select(u => (Level(u.Machine), u.Delta)).Append((0, frame[1].GetSingle()))
                            .SequenceEqual(observed[2].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetSingle()))) ||
                        !result.NestedLifetimes.Select(l => (Level(l.Machine), l.Entering))
                            .SequenceEqual(observed[3].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetBoolean()))) ||
                        !result.NestedLifetimes.Where(l => l.EntryIndex.HasValue).Select(l => (Level(l.Machine), l.EntryIndex!.Value))
                            .Concat(result.NestedUpdates.Where(u => u.EntryIndex.HasValue).Select(u => (Level(u.Machine), u.EntryIndex!.Value)))
                            .SequenceEqual(observed[4].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetInt32()))))
                        throw new InvalidDataException($"Graph step {i}, nested {hierarchy}, native {observed}, managed " +
                            JsonSerializer.Serialize(new { child, result.Before, result.After, result.NestedLifetimes, result.NestedUpdates }));
                    check(hierarchy.TryGetProperty("returnParents", out _) ? "AD0EA0 nested clip returns" :
                        hierarchy.TryGetProperty("self", out _) ? "AF3790 machine reentry" :
                        directional ? "58510 directional machines" :
                        unwrap ? "58510 unwrapped machine" :
                        splitMachine ? "58510 split machine" :
                        hands != null ? $"58510 machine selector {hands}" : repeatedMachine ? "58510 repeated machine" :
                        selectedOverlay ? "58510 selected switch" : mixedSwitch ? "58510 mixed switch" :
                        transfer != null ? "58510 transferred machine" : mixedBlend ? "58510 mixed blender" :
                        directDefault ? "58510 switch direct default" :
                        defaultTurn ? "58510 switch default turn" : commonChild ? "58510 common child" : switchMachines ? "58510 switch machines" :
                        mixedMachine ? "58510 mixed selector" : selectedMachine ? "58510 selected machines" :
                        parallel ? "58510 parallel arms" :
                        hierarchy.TryGetProperty("wild", out var lookup) && lookup.TryGetProperty("initiate", out _) ?
                            "AF7CE0 nested initiation" : linked != null && durationInput ? "AF15BA linked effect scope" :
                        interruptGlobal ? "AD0362 global interruption" : eventless ? "AD0A70 eventless registration" :
                        parentEffects ? "AF56F0 parent effect" :
                        nestedTarget ? "AF7258 global nested target" : hierarchy.TryGetProperty("wild", out _) ?
                            hierarchy.TryGetProperty("grand", out _) ? "AD0277 deep global entries" : "AD01B0 global entries" :
                        links != null ? hierarchy.GetProperty("target").GetInt32() >= 0 ? "AF7339 linked entries" :
                        bound ? "B1ECD2 linked rates" : "ACFC70 linked machines" :
                        sharedOverlay ? "58510 shared overlay" : siblings && trees ? "58510 sibling arms" : siblings ? "58510 sibling machines" :
                        hierarchy.TryGetProperty("depth", out _) ? "58510 wrapped machine arm" :
                        hierarchy.TryGetProperty("arm", out _) ? "58510 machine arm" :
                        observed[0].GetArrayLength() > 1 ? "58510 three levels" :
                        trees ? "58510 nested trees" : "58510 nested graph", clocks.Length, row[2].GetArrayLength(), 0);
                    for (int j = 0; j < result.Seeks.Length; j++)
                        check("59259 nested seek", result.Seeks[j].SyncSeconds, seekRow[j][1].GetSingle(), 0);
                    foreach (var delivery in deliveries.Zip(observed[1].EnumerateArray()))
                        check("59336 nested dispatch", delivery.First.EventId, delivery.Second[1].GetInt32(), 0);
                    for (int j = 0; j < result.NestedUpdates.Length; j++)
                        check("59335 child delta", result.NestedUpdates[j].Delta, observed[2][j][1].GetSingle(), 0);
                }
                if (turn)
                {
                    var observed = row[13];
                    if (!result.Turns.Select(t => (t.Modifier, t.Radians)).SequenceEqual(
                            observed[0].EnumerateArray().Select(v => (v[0].GetString()!, v[1].GetSingle()))))
                        throw new InvalidDataException($"Turn frame {i}, {spec}, {frame}: native {observed[0]}, " +
                            $"managed {JsonSerializer.Serialize(result.Turns)}");
                    check("58510 turn graph", result.Turns.Length, observed[0].GetArrayLength(), 0);
                    if (observed[1].ValueKind == JsonValueKind.Null) continue;
                    var world = result.Pose.WorldFromIdentity!.Value;
                    var expected = Read(observed[1][0]);
                    if (world.Translation != expected.Translation || world.Scale != expected.Scale ||
                        result.Pose.Extracted != Read(observed[1][1]) || result.Pose.Local[0] != Read(observed[1][2]))
                        throw new InvalidDataException($"Turn tracks at {i}: {observed[1]}");
                    check("65198 turn world", (world.Rotation - expected.Rotation).Length(), 0, 0);
                    continue;
                }
                if (look)
                {
                    var observed = row[13];
                    var expected = observed[1].Deserialize<int[]>()!;
                    if (result.Looks.Length != observed[0].GetArrayLength() ||
                        !result.Writes.Select(w => w.Value ? 1 : 0).SequenceEqual(expected) ||
                        (i == 1 && !player.InitialWrites.Select(w => w.Value ? 1 : 0).SequenceEqual(observed[2].Deserialize<int[]>()!)) ||
                        variables.Word(3) != observed[3].GetInt32() ||
                        result.Writes.Count(w => w.Pass != ModifierPass.Generate) != observed[4].GetInt32())
                        throw new InvalidDataException($"Look frame {i}, {spec}, {frame}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { player.InitialWrites, result.Writes, result.Looks }));
                    check("58510 look graph", result.Looks.Length, observed[0].GetArrayLength(), 0);
                    for (int j = 0; j < expected.Length; j++)
                        check("60022 outside writes", result.Writes[j].Value ? 1 : 0, expected[j], 0);
                    for (int j = 0; j < result.Looks.Length; j++)
                    {
                        var v = observed[0][j];
                        var sample = result.Looks[j];
                        if (sample.Modifier != v[0].GetString() || sample.Target !=
                            new Vector4(v[2].GetSingle(), v[3].GetSingle(), v[4].GetSingle(), v[5].GetSingle()))
                            throw new InvalidDataException($"Look target mismatch: {v} vs {sample}");
                        check("63277 look delta", sample.Delta, v[1].GetSingle(), 0);
                    }
                    if (frame[2][4].GetSingle() == 0)
                    {
                        var q = observed[6].Deserialize<float[]>()!;
                        check("65198 look pose", (result.Pose.Local[0].Rotation - new Quaternion(q[0], q[1], q[2], q[3])).Length(), 0, 0);
                    }
                    continue;
                }
                if (vectorDamping)
                {
                    var observed = row[13];
                    var writes = result.VectorDampingWrites;
                    var samples = writes.Where(w => w.RawVector.HasValue).ToArray();
                    var scalars = result.DampingWrites.Where(w => w.RawValue.HasValue).ToArray();
                    static int[] Bits(Vector4 v) => [BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y),
                        BitConverter.SingleToInt32Bits(v.Z), BitConverter.SingleToInt32Bits(v.W)];
                    if (samples.Length != observed[0].GetArrayLength() || writes.Length != observed[1].GetArrayLength() ||
                        (i == 1 && !player.InitialVectorDampingWrites.SelectMany(w => Bits(w.Value))
                            .SequenceEqual(observed[2].EnumerateArray().SelectMany(v => v.Deserialize<int[]>()!))) ||
                        !Bits(variables.Vector(3)).SequenceEqual(observed[3].Deserialize<int[]>()!) ||
                        result.VectorDampingWritesBeforeGenerate != observed[4].GetInt32() ||
                        variables.Word(2) != observed[6].GetInt32() ||
                        scalars.Length != (spec.GetProperty("scalar").GetBoolean() ? samples.Length : 0))
                        throw new InvalidDataException($"Vector damping frame {i}, {spec}, {frame}: native {observed}");
                    check("65198 vector damping graph", samples.Length, observed[0].GetArrayLength(), 0);
                    for (int j = 0; j < writes.Length; j++)
                    {
                        var bits = Bits(writes[j].Value);
                        for (int k = 0; k < bits.Length; k++)
                            check("60017 vector writes", bits[k], observed[1][j][k].GetInt32(), 0);
                    }
                    for (int j = 0; j < samples.Length; j++)
                    {
                        var sample = samples[j];
                        var v = observed[0][j];
                        if (sample.Modifier != v[0].GetString() ||
                            scalars.Length > 0 && BitConverter.SingleToInt32Bits(scalars[j].Value) != v[17].GetInt32())
                            throw new InvalidDataException($"Vector damping order or scalar mismatch: {v}");
                        int[] bits = [.. Bits(sample.RawVector!.Value), .. Bits(sample.Value),
                            .. Bits(sample.ErrorSum), .. Bits(sample.PreviousError)];
                        for (int k = 0; k < bits.Length; k++)
                            check("60055 vector state", bits[k], v[k+1].GetInt32(), 0);
                    }
                    continue;
                }
                if (damping)
                {
                    var observed = row[trees ? 14 : 13];
                    var samples = result.DampingWrites.Where(w => w.RawValue.HasValue).ToArray();
                    static uint Bits(DampingWrite w) => BitConverter.SingleToUInt32Bits(w.Value);
                    var expected = observed[1].Deserialize<uint[]>()!;
                    if (samples.Length != observed[0].GetArrayLength() ||
                        !result.DampingWrites.Select(Bits).SequenceEqual(expected) ||
                        (i == 1 && !player.InitialDampingWrites.Select(Bits).SequenceEqual(observed[2].Deserialize<uint[]>()!)) ||
                        unchecked((uint)variables.Word(3)) != observed[3].GetUInt32() ||
                        result.DampingWritesBeforeGenerate != observed[4].GetInt32())
                        throw new InvalidDataException($"Damping frame {i}, {spec}, {frame}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { player.InitialDampingWrites, result.DampingWrites, result.DampingWritesBeforeGenerate }));
                    bool twist = spec.TryGetProperty("twist", out _);
                    if (twist)
                    {
                        if (!result.Twists.Select(t => (t.Modifier, BitConverter.SingleToInt32Bits(t.Degrees)))
                            .SequenceEqual(observed[6].EnumerateArray().Select(v => (v[0].GetString()!, v[1].GetInt32()))))
                            throw new InvalidDataException($"Twist order/angle mismatch: {spec}, {frame}, {observed}");
                        var q = observed[7];
                        var expectedPose = new Quaternion(q[0].GetSingle(), q[1].GetSingle(), q[2].GetSingle(), q[3].GetSingle());
                        if (frame[2][3].GetSingle() >= 0)
                            check(spec.TryGetProperty("deltaClips", out _) ? "65198 delta twist pose" :
                                armModifiers ? "65198 arm twist pose" : "65198 twist pose",
                                (result.Pose.Local[0].Rotation - expectedPose).Length(), 0, 0);
                    }
                    else check("65198 damping graph", samples.Length, observed[0].GetArrayLength(), 0);
                    for (int j = 0; j < expected.Length; j++)
                        check(twist ? "59309 twist feedback" : "59309 damping writes", Bits(result.DampingWrites[j]), expected[j], 0);
                    for (int j = 0; j < samples.Length; j++)
                    {
                        var v = observed[0][j];
                        var sample = samples[j];
                        if (sample.Modifier != v[0].GetString() ||
                            BitConverter.SingleToInt32Bits(sample.RawValue!.Value) != v[1].GetInt32())
                            throw new InvalidDataException($"Damping input mismatch: {v}");
                        check("60055 damping value", BitConverter.SingleToInt32Bits(sample.Value), v[2].GetInt32(), 0);
                        check("60055 damping sum", BitConverter.SingleToInt32Bits(sample.ErrorSum), v[3].GetInt32(), 0);
                        check("60055 damping previous", BitConverter.SingleToInt32Bits(sample.PreviousError), v[4].GetInt32(), 0);
                    }
                    if (!trees) continue;
                    // Negative offset: the native output buffer still holds
                    // the previous job. Only compare actual generated poses.
                    if (frame[2][3].GetSingle() >= 0)
                        check("58376 damping pose", result.Pose.Local[0].Translation.X, observed[5].GetSingle(), 0);
                }
                if (interp)
                {
                    var observed = row[trees ? 14 : 13];
                    var samples = result.InterpolationWrites.Where(w => w.Input.HasValue).ToArray();
                    static uint Bits(InterpolationWrite w) => BitConverter.SingleToUInt32Bits(w.Value);
                    var expected = observed[1].Deserialize<uint[]>()!;
                    if (samples.Length != observed[0].GetArrayLength() ||
                        !result.InterpolationWrites.Select(Bits).SequenceEqual(expected) ||
                        (i == 1 && !player.InitialInterpolationWrites.Select(Bits).SequenceEqual(observed[2].Deserialize<uint[]>()!)) ||
                        unchecked((uint)variables.Word(3)) != observed[3].GetUInt32())
                        throw new InvalidDataException($"Interpolation frame {i}, {spec}, {frame}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { player.InitialInterpolationWrites, result.InterpolationWrites }));
                    check("58510 interpolation graph", samples.Length, observed[0].GetArrayLength(), 0);
                    for (int j = 0; j < expected.Length; j++)
                        check("59311 interpolation writes", Bits(result.InterpolationWrites[j]), expected[j], 0);
                    for (int j = 0; j < samples.Length; j++)
                    {
                        var v = observed[0][j];
                        var input = samples[j].Input!.Value;
                        if (samples[j].Modifier != v[0].GetString() ||
                            BitConverter.SingleToInt32Bits(input.Source) != v[1].GetInt32() ||
                            BitConverter.SingleToInt32Bits(input.Target) != v[2].GetInt32() ||
                            BitConverter.SingleToInt32Bits(input.Gain) != v[4].GetInt32())
                            throw new InvalidDataException($"Interpolation input mismatch: {v}");
                        check("63244 interpolation value", BitConverter.SingleToInt32Bits(samples[j].Value), v[3].GetInt32(), 0);
                        check("63244 interpolation delta", BitConverter.SingleToInt32Bits(input.Delta), v[5].GetInt32(), 0);
                    }
                    if (!trees) continue;
                }
                if (speed)
                {
                    var observed = row[trees ? 14 : 13];
                    var samples = result.SpeedWrites.Where(w => w.Query.HasValue).ToArray();
                    static uint Bits(SpeedWrite w) => BitConverter.SingleToUInt32Bits(w.Value);
                    var writes = result.SpeedWrites.Select(Bits);
                    var expected = observed[1].Deserialize<uint[]>()!;
                    if (samples.Length != observed[0].GetArrayLength() || !writes.SequenceEqual(expected) ||
                        (i == 1 && !player.InitialSpeedWrites.Select(Bits).SequenceEqual(observed[2].Deserialize<uint[]>()!)) ||
                        unchecked((uint)variables.Word(3)) != observed[3].GetUInt32())
                        throw new InvalidDataException($"Speed frame {i}, {spec}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { player.InitialSpeedWrites, result.SpeedWrites }));
                    check("58510 speed graph", result.SpeedWrites.Length, expected.Length, 0);
                    for (int j = 0; j < samples.Length; j++)
                    {
                        var v = observed[0][j];
                        if (samples[j].Modifier != v[0].GetString() || samples[j].Query !=
                            new SpeedQuery(v[1].GetInt32(), v[2].GetSingle(), v[3].GetSingle()))
                            throw new InvalidDataException($"Speed input mismatch: {v}");
                        check("63306 speed updates", BitConverter.SingleToInt32Bits(samples[j].Value), v[4].GetInt32(), 0);
                    }
                    if (!trees) continue;
                }
                if (sharedDrives)
                {
                    var observed = nested ? row[14][5] : row[13];
                    var calls = observed.GetProperty("calls");
                    if (result.Drives.Length != calls.GetArrayLength() || result.FinalDrives == null && calls.GetArrayLength() != 0)
                        throw new InvalidDataException($"Missing shared drive output at step {i}: {calls}");
                    if (driveArms)
                    {
                        var writers = calls.EnumerateArray().SelectMany(call => call[1].Deserialize<string[]>()!)
                            .Where(name => name.StartsWith("foot", StringComparison.Ordinal));
                        if (!result.FootWriters.Select(w => w.Modifier).SequenceEqual(writers))
                            throw new InvalidDataException($"Unexpected foot writers at step {i}: {calls}");
                        var expected = FootTrack(observed.GetProperty("foot"));
                        if (result.FinalFootTrack?.Fraction != expected?.Fraction ||
                            expected != null && !result.FinalFootTrack!.Gains.SequenceEqual(expected.Gains))
                            throw new InvalidDataException($"Foot track at step {i}: {observed} vs {JsonSerializer.Serialize(result.FinalFootTrack)}");
                        check("65198 machine arm foot fraction", result.FinalFootTrack?.Fraction ?? 0, expected?.Fraction ?? 0, 0);
                        if (expected != null)
                            for (int k = 0; k < 12; k++)
                                check("65198 machine arm gains", result.FinalFootTrack!.Gains[k], expected.Gains[k], 0);
                    }
                    for (int j = 0; j < result.Drives.Length; j++)
                    {
                        var drive = result.Drives[j];
                        var tags = new List<string>();
                        if (drive.Keyframed != null) tags.Add("key");
                        if (drive.Rigid != null) tags.Add("rigid");
                        if (drive.Powered != null) tags.Add("powered");
                        var called = calls[j][1].Deserialize<string[]>()!.Where(name => !name.StartsWith("foot", StringComparison.Ordinal));
                        if (nested && drive.Generator == "0" ? !called.All(tags.Contains) : !tags.SequenceEqual(called))
                            throw new InvalidDataException($"Shared writer mismatch at step {i}: {calls}");
                        check(driveArms ? "65198 machine arm outputs" : nested ? "65198 nested outputs" : "65198 shared outputs",
                            int.Parse(drive.Generator), calls[j][0].GetInt32(), 0);
                    }
                    DriveSample.Compare(result.FinalDrives ?? RagdollControls.Generate(3, []), observed, check, shared: true);
                    if (!nested) continue;
                }
                if (contacts)
                {
                    var observed = row[13];
                    if (result.Contacts.Length != observed[0].GetArrayLength() ||
                        !result.ModifierEvents.SequenceEqual(observed[1].EnumerateArray().Select(v =>
                            new ModifierEvent(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0))))
                        throw new InvalidDataException($"Contact membership {i}: {observed}");
                    check("58510 contact graph", result.Contacts.Length, observed[0].GetArrayLength(), 0);
                    for (int j = 0; j < result.Contacts.Length; j++)
                    {
                        var actual = result.Contacts[j];
                        var v = observed[0][j];
                        if (actual.Modifier != v[0].GetString() || !actual.Bodies.SequenceEqual(v[1].Deserialize<int[]>()!) ||
                            actual.Raised != v[3].Deserialize<int?>() || actual.Suppressed != (v[4].GetInt32() != 0))
                            throw new InvalidDataException($"Contact update {i}: {v} vs {JsonSerializer.Serialize(actual)}");
                        check("63093 registrations", actual.Bodies.Count, v[1].GetArrayLength(), 0);
                        check("63092 contact latch", actual.Hit ? 1 : 0, v[2].GetInt32(), 0);
                        if (actual.Raised.HasValue)
                            check(actual.Suppressed ? "63091 suppressed contacts" : "63091 delivered contacts",
                                actual.Raised.Value, v[3].GetInt32(), 0);
                    }
                    continue;
                }
                if (edges)
                {
                    var observed = row[13];
                    var expected = observed[0].EnumerateArray().Select(v =>
                        new ModifierEdge(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0,
                            v[4].GetInt32() != 0, v[5].GetInt32() != 0, v[6].Deserialize<int?>(), v[7].GetInt32() != 0)).ToArray();
                    if (!result.Edges.SequenceEqual(expected) ||
                        !result.ModifierEvents.SequenceEqual(observed[1].EnumerateArray().Select(v =>
                            new ModifierEvent(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0))))
                        throw new InvalidDataException($"Graph step {i}, rising edges {spec}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { result.Edges, result.ModifierEvents }));
                    check(spec.TryGetProperty("sources", out _) ? "63226 stock casting" : "58510 edge graph",
                        result.Edges.Length, expected.Length, 0);
                    for (int j = 0; j < result.Edges.Length; j++)
                    {
                        var edge = result.Edges[j];
                        check("63226 edge history", edge.Active ? 1 : 0, expected[j].Active ? 1 : 0, 0);
                        if (edge.Raised.HasValue)
                            check(edge.Suppressed ? "63226 suppressed edges" : "63226 delivered edges",
                                edge.Raised.Value, expected[j].Raised!.Value, 0);
                    }
                    continue;
                }
                if (signals)
                {
                    var observed = row[13];
                    static int? Optional(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetInt32();
                    static ModifierSignal ReadSignal(JsonElement v) =>
                        new(v[0].ToString(), Optional(v[1]), Optional(v[2]), Optional(v[3]), Optional(v[4]));
                    var expected = observed[3].EnumerateArray().Concat(observed[0].EnumerateArray()).Select(ReadSignal).ToArray();
                    var actual = i == 1 ? player.InitialSignals.Concat(result.Signals).ToArray() : result.Signals;
                    if (!actual.SequenceEqual(expected) ||
                        !result.ModifierEvents.SequenceEqual(observed[2].EnumerateArray().Select(v =>
                            new ModifierEvent(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0))))
                        throw new InvalidDataException($"Graph step {i}, signals {spec}: native {observed}, managed " +
                            JsonSerializer.Serialize(new { actual, result.ModifierEvents }));
                    check("63213 signal RNG", variables.Space.RandomState!.Value, observed[1].GetUInt32(), 0);
                    if (stanceCounter)
                    {
                        var copies = (i == 1 ? player.InitialEnables.Concat(result.Enables) : result.Enables)
                            .Where(e => e.Operation == EnableOperation.Copy).Select(e => (e.Modifier, e.Enabled)).ToArray();
                        if (!copies.SequenceEqual(observed[5].EnumerateArray().Select(e => (e[0].GetString()!, e[1].GetBoolean()))))
                            throw new InvalidDataException($"Counter enable step {i}: native {observed[5]}, managed {string.Join(", ", copies)}");
                        check("B1F43E counter enable", copies.Length, observed[5].GetArrayLength(), 0);
                    }
                    if (spec.TryGetProperty("path", out _))
                        check("63210 stock counters", actual.Length, expected.Length, 0);
                    for (int j = 0; j < actual.Length; j++)
                        check(actual[j].Threshold == null ? "63218 exit event" :
                            actual[j].Input == null ? "63209 initial threshold" : "63210 matching event",
                            actual[j].Threshold ?? actual[j].Raised!.Value, expected[j].Threshold ?? expected[j].Raised!.Value, 0);
                    continue;
                }
                if (evaluate)
                {
                    var observed = row[13];
                    var writers = result.Expressions.Where(e => e.Statement == 0).Select(e => int.Parse(e.Modifier));
                    var raised = result.Expressions.Select((e, k) => (k, e.Raised)).Where(e => e.Raised.HasValue)
                        .Select(e => (e.k, e.Raised!.Value)).ToArray();
                    var writes = result.Expressions.Where(e => e.Variable != null)
                        .Select(e => (variables.IndexOf(e.Variable!), unchecked((uint)e.Word!.Value))).ToArray();
                    if (!writers.SequenceEqual(observed[0].Deserialize<int[]>()!) ||
                        !result.Expressions.Select(e => e.ResultBits).SequenceEqual(observed[3].Deserialize<int[]>()!) ||
                        !raised.SequenceEqual(observed[4].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetInt32()))) ||
                        !writes.SequenceEqual(observed[1].EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetUInt32()))) ||
                        !Enumerable.Range(0, variables.Count).Select(k => unchecked((uint)variables.Word(k)))
                            .SequenceEqual(observed[2].Deserialize<uint[]>()!))
                        throw new InvalidDataException($"Graph step {i}, statements {spec}: native {observed}, managed " +
                            JsonSerializer.Serialize(result.Expressions));
                    if (spec.TryGetProperty("lists", out _))
                    {
                        if (!result.Expressions.Select(e => e.Suppressed).SequenceEqual(
                            observed[6].EnumerateArray().Select(v => v.GetInt32() != 0)))
                            throw new InvalidDataException($"Step {i} mode {test.GetProperty("mode")} {spec}: native {observed}, managed " +
                                JsonSerializer.Serialize(result.Expressions));
                        var deliveries = observed[5].EnumerateArray().Select(v =>
                            new ModifierEvent(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0));
                        if (!result.ModifierEvents.SequenceEqual(deliveries))
                            throw new InvalidDataException($"Step {i} mode {test.GetProperty("mode")} {spec}: native {observed[5]}, managed " +
                                JsonSerializer.Serialize(result.ModifierEvents));
                        check("AF151C shared expression lists", result.Expressions.Length, observed[0].GetArrayLength(), 0);
                    }
                    else if (onceExpressions)
                        check("BBAF10 lifecycle statements", result.Expressions.Length, observed[3].GetArrayLength(), 0);
                    else check("58510 expression graph", result.After.Length, row[5].GetArrayLength(), 0);
                    for (int j = 0; j < result.Expressions.Length; j++)
                        check("59686 evaluations", result.Expressions[j].ResultBits, observed[3][j].GetInt32(), 0);
                    for (int j = 0; j < raised.Length; j++)
                        check("59686 events", raised[j].Value, observed[4][j][1].GetInt32(), 0);
                    for (int j = 0; j < writes.Length; j++)
                        check("59696 assignments", writes[j].Item2, observed[1][j][1].GetUInt32(), 0);
                    continue;
                }
                if (wrapped && !scalar && !sharedDrives)
                {
                    var expected = nested ? row[14][5] : trees ? row[14] : row[row.GetArrayLength() - 2];
                    if (generateLatch)
                        check("AEF0C8 generated latch copies", result.Writes.Count(w => w.Pass == ModifierPass.Generate),
                            expected[6].GetInt32(), 0);
                    var updatesExpected = expected[0].EnumerateArray().Select(v =>
                        (v[0].ToString(), v[1].GetSingle(), v[2].GetInt32() != 0));
                    var received = expected[4].EnumerateArray().Select(v =>
                        new ModifierEvent(v[0].ToString(), v[1].GetInt32(), v[2].GetInt32() != 0, v[3].GetInt32() != 0));
                    if (enables)
                    {
                        void Verify(IReadOnlyList<ModifierEnable> log, JsonElement records)
                        {
                            if (!log.SequenceEqual(records.EnumerateArray().Select(v =>
                                new ModifierEnable(v[0].ToString(), (EnableOperation)v[1].GetInt32(), v[2].GetInt32() != 0))))
                                throw new InvalidDataException($"Graph step {i}, enable {spec}: native {records}, managed " +
                                    JsonSerializer.Serialize(log));
                            for (int j = 0; j < log.Count; j++)
                                check(container && clone ? "58360 clone lifecycle" :
                                    container ? "59311 container lifecycle" : properties != null ? "60016 property lifecycle" :
                                    log[j].Operation == EnableOperation.Copy ? "60022 enable" : "59311 lifecycle",
                                    log[j].Enabled ? 1 : 0, records[j][2].GetInt32(), 0);
                        }
                        if (i == 1)
                        {
                            Verify(player.InitialEnables, expected[7][0]);
                            if (!player.InitialWrites.Select(w => w.Value ? 1 : 0).SequenceEqual(expected[7][1].Deserialize<int[]>()!))
                                throw new InvalidDataException($"Initial output mismatch: {spec}");
                        }
                        Verify(result.Enables, expected[6]);
                    }
                    else if (!nested && !spec.TryGetProperty("gate", out _) && !spec.TryGetProperty("branches", out _))
                    {
                        foreach (var t in result.Timers) elapsed[int.Parse(t.Modifier)] = t.Elapsed;
                        foreach (var e in result.After)
                            if (!armModifiers && e.TargetState is int target)
                            {
                                elapsed[target] = 0;
                                int extra = elapsed.Length/4 - 1;
                                if (extra > 0) Array.Clear(elapsed, 4 + extra*target, extra);
                            }
                        if (!elapsed.SequenceEqual(expected[5].Deserialize<float[]>()!))
                            throw new InvalidDataException($"Graph step {i}, modifiers {spec}: final timer clocks {expected[5]} vs {JsonSerializer.Serialize(elapsed)}.");
                    }
                    if (!result.Timers.Select(t => (t.Modifier, t.Delta, t.Reset)).SequenceEqual(updatesExpected) ||
                        !result.Timers.Select(t => t.Elapsed).SequenceEqual(expected[1].Deserialize<float[]>()!) ||
                        !result.ModifierEvents.SequenceEqual(received) ||
                        (armOutput >= 0 && variables.Word(armOutput) != expected[2].GetInt32()) ||
                        (!trees && expected[2].ValueKind != JsonValueKind.Null && variables.Word(0) != expected[2].GetInt32()) ||
                        !result.Writes.Select(w => w.Value ? 1 : 0).SequenceEqual(expected[3].Deserialize<int[]>()!))
                        throw new InvalidDataException($"Graph step {i}, modifiers {spec}: native {expected}, managed " +
                            JsonSerializer.Serialize(new { result.Timers, result.Writes, result.ModifierEvents }));
                    string metric = spec.TryGetProperty("latchOwners", out _) ? "58510 shared latch" :
                        armModifiers ? "58510 arm modifiers" : innerControls ? "58510 child controls" : stacked && !nested ? "58510 wrapper chain" :
                        spec.TryGetProperty("branches", out _) ? enables ? "58510 bound inner gates" : "58510 sibling gates" :
                        container && clone ? "58510 cloned containers" :
                        container ? "58510 container graph" : properties != null ? "58510 property graph" :
                        nested ? "58510 nested wrapper" :
                        enables || spec.TryGetProperty("disabled", out _) ? "58510 enable graph" : "58510 modifier graph";
                    check(metric, result.Seeks.Length, seekRow.GetArrayLength(), 0);
                    for (int j = 0; j < result.ModifierEvents.Length; j++)
                        check("59713 gate dispatch", result.ModifierEvents[j].EventId, expected[4][j][1].GetInt32(), 0);
                    for (int j = 0; j < result.Timers.Length; j++)
                        check("59311 timer", result.Timers[j].Elapsed, expected[1][j].GetSingle(), 0);
                    for (int j = 0; j < result.Writes.Length; j++)
                        check("60022 BOOL writes", result.Writes[j].Value ? 1 : 0, expected[3][j].GetInt32(), 0);
                    if (!trees && !nested) continue;
                }
                else if (!nested && !scalar && !bound && !controlled) check(trees ? "59259 machine tree seeks" : "59259 graph seeks", result.Seeks.Length, seekRow.GetArrayLength(), 0);
                if (trees || nested || bound || cycle < 4)
                {
                    bool returning = trees && tree.TryGetProperty("returning", out _);
                    if (returning)
                    {
                        int k = 0;
                        foreach (var sample in player.ActiveControls)
                        {
                            var observed = row[row.GetArrayLength() - 2][k++];
                            var echoes = observed[1].EnumerateArray().Select(e =>
                                new PoseEcho(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle()));
                            if (sample.Elapsed != observed[0].GetSingle() || !sample.Echoes.SequenceEqual(echoes))
                                throw new InvalidDataException($"Graph step {i}, tree {tree}, reentry {test.GetProperty("reentry")}: " +
                                    $"native {observed}, managed {JsonSerializer.Serialize(sample)}");
                            check("59253 returning elapsed", sample.Elapsed, observed[0].GetSingle(), 0);
                            for (int j = 0; j < sample.Echoes.Length; j++)
                                check("59278 returning echoes", sample.Echoes[j].Weight, observed[1][j][1].GetSingle(), 0);
                        }
                    }
                    string label = cycle < 4 ? "returning clip" : returning ? "returning tree" : trees && tree.TryGetProperty("sharedGroup", out _) ? "shared group" :
                        trees && tree.TryGetProperty("sharedLeaf", out _) ? "shared arm" :
                        trees && tree.TryGetProperty("dormant", out _) ? "dormant arm" :
                        durationInput ? "bound effect" : controlled ? "controlled" : bound ? "bound clip" : interp ? "interpolation ladder" : damping ? "damping ladder" : speed ? "speed ladder"
                        : nested ? "nested" : selectors != null ? "machine selector" : wrapped ? "wrapped" : "machine tree";
                    if (!nested && (!wrapped || selectors != null))
                        check($"58510 {label}", clocks.Length, row[2].GetArrayLength(), 0);
                    var entries = player.Collect(.025f);
                    if (entries.Length != row[13].GetArrayLength())
                        throw new InvalidDataException($"Graph step {i}, tree {tree}: unexpected entry count.");
                    for (int j = 0; j < entries.Length; j++)
                    {
                        var entry = entries[j];
                        var expected = row[13][j];
                        if (entry.Motion.Rate != expected[0].GetSingle() || entry.Motion.LocalTime != expected[3].GetSingle())
                            throw new InvalidDataException($"Graph step {i}, tree {tree}: mismatch at entry {j}.");
                        check($"65237 {label} pose", entry.PoseWeight, expected[1].GetSingle(), 0);
                        check($"65237 {label} motion", entry.Motion.Weight, expected[2].GetSingle(), 0);
                    }
                    continue;
                }
                if (starts == null && seconds > 0)
                {
                    var echoes = row[14].EnumerateArray().Select(e =>
                        new PoseEcho(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle()));
                    if (result.DestinationElapsed != row[13].GetSingle() || !result.DestinationEchoes.SequenceEqual(echoes))
                        throw new InvalidDataException($"Shared control step {i}, mode {test.GetProperty("reentry")}, " +
                            $"native {row}, managed {result.DestinationElapsed}, {JsonSerializer.Serialize(result.DestinationEchoes)}");
                    check("59490 graph control", result.DestinationElapsed.Value, row[13].GetSingle(), 0);
                    check("59490 graph echoes", result.DestinationEchoes.Length, row[14].GetArrayLength(), 0);
                }
                check("58383 clip deltas", clipSteps ? 1 : 0, 1, 0);
                check("58383 effect deltas", effectSteps ? 1 : 0, 1, 0);
                check("58329 effect ages", ages ? 1 : 0, 1, 0);
                check("58329 update order", order ? 1 : 0, 1, 0);
                check("58329 effects", targets ? 1 : 0, 1, 0);
                check("59252 activation", enter ? 1 : 0, 1, 0);
                check("59254 deactivation", exit ? 1 : 0, 1, 0);
                check("58510 state/time", state ? 1 : 0, 1, 0);
                check("58510 clip clock", clock ? 1 : 0, 1, 0);
                check("58510 queue", queued ? 1 : 0, 1, 0);
                check("58510 dispatch", before && after ? 1 : 0, 1, 0);
            }
        }
    }

    private static void Blenders(JsonElement cases, Skeleton rig, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            var start = test.GetProperty("starts").Deserialize<float[]>()!;
            var initial = test.GetProperty("initial");
            int flags = test.GetProperty("flags").GetInt32();
            bool overlays = test.TryGetProperty("assets", out var assets) && assets.GetArrayLength() > 0;
            var skeleton = overlays ? OverlayRig() : rig;
            var children = test.GetProperty("specs").EnumerateArray().Select((s, i) =>
            {
                float duration = s[0].GetSingle();
                var clip = new MotionClip(i.ToString(), skeleton, BlendAsset(duration, overlays ? assets[i] : null),
                    loop: Loop(test, i), start: start[i], rate: s[1].GetSingle(),
                    additive: overlays && assets[i].GetProperty("additive").GetBoolean(),
                    points: s[2].EnumerateArray().Select(p => new SyncPoint(p[0].ToString(), p[1].GetSingle())),
                    cues: test.GetProperty("cues").EnumerateArray().Select(c =>
                        new Cue((c[1].GetInt32() + i).ToString(), c[0].GetSingle())));
                return new BlenderChild(clip, initial[1][i].GetSingle(), test.GetProperty("world")[i].GetSingle());
            }).ToArray();
            bool bound = test.GetProperty("bound").GetBoolean(), parametric = (flags & 16) != 0;
            bool rates = initial.GetArrayLength() == 5;
            int master = test.GetProperty("master").GetInt32();
            int count = parametric ? 2 + children.Length : 1 + 2 * children.Length;
            if (rates) count += children.Length;
            var variables = Variables.Of(Enumerable.Range(0, count).Select(i => ($"v{i}", 0f)).ToArray());
            void Set(JsonElement values)
            {
                int index = 0;
                variables.Set(index++, values[2].GetSingle());
                if (parametric) variables.Set(index++, values[0].GetSingle());
                for (int i = 0; i < children.Length; i++)
                {
                    if (!parametric) variables.Set(index++, values[1][i].GetSingle());
                    variables.Set(index++, values[3][i].GetSingle());
                }
                if (rates)
                    foreach (var speed in values[4].EnumerateArray()) variables.Set(index++, speed.GetSingle());
            }
            BlenderPlayer BoundPlayer()
            {
                int index = 0;
                hkbVariableBindingSet Bind(params string[] paths) => new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = paths.Select(path => new hkbVariableBindingSetBinding
                    {
                        m_memberPath = path, m_variableIndex = index++, m_bitIndex = -1
                    }).ToList()
                };
                var root = new hkbBlenderGenerator
                {
                    m_flags = (short)flags, m_indexOfSyncMasterChild = (short)master,
                    m_minCyclicBlendParameter = -1, m_maxCyclicBlendParameter = 1,
                    m_variableBindingSet = Bind(parametric ? ["referencePoseWeightThreshold", "blendParameter"] :
                        ["referencePoseWeightThreshold"]),
                    m_children = children.Select(c => new hkbBlenderGeneratorChild
                    {
                        m_generator = new hkbClipGenerator { m_name = c.Clip.Name },
                        m_weight = parametric ? c.Key : 0,
                        m_variableBindingSet = Bind(parametric ? ["worldFromModelWeight"] : ["weight", "worldFromModelWeight"])
                    }).ToList()
                };
                if (rates)
                    foreach (var child in root.m_children) child.m_generator!.m_variableBindingSet = Bind("playbackSpeed");
                Set(initial);
                return BlenderPlayer.FromGenerator(root, variables, c => children[int.Parse(c.m_name)].Clip);
            }
            var player = bound ? BoundPlayer() : new BlenderPlayer(children, flags, initial[0].GetSingle(), master,
                threshold: test.GetProperty("threshold").GetSingle());
            int step = 0;
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (step > 0)
                {
                    var input = test.GetProperty("frames")[step - 1];
                    if (bound)
                    {
                        Set(input[0]);
                        player.Step(input[1].GetSingle());
                    }
                    else if (parametric) player.Step(input[1].GetSingle(), parameter: input[0][0].GetSingle());
                    else player.Step(input[1].GetSingle(), weights: input[0][1].Deserialize<float[]>());
                }
                var result = player.Current;
                if (overlays)
                {
                    var output = row.GetProperty("pose");
                    ulong mask = output.GetProperty("valid").GetUInt64();
                    if (output.GetProperty("additive").GetBoolean())
                        throw new InvalidDataException("Expected an absolute native blender result.");
                    for (int i = 0; i < skeleton.Count; i++)
                    {
                        var expectedBone = Read(output.GetProperty("tracks")[i+2]);
                        if (result.Pose.Has(i) != ((mask >> i & 1) != 0) ||
                            result.Pose.Has(i) && result.Pose.Local[i] != expectedBone)
                            throw new InvalidDataException($"Live overlay {index}/{step}/{i}: {result.Pose.Local[i]} vs {expectedBone}");
                        check("59528 live overlay validity", result.Pose.Has(i) ? 1 : 0, (mask >> i) & 1, 0);
                        if (result.Pose.Has(i)) check("59528 live overlay pose", result.Pose.Local[i].Translation.X,
                            expectedBone.Translation.X, 0);
                    }
                }
                void Match<T>(string group, string key, T[] actual)
                {
                    var expected = row.GetProperty(key);
                    if (!actual.SequenceEqual(expected.Deserialize<T[]>()!))
                        throw new InvalidDataException($"Blender {index}, flags {flags}, step {step}, {key}: " +
                            $"native {expected}, managed {JsonSerializer.Serialize(actual)}.");
                    check(group, actual.Length, expected.GetArrayLength(), 0);
                }
                void Deltas(string key, BlenderDelta[] deltas)
                {
                    var expected = row.GetProperty(key).EnumerateArray().Select(d =>
                        new BlenderDelta(d[0].GetInt32(), d[1].GetSingle())).ToArray();
                    if (!deltas.SequenceEqual(expected))
                        throw new InvalidDataException($"Blender {index}, flags {flags}, step {step}, {key}: " +
                            $"native {row.GetProperty(key)}, managed {JsonSerializer.Serialize(deltas)}.");
                    check("59530 " + key, deltas.Length, expected.Length, 0);
                }
                if (bound)
                {
                    var fields = player.Inputs;
                    Match<float>("60016 bound members", "members", [fields.Threshold, fields.Parameter,
                        .. fields.Keys.SelectMany((k, i) => new[] { k, fields.WorldWeights[i] })]);
                    if (rates) Match("58522 clip rates", "rates", result.Rates);
                    var order = row.GetProperty("order").EnumerateArray().Select(e =>
                        new BlenderOperation(Enum.Parse<BlenderAction>(e[0].GetString()!), e[1].GetInt32())).ToArray();
                    if (!result.Order.Select(o => o with { Seconds = 0 }).SequenceEqual(order))
                        throw new InvalidDataException($"Blender {index}, step {step}, native {row.GetProperty("order")}, " +
                            $"managed {string.Join(", ", result.Order)}");
                    check("58522 copy order", result.Order.Length, order.Length, 0);
                }
                Match("59534 activation", "entered", result.Activated);
                Match("59534 deactivation", "exited", result.Deactivated);
                Match("60040 live weights", "weights", result.Weights);
                Match("59530 parent", "parent", [result.Frequency, result.SyncTime]);
                if (row.TryGetProperty("cyclic", out var cyclic))
                {
                    var parent = result.Nodes[^1];
                    check("60046 cyclic donor", parent.Cyclic ? 1 : 0, cyclic.GetBoolean() ? 1 : 0, 0);
                    var points = row.GetProperty("points").EnumerateArray().Select(p =>
                        new SyncPoint((p[0].GetInt32()-70).ToString(), p[1].GetSingle()));
                    if (!parent.Points.SequenceEqual(points))
                        throw new InvalidDataException($"Blender {index}, step {step}, native {row.GetProperty("points")}, " +
                            $"managed {JsonSerializer.Serialize(parent.Points)}");
                    if (parent.Points.Select(p => p.Name).Distinct().Count() < parent.Points.Count)
                        check("60046 repeated markers", parent.Points.Count, row.GetProperty("points").GetArrayLength(), 0);
                }
                Deltas("updates", result.Updates);
                Deltas("seeks", result.Seeks);
                var clocks = row.GetProperty("clocks").EnumerateArray().Select(c =>
                    (c[0].GetInt32(), c[1].GetSingle(), c[2].GetSingle()));
                if (!clocks.SequenceEqual(result.Pose.Clocks.Select((c, i) =>
                    (result.Active[i], (float)c.Local, result.Elapsed[i]))))
                    throw new InvalidDataException($"Blender {index}, step {step}, native {row.GetProperty("clocks")}, " +
                        $"managed {JsonSerializer.Serialize(result.Pose.Clocks)}, {JsonSerializer.Serialize(result.Elapsed)}");
                check("59530 clocks", result.Active.Length, row.GetProperty("clocks").GetArrayLength(), 0);
                Match("58510 blender events", "events", result.Pose.Crossings.Select(c => int.Parse(c.Event)).ToArray());
                var playing = player.Collect(_ => null, .025f);
                var expected = row.GetProperty("playing").EnumerateArray().Select(e =>
                    (e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle(), e[3].GetSingle()));
                if (!expected.SequenceEqual(playing.Select(e =>
                    (e.Motion.Rate, e.PoseWeight, e.Motion.Weight, e.Motion.LocalTime))))
                    throw new InvalidDataException($"Blender {index}, step {step}, native {row.GetProperty("playing")}, " +
                        $"managed {JsonSerializer.Serialize(playing)}");
                check("65237 live blender", playing.Length, row.GetProperty("playing").GetArrayLength(), 0);
                step++;
            }
            index++;
        }
    }

    private static void Expressions(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            string text = test.GetProperty("text").GetString()!;
            var expr = Expression.Parse(text);
            if (test.TryGetProperty("rejected", out var message))
            {
                if (expr != null) throw new InvalidDataException($"Skyrim rejected {text}: {message}");
                check("60024 rejected", 1, 1, 0);
                continue;
            }
            if (expr == null || expr.Effect != default) throw new InvalidDataException(text);
            var types = test.GetProperty("types").Deserialize<sbyte[]>()!;
            var variables = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new()
                {
                    m_stringData = new() { m_variableNames = test.GetProperty("names").Deserialize<string[]>()! },
                    m_variableInfos = types.Select(t => new hkbVariableInfo { m_type = t }).ToArray()
                }
            });
            string metric = test.GetProperty("stock").GetBoolean() ? "60025 stock expressions" : "60025 expressions";
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                for (int i = 0; i < types.Length; i++)
                {
                    if (types[i] == (sbyte)VariableType.VARIABLE_TYPE_REAL) variables.Set(i, row[0][i].GetSingle());
                    else variables.Set(i, row[0][i].GetInt32());
                }
                variables.Space.RandomState = row[3].GetUInt32();
                if (!expr.TryEvaluate(variables, out float value)) throw new InvalidDataException(text);
                int bits = row[1].GetInt32();
                float expected = BitConverter.Int32BitsToSingle(bits);
                if ((BitConverter.SingleToInt32Bits(value) != bits && !(float.IsNaN(value) && float.IsNaN(expected))) ||
                    Expression.IsTrue(value) != (row[2].GetInt32() != 0) || variables.Space.RandomState != row[4].GetUInt32())
                    throw new InvalidDataException($"{text} at {row}: expected {expected:R}, got {value:R}, RNG {variables.Space.RandomState}.");
                check(metric, 1, 1, 0);
                check("59510 condition", Expression.IsTrue(value) ? 1 : 0, row[2].GetInt32(), 0);
                if (row[3].GetUInt32() != row[4].GetUInt32())
                    check("60025 random state", variables.Space.RandomState.Value, row[4].GetUInt32(), 0);
            }
        }
    }

    private static void StateTags(JsonElement cases, Func<hkbClipGenerator, MotionClip> resolve,
        Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            var words = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new() { m_stringData = new() { m_variableNames = ["iState"] } }
            });
            words.Set(0, -7);
            var players = test.GetProperty("tags").EnumerateArray().Select((tag, i) =>
            {
                var clip = new hkbClipGenerator { m_name = $"leaf{i}" };
                hkbStateMachineStateInfo State(int id, hkbGenerator node) => new()
                {
                    m_stateId = id, m_enable = true, m_generator = node,
                    m_transitions = new() { m_transitions = [new() { m_eventId = 1, m_toStateId = 1-id }] }
                };
                return new MachinePlayer(new()
                {
                    m_name = $"owner{i}", m_syncVariableIndex = -1, m_maxSimultaneousTransitions = 1,
                    m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
                    m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                    m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
                    m_states = [State(0, clip), State(1, new BSiStateTaggingGenerator
                    {
                        m_iStateToSetAs = tag[0].GetInt32(), m_iPriority = tag[1].GetInt32(), m_pDefaultGenerator = clip
                    })]
                }, words, resolve, int.Parse);
            }).ToArray();
            int index = 0;
            foreach (int action in test.GetProperty("order").Deserialize<int[]>()!)
            {
                if (index == 10) words.Set(0, -17);
                var row = test.GetProperty("rows")[index++];
                var player = players[Math.Abs(action)-1];
                var frame = player.Step(.125f, [1]);
                var active = words.Space.ActiveStateTags.Select(t =>
                    (Array.FindIndex(players, p => p.Runtime == t.Owner), t.Value, t.Priority));
                if (player.Runtime.Current.m_stateId != (action > 0 ? 1 : 0) ||
                    frame.Activated.Length != 0 || frame.Deactivated.Length != 0 ||
                    !active.SequenceEqual(row[2].EnumerateArray().Select(t =>
                        (t[0].GetInt32(), t[1].GetInt32(), t[2].GetInt32()))) ||
                    !frame.MachineWrites.Select(w => w.Value).SequenceEqual(row[1].Deserialize<int[]>()!))
                    throw new InvalidDataException($"State listener step {index}: {test}");
                check("63560/63561 iState", words.Space.Word("iState"), row[0].GetInt32(), 0);
                foreach (var write in frame.MachineWrites)
                    check("65248 listener write", write.Value, row[1][0].GetInt32(), 0);
            }
        }
    }

    private static void Machines(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            float seconds = test.GetProperty("seconds").GetSingle();
            var edges = test.GetProperty("edges").Deserialize<int[][]>()!;
            string[] guards = test.TryGetProperty("guards", out var table) ? table.Deserialize<string[]>()! : ["0", "1"];
            var sync = test.GetProperty("syncStart").Deserialize<int?>();
            bool random = test.TryGetProperty("choice", out var choice) && choice.ValueKind == JsonValueKind.Object;
            var states = random ? choice.GetProperty("states").EnumerateArray()
                .Select(s => (Id: s[0].GetInt32(), Probability: s[1].GetSingle())).ToArray()
                : Enumerable.Range(0, 4).Select(i => (Id: i, Probability: 1f)).ToArray();
            var variables = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new() { m_stringData = new() { m_variableNames = ["state"] } }
            });
            variables.Set(0, sync ?? -1);
            if (random) variables.Space.RandomState = choice.GetProperty("seed").GetUInt32();
            hkbStateMachineTransitionInfoArray? ListFor(int source)
            {
                var list = edges.Where(a => a[0] == source).Select(a => new hkbStateMachineTransitionInfo
                {
                    m_toStateId = a[1], m_eventId = a[2], m_priority = (short)a[3], m_flags = (short)a[4],
                    m_triggerInterval = new() { m_enterEventId = a[5], m_exitEventId = a[6] },
                    m_initiateInterval = new() { m_enterEventId = a[7], m_exitEventId = a[8] },
                    m_condition = a[9] < 0 ? null : new hkbExpressionCondition { m_expression = guards[a[9]] },
                    m_transition = seconds == 0 ? null : new hkbBlendingTransitionEffect { m_duration = seconds }
                }).ToArray();
                return list.Length == 0 ? null : new() { m_transitions = list };
            }
            var runtime = new MachineRuntime(new()
            {
                m_startStateId = test.GetProperty("start").GetInt32(),
                m_startStateMode = (sbyte)(random && choice.GetProperty("randomStart").GetBoolean() ? 2 : sync == null ? 0 : 1),
                m_syncVariableIndex = 0, m_returnToPreviousStateEventId = 11,
                m_randomTransitionEventId = random ? choice.GetProperty("event").GetInt32() : -1,
                m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                m_eventToSendWhenStateOrTransitionChanges = new() { m_id = test.GetProperty("change").GetInt32() },
                m_maxSimultaneousTransitions = test.GetProperty("capacity").GetSByte(),
                m_wildcardTransitions = ListFor(-1),
                m_states = states.Select((s, i) => new hkbStateMachineStateInfo
                {
                    m_stateId = s.Id, m_probability = s.Probability, m_enable = test.GetProperty("disabled").GetInt32() != s.Id,
                    m_generator = new hkbClipGenerator(), m_transitions = ListFor(s.Id),
                    m_enterNotifyEvents = Notify(20 + i), m_exitNotifyEvents = Notify(30 + i)
                }).ToArray()
            }, variables);
            int index = 0;
            List<int> emitted = [];
            var rows = test.GetProperty("rows");
            void Snapshot()
            {
                var row = rows[index++];
                while (runtime.TryDequeue(out int id)) emitted.Add(id);
                void Exact(string field, bool ok)
                {
                    if (!ok) throw new InvalidDataException($"Machine {field} at row {index - 1}: {test}");
                    check($"AF2940/AF2690 {field}", 1, 1, 0);
                }
                Exact("state", runtime.Current.m_stateId == row[0].GetInt32());
                Exact("previous", runtime.PreviousId == row[1].GetInt32());
                Exact("time", runtime.TimeInState == row[2].GetSingle());
                Exact("pending", runtime.PendingTargets.SequenceEqual(row[3].Deserialize<int[]>()!));
                Exact("effects", runtime.ActiveTargets.SequenceEqual(row[4].Deserialize<int[]>()!));
                Exact("notifications", emitted.SequenceEqual(row[5].Deserialize<int[]>()!));
                Exact("sync", variables.Int(0) == row[6].GetInt32());
                if (random) Exact("choice RNG", variables.Space.RandomState == row[7].GetUInt32());
            }
            Snapshot();
            foreach (var frame in test.GetProperty("frames").EnumerateArray())
            {
                foreach (var id in frame[0].EnumerateArray())
                {
                    runtime.Dispatch(id.GetInt32());
                    Snapshot();
                }
                runtime.Update(frame[1].GetSingle());
                Snapshot();
            }
            if (index != rows.GetArrayLength()) throw new InvalidDataException("Extra machine snapshots.");
        }
    }

    private static Skeleton AnimationRig(hkaSkeleton source) =>
        new() { Name = source.m_name, Bones = source.m_referencePose.Select((t, i) =>
            new Bone(source.m_bones[i].m_name, source.m_parentIndices[i], new BoneTransform(
                new(t.M11, t.M12, t.M13), new(t.M21, t.M22, t.M23, t.M24), new(t.M31, t.M32, t.M33)))).ToArray() };

    private static BoneTransform Local(byte[] raw, int i)
    {
        float F(int j) => BitConverter.ToSingle(raw, 48*i + 4*j);
        return new(new(F(0), F(1), F(2)), new(F(4), F(5), F(6), F(7)), new(F(8), F(9), F(10)));
    }

    private static int SavedGoat(JsonElement data)
    {
        var files = data[1].EnumerateArray().Select(raw =>
            HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(raw.GetBytesFromBase64()))).ToArray();
        var rig = AnimationRig(files[0].All<hkaSkeleton>().Single(s => s.m_bones.Count == 56));
        var outer = files[^2].First<hkbBehaviorGraph>()!;
        var root = files[^2].All<hkbStateMachine>().Single(m => m.m_name == "StandingIdleBehavior");
        var links = new BehaviorLinks(outer, path => path.Equals(@"Behaviors\NonCombatIdle.hkx", StringComparison.OrdinalIgnoreCase)
            ? files[1].First<hkbBehaviorGraph>() : null);
        string[] names = ["Main_Idle", "Idle_GoatCallClip", "Idle_GoatShakeClip"];
        var resolve = SavedClips(files, rig, names, namedCues: true);
        var defaults = (TransitionEvents)files[^1].First<hkbProjectData>()!.m_defaultEventMode;
        var player = new MachinePlayer(root, links.Words, resolve, links.EventId, defaults, links: links);
        int Index(string clip) => Array.IndexOf(names, clip);
        int steps = 0, clocks = 0, events = 0;
        foreach (var frame in data[2].EnumerateArray())
        {
            var result = player.Step(frame[1].GetSingle(), frame[0].Deserialize<int[]>()!);
            var row = data[3][steps++];
            var linked = row[14];
            var child = linked[0][0];
            var state = player.Nested!;
            var deliveries = result.Before.Concat(result.After).SelectMany(e =>
                new[] { (1, e.Child!.Value.LocalEventId), (0, e.EventId) });
            if (player.Runtime.Current.m_stateId != row[0].GetInt32() || player.Runtime.TimeInState != row[1].GetSingle() ||
                state.Id != child[0].GetInt32() || state.TimeInState != child[1].GetSingle() ||
                state.PreviousId != child[2].GetInt32() ||
                !state.Active.Zip(state.Ages).SequenceEqual(child[3].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetSingle()))) ||
                !player.ActiveClocks.Select(c => (Index(c.Clip), c.Local)).SequenceEqual(
                    row[2].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetSingle()))) ||
                !result.Queued.SequenceEqual(row[3].Deserialize<int[]>()!) ||
                !result.Before.Select(e => e.EventId).SequenceEqual(row[4].Deserialize<int[]>()!) ||
                !result.After.Select(e => e.EventId).SequenceEqual(row[5].Deserialize<int[]>()!) ||
                !deliveries.SequenceEqual(linked[1].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetInt32()))) ||
                !result.Activated.Select(Index).SequenceEqual(row[6].Deserialize<int[]>()!) ||
                !result.Deactivated.Select(Index).SequenceEqual(row[7].Deserialize<int[]>()!) ||
                !result.ClipUpdates.Select(u => Index(u.Clip)).SequenceEqual(row[8].Deserialize<int[]>()!) ||
                !result.ClipUpdates.Select(u => u.Delta).SequenceEqual(row[11].Deserialize<float[]>()!) ||
                !result.NestedUpdates.Single().EffectSteps.SequenceEqual(row[12].Deserialize<float[]>()!))
                throw new InvalidDataException($"Linked goat step {steps}: state, clock, delta or event mismatch.");
            var raw = linked[6].GetBytesFromBase64();
            for (int j = 0; j < rig.Count; j++)
                if (result.Pose.Local[j] != Local(raw, j))
                    throw new InvalidDataException($"Linked goat {steps}/{j}: {result.Pose.Local[j]} vs {Local(raw, j)}.");
            clocks += row[2].GetArrayLength();
            events += linked[1].GetArrayLength();
        }
        if ((steps, clocks, events) != (110, 166, 24)) throw new InvalidDataException("Incomplete linked goat capture.");
        Console.WriteLine($"AE7230 linked goat: {steps} steps, {clocks} clocks, {events} deliveries, {steps * rig.Count} exact published local transforms.");
        return steps * rig.Count;
    }

    private static int SavedAttack(JsonElement data)
    {
        var files = data[1].EnumerateArray().Select(raw =>
            HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(raw.GetBytesFromBase64()))).ToArray();
        var rig = AnimationRig(files[0].All<hkaSkeleton>().Single(s => s.m_bones.Count == 99));
        var graph = files[1].First<hkbBehaviorGraph>()!;
        var root = files[1].All<hkbStateMachine>().Single(m => m.m_name == "1HM_1stPAttackRightBehavior");
        var defaults = (TransitionEvents)files[^1].First<hkbProjectData>()!.m_defaultEventMode;
        var names = root.m_states.Select(s => s.m_generator!.m_name).ToArray();
        var resolve = SavedClips(files, rig, names);
        int Index(string clip) => Array.IndexOf(names, clip);
        int steps = 0, clocks = 0, events = 0, effects = 0;
        foreach (var schedule in data[2].EnumerateArray())
        {
            var variables = Variables.Of(graph);
            var player = new MachinePlayer(root, variables, resolve, int.Parse, defaults);
            int i = 0;
            foreach (var frame in schedule[0].EnumerateArray())
            {
                variables.Set("blendAttackRelease", frame[2][0].GetSingle());
                variables.Set("weaponSpeedMult", frame[2][1].GetSingle());
                var result = player.Step(frame[1].GetSingle(), frame[0].Deserialize<int[]>()!);
                var row = schedule[1][i++];
                var runtime = player.Runtime;
                if (runtime.Current.m_stateId != row[0].GetInt32() || runtime.TimeInState != row[1].GetSingle() ||
                    !player.ActiveClocks.Select(c => (Index(c.Clip), c.Local)).SequenceEqual(
                        row[2].EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetSingle()))) ||
                    !result.Queued.SequenceEqual(row[3].Deserialize<int[]>()!) ||
                    !result.Before.Select(e => e.EventId).SequenceEqual(row[4].Deserialize<int[]>()!) ||
                    !result.After.Select(e => e.EventId).SequenceEqual(row[5].Deserialize<int[]>()!) ||
                    !result.Activated.Select(Index).SequenceEqual(row[6].Deserialize<int[]>()!) ||
                    !result.Deactivated.Select(Index).SequenceEqual(row[7].Deserialize<int[]>()!) ||
                    !result.ClipUpdates.Select(u => Index(u.Clip)).SequenceEqual(row[8].Deserialize<int[]>()!) ||
                    !runtime.ActiveTargets.SequenceEqual(row[9].Deserialize<int[]>()!) ||
                    !runtime.ActiveAges.SequenceEqual(row[10].Deserialize<float[]>()!) ||
                    !result.ClipUpdates.Select(u => u.Delta).SequenceEqual(row[11].Deserialize<float[]>()!) ||
                    !result.EffectSteps.SequenceEqual(row[12].Deserialize<float[]>()!) ||
                    runtime.PendingCount != row[14][0].GetInt32() ||
                    !runtime.ActiveDurations.Zip(runtime.ActiveRemaining).SequenceEqual(
                        row[15].EnumerateArray().Select(c => (c[0].GetSingle(), c[1].GetSingle()))))
                    throw new InvalidDataException($"Attack release step {steps+1}: state, gate, clock, event or deadline mismatch.");
                var raw = row[14][1].GetBytesFromBase64();
                for (int j = 0; j < rig.Count; j++)
                    if (result.Pose.Local[j] != Local(raw, j))
                        throw new InvalidDataException($"Attack release {steps+1}/{j}: {result.Pose.Local[j]} vs {Local(raw, j)}.");
                steps++;
                clocks += row[2].GetArrayLength();
                events += result.Before.Length + result.After.Length;
                effects += row[15].GetArrayLength();
            }
        }
        if ((steps, clocks, events, effects) != (300, 307, 29, 7))
            throw new InvalidDataException("Incomplete attack release schedules.");
        Console.WriteLine($"ACDD80 attack release: {steps} steps, {clocks} clocks, {events} events, {effects} deadlines, {steps * rig.Count} exact published local transforms.");
        return steps * rig.Count;
    }

    private static int SavedBlender(JsonElement data)
    {
        var (name, bones, expectedClocks, expectedEvents) = data[0].GetString() switch
        {
            "staff" => ("MagicAndStaffLeftHandChangeForceEquip", 99, 218, 12),
            "sabrecat" => ("StaggerBackBlend_SabreCat", 64, 146, 15),
            "twohand" => ("2HM_StaggerBack_Blend", 99, 164, 16),
            "right" => ("Blend_MT_Right", 86, 182, 76),
            "switch" => ("MLh_Equip_SneakStanding_BoneSwitch", 99, 182, 4),
            "leftMask" => ("1HMForceEquip_MagicBlend", 99, 182, 2),
            "rightMask" => ("H2H_Staff_EquipBlend", 99, 182, 4),
            "headMask" => ("Attack_SpinBlend", 41, 182, 9),
            _ => throw new InvalidDataException("Unknown saved blender.")
        };
        var files = data[1].EnumerateArray().Select(raw =>
            HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(raw.GetBytesFromBase64()))).ToArray();
        var rig = AnimationRig(files[0].All<hkaSkeleton>().Single(s => s.m_bones.Count == bones));
        var graph = files[1].First<hkbBehaviorGraph>()!;
        bool isSwitch = data[0].GetString() == "switch";
        hkbGenerator root = isSwitch ? files[1].All<BSBoneSwitchGenerator>().Single(b => b.m_name == name)
            : files[1].All<hkbBlenderGenerator>().Single(b => b.m_name == name);
        var properties = files[^1].First<hkbCharacterData>() is { } character ? Properties.Of(character) : null;
        var variables = Variables.Of(graph);
        bool staff = data[0].GetString() == "staff";
        string[] names = isSwitch ? ["SneakMTIdle", "MLh_Equip"] :
            staff ? ["Stf_Equip", "MRh_and_Stf_ForceEquipClip", "MRh_Idle"] :
            ((hkbBlenderGenerator)root).m_children.Select(c => ((hkbClipGenerator)c.m_generator!).m_name).ToArray();
        var tags = files[1].First<hkbBehaviorGraphStringData>()!.m_eventNames;
        var resolve = SavedClips(files, rig, names);
        BlenderPlayer? player = null;
        int step = 0, clocks = 0, events = 0;
        foreach (var row in data[2].EnumerateArray())
        {
            if (properties == null)
                variables.Set(staff ? "fMagicForceEquipBlendValue" : name == "Blend_MT_Right" ? "SpeedSampled" :
                    "staggerMagnitude", row[0].GetSingle());
            player ??= BlenderPlayer.FromGenerator(root, variables, resolve, properties: properties);
            var frame = step == 0 ? player.Current : player.Step(1f/30);
            if (frame.Frequency != row[2][0].GetSingle() || frame.SyncTime != row[2][1].GetSingle() ||
                frame.Nodes[^1].Cyclic != row[2][2].GetBoolean() ||
                !frame.Nodes[^1].Points.SequenceEqual(row[5].EnumerateArray().Select(p =>
                    new SyncPoint(tags[p[0].GetInt32()], p[1].GetSingle()))) ||
                !frame.Updates.SequenceEqual(row[6].EnumerateArray().Select(d =>
                    new BlenderDelta(d[0].GetInt32(), d[1].GetSingle()))) ||
                frame.Pose.Clocks.Length != row[1].GetArrayLength() ||
                !frame.Pose.Crossings.Select(c => int.Parse(c.Event)).SequenceEqual(row[3].Deserialize<int[]>()!))
                throw new InvalidDataException($"{name} membership, parent clock or events at step {step}.");
            for (int j = 0; j < frame.Pose.Clocks.Length; j++)
            {
                var c = frame.Pose.Clocks[j];
                var expected = row[1][j];
                if (c.Clip != names[expected[0].GetInt32()] || c.Local != expected[1].GetSingle() ||
                    frame.Elapsed[j] != expected[2].GetSingle())
                    throw new InvalidDataException($"{name} clock {step}/{j}: {c} vs {expected}");
                clocks++;
            }
            events += frame.Pose.Crossings.Count;
            var local = frame.Pose.Publish(rig).Local;
            var raw = row[4].GetBytesFromBase64();
            for (int i = 0; i < rig.Count; i++)
                if (local[i] != Local(raw, i))
                    throw new InvalidDataException($"{name} {step}/{i}: {local[i]} vs {Local(raw, i)}");
            step++;
        }
        if ((step, clocks, events) != (91, expectedClocks, expectedEvents))
            throw new InvalidDataException($"Incomplete {name} schedule.");
        Console.WriteLine($"ACDD80 {name}: {step} snapshots, {clocks} clocks, {events} events, {step * rig.Count} exact published local transforms.");
        return step * rig.Count;
    }

    private static Func<hkbClipGenerator, MotionClip> SavedClips(HavokFile[] files, Skeleton rig, string[] names,
        bool namedCues = false)
    {
        var graph = files[1].First<hkbBehaviorGraph>()!;
        var tags = files[1].First<hkbBehaviorGraphStringData>()!.m_eventNames;
        return g =>
        {
            var binding = files[2 + Array.IndexOf(names, g.m_name)].All<hkaAnimationBinding>().Single();
            var animation = binding.m_animation!;
            var annotations = animation.m_annotationTracks.SelectMany(t => t.m_annotations)
                .Select(a => (a.m_time, tags.IndexOf(a.m_text)));
            List<SyncPoint> markers = [];
            List<Cue> cues = [];
            foreach (var (t, syncTime) in ClipTriggers.ResolveWithSync(g, animation.m_duration, annotations))
            {
                uint flags = graph.m_data!.m_eventInfos[t.EventId].m_flags;
                if ((flags & 2) != 0) markers.Add(new(tags[t.EventId], syncTime));
                if ((flags & 1) == 0) cues.Add(new(namedCues ? tags[t.EventId] : t.EventId.ToString(), t.Time, t.Acyclic));
            }
            return MotionClip.FromSpline(g.m_name, rig, binding, g.m_mode == 1, g.m_startTime, g.m_playbackSpeed,
                markers, cues, enforcedDuration: g.m_enforcedDuration);
        };
    }

    private static int SparseClips(JsonElement data)
    {
        var files = data[1].EnumerateArray().Select(raw =>
            HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(raw.GetBytesFromBase64()))).ToArray();
        var rig = AnimationRig(files[0].All<hkaSkeleton>().Single(s => s.m_bones.Count == 86));
        var clips = files.Skip(1).Select((file, i) => MotionClip.FromSpline("clip"+i, rig,
            file.All<hkaAnimationBinding>().Single(), loop: false)).ToArray();
        int count = 0;
        foreach (var run in data[2].EnumerateArray())
        {
            var sequence = run[1].EnumerateArray().Select(i => clips[i.GetInt32()]).ToArray();
            var player = new MotionPlayer(sequence[0], nativeClocks: true);
            var blender = run[0].GetString() == "blender" ?
                new BlenderPlayer([new(sequence[0], .25f), new(sequence[1], .75f)]) : null;
            if (blender == null) player.Transition(sequence[1], new(.5));
            int step = 0;
            foreach (var sample in run[2].EnumerateArray())
            {
                if (step > 0)
                {
                    if (blender != null) blender.Step(1f/32);
                    else player.Step(1f/32);
                }
                if (step == 4 && blender == null) player.Transition(sequence[2], new(.5));
                var frame = blender?.Current.Pose ?? player.Snapshot();
                var published = frame.Publish(rig);
                var mask = UInt128.Parse(sample[0].GetString()![2..], System.Globalization.NumberStyles.HexNumber);
                var raw = sample[1].GetBytesFromBase64();
                for (int i = 0; i < rig.Count; i++)
                {
                    if (frame.Has(i) != ((mask >> i & 1) != 0) || published.Local[i] != Local(raw, i))
                        throw new InvalidDataException($"{run[0]} {run[1]} step {step}, bone {i}: " +
                            $"{published.Local[i]} vs {Local(raw, i)}");
                    count++;
                }
                step++;
            }
        }
        return count;
    }

    private static int FilledClip(JsonElement data)
    {
        HavokFile File(int index) => HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(data[index].GetBytesFromBase64()));
        var rig = AnimationRig(File(2).All<hkaSkeleton>().Single(s => s.m_bones.Count == data[4].GetInt32()));
        bool publish = data[0].GetString() == "publish";
        var clip = MotionClip.FromSpline(data[1].GetString()!, rig, File(3).All<hkaAnimationBinding>().Single(),
            loop: false, fillMissing: !publish);
        int count = 0;
        foreach (var row in data[5].EnumerateArray())
        {
            float time = row[0].GetSingle();
            var pose = clip.Generate(time, BoneTransform.Identity, BoneTransform.Identity, row[1].GetSingle());
            if (publish && (pose.Has(83) || Enumerable.Range(0, 83).Any(i => !pose.Has(i))))
                throw new InvalidDataException("Expected 83 authored dragon bones before publication.");
            var local = publish ? new MotionPlayer(clip, time, nativeClocks: true).Snapshot().Publish(rig).Local : pose.Local;
            var raw = row[2].GetBytesFromBase64();
            if (raw.Length != rig.Count*48) throw new InvalidDataException("Invalid filled pose.");
            for (int i = 0; i < rig.Count; i++)
            {
                var want = Local(raw, i);
                if ((!publish && !pose.Has(i)) || local[i] != want)
                    throw new InvalidDataException($"{clip.Name}@{row[0]} bone {i}: {local[i]} vs {want}");
                count++;
            }
        }
        return count;
    }

    private static void Wolf(JsonElement data)
    {
        var files = data[1].EnumerateArray().Select(raw =>
            HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(raw.GetBytesFromBase64()))).ToArray();
        var mapping = files[3].All<hkaSkeletonMapper>().Single(m => m.m_mapping.m_skeletonA!.m_bones.Count == 50).m_mapping;
        var rig = AnimationRig(mapping.m_skeletonA!);
        var clips = files.Take(3).Select((file, i) =>
        {
            var binding = file.All<hkaAnimationBinding>().Single();
            return MotionClip.FromSpline(i.ToString(), rig, binding, loop: false);
        }).ToArray();
        int samples = 0, generated = 0, blended = 0;
        float maxPosition = 0, maxRotation = 0, maxScale = 0;
        void Compare(GeneratorPose pose, JsonElement result, bool blend)
        {
            ulong valid = result.GetProperty("valid").GetUInt64();
            if (pose.Additive != result.GetProperty("additive").GetBoolean())
                throw new InvalidDataException("Unexpected spline additive flag.");
            for (int j = 0; j < pose.Local.Length; j++)
            {
                if (pose.Has(j) != ((valid & (1UL << j)) != 0))
                    throw new InvalidDataException($"Invalid spline binding at {j}.");
                if (!pose.Has(j)) continue;
                var want = Read(result.GetProperty("tracks")[2+j]);
                var got = pose.Local[j];
                if (!blend)
                {
                    if (got != want) throw new InvalidDataException($"Spline {samples}/{j}: {got} vs {want}.");
                    generated++;
                    continue;
                }
                maxPosition = Math.Max(maxPosition, Vector3.Distance(want.Translation, got.Translation));
                maxRotation = Math.Max(maxRotation, (want.Rotation - got.Rotation).Length());
                maxScale = Math.Max(maxScale, Vector3.Distance(want.Scale, got.Scale));
                blended++;
            }
        }
        var rest = rig.Bones.Select(b => b.ReferencePose).ToArray();
        foreach (var row in data[2].EnumerateArray())
        {
            var a = clips[row[0].GetInt32()].Generate(row[1].GetSingle(), BoneTransform.Identity, BoneTransform.Identity);
            var b = clips[2].Generate(row[2].GetSingle(), BoneTransform.Identity, BoneTransform.Identity);
            Compare(a, row[5], false);
            Compare(b, row[6], false);
            float weight = row[3].GetSingle();
            var mask = row[4].Deserialize<float[]>();
            var blendedPose = GeneratorBlend.Generate([new(a, 1), new(b, weight, 0, mask)], rest);
            Compare(blendedPose, row[7], true);
            var mixer = new MotionMixer([
                new(MotionPlayer.ForMixer(clips[row[0].GetInt32()], row[1].GetSingle()), 1),
                new(MotionPlayer.ForMixer(clips[2], row[2].GetSingle()), weight, 0, mask)]);
            var frame = mixer.Snapshot();
            if (!frame.Local.SequenceEqual(blendedPose.Local) || Enumerable.Range(0, rig.Count).Any(i => !frame.Has(i)))
                throw new InvalidDataException($"Fixed wolf mixer lost a binding at sample {samples}.");
            samples++;
        }
        Console.WriteLine($"59257 wolf: {generated} exact transforms; 59528: {blended} blends, " +
            $"peak XYZ {maxPosition:G6}, rotation {maxRotation:G6}, scale {maxScale:G6}.");
        if (samples != 150 || generated != 9750 || blended != 7500 ||
            !(maxPosition <= 2e-6 && maxRotation <= 2e-6 && maxScale <= 2e-6))
            throw new InvalidDataException("Wolf recovery blend mismatch.");
        WolfRecovery(data, files, rig, new RagdollMapper(mapping));
        float error = 0;
        int echoed = 0;
        foreach (var run in data[6].EnumerateArray())
        {
            var clip = MotionClip.FromSpline("left", rig, files[0].All<hkaAnimationBinding>().Single(),
                run.GetProperty("loop").GetInt32() != 0, run.GetProperty("start").GetSingle(), run.GetProperty("rate").GetSingle());
            var player = new MotionPlayer(clip, run.GetProperty("at").GetSingle(), nativeClocks: true);
            var modes = run.GetProperty("modes");
            int i = 0;
            foreach (var row in run.GetProperty("rows").EnumerateArray())
            {
                if (i < modes.GetArrayLength())
                    player.Transition(clip, new Fade(modes[i][1].GetSingle(), Reentry: (Reentry)modes[i][0].GetInt32()));
                var frame = player.Step(run.GetProperty("dt").GetSingle());
                if (frame.Clocks.Single().Local != row.GetProperty("local").GetSingle())
                    throw new InvalidDataException($"Wolf echo clock {i}");
                var expected = row.GetProperty("pose").GetProperty("tracks");
                for (int j = 0; j < rig.Count; j++)
                {
                    var got = frame.Local[j];
                    var want = Read(expected[2+j]);
                    error = Math.Max(error, (got.Rotation - want.Rotation).Length());
                    if (got.Translation != want.Translation || got.Scale != want.Scale || !(error <= 2e-6))
                        throw new InvalidDataException($"Wolf echo {i}/{j}: {got} vs {want}");
                    echoed++;
                }
                i++;
            }
        }
        if (echoed != 3200) throw new InvalidDataException("Missing wolf echo samples.");
        Console.WriteLine($"Wolf re-entry: {echoed} local transforms, peak rotation error {error:G6}.");
    }

    private static void WolfRecovery(JsonElement data, HavokFile[] files, Skeleton rig, RagdollMapper mapper)
    {
        var properties = Properties.Of(files[4].First<hkbCharacterData>()!);
        var variables = Variables.Of(files[5].First<hkbBehaviorGraph>()!);
        var selector = files[5].All<hkbManualSelectorGenerator>().Single();
        var tags = files[5].First<hkbBehaviorGraphStringData>()!.m_eventNames;
        string[] names = ["ReanimateLeft", "Wolf face offset", "ReanimateRight", "GetUpLeft", "GetUpRight"];
        MotionClip Resolve(hkbClipGenerator g)
        {
            int id = Array.IndexOf(names, g.m_name);
            var binding = files[id switch { 0 or 3 => 0, 2 or 4 => 1, 1 => 2, _ => throw new InvalidDataException() }]
                .All<hkaAnimationBinding>().Single();
            var animation = binding.m_animation!;
            var annotations = animation.m_annotationTracks.SelectMany(t => t.m_annotations)
                .Select(a => (a.m_time, tags.IndexOf(a.m_text)));
            var cues = ClipTriggers.Resolve(g, animation.m_duration, annotations)
                .Select(t => new Cue(t.EventId.ToString(), t.Time, t.Acyclic));
            return MotionClip.FromSpline(g.m_name, rig, binding, false, g.m_startTime, g.m_playbackSpeed, cues: cues)
                .WithCrop(g.m_cropStartAmountLocalTime, g.m_cropEndAmountLocalTime);
        }
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        static RagdollSample Sample(JsonElement f) => new(new Dictionary<int, Vector3>
            { [0] = V(f[3][0]), [11] = V(f[3][1]), [10] = V(f[3][2]) },
            new Dictionary<int, Vector3> { [0] = V(f[4]) });
        var bodies = new RagdollInput(mapper, Vector3.UnitZ, Sample(data[3][0]));
        BlenderPlayer? player = null;
        int i = 0, candidates = 0, controls = 0, events = 0, previous = -1;
        float error = 0;
        foreach (var f in data[3].EnumerateArray())
        {
            var row = data[5][i];
            int arm = f[0].GetInt32();
            variables.Set("iGetUpType", arm);
            bodies.Sample = Sample(f);
            if (previous != arm)
            {
                var matcher = (hkbPoseMatchingGenerator)selector.m_generators[arm];
                foreach (var child in matcher.m_children)
                {
                    var b = (hkbBlenderGenerator)child.m_generator!;
                    var mapped = mapper.Candidate(b.m_children.Select(c =>
                        (Resolve((hkbClipGenerator)c.m_generator!), c.m_weight)).ToArray());
                    var expected = data[4][candidates++];
                    for (int j = 0; j < mapped.Length; j++)
                        if (mapped[j] != Read(expected[j]))
                            throw new InvalidDataException($"Wolf candidate {candidates}/{j}: {mapped[j]} vs {Read(expected[j])}");
                }
                previous = arm;
            }
            player ??= BlenderPlayer.FromGenerator(selector, variables, Resolve, bodies, properties);
            int[] inputs = f[1].Deserialize<int[]>()!;
            var frame = i == 0 ? player.Current : player.StepEvents(f[2].GetSingle(), inputs, int.Parse);
            var m = player.Matches.Single();
            if (arm != row[0].GetInt32() || m.Playing != (row[1].GetInt32() != 0) || m.Current != row[2].GetInt32() ||
                m.Best != row[3].GetInt32() || m.TimeSinceBetter != row[4].GetSingle() || m.Error != row[5].GetSingle() ||
                m.ResetPending != (row[6].GetInt32() != 0) || !m.Weights.SequenceEqual(row[7].Deserialize<float[]>()!))
                throw new InvalidDataException($"Wolf matcher row {i}: {JsonSerializer.Serialize(m)}");
            var clocks = frame.Pose.Clocks.DistinctBy(c => c.Clip).ToArray();
            if (clocks.Length != row[8].GetArrayLength()) throw new InvalidDataException($"Wolf membership {i}");
            for (int j = 0; j < clocks.Length; j++)
            {
                var c = row[8][j];
                if (clocks[j].Clip != names[c[0].GetInt32()] || clocks[j].Local != c[1].GetSingle() ||
                    frame.Elapsed[j] != c[2].GetSingle())
                    throw new InvalidDataException($"Wolf clock {i}/{j}: {clocks[j]} vs {c}");
                controls++;
            }
            if (!inputs.Concat(frame.Pose.Crossings.Select(c => int.Parse(c.Event))).SequenceEqual(row[11].Deserialize<int[]>()!))
                throw new InvalidDataException($"Wolf events {i}: {row[11]}");
            events += row[11].GetArrayLength();
            var local = frame.Pose.Publish(rig).Local;
            for (int j = 0; j < local.Length; j++)
            {
                var want = Read(row[13][j]);
                var got = local[j];
                error = Math.Max(error, (want.Rotation - got.Rotation).Length());
                if (want.Translation != got.Translation || want.Scale != got.Scale || !(error <= 2e-6))
                    throw new InvalidDataException($"Wolf pose {i}/{j}: {got} vs {want}");
            }
            i++;
        }
        if ((i, candidates, controls, events) != (100, 6, 204, 8)) throw new InvalidDataException("Incomplete wolf replay.");
        Console.WriteLine($"Wolf selector: {candidates*mapper.TargetCount} exact mapped transforms, {controls} clocks, " +
            $"{events} events, {i*rig.Count} local transforms, peak rotation error {error:G6}.");
    }

    private static (int Clips, int Local) MirroredClips(JsonElement data)
    {
        HavokFile File(int index) => HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(data[index].GetBytesFromBase64()));
        int n = data[4].GetInt32(), count = 0;
        var rig = AnimationRig(File(2).All<hkaSkeleton>().Single(s => s.m_bones.Count == n));
        var mirror = new BoneMirror(rig, File(3).All<hkbMirroredSkeletonInfo>().Single());
        for (int i = -1; i < n; i++)
        {
            var a = data[5][i+1].Deserialize<float[]>()!;
            var expected = new Quaternion(a[0], a[1], a[2], a[3]);
            if (mirror.Frame(i) != expected)
                throw new InvalidDataException($"{data[1]} frame {i}: {mirror.Frame(i)} vs {expected}");
        }
        foreach (var row in data[6].EnumerateArray())
        {
            var file = HavokFile.Of((hkRootLevelContainer)Util.ReadHKX(row[1].GetBytesFromBase64()));
            var clip = MotionClip.FromSpline(row[0].GetString()!, rig, file.All<hkaAnimationBinding>().Single())
                .WithMirror(mirror);
            foreach (var sample in row[2].EnumerateArray())
            {
                var pose = clip.Generate(sample[0].GetSingle(), BoneTransform.Identity, BoneTransform.Identity);
                var raw = sample[2].GetBytesFromBase64();
                var mask = UInt128.Parse(sample[1].GetString()![2..], System.Globalization.NumberStyles.HexNumber);
                for (int i = 0; i < n; i++)
                {
                    if (pose.Additive != (row[3].GetInt32() != 0) || pose.Has(i) != ((mask >> i & 1) != 0))
                        throw new InvalidDataException($"Mirrored track validity on {clip.Name} bone {i}");
                    if (!pose.Has(i)) continue;
                    var want = Local(raw, i);
                    if (pose.Local[i] != want)
                        throw new InvalidDataException($"{clip.Name}@{sample[0]} bone {i}: {pose.Local[i]} vs {want}");
                    count++;
                }
            }
        }
        return (data[6].GetArrayLength(), count);
    }

    public static int Splines()
    {
        int files = 0, samples = 0, transforms = 0, scalars = 0, nonfinite = 0, affected = 0;
        int wolf = 0, rejected = 0, filled = 0, published = 0;
        int mirrors = 0, bindings = 0, reflected = 0, sparse = 0, attack = 0, goat = 0;
        Dictionary<string, int> saved = [];
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            if (row[0].GetString() is "staff" or "sabrecat" or "twohand" or "right" or "switch" or
                "leftMask" or "rightMask" or "headMask")
            {
                saved.Add(row[0].GetString()!, SavedBlender(row));
                continue;
            }
            if (row[0].GetString() == "goat")
            {
                goat += SavedGoat(row);
                continue;
            }
            if (row[0].GetString() == "attack")
            {
                attack += SavedAttack(row);
                continue;
            }
            if (row[0].GetString() == "sparse")
            {
                sparse += SparseClips(row);
                continue;
            }
            if (row[0].GetString() == "mirror")
            {
                var result = MirroredClips(row);
                mirrors++;
                bindings += result.Clips;
                reflected += result.Local;
                continue;
            }
            if (row[0].GetString() == "publish")
            {
                published += FilledClip(row);
                continue;
            }
            if (row[0].GetString() == "fill")
            {
                filled += FilledClip(row);
                continue;
            }
            if (row[0].GetString() == "wolf")
            {
                Wolf(row);
                wolf++;
                continue;
            }
            var root = (hkRootLevelContainer)Util.ReadHKX(row[1].GetBytesFromBase64());
            var clip = root.m_namedVariants.Select(v => v.m_variant).OfType<hkaAnimationContainer>()
                .SelectMany(c => c.m_animations).OfType<hkaSplineCompressedAnimation>().Single();
            var sampler = new SplineSampler(clip);
            var tracks = new BoneTransform[sampler.TrackCount];
            var floats = new float[sampler.FloatCount];
            files++;
            int before = nonfinite;
            foreach (var sample in row[2].EnumerateArray())
            {
                float t = sample[0].GetSingle();
                sampler.Sample(t, tracks, floats);
                if (tracks.Any(a => !float.IsFinite(a.Translation.LengthSquared() + a.Scale.LengthSquared())))
                {
                    // Isolate invalid pose data from sparse/paired rig validation.
                    var rig = new Skeleton { Name = "identity", Bones = Enumerable.Range(0, tracks.Length)
                        .Select(j => new Bone(j.ToString(), -1, BoneTransform.Identity)).ToArray() };
                    var motion = MotionClip.FromSpline("invalid", rig, new() { m_animation = clip });
                    try
                    {
                        motion.Generate(t, BoneTransform.Identity, BoneTransform.Identity);
                        throw new InvalidOperationException($"Accepted invalid pose {row[0]}@{t}.");
                    }
                    catch (InvalidDataException) { rejected++; }
                }
                var bytes = sample[1].GetBytesFromBase64();
                if (bytes.Length != 48*tracks.Length + 4*floats.Length) throw new InvalidDataException();
                void Check(int lane, float value)
                {
                    float expected = BitConverter.ToSingle(bytes, lane*4);
                    if (!value.Equals(expected))
                        throw new InvalidDataException($"{row[0]}@{t}, lane {lane}: {expected:R} vs {value:R}");
                    if (!float.IsFinite(value)) nonfinite++;
                }
                for (int i = 0; i < tracks.Length; i++)
                {
                    var a = tracks[i];
                    for (int j = 0; j < 3; j++)
                    {
                        Check(i*12+j, a.Translation[j]);
                        Check(i*12+8+j, a.Scale[j]);
                    }
                    for (int j = 0; j < 4; j++) Check(i*12+4+j, a.Rotation[j]);
                }
                for (int i = 0; i < floats.Length; i++) Check(tracks.Length*12+i, floats[i]);
                samples++;
                transforms += tracks.Length;
                scalars += floats.Length;
            }
            if (before != nonfinite) affected++;
        }
        Console.WriteLine($"C4CA00 splines: {files} files, {samples} samples, {transforms} transforms, " +
            $"{scalars} float samples, {nonfinite} nonfinite components in {affected} files, {rejected} rejected poses.");
        Console.WriteLine($"59257 flag 8: {filled} exact local transforms.");
        Console.WriteLine($"ACDD80 dragon: {published} exact published local transforms.");
        Console.WriteLine($"59257 flag 4: {mirrors} rigs, {bindings} bindings, {reflected} exact local transforms.");
        Console.WriteLine($"ACDD80 sparse Riekling: {sparse} exact validity and published local transforms.");
        return (mirrors, bindings, reflected, sparse, attack, goat) == (50, 240, 56425, 6708, 29700, 6160) &&
            saved.Count == 8 && saved.Values.Sum() == 91 * (99 + 64 + 99 + 86 + 99 + 99 + 99 + 41) &&
            (files, samples, transforms, scalars, nonfinite, affected, rejected, wolf, filled, published) ==
            (6126, 19894, 1550171, 34787, 1866, 59, 296, 1, 4266, 13 * 9 * 84) ? 0 : 1;
    }

    public static int Bank(string directory)
    {
        var bank = new MotionBank(directory);
        using var reader = new BinaryReader(Console.OpenStandardInput());
        if (Convert.ToHexStringLower(reader.ReadBytes(32)) != bank.Digest)
            throw new InvalidDataException("Native bank digest mismatch.");
        int frames = 0;
        float translation = 0, rotation = 0, scale = 0;
        string worst = "exact";
        int requests = 0;
        float travel = 0, angles = 0;
        foreach (var name in bank.Names)
        {
            var source = bank.Read(name);
            // Test the inclusive last sample, independent of wrapping policy.
            var clip = new MotionClip(name, bank.Rig, source.Animation, loop: false);
            for (int i = 0; i < clip.Animation.FrameCount * 2 - 1; i++)
            {
                var time = reader.ReadSingle();
                var pose = clip.Generate(time, BoneTransform.Identity, BoneTransform.Identity);
                frames++;
                for (int j = 0; j < pose.Local.Length; j++)
                {
                    Vector4 Next() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var p = Next();
                    var q = Next();
                    var s = Next();
                    var a = pose.Local[j];
                    float error = Vector3.Distance(a.Translation, new(p.X, p.Y, p.Z));
                    if (error > translation) worst = $"{name}@{time:G6}/{bank.Rig.Bones[j].Name}";
                    translation = Math.Max(translation, error);
                    var b = new Quaternion(q.X, q.Y, q.Z, q.W);
                    rotation = Math.Max(rotation, Math.Min((a.Rotation - b).Length(), (a.Rotation + b).Length()));
                    scale = Math.Max(scale, Vector3.Distance(a.Scale, new(s.X, s.Y, s.Z)));
                }
            }
            var motion = source.Animation.RootMotion;
            var cache = new CacheSampler(motion, false, false);
            for (int i = 1; i < clip.Animation.FrameCount; i++)
            {
                float local = reader.ReadSingle(), dt = reader.ReadSingle();
                if (local != motion.Translations[i].Time || dt != source.Animation.FrameDuration)
                    throw new InvalidDataException($"Movement sample grid mismatch: {name}/{i}.");
                var request = AnimationMovement.Request([new(cache, local, 1, 1)], dt);
                Vector3 Next() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                travel = Math.Max(travel, Vector3.Distance(request.Translation, Next()));
                angles = Math.Max(angles, Vector3.Distance(request.Angles, Next()));
                requests++;
            }
        }
        if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("Extra native data.");
        Console.WriteLine($"59257 bank {bank.Digest}: {bank.Names.Count()} clips, {frames} samples, " +
            $"{frames * bank.Rig.Count} transforms. Peak XYZ {translation:G6} ({worst}), quaternion {rotation:G6}, scale {scale:G6}");
        Console.WriteLine($"32703 bank: {requests} dense movement steps. Peak XYZ {travel:G6}, angles {angles:G6}");
        return translation < 2e-6 && rotation < 2e-6 && scale < 2e-6 && travel < 2e-6 && angles < 2e-6 ? 0 : 1;
    }

    private static void Matching(JsonElement cases, Action<string, double, double, double> check)
    {
        var rig = new Skeleton { Name = "recovery", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator clip) => new(clip.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, loop: false);
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        static Quaternion Q(JsonElement v) => new(V(v), v[3].GetSingle());
        static MatchPoints Points(JsonElement p) => new(V(p[0]), V(p[1]), V(p[2]));
        foreach (var test in cases.EnumerateArray())
        {
            var s = test.GetProperty("settings");
            var node = new hkbPoseMatchingGenerator
            {
                m_worldFromModelRotation = Q(s[0]), m_blendSpeed = s[1].GetSingle(), m_minSpeedToSwitch = s[2].GetSingle(),
                m_minSwitchTimeNoError = s[3].GetSingle(), m_minSwitchTimeFullError = s[4].GetSingle(),
                m_startPlayingEventId = s[5].GetInt32(), m_startMatchingEventId = s[6].GetInt32(),
                m_rootBoneIndex = s[7][0].GetInt16(), m_otherBoneIndex = s[7][1].GetInt16(),
                m_anotherBoneIndex = s[7][2].GetInt16(), m_pelvisIndex = s[8].GetInt16()
            };
            var frames = test.GetProperty("frames");
            var candidates = test.GetProperty("candidates").EnumerateArray().Select(Points).ToArray();
            var up = V(test.GetProperty("up"));
            node.m_indexOfSyncMasterChild = -1;
            node.m_children = candidates.Select((_, j) => new hkbBlenderGeneratorChild
                { m_generator = new hkbClipGenerator { m_name = j.ToString() }, m_worldFromModelWeight = 1 }).ToList();
            var tree = test.GetProperty("rows")[0].GetArrayLength() > 8 ?
                BlenderPlayer.FromPoseMatching(node, Resolve, up, candidates, Points(frames[0][2])) : null;
            var m = tree?.Matcher ?? new PoseMatcher(node, up, candidates, Points(frames[0][2]));
            for (int j = 0; j < m.Keys.Length; j++)
            {
                var q = Q(test.GetProperty("keys")[j]);
                if (q != m.Keys[j]) throw new InvalidDataException($"Match key {j}: {q} vs {m.Keys[j]}");
                check("64166 match key", (q-m.Keys[j]).Length(), 0, 0);
            }
            for (int i = 0; i < frames.GetArrayLength(); i++)
            {
                var f = frames[i];
                var row = test.GetProperty("rows")[i];
                if (tree == null)
                {
                    foreach (var e in f[0].EnumerateArray()) m.Dispatch(e.GetInt32());
                    if (i != 0) m.Update(f[1].GetSingle(), f[2].ValueKind == JsonValueKind.Null ? null : Points(f[2]), V(f[3]));
                }
                else
                {
                    var frame = i == 0 ? tree.Current :
                        tree.StepMatching(f[1].GetSingle(), Points(f[2]), V(f[3]), f[0].Deserialize<int[]>()!);
                    var calls = frame.Order.Where(o => o.Action is BlenderAction.Update or BlenderAction.Seek);
                    if (!calls.Select(o => (o.Index, o.Action == BlenderAction.Seek, BitConverter.SingleToUInt32Bits(o.Seconds)))
                        .SequenceEqual(row[8].EnumerateArray().Select(a => (a[0].GetInt32(), a[1].GetInt32() != 0, a[2].GetUInt32()))))
                        throw new InvalidDataException($"Match update order {i}: {row[8]} vs {JsonSerializer.Serialize(calls)}");
                    foreach (var call in row[8].EnumerateArray())
                        check(call[1].GetInt32() == 0 ? "58510 match update" : "59582 match seek",
                            call[2].GetUInt32(), BitConverter.SingleToUInt32Bits(call[1].GetInt32() == 0 ?
                                frame.Updates.Single(u => u.Child == call[0].GetInt32()).Seconds :
                                frame.Seeks.Single(u => u.Child == call[0].GetInt32()).Seconds), 0);
                    if (frame.Active.Length != row[9].GetArrayLength()) throw new InvalidDataException("Matching active count.");
                    for (int j = 0; j < frame.Active.Length; j++)
                    {
                        var clock = row[9][j];
                        if (frame.Active[j] != clock[0].GetInt32() || frame.Pose.Clocks[j].Local != clock[1].GetSingle() ||
                            frame.Elapsed[j] != clock[2].GetSingle() || frame.Nodes[j].Frequency != clock[3].GetSingle() ||
                            frame.Nodes[j].SyncTime != clock[4].GetSingle())
                            throw new InvalidDataException($"Matching clock {i}/{j}: {clock} vs {frame.Pose.Clocks[j]}, {frame.Elapsed[j]}, {frame.Nodes[j]}");
                        check("58510 match clock", frame.Elapsed[j], clock[2].GetSingle(), 0);
                    }
                }
                if (m.Playing != (row[0].GetInt32() != 0) || m.Current != row[1].GetInt32() ||
                    m.Best != row[2].GetInt32() || m.TimeSinceBetter != row[3].GetSingle() ||
                    m.Error != row[4].GetSingle() || m.ResetPending != (row[5].GetInt32() != 0))
                    throw new InvalidDataException($"Matching frame {i}, {s}: {row} vs {m.Current}, {m.Best}, {m.TimeSinceBetter}, {m.Error}");
                check("64165 match error", m.Error, row[4].GetSingle(), 0);
                check("59583 match state", m.Current, row[1].GetInt32(), 0);
                for (int j = 0; j < m.Weights.Length; j++)
                {
                    check("59583 match weight", BitConverter.SingleToInt32Bits(m.Weights[j]),
                        BitConverter.SingleToInt32Bits(row[6][j].GetSingle()), 0);
                    check("59534 match membership", m.Weights[j] > 0 ? 1 : 0, row[7][j].GetInt32(), 0);
                }
            }
        }
    }

    private static void Handoff(hkbStateMachine machine, hkbGenerator shared, float alarm)
    {
        static hkbModifier Powered(float force, sbyte mode) => new hkbPoweredRagdollControlsModifier
        {
            m_enable = true, m_controlData = new() { m_maxForce = force, m_tau = .8f, m_damping = 1,
                m_proportionalRecoveryVelocity = 2, m_constantRecoveryVelocity = 1 },
            m_worldFromModelModeData = new() { m_poseMatchingBone1 = 1, m_poseMatchingBone2 = 2, m_mode = mode }
        };
        var first = machine.m_states[0];
        first.m_generator = new hkbModifierGenerator
        {
            m_name = "physics", m_generator = shared, m_modifier = new hkbModifierList
            {
                m_enable = true, m_modifiers = [
                    new hkbEventDrivenModifier { m_enable = true, m_activeByDefault = true,
                        m_activateEventId = -1, m_deactivateEventId = 70, m_modifier = Powered(0, 4) },
                    new hkbEventDrivenModifier { m_enable = true, m_activateEventId = 70, m_deactivateEventId = -1,
                        m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [
                            Powered(200, 2), new hkbTimerModifier { m_enable = true,
                                m_alarmTimeSeconds = alarm, m_alarmEvent = new() { m_id = 13 } }
                        ] } }
                ]
            }
        };
        first.m_transitions = new() { m_transitions = [new() { m_eventId = 13, m_toStateId = 1, m_flags = 256 }] };
        machine.m_states = [first, new() { m_enable = true, m_stateId = 1,
            m_generator = new hkbModifierGenerator { m_name = "recover", m_generator = shared,
                m_modifier = new hkbGetUpModifier { m_enable = true, m_groundNormal = Vector4.UnitZ,
                    m_duration = 1, m_alignWithGroundDuration = .25f, m_otherBoneIndex = 1, m_anotherBoneIndex = 2 } } }];
    }

    private static void Recovery(JsonElement cases, Action<string, double, double, double> check)
    {
        var rig = new Skeleton { Name = "recovery", Bones = Enumerable.Range(0, 3)
            .Select(i => new Bone(i.ToString(), -1, BoneTransform.Identity)).ToArray() };
        var identity = new Matrix4x4(0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0);
        var mapper = new RagdollMapper(new()
        {
            m_skeletonA = new() { m_parentIndices = [-1, -1, -1] },
            m_skeletonB = new() { m_parentIndices = [-1, -1, -1], m_bones = [new(), new(), new()],
                m_referencePose = [identity, identity, identity] },
            m_simpleMappings = Enumerable.Range(0, 3).Select(i => new hkaSkeletonMapperDataSimpleMapping
                { m_boneA = (short)i, m_boneB = (short)i, m_aFromBTransform = identity }).ToArray()
        });
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        static RagdollSample Sample(JsonElement f) => new(
            Enumerable.Range(0, 3).ToDictionary(i => i, i => V(f[3][i])),
            new Dictionary<int, Vector3> { [0] = V(f[4]) });
        static hkbPoseMatchingGenerator Match(int first, int count, JsonElement controls, float[][]? groups,
            hkbClipGenerator? overlay) => new()
        {
            m_name = first.ToString(), m_indexOfSyncMasterChild = -1,
            m_worldFromModelRotation = Quaternion.Identity, m_blendSpeed = first == 0 ? 1 : 8,
            m_minSpeedToSwitch = .2f, m_minSwitchTimeNoError = first == 0 ? .2f : .06f,
            m_startPlayingEventId = 13, m_startMatchingEventId = 11,
            m_rootBoneIndex = 0, m_otherBoneIndex = 1, m_anotherBoneIndex = 2,
            m_children = Enumerable.Range(first, count).Select(i => new hkbBlenderGeneratorChild
                { m_generator = Candidate(i, groups, overlay),
                    m_worldFromModelWeight = controls[i][1].GetSingle() }).ToList()
        };
        static hkbGenerator Candidate(int i, float[][]? groups, hkbClipGenerator? overlay)
        {
            if (groups == null) return new hkbClipGenerator { m_name = i.ToString() };
            int first = groups.Take(i).Sum(g => Math.Max(g.Length, 1));
            if (overlay != null) first = i == 0 ? 0 : i+1;
            if (groups[i].Length == 0) return new hkbClipGenerator { m_name = first.ToString() };
            return new hkbBlenderGenerator
            {
                m_name = $"candidate{i}", m_indexOfSyncMasterChild = -1,
                m_children = groups[i].Select((w, j) => new hkbBlenderGeneratorChild
                {
                    m_weight = w, m_worldFromModelWeight = j == 0 ? 1 : 0,
                    m_generator = j == 1 && overlay != null ? overlay : new hkbClipGenerator { m_name = (first+j).ToString() },
                    m_variableBindingSet = j == 1 && overlay != null ? new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_memberPath = "boneWeights", m_bitIndex = -1, m_bindingType = 1 }]
                    } : null
                }).ToList()
            };
        }
        foreach (var test in cases.EnumerateArray())
        {
            var controls = test.GetProperty("controls");
            var starts = test.TryGetProperty("starts", out var times) ? times.Deserialize<float[]>() : null;
            var groups = test.TryGetProperty("groups", out var layout) ? layout.Deserialize<float[][]>() : null;
            var overlay = test.TryGetProperty("face", out var face) ? new hkbClipGenerator { m_name = "1" } : null;
            var properties = overlay == null ? null : Properties.Of(new hkbCharacterData
            {
                m_stringData = new() { m_characterPropertyNames = [.. Enumerable.Range(0, 15).Select(i => $"p{i}"), "mask"] },
                m_characterPropertyInfos = [.. Enumerable.Range(0, 15).Select(_ => new hkbVariableInfo()), new() { m_type = 5 }],
                m_characterPropertyValues = new()
                {
                    m_wordVariableValues = [.. Enumerable.Range(0, 15).Select(_ => new hkbVariableValue()), new() { m_value = 1 }],
                    m_variantVariableValues = [new hkbBoneWeightArray(), new hkbBoneWeightArray
                        { m_boneWeights = face.Deserialize<float[]>()! }]
                }
            });
            MotionClip Resolve(hkbClipGenerator clip)
            {
                int id = int.Parse(clip.m_name);
                var pose = test.GetProperty("candidates")[id].EnumerateArray()
                    .Select(v => BoneTransform.Identity with { Translation = V(v) });
                var motion = new MotionClip(clip.m_name, rig, new()
                {
                    Duration = 1, TrackCount = 3, FrameCount = 2, FrameDuration = 1,
                    TrackToBone = [2, 1, 0], Transforms = [.. pose.Reverse(), .. Enumerable.Repeat(BoneTransform.Identity, 3)]
                }, loop: false, start: starts?[id] ?? 0, rate: controls[id][0].GetSingle(), cues: test.GetProperty("cues").EnumerateArray()
                    .Select(c => new Cue((id + c[1].GetInt32()).ToString(), c[0].GetSingle())));
                return id == 1 && test.TryGetProperty("crop", out var crop)
                    ? motion.WithCrop(crop[0].GetSingle(), crop[1].GetSingle()) : motion;
            }
            var selector = new hkbManualSelectorGenerator
            {
                m_name = "selector", m_generators = [Match(0, 2, controls, groups, overlay),
                    Match(2, (groups?.Length ?? 6)-2, controls, groups, overlay)],
                m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_bitIndex = -1, m_memberPath = "selectedGeneratorIndex" }] }
            };
            var variables = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new() { m_stringData = new() { m_variableNames = ["arm"], m_characterPropertyNames = ["mask"] },
                    m_characterPropertyInfos = [new() { m_type = 5 }],
                    m_variableInfos = [new() { m_type = 3 }] }
            });
            var frames = test.GetProperty("frames");
            variables.Set(0, frames[0][0].GetInt32());
            var bodies = new RagdollInput(mapper, Vector3.UnitZ, Sample(frames[0]));
            MachinePlayer? machine = null;
            BlenderPlayer? tree = null;
            bool handoff = test.TryGetProperty("alarm", out var alarm);
            if (test.GetProperty("owner").GetBoolean())
            {
                var graph = new hkbStateMachine
                {
                    m_maxSimultaneousTransitions = 3, m_syncVariableIndex = -1,
                    m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
                    m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                    m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
                    m_states = [new() { m_enable = true, m_generator = selector }]
                };
                if (handoff) Handoff(graph, selector, alarm.GetSingle());
                machine = new(graph, variables, Resolve, int.Parse, ragdoll: bodies, properties: properties);
            }
            else tree = BlenderPlayer.FromGenerator(selector, variables, Resolve, bodies, properties);
            for (int i = 0; i < frames.GetArrayLength(); i++)
            {
                var f = frames[i];
                var row = test.GetProperty("rows")[i];
                variables.Set(0, f[0].GetInt32());
                bodies.Sample = Sample(f);
                var inputs = f[1].Deserialize<int[]>()!;
                float dt = f[2].GetSingle();
                var step = i == 0 ? null : machine?.Step(dt, inputs);
                if (handoff && step != null)
                {
                    var observed = row[13];
                    var drive = step.Drives.SingleOrDefault();
                    if (machine!.Runtime.Current.m_stateId != observed[0].GetInt32() ||
                        drive?.Powered?[0]?.MaxForce != observed[5].Deserialize<float?>() ||
                        drive?.WorldFromModel?.Mode != observed[6].Deserialize<sbyte?>() ||
                        step.Timers.Any(t => t.Elapsed != observed[1].GetSingle()) ||
                        step.GetUps.Length != observed[0].GetInt32() ||
                        step.GetUps.Any(g => g.Elapsed != observed[2].GetSingle()) ||
                        observed[3].GetSingle() != 0 || observed[4].GetInt32() != 0)
                        throw new InvalidDataException($"Recovery handoff {i}: {observed} vs " +
                            JsonSerializer.Serialize(new { step.Timers, step.Drives, step.GetUps }));
                    check("58510 recovery handoff", machine.Runtime.Current.m_stateId, observed[0].GetInt32(), 0);
                    var world = step.Pose.WorldFromIdentity!.Value;
                    var native = Read(observed[7]);
                    check("65198 recovery placement", Vector3.Distance(world.Translation, native.Translation), 0, 0);
                    check("65198 recovery orientation", (world.Rotation-native.Rotation).Length(), 0, 0);
                }
                var frame = i == 0 ? tree?.Current : tree?.StepEvents(dt, inputs, int.Parse);
                var m = machine?.Matches.Single() ?? frame!.Nodes.Single(n => n.Match != null).Match!;
                if (m.Generator != (2*row[0].GetInt32()).ToString() || m.Playing != (row[1].GetInt32() != 0) ||
                    m.Current != row[2].GetInt32() || m.Best != row[3].GetInt32() ||
                    m.TimeSinceBetter != row[4].GetSingle() || m.Error != row[5].GetSingle() ||
                    m.ResetPending != (row[6].GetInt32() != 0) || !m.Weights.SequenceEqual(row[7].Deserialize<float[]>()!))
                    throw new InvalidDataException($"Recovery {i}: {row} vs {JsonSerializer.Serialize(m)}");
                check(tree == null ? "58510 recovery machine" : "58510 recovery selector", m.Error, row[5].GetSingle(), 0);
                var pose = frame?.Pose ?? step?.Pose ?? machine!.Snapshot();
                if (overlay != null)
                {
                    for (int j = 0; j < pose.Local.Length; j++)
                        check("65198 masked recovery pose", Vector3.Distance(pose.Local[j].Translation, V(row[13][j])), 0, 0);
                    if (machine != null && !machine.ActiveControls.Select(c => (c.Clip, c.Local, c.Elapsed))
                        .SequenceEqual(row[8].EnumerateArray().Select(c => (c[0].ToString(), c[1].GetSingle(), c[2].GetSingle()))))
                        throw new InvalidDataException($"Recovery control {i}: {row[8]} vs {JsonSerializer.Serialize(machine.ActiveControls)}");
                }
                var clocks = overlay == null ? pose.Clocks : pose.Clocks.DistinctBy(c => c.Clip).ToArray();
                if (clocks.Length != row[8].GetArrayLength()) throw new InvalidDataException($"Recovery membership {i}");
                for (int j = 0; j < clocks.Length; j++)
                {
                    var c = row[8][j];
                    if (clocks[j].Clip != c[0].ToString() || clocks[j].Local != c[1].GetSingle() ||
                        frame != null && frame.Elapsed[j] != c[2].GetSingle())
                        throw new InvalidDataException($"Recovery clock {i}/{j}: {c} vs {clocks[j]}");
                    check("58510 recovery clock", clocks[j].Local, c[1].GetSingle(), 0);
                }
                void Calls(string name, JsonElement expected, BlenderDelta[] actual)
                {
                    if (actual.Length != expected.GetArrayLength()) throw new InvalidDataException($"{name} count {i}");
                    for (int j = 0; j < actual.Length; j++)
                    {
                        if (actual[j].Child != expected[j][0].GetInt32()) throw new InvalidDataException($"{name} child {i}");
                        check(name, BitConverter.SingleToUInt32Bits(actual[j].Seconds), expected[j][1].GetUInt32(), 0);
                    }
                }
                Calls("58510 recovery update", row[9], frame?.Updates ?? step?.ClipUpdates
                    .Select(c => new BlenderDelta(int.Parse(c.Clip), c.Delta)).ToArray() ?? []);
                Calls("59582 recovery seek", row[10], frame?.Seeks ?? step?.Seeks
                    .Select(c => new BlenderDelta(int.Parse(c.Clip), c.SyncSeconds)).ToArray() ?? []);
                var delivered = (step == null ? inputs.Concat(frame?.Pose.Crossings.Select(c => int.Parse(c.Event)) ?? []) :
                    step.Before.Concat(step.After).Select(e => e.EventId)).ToArray();
                if (delivered.Length != row[11].GetArrayLength())
                    throw new InvalidDataException($"Recovery FIFO {i}: {row[11]} vs {string.Join(',', delivered)}");
                for (int j = 0; j < delivered.Length; j++)
                    check("58510 recovery event", delivered[j], row[11][j].GetInt32(), 0);
                void Visitor(string metric, PlayingClip[] playing, JsonElement entries)
                {
                    if (playing.Length != entries.GetArrayLength()) throw new InvalidDataException($"{metric} count {i}");
                    for (int j = 0; j < playing.Length; j++)
                    {
                        var p = playing[j];
                        float[] actual = [p.Motion.Rate, p.PoseWeight, p.Motion.Weight, p.Motion.LocalTime];
                        var expected = entries[j].Deserialize<float[]>()!;
                        if (!actual.SequenceEqual(expected))
                            throw new InvalidDataException($"{metric} {i}/{j}: {entries[j]} vs {string.Join(',', actual)}");
                        check(metric, p.Motion.Weight, expected[2], 0);
                    }
                }
                Visitor("65237 recovery entry", machine?.Collect(.025f) ?? tree!.Collect(_ => null, .025f), row[12]);
                var parent = row[row.GetArrayLength()-1];
                float poseWeight = parent[0].GetSingle(), motionWeight = parent[1].GetSingle();
                Visitor("65237 inherited recovery", machine?.Collect(.025f, poseWeight, motionWeight) ??
                    tree!.Collect(_ => null, .025f, poseWeight, motionWeight), parent[2]);
            }
        }
    }

    private static MachinePlayer WrapperPlayer(hkbGenerator child, Variables words, int? boneCount = null,
        Properties? properties = null)
    {
        var rig = new Skeleton { Name = "controls", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var sm = new hkbStateMachine
        {
            m_maxSimultaneousTransitions = 1, m_syncVariableIndex = -1,
            m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
            m_randomTransitionEventId = -1, m_returnToPreviousStateEventId = -1,
            m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
            m_states = [new() { m_enable = true, m_generator = child }]
        };
        return new(sm, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, properties: properties, ragdollBoneCount: boneCount);
    }

    private static RigidMotion ReadMotion(JsonElement a, int i, int j) => new(SweepVector(a, i),
        new(SweepVector(a, i+3), a[i+6].GetSingle()), SweepVector(a, j), SweepVector(a, j+3));

    private static HierarchyBody[] HierarchyBodies(JsonElement row) => row.GetProperty("bodies").EnumerateArray()
        .Select(b => new HierarchyBody(SweepVector(b), SweepVector(b, 10), ReadMotion(b, 3, 13))).ToArray();

    private static RagdollPose DrivePose(JsonElement row, int n)
    {
        RagdollControls Controls(JsonElement group) => RagdollControls.Generate(n, group.EnumerateArray().Select(s =>
        {
            var writer = DriveSample.Writer(s);
            writer.m_enable = true;
            return writer;
        }));
        var controls = Controls(row.GetProperty("group"));
        if (row.TryGetProperty("dest", out var dest))
        {
            controls = RagdollControls.Transition(controls, Controls(dest), row.GetProperty("weight").GetSingle())!;
            var f = controls.Fractions;
            float[] fractions = [f.Rigid, f.BlendDuration, f.Powered, f.WorldFromModel, f.Keyframed, f.Targets];
            if (!fractions.SequenceEqual(row.GetProperty("fractions").Deserialize<float[]>()!))
                throw new InvalidDataException("Mixed drive fractions.");
        }
        return new(Read(row.GetProperty("root")), row.GetProperty("locals").EnumerateArray().Select(Read).ToArray(),
            false) { Controls = controls };
    }

    private static void RigidDriveCases(JsonElement cases, Action<string, double, double, double> check)
    {
        RagdollMapper mapper = null!;
        RagdollMotors motors = null!;
        RagdollRigidDrive driver = null!;
        RigidMotion[] history = [];
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.TryGetProperty("mapper", out var spec)) mapper = ReadMapper(spec);
            if (row.GetProperty("step").GetInt32() == 0)
            {
                motors = new([0, 1, 2, 3], Enumerable.Range(0, 3).Select(_ =>
                    new MotorConstraint(true, false, true, new RagdollMotor?[3], new byte[48])).ToArray());
                driver = new(mapper, motors);
                history = new RigidMotion[4];
            }
            var bodies = HierarchyBodies(row);
            bool mixed = row.TryGetProperty("mask", out var mask);
            var links = mixed ? new RagdollLinks([1,1,1,1], new bool[4], motors.BoneToBody, [false,true,false,true],
                [new(1,0,true), new(2,1,true), new(3,2,true)]) : null;
            var frame = driver.Step(DrivePose(row, 4), row.GetProperty("scale").GetSingle(),
                row.GetProperty("dt").GetSingle(), bodies,
                row.TryGetProperty("cache", out var cache) ? cache.EnumerateArray().Select(Read).ToArray() : [],
                links, mixed ? Enumerable.Range(0, 4).Select(j => (mask.GetInt32() & (1 << j)) != 0).ToArray() : []);
            var flags = row.GetProperty("flags");
            if (driver.ResetPending != (flags[0].GetInt32() != 0) || frame.State != DriveState(flags, 2) ||
                frame.Reset != row.GetProperty("reset").GetBoolean() || frame.Blended != row.GetProperty("blend").GetBoolean() ||
                frame.Motors.Active != row.GetProperty("active").GetInt32() ||
                !frame.PoweredGains.SequenceEqual(row.GetProperty("power").Deserialize<float[]>()!) ||
                (frame.Hierarchy != null) != row.TryGetProperty("physical", out var physical))
                throw new InvalidDataException($"Rigid driver state {index}.");
            check("AC807C rigid elapsed", driver.Elapsed, row.GetProperty("elapsed").GetSingle(), 0);
            if (frame.Hierarchy is { } step)
            {
                history = step.History;
                var slots = row.GetProperty("slots").Deserialize<int[]>()!;
                if (frame.Basis != Read(row.GetProperty("basis")) ||
                    !frame.RigidGains.SequenceEqual(row.GetProperty("gains").Deserialize<float[]>()!) ||
                    !step.Writes.Select(w => w.Body).SequenceEqual(Enumerable.Range(0, 4).Where(i => slots[i] != -1)))
                    throw new InvalidDataException($"Rigid driver controls {index}.");
                for (int j = 0; j < 4; j++)
                {
                    if (frame.Physics[j] != Read(physical[j]))
                        throw new InvalidDataException($"Rigid pose {index}:{j}: {frame.Physics[j]} vs {Read(physical[j])}.");
                    check(frame.Blended ? "AC7F90 rigid fade" : "AC8055 rigid target",
                        frame.Physics[j].Rotation.W, Read(physical[j]).Rotation.W, 0);
                }
            }
            if (mixed)
            {
                var velocities = bodies.Select(b => (b.Motion.Linear, b.Motion.Angular)).ToArray();
                foreach (var w in frame.Hierarchy?.Writes ?? []) velocities[w.Body] = (w.Linear, w.Angular);
                for (int j = 0; j < bodies.Length; j++)
                {
                    var v = row.GetProperty("beforeHard")[j];
                    if (velocities[j] != (SweepVector(v), SweepVector(v, 3)))
                        throw new InvalidDataException($"Before hard override {index}:{j}.");
                    check("AC80AD pre-keyframe velocity", velocities[j].Angular.X, v[3].GetSingle(), 0);
                }
                CheckLocked(row, frame.Hard!, index, bodies.Length, check);
                CheckCommands(row, frame.Hard!, index, velocities, check);
            }
            frame.ApplyVelocities(bodies);
            for (int j = 0; j < 4; j++)
            {
                var v = row.GetProperty("velocities")[j];
                var motion = bodies[j].Motion;
                if (history[j] != ReadMotion(row.GetProperty("history")[j], 0, 7) ||
                    (motion.Linear, motion.Angular) != (SweepVector(v), SweepVector(v, 3)))
                    throw new InvalidDataException($"Rigid motion {index}:{j}.");
                check(mixed ? "AC8245 final mixed velocity" : "AC8055 rigid velocity", motion.Linear.X, v[0].GetSingle(), 0);
            }
            for (int j = 0; j < 3; j++)
            {
                var expected = row.GetProperty("joints")[j];
                var motor = motors.Constraints[j]!;
                if (motor.Enabled != (expected[0].GetInt32() != 0) ||
                    (motor.Target ?? new Matrix4x4 { M44 = 1 }) != BodyBasis(expected[1]))
                    throw new InvalidDataException($"Rigid joint {index}:{j}.");
                check("AC790B mixed motors", motor.Enabled ? 1 : 0, expected[0].GetInt32(), 0);
            }
            index++;
        }
    }

    private static void ReactivationCases(JsonElement cases, Action<string, double, double, double> check)
    {
        RagdollMapper mapper = null!;
        BoneTransform[] reference = [];
        RagdollActivation driver = null!;
        object[] instances = [new(), new()];
        RagdollStart start = null!;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            BoneTransform[] Pose(string key) => row.GetProperty(key).EnumerateArray().Select(Read).ToArray();
            if (row.TryGetProperty("mapper", out var spec))
            {
                mapper = ReadMapper(spec);
                reference = Pose("reference");
            }
            if (row.GetProperty("step").GetInt32() == 0) driver = new();
            List<int> calls = [];
            var sweeps = row.GetProperty("initial").EnumerateArray().Select(b =>
                new SweptBody(default, b[0].GetSingle(), default, 0, default, default, SweepVector(b, 1))).ToArray();
            bool active = row.GetProperty("active").GetBoolean();
            if (active)
            {
                var previous = driver.Controller;
                var release = row.GetProperty("saved").GetBoolean()
                    ? new RagdollRelease(Read(row.GetProperty("prior")), Pose("previous")) : null;
                start = driver.Initialize(instances[row.GetProperty("identity").GetInt32()], mapper,
                    new(Read(row.GetProperty("root")), Pose("locals"), false), reference, Pose("current"),
                    row.GetProperty("scale").GetSingle(), row.GetProperty("dt").GetSingle(), sweeps, release);
                if (!start.Mapped.SequenceEqual(Pose("mapped")) || (start.Previous != null) != row.TryGetProperty("from", out _) ||
                    start.Previous != null && !start.Previous.SequenceEqual(Pose("from")))
                    throw new InvalidDataException($"Activation mapping {index}.");
                if (start.Previous == null) calls.Add(0xbf4310);
                if (start.Created)
                {
                    if (previous != null) calls.Add(0xbf0ed0);
                    calls.Add(0xbf0bb0);
                }
            }
            int owner = Array.IndexOf(instances, driver.Instance);
            if (owner != row.GetProperty("owner").GetInt32() || row.GetProperty("refs")[owner].GetInt32() != 3 ||
                row.GetProperty("refs")[1-owner].GetInt32() != 2 || !calls.SequenceEqual(row.GetProperty("calls").Deserialize<int[]>()!) ||
                !Enumerable.Range(0, active ? sweeps.Length : 0).SequenceEqual(row.GetProperty("refresh").Deserialize<int[]>()!))
                throw new InvalidDataException($"Activation lifetime {index}.");
            check("ACA320 controller lifetime", owner, row.GetProperty("owner").GetInt32(), 0);
            for (int j = 0; j < sweeps.Length; j++)
            {
                var frame = ReadBody(row.GetProperty("frames")[j])!.Value;
                var expected = start.Frames[j];
                if (!active) expected = expected with { Sweep = expected.Sweep!.Value with { BaseTime = sweeps[j].BaseTime } };
                if (frame != expected)
                    throw new InvalidDataException($"Activation frame {index}:{j}: {expected} vs {frame}.");
                var v = row.GetProperty("velocities")[j];
                var motion = start.Bodies[j].Motion;
                if (motion.Linear != SweepVector(v) || motion.Angular != SweepVector(v, 3))
                    throw new InvalidDataException($"Activation velocity {index}:{j}: {motion.Linear} {motion.Angular} vs {v}.");
                if (driver.Controller!.History[j] != ReadMotion(row.GetProperty("history")[j], 0, 7))
                    throw new InvalidDataException($"Activation history {index}:{j}.");
                check("C03070 body placement", expected.Current.M41, frame.Current.M41, 0);
                if (active) check(start.Previous == null ? "BF4310 reset speed" : "BF45A0 restored speed",
                    motion.Angular.X, v[3].GetSingle(), 0);
            }
            index++;
        }
    }

    private static void RigidControllerCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        var d = RagdollHierarchy.DefaultControl;
        float[] palette = [d.HierarchyGain, d.VelocityDamping, d.AccelerationGain, d.VelocityGain, d.PositionGain,
            d.PositionMaxLinearVelocity, d.PositionMaxAngularVelocity, d.SnapGain, d.SnapMaxLinearVelocity,
            d.SnapMaxAngularVelocity, d.SnapMaxLinearDistance, d.SnapMaxAngularDistance];
        foreach (var row in cases.EnumerateArray())
        {
            var bodies = HierarchyBodies(row);
            var controller = RagdollHierarchy.Create(row.GetProperty("tree").Deserialize<int[]>(),
                row.GetProperty("mapping").Deserialize<int[]>(), bodies);
            if (!palette.SequenceEqual(row.GetProperty("default").Deserialize<float[]>()!) ||
                !controller.Parents.SequenceEqual(row.GetProperty("parents").Deserialize<int[]>()))
                throw new InvalidDataException($"Controller initialization {index}.");
            for (int j = 0; j < bodies.Length; j++)
            {
                var initial = ReadMotion(row.GetProperty("initial")[j], 0, 7);
                if (controller.History[j] != initial) throw new InvalidDataException($"Initial history {index}:{j}.");
                check("BF0E9F initial history", controller.History[j].Linear.X, initial.Linear.X, 0);
                bodies[j] = bodies[j] with { Motion = bodies[j].Motion with { Linear = new(.12f, -.3f, 1) } };
            }
            var step = controller.Step(.03125f, Read(row.GetProperty("root")),
                row.GetProperty("locals").EnumerateArray().Select(Read).ToArray(), bodies);
            if (step.Writes.Length != bodies.Length) throw new InvalidDataException($"Default drive {index}.");
            foreach (var write in step.Writes)
            {
                int j = write.Body;
                var v = row.GetProperty("velocities")[j];
                if (step.History[j] != ReadMotion(row.GetProperty("history")[j], 0, 7) ||
                    write.Linear != SweepVector(v) || write.Angular != SweepVector(v, 3))
                    throw new InvalidDataException($"Default motion {index}:{j}.");
                check("BF103C default drive", write.Linear.X, v[0].GetSingle(), 0);
            }
            index++;
        }
    }

    private static FreeMotion ReadFree(JsonElement r)
    {
        static MotionReference Reference(JsonElement r) =>
            new(SweepVector(r), r[3].GetSingle(), r[4].GetUInt32(), r[5].GetUInt16());
        var v = r.GetProperty("velocity");
        var d = r.GetProperty("delta");
        var history = r.GetProperty("history");
        return new(ReadBody(r.GetProperty("body"))!.Value, SweepVector(v), SweepVector(v, 3),
            new(SweepVector(d), d[3].GetSingle()), r.GetProperty("phase").GetByte(),
            Reference(history[0]), Reference(history[1]));
    }

    private static AngularJacobian?[] CompileAngular(AngularConstraint joint, Matrix4x4 bodyB, JsonElement atom,
        Action<string, double, double, double> check)
    {
        var history = atom.GetProperty("history");
        var previous = Enumerable.Range(0, history.GetArrayLength()/2)
            .Select(i => new AngularResult(history[2*i].GetSingle(), history[2*i+1].GetSingle())).ToArray();
        bool enabled = atom.GetProperty("enabled").GetBoolean();
        float torque = atom.GetProperty("torque").GetSingle();
        static AngularMotor? ReadMotor(JsonElement data)
        {
            var s = data.GetProperty("settings").Deserialize<float[]>()!;
            return data.GetProperty("motor").GetInt32() switch
            {
                0 => null,
                1 => AngularMotor.FromPosition(new(1, s[0], new(s[1], s[2], s[3], s[4], s[5]))),
                2 => new AngularMotor.Velocity(s[0], s[1], s[2], s[3], data.GetProperty("use_target").GetBoolean()),
                3 => new AngularMotor.Spring(s[0], s[1], s[2], s[3]),
                _ => throw new InvalidDataException("Unknown motor type.")
            };
        }
        static HingeLimit ReadLimit(JsonElement l) => new(l[0].GetSingle(), l[1].GetSingle(), l[2].GetSingle());
        if (atom.TryGetProperty("controls", out var controls))
        {
            static RagdollJointState ReadState(JsonElement x) => new(
                (byte)(x[0].GetInt32() | x[1].GetInt32()<<1 | x[2].GetInt32()<<2), SweepVector(x, 3), x[6].GetSingle());
            var state = ReadState(atom.GetProperty("prior"));
            var limits = atom.GetProperty("limits");
            var result = joint.RagdollJoint(bodyB, BodyBasis(atom.GetProperty("target")), enabled,
                controls.EnumerateArray().Select(ReadMotor).ToArray(), torque, ReadLimit(limits[0]), ReadLimit(limits[1]),
                ReadLimit(limits[2]), atom.GetProperty("stabilize").GetBoolean(), previous, ref state);
            var saved = ReadState(atom.GetProperty("saved"));
            if (state != saved) throw new InvalidDataException($"Ragdoll joint {state} vs {saved}.");
            check("C20C6D ragdoll joint", state.ConeOffset, saved.ConeOffset, 0);
            return result;
        }
        if (atom.TryGetProperty("motor", out _))
        {
            var drive = ReadMotor(atom);
            static HingeState State(JsonElement x) => new(x[0].GetInt32() != 0, x[1].GetSingle());
            var state = State(atom.GetProperty("prior"));
            var limits = atom.GetProperty("limits");
            HingeLimit? limit = atom.GetProperty("limited").GetBoolean()
                ? ReadLimit(limits) : null;
            var result = joint.LimitedHinge(enabled, drive, atom.GetProperty("target").GetSingle(), torque,
                limit, previous, ref state);
            var saved = State(atom.GetProperty("saved"));
            if (state != saved) throw new InvalidDataException($"Hinge state {state} vs {saved}.");
            check("C20786 hinge state", state.LastTarget, saved.LastTarget, 0);
            return result;
        }
        int axis = atom.GetProperty("axis").GetInt32();
        var locks = atom.GetProperty("kind").GetInt32() == 12 ? joint.Hinge(axis) :
            joint.Lock(axis, atom.GetProperty("locks").GetInt32());
        var compiled = new AngularJacobian?[locks.Length + atom.GetProperty("friction").GetInt32()];
        for (int i = 0; i < locks.Length; i++) compiled[i] = locks[i];
        for (int i = locks.Length; i < compiled.Length; i++)
            compiled[i] = joint.Friction(atom.GetProperty("start").GetInt32()+i-locks.Length, enabled, torque, previous[i]);
        return compiled;
    }

    private static SolverVelocities[] SolveRows(JsonElement group, VelocityAccumulator[] bodies,
        Action<string, double, double, double> check)
    {
        var solver = group.GetProperty("solver");
        var loop = new SolverIteration(solver.GetProperty("steps").GetInt32(), SweepVector(solver.GetProperty("gravity")),
            solver.GetProperty("threshold").GetSingle(), solver.GetProperty("scale").GetSingle(),
            solver.GetProperty("inverse").GetSingle());
        var rows = group.GetProperty("rows");
        var damping = new SolverDamping[bodies.Length];
        for (int i = 0; i < bodies.Length; i++)
        {
            var d = solver.GetProperty("classes")[bodies[i].DeactivationClass ?? 0];
            damping[i] = new(d[0].GetSingle(), d[1].GetSingle(), d[2].GetSingle(), d[3].GetSingle());
        }
        var island = new SolverIsland(loop, bodies, damping);
        var states = island.States;
        for (int i = 1; i < bodies.Length; i++)
        {
            var orientation = island.Orientations[i];
            var q = rows[i-1].GetProperty("orientation");
            if (orientation != new Quaternion(SweepVector(q), q[3].GetSingle()))
                throw new InvalidDataException($"Core orientation {i}: {orientation} vs {q}.");
            check("C1365B core orientation", orientation.W, q[3].GetSingle(), 0);
        }

        List<JointRow> constraints = [];
        List<AngularImpulse> initial = [];
        List<(int Index, int Start)> sockets = [];
        List<(int Atom, int Point, int Row)> contacts = [];
        List<(int Row, FrictionHistory State, FrictionHistory Expected)> frictionExports = [];
        ulong? leadingProperties = null;
        List<(int Row, AngularResult Expected)> exports = [];
        float duration = group.GetProperty("dt").GetSingle();
        int repeats = 0;
        if (group.TryGetProperty("groups", out var groups))
        {
            repeats = group.GetProperty("repeats").GetInt32();
            Queue<(int Index, JsonElement Atom)> pending = new();
            if (group.TryGetProperty("atoms", out var atoms))
                pending = new(SolverIsland.Order(atoms.EnumerateArray().Select((a,i) => (Index: i, Atom: a)),
                    x => x.Atom.GetProperty("owner").GetInt32(), x => x.Atom.GetProperty("priority").GetInt32()));
            foreach (var header in groups.EnumerateArray())
            {
                int first = header.GetProperty("first").GetInt32(), second = header.GetProperty("second").GetInt32();
                Queue<AngularJacobian>? generated = null;
                Queue<JointRow>? linear = null;
                ContactFriction? friction = null;
                RollingFriction? rolling = null;
                if (header.TryGetProperty("index", out var index))
                {
                    var (id, atom) = pending.Dequeue();
                    if (index.GetInt32() != id || first != atom.GetProperty("first").GetInt32() ||
                        second != atom.GetProperty("second").GetInt32()) throw new InvalidDataException("Island constraint order.");
                    check("B88D70 constraint order", id, index.GetInt32(), 0);
                    Matrix4x4 Frame(int slot) => slot == 0 ? Matrix4x4.Identity :
                        BodyMatrix(rows[slot-1].GetProperty("initial").GetProperty("body"));
                    var joint = AngularConstraint.Create(bodies[first], bodies[second], Frame(first), Frame(second),
                        duration, loop.Steps, repeats, group.GetProperty("tau").GetSingle(), group.GetProperty("damping").GetSingle(),
                        group.TryGetProperty("limitGain", out var gain) ? gain.GetSingle() : 0);
                    var local = atom.GetProperty("local");
                    if (local.GetArrayLength() != 0)
                    {
                        Matrix4x4 ReadFrame(JsonElement m) => m.GetArrayLength() == 16 ? BodyMatrix(m) : BodyBasis(m);
                        joint = joint.LocalFrames(ReadFrame(local[0]), ReadFrame(local[1]));
                    }
                    bool contact = atom.TryGetProperty("points", out var points);
                    var compiled = contact ? [] : CompileAngular(joint, Frame(second), atom, check);
                    generated = new();
                    var history = atom.GetProperty("history");
                    var runtime = atom.GetProperty("runtime");
                    if (contact)
                    {
                        if (constraints.Count == 0) leadingProperties = header.GetProperty("properties").GetUInt64();
                        linear = new();
                        (ContactNormal Normal, ContactHistory State) ReadPoint(JsonElement p)
                        {
                            var point = p.GetProperty("point");
                            var prior = p.GetProperty("prior");
                            var normal = new ContactNormal(SweepVector(point), SweepVector(point, 3), point[6].GetSingle(),
                                p.GetProperty("disabled").GetBoolean(), p.GetProperty("limit").Deserialize<float?>(),
                                p.TryGetProperty("coefficient", out var coef) ? coef.GetSingle() : 0);
                            ContactHistory state = new(new(prior[0].GetSingle(), prior[1].GetSingle()), prior[2].GetSingle());
                            return (normal, state);
                        }
                        void Record(int k, ContactHistory state)
                        {
                            check("C24688 contact offset", state.Offset, runtime[k][2].GetSingle(), 0);
                            contacts.Add((id, k, constraints.Count+k));
                            exports.Add((constraints.Count+k, new(runtime[k][0].GetSingle(), runtime[k][1].GetSingle())));
                        }
                        var inputs = points.EnumerateArray().Select(ReadPoint).ToArray();
                        for (int k = 0; k < inputs.Length; k++)
                        {
                            var (normal, state) = inputs[k];
                            if (k+1 < points.GetArrayLength() && points[k+1].TryGetProperty("paired", out var paired)
                                && paired.GetBoolean())
                            {
                                var (next, other) = inputs[k+1];
                                var pair = joint.Pair(normal, next, ref state, ref other).Rows(first, second);
                                if (normal.ImpulseLimit != null || next.ImpulseLimit != null)
                                    check("C2475A capped pair diagonal",pair.First.Linear.Limit,
                                        header.GetProperty("rows")[k].GetProperty("linear")[11].GetSingle(),0);
                                linear.Enqueue(pair.First);
                                linear.Enqueue(pair.Second);
                                Record(k, state);
                                Record(++k, other);
                            }
                            else
                            {
                                linear.Enqueue(new(first, second, joint.Contact(normal, ref state)));
                                Record(k, state);
                            }
                        }
                        if (atom.TryGetProperty("manifold", out var manifold))
                        {
                            static FrictionHistory History(JsonElement h) => new(h[0].GetUInt16(), h[1].GetUInt16(),
                                h[2].GetSingle(), h[3].GetSingle(), h[4].GetSingle(), h[5].GetSingle(), h[6].GetSingle());
                            var state = History(manifold);
                            var solved = History(atom.GetProperty("solved"));
                            if (atom.TryGetProperty("rolling", out var words))
                            {
                                static RollingHistory Packed(JsonElement h) => new(h[0].GetUInt16(), h[1].GetUInt16(),
                                    h[2].GetUInt16(), h[3].GetUInt16());
                                state = state with { Rolling = Packed(words) };
                                solved = solved with { Rolling = Packed(atom.GetProperty("rolled")) };
                            }
                            friction = joint.Friction(inputs.Select(x => x.Normal).ToArray(), inputs.Select(x => x.State).ToArray(),
                                ref state, group.GetProperty("friction")[1].GetSingle(), loop.Steps, repeats, out rolling);
                            if (friction == null && state != solved) throw new InvalidDataException("Inactive friction history.");
                            if (friction != null) frictionExports.Add((constraints.Count+linear.Count+(rolling == null ? 0 : 1), state, solved));
                        }
                    }
                    else if (atom.TryGetProperty("factor", out var factor))
                    {
                        linear = new(joint.BallSocket(factor.GetSingle(), atom.GetProperty("bound").Deserialize<float?>())
                            .Select(line => new JointRow(first, second, line)));
                        sockets.Add((id, constraints.Count + compiled.Count(c => c != null)));
                    }
                    if (runtime.GetArrayLength() != (compiled.Length + (linear?.Count ?? 0))*(contact ? 1 : 2))
                        throw new InvalidDataException("Joint runtime length.");
                    for (int j = 0; j < compiled.Length; j++)
                    {
                        int p = 2*j;
                        var result = new AngularResult(runtime[p].GetSingle(), runtime[p+1].GetSingle());
                        if (compiled[j] is { } jacobian)
                        {
                            exports.Add((constraints.Count+generated.Count, result));
                            generated.Enqueue(jacobian);
                        }
                        else if (result != new AngularResult(history[p].GetSingle(), history[p+1].GetSingle()))
                            throw new InvalidDataException("Skipped atom changed runtime.");
                    }
                    for (int j = 0; !contact && j < (linear?.Count ?? 0); j++)
                    {
                        int p = 2*(compiled.Length+j);
                        exports.Add((constraints.Count+generated.Count+j, new(runtime[p].GetSingle(), runtime[p+1].GetSingle())));
                    }
                }
                foreach (var row in header.GetProperty("rows").EnumerateArray())
                {
                    if (row.TryGetProperty("rolling", out var axes25))
                    {
                        AngularJacobian Roll(int k) => new(25, SweepVector(axes25,k), SweepVector(axes25,k+4),
                            axes25[k+3].GetSingle(), axes25[k+7].GetSingle());
                        var block = new RollingFriction(Roll(0), Roll(8), axes25[16].GetSingle());
                        if (rolling != block || linear?.Count != 0 || friction == null)
                            throw new InvalidDataException($"Rolling: {rolling} vs {block}.");
                        check("C24ACF rolling block", rolling.Limit, block.Limit, 0);
                        constraints.Add(new(first, second, rolling));
                        initial.Add(default);
                        rolling = null;
                        continue;
                    }
                    if (row.TryGetProperty("friction", out var tangents))
                    {
                        byte op = row.GetProperty("op").GetByte();
                        LinearJacobian Tangent(int k) => new(op, SweepVector(tangents, k), tangents[k+3].GetSingle(),
                            SweepVector(tangents, k+4), tangents[k+7].GetSingle(), SweepVector(tangents, k+8), tangents[k+11].GetSingle());
                        var spin = row.GetProperty("spin");
                        var gains = row.GetProperty("gains");
                        AngularJacobian? twist = op == 24 ? new(24, SweepVector(spin), SweepVector(spin,4),
                            spin[3].GetSingle(), spin[7].GetSingle()) : null;
                        var block = new ContactFriction(Tangent(0), Tangent(12), gains[0].GetSingle(),
                            gains[1].GetSingle(), twist, op == 24 ? gains[2].GetSingle() : 0);
                        if (friction != block || linear?.Count != 0) throw new InvalidDataException($"Friction: {friction} vs {block}.");
                        check("C24C97 friction block", friction.Limit, block.Limit, 0);
                        constraints.Add(new(first, second, friction));
                        initial.Add(default);
                        friction = null;
                        continue;
                    }
                    if (row.TryGetProperty("linear", out var l))
                    {
                        if (generated?.Count != 0 || linear == null) throw new InvalidDataException("Unexpected linear row.");
                        var entry = linear.Dequeue();
                        var line = entry.Linear;
                        var native = new LinearJacobian(row.GetProperty("op").GetByte(), SweepVector(l), l[3].GetSingle(),
                            SweepVector(l, 4), l[7].GetSingle(), SweepVector(l, 8), l[11].GetSingle());
                        if (line != native) throw new InvalidDataException($"Linear row: {line} vs {native}.");
                        check(line.Opcode >= 17 ? "C243C0 contact normal" : "C23041 ball socket", line.Rhs, native.Rhs, 0);
                        if (row.TryGetProperty("cross", out var cross))
                            check("C246F1 coupled mass", entry.Coupling!.Value, cross.GetSingle(), 0);
                        else if (entry.Coupling.HasValue) throw new InvalidDataException("Unexpected point coupling.");
                        constraints.Add(entry);
                        initial.Add(new(0));
                        continue;
                    }
                    var axes = row.GetProperty("axes");
                    var e = row.GetProperty("extra").Deserialize<float[]>()!;
                    var r = row.GetProperty("initial").Deserialize<float[]>()!;
                    var expected = new AngularJacobian(row.GetProperty("op").GetByte(), SweepVector(axes), SweepVector(axes, 4),
                        axes[3].GetSingle(), axes[7].GetSingle(), e.ElementAtOrDefault(0), e.ElementAtOrDefault(1),
                        e.ElementAtOrDefault(2), e.ElementAtOrDefault(3), e.ElementAtOrDefault(4));
                    var actual = generated?.Dequeue() ?? expected;
                    if (actual != expected) throw new InvalidDataException($"Angular atom: {actual} vs {expected}.");
                    if (generated != null) check("C1F070 angular Jacobians", actual.Mass, expected.Mass, 0);
                    constraints.Add(new(first, second, actual));
                    if (generated != null && r.Any(value => value != 0)) throw new InvalidDataException("Nonzero island scratch.");
                    initial.Add(generated == null ? new(r[0], r.Length > 1 ? r[1] : 1, r.ElementAtOrDefault(2)) : new(0));
                }
                if (generated?.Count > 0 || linear?.Count > 0 || friction != null || rolling != null)
                    throw new InvalidDataException("Missing joint rows.");
            }
            if (pending.Count != 0) throw new InvalidDataException("Missing constraints.");
        }
        var scratch = initial.ToArray();
        var active = constraints.ToArray();
        for (int k = 0; k < loop.Steps; k++)
        {
            for (int pass = 0; pass < repeats; pass++)
            {
                var expected = group.GetProperty("passes")[k*repeats+pass];
                var results = expected.GetProperty("results");
                island.Microstep(active, scratch, group.GetProperty("damping").GetSingle());
                int slot = 0;
                for (int j = 0; j < constraints.Count; j++)
                {
                    var row = constraints[j];
                    var actual = scratch[j];
                    if (row.Friction != null || row.Rolling != null)
                    {
                        float x = results[slot++].GetSingle(), y = results[slot++].GetSingle();
                        float z = row.Opcode == 24 ? results[slot++].GetSingle() : 0;
                        var block = new AngularImpulse(x, results[slot++].GetSingle()) { TangentAndSpin = new(y,z) };
                        if (actual != block) throw new InvalidDataException($"Friction {row.Opcode} {k}:{pass}:{j}: {actual} vs {block}.");
                        check(row.Opcode == 25 ? "C141A3 rolling impulses" : row.Opcode == 24 ?
                            "C144BA spin impulses" : "C14377 tangent impulses", actual.Fraction, block.Fraction, 0);
                        continue;
                    }
                    AngularImpulse observed = new(results[slot++].GetSingle(), row.Opcode is 14 or 15 ? results[slot++].GetSingle() : 1,
                        row.Opcode == 15 ? results[slot++].GetSingle() : 0);
                    if (actual != observed)
                        throw new InvalidDataException($"Angular {k}:{pass}:{j} {row}: {actual} vs {observed}.");
                    check(row.Opcode == 21 ? "C139A4 paired impulses" : row.Opcode >= 17 ? "C136E0 contact impulses" : row.IsLinear ? "C15B30 socket impulses" :
                        "C136C0 angular impulses", actual.Total, observed.Total, 0);
                }
                if (slot != results.GetArrayLength()) throw new InvalidDataException("Mismatched angular scratch length.");
                for (int i = 0; i < states.Length; i++)
                {
                    var v = SweepVector(expected.GetProperty("velocities")[i]);
                    if (states[i].Angular != v) throw new InvalidDataException($"Angular velocity {k}:{pass}:{i}.");
                    check("C16813 angular velocities", states[i].Angular.Z, v.Z, 0);
                    if (expected.TryGetProperty("linear", out var speeds) && states[i].Linear != SweepVector(speeds[i]))
                        throw new InvalidDataException($"Linear velocity {k}:{pass}:{i}.");
                }
            }
            island.EndIteration();
            for (int i = 1; i < states.Length; i++)
            {
                var state = states[i];
                var r = rows[i-1].GetProperty("iterations")[k];
                SolverVelocities observed = new(SweepVector(r), SweepVector(r, 3), SweepVector(r, 6), SweepVector(r, 9));
                if (state != observed) throw new InvalidDataException($"Solver step {i}:{k}: {state} vs {observed}.");
                check("C16884 solver iteration", state.SumLinear.Z, observed.SumLinear.Z, 0);
            }
        }
        if (group.TryGetProperty("breaches", out var breaches))
        {
            var indices = sockets.Where(s => Enumerable.Range(s.Start, 3).Any(j =>
                active[j].Linear.Breached(scratch[j].Total))).Select(s => s.Index).ToArray();
            if (!indices.SequenceEqual(breaches.Deserialize<int[]>()!)) throw new InvalidDataException("Socket breach order.");
            check("C26681 socket breaches", indices.Length, breaches.GetArrayLength(), 0);
        }
        if (group.TryGetProperty("contacts", out var reports))
        {
            var indices = contacts.Where(c => active[c.Row].Linear.Breached(scratch[c.Row].Total))
                .Select(c => (c.Atom,c.Point)).ToArray();
            if (!indices.SequenceEqual(reports.EnumerateArray().Select(p => (p[0].GetInt32(),p[1].GetInt32()))))
                throw new InvalidDataException("Contact breach order.");
            check("C26630 contact breaches", indices.Length, reports.GetArrayLength(), 0);
        }
        float exportScale = group.TryGetProperty("exportScale", out var scale) ? scale.GetSingle() : 0;
        foreach (var (j, state, expected) in frictionExports)
        {
            var row = constraints[j];
            var result = row.Friction!.Export(state, scratch[j], states[row.First], states[row.Second],
                duration, loop.Steps, group.GetProperty("friction")[0].GetSingle());
            if (constraints[j-1].Rolling is { } rolling)
            {
                var packed = rolling.Export(state.Rolling, scratch[j-1], states[row.First], states[row.Second], duration, loop.Steps);
                result = result with { Rolling = packed };
                check("C26D10 rolling history", packed.ImpulseSquared, expected.Rolling.ImpulseSquared, 0);
            }
            if (result != expected) throw new InvalidDataException($"Friction export {row.Opcode}: {result} vs {expected}.");
            check("C269E7 friction history", result.ImpulseSquared, expected.ImpulseSquared, 0);
        }
        foreach (var (j, expected) in exports)
        {
            var row = constraints[j];
            var result = row.Export(scratch[j], states, duration, loop.Steps, exportScale, j == 0, leadingProperties);
            if (result != expected) throw new InvalidDataException($"Runtime {row.Opcode}: {result} vs {expected}.");
            check(row.Opcode >= 17 ? "C26745 contact results" : row.IsLinear ? "C266EF socket results" :
                "C263A0 angular results", result.Error, expected.Error, 0);
        }
        return states;
    }

    private static void AccumulatorCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        void Compare(VelocityAccumulator? actual, JsonElement record)
        {
            var h = record.GetProperty("header");
            if (actual == null)
            {
                if (h[0].GetByte() != 0x3d) throw new InvalidDataException($"Initialized type-1 slot {index}.");
                return;
            }
            int quality = h[2].GetInt32();
            var v = record.GetProperty("velocity");
            var expected = new VelocityAccumulator(h[0].GetByte(), quality == 0x3d3d3d3d ? null : quality,
                h[3].GetSingle(), SweepVector(v), SweepVector(v, 3), new(record.GetProperty("inverse").Deserialize<float[]>()!),
                BodyBasis(record.GetProperty("basis")), SweepVector(record.GetProperty("center")));
            if (actual != expected || h[1].GetInt32() != 0)
                throw new InvalidDataException($"Accumulator {index}: {actual} vs {expected}.");
            check("B85200 accumulators", actual.Value.Center.Z, expected.Center.Z, 0);
        }
        foreach (var group in cases.EnumerateArray())
        {
            float start = group.GetProperty("start").GetSingle(), dt = group.GetProperty("dt").GetSingle();
            PhysicsSubstep step = new(1, dt, start, start, start+dt);
            var flags = group.GetProperty("flags");
            PhysicsSelection selection = new(flags[0].GetByte(), flags[1].GetByte(), 0);
            Compare(VelocityAccumulator.Fixed, group.GetProperty("fixed"));
            int minimum = int.MaxValue;
            List<(SolverMotion Motion, FreeMotionSettings Settings, JsonElement Row)> batch = [];
            foreach (var row in group.GetProperty("rows").EnumerateArray())
            {
                var f = row.GetProperty("factors");
                var inv = row.GetProperty("inverse");
                var limits = row.GetProperty("limits");
                var settings = new FreeMotionSettings(row.GetProperty("kind").GetByte(), f[3].GetSingle(),
                    f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), limits[0].GetSingle(), limits[1].GetSingle(),
                    .75f, new(1, 1e5f), new(.25f, 8)) { InverseInertia = SweepVector(inv) };
                var input = SolverMotion.Prepare(ReadFree(row.GetProperty("initial")), settings, step,
                    inv[3].GetSingle(), row.GetProperty("quality").GetByte());
                Compare(input.Accumulator, row.GetProperty("acc"));
                var damped = row.GetProperty("damped");
                if (input.Damped.Linear != SweepVector(damped) || input.Damped.Angular != SweepVector(damped, 3))
                    throw new InvalidDataException($"Solver damping {index}.");
                batch.Add((input, settings, row));
            }
            var solved = group.TryGetProperty("solver", out _)
                ? SolveRows(group, [VelocityAccumulator.Fixed, .. batch.Select(b => b.Motion.Accumulator!.Value)], check) : null;
            int slot = 0;
            foreach (var (input, settings, row) in batch)
            {
                var final = row.GetProperty("final");
                var sums = row.GetProperty("sums");
                SolverVelocities velocities = new(SweepVector(final), SweepVector(final, 3), SweepVector(sums), SweepVector(sums, 3));
                if (solved != null)
                {
                    if (solved[++slot] != velocities) throw new InvalidDataException($"Solver output {index}.");
                    velocities = solved[slot];
                }
                var (next, inactive) = input.WriteBack(settings, step, selection, velocities);
                var expected = ReadFree(row.GetProperty("result"));
                if (next != expected) throw new InvalidDataException($"Writeback {index} type {settings.Type}: {next} vs {expected}.");
                check("B860F0 solver writeback", next.Angular.Y, expected.Angular.Y, 0);
                minimum = Math.Min(minimum, inactive);
                index++;
            }
            check("B86917 solver minimum", minimum, group.GetProperty("minimum").GetInt32(), 0);
        }
    }

    private static void FreeMotionCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var group in cases.EnumerateArray())
        {
            var gravity = SweepVector(group.GetProperty("gravity"));
            var config = group.GetProperty("settings");
            var motions = config.EnumerateArray().Select(c => ReadFree(c.GetProperty("initial"))).ToArray();
            var settings = config.EnumerateArray().Select(c =>
            {
                var f = c.GetProperty("factors");
                var limits = c.GetProperty("limits");
                return new FreeMotionSettings(c.GetProperty("kind").GetByte(), f[3].GetSingle(), f[0].GetSingle(),
                    f[1].GetSingle(), f[2].GetSingle(), limits[0].GetSingle(), limits[1].GetSingle(),
                    c.GetProperty("radius").GetSingle(), new(c.GetProperty("distance").Deserialize<float[]>()!),
                    new(c.GetProperty("threshold").GetSingle()))
                {
                    InverseInertia = c.TryGetProperty("inverseInertia", out var inv) ? SweepVector(inv) : default
                };
            }).ToArray();
            PhysicsSelection selection = default;
            var clock = group.TryGetProperty("tolerance", out var tolerance) ? new PhysicsClock(0, 0, tolerance.GetSingle()) : null;
            foreach (var row in group.GetProperty("rows").EnumerateArray())
            {
                if (clock is not null)
                {
                    var timing = row.GetProperty("timing");
                    int body = 0, pass = 0;
                    foreach (var v in row.GetProperty("velocity").EnumerateArray())
                    {
                        motions[body] = motions[body] with { Linear = SweepVector(v), Angular = SweepVector(v, 3) };
                        body++;
                    }
                    var passes = row.GetProperty("passes");
                    foreach (var step in clock.Advance(timing.GetProperty("interval").GetSingle(), timing.GetProperty("fixed").GetSingle()))
                    {
                        if (step.Delta == 0) continue;
                        selection = selection.Next();
                        var native = passes[pass++];
                        var bits = native.GetProperty("flags");
                        if (selection != new PhysicsSelection(bits[0].GetByte(), bits[1].GetByte(), bits[2].GetByte()))
                            throw new InvalidDataException($"World phase {index}: {selection} vs {bits}.");
                        check("B6E384 world phase", selection.Phase, bits[2].GetByte(), 0);
                        Integrate(native, step);
                    }
                    check("B6E5A5 free passes", pass, passes.GetArrayLength(), 0);
                    List<(int, int)> clears = [];
                    for (int j = 0; j < motions.Length; j++)
                    {
                        var filter = config[j].GetProperty("layer").Deserialize<uint?>();
                        motions[j] = motions[j].FinishFrame(settings[j].Type, filter, out bool linear, out bool angular);
                        if (linear) clears.Add((j, 0));
                        if (angular) clears.Add((j, 1));
                        var expected = ReadFree(row.GetProperty("states")[j]);
                        if (motions[j] != expected) throw new InvalidDataException($"Post-step motion {index}:{j}.");
                        check("104B173 final velocities", motions[j].Angular.Y, expected.Angular.Y, 0);
                    }
                    var setters = row.GetProperty("clears");
                    if (!clears.SequenceEqual(setters.EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetInt32()))))
                        throw new InvalidDataException($"Keyframe setters {index}: {setters}.");
                    check("104B238 keyframe clears", clears.Count, setters.GetArrayLength(), 0);
                    continue;
                }
                var flags = row.GetProperty("flags");
                var t = row.GetProperty("times");
                float start = t[0].GetSingle(), end = t[1].GetSingle();
                selection = new(flags[0].GetByte(), flags[1].GetByte(), 0);
                Integrate(row, new(1, end-start, start, start, end));
            }

            void Integrate(JsonElement row, PhysicsSubstep step)
            {
                int minimum = int.MaxValue;
                for (int j = 0; j < motions.Length; j++)
                {
                    var (next, count) = motions[j].Step(settings[j], step, gravity, selection, out var transfer);
                    if (row.TryGetProperty("momentum", out var saved))
                    {
                        var observed = new AngularTransfer(SweepVector(saved[j]), SweepVector(row.GetProperty("restored")[j]));
                        if (transfer != observed)
                            throw new InvalidDataException($"Angular transfer {index}:{j}: {transfer} vs {observed}.");
                        check("B83D09 angular momentum", transfer.Value.Momentum.Z, observed.Momentum.Z, 0);
                        check("B840C3 restored angular", transfer.Value.Restored.Z, observed.Restored.Z, 0);
                    }
                    var expected = ReadFree(row.GetProperty("states")[j]);
                    if (next != expected) throw new InvalidDataException($"Free motion {index}:{j}: {next} vs {expected}.");
                    check("B838A0 free sweep", next.Frame.Current.M43, expected.Frame.Current.M43, 0);
                    check("B8433A deactivation phase", next.Phase, expected.Phase, 0);
                    motions[j] = next;
                    minimum = Math.Min(minimum, count);
                }
                check("B84581 island minimum", minimum, row.GetProperty("minimum").GetInt32(), 0);
                index++;
            }
        }
    }

    private static void HierarchyCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Quaternion Q(JsonElement a, int i) => new(SweepVector(a, i), a[i+3].GetSingle());
        RagdollHierarchy controller = null!;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.TryGetProperty("parents", out var parents))
                controller = new(parents.Deserialize<int[]>(), row.GetProperty("mapping").Deserialize<int[]>());
            var bodies = HierarchyBodies(row);
            var palette = row.GetProperty("controls").EnumerateArray().Select(c =>
            {
                var f = c.Deserialize<float[]>()!;
                return new RigidDrive(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], 0);
            }).ToArray();
            var controls = row.GetProperty("indices").Deserialize<int[]>()!.Select(j => j < 0 ? null : palette[j]).ToArray();
            var gains = row.GetProperty("gains").Deserialize<float[]>()!;
            var step = controller.Step(row.GetProperty("dt").GetSingle(), Read(row.GetProperty("root")),
                row.GetProperty("locals").EnumerateArray().Select(Read).ToArray(), bodies, controls, gains,
                row.GetProperty("reset").GetBoolean());
            var writes = row.GetProperty("writes");
            if (writes.GetArrayLength() != step.Writes.Length*2)
                throw new InvalidDataException($"Hierarchy writes {index}.");
            int k = 0, slerps = 0;
            for (int j = 0; j < bodies.Length; j++)
            {
                var raw = Read(row.GetProperty("world")[j]);
                var history = ReadMotion(row.GetProperty("history")[j], 0, 7);
                var target = row.GetProperty("targets")[j];
                if (step.World[j] != raw || step.History[j] != history ||
                    (target.ValueKind == JsonValueKind.Null) != (controls[j] == null) ||
                    controls[j] != null && (history.Center != SweepVector(target) || history.Rotation != Q(target, 3)))
                    throw new InvalidDataException($"Hierarchy {index}:{j}: {step.World[j]} {step.History[j]} vs {raw} {history}.");
                check("C45AF0 hierarchy world", step.World[j].Rotation.W, raw.Rotation.W, 0);
                check("C452C0 hierarchy history", step.History[j].Linear.Z, history.Linear.Z, 0);
                var motion = bodies[j].Motion;
                float stress = -7;
                if (controls[j] is { } drive)
                {
                    if (j > 0 && drive.HierarchyGain*gains[j] > 0) slerps++;
                    var write = step.Writes[k++];
                    if (write.Body != j || writes[2*k-2][0].GetInt32() != j || writes[2*k-2][1].GetBoolean() ||
                        writes[2*k-1][0].GetInt32() != j || !writes[2*k-1][1].GetBoolean())
                        throw new InvalidDataException($"Hierarchy setter order {index}:{j}.");
                    motion = motion with { Linear = write.Linear, Angular = write.Angular };
                    stress = write.Stress ?? stress;
                }
                var v = row.GetProperty("velocities")[j];
                if (motion.Linear != SweepVector(v) || motion.Angular != SweepVector(v, 3))
                    throw new InvalidDataException($"Hierarchy velocity {index}:{j}: {motion.Linear} {motion.Angular} vs {v}.");
                check("C459A4 hierarchy output", motion.Angular.X, v[3].GetSingle(), 0);
                if (row.TryGetProperty("errors", out var errors))
                    check("C4596E hierarchy stress", stress, errors[j].GetSingle(), 0);
            }
            check("C45DE8 hierarchy slerps", slerps, row.GetProperty("slerps").GetInt32(), 0);
            index++;
        }
    }

    private static void HardDriveCases(JsonElement cases, Action<string, double, double, double> check)
    {
        RagdollMapper mapper = null!;
        bool[] locks = [];
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.TryGetProperty("mapper", out var spec))
            {
                mapper = ReadMapper(spec);
                locks = spec.GetProperty("locks").EnumerateArray().Select(v => v.GetInt32() != 0).ToArray();
            }
            var sweeps = row.GetProperty("sweeps").EnumerateArray().Select(v =>
                new SweptBody(default, 0, SweepVector(v), 0, default, new(SweepVector(v, 3), v[6].GetSingle()),
                    SweepVector(v, 7))).ToArray();
            var pose = DrivePose(row, mapper.TargetCount);
            float scale = row.GetProperty("scale").GetSingle(), dt = row.GetProperty("dt").GetSingle();
            var skip = Enumerable.Range(0, sweeps.Length).Select(i => i == row.GetProperty("protected").GetInt32()).ToArray();
            RagdollHardDrive drive;
            if (row.TryGetProperty("mapping", out var map))
            {
                var links = new RagdollLinks(row.GetProperty("kinds").EnumerateArray().Select(k => k.GetByte()).ToArray(),
                    skip, map.Deserialize<int[]>()!, locks, row.GetProperty("links").EnumerateArray().Select(l =>
                        new RagdollConstraint(l[0].GetInt32(), l[1].GetInt32(), l[2].GetInt32() != 0)).ToArray());
                var mask = row.GetProperty("mask").GetInt32();
                drive = RagdollHardDrive.Locked(mapper, pose, scale, dt, sweeps, links,
                    skip.Select((_, i) => (mask & (1 << i)) != 0).ToArray(), default);
                CheckLocked(row, drive, index, sweeps.Length, check);
            }
            else drive = RagdollHardDrive.Apply(mapper, pose, scale, dt, sweeps, skip, default);
            if (drive.State != DriveState(row.GetProperty("flags")) ||
                drive.Commands.Length != row.GetProperty("commands").GetArrayLength())
                throw new InvalidDataException($"Hard drive state {index}.");
            var velocities = new (Vector3 Linear, Vector3 Angular)[sweeps.Length];
            CheckCommands(row, drive, index, velocities, check);
            for (int i = 0; i < velocities.Length; i++)
            {
                var v = row.GetProperty("velocities")[i];
                if (velocities[i] != (SweepVector(v), SweepVector(v, 3)))
                    throw new InvalidDataException($"Hard velocity {index}:{i}.");
                check("B9A9C0 hard body", velocities[i].Angular.Z, v[5].GetSingle(), 0);
            }
            if (row.TryGetProperty("drain",out var drain))
            {
                var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),false);
                var world = new RigidIslands<object>(agents);
                var key = new object();
                var bodies = sweeps.Select(_ => new object()).ToArray();
                foreach (var body in bodies)
                    agents.Register(body,new(key,4,3,new(1,.125f,default),() => Matrix4x4.Identity));
                world.Add(key,bodies,default);
                world.QueueDrive(drive,bodies);
                int visited = 0;
                world.Drain(services:new(_ => true,request =>
                {
                    var item = drain[visited++];
                    int slot = Array.IndexOf(bodies,request.Body);
                    int[] actual = [(int)request.Kind,slot,request.First,request.Second,request.Third,
                        world.Retained(request.Body),agents.Quality(request.Body)];
                    for (int j = 0; j < actual.Length; j++)
                        check("AC79CF queued drive",actual[j],item[j].GetInt32(),0);
                    if (velocities[slot] != (SweepVector(item,7),SweepVector(item,10)))
                        throw new InvalidDataException($"Velocity at drain {index}:{slot}.");
                }));
                if (visited != drain.GetArrayLength() || bodies.Any(b => world.Retained(b) != 0))
                    throw new InvalidDataException("Locked drive drain count.");
            }
            index++;
        }
    }

    private static void CheckLocked(JsonElement row, RagdollHardDrive drive, int index, int count,
        Action<string, double, double, double> check)
    {
        var qualities = Enumerable.Repeat(3, count).ToArray();
        foreach (var op in drive.Operations)
            if (op.MotionType == null) qualities[op.Body] = 9;
        if (!qualities.SequenceEqual(row.GetProperty("qualities").Deserialize<int[]>()!) ||
            !drive.Operations.SequenceEqual(row.GetProperty("operations").EnumerateArray().Select(op =>
                new BodyOperation(op[1].GetInt32(), op[0].GetInt32() == 19 ? null : op[2].GetByte()))) ||
            !drive.Changes.SequenceEqual(row.GetProperty("changes").EnumerateArray().Select(c =>
                (c[0].GetInt32(), c[1].GetInt32() != 0))))
            throw new InvalidDataException($"Locked drive {index}.");
        check("AC7942 locked operations", drive.Operations.Length, row.GetProperty("operations").GetArrayLength(), 0);
        check("AC7A70 locked constraints", drive.Changes.Length, row.GetProperty("changes").GetArrayLength(), 0);
    }

    private static void CheckCommands(JsonElement row, RagdollHardDrive drive, int index,
        (Vector3 Linear, Vector3 Angular)[] velocities, Action<string, double, double, double> check)
    {
        var commands = row.GetProperty("commands");
        if (commands.GetArrayLength() != drive.Commands.Length) throw new InvalidDataException($"Hard count {index}.");
        int j = 0;
        foreach (var command in drive.Commands)
        {
            var expected = commands[j++];
            if (command.Bone != expected[expected.GetArrayLength() == 4 ? 3 : 0].GetInt32() ||
                command.Body != expected[0].GetInt32() || command.Origin != SweepVector(expected[1]) ||
                command.Rotation != new Quaternion(SweepVector(expected[2]), expected[2][3].GetSingle()))
                throw new InvalidDataException($"Hard drive {index}:{j}: {command} vs {expected}.");
            velocities[command.Body] = (command.Linear, command.Angular);
            check("AC81F5 hard target", command.Origin.Z, expected[1][2].GetSingle(), 0);
        }
    }

    private static void KeyframeVelocityCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var rotation = row.GetProperty("rotation");
            var target = row.GetProperty("target");
            var sweep = new SweptBody(default, 0, SweepVector(row.GetProperty("center")), 0, default,
                new(SweepVector(rotation), rotation[3].GetSingle()), SweepVector(row.GetProperty("offset")));
            var (linear, angular) = sweep.Keyframe(SweepVector(target), new(SweepVector(target, 4), target[7].GetSingle()),
                row.GetProperty("inverse").GetSingle());
            var v = SweepVector(row.GetProperty("linear"));
            var w = SweepVector(row.GetProperty("angular"));
            if (linear != v || angular != w)
                throw new InvalidDataException($"Hard keyframe {index}: {linear} {angular} vs {v} {w}.");
            check("B4F5D0 keyframe velocity", linear.Z, v.Z, 0);
            check("B4F5F0 keyframe angular", angular.Z, w.Z, 0);
            index++;
        }
    }

    private static void HingeCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Quaternion Q(JsonElement a) => new(SweepVector(a, 0), a[3].GetSingle());
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var target = HingeTarget.Compute(BodyBasis(row.GetProperty("first")), BodyBasis(row.GetProperty("second")),
                Q(row.GetProperty("rotation")));
            var expected = new HingeTarget(Q(row.GetProperty("relative")), Q(row.GetProperty("swing")),
                row.GetProperty("angle").GetSingle());
            if (target != expected)
                throw new InvalidDataException($"Limited hinge {index}: {target} vs {expected}.");
            check("BF09E0 hinge angle", target.Angle, expected.Angle, 0);
            index++;
        }
    }

    private static void MotorCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static PoweredDrive Settings(JsonElement a, int i = 0) => new(a[i].GetSingle(), a[i+1].GetSingle(),
            a[i+2].GetSingle(), a[i+3].GetSingle(), a[i+4].GetSingle());
        RagdollMotors motors = null!;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.TryGetProperty("layout", out var layout))
                motors = new(row.GetProperty("order").Deserialize<int[]>()!,
                    layout.EnumerateArray().Select(c => new MotorConstraint(c.GetProperty("live").GetBoolean(),
                        c.GetProperty("enabled").GetInt32() != 0, c.GetProperty("friction").GetInt32() != 0,
                        c.GetProperty("types").EnumerateArray().Select(t => t.GetByte() == 0 ? null :
                            new RagdollMotor(t.GetByte(), -10, new(10, .25f, 1, 2, .5f))).ToArray(),
                        c.GetProperty("runtime").GetBoolean() ? new byte[64] : null)).ToArray());
            foreach (var c in motors.Constraints) c!.Runtime?.AsSpan().Fill(0x7f);
            var palette = row.GetProperty("palette").EnumerateArray().Select(p => Settings(p)).ToArray();
            var powered = row.GetProperty("ids").Deserialize<int[]>()!.Select(id => id < 0 ? null : palette[id]).ToArray();
            var update = motors.Apply(powered, row.GetProperty("weights").Deserialize<float[]>()!);
            if (!update.Changes.SequenceEqual(row.GetProperty("changes").EnumerateArray().Select(c =>
                    (c[0].GetInt32(), c[1].GetInt32() != 0))) ||
                !update.Visits.Select(v => motors.Constraints[v.Constraint]!.Motors[v.Axis] == null ? -1 :
                    v.Constraint*3 + v.Axis).SequenceEqual(row.GetProperty("writes").Deserialize<int[]>()!))
                throw new InvalidDataException($"Motor order {index}.");
            check("AC90E0 enabled joints", update.Active, row.GetProperty("count").GetInt32(), 0);
            int j = 0;
            foreach (var expected in row.GetProperty("result").EnumerateArray())
            {
                var c = motors.Constraints[j++]!;
                int clear = expected[2].GetInt32();
                if (c.Enabled != (expected[0].GetInt32() != 0) || c.Friction != (expected[1].GetInt32() != 0) ||
                    (c.Runtime == null ? clear != 0 : c.Runtime.Take(clear).Any(b => b != 0) ||
                        c.Runtime.Skip(clear).Any(b => b != 0x7f)))
                    throw new InvalidDataException($"Motor state {index}:{j}.");
                check("B65880 runtime reset", c.Runtime?.Count(b => b == 0) ?? 0, clear, 0);
                for (int k = 0; k < c.Motors.Length; k++)
                    if (c.Motors[k] is { } motor)
                    {
                        var fields = expected[3][k];
                        if (motor.Settings != Settings(fields, 1) || motor.MinForce != fields[0].GetSingle())
                            throw new InvalidDataException($"Motor fields {index}:{j}:{k}.");
                        check("AC9310 motor force", motor.Settings.MaxForce, fields[1].GetSingle(), 0);
                    }
            }
            index++;
        }
    }

    private static void DriveRouteCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            int count = row.GetProperty("count").GetInt32();
            RagdollControls Controls(JsonElement list) => RagdollControls.Generate(count, list.EnumerateArray().Select(spec =>
            {
                var modifier = DriveSample.Writer(spec);
                modifier.m_enable = spec.GetProperty("enable").GetBoolean();
                return modifier;
            }));
            var older = row.GetProperty("older");
            var plan = RagdollDrivePlan.Select(Controls(row.GetProperty("current")),
                older.ValueKind == JsonValueKind.Null ? null : Controls(older),
                new Vector2(row.GetProperty("weights").Deserialize<float[]>()!), row.GetProperty("t").GetSingle(),
                !row.GetProperty("cleared").GetBoolean());
            int[] scans = plan.ScannedOlder ? [0, older.ValueKind == JsonValueKind.Null ? 2 : 1] : [0];
            var f = plan.Controls.Fractions;
            float[] fractions = [f.Rigid, f.BlendDuration, f.Powered, f.WorldFromModel, f.Keyframed, f.Targets];
            if (plan.Full != row.GetProperty("full").GetBoolean() ||
                plan.Interpolated != row.GetProperty("blended").GetBoolean() ||
                !scans.SequenceEqual(row.GetProperty("scans").Deserialize<int[]>()!) ||
                !fractions.SequenceEqual(row.GetProperty("fractions").Deserialize<float[]>()!))
                throw new InvalidDataException($"Drive route {index}: {plan}, {f} vs {row}.");
            check("BDA2C0 drive scans", scans.Length, row.GetProperty("scans").GetArrayLength(), 0);
            float dt = row.GetProperty("dt").GetSingle();
            BoneTransform[] input = row.TryGetProperty("character", out var character)
                ? character.EnumerateArray().Select(Read).ToArray() : [BoneTransform.Identity];
            var pre = plan.Advance(DriveState(row.GetProperty("flags")), new(1,2,3,0), new(7,8,9,1),
                .125f, dt, row.GetProperty("enabled").GetBoolean(), input[0], input.AsSpan(1));
            var mode = row.GetProperty("mode");
            if (pre.State != DriveState(row.GetProperty("after")) ||
                pre.Mode != new ModelMode(mode[0].GetInt16(), mode[1].GetInt16(), mode[2].GetInt16(), mode[3].GetSByte()) ||
                pre.Initialize != row.GetProperty("initialize").GetBoolean() ||
                pre.ResetDriver != (row.GetProperty("reset")[0].GetInt32() != 0) ||
                pre.ResetRigid != (row.GetProperty("reset")[1].GetInt32() != 0) ||
                (pre.Release != null) != pre.ResetDriver)
                throw new InvalidDataException($"Drive pre-step {index}: {pre} vs {row}.");
            check("AC6FB0 release clock", pre.Elapsed, row.GetProperty("elapsed").GetSingle(), 0);
            if (pre.Release is { } release && !release.Locals.Prepend(release.Character)
                .SequenceEqual(row.GetProperty("release").EnumerateArray().Select(Read)))
                throw new InvalidDataException($"Release snapshot {index}.");
            if (dt > 0 && !plan.Full)
            {
                var types = row.GetProperty("kinds").EnumerateArray().Select(k => k.GetByte()).ToArray();
                var links = new RagdollLinks(types, types.Select((_, i) => row.GetProperty("protected").GetInt32() == i).ToArray(),
                    row.GetProperty("mapping").Deserialize<int[]>()!,
                    row.GetProperty("locked").EnumerateArray().Select(l => l.GetInt32() != 0).ToArray(),
                    row.GetProperty("links").EnumerateArray().Select(l =>
                        new RagdollConstraint(l[0].GetInt32(), l[1].GetInt32(), l[2].GetInt32() != 0)).ToArray());
                var (dynamicBodies, changes) = links.LockedCommands();
                if (!dynamicBodies.SequenceEqual(row.GetProperty("dynamic").Deserialize<int[]>()!) ||
                    !changes.SequenceEqual(row.GetProperty("changes").EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetInt32() != 0))))
                    throw new InvalidDataException($"Passive commands {index}: {row}.");
                check("AC8590 locked commands", changes.Length, row.GetProperty("changes").GetArrayLength(), 0);
            }
            index++;
        }
    }

    private static void Drives(JsonElement cases, Action<string, double, double, double> check)
    {
        static IEnumerable<hkbModifier> Modifiers(JsonElement test) =>
            test.GetProperty("modifiers").EnumerateArray().Select(s =>
            {
                var modifier = DriveSample.Writer(s);
                modifier.m_enable = s.GetProperty("enable").GetBoolean();
                return modifier;
            });
        foreach (var test in cases.EnumerateArray())
        {
            int n = test.GetProperty("count").GetInt32();
            if (test.TryGetProperty("masks", out var masks))
            {
                var rig = new Skeleton { Name = "handoff", Bones = Enumerable.Range(0, 3).Select(i =>
                    new Bone(i.ToString(), i - 1, BoneTransform.Identity with { Translation = new(-1-i, 0, 0) })).ToArray() };
                var sm = new hkbStateMachine
                {
                    m_maxSimultaneousTransitions = 1, m_syncVariableIndex = -1,
                    m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                    m_randomTransitionEventId = -1, m_returnToPreviousStateEventId = -1,
                    m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
                    m_states = Modifiers(test).Select((m, i) => new hkbStateMachineStateInfo
                    {
                        m_enable = true, m_stateId = i,
                        m_generator = new hkbModifierGenerator { m_modifier = m,
                            m_generator = new hkbClipGenerator { m_name = i.ToString() } }
                    }).ToArray()
                };
                sm.m_states[0].m_transitions = new() { m_transitions = [new()
                {
                    m_eventId = 1, m_toStateId = 1,
                    m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_blendCurve = 1 }
                }] };
                MotionClip Resolve(hkbClipGenerator g)
                {
                    int bits = masks[int.Parse(g.m_name)].GetInt32();
                    var map = Enumerable.Range(0, 3).Where(i => (bits & (1 << i)) != 0).Select(i => (short)i).ToArray();
                    return new(g.m_name, rig, new()
                    {
                        Duration = 1, TrackCount = map.Length, FrameCount = 1, FrameDuration = 1, TrackToBone = map,
                        Transforms = Enumerable.Repeat(BoneTransform.Identity, map.Length).ToArray()
                    });
                }
                var player = new MachinePlayer(sm, Variables.Empty, Resolve, int.Parse, ragdollBoneCount: n);
                int step = 0;
                foreach (var row in test.GetProperty("published").EnumerateArray())
                {
                    var memory = Enumerable.Repeat(BoneTransform.Identity with { Translation = new(8, 0, 0) }, 3).ToArray();
                    memory[0] = memory[0] with { Translation = new(8 + step*4, 0, 0) };
                    var frame = player.Step(.25f, step == 0 ? [1] : [], characterPose: memory);
                    if (frame.FinalDrives?.ReplacedSourcePose != true)
                        throw new InvalidDataException("Expected powered-to-rigid pose replacement.");
                    for (int i = 0; i < 3; i++)
                    {
                        var expected = Read(row[i]);
                        if (frame.Pose.Local[i] != expected)
                            throw new InvalidDataException($"Handoff {masks} step {step}/{i}: {frame.Pose.Local[i]} vs {expected}");
                        check("59952 sparse handoff", frame.Pose.Local[i].Translation.X, expected.Translation.X, 0);
                    }
                    step++;
                }
            }
            else if (test.TryGetProperty("blends", out var blends))
            {
                ModifierTracks Child(JsonElement child) => new(RagdollControls.Generate(n, Modifiers(child)),
                    FootTrack(child.GetProperty("foot")));
                var previous = Child(test.GetProperty("first"));
                foreach (var row in blends.EnumerateArray())
                {
                    var weights = row.GetProperty("weights").Deserialize<float[]>()!;
                    var children = row.GetProperty("extra").EnumerateArray().Select(Child).Prepend(previous)
                        .Select((c, i) => (c, weights[i])).ToArray();
                    var hints = row.TryGetProperty("hints", out var h) ? h.Deserialize<bool[]>() : null;
                    bool subtract = row.TryGetProperty("subtract", out var sub) && sub.GetBoolean();
                    previous = ModifierTracks.Blend(children, row.GetProperty("threshold").GetSingle(), hints, subtract);
                    DriveSample.Compare(previous.Drives!, row, check, blender: true);
                    var expected = FootTrack(row.GetProperty("foot"));
                    check(subtract ? "59289 difference foot fraction" :
                        hints?.Contains(true) == true ? "59286 additive control fraction" : "59294 blender foot fraction",
                        previous.Foot?.Fraction ?? 0, expected?.Fraction ?? 0, 0);
                    if (previous.Foot?.Fraction != expected?.Fraction)
                        throw new InvalidDataException($"Foot fraction {previous.Foot?.Fraction} vs {expected?.Fraction}: {row}");
                    if (expected == null) continue;
                    if (!previous.Foot!.Gains.SequenceEqual(expected.Gains))
                        throw new InvalidDataException($"Foot gains {JsonSerializer.Serialize(previous.Foot)} vs {row}");
                    for (int i = 0; i < 12; i++)
                        check("59293 blender gains", previous.Foot.Gains[i], expected.Gains[i], 0);
                }
            }
            else if (test.TryGetProperty("wrappers", out var rows))
            {
                hkbGenerator child = new hkbClipGenerator { m_name = "rest" };
                foreach (var modifier in Modifiers(test))
                    child = new hkbModifierGenerator { m_generator = child, m_modifier = modifier };
                var player = WrapperPlayer(child, Variables.Empty, n);
                var step = player.Step(.1f, []);
                if (step.Drives.Length != rows.GetArrayLength() || step.Drives[^1] != step.FinalDrives)
                    throw new InvalidDataException("Unexpected wrapper output count or final track.");
                for (int j = 0; j < step.Drives.Length; j++) DriveSample.Compare(step.Drives[j], rows[j], check, wrapper: true);
            }
            else if (test.TryGetProperty("layers", out var layers))
            {
                var previous = RagdollControls.Generate(n, Modifiers(test));
                foreach (var layer in layers.EnumerateArray())
                {
                    var dest = RagdollControls.Generate(n, Modifiers(layer));
                    previous = RagdollControls.Transition(previous, dest, layer.GetProperty("weight").GetSingle())!;
                    DriveSample.Compare(previous, layer, check, transition: true);
                }
            }
            else DriveSample.Compare(RagdollControls.Generate(n, Modifiers(test),
                test.GetProperty("offset").GetSingle(), test.GetProperty("activate").GetBoolean()), test, check);
        }
    }

    private static class DriveSample
    {
        public static hkbModifier Writer(JsonElement spec)
        {
            var indices = spec.GetProperty("indices").Deserialize<short[]>();
            hkbBoneIndexArray? bones = indices == null ? null : new() { m_boneIndices = indices };
            if (spec.GetProperty("kind").GetString() == "key")
            {
                var key = new hkbKeyframeBonesModifier { m_keyframedBonesList = bones };
                if (spec.TryGetProperty("targets", out var targets))
                    key.m_keyframeInfo = targets.EnumerateArray().Select(t => new hkbKeyframeBonesModifierKeyframeInfo
                    {
                        m_boneIndex = t[0].GetInt16(), m_isValid = t[1].GetBoolean(),
                        m_keyframedPosition = new(t[2].GetSingle(), t[3].GetSingle(), t[4].GetSingle(), t[5].GetSingle()),
                        m_keyframedRotation = new(t[6].GetSingle(), t[7].GetSingle(), t[8].GetSingle(), t[9].GetSingle())
                    }).ToList();
                return key;
            }
            var v = spec.GetProperty("values").Deserialize<float[]>()!;
            if (spec.GetProperty("kind").GetString() == "rigid")
                return new hkbRigidBodyRagdollControlsModifier
                {
                    m_bones = bones, m_controlData = new() { m_durationToBlend = v[12],
                        m_keyFrameHierarchyControlData = new()
                        {
                            m_hierarchyGain = v[0], m_velocityDamping = v[1], m_accelerationGain = v[2],
                            m_velocityGain = v[3], m_positionGain = v[4], m_positionMaxLinearVelocity = v[5],
                            m_positionMaxAngularVelocity = v[6], m_snapGain = v[7], m_snapMaxLinearVelocity = v[8],
                            m_snapMaxAngularVelocity = v[9], m_snapMaxLinearDistance = v[10], m_snapMaxAngularDistance = v[11]
                        } }
                };
            var w = spec.GetProperty("weights").Deserialize<float[]>();
            var m = spec.GetProperty("mode");
            return new hkbPoweredRagdollControlsModifier
            {
                m_bones = bones, m_boneWeights = w == null ? null : new() { m_boneWeights = w },
                m_controlData = new() { m_maxForce = v[0], m_tau = v[1], m_damping = v[2],
                    m_proportionalRecoveryVelocity = v[3], m_constantRecoveryVelocity = v[4] },
                m_worldFromModelModeData = new() { m_poseMatchingBone0 = m[0].GetInt16(), m_poseMatchingBone1 = m[1].GetInt16(),
                    m_poseMatchingBone2 = m[2].GetInt16(), m_mode = m[3].GetSByte() }
            };
        }

        public static void Compare(RagdollControls tracks, JsonElement test, Action<string, double, double, double> check,
            bool transition = false, bool wrapper = false, bool shared = false, bool blender = false)
        {
            var expected = test.GetProperty("tracks");
            void Match(string metric, float[]? actual, JsonElement target)
            {
                var values = target.Deserialize<float[]>();
                if (values == null != (actual == null) || values != null && !values.SequenceEqual(actual!))
                    throw new InvalidDataException($"{metric}: expected {target}, got {JsonSerializer.Serialize(actual)}.");
                if (actual != null)
                    for (int i = 0; i < actual.Length; i++)
                        check(blender ? "59293 blender fields" : shared ? "65198 shared fields" : wrapper ? "59295 wrapper fields" :
                            transition ? "59303 drive fields" : metric, actual[i], values![i], 0);
            }
            if (transition || wrapper || shared || blender)
            {
                var f = tracks.Fractions;
                float[] fractions = [f.Rigid, f.BlendDuration, f.Powered, f.WorldFromModel, f.Keyframed, f.Targets];
                if (!fractions.SequenceEqual(test.GetProperty("fractions").Deserialize<float[]>()!))
                    throw new InvalidDataException($"Drive fractions: {test} vs {f}");
                if (transition)
                    check("59952 pose replacement", tracks.ReplacedSourcePose ? 1 : 0, test.GetProperty("replaced").GetBoolean() ? 1 : 0, 0);
                if (transition || blender)
                    for (int i = 0; i < fractions.Length; i++)
                        check(blender ? "59294 blender drive fraction" : "59286 drive fraction",
                            fractions[i], test.GetProperty("fractions")[i].GetSingle(), 0);
            }
            object?[] fields = [tracks.Rigid, tracks.BlendDuration, tracks.Powered, tracks.WorldFromModel, tracks.Keyframed];
            for (int i = 0; i < fields.Length; i++)
                check(blender ? "59528 blender drive presence" : transition ? "59303 drive presence" : "59309 ragdoll track presence",
                    fields[i] == null ? 0 : 1, expected[i].ValueKind == JsonValueKind.Null ? 0 : 1, 0);
            Match("60070 drive duration", tracks.BlendDuration is float d ? [d] : null, expected[1]);
            Match("60069 world mode", tracks.WorldFromModel is { } m ? [m.Bone0, m.Bone1, m.Bone2, m.Mode] : null, expected[3]);
            Match("60071 keyframed", tracks.Keyframed, expected[4]);
            check(blender ? "59528 blender sparse count" : transition ? "59303 sparse count" : "59307 sparse count", tracks.Targets?.Length ?? -1,
                expected[5].ValueKind == JsonValueKind.Null ? -1 : expected[5].GetArrayLength(), 0);
            if (tracks.Targets is { } targets)
                for (int j = 0; j < targets.Length; j++)
                {
                    var (bone, p, q, s) = targets[j];
                    Match("60071 sparse target", [bone, p.X, p.Y, p.Z, p.W, q.X, q.Y, q.Z, q.W, s.X, s.Y, s.Z], expected[5][j]);
                }
            for (int j = 0; j < tracks.BoneCount; j++)
            {
                if (tracks.Rigid != null)
                    Match("60070 rigid controls", tracks.Rigid[j] is { } r ?
                        [r.HierarchyGain, r.VelocityDamping, r.AccelerationGain, r.VelocityGain, r.PositionGain,
                         r.PositionMaxLinearVelocity, r.PositionMaxAngularVelocity, r.SnapGain, r.SnapMaxLinearVelocity,
                         r.SnapMaxAngularVelocity, r.SnapMaxLinearDistance, r.SnapMaxAngularDistance, r.DurationToBlend] :
                        null, expected[0][j]);
                if (tracks.Powered != null)
                    Match("60069 powered controls", tracks.Powered[j] is { } p ?
                        [p.MaxForce, p.Tau, p.Damping, p.ProportionalRecoveryVelocity, p.ConstantRecoveryVelocity] :
                        null, expected[2][j]);
            }
        }

    }

    private static void Complete(BoneTransform[] pose, JsonElement reference, JsonElement mask)
    {
        var rig = new Skeleton { Name = "solver", Bones = reference.EnumerateArray()
            .Select((t, i) => new Bone(i.ToString(), i - 1, Read(t))).ToArray() };
        ulong bits = mask.GetUInt64();
        GeneratorPose.FillMissing(rig, pose, Enumerable.Range(0, pose.Length).Select(i => (bits & (1UL << i)) != 0).ToArray());
    }

    private static void LookCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int k = 0) => new(v[k].GetSingle(), v[k+1].GetSingle(), v[k+2].GetSingle());
        static BSLookAtModifierBoneData BoneData(JsonElement b) => new()
        {
            m_index = b[0].GetInt16(), m_fwdAxisLS = new(V(b, 1), b[4].GetSingle()),
            m_limitAngleDegrees = b[5].GetSingle(), m_onGain = b[6].GetSingle(), m_offGain = b[7].GetSingle(),
            m_enabled = b[8].GetBoolean()
        };
        int index = -1;
        foreach (var sample in cases.EnumerateArray())
        {
            index++;
            var pose = sample.GetProperty("pose").EnumerateArray().Select(Read).ToArray();
            var rig = new Skeleton { Name = "look", Bones = sample.GetProperty("parents").EnumerateArray()
                .Select((p, i) => new Bone($"bone{i}", p.GetInt32(), pose[i])).ToArray() };
            var s = sample.GetProperty("settings");
            var op = new LookAt(rig, new()
            {
                m_bones = sample.GetProperty("bones").EnumerateArray().Select(BoneData).ToList(),
                m_eyeBones = sample.GetProperty("eyes").EnumerateArray().Select(BoneData).ToList(),
                m_limitAngleDegrees = s[0].GetSingle(), m_limitAngleThresholdDegrees = s[1].GetSingle(),
                m_continueLookOutsideOfLimit = s[2].GetBoolean(), m_onGain = s[3].GetSingle(),
                m_offGain = s[4].GetSingle(), m_useBoneGains = s[5].GetBoolean(),
                m_targetOutOfLimitEvent = new() { m_id = sample.GetProperty("event").GetInt32() }
            });
            check("63273 look validity", op.Valid ? 1 : 0, sample.GetProperty("valid").GetBoolean() ? 1 : 0, 0);
            var world = Read(sample.GetProperty("world"));
            bool camera = sample.GetProperty("camera").GetBoolean();
            int step = -1;
            foreach (var row in sample.GetProperty("rows").EnumerateArray())
            {
                step++;
                var local = pose.ToArray();
                bool partial = row.GetArrayLength() > 7 && row[7].ValueKind == JsonValueKind.Number;
                if (partial && op.Valid && sample.GetProperty("bones").GetArrayLength() > 0)
                    Complete(local, sample.GetProperty("reference"), row[7]);
                var raised = op.Apply(local, world, row[1].GetSingle(), row[0].GetBoolean(),
                    camera ? default : V(row[2]), camera ? V(row[2]) : null);
                check("63350 look outside", op.Outside ? 1 : 0, row[3].GetBoolean() ? 1 : 0, 0);
                check("63350 look event", raised ?? -1, row[4].GetInt32(), 0);
                for (int j = 0; j < op.Axes.Length; j++)
                {
                    var expected = V(row[5][j]);
                    if (expected != op.Axes[j])
                        throw new InvalidDataException($"Look axis {index}:{step}:{j} {op.Axes[j]} vs {expected}");
                    check("63351 look history", Vector3.Distance(op.Axes[j], expected), 0, 0);
                }
                for (int j = 0; j < local.Length; j++)
                {
                    var expected = Read(row[6][j]);
                    if (expected != local[j])
                        throw new InvalidDataException($"Look pose {index}:{step}:{j} {local[j]} vs {expected}");
                    check(partial ? "63278 sparse look" : "63278 look transform", (local[j].Rotation - expected.Rotation).Length(), 0, 0);
                }
            }
        }
    }

    private static void CheckAirAction(JsonElement test, ActorAirRequest? request,
        Action<string, double, double, double> check)
    {
        var calls = test.GetProperty("calls");
        int index = 0;
        if (request?.VelocityZ is float z)
        {
            if (calls.GetArrayLength() == 0 || calls[0][0].GetString() != "VelocityZ")
                throw new InvalidDataException($"Missing VelocityZ: {test}");
            check("689CC6 VelocityZ", z, calls[index++][1].GetSingle(), 0);
        }
        if (calls.GetArrayLength() != index + (request.HasValue ? 1 : 0) ||
            request.HasValue && calls[index][0].GetString() != (request.Value.Player ? "player" : "npc"))
            throw new InvalidDataException($"Unexpected action sequence {request}: {test}");
        check("689C0E air actions", request.HasValue ? (int)request.Value.Action : 0,
            index < calls.GetArrayLength() ? calls[index][1].GetInt32() : 0, 0);
    }

    private static ClipHorizon Horizon(JsonElement row)
    {
        float Get(string field) => row.GetProperty(field).GetSingle();
        float play = Get("duration") - (Get("head") + Get("tail"));
        float enforced = Get("enforced"), end = enforced > 0 ? enforced : play;
        int mode = row.GetProperty("mode").GetInt32();
        var cues = row.GetProperty("triggers").EnumerateArray().Select(t =>
        {
            float time = t[0].GetSingle();
            bool once = t[2].GetBoolean();
            if (!once && t[1].GetBoolean()) time += end;
            return new Cue("test", time, once);
        }).ToArray();
        return new(Get("local"), Get("speed"), play, enforced, mode == 1,
            mode == 3 && row.GetProperty("parity").GetBoolean(), cues);
    }

    private static void DeadlineCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var row in cases.EnumerateArray())
        {
            var actual = ClipHorizon.Earliest(row.GetProperty("controls").EnumerateArray().Select(Horizon));
            float expected = row.GetProperty("deadline").GetSingle();
            if (actual != expected) throw new InvalidDataException($"Graph deadline {actual} vs {row}.");
            check("BE03D0 clip horizon", actual, expected, 0);
        }
    }

    private static Skeleton WrapperRig(int bones, JsonElement? manager)
    {
        var reference = manager is { } config && config.TryGetProperty("rig", out var rig)
            ? rig.EnumerateArray().Select(Read).ToArray() : null;
        return new() { Name = "wrapper", Bones = Enumerable.Range(0, bones)
            .Select(j => new Bone(j == 0 ? "root" : j.ToString(), reference != null && j%3 == 1 ? 0 : j-1,
                reference?[j] ?? BoneTransform.Identity)).ToArray() };
    }

    private static MachinePlayer WrapperPlayer(bool cycle, float trigger, JsonElement? manager = null, int slot = 0,
        Variables? variables = null, JsonElement? fade = null)
    {
        int bones = manager is { } layout && layout.TryGetProperty("bones", out var n) ? n.GetInt32() : 1;
        Skeleton rig = WrapperRig(bones, manager);
        bool feet = manager is { } live && live.TryGetProperty("writers", out _);
        static BoneTransform Key(float x) => new(new(x, 1-x, x*.25f), Quaternion.Identity,
            new((float)(1+x*.01), 1, (float)(1-x*.02)));
        hkbStateMachine machine = new()
        {
            m_syncVariableIndex = -1, m_returnToPreviousStateEventId = 11, m_randomTransitionEventId = -1,
            m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
            m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 99 }, m_maxSimultaneousTransitions = 3,
            m_states = Enumerable.Range(0, 4).Select(i => new hkbStateMachineStateInfo
            {
                m_stateId = i, m_enable = true, m_generator = new hkbClipGenerator { m_name = i.ToString(), m_mode = 1 },
                m_transitions = new() { m_transitions = [new() { m_toStateId = (i+1)%4, m_eventId = cycle ? 20+i : 1 }] },
                m_enterNotifyEvents = Notify(20+i), m_exitNotifyEvents = Notify(30+i)
            }).ToArray()
        };
        if (fade is { } fx)
        {
            bool pairs = fx.TryGetProperty("pairs", out _);
            bool nested = fx.TryGetProperty("nested", out _);
            int[] route = nested ? [1, 3, 45, 45] : pairs ? [1, 45, 45, 45] : [1, 2, 3, 45];
            foreach (var state in machine.m_states)
            {
                int i = state.m_stateId;
                var edge = state.m_transitions!.m_transitions.Single();
                edge.m_eventId = route[i];
                edge.m_transition = new hkbBlendingTransitionEffect
                {
                    m_duration = fx.GetProperty("seconds").GetSingle(), m_eventMode = fx.GetProperty("mode").GetSByte(),
                    m_flags = fx.GetProperty("flags").GetUInt16()
                };
                if (fx.GetProperty("bound").GetBoolean())
                    state.m_generator!.m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_memberPath = "playbackSpeed", m_variableIndex = i + (pairs ? 2 : 0), m_bitIndex = -1 }]
                    };
            }
            if (pairs)
            {
                var clips = machine.m_states.Select(s => s.m_generator).ToArray();
                for (int j = 0; j < 2; j++)
                    machine.m_states[j].m_generator = machine.m_states[j+2].m_generator = new hkbBlenderGenerator
                    {
                        m_name = $"pair{j}", m_flags = 17, m_indexOfSyncMasterChild = -1,
                        m_variableBindingSet = new()
                        {
                            m_indexOfBindingToEnable = -1,
                            m_bindings = [new() { m_bitIndex = -1, m_memberPath = "blendParameter", m_variableIndex = j }]
                        },
                        m_children = [new() { m_generator = clips[2*j], m_worldFromModelWeight = .7f },
                            new() { m_generator = clips[2*j+1], m_weight = 1, m_worldFromModelWeight = 1 }]
                    };
            }
            if (nested)
            {
                var states = machine.m_states;
                var effect = states[3].m_transitions!.m_transitions.Single().m_transition;
                var child = new hkbStateMachine
                {
                    m_name = "child", m_startStateId = 22, m_maxSimultaneousTransitions = 3,
                    m_syncVariableIndex = -1, m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
                    m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                    m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 98 },
                    m_states = Enumerable.Range(0, 2).Select(j => new hkbStateMachineStateInfo
                    {
                        m_enable = true, m_stateId = 22 + 10*j, m_generator = states[j+1].m_generator,
                        m_enterNotifyEvents = new() { m_events = [new() { m_id = 60+j }] },
                        m_exitNotifyEvents = new() { m_events = [new() { m_id = 62+j }] },
                        m_transitions = new() { m_transitions = [new()
                        {
                            m_eventId = j == 0 ? 2 : 46, m_toStateId = 32 - 10*j, m_transition = effect
                        }] }
                    }).ToArray()
                };
                states[1].m_generator = child;
                states[2].m_generator = states[3].m_generator;
                states[2].m_transitions!.m_transitions.Single().m_toStateId = 0;
            }
        }
        else if (!cycle) machine.m_states[1].m_transitions!.m_transitions.Add(new() { m_eventId = 21, m_toStateId = 3 });
        bool powered = manager is { } driving && driving.TryGetProperty("powered", out _);
        if (powered)
            foreach (var state in machine.m_states)
            {
                if (manager!.Value.TryGetProperty("rigid", out var rigid) &&
                    rigid[state.m_stateId].ValueKind != JsonValueKind.Null)
                {
                    if (rigid[state.m_stateId].ValueKind == JsonValueKind.String &&
                        rigid[state.m_stateId].GetString() == "release") continue;
                    var writer = DriveSample.Writer(rigid[state.m_stateId]);
                    writer.m_enable = true;
                    state.m_generator = new hkbModifierGenerator
                    {
                        m_name = $"rigid{state.m_stateId}", m_generator = state.m_generator, m_modifier = writer
                    };
                    continue;
                }
                state.m_generator = new hkbModifierGenerator
                {
                    m_name = $"powered{state.m_stateId}", m_generator = state.m_generator,
                    m_modifier = new hkbPoweredRagdollControlsModifier
                    {
                        m_enable = true, m_controlData = new() {
                            m_maxForce = manager!.Value.TryGetProperty("forces", out var forces) ? forces[state.m_stateId].GetSingle() : 0,
                            m_tau = .3f, m_damping = 1,
                            m_proportionalRecoveryVelocity = 2, m_constantRecoveryVelocity = .4f },
                        m_worldFromModelModeData = new() { m_poseMatchingBone1 = 1, m_poseMatchingBone2 = 2,
                            m_mode = manager!.Value.GetProperty("powered")[state.m_stateId].GetSByte() }
                    }
                };
            }
        if (feet)
            foreach (var state in machine.m_states)
            {
                var gains = manager!.Value.GetProperty("writers")[state.m_stateId];
                if (gains.ValueKind == JsonValueKind.Null) continue;
                state.m_generator = new hkbModifierGenerator
                {
                    m_name = $"feet{state.m_stateId}", m_generator = state.m_generator,
                    m_modifier = new hkbFootIkControlsModifier
                    {
                        m_enable = true, m_controlData = new() { m_gains = Gains(gains.Deserialize<float[]>()!) },
                        m_legs = Enumerable.Range(0, (bones-1)/3).Select(j =>
                            new hkbFootIkControlsModifierLeg { m_ungroundedEvent = new() { m_id = 77+j } }).ToArray(),
                        // The native fixture supplies this writer field before each manager call.
                        m_variableBindingSet = new()
                        {
                            m_indexOfBindingToEnable = -1,
                            m_bindings = [new() { m_memberPath = "controlData/gains/onOffGain", m_bitIndex = -1,
                                m_variableIndex = variables!.IndexOf("gain") }]
                        }
                    }
                };
            }
        if (manager is { } tagged && tagged.TryGetProperty("tags", out var tags))
            foreach (var state in machine.m_states)
            {
                var tag = tags[slot][state.m_stateId];
                if (tag.ValueKind == JsonValueKind.Number)
                    state.m_generator = new BSiStateTaggingGenerator
                    {
                        m_iStateToSetAs = tag.GetInt32(), m_iPriority = 2, m_pDefaultGenerator = state.m_generator
                    };
            }
        if (manager is { } config && config.TryGetProperty("payloads", out var payloads) &&
            payloads.ValueKind == JsonValueKind.Array)
        {
            InstallPayloads(machine, payloads);
            if (config.GetProperty("shared").GetBoolean())
                foreach (var state in machine.m_states)
                    foreach (var events in new[] { state.m_enterNotifyEvents!, state.m_exitNotifyEvents! })
                        events.m_events[1].m_payload = events.m_events[0].m_payload;
        }
        MotionClip Resolve(hkbClipGenerator node)
        {
            int i = int.Parse(node.m_name);
            float time = slot == 1 && i != 0 ? .125f : trigger;
            AnimatedReference? reference = null;
            if (manager is { } source && source.TryGetProperty("references", out var samples))
                reference = new(1, Vector3.UnitZ, samples[slot][i].EnumerateArray().Select(v =>
                    new Vector4(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle(), v[3].GetSingle())));
            if (fade is { } effect && effect.TryGetProperty("references", out var refs))
                reference = new(1, Vector3.UnitZ, refs[i].EnumerateArray().Select(v =>
                    new Vector4(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle(), v[3].GetSingle())));
            int offset = fade.HasValue ? i : 0;
            var points = fade?.GetProperty("markers").EnumerateArray().Select((t, j) =>
                new SyncPoint((70+j).ToString(), t.GetSingle())).ToArray() ?? [];
            return new(node.m_name, rig, new() { Duration = 1, TrackCount = bones, FrameCount = 2,
                FrameDuration = 1, Transforms = Enumerable.Range(0, 2*bones)
                    .Select(j => feet && j % bones != 0 ? rig.Bones[j % bones].ReferencePose :
                        Key(i+j/bones+5*(j % bones))).ToArray() }, points: points,
                cues: [new((1+offset).ToString(), time), new((6+offset).ToString(), .0625),
                    .. points.Select(p => new Cue(p.Name, p.Time) { Silent = true })],
                reference: reference);
        }
        return new(machine, variables ?? Variables.Empty, Resolve, int.Parse, cloneModifiers: !feet && !powered,
            ragdollBoneCount: powered ? 4 : null);
    }

    private static readonly string[] ChannelNames = ["Speed", "TargetSpeed", "Pitch", "Roll", "Direction",
        "TurnDelta", "PitchDelta", "weaponSpeedMult", "leftWeaponSpeedMult", "iWantBlock", "bHeadTracking", "TimeDelta"];

    private static GraphManager ChannelManager(Variables[] words) =>
        new(words.Select((v, i) => new GraphBinding(WrapperPlayer(false, .35f, slot: i, variables: v), [])).ToArray());

    private static void ActorUpdateCases(JsonElement cases, Action<string, double, double, double> check)
    {
        string[] names = ["bIsSynced", "bSpeedSynced", "bDisableInterp"];
        foreach (var row in cases.EnumerateArray())
        {
            bool Flag(string key) => row.GetProperty(key).GetBoolean();
            int Int(string key) => row.GetProperty(key).GetInt32();
            var words = row.GetProperty("values").EnumerateArray().Select((mask, j) =>
                Variables.Of(names.Take(row.GetProperty("counts")[j].GetInt32()).Select((name, k) =>
                    (name, BitConverter.Int32BitsToSingle((mask.GetInt32() >> k & 1) * 256))).ToArray())).ToArray();
            ActionActor actor = new(Flag("available") ? ChannelManager(words) : null, null, null, false,
                new(Int("sit"), Life: Int("life"), Knock: Int("knock")), Flag("flag4"));
            var update = ActorUpdate.Prepare(actor, Int("selected"), new(row.GetProperty("flags").GetUInt32(),
                Flag("force"), Int("weapon"), Flag("keyword"), Flag("loaded"), Flag("distant"), Flag("full"),
                row.GetProperty("age").ValueKind == JsonValueKind.Null ? null : unchecked((uint)Int("age")),
                Flag("interacting"), Flag("mounted"), Flag("jobs"), Flag("predict")));
            var frame = update.Apply(new(.03125f, null, 0));
            int[] actual = [frame.BoneLimit, frame.Force ? 1 : 0, frame.AllowPrediction ? 1 : 0,
                frame.UseDistance ? 1 : 0, update.Jobs ? 1 : 0, frame.WrapperFlag ? 1 : 0];
            if (!Enumerable.Range(0, update.PredictionReads).SequenceEqual(row.GetProperty("reads").Deserialize<int[]>()!))
                throw new InvalidDataException($"Actor prediction reads: {row}.");
            check("6B6300 update data", update.NextFlags, row.GetProperty("after").GetUInt32(), 0);
            for (int j = 0; j < actual.Length; j++)
                check("6B6300 update data", actual[j], row.GetProperty("result")[j].GetInt32(), 0);
        }
    }

    private static void ChannelBindingCases(JsonElement cases, Action<string, double, double, double> check)
    {
        string Name(JsonElement j) => ChannelNames[j.GetInt32()];
        foreach (var test in cases.EnumerateArray())
        {
            var words = test.GetProperty("layouts").EnumerateArray().Select(layout => Variables.Of(
                layout.EnumerateObject().Select(e => (ChannelNames[int.Parse(e.Name)], e.Value.GetSingle())).ToArray())).ToArray();
            ActorGraphWords graph = new(words[test.GetProperty("attached").GetInt32()].Space, test.GetProperty("capacity").GetInt32());
            var channels = ChannelManager(words).BindActorChannels(graph, test.GetProperty("scale").GetSingle() * .01f,
                test.GetProperty("order").EnumerateArray().Select(Name));
            if (!channels.Registered.SequenceEqual(test.GetProperty("bound").EnumerateArray().Select(Name).ToArray()))
                throw new InvalidDataException($"Channel binding order: {test}.");
            var (speed, direction, turn) = channels.History;
            float[] history = [speed, direction, turn];
            for (int j = 0; j < history.Length; j++)
                check("BC0B7C channel seed", history[j], test.GetProperty("history")[j].GetSingle(), 0);
            check("BC0B7C channel seed", channels.Scale, test.GetProperty("divisor").GetSingle(), 0);
        }
    }

    private static void ChannelCases(JsonElement cases, Action<string, double, double, double> check)
    {
        string Name(JsonElement j) => ChannelNames[j.GetInt32()];
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            var init = test.GetProperty("initial").Deserialize<float[]>()!;
            ActorChannels channels = new(test.GetProperty("scale").GetSingle(), new(init[0], init[1], init[2]),
                test.GetProperty("order").EnumerateArray().Select(Name));
            var words = test.GetProperty("layouts").EnumerateArray().Select(layout => Variables.Of(
                layout.EnumerateArray().Select(Name).Concat(Enumerable.Range(0, 13-layout.GetArrayLength())
                    .Select(j => $"Unused{j}")).Select(name => (name, BitConverter.Int32BitsToSingle(-77))).ToArray())).ToArray();
            var manager = ChannelManager(words);
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                bool Flag(string field) => row.GetProperty(field).GetBoolean();
                float[] Read(string field) => row.GetProperty(field).Deserialize<float[]>()!;
                ChannelWeapon? Hand(int i)
                {
                    var h = row.GetProperty("hands")[i];
                    return h[0].GetByte() == 0 ? null : new(h[0].GetByte(), h[1].GetSingle(), h[2].GetSingle());
                }
                var p = Read("process");
                var time = Read("time");
                ActorChannelInput input = new(new(new(p), p[6], new(p[3], p[4], p[5])), p[7], time[0],
                    time[2]/time[1], row.GetProperty("block").GetInt32() != 0, Flag("head"), Hand(0), Hand(1),
                    Flag("frozen"), Flag("inhibit"));
                var f = channels.Sample(input, row.GetProperty("blocked").EnumerateArray().Select(Name).ToHashSet());
                void Match(string group, JsonElement expected, IEnumerable<int> values)
                {
                    var actual = values.ToArray();
                    if (!actual.SequenceEqual(expected.Deserialize<int[]>()!))
                        throw new InvalidDataException($"{index} {group}: [{string.Join(", ", actual)}] vs {expected}.");
                    for (int j = 0; j < actual.Length; j++) check(group, actual[j], expected[j].GetInt32(), 0);
                }
                Match("BC0743 channel words", row.GetProperty("values"), f.Channels.Select(c => c.Word));
                Match("6F3110 channel actions", row.GetProperty("actions"), f.Actions);
                var history = Read("history");
                if (f.History != new ChannelHistory(history[0], history[1], history[2]))
                    throw new InvalidDataException($"Channel history {index}: {f.History}.");
                void Snapshot(string field)
                {
                    for (int i = 0; i < words.Length; i++)
                        Match("BCF570 " + field, row.GetProperty(field)[i], Enumerable.Range(0, 13).Select(words[i].Word));
                }
                int callbacks = 0;
                var result = manager.StepWithChannels(0, f.Channels, () =>
                {
                    callbacks++;
                    Snapshot("before");
                    if (Flag("override")) words[1].Space.Set(words[1].NameOf(0), -33);
                }, new(new(.03125f, new Vector3(900, 0, 0), 80)), new(new(.03125f, Vector3.Zero, 80)));
                if (callbacks != 1 || !result.Publications.Where(p => p.Update.HasValue)
                    .Select(p => p.Update!.Value).SequenceEqual(Read("updates")))
                    throw new InvalidDataException($"Channel scheduling {index}.");
                Snapshot("after");
                index++;
            }
        }
    }

    private static GraphInput ManagerInput(JsonElement row, int i, bool force = false)
    {
        var world = row.GetProperty("inputs")[i];
        bool capped = row.TryGetProperty("distance", out var distance);
        float delta = row.TryGetProperty("dt", out var dt) ? dt.GetSingle() : .03125f;
        int limit = row.TryGetProperty("limit", out var requested) ? requested.GetInt32() : capped ? 0 : ushort.MaxValue;
        float eye = row.TryGetProperty("eye", out var x) ? x.GetSingle() : 900;
        if (row.TryGetProperty("limit", out _)) force = row.GetProperty("force").GetBoolean();
        bool driver = row.TryGetProperty("feet", out var feet);
        return new(new(delta, new Vector3(i == 0 ? eye : 0, 0, 0), 80, Force: force,
                BoneLimit: limit, UseDistance: !capped || distance.GetBoolean(),
                WrapperFlag: driver && feet.GetProperty("allowed").GetBoolean(),
                SceneFootEnabled: driver ? feet.GetProperty("enabled").GetBoolean() : null),
            world.ValueKind == JsonValueKind.Null ? null : Read(world),
            (row.GetProperty("mask").GetInt32() & (1 << i)) != 0,
            row.TryGetProperty("muted", out var mute) && (mute.GetInt32() & (1 << i)) != 0);
    }

    private static Variables[] ActionWords(JsonElement actions, params string[] prefix) =>
        actions.GetProperty("slots").EnumerateArray().Select(layout =>
        {
            var names = prefix.Concat(actions.GetProperty("words").EnumerateArray().Select((name, j) =>
                layout.EnumerateArray().Any(v => v.GetInt32() == j) ? name.GetString()! : $"Unused{j}")).ToList();
            var words = Variables.Of(new hkbBehaviorGraph
            {
                m_data = new()
                {
                    m_stringData = new() { m_variableNames = names },
                    m_variableInfos = names.Select(n => new hkbVariableInfo
                    {
                        m_type = (sbyte)(n == "gain" ? VariableType.VARIABLE_TYPE_REAL : VariableType.VARIABLE_TYPE_INT32)
                    }).ToList()
                }
            });
            for (int j = prefix.Length; j < names.Count; j++) words.Set(j, -77);
            return words;
        }).ToArray();

    private static string[] EventNames(JsonElement test, int i, int count)
    {
        var names = Enumerable.Range(0, count).Select(j => $"G{i}_{j}").ToArray();
        if (test.TryGetProperty("notify", out var notify))
            foreach (var e in notify.GetProperty("layouts")[i].EnumerateObject())
                names[e.Value.GetInt32()] = e.Name;
        return names;
    }

    private static void CheckPending(GraphBinding[] bindings, JsonElement source, int index)
    {
        for (int i = 0; i < bindings.Length; i++)
        {
            var player = bindings[i].Player;
            if (player.Runtime.Current.m_stateId != source.GetProperty("states")[i].GetInt32() ||
                !player.PendingEvents.Select(e => e.EventId).SequenceEqual(
                    source.GetProperty("pending")[i].Deserialize<int[]>()!))
                throw new InvalidDataException($"Immediate state or queue {index}:{i}: {source}.");
        }
    }

    private static void CheckActions(JsonElement layout, JsonElement frame, GraphManager manager, Variables[] words,
        Action<JsonElement> pending, Action<string, double, double, double> check,
        Action<NpcActions, ActionActor, Action<NpcActionResult>>? run = null)
    {
        int offset = words[0].Count - 5;
        int[] Indices(string field) => frame.GetProperty(field).Deserialize<int[]>()!;
        bool Flag(string field) => frame.GetProperty(field).GetBoolean();
        var source = layout.GetProperty("nodes");
        var disabled = Indices("disabled");
        var failed = Indices("failed");
        var nodes = new ActionIdle[source.GetArrayLength()];
        ActionIdle? Node(int i) => i < 0 ? null : nodes[i] ??= new(source[i].GetProperty("name").GetString(),
            source[i].GetProperty("delay").GetUInt16(),
            source[i].GetProperty("children").Deserialize<int[]>()!.Select(Node).ToArray())
            { Disabled = disabled.Contains(i) };
        for (int i = 0; i < nodes.Length; i++) Node(i);
        var tables = layout.GetProperty("roots").EnumerateArray().Select((roots, i) =>
            (Key: $"{i}.hkx", Roots: (IReadOnlyList<ActionIdle?>)roots.Deserialize<int[]>()!.Select(Node).ToArray()))
            .ToDictionary(p => p.Key, p => p.Roots);
        var projects = frame.GetProperty("projects").Deserialize<int[]>();
        ActionActor actor = new(Flag("available") ? manager : null, projects == null ? null : $"{projects[0]}.hkx",
            projects == null ? null : $"{projects[1]}.hkx", Flag("female"),
            new(Life: frame.GetProperty("life").GetInt32(), Knock: frame.GetProperty("knock").GetInt32()),
            Flag("flag4"), Flag("flag31"));
        var missing = Indices("missing");
        List<int[]> tested = [];
        NpcActions actions = new(tables, id => missing.Contains(id) ? null : id < 97 ? id-57 : id-95, node =>
        {
            int i = Array.IndexOf(nodes, node);
            tested.Add([i, .. Enumerable.Range(offset, 5).Select(words[0].Word)]);
            return !failed.Contains(i);
        });
        foreach (int i in Indices("cooling")) actions.Delays.Add(new(nodes[i], 1.5f));
        var calls = frame.GetProperty("calls");
        int count = 0;
        void Compare(NpcActionResult result)
        {
            var call = calls[count++];
            var writes = call.GetProperty("writes");
            var acks = call.GetProperty("ack").Deserialize<bool[]>()!;
            if (result.Id != call.GetProperty("id").GetInt32() || result.Success != call.GetProperty("success").GetBoolean() ||
                Array.IndexOf(nodes, result.Idle) != call.GetProperty("idle").GetInt32() ||
                !tested.SelectMany(t => t).SequenceEqual(call.GetProperty("tested").Deserialize<int[][]>()!.SelectMany(t => t)) ||
                result.Completions != acks.Length || acks.Any(ack => ack != result.Success) ||
                writes.GetArrayLength() != (result.Sync.HasValue ? result.Completions : 0) ||
                !actions.Delays.SequenceEqual(call.GetProperty("delays").EnumerateArray()
                    .Select(d => new IdleDelay(nodes[d[0].GetInt32()], d[1].GetSingle()))))
                throw new InvalidDataException($"NPC action {result}, tested {JsonSerializer.Serialize(tested)} vs {call}.");
            tested.Clear();
            check("78DB80 consuming wrappers", result.Accepted, call.GetProperty("accepted").GetInt32(), 0);
            foreach (var write in writes.EnumerateArray())
                if (result.Sync != new GraphChannel(layout.GetProperty("words")[write[0].GetInt32()].GetString()!,
                    write[1].GetInt32())) throw new InvalidDataException($"Action setter {call}.");
            for (int i = 0; i < words.Length; i++)
                for (int j = 0; j < 5; j++)
                    check("6E2250 graph words", words[i].Word(offset+j), call.GetProperty("words")[i][j].GetInt32(), 0);
            pending(call);
            if (count == 1 && frame.GetProperty("append").ValueKind == JsonValueKind.Number)
                actions.Enqueue([frame.GetProperty("append").GetInt32()]);
        }
        if (run != null) run(actions, actor, Compare);
        else if (frame.GetProperty("air").ValueKind == JsonValueKind.Number)
        {
            var air = (ActorAirAction)frame.GetProperty("air").GetInt32();
            float? z = air == ActorAirAction.Land ? frame.GetProperty("velocity").GetSingle()*69.991249f : null;
            Compare(actions.Request(actor, new(air, false, z)));
        }
        else
        {
            actions.Enqueue(Indices("queued"));
            actions.Drain(actor, Compare);
        }
        if (count != calls.GetArrayLength() || actions.Pending.Count != 0)
            throw new InvalidDataException($"Action pump {frame}.");
    }

    private static MovementTypeRuntime MovementTypes(JsonElement test)
    {
        static MovementSpeeds Speeds(JsonElement v)
        {
            Vector2 Pair(int j) => new(v[j].GetSingle(), v[j+1].GetSingle());
            return new(Pair(0), Pair(2), Pair(4), Pair(6), Pair(8), v[10].GetSingle());
        }
        var profiles = test.GetProperty("types").EnumerateArray().Select((v, i) =>
            new MovementProfile(test.GetProperty("names")[i].GetString(), Speeds(v),
                new(v[11].GetSingle(), v[12].GetSingle(), v[13].GetSingle()))).ToArray();
        return new(profiles, default, test.GetProperty("overrides").EnumerateArray().Select(o =>
            (profiles[o[0].GetInt32()], Speeds(o[1]))), new(null, default, default));
    }

    private static string?[] MovementNames(JsonElement test, int i) =>
        test.GetProperty("order")[i].EnumerateArray().Select(k => test.GetProperty("names")[k.GetInt32()].GetString()).ToArray();

    private static MovementTypeInput MovementInput(JsonElement m) =>
        new(m.GetProperty("scale").GetSingle() * .01f, m.GetProperty("speed").GetSingle(),
            m.GetProperty("load").GetSingle(), m.GetProperty("mode").GetInt32(), m.GetProperty("status").GetInt16(),
            m.GetProperty("blocked").GetBoolean(), m.GetProperty("listener").GetBoolean());

    private static void CheckMovementTypes(JsonElement row, MovementProfile current, MovementTypeVisit[] visits,
        Action<string, double, double, double> check)
    {
        void Match(MovementProfile profile, JsonElement expected)
        {
            if (profile.Name != expected[0].GetString())
                throw new InvalidDataException($"Movement name {profile.Name} vs {expected}.");
            var (l, r, f, b, rot, moving) = profile.Speeds;
            var a = profile.Interpolation;
            float[] fields = [l.X, l.Y, r.X, r.Y, f.X, f.Y, b.X, b.Y, rot.X, rot.Y, moving, a.X, a.Y, a.Z];
            for (int j = 0; j < fields.Length; j++)
                check("6B5240 movement profiles", fields[j], expected[1][j].GetSingle(), 0);
        }
        Match(current, row.GetProperty("current"));
        var sent = row.GetProperty("sent");
        var messages = visits.Where(v => v.Message.HasValue).ToArray();
        if (!visits.Select(v => v.Source).SequenceEqual(row.GetProperty("calls").Deserialize<int[]>()!) ||
            row.TryGetProperty("sampled", out var sampled) && !visits.Where(v => v.Read.HasValue)
                .Select(v => v.State!.Value).SequenceEqual(sampled.Deserialize<int[]>()!) ||
            !visits.Where(v => v.Read.HasValue).Select(v => v.Read!.Value).SequenceEqual(row.GetProperty("reads").Deserialize<int[]>()!) ||
            !visits.Where(v => v.Stored).Select(v => v.Source).SequenceEqual(row.GetProperty("stores").Deserialize<int[]>()!) ||
            messages.Length != sent.GetArrayLength())
            throw new InvalidDataException($"Movement callback order: {row}.");
        for (int j = 0; j < messages.Length; j++)
        {
            var message = messages[j].Message!.Value;
            if (messages[j].Source != sent[j][0].GetInt32()) throw new InvalidDataException($"Movement sender: {row}.");
            Match(message.Previous, sent[j][1]);
            Match(message.Next, sent[j][2]);
        }
    }

    private sealed class LiveFeet
    {
        public readonly Variables Words;
        private readonly SceneFootDriver driver;
        private SkyrimFootCaster? caster;
        private AttachedStride? shared;
        private FootRayScene scene = new(0, 0, null, null);
        private readonly List<(int, FootRay)> visits = [];

        public LiveFeet(JsonElement test, Variables? words = null)
        {
            Words = words ?? Variables.Of(("gain", 0));
            int bones = test.GetProperty("bones").GetInt32();
            hkbFootIkDriverInfo info = new()
            {
                m_verticalOffset = 1.125f, m_raycastDistanceUp = 16, m_raycastDistanceDown = 12,
                m_collisionFilterInfo = 34, m_legs = []
            };
            DriverLegs(info, (bones-1)/3, 65);
            if (test.TryGetProperty("narrow", out var narrow))
            {
                info.m_isQuadrupedNarrow = narrow.GetBoolean();
                info.m_sidewaysSampleWidth = 4;
                info.m_forwardAlignFraction = .35f;
                info.m_sidewaysAlignFraction = .7f;
                caster = new(() => scene);
            }
            driver = new(WrapperRig(bones, test), info, new FootAxes(Vector3.UnitY, Vector3.UnitX));
        }
        public SceneFootBinding Binding => new(driver, Cast);
        public void SetControllerFilter(uint word) => scene = scene with { ControllerFilter = word };
        public static SkyrimFootRegistry<LiveFeet> Connect(LiveFeet[] live, int first)
        {
            SkyrimFootRegistry<LiveFeet> registry = new((character, _) => character.scene);
            registry.Register(42, live);
            // These native slots were already allocated before the first movement.
            foreach (var i in new[] { first, 1-first }) live[i].caster = registry.Lookup(live[i]);
            return registry;
        }
        private JsonElement row;
        private int calls;

        public void Prepare(JsonElement source, SkyrimCollisionFilter? collision = null, AttachedStride? sweep = null)
        {
            row = source;
            calls = 0;
            visits.Clear();
            shared = sweep;
            if (shared != null)
                scene = shared.Scene;
            else if (caster != null)
                scene = RayScene(row.GetProperty("scene"), (id, segment) => visits.Add((id, segment))) with
                    { CollisionFilter = collision };
            Words.Set(Words.IndexOf("gain"), row.GetProperty("gain").GetSingle());
        }

        private FootRayHit? Cast(FootRay ray)
        {
            if (caster != null)
            {
                if (shared != null) shared.Visit = (id, segment) => visits.Add((id, segment));
                return TraceCast(caster, ray, visits);
            }
            static Vector3 V(JsonElement v) => new(v.Deserialize<float[]>()!);
            var args = row.GetProperty("calls")[calls];
            if (ray.Filter != args[2].GetUInt32() || ray.From != V(args[0]) || ray.To != V(args[1]))
                throw new InvalidDataException($"Live driver ray {calls}: {ray} vs {args}.");
            var hit = row.GetProperty("hits")[calls++];
            return hit.ValueKind == JsonValueKind.Null ? null : new(hit[0].GetSingle(), V(hit[1]));
        }

        public void Verify(ManagerFrame frame, int index, int i, Action<string, double, double, double> check)
        {
            var p = frame.Publications[i];
            void Track(FootControlTrack? track, JsonElement expected)
            {
                if ((track?.Fraction ?? 0) != expected[0].GetSingle() ||
                    expected[1].ValueKind != JsonValueKind.Null &&
                    !track!.Gains.SequenceEqual(expected[1].Deserialize<float[]>()!))
                    throw new InvalidDataException($"Track 11 {index}:{i} {JsonSerializer.Serialize(track)} vs {expected}.");
                check("BCCD60 live foot track", track?.Fraction ?? 0, expected[0].GetSingle(), 0);
            }
            void Feedback(ReadOnlySpan<LegFeedback> legs, string field)
            {
                var values = row.GetProperty(field);
                if (legs.Length != driver.Feedback.Length) throw new InvalidDataException("Wrong live leg count.");
                for (int j = 0; j < legs.Length; j++)
                {
                    var v = legs.Length == 1 ? values : values[j];
                    if (caster != null)
                    {
                        var point = row.GetProperty(field == "feedback" ? "points" : "writerPoints")[j];
                        if (legs[j].GroundPosition != new Vector4(new Vector3(point.Deserialize<float[]>()!), 0))
                            throw new InvalidDataException($"Live {field} {index}:{i}:{j}: {legs[j]} vs {point}.");
                    }
                    check("B27910 live feedback", legs[j].VerticalError, v[0].GetSingle(), 0);
                    check("B27910 live feedback", legs[j].Hit ? 1 : 0, v[1].GetInt32(), 0);
                    check("B27910 live feedback", legs[j].Planted ? 1 : 0, v[2].GetInt32(), 0);
                }
            }
            Track(p.BufferedFoot, row.GetProperty("buffer"));
            if (row.TryGetProperty("input", out var input))
            {
                Track(p.DriverInput, input);
                if (p.DriverInput == null || (p.Output?.Interpolated ?? false) != row.GetProperty("interpolated").GetBoolean() ||
                    (p.FootResult != null) != (input[0].GetSingle() > 0) ||
                    (p.FootResult?.World ?? p.Feet?.World) != Read(row.GetProperty("world")))
                    throw new InvalidDataException($"Live driver world {index}:{i} {p.FootResult} vs {row}.");
            }
            else if (p.DriverInput != null || p.FootResult != null) throw new InvalidDataException("Unexpected solve.");
            var writers = frame.Updates[i]?.FootWriters ?? [];
            if (row.TryGetProperty("writer", out var writer))
            {
                var sample = writers.Single();
                if (sample.Generator != $"feet{writer.GetInt32()}") throw new InvalidDataException("Wrong foot writer.");
                Feedback(sample.Legs, "copied");
            }
            else if (writers.Length != 0) throw new InvalidDataException("Unexpected foot writer.");
            Feedback(driver.Feedback.Span, "feedback");
            check("AD2300 live solve", driver.Error, row.GetProperty("error").GetSingle(), 0);
            if (caster != null)
            {
                VerifyCasts(visits, row.GetProperty("calls"), index);
                var normals = row.GetProperty("normals");
                for (int j = 0; j < driver.Normals.Length; j++)
                    if (driver.Normals[j] != new Vector3(normals[j].Deserialize<float[]>()!))
                        throw new InvalidDataException($"Live normal {index}:{i}:{j}: {driver.Normals[j]} vs {normals[j]}.");
                if (driver.ErrorTranslation != new Vector3(row.GetProperty("translation").Deserialize<float[]>()!))
                    throw new InvalidDataException($"Live error translation {index}:{i}: {driver.ErrorTranslation}.");
                string group = shared != null ? "54AC90 solid feedback" : row.GetProperty("scene").TryGetProperty("boxes", out _)
                    ? "54AC90 live boxes" : "54AC90 live quadruped";
                check(group, caster.AnyHit ? 1 : 0, row.GetProperty("latched").GetInt32(), 0);
            }
            else check("AD2300 live solve", calls, row.GetProperty("calls").GetArrayLength(), 0);
        }
    }

    private static void WrapperChildren(ManagerFrame frame, GraphBinding[] bindings, JsonElement row, int index,
        Action<string, double, double, double> check)
    {
        var deliveries = frame.Updates.SelectMany((u, slot) => (u?.After ?? []).Where(e => e.Child.HasValue)
            .Select(e => (slot, e.EventId)));
        var expected = row.GetProperty("childEvents");
        if (!deliveries.SequenceEqual(expected.EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetInt32()))))
            throw new InvalidDataException($"Wrapper child events {index}: {string.Join(",", deliveries)} vs {expected}.");
        for (int i = 0; i < bindings.Length; i++)
        {
            var child = bindings[i].Player.Nested;
            var source = bindings.Length == 1 ? row.GetProperty("child") : row.GetProperty("children")[i];
            if (child == null && source.ValueKind == JsonValueKind.Null) continue;
            if (child == null || source.ValueKind == JsonValueKind.Null || child.Id != source[0].GetInt32() ||
                !child.Ages.SequenceEqual(source[2].Deserialize<float[]>()!))
                throw new InvalidDataException($"Wrapper child {index}:{i} {child} vs {source}.");
            check(bindings.Length == 1 ? "BCEDB0 nested time" : "BC0C90 nested time",
                child.TimeInState, source[1].GetSingle(), 0);
        }
    }

    private static void ManagerCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            var words = test.TryGetProperty("actions", out var actions) ? ActionWords(actions) : null;
            bool fading = test.TryGetProperty("fade", out var fade);
            if (fading && fade.GetProperty("bound").GetBoolean())
                words = Enumerable.Range(0, 2).Select(_ => WrapperWords(fade)).ToArray();
            bool movement = test.TryGetProperty("movt", out _);
            bool tagged = test.TryGetProperty("tags", out _);
            if (movement)
                words = test.GetProperty("exposed").EnumerateArray().Select(e =>
                    Variables.Of(new hkbBehaviorGraph
                    {
                        m_data = new() { m_stringData = new() { m_variableNames = [e.GetBoolean() ? "iState" : "Other"] } }
                    })).ToArray();
            bool partial = test.TryGetProperty("bones", out var bones);
            var live = test.TryGetProperty("writers", out _) ? new LiveFeet[] { new(test), new(test) } : null;
            var bindings = test.GetProperty("limits").EnumerateArray().Select((limit, i) =>
                new GraphBinding(WrapperPlayer(false, .35f, test, i, live?[i].Words ?? words?[i], fading ? fade : null),
                    EventNames(test, i, limit.GetInt32()))
                {
                    SceneFeet = live?[i].Binding,
                    BoneLevels = partial ? [new(300*300, 3), new(675*675, 2, false)] : [],
                    MovementNames = movement ? MovementNames(test, i) : []
                }).ToArray();
            GraphManager manager = new(bindings) { MovementTypes = movement ? MovementTypes(test) : null };
            var locals = new BoneTransform[bindings.Length];
            var slots = bindings.Select(_ => new BoneTransform[partial ? bones.GetInt32() : 1]).ToArray();
            var solvers = new bool[bindings.Length];
            void Pending(JsonElement source) => CheckPending(bindings, source, index);
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (live != null)
                    for (int j = 0; j < live.Length; j++) live[j].Prepare(row.GetProperty("feet").GetProperty("drivers")[j]);
                if (manager.MovementTypes is { } types)
                {
                    var m = row.GetProperty("movt");
                    types.Input = MovementInput(m);
                    for (int j = 0; j < bindings.Length; j++)
                        if (tagged)
                            check("BCF2A6 state tags", words![j].Word(0), m.GetProperty("states")[j].GetInt32(), 0);
                        else words![j].Set(0, m.GetProperty("states")[j].GetInt32());
                }
                else if (row.TryGetProperty("rates", out var rates))
                {
                    for (int i = 0; i < bindings.Length; i++)
                        for (int j = 0; j < words![i].Count; j++) words[i].Set(j, rates[i][j].GetSingle());
                }
                else if (words != null) CheckActions(actions, row.GetProperty("action"), manager, words, Pending, check);
                if (row.TryGetProperty("calls", out var calls))
                    foreach (var call in calls.EnumerateArray())
                    {
                        int count = manager.Notify(call.GetProperty("name").GetString()!);
                        check("BC0C90 accepted", count, call.GetProperty("accepted").GetInt32(), 0);
                        Pending(call);
                    }
                var result = manager.Step(row.GetProperty("selected").GetInt32(), ManagerInput(row, 0), ManagerInput(row, 1));
                if (row.TryGetProperty("children", out _)) WrapperChildren(result, bindings, row, index, check);
                if (fading)
                {
                    var steps = result.Updates.SelectMany((u, slot) => (u?.ClipUpdates ?? [])
                        .Select(c => (slot, int.Parse(c.Clip), c.Delta)));
                    if (!steps.SequenceEqual(row.GetProperty("steps").EnumerateArray().Select(c =>
                            (c[0].GetInt32(), c[1].GetInt32(), c[2].GetSingle()))))
                        throw new InvalidDataException($"Manager clips {index}: {string.Join(",", steps)} vs {row.GetProperty("steps")}.");
                    for (int j = 0; j < bindings.Length; j++)
                    {
                        var ages = bindings[j].Player.Runtime.ActiveAges;
                        var expectedAges = row.GetProperty("ages")[j];
                        if (!ages.SequenceEqual(expectedAges.Deserialize<float[]>()!))
                            throw new InvalidDataException($"Manager effects {index}:{j}: {string.Join(",", ages)} vs {expectedAges}.");
                        check(fade.TryGetProperty("pairs", out _) ? "BC0C90 synchronized pairs" : "BC0C90 live fades",
                            ages.Count(), expectedAges.GetArrayLength(), 0);
                    }
                }
                if (manager.MovementTypes != null)
                    CheckMovementTypes(row.GetProperty("movt"), manager.MovementTypes.Current, result.MovementVisits, check);
                if (tagged)
                {
                    var m = row.GetProperty("movt");
                    var writes = result.Updates.SelectMany((u, j) => (u?.MachineWrites ?? []).Select(w => (j, w.Value)));
                    if (!writes.SequenceEqual(m.GetProperty("writes").EnumerateArray().Select(w =>
                            (w[0].GetInt32(), w[1].GetInt32()))))
                        throw new InvalidDataException($"Movement tag timing at {index}: {m}.");
                    for (int j = 0; j < bindings.Length; j++)
                        check("BCF2A6 state tags", words![j].Word(0), m.GetProperty("after")[j].GetInt32(), 0);
                }
                if (row.TryGetProperty("pending", out _)) Pending(row);
                var batches = result.Updates.SelectMany(u => u?.WrapperPasses ?? []).ToArray();
                var expected = row.GetProperty("passes");
                if (!result.Publications.Where(p => p.Update.HasValue).Select(p => p.Update!.Value)
                    .SequenceEqual(row.GetProperty("updates").Deserialize<float[]>()!) ||
                    batches.Length != expected.GetArrayLength() ||
                    batches.Where((b, j) => !b.Select(e => e.EventId).SequenceEqual(expected[j].Deserialize<int[]>()!)).Any())
                    throw new InvalidDataException($"Manager pump {index}: {expected}.");
                var sent = row.GetProperty("sent").EnumerateArray()
                    .Select(e => new AnimationDelivery(e[0].GetInt32(), e[1].GetString()!, e[2].GetString()!)).ToArray();
                if (!result.Deliveries.SequenceEqual(sent))
                    throw new InvalidDataException($"Manager exports {index}: {JsonSerializer.Serialize(result.Deliveries)} vs {row.GetProperty("sent")}.");
                for (int j = 0; j < sent.Length; j++)
                    check("BCF360 delivery", result.Deliveries[j].Recipient, sent[j].Recipient, 0);
                for (int i = 0; i < bindings.Length; i++)
                {
                    var p = result.Publications[i].Output ?? throw new InvalidDataException("Missing manager publication.");
                    if (live != null) live[i].Verify(result, index, i, check);
                    else if (row.TryGetProperty("feet", out var feet))
                    {
                        var driver = feet.GetProperty("drivers")[i];
                        var pass = result.Publications[i].Feet!.Value;
                        solvers[i] |= driver.TryGetProperty("seed", out _);
                        bool released = pass.Reset && solvers[i];
                        if (released) solvers[i] = false;
                        if (pass.Flag != driver.GetProperty("flag").GetBoolean() ||
                            pass.TimedDelta.HasValue != driver.TryGetProperty("timed", out _) ||
                            (pass.Reset ? "reset" : "process") != driver.GetProperty("pass").GetString() ||
                            released != driver.TryGetProperty("released", out _) ||
                            solvers[i] != driver.GetProperty("active").GetBoolean() ||
                            pass.World is { } world && (world != Read(driver.GetProperty("world")) ||
                                p.Pose.Local.Length != driver.GetProperty("bones").GetInt32()))
                            throw new InvalidDataException($"Foot dispatch {index}:{i} {pass} vs {driver}.");
                        check("BCF2FF foot driver", pass.Reset ? 0 : pass.TimedDelta!.Value,
                            driver.GetProperty("delta").GetSingle(), 0);
                    }
                    bool embedded = row.TryGetProperty("roots", out var roots);
                    if (embedded)
                    {
                        void Root(BoneTransform value, int track)
                        {
                            var expected = roots[i][track];
                            if (value != Read(expected))
                                throw new InvalidDataException($"Manager tracks {index}:{i}:{track}: {value} vs {Read(expected)}.");
                            var t = value.Translation;
                            var q = value.Rotation;
                            var s = value.Scale;
                            float[] fields = [t.X, t.Y, t.Z, q.X, q.Y, q.Z, q.W, s.X, s.Y, s.Z];
                            for (int j = 0; j < fields.Length; j++)
                                check("AE8881 manager roots", fields[j], expected[j < 3 ? j : j+1].GetSingle(), 0);
                        }
                        var buffered = result.Publications[i].BufferedRoot;
                        Root(buffered.World, 0);
                        Root(buffered.Extracted, 1);
                    }
                    if (row.TryGetProperty("counts", out var counts))
                        check("BCC855 published locals", p.Pose.Local.Length, counts[i].GetInt32(), 0);
                    if (partial)
                    {
                        var publication = result.Publications[i];
                        check("BCF20F manager LOD", publication.Requested, row.GetProperty("requested")[i].GetInt32(), 0);
                        var buffer = publication.BufferedLocals.Span;
                        check("BCF20F manager LOD", buffer.Length, row.GetProperty("bufferCounts")[i].GetInt32(), 0);
                        for (int j = 0; j < buffer.Length; j++)
                            if (buffer[j] != Read(row.GetProperty("bufferLocals")[i][j]))
                                throw new InvalidDataException($"Manager buffer {index}:{i}:{j}: {buffer[j]} vs {row.GetProperty("bufferLocals")[i][j]}.");
                        p.Pose.Local.CopyTo(slots[i], 0);
                        for (int j = 0; j < slots[i].Length; j++)
                            if (slots[i][j] != Read(row.GetProperty("locals")[i][j]))
                                throw new InvalidDataException($"Manager scene slot {index}:{i}:{j}: {slots[i][j]} vs {row.GetProperty("locals")[i][j]}.");
                    }
                    if (p.Pose.Local.Length != 0) locals[i] = p.Pose.Local[0];
                    if (bindings[i].Player.Runtime.Current.m_stateId != row.GetProperty("states")[i].GetInt32() ||
                        locals[i] != Read(row.GetProperty("poses")[i]) || p.World.Character != Read(row.GetProperty("worlds")[i]))
                        throw new InvalidDataException($"Manager pose {index}:{i}: {locals[i]}, {p.World.Character} vs {row}.");
                    var d = p.World.Event;
                    float[] delta = [d.M11, d.M21, d.M31, d.M12, d.M22, d.M32, d.M13, d.M23, d.M33, d.M41, d.M42, d.M43];
                    for (int j = 0; j < delta.Length; j++) check(embedded ? "BC0999 embedded" : "BC0999 transform",
                        delta[j], row.GetProperty("events")[i][j].GetSingle(), 0);
                }
                index++;
            }
        }
    }

    private static Variables WrapperWords(JsonElement fade)
    {
        int first = fade.TryGetProperty("pairs", out _) ? 2 : 0;
        return Variables.Of(Enumerable.Range(0, first+4).Select(j => ($"v{j}", j < first ? .5f : 1f)).ToArray());
    }

    private static void PumpCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var test in cases.EnumerateArray())
        {
            bool cycle = test.GetProperty("cycle").GetBoolean();
            float trigger = test.GetProperty("trigger").GetSingle();
            bool fading = test.TryGetProperty("fade", out var fade);
            var words = fading && fade.GetProperty("bound").GetBoolean() ? WrapperWords(fade) : Variables.Empty;
            var player = WrapperPlayer(cycle, trigger, variables: words, fade: fading ? fade : null);
            GraphBinding binding = new(player, []);
            GraphManager manager = new(binding);
            GraphFrame frame = new(test.GetProperty("dt").GetSingle(), new Vector3(test.GetProperty("distance").GetSingle(), 0, 0), 80);
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                for (int j = 0; j < words.Count; j++) words.Set(j, row.GetProperty("rates")[j].GetSingle());
                void Scan(JsonElement scan)
                {
                    float deadline = player.Deadline();
                    if (deadline != scan[0].GetSingle() || !player.ActiveHorizons.Select(c =>
                            (int.Parse(c.Clip), c.Horizon.Local, c.Horizon.Speed)).SequenceEqual(scan[1].EnumerateArray()
                            .Select(c => (c[0].GetInt32(), c[1].GetSingle(), c[2].GetSingle()))))
                        throw new InvalidDataException($"Wrapper deadline {index}: {deadline} vs {scan}.");
                }
                if (fading) Scan(row.GetProperty("horizon"));
                var result = manager.Step(0, new GraphInput(frame with { Force = row.GetProperty("force").GetBoolean() },
                    row.TryGetProperty("input", out var input) ? Read(input) : null));
                var p = result.Publications[0];
                var update = result.Updates[0];
                if (row.TryGetProperty("after", out var after))
                {
                    Scan(after);
                    if (update?.Pose.Clocks.Any(c => !double.IsFinite(c.Rate)) == true)
                        throw new InvalidDataException($"Nonfinite wrapper rate {index}.");
                    if (row.TryGetProperty("child", out _)) WrapperChildren(result, [binding], row, index, check);
                    else check("BCEDB0 synchronized pairs", player.ActiveClocks.Count(), after[1].GetArrayLength(), 0);
                }
                var steps = row.GetProperty("updates");
                var batches = row.GetProperty("passes");
                if (steps.GetArrayLength() != (update == null ? 0 : 1) ||
                    (update != null && steps[0].GetSingle() != p.Update) ||
                    player.Runtime.Current.m_stateId != row.GetProperty("state").GetInt32() ||
                    player.ActiveClocks.First().Local != row.GetProperty("local").GetSingle() ||
                    !(update?.ClipUpdates ?? []).Select(u => int.Parse(u.Clip)).SequenceEqual(row.GetProperty("steps").Deserialize<int[]>()!) ||
                    !(update?.DiscardedEvents ?? []).Select(e => e.EventId).SequenceEqual(row.GetProperty("discarded").Deserialize<int[]>()!) ||
                    (update?.WrapperPasses.Length ?? 0) != batches.GetArrayLength())
                    throw new InvalidDataException($"Wrapper update {index}: {row}.");
                for (int j = 0; j < batches.GetArrayLength(); j++)
                {
                    var ids = update!.WrapperPasses[j].Select(e => e.EventId).ToArray();
                    if (!ids.SequenceEqual(batches[j].Deserialize<int[]>()!))
                        throw new InvalidDataException($"Wrapper pass {index}:{j}: {string.Join(",", ids)} vs {batches[j]}.");
                    for (int k = 0; k < ids.Length; k++) check("BCCF52 delivery", ids[k], batches[j][k].GetInt32(), 0);
                }
                var actual = p.Output!.Pose.Local[0];
                var expected = Read(row.GetProperty("pose"));
                if (fading)
                {
                    var buffer = p.BufferedLocals.Span[0];
                    if (buffer != Read(row.GetProperty("buffer")) ||
                        !(update?.ClipUpdates ?? []).Select(u => u.Delta).SequenceEqual(row.GetProperty("deltas").Deserialize<float[]>()!) ||
                        !player.Runtime.ActiveAges.SequenceEqual(row.GetProperty("ages").Deserialize<float[]>()!))
                        throw new InvalidDataException($"Wrapper fade {index}: {buffer}, {string.Join(",", player.Runtime.ActiveAges)} vs {row}.");
                    check("BCEDB0 fading wrapper", actual.Translation.X, expected.Translation.X, 0);
                    if (row.TryGetProperty("roots", out var roots))
                    {
                        var (world, delta) = p.BufferedRoot;
                        if (world != Read(roots[0]) || delta != Read(roots[1]) || p.Output.World.Character != Read(row.GetProperty("world")))
                            throw new InvalidDataException($"Wrapper roots {index}: {world}, {delta}, {p.Output.World.Character} vs {row}.");
                        var d = p.Output.World.Event;
                        float[] fields = [d.M11, d.M21, d.M31, d.M12, d.M22, d.M32, d.M13, d.M23, d.M33, d.M41, d.M42, d.M43];
                        if (!fields.SequenceEqual(row.GetProperty("event").Deserialize<float[]>()!))
                            throw new InvalidDataException($"Wrapper event {index}: {string.Join(",", fields)} vs {row}.");
                        check("AED200 fading roots", world.Translation.X, Read(roots[0]).Translation.X, 0);
                    }
                }
                if (expected != actual) throw new InvalidDataException($"Wrapper local {index}: {actual} vs {expected}.");
                check("BCF480 live pose", actual.Translation.X, expected.Translation.X, 0);
                index++;
            }
        }
    }

    private static SceneLocal[] InitialScene() => Enumerable.Range(0, 4)
        .Select(i => new SceneLocal(Matrix4x4.CreateTranslation(i, 0, -i), .5f+i)).ToArray();

    private static void CheckScene(SceneLocal[] nodes, JsonElement row, int index, string group,
        Action<string, double, double, double> check)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            var d = nodes[i].Rigid;
            float[] values = [d.M11, d.M21, d.M31, d.M12, d.M22, d.M32, d.M13, d.M23, d.M33,
                d.M41, d.M42, d.M43, nodes[i].Scale];
            var expected = row.GetProperty("scene")[i].Deserialize<float[]>()!;
            if (!values.SequenceEqual(expected))
                throw new InvalidDataException($"{group} {index}:{i}: {string.Join(",", values)} vs {string.Join(",", expected)}.");
            for (int j = 0; j < values.Length; j++) check(group, values[j], expected[j], 0);
        }
    }

    private static SceneLocal ReadNode(JsonElement entry)
    {
        var a = entry.Deserialize<float[]>()!;
        return new(new(a[0], a[3], a[6], 0, a[1], a[4], a[7], 0, a[2], a[5], a[8], 0,
            a[9], a[10], a[11], 1), a.Length == 12 ? 1 : a[12]);
    }

    private static void SceneImportCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var locals = row.GetProperty("initial").EnumerateArray().Select(Read).ToArray();
            var character = Read(row.GetProperty("character"));
            var root = row.GetProperty("root");
            if (row.GetProperty("present").GetBoolean())
                character = SceneBones.Import(locals, row.GetProperty("targets").Deserialize<int[]>()!,
                    row.GetProperty("scene").EnumerateArray().Select(ReadNode).ToArray(), character,
                    root.ValueKind == JsonValueKind.Null ? null : ReadNode(root));
            for (int i = 0; i < locals.Length; i++)
            {
                var expected = Read(row.GetProperty("locals")[i]);
                if (locals[i] != expected)
                    throw new InvalidDataException($"Scene import {index}:{i}: {locals[i]} vs {expected}.");
                check("BD02F0 local import", locals[i].Rotation.W, expected.Rotation.W, 0);
            }
            if (character != Read(row.GetProperty("world")))
                throw new InvalidDataException($"Character import {index}: {character} vs {row.GetProperty("world")}.");
            var exported = SceneBones.Export(character);
            var output = ReadNode(row.GetProperty("exported"));
            if (exported != output)
                throw new InvalidDataException($"Character export {index}: {exported} vs {output}.");
            check("BD3000 character export", exported.Scale, output.Scale, 0);
            index++;
        }
    }

    private static void SceneCases(JsonElement cases, Action<string, double, double, double> check)
    {
        var scene = InitialScene();
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var locals = row.GetProperty("locals").EnumerateArray().Select(Read).ToArray();
            SceneBones.Write(locals, row.GetProperty("targets").Deserialize<int[]>()!, scene, row.GetProperty("request").GetInt32());
            CheckScene(scene, row, index++, "BDFA20 scene slots", check);
        }
    }

    private static void CadenceCases(JsonElement cases, Action<string, double, double, double> check)
    {
        GraphCadence? graph = null;
        SceneLocal[] scene = [];
        var locals = new BoneTransform[7];
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.GetProperty("start").GetBoolean())
            {
                graph = new(BoneTransform.Identity, 7, new(300*300, 5), new(675*675, 2));
                scene = InitialScene();
                Array.Clear(locals);
            }
            void Match(string group, float actual, float expected)
            {
                if (actual != expected)
                    throw new InvalidDataException($"{index} {group}: {actual} vs {expected}");
                check(group, actual, expected, 0);
            }
            bool Flag(string key) => row.GetProperty(key).GetBoolean();
            float Get(string key) => row.GetProperty(key).GetSingle();
            var eye = row.GetProperty("position").Deserialize<float[]>();
            GraphFrame frame = new(Get("dt"), eye == null ? null : new Vector3(eye), Get("radius"), Get("scale"),
                row.GetProperty("limit").GetInt32(), Flag("force"), Flag("allow"), Flag("distance"), Flag("disabled"),
                row.TryGetProperty("root", out var root) && root.ValueKind == JsonValueKind.Array
                    ? new Vector3(root.Deserialize<float[]>()!) : null);
            int calls = 0;
            var p = graph!.Step(frame, ClipHorizon.Earliest(row.GetProperty("controls").EnumerateArray().Select(Horizon)),
                (dt, count) =>
                {
                    Match("BCF292 graph step", dt, row.GetProperty("updates")[calls++].GetSingle());
                    var a = row.GetProperty("sample").EnumerateArray().Select(Read).ToArray();
                    return new(a[0], a[1], a[2..]);
                });
            Match("BCF292 graph step", calls, row.GetProperty("updates").GetArrayLength());
            Match("BCF292 graph step", p.Update.HasValue ? 1 : 0, row.GetProperty("flags")[0].GetInt32());
            Match("BCF4F0 buffer", calls, row.GetProperty("flags")[1].GetInt32());
            Match("BCF4F0 buffer", p.Buffer, Get("buffer"));
            Match("BCC2C0 bones", p.Requested, Get("request"));
            Match("BCC2C0 bones", p.Output!.Pose.Local.Length, Get("count"));
            Match("BCF090 offsets", p.Offsets.X, row.GetProperty("offsets")[0].GetSingle());
            Match("BCF090 offsets", p.Offsets.Y, row.GetProperty("offsets")[1].GetSingle());
            Match("BCC95C weights", p.Output.Weights.X, row.GetProperty("weights")[0].GetSingle());
            Match("BCC95C weights", p.Output.Weights.Y, row.GetProperty("weights")[1].GetSingle());
            p.Output.Pose.Local.CopyTo(locals, 0);
            p.WriteScene(row.GetProperty("targets").Deserialize<int[]>()!, scene);
            CheckScene(scene, row, index, "BCF480 scene slots", check);
            if (p.Output.World.Character != Read(row.GetProperty("character")) ||
                !locals.SequenceEqual(row.GetProperty("locals").EnumerateArray().Select(Read)))
                throw new InvalidDataException($"Scheduled character mismatch at {index}.");
            var d = p.Output.World.Event;
            float[] delta = [d.M11, d.M21, d.M31, d.M12, d.M22, d.M32, d.M13, d.M23, d.M33, d.M41, d.M42, d.M43];
            for (int j = 0; j < delta.Length; j++) Match("BCF480 event", delta[j], row.GetProperty("event")[j].GetSingle());
            index++;
        }
    }

    private static void PublicationCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static GeneratorPose Pose(JsonElement row)
        {
            var a = row.EnumerateArray().Select(Read).ToArray();
            return new(a[0], a[1], a[2..]);
        }
        int index = 0;
        void Match(string group, JsonElement source, params float[] actual)
        {
            var expected = source.Deserialize<float[]>()!;
            if (!actual.SequenceEqual(expected))
                throw new InvalidDataException($"{index} {group}: [{string.Join(", ", actual)}] vs [{string.Join(", ", expected)}]");
            for (int i = 0; i < actual.Length; i++) check(group, actual[i], expected[i], 0);
        }
        void Transform(string group, JsonElement source, BoneTransform value)
        {
            // hkQsTransform's translation/scale W lanes are padding. AED786
            // loads (1,1,1,1) for a degenerate scale, unlike an authored unit scale.
            var expected = Read(source);
            if (value != expected)
                throw new InvalidDataException($"{index} {group}: {value} vs {expected}");
            var t = value.Translation - expected.Translation;
            var q = value.Rotation - expected.Rotation;
            var s = value.Scale - expected.Scale;
            foreach (float d in new[] { t.X, t.Y, t.Z, q.X, q.Y, q.Z, q.W, s.X, s.Y, s.Z })
                check(group, d, 0, 0);
        }
        BoneTransform character = default;
        Vector2 weights = default;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.GetProperty("start").GetBoolean())
            {
                character = BoneTransform.Identity;
                weights = new(.25f, .6f);
            }
            var enabled = row.GetProperty("enabled");
            var p = PosePublication.Publish(character, Pose(row.GetProperty("older")), Pose(row.GetProperty("newer")),
                new(row.GetProperty("offsets").Deserialize<float[]>()!), row.GetProperty("requested").GetInt32(),
                weights, enabled[0].GetBoolean(), enabled[1].GetBoolean());
            if (p.Interpolated != row.GetProperty("blended").GetBoolean())
                throw new InvalidDataException($"Publication path at {index}.");
            weights = p.Weights;
            Match("BCC95C weights", row.GetProperty("weights"), weights.X, weights.Y);
            if (p.Interpolated)
            {
                Transform("AED200 publication roots", row.GetProperty("roots")[0], p.Pose.World);
                Transform("AED200 publication roots", row.GetProperty("roots")[1], p.Pose.Extracted);
            }
            var local = row.GetProperty("local");
            for (int i = 0; i < local.GetArrayLength(); i++)
                Transform("BCC7E0 character locals", local[i], i < p.Pose.Local.Length ? p.Pose.Local[i] : default);
            character = p.World.Character;
            Transform("BCB640 character", row.GetProperty("character"), character);
            if (character.Scale != Vector3.One)
                check("BCB780 character scale", character.Scale.X, row.GetProperty("character")[8].GetSingle(), 0);
            var d = p.World.Event;
            Match("BDA400 transform event", row.GetProperty("event"), d.M11, d.M21, d.M31,
                d.M12, d.M22, d.M32, d.M13, d.M23, d.M33, d.M41, d.M42, d.M43);
            index++;
        }
    }

    private static void SelectionCases(JsonElement cases, Action<string, double, double, double> check)
    {
        string[] names = ["bIsSynced", "bSpeedSynced", "Speed"];
        VariableSpace words = new();
        ActorGraphWords? graph = null;
        SyncedResult last = default;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            bool Flag(string key) => row.GetProperty(key).GetBoolean();
            int Int(string key) => row.GetProperty(key).GetInt32();
            float[] Read(string key) => row.GetProperty(key).Deserialize<float[]>()!;
            var angles = new Vector3(Read("angles"));
            var tilt = new Vector2(Read("tilt"));
            var p = Read("previous");
            MovementCommand previous = new(new(p), p[6], new(p[3], p[4], p[5]));
            if (Flag("start"))
            {
                words = new();
                graph = new(words, Int("capacity"), Flag("enabled"));
            }
            else if (angles != last.Angles || tilt != last.Tilt || previous != last.Process)
                throw new InvalidDataException($"Discontinuous NPC at {index}.");
            int[] values = [Flag("sync") ? -2 : 0, Flag("speedSync") ? 256 : 0,
                BitConverter.SingleToInt32Bits(row.GetProperty("speed").GetSingle())];
            for (int j = 0; j < names.Length; j++)
                if ((Int("mask") & (1 << j)) != 0) words.Set(names[j], values[j]);
            int state = Int("state");
            NpcMovementState npc = new(state >> 14 & 15, state >> 18 & 7, state >> 21 & 15, state >> 25 & 7);
            SyncedMotion motion = new(new(-.5f, .25f, .75f), new(.125f, -.2f, .4f), Flag("pending"));
            List<float> observed = [];
            MovementCommand Mover(float speed)
            {
                observed.Add(speed);
                var c = Read("command");
                return new(new(c), c[3], new(c[4], c[5], c[6]));
            }
            var selection = NpcMovement.Step(row.GetProperty("dt").GetSingle(), angles, tilt, previous, motion,
                Flag("attached") ? graph : null, Flag("manager"), Int("scale") * .01f, Mover,
                npc, Flag("blocked"), Flag("veto"), Flag("bypass"), Flag("flag31"));
            last = selection.Output;
            int queries = selection.Route switch
            {
                MovementRoute.Bypass => 0,
                MovementRoute.Mover => selection.SpeedOverride.HasValue ? 3 : 2,
                _ => 1
            };
            if (!Enumerable.Range(0, queries).SequenceEqual(row.GetProperty("queries").Deserialize<int[]>()!) ||
                !graph!.CachedNames.SequenceEqual(row.GetProperty("cached").EnumerateArray().Select(j => names[j.GetInt32()])) ||
                (selection.SetControllerBit12 ? 4096 : 0) != Int("flags") || last.Next.TiltPending)
                throw new InvalidDataException($"Graph lookup/flags at {index}.");
            void Match(string group, string key, params float[] actual)
            {
                var expected = Read(key);
                if (!actual.SequenceEqual(expected))
                    throw new InvalidDataException($"{index} {key}: [{string.Join(", ", actual)}] vs [{string.Join(", ", expected)}]");
                for (int j = 0; j < actual.Length; j++) check(group, actual[j], expected[j], 0);
            }
            Match("67C631 speed before mover", "observed", observed.ToArray());
            var d = last.Process.Direction;
            var w = last.Process.AngularRate;
            Match("67C6E8 selected process", "process", d.X, d.Y, d.Z, w.X, w.Y, w.Z, last.Process.Speed);
            Match("67CE22 selected angles", "final", last.Angles.X, last.Angles.Y, last.Angles.Z);
            Match("67CE22 selected angles", "finalTilt", last.Tilt.X, last.Tilt.Y);
            var move = last.Displacement;
            Match("67D142 selected displacement", "displacement", move.X, move.Y, move.Z);
            index++;
        }
    }

    private static void ProcessListCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var row in cases.EnumerateArray())
        {
            bool Flag(string key) => row.GetProperty(key).GetBoolean();
            var actors = row.GetProperty("actors").EnumerateArray().Where(a => a.GetProperty("resolved").GetBoolean())
                .ToDictionary(a => a.GetProperty("key").GetUInt32(), a => new NpcJobActor(
                    a.GetProperty("flags").GetUInt32(), a.GetProperty("extra").GetUInt32(),
                    a.GetProperty("process").GetBoolean(), a.GetProperty("blocked").GetBoolean(),
                    a.GetProperty("root").GetBoolean(), a.GetProperty("parent").GetBoolean(),
                    a.GetProperty("cell").Deserialize<byte?>(), a.GetProperty("cellFlags").GetUInt32()));
            var ratio = row.GetProperty("ratio");
            NpcJobTimer timer = new(row.GetProperty("dt").GetSingle(), ratio[1].GetSingle(), ratio[0].GetSingle(),
                row.GetProperty("mode").GetInt32(), row.GetProperty("target").GetUInt32(),
                Flag("effect") ? new(Flag("disabled") ? 3 : 1, Flag("named"), Flag("linked"),
                    row.GetProperty("factor").GetSingle()) : null, row.GetProperty("fallback").GetSingle());
            var jobs = NpcJobPlan.Build(row.GetProperty("order").Deserialize<uint[]>()!, actors, timer,
                Flag("move"), Flag("animate"));
            int[] workers = [0x789320, 0x7898e0, 0x7899b0], calls = [0x67bbbb, 0x789954, 0x7899e9];
            var submitted = row.GetProperty("enqueued");
            var visits = row.GetProperty("visits");
            int next = 0;
            void Match(double a, double b) => check("77C950/7836E0 NPC jobs", a, b, 0);
            Match(jobs.Length, submitted.GetArrayLength());
            for (int i = 0; i < jobs.Length; i++)
            {
                var job = jobs[i];
                Match(workers[(int)job.Kind], submitted[i][0].GetInt32());
                Match(job.Handle, submitted[i][1].GetUInt32());
                if (job.Kind == NpcJobKind.Movement && job.Delta == null) continue;
                var visit = visits[next++];
                Match(calls[(int)job.Kind], visit[0].GetInt32());
                Match(job.Handle, visit[1].GetUInt32());
                Match(job.Delta ?? 0, visit[2].GetSingle());
            }
            Match(next, visits.GetArrayLength());
            if (!jobs.Where(j => j.Reset).Select(j => j.Handle).ToHashSet()
                .SetEquals(row.GetProperty("reset").Deserialize<uint[]>()!))
                throw new InvalidDataException("Movement process reset mismatch.");
        }
    }

    private static void FeedbackCases(JsonElement cases, Action<string, double, double, double> check)
    {
        NpcBody body = default;
        AttachedStride? sweep = null;
        LiveFeet[]? live = null;
        SkyrimFootRegistry<LiveFeet>? registry = null;
        SkyrimCollisionFilter? collision = null;
        BoneTransform[][] slots = [];
        List<int> heightReads = [];
        bool? FootHit()
        {
            bool? hit = registry!.PreserveZ(42);
            heightReads.Add(hit == true ? 1 : 0);
            return hit;
        }
        uint controller = 0;
        ReadOnlyMemory<float> flat = new float[4*17*17];
        string[] names = ["Speed", "Pitch", "Roll", "Direction", "TurnDelta", "PitchDelta"];
        string[] prefix = [.. names, "bIsSynced", "bSpeedSynced"];
        BoneTransform[] locals = [];
        GraphBinding[] bindings = [];
        JsonElement actions = default;
        GraphManager manager = null!;
        ActorChannels channels = null!;
        ActorGraphWords getter = null!;
        Variables[] words = [];
        VariableSpace attached = null!;
        SyncedResult last = default;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var f = row.GetProperty("feedback");
            bool Flag(string key) => f.GetProperty(key).GetBoolean();
            float[] Read(string key) => row.GetProperty(key).Deserialize<float[]>()!;
            var angles = new Vector3(Read("angles"));
            var tilt = new Vector2(Read("tilt"));
            var p = Read("previous");
            MovementCommand previous = new(new(p), p[6], new(p[3], p[4], p[5]));
            var a = Read("before");
            bool scheduled = row.TryGetProperty("pendingTilt", out var pendingTilt);
            SyncedMotion motion = new(new(a), new(a[3], a[4], a[5]), scheduled && pendingTilt.GetBoolean());
            float scale = f.GetProperty("scale").GetInt32() * .01f;
            if (row.GetProperty("start").GetBoolean())
            {
                bool prepared = row.TryGetProperty("profile", out var profile);
                bool feet = row.TryGetProperty("bones", out var bones);
                locals = new BoneTransform[2];
                words = row.TryGetProperty("actions", out actions) ?
                    ActionWords(actions, feet ? [.. prefix, "iState", "bDisableInterp", "gain"] :
                        prepared ? [.. prefix, "iState", "bDisableInterp"] : prefix) :
                    Enumerable.Range(0, 2).Select(_ => Variables.Of(prefix.Select(n => (n, 0f)).ToArray())).ToArray();
                int first = row.GetProperty("attached").GetInt32();
                attached = words[first].Space;
                live = feet ? words.Select(v => new LiveFeet(row, v)).ToArray() : null;
                registry = live == null ? null : LiveFeet.Connect(live, first);
                sweep = null;
                collision = feet && row.GetProperty("physics").TryGetProperty("geometry", out _) ? new() : null;
                if (feet && row.GetProperty("physics").TryGetProperty("attached", out var spec))
                {
                    sweep = new(spec, StrideProxy(row.GetProperty("physics")));
                    collision = sweep.Scene.CollisionFilter;
                }
                if (feet) slots = words.Select(_ => new BoneTransform[bones.GetInt32()]).ToArray();
                getter = new(attached, f.GetProperty("capacity").GetInt32());
                bindings = words.Select((v, i) => new GraphBinding(WrapperPlayer(false, .35f, row, i, v),
                    EventNames(row, i, 100))
                {
                    MovementNames = prepared ? MovementNames(profile, i) : [],
                    SceneFeet = live?[i].Binding,
                    BoneLevels = feet ? [new(300*300, 3), new(675*675, 2, false)] : []
                }).ToArray();
                manager = new(bindings) { MovementTypes = prepared ? MovementTypes(profile) : null };
                channels = new(scale, registered: names);
            }
            else if (angles != last.Angles || tilt != last.Tilt || previous != last.Process || motion != last.Next)
                throw new InvalidDataException($"Discontinuous actor feedback at {index}.");
            int state = row.GetProperty("state").GetInt32();
            NpcMovementState npc = new(state >> 14 & 15, state >> 18 & 7, state >> 21 & 15, state >> 25 & 7);
            bool noSim = row.GetProperty("noSim").GetBoolean(), blocked = row.GetProperty("blocked").GetBoolean();
            bool force = manager.MovementTypes == null && Flag("force");
            float dt = row.GetProperty("dt").GetSingle();
            attached.Set("bIsSynced", Flag("active") ? 1 : 0);
            attached.Set("bSpeedSynced", Flag("speedSync") ? 1 : 0);
            ActorChannelInput input = new(previous, 0, dt, Freeze: Flag("frozen"));
            int source = row.GetProperty("selected").GetInt32();
            GraphInput[] inputs = [ManagerInput(row, 0, force), ManagerInput(row, 1, force)];
            if (live != null && row.TryGetProperty("feet", out var drivers))
                for (int i = 0; i < live.Length; i++) live[i].Prepare(drivers.GetProperty("drivers")[i], collision, sweep);
            ActorGraphFrame? result = null;
            List<float> observed = [];
            MovementCommand Mover(float speed)
            {
                observed.Add(speed);
                var c = f.GetProperty("command").Deserialize<float[]>()!;
                return new(new(c), c[3], new(c[4], c[5], c[6]));
            }
            NpcJobFrame? job = null;
            bool ordinary = row.TryGetProperty("post", out var post);
            NpcJobFlags postFlags = default;
            NpcJobState after = default;
            MovementSelection? ordinaryMove = null;
            int direct = 0;
            int mask = row.GetProperty("sources").GetInt32();
            bool[] sources = [(mask & 1) != 0, (mask & 2) != 0];
            bool veto = row.GetProperty("veto").GetBoolean();
            if (row.TryGetProperty("action", out var action))
            {
                void Tags(JsonElement expected)
                {
                    for (int i = 0; i < words.Length; i++)
                        check("2FDEB0 NPC feedback", words[i].Space.Word("iState"), expected[i].GetInt32(), 0);
                }
                CheckActions(actions, action, manager, words, call =>
                {
                    CheckPending(bindings, call, index);
                    if (call.TryGetProperty("tags", out var tags)) Tags(tags);
                }, check,
                    (queue, actor, compare) =>
                    {
                        actor = actor with { State = npc, Manager = Flag("available") ? manager : null };
                        if (manager.MovementTypes is not { } types)
                        {
                            result = manager.StepNpc(Flag("enabled"), actor, queue, channels, input, source, inputs, delivered: compare);
                            return;
                        }
                        var m = row.GetProperty("movt");
                        Tags(m.GetProperty("states"));
                        var u = f.GetProperty("update");
                        scale = NpcMovement.ActorScale(f.GetProperty("scale").GetUInt16(), u.GetProperty("height").GetSingle(),
                            actor.IsFemale, actor.Male == null ? null : new Vector2(u.GetProperty("race").Deserialize<float[]>()!));
                        types.Input = MovementInput(m) with { Scale = scale };
                        for (int i = 0; i < words.Length; i++)
                            words[i].Space.Set("bDisableInterp", u.GetProperty("disable")[i].GetBoolean() ? 1 : 0);
                        ActorUpdateInput policy = new(u.GetProperty("flags").GetUInt32(), false, 0, false,
                            true, u.GetProperty("distant").GetBoolean(), false, null, false, false,
                            u.GetProperty("jobs").GetBoolean(), u.GetProperty("predict").GetBoolean());
                        NpcGraphUpdate? ordinaryAnimation = null;
                        if (ordinary)
                        {
                            NpcJobActor entry = new(0, 2, true, blocked, true, true, 7, 0);
                            var plan = NpcJobPlan.Build([42], new Dictionary<uint, NpcJobActor> { [42] = entry }, new(dt));
                            var current = new NpcJobState(angles, tilt, previous, motion);
                            NpcJobFlags initial = new(policy.Flags, post.GetProperty("initial").GetUInt32());
                            bool global = post.GetProperty("globalFlag").GetBoolean();
                            void Run(NpcJob job)
                            {
                                if (job.Kind == NpcJobKind.Animation)
                                {
                                    if (sweep != null)
                                        for (int i = 0; i < inputs.Length; i++)
                                        {
                                            var character = manager.Character(i) with { Translation = body.Actor.Position };
                                            if (character != inputs[i].Character)
                                                throw new InvalidDataException($"Character placement {index}:{i}.");
                                            inputs[i] = inputs[i] with { Character = character };
                                        }
                                    if (inputs.Any(s => s.Frame.Delta != job.Delta))
                                        throw new InvalidDataException("Animation delta mismatch.");
                                    (ordinaryAnimation, after) = current.Animate(scale, manager, actor,
                                        policy with { Flags = postFlags.Actor }, queue, channels, input, source, inputs,
                                        sources, noSim, blocked, delivered: compare);
                                    return;
                                }
                                if (!row.TryGetProperty("physics", out var physics))
                                {
                                    if (job.Delta is { } move)
                                        (ordinaryMove, current) = current.Move(move, scale, getter, Mover, actor, blocked, veto);
                                    postFlags = initial.AfterMovement(ordinaryMove, policy.SceneFlag20, global);
                                    return;
                                }
                                if (row.GetProperty("start").GetBoolean())
                                {
                                    body = new(StrideProxy(physics), new(default, -500, 100)
                                    {
                                        FootHit = registry == null ? null : FootHit
                                    });
                                    controller = physics.GetProperty("flags").GetUInt32();
                                }
                                if (controller != initial.Controller) throw new InvalidDataException($"Controller carry at {index}.");
                                if (collision != null)
                                    check("10CA8EB shared filter", collision.Layers[43] ==
                                        physics.GetProperty("layer43").GetUInt64() ? 1 : 0, 1, 0);
                                var (scene, verify) = StrideScene(physics, collision, sweep, check);
                                var height = physics.GetProperty("jump");
                                var request = height.ValueKind == JsonValueKind.Number ?
                                    CharacterJump.FromMovementMessage(height.GetSingle(), true, false) : null;
                                ExteriorTerrain? terrain = physics.TryGetProperty("land", out var land)
                                    ? new((x, y) => x is -1 or 0 && y is -1 or 0
                                        ? new(7, 0, new(x, y, land.GetSingle(), flat)) : null)
                                    : null;
                                heightReads.Clear();
                                var physical = body.Move(current, job.Delta, scale, getter, Mover, actor, queue, scene,
                                    initial, dt, physics.GetProperty("force").GetBoolean(), policy.SceneFlag20, global,
                                    veto, request, physics.GetProperty("acrobatics").GetSingle(), terrain: terrain);
                                (ordinaryMove, body, current, postFlags) = (physical.Movement, physical.Body,
                                    physical.Next, physical.Flags);
                                controller = postFlags.Controller;
                                if (physical.Filter is { } change)
                                {
                                    check("10CA8EB shared filter", change.Word, physics.GetProperty("afterFilter").GetUInt32(), 0);
                                    foreach (var character in live!) character.SetControllerFilter(change.Word);
                                }
                                verify(physical.Simulation?.Proxy);
                                CheckPhysical(physics, physical, initial, check);
                                if (registry != null)
                                {
                                    var expectedHits = physics.GetProperty("preserve").Deserialize<int[]>()!;
                                    if (heightReads.Count != expectedHits.Length) throw new InvalidDataException("Foot lookup count.");
                                    for (int j = 0; j < heightReads.Count; j++)
                                        check("54ABE0 NPC foot feedback", heightReads[j], expectedHits[j], 0);
                                }
                                if (physical.AirAction is { } air)
                                {
                                    compare(air);
                                    direct++;
                                }
                            }
                            NpcJobPlan.Dispatch(plan, Run, () => registry?.ClearHits());
                            if (sweep != null)
                            {
                                var expected = row.GetProperty("physics").GetProperty("publishedCache");
                                var cache = (FootPhantomContacts)sweep.Scene.Phantom!;
                                if (!cache.Select(s => sweep.Id[s]).SequenceEqual(expected[0].Deserialize<int[]>()!))
                                    throw new InvalidDataException($"Post-animation cache {index}");
                                check("B66660 published cache", cache.Dirty ? 1 : 0, expected[1].GetInt32(), 0);
                            }
                            check("67BD2D post movement", postFlags.Actor, post.GetProperty("flags").GetUInt32(), 0);
                        }
                        else if (scheduled)
                            job = new NpcJobState(angles, tilt, previous, motion).Step(dt, scale, getter, Mover,
                                manager, actor, policy, queue, channels, input, source, inputs, sources, noSim,
                                blocked, veto, delivered: compare);
                        var (update, frame) = ordinaryAnimation ?? job?.Animation ??
                            manager.StepNpc(policy, actor, queue, channels, input, source, inputs, delivered: compare);
                        result = frame;
                        int[] actual = [update.BoneLimit, update.Force ? 1 : 0, update.AllowPrediction ? 1 : 0,
                            update.UseDistance ? 1 : 0, update.Jobs ? 1 : 0, update.WrapperFlag ? 1 : 0];
                        if (update.NextFlags != u.GetProperty("after").GetUInt32() ||
                            update.PredictionReads != u.GetProperty("reads").GetInt32() ||
                            !actual.SequenceEqual(u.GetProperty("result").Deserialize<int[]>()!) ||
                            frame != null && !frame.Graphs.Publications.Select(p => p.Requested)
                                .SequenceEqual(row.GetProperty("requested").Deserialize<int[]>()!))
                            throw new InvalidDataException($"NPC preparation at {index}: {update} vs {u}.");
                        Tags(m.GetProperty("after"));
                        CheckMovementTypes(m, types.Current, frame?.Graphs.MovementVisits ?? [], check);
                        var writes = m.GetProperty("writes").EnumerateArray().Skip(m.GetProperty("immediate").GetInt32());
                        if (!(frame?.Graphs.Updates ?? []).SelectMany((step, i) =>
                            (step?.MachineWrites ?? []).Select(w => (i, w.Value))).SequenceEqual(
                                writes.Select(w => (w[0].GetInt32(), w[1].GetInt32()))))
                            throw new InvalidDataException($"NPC pump tag order at {index}.");
                        if (frame == null) return;
                        for (int i = 0; i < words.Length; i++)
                        {
                            var output = frame.Graphs.Publications[i].Output ?? throw new InvalidDataException("Missing actor publication.");
                            if (live != null)
                            {
                                live[i].Verify(frame.Graphs, index, i, check);
                                output.Pose.Local.CopyTo(slots[i], 0);
                                if (!slots[i].SequenceEqual(row.GetProperty("locals")[i].EnumerateArray().Select(NativeComparison.Read)))
                                    throw new InvalidDataException($"NPC foot pose {index}:{i}.");
                            }
                            check("2FDEB0 NPC feedback", output.Pose.Local.Length, row.GetProperty("counts")[i].GetInt32(), 0);
                            if (output.Pose.Local.Length != 0) locals[i] = output.Pose.Local[0];
                            if (locals[i] != NativeComparison.Read(row.GetProperty("poses")[i]) ||
                                output.World.Character != NativeComparison.Read(row.GetProperty("worlds")[i]))
                                throw new InvalidDataException($"NPC pose at {index}:{i}.");
                        }
                    });
                if (result != null)
                {
                    CheckPending(bindings, row, index);
                    var batches = result.Graphs.Updates.SelectMany(u => u?.WrapperPasses ?? []).ToArray();
                    var expectedBatches = row.GetProperty("passes");
                    var sent = row.GetProperty("sent").EnumerateArray()
                        .Select(e => new AnimationDelivery(e[0].GetInt32(), e[1].GetString()!, e[2].GetString()!));
                    if (!result.Graphs.Deliveries.SequenceEqual(sent) || batches.Length != expectedBatches.GetArrayLength() ||
                        batches.Where((b, j) => !b.Select(e => e.EventId).SequenceEqual(expectedBatches[j].Deserialize<int[]>()!)).Any())
                        throw new InvalidDataException($"NPC feedback deliveries at {index}.");
                    check("BC07B1 action feedback", result.ActionResults.Length, action.GetProperty("calls").GetArrayLength()-direct, 0);
                }
            }
            else result = manager.StepActor(Flag("enabled"), Flag("available"), channels, input, source, inputs);
            var updates = result?.Graphs.Publications.Where(g => g.Update.HasValue).Select(g => g.Update!.Value) ?? [];
            if ((result != null) != Flag("ran") || !updates.SequenceEqual(Read("updates")) ||
                !(result?.Channels.Actions ?? []).SequenceEqual(f.GetProperty("actions").Deserialize<int[]>()!))
                throw new InvalidDataException($"Actor gate, updates or actions at {index}.");
            foreach (var v in words)
                for (int j = 0; j < names.Length; j++)
                {
                    if (v.Word(j) != f.GetProperty("values")[j].GetInt32())
                        throw new InvalidDataException($"Feedback {index} {names[j]}: {v.Real(j)} vs {f}.");
                    check("553FC0 feedback words", v.Word(j), f.GetProperty("values")[j].GetInt32(), 0);
                }
            if (!scheduled && result != null)
                motion = motion.Receive(result.Graphs, sources, angles, npc, noSim, blocked);
            var selected = ordinary ? ordinaryMove : job?.Movement ?? NpcMovement.Step(dt, angles, tilt, previous, motion, getter,
                Flag("available"), scale, Mover, npc, blocked, veto);
            last = ordinary ? new(after.Motion, after.Process, after.Angles, after.Tilt,
                selected?.Output.Displacement ?? default, dt) : job is { } jobs ?
                jobs.Movement.Output with { Next = jobs.Next.Motion } : selected!.Value.Output;
            var expected = f.GetProperty("observed").Deserialize<float[]>()!;
            int flags = ordinary ? (int)postFlags.Controller :
                (noSim ? 1 << 17 : 0) | (selected!.Value.SetControllerBit12 ? 4096 : 0) | (last.Next.TiltPending ? 64 : 0);
            if (scheduled) check("60EF30 movement before animation", flags, row.GetProperty("flags").GetInt32(), 0);
            if (!observed.SequenceEqual(expected) || row.GetProperty("flags").GetInt32() != flags)
                throw new InvalidDataException($"Feedback mover or flags at {index}: {flags:X} vs {row.GetProperty("flags").GetInt32():X}.");
            if (observed.Count != 0) check("67C631 feedback mover", observed[0], expected[0], 0);
            void Match(string key, params float[] actual)
            {
                var values = Read(key);
                if (!actual.SequenceEqual(values)) throw new InvalidDataException($"Feedback {key} at {index}.");
                for (int j = 0; j < actual.Length; j++) check("67D142 feedback actor", actual[j], values[j], 0);
            }
            var d = last.Process.Direction;
            var w = last.Process.AngularRate;
            var t = last.Next.Translation;
            var r = last.Next.Rotation;
            Match("stored", t.X, t.Y, t.Z, r.X, r.Y, r.Z);
            Match("process", d.X, d.Y, d.Z, w.X, w.Y, w.Z, last.Process.Speed);
            Match("final", last.Angles.X, last.Angles.Y, last.Angles.Z);
            Match("finalTilt", last.Tilt.X, last.Tilt.Y);
            if (selected.HasValue != (row.GetProperty("displacement").ValueKind != JsonValueKind.Null))
                throw new InvalidDataException($"Movement dispatch at {index}.");
            if (selected.HasValue) Match("displacement", last.Displacement.X, last.Displacement.Y, last.Displacement.Z);
            index++;
        }
    }

    private static void SyncedCases(JsonElement cases, Action<string, double, double, double> check)
    {
        SyncedResult last = default;
        GraphManager? manager = null;
        Variables? attached = null;
        ActorGraphWords? getter = null;
        BoneTransform character = BoneTransform.Identity;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            float[] Read(string name) => row.GetProperty(name).Deserialize<float[]>()!;
            var angles = new Vector3(Read("angles"));
            var tilt = new Vector2(Read("tilt"));
            var p = Read("previous");
            var process = new MovementCommand(new(p), p[6], new(p[3], p[4], p[5]));
            var a = Read("before");
            var motion = new SyncedMotion(new(a), new(a[3], a[4], a[5]));
            if (row.GetProperty("start").GetBoolean()) character = BoneTransform.Identity;
            else if (angles != last.Angles || tilt != last.Tilt || process != last.Process || motion != last.Next)
                throw new InvalidDataException($"Discontinuous synchronized NPC at {index}.");
            int state = row.GetProperty("state").GetInt32();
            NpcMovementState npc = new(state >> 14 & 15, state >> 18 & 7, state >> 21 & 15, state >> 25 & 7);
            bool noSim = row.GetProperty("noSim").GetBoolean(), blocked = row.GetProperty("blocked").GetBoolean();
            void Match(string group, JsonElement source, string field, params float[] actual)
            {
                var expected = source.GetProperty(field).Deserialize<float[]>()!;
                if (!actual.SequenceEqual(expected))
                    throw new InvalidDataException($"{index} {field}: [{string.Join(", ", actual)}] vs [{string.Join(", ", expected)}]");
                for (int j = 0; j < actual.Length; j++)
                    check(getter != null ? "AE8881 " + group : manager == null ? group : "BC0680 " + group,
                        actual[j], expected[j], 0);
            }
            void Stored(JsonElement source, SyncedMotion m, bool bypass = false)
            {
                int flags = (noSim ? 1 << 17 : 0) | (m.TiltPending ? 64 : 0) | (bypass ? 4096 : 0);
                if (flags != source.GetProperty("flags").GetInt32()) throw new InvalidDataException($"Tilt bit at {index}.");
                var d = m.Translation;
                var w = m.Rotation;
                Match("6B1AB0 process deltas", source, "stored", d.X, d.Y, d.Z, w.X, w.Y, w.Z);
            }
            if (row.TryGetProperty("sources", out var sources))
            {
                if (row.GetProperty("start").GetBoolean())
                {
                    int slot = row.TryGetProperty("attached", out var owner) ? owner.GetInt32() : -1;
                    attached = slot >= 0 ? Variables.Of(("bIsSynced", 0)) : null;
                    getter = attached == null ? null : new(attached.Space, 1);
                    manager = new(Enumerable.Range(0, 2).Select(i => new GraphBinding(
                        WrapperPlayer(false, .35f, row, i, i == slot ? attached : null),
                        Enumerable.Range(0, 100).Select(j => $"G{i}_{j}").ToArray())).ToArray());
                }
                var frame = manager!.Step(row.GetProperty("selected").GetInt32(), ManagerInput(row, 0), ManagerInput(row, 1));
                if (!frame.Publications.Where(p => p.Update.HasValue).Select(p => p.Update!.Value)
                    .SequenceEqual(Read("updates"))) throw new InvalidDataException($"Actor graph timing at {index}.");
                int mask = sources.GetInt32();
                motion = motion.Receive(frame, [(mask & 1) != 0, (mask & 2) != 0], angles, npc, noSim, blocked);
            }
            foreach (var e in row.GetProperty("events").EnumerateArray())
            {
                Matrix4x4 delta;
                if (e.TryGetProperty("current", out var current))
                {
                    if (character != NativeComparison.Read(e.GetProperty("previous")))
                        throw new InvalidDataException($"Discontinuous character at {index}.");
                    var publication = WorldPublication.Publish(character, NativeComparison.Read(current));
                    character = publication.Character;
                    var t = character.Translation;
                    var q = character.Rotation;
                    Match("BCB640 character", e, "character", t.X, t.Y, t.Z, 0, q.X, q.Y, q.Z, q.W, 1, 1, 1, 0);
                    delta = publication.Event;
                    Match("BDA400 transform event", e, "transform", delta.M11, delta.M21, delta.M31,
                        delta.M12, delta.M22, delta.M32, delta.M13, delta.M23, delta.M33, delta.M41, delta.M42, delta.M43);
                }
                else
                {
                    delta = ReadNode(e.GetProperty("transform")).Rigid;
                }
                motion = motion.Receive(delta, angles, npc, noSim, blocked);
                Stored(e, motion);
            }
            float dt = row.GetProperty("dt").GetSingle();
            bool veto = row.GetProperty("veto").GetBoolean();
            if (getter != null)
            {
                bool active = row.GetProperty("active").GetBoolean();
                attached!.Space.Set("bIsSynced", active ? 1 : 0);
                var selection = NpcMovement.Step(dt, angles, tilt, process, motion, getter, false, 1,
                    _ => throw new InvalidDataException("Unexpected mover."), npc, blocked, veto);
                var route = !row.GetProperty("queried").GetBoolean() ? MovementRoute.Bypass :
                    active ? MovementRoute.Synced : MovementRoute.MissingManager;
                if (selection.Route != route)
                    throw new InvalidDataException($"Embedded actor selection at {index}.");
                last = selection.Output;
                Stored(row, last.Next, selection.SetControllerBit12);
            }
            else
            {
                last = motion.Step(dt, angles, tilt, process, npc, blocked, veto);
                Stored(row, last.Next);
            }
            var d = last.Process.Direction;
            var w = last.Process.AngularRate;
            Match("67C7F6 process movement", row, "process", d.X, d.Y, d.Z, w.X, w.Y, w.Z, last.Process.Speed);
            Match("67CE22 synced angles", row, "final", last.Angles.X, last.Angles.Y, last.Angles.Z);
            Match("67CE22 synced angles", row, "finalTilt", last.Tilt.X, last.Tilt.Y);
            var move = last.Displacement;
            Match("67D142 synced displacement", row, "displacement", move.X, move.Y, move.Z);
            index++;
        }
    }

    private static void ArbiterCases(JsonElement cases, Action<string, double, double, double> check)
    {
        MovementArbiter? arbiter = null;
        Vector3 last = default;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            float[] Read(string name) => row.GetProperty(name).Deserialize<float[]>()!;
            var angles = new Vector3(Read("angles"));
            bool registry = row.TryGetProperty("agents", out var agents);
            if (row.GetProperty("start").GetBoolean())
                arbiter = new(new(10, -20, 2), angles, registry ? agents.GetArrayLength() : 1);
            else if (angles != last) throw new InvalidDataException($"Actor angle discontinuity at {index}.");
            var c = Read("command");
            static Matrix4x4 Delta(float[] a) => new(a[3], a[6], a[9], 0, a[4], a[7], a[10], 0,
                a[5], a[8], a[11], 0, a[0], a[1], a[2], 1);
            float dt = row.GetProperty("dt").GetSingle();
            MovementCommand command = new(new(c), c[3], new(c[4], c[5], c[6]));
            bool veto = row.GetProperty("veto").GetBoolean() && row.GetProperty("count").GetInt32() != 0;
            var r = registry
                ? arbiter!.StepAgents(dt, angles, command, row.GetProperty("samples").Deserialize<float[][]>()!.Select(Delta).ToArray(), veto)
                : arbiter!.Step(dt, angles, command, new(default, Delta(Read("output")), false, false), veto);
            void Compare(string group, string field, float[] expected, float[] actual)
            {
                if (!actual.SequenceEqual(expected))
                    throw new InvalidDataException($"{index} {field}: [{string.Join(", ", actual)}] vs [{string.Join(", ", expected)}]");
                for (int i = 0; i < actual.Length; i++) check(group, actual[i], expected[i], 0);
            }
            void Match(string group, string field, params float[] actual) => Compare(group, field, Read(field), actual);
            void Frame(string name, Matrix4x4 m, float[]? expected = null) =>
                Compare("1231980 persistent transforms", name, expected ?? Read(name),
                    [m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, m.M13, m.M23, m.M33, m.M41, m.M42, m.M43]);
            if (registry)
            {
                for (int i = 0; i < agents.GetArrayLength(); i++)
                    Frame($"agent:{i}", arbiter.Agents[i], agents[i].Deserialize<float[]>()!);
            }
            else Frame("agent", arbiter.Agent);
            Frame("handler", arbiter.Handler);
            Frame("combined", arbiter.Combined);
            var v = arbiter.AnimationVelocity;
            Match("1231980 animation rates", "rates", v.X, v.Y, v.Z, arbiter.AnimationYawRate);
            var d = r.Selected.Direction;
            var w = r.Selected.AngularRate;
            Match(registry ? "1231980 registry command" : "1213180 selected command", "selected",
                d.X, d.Y, d.Z, r.Selected.Speed, w.X, w.Y, w.Z);
            if (r.Selected.Speed != row.GetProperty("speed").GetSingle()) throw new InvalidDataException("723350 speed");
            last = r.Angles;
            Match("67C380 actor motion", "final", last.X, last.Y, last.Z);
            var input = r.Frame(1f / 60).Input(false, false);
            if (input.MovementSpeed != row.GetProperty("controllerSpeed").GetSingle() || !input.ForceSupport)
                throw new InvalidDataException($"689C78 input at {index}.");
            var delta = input.Displacement;
            Match("67C380 actor motion", "displacement", delta.X, delta.Y, delta.Z);
            index++;
        }
    }

    private static void AirActions(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            ControllerState State(string mode, string z) => new((ControllerMode)test.GetProperty(mode).GetInt32(),
                new(new(0, 0, test.GetProperty(z).GetSingle()), 0, 0));
            CheckAirAction(test, ActorAirRequest.Resolve(State("before", "old"), test.GetProperty("pending").GetBoolean(),
                State("after", "vz"), test.GetProperty("player").GetBoolean()), check);
        }
    }

    private static void CheckPhysical(JsonElement test, NpcPhysicalFrame result, NpcJobFlags initial,
        Action<string, double, double, double> check)
    {
        var state = result.Body.Proxy;
        var position = result.Body.Actor.Position;
        var m = state.Phantom;
        var v = state.Controller.Motion.Velocity;
        void Match(string key, params float[] actual)
        {
            var expected = test.GetProperty(key);
            for (int j = 0; j < actual.Length; j++)
            {
                float value = expected[j].GetSingle();
                if (actual[j] != value)
                    throw new InvalidDataException($"Physical scene {test.GetProperty("scene")}:{test.GetProperty("frame")} {key}[{j}] {actual[j]} vs {value}.");
                check("689370 physical feedback", actual[j], value, 0);
            }
        }
        Match("actor", position.X, position.Y, position.Z);
        Match("output", v.X, v.Y, v.Z);
        Match("timers", state.Yaw.Rate, state.Yaw.Time, state.TiltTime);
        Match("tilt", state.Tilt.Pitch, state.Tilt.Roll, state.Tilt.Gain);
        Match("phantom", m.M11,m.M12,m.M13, m.M21,m.M22,m.M23, m.M31,m.M32,m.M33, m.M41,m.M42,m.M43);
        if (test.TryGetProperty("land", out _))
        {
            if (result.Terrain.HasValue != test.TryGetProperty("height", out var height) ||
                (result.Terrain?.Target != null) != test.TryGetProperty("target", out _))
                throw new InvalidDataException($"Physical terrain gate: {test}.");
            if (result.Terrain is { } sample)
                check("68A05F terrain feedback", sample.Height, height.GetSingle(), 0);
            if (result.Terrain?.Target is { } target) Match("target", target.X, target.Y, target.Z);
            Match("fall", state.Controller.Motion.FallStartZ, state.Controller.Motion.FallTime);
            Match("measured", state.Velocity.X, state.Velocity.Y, state.Velocity.Z);
            var old = state.PreviousDisplacement;
            Match("old", old.X, old.Y, old.Z);
            check("68A05F terrain feedback", state.Manifold.Count, test.GetProperty("contacts").GetInt32(), 0);
        }
        if ((int)state.Controller.Mode != test.GetProperty("mode").GetInt32() ||
            (state.Pending.HasValue ? 1 : 11) != test.GetProperty("pending").GetInt32() ||
            test.GetProperty("events").GetArrayLength() != (result.Simulation.HasValue ? 1 : 0))
            throw new InvalidDataException($"Physical controller state: {test}.");
        if (result.Simulation is not { } simulation) return;
        var input = simulation.Input;
        var angles = result.Movement!.Value.Output.Angles;
        Match("inputs", input.Delta, angles.X, angles.Y, input.Yaw, input.Displacement.X,
            input.Displacement.Y, input.Displacement.Z, input.MovementSpeed, input.ForceSupport ? 1 : 0);
        var frame = simulation.Proxy;
        check("689370 physical feedback", initial.ControllerAfterCall(result.Movement.Value, frame),
            test.GetProperty("integrated").GetUInt32(), 0);
        var e = frame.Finish!.Value.EventPosition;
        if (!new[] { e.X, e.Y, e.Z }.SequenceEqual(test.GetProperty("events")[0].Deserialize<float[]>()!) ||
            (frame.Steps.Any(s => s.Dispatch.Hit) ? 2 : 0) != test.GetProperty("status").GetInt32())
            throw new InvalidDataException($"Physical move finish: {test}.");
        CheckStrideSteps(test, frame, check, default, input.FollowRagdoll);
    }

    private static QuadrupedProxy StrideProxy(JsonElement test)
    {
        var geometry = QuadListener.Geometry;
        var settings = new ProxyManifold(geometry.NormalThreshold, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        var flags = test.GetProperty("flags").GetInt32();
        bool impulses = test.TryGetProperty("offer", out _);
        bool drop = test.TryGetProperty("clearance", out var clearance) && clearance.GetSingle() > .05f;
        var body = new QuadrupedBody(geometry, new(0, .5f, .25f), new(0, -.5f, .25f),
            new(.125f, -.25f, .375f), settings, 1, (RotationFlags)(flags & 0x6000001));
        float initialZ = test.TryGetProperty("caches", out _) ? 1.2f : .95f;
        QuadrupedProxy proxy = new(body, Matrix4x4.CreateTranslation(0, 0, 1.25f), default, default,
            drop ? [] : [new(0, new(new(0, 0, initialZ), Vector3.UnitZ, .05f, new(default, default, default, 5)))],
            new(0, 0, .25f), new(.75f, .065f))
            { Forward = -Vector3.UnitY, RotationCenter = impulses ? new(1, -3, 5) : default,
              PushCount = impulses ? test.GetProperty("scene").GetUInt32() % 3 : 0 };
        if (!test.TryGetProperty("cached", out var cached) || !cached.GetBoolean()) return proxy;
        return proxy.WithGroundCache(new(SurfaceSupport.Supported, false, false, Vector3.UnitZ,
            geometry.NormalThreshold, false), true, default, new(geometry, proxy.Phantom));
    }

    private static ProxyCapsule ReadCapsule(JsonElement data) =>
        new(SweepVector(data), SweepVector(data, 3), data[6].GetSingle());

    private static ProxyTriangle ReadTriangle(JsonElement data) =>
        new(SweepVector(data), SweepVector(data, 3), SweepVector(data, 6), data[9].GetSingle());

    private sealed class AttachedStride
    {
        public readonly FootRayScene Scene;
        public readonly float Tolerance;
        public readonly float Epsilon;
        public readonly int Iterations;
        public readonly List<int> Boxes = [];
        public Action<int, FootRay>? Visit;
        public readonly ProxyCollectorHistory History = new();
        public readonly List<(int Id, CapsuleBoxCache? Seed)> Lifecycle = [];
        public readonly List<SweepBounds> Stores = [];
        public Action<uint>? Refresh;
        public readonly Dictionary<FootRayShape, int> Id = new(ReferenceEqualityComparer.Instance);

        public AttachedStride(JsonElement spec, QuadrupedProxy state) : this(spec, state.Phantom, state.Body) { }

        public ProxyScene PlacementScene() => new(default, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), _ => 0, _ => false, (_,_) => null, (_,_) => null)
        {
            LocalRays = Scene,
            Broadphase = new(Tolerance, .025f, (_,_) => throw new InvalidOperationException())
        };

        public AttachedStride(JsonElement spec, Matrix4x4 frame, QuadrupedBody? capsule = null)
        {
            var input = RayScene(spec, (index, ray) =>
            {
                Boxes.Add(index);
                Visit?.Invoke(index, ray);
            });
            var sweep = NewSweep<FootRayShape>(spec);
            FootRayShape controller = new(input.ControllerFilter, frame, _ => throw new InvalidOperationException());
            Tolerance = spec.GetProperty("tolerance").GetSingle();
            ProxyCapsule? source = capsule is { } body ? new(body.EndA, body.EndB, body.Geometry.Radius)
                : spec.TryGetProperty("capsule", out var geometry) ? ReadCapsule(geometry) : null;
            sweep.Add(controller, source is { } mover
                ? SweepBounds.Capsule(frame, mover.Start, mover.End, mover.Radius, Tolerance*.5f)
                : SweepBounds.Sphere(frame.Translation, .25f, Tolerance*.5f));
            foreach (var shape in input.Phantom!)
            {
                var b = spec.GetProperty("shapes")[Id.Count][2];
                Id.Add(shape, Id.Count);
                sweep.Add(shape, b.GetArrayLength() switch
                {
                    12 => ReadTriangle(b).Bounds(shape.Transform, Tolerance*.5f),
                    7 => SweepBounds.Capsule(shape.Transform, SweepVector(b), SweepVector(b, 3), b[6].GetSingle(), Tolerance*.5f),
                    _ => SweepBounds.Box(new(shape.Transform, SweepVector(b), b[3].GetSingle()), Tolerance*.5f)
                });
            }
            FootPhantomWorld world = new(sweep, controller)
                { InspectMove = Stores.Add, InspectRefresh = word => Refresh?.Invoke(word) };
            if (capsule.HasValue && spec.TryGetProperty("epsilon", out var epsilon))
            {
                Epsilon = epsilon.GetSingle();
                Iterations = spec.GetProperty("iterations").GetInt32();
                world = world with
                {
                    CreateCapsuleBox = (shape, pose) =>
                    {
                        var b = spec.GetProperty("shapes")[Id[shape]][2];
                        CapsuleBoxAgent agent = new(source!.Value, pose, new(shape.Transform, SweepVector(b), b[3].GetSingle()));
                        Lifecycle.Add((Id[shape], new CapsuleBoxCache(agent.Cache.V0, agent.Cache.V1)));
                        return agent;
                    },
                    Removed = shape => Lifecycle.Add((Id[shape], null))
                };
            }
            FootPhantomContacts cache = new() { World = world };
            Scene = (input with { Phantom = cache, CollisionFilter = new() }).Apply(new(input.ControllerFilter, true));
        }
    }

    private static (ProxyScene Scene, Action<ProxyFrameResult?> Verify) StrideScene(JsonElement test,
        SkyrimCollisionFilter? collision = null, AttachedStride? attached = null,
        Action<string, double, double, double>? check = null)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        float F(string name) => test.GetProperty(name).GetSingle();
        bool jumping = test.TryGetProperty("jump", out _);
        var start = new Vector3(0, 0, 1.25f);
        var floor = new ProxyHalfSpace(start, Vector3.UnitZ, jumping ? F("clearance") : .05f);
        var fixedBody = new ProxyBody(default, default, default, 5);
        var wall = new ProxyHalfSpace(start, -Vector3.UnitX, F("wall"));
        int casts = 0, rays = 0, probes = 0, boxes = 0, phantom = 0, agents = 0;
        int caches = 0, hits = 0, cores = 0;
        bool penetrating = test.TryGetProperty("cores", out var axes);
        List<(int, FootRay)> visits = [];
        void Visit(int id, FootRay segment) => visits.Add((id, segment));
        var local = collision == null ? null :
            (attached?.Scene ?? RayScene(test.GetProperty("geometry"), Visit)) with
            {
                CollisionFilter = collision,
                LocalQuery = ray =>
                {
                    visits.Add((-2, ray));
                    phantom++;
                    rays++;
                }
            };
        InvalidDataException Error(string what) =>
            new($"Proxy scene {test.GetProperty("scene")} frame {test.GetProperty("frame")} {what}: {test}");
        void CheckQuery(ProxySweep q)
        {
            var expected = test.GetProperty("casts")[casts++];
            if (q != new ProxySweep(V(expected[1]), V(expected[2]), expected[0].GetBoolean()))
                throw Error($"cast {casts} {q}");
        }
        IEnumerable<ProxyCastHit> Cast(ProxySweep q)
        {
            CheckQuery(q);
            yield return floor.CastSphere(q, .075f, .25f, 0, fixedBody);
            yield return wall.CastSphere(q, .075f, .25f, 1, fixedBody);
        }
        IEnumerable<ProxyCastHit> Agent(FootRayShape shape, ProxyLinearCast input)
        {
            var target = test.GetProperty("agents")[agents++];
            int id = attached!.Id[shape];
            var path = target[3];
            if (target[0].GetInt32() != casts-1 || target[1].GetInt32() != id ||
                input.Tolerance != target[2].GetSingle() || input.Path != V(path) ||
                input.MaxExtraPenetration != path[3].GetSingle() || input.Frame.Translation != input.Query.Start)
                throw Error($"agent {agents} {id} {input}");
            check!("B66385 cached agent", input.Length, path[4].GetSingle(), 0);
            if (input.CapsuleBox is not { } pair)
            {
                if (id < 2) yield return (id == 0 ? floor : wall).CastSphere(input.Query, .075f, .25f, id, fixedBody);
                yield break;
            }
            ProxyClosestPoint? Sample(Matrix4x4 frame, float tolerance)
            {
                var point = pair.Closest(frame, tolerance, out var search);
                if (search.PenetrationAxis is { } axis)
                {
                    if (!penetrating || cores >= axes.GetArrayLength() || V(axes[cores][1]) != axis)
                        throw Error($"capsule penetration {caches} {axis}");
                    check("C9671B stride penetration", caches, axes[cores++][0].GetInt32(), 0);
                }
                var row = test.GetProperty("caches")[caches++];
                var saved = row[1].Deserialize<int[]>()!;
                if (saved is not [_, _, _, _, _, _, 0xf2, 0] ||
                    pair.Cache != new CapsuleBoxFeatures(saved[0], saved[1], saved[2], saved[3], saved[4], saved[5]))
                    throw Error($"capsule cache {caches} {pair.Cache} vs {row}");
                check("CC2A58 stride cache", agents-1, row[0].GetInt32(), 0);
                return point;
            }
            void Match(int kind, Vector3 position, Vector3 normal, float value)
            {
                var row = test.GetProperty("hits")[hits++];
                var point = row[3];
                if (row[0].GetInt32() != agents-1 || row[1].GetInt32() != kind || row[2].GetInt32() != id ||
                    position != V(point) || normal != V(point, 3)) throw Error($"capsule contact {hits} {position} {normal}");
                check("10DD570 stride contact", value, point[6].GetSingle(), 0);
            }
            if (input.Iterate(id, fixedBody, Sample, attached.Epsilon, attached.Iterations,
                BitConverter.Int32BitsToSingle(0x7f7fffee)) is not { } hit) yield break;
            if (hit.Hits.Separation is { } d) Match(0, hit.Position, hit.Normal, d);
            if (hit.Hits.Fraction is { } f) Match(1, hit.SweptPosition!.Value, hit.SweptNormal!.Value, f);
            yield return hit;
        }
        ProxyBox Box(int id)
        {
            if (id != 1) throw Error("floor step");
            boxes++;
            return new(Matrix4x4.CreateTranslation(F("wall")+.75f, 0, F("top")-.5f), new(.475f, .975f, .475f), .025f);
        }
        float? Ray(Vector3 from, Vector3 to, bool ground)
        {
            int i = ground ? probes++ : rays++;
            var ray = test.GetProperty(ground ? "probes" : "rays")[i];
            if (from != V(ray) || to != V(ray, 3)) throw Error($"ray {i} {from} -> {to}");
            if (ground) return jumping && test.GetProperty("miss").GetBoolean() ? null : 1;
            if (attached != null && collision == null) return attached.Scene.LocalTiltFraction(from, to);
            var f = test.GetProperty("fractions")[i];
            return f.ValueKind == JsonValueKind.Null ? null : f.GetSingle();
        }
        var scene = new ProxyScene(new(0, 0, -9.81f), Cast, Box,
            id => id == 1 && test.GetProperty("stairs").GetBoolean() ? 899511101u : 3741512247u,
            id => id == 899511101, (a, b) => Ray(a, b, true), (a, b) => Ray(a, b, false))
            { LocalRays = local, PhantomTiltFraction = (a, b) => { phantom++; return Ray(a, b, false); } };
        if (attached != null)
        {
            attached.Visit = collision == null ? null : Visit;
            attached.Stores.Clear();
            attached.Boxes.Clear();
            scene = scene with { LocalRays = local ?? attached.Scene,
                History = test.TryGetProperty("history", out _) ? attached.History : null,
                Broadphase = new(attached.Tolerance, .025f, Agent) { InspectCast = input => CheckQuery(input.Query) } };
        }
        void Verify(ProxyFrameResult? frame)
        {
            if (attached != null)
            {
                if (test.TryGetProperty("history", out var history)) CheckHistory(attached.History, history);
                var cache = (FootPhantomContacts)attached.Scene.Phantom!;
                if (attached.Iterations > 0)
                {
                    if (cores != (penetrating ? axes.GetArrayLength() : 0) ||
                        caches != test.GetProperty("caches").GetArrayLength() ||
                        hits != test.GetProperty("hits").GetArrayLength()) throw Error("capsule queries");
                    var changes = test.GetProperty("lifecycle");
                    if (attached.Lifecycle.Count != changes.GetArrayLength()) throw Error("capsule lifetime count");
                    for (int i = 0; i < attached.Lifecycle.Count; i++)
                    {
                        var entry = changes[i];
                        CapsuleBoxCache? seed = entry[1].ValueKind == JsonValueKind.Null ? null :
                            new(entry[1][0].GetInt32(), entry[1][1].GetInt32());
                        if (attached.Lifecycle[i].Seed != seed) throw Error($"capsule lifetime {i}");
                        check!("B669E4 stride agents", attached.Lifecycle[i].Id, entry[0].GetInt32(), 0);
                    }
                    attached.Lifecycle.Clear();
                }
                if (!cache.Select(s => attached.Id[s]).SequenceEqual(test.GetProperty("order").Deserialize<int[]>()!) ||
                    cache.Dirty != (test.GetProperty("dirty").GetInt32() != 0) ||
                    !attached.Boxes.SequenceEqual(test.GetProperty("boxCalls").Deserialize<int[]>()!) ||
                    agents != test.GetProperty("agents").GetArrayLength())
                    throw Error("attached contacts");
                var stores = test.GetProperty("stores");
                if (attached.Stores.Count != stores.GetArrayLength()) throw Error("phantom move count");
                for (int i = 0; i < attached.Stores.Count; i++)
                {
                    if (attached.Stores[i] != SweepBox(stores[i])) throw Error($"bounds {i} {attached.Stores[i]}");
                    check!("B661D0 stride bounds", attached.Stores[i].Max.Z, stores[i][5].GetSingle(), 0);
                }
            }
            if (local != null) VerifyCasts(visits, test.GetProperty("tiltCalls"), test.GetProperty("frame").GetInt32());
            if ((frame?.Steps.Length ?? 0) != test.GetProperty("steps").GetArrayLength() ||
                boxes != test.GetProperty("tests").GetArrayLength() || casts != test.GetProperty("casts").GetArrayLength() ||
                probes != test.GetProperty("probes").GetArrayLength() || rays != test.GetProperty("rays").GetArrayLength() ||
                test.TryGetProperty("phantomRays", out var count) && phantom != count.GetInt32())
                throw Error($"counts {frame?.Steps.Length} {boxes} {casts} {probes} {rays} {phantom}");
        }
        return (scene, Verify);
    }

    private static void StrideCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        QuadrupedProxy state = null!;
        AttachedStride? attached = null;
        MoveFinishActor actor = new(default, -500, 100);
        foreach (var test in cases.EnumerateArray())
        {
            float F(string name) => test.GetProperty(name).GetSingle();
            int flags = test.GetProperty("flags").GetInt32();
            bool jumping = test.TryGetProperty("jump", out var height);
            bool impulses = test.TryGetProperty("offer", out var offer);
            if (test.GetProperty("frame").GetInt32() == 0) state = StrideProxy(test);
            if (test.TryGetProperty("attached", out var spec)) attached = new(spec, state);
            var (scene, verify) = StrideScene(test, attached: attached, check: check);
            InvalidDataException Error(string what) =>
                new($"Proxy scene {test.GetProperty("scene")} frame {test.GetProperty("frame")} {what}: {test}");
            var input = new ControllerFrame(F("dt"), V(test.GetProperty("move")), F("yaw"),
                QuickSim: (flags & 0x100000) != 0, ForceSupport: test.GetProperty("force").GetBoolean());
            var request = jumping && height.ValueKind == JsonValueKind.Number
                ? CharacterJump.FromMovementMessage(height.GetSingle(), true, false) : null;
            if (impulses && offer.ValueKind == JsonValueKind.Array)
                state = state with { Impulse = state.Impulse.Offer(V(offer), offer[3].GetSingle()) };
            var impulse = state.Impulse;
            if (impulses)
            {
                var initial = test.GetProperty("initial");
                if (impulse.Rate != V(initial)) throw Error($"initial {impulse}");
                check("1065F50 impulse timer", impulse.Time, initial[3].GetSingle(), 0);
            }
            ProxyFrameResult frame;
            if (test.TryGetProperty("clock", out var clock))
            {
                var call = new ActorFrame(input.Delta, input.Displacement, input.Yaw, clock.GetSingle(),
                    1.25f, input.ForceSupport, input.QuickSim).Step(state, scene, actor, request, F("acrobatics"));
                frame = call.Proxy;
                var args = test.GetProperty("inputs");
                if (args[0].GetSingle() != call.Input.Delta || V(args, 1) != new Vector3(0, 0, call.Input.Yaw) ||
                    V(args, 4) != call.Input.Displacement || args[7].GetSingle() != call.Input.MovementSpeed ||
                    args[8].GetInt32() != (call.Input.ForceSupport ? 1 : 0))
                    throw Error($"actor input {call.Input}");
                CheckAirAction(test, call.Request, check);
                check("689C78 controller Z", frame.State.Controller.Motion.Velocity.Z, F("outputZ"), 0);
            }
            else frame = state.Step(input, scene, actor, request, jumping ? F("acrobatics") : 0);
            state = frame.State;
            verify(frame);
            CheckStrideSteps(test, frame, check, impulse, false);
            var rows = test.GetProperty("steps");
            var timers = V(test.GetProperty("timers"));
            var tilt = V(test.GetProperty("tilt"));
            var m = test.GetProperty("basis");
            var mat = test.GetProperty("material");
            var p = state.Phantom;
            var finish = frame.Finish!.Value;
            if (impulses)
            {
                var remaining = test.GetProperty("remaining");
                if (state.Impulse.Rate != V(remaining) || state.RotationCenter != V(test.GetProperty("center")) ||
                    state.PushCount != test.GetProperty("pushes").GetUInt32()) throw Error($"remaining {state.Impulse}");
                check("1065A00 impulse timer", state.Impulse.Time, remaining[3].GetSingle(), 0);
            }
            if (jumping && finish.HitPending != test.GetProperty("impact").GetBoolean() ||
                state.Yaw != new ControllerYaw(timers.X, timers.Y) || state.TiltTime != timers.Z ||
                state.Tilt != new ControllerTilt(tilt.X, tilt.Y, tilt.Z) ||
                new Vector3(p.M11, p.M12, p.M13) != V(m) || new Vector3(p.M21, p.M22, p.M23) != V(m, 3) ||
                new Vector3(p.M31, p.M32, p.M33) != V(m, 6) ||
                state.Surface.MaterialId != mat[0].GetUInt32() || state.Surface.Layer != mat[1].GetInt32() ||
                state.Surface.OnStairs != ((rows[frame.Steps.Length-1].GetProperty("flagsAfter").GetInt32() & (1 << 24)) != 0) ||
                finish.EventPosition != V(test.GetProperty("event")) || finish.ActorPosition != V(test.GetProperty("actor")))
                throw Error($"publication {state}, {finish}");
            actor = actor with { Position = finish.ActorPosition };
            check(jumping ? "1064D20 jump frames" : "1064D20 quadruped frames", state.Tilt.Pitch, tilt.X, 0);
            check(jumping ? "2F0EF0 jump positions" : "2F0EF0 stride positions", actor.Position.X, V(test.GetProperty("actor")).X, 0);
        }
    }

    private static void CheckStrideSteps(JsonElement test, ProxyFrameResult frame,
        Action<string, double, double, double> check, ControllerImpulse impulse, bool followRagdoll)
    {
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        InvalidDataException Error(string what) =>
            new($"Proxy scene {test.GetProperty("scene")} frame {test.GetProperty("frame")} {what}: {test}");
        var rows = test.GetProperty("steps");
        bool jumping = test.TryGetProperty("jump", out _);
        bool impulses = test.TryGetProperty("offer", out _);
        var checks = test.GetProperty("checks").Deserialize<int[]>()!;
        bool hit = false;
        for (int i = 0; i < frame.Steps.Length; i++)
        {
            var step = frame.Steps[i];
            var row = rows[i];
            var result = step.Integration;
            var last = result.Advances[^1];
            int before = row.GetProperty("flags").GetInt32(), after = row.GetProperty("flagsAfter").GetInt32();
            if (followRagdoll != ((before & 4096) != 0) || followRagdoll != ((after & 4096) != 0) ||
                step.Contact.Potential != ((before & 512) != 0) ||
                (step.Contact.Potential || result.Advances.Any(a => a.PotentialSupport)) != ((after & 512) != 0))
                throw Error($"contact bits {i} {step.Contact}");
            if (impulses)
            {
                var carried = row.GetProperty("impulse");
                if (step.Dispatch.InitialVelocity != V(carried) || impulse.Time != carried[3].GetSingle() ||
                    frame.Plan.Still != ((before & 8) == 0)) throw Error($"carried {i} {step.Dispatch}");
            }
            if (jumping)
            {
                var control = step.Dispatch.State;
                hit |= step.Dispatch.Hit;
                var mode = row.GetProperty("mode");
                var fall = row.GetProperty("fall");
                if ((int)control.Mode != mode[0].GetInt32() || mode[1].GetInt32() != 0 ||
                    control.Motion.FallStartZ != fall[0].GetSingle() || control.Motion.FallTime != fall[1].GetSingle() ||
                    control.Jumping != ((before & 8192) != 0) || hit != ((before & 128) != 0) ||
                    (step.Dispatch.JumpPendingAtIntegration ? 1 : 11) != row.GetProperty("pending").GetInt32())
                    throw Error($"jump {i} {step.Dispatch}");
            }
            if (step.Refreshed != checks.Contains(i) || step.Dispatch.Supported != ((before & 256) != 0) ||
                step.Contact.CanJump != ((before & 1024) != 0) ||
                (step.Contact.CanJump || result.Advances.Any(a => a.CanJump)) != ((after & 1024) != 0) ||
                step.Contact.Normal != V(row.GetProperty("normal")) || (int)step.Contact.Surface != row.GetProperty("surface").GetInt32() ||
                step.Dispatch.State.Motion.Velocity != V(row.GetProperty("input")) ||
                last.ControllerNormal != V(row.GetProperty("finalNormal")) || last.TryStep != ((after & 4) != 0) ||
                result.Position != V(row.GetProperty("position")) || result.Velocity != V(row.GetProperty("velocity")) ||
                result.PreviousDisplacement != V(row.GetProperty("old")))
                throw Error($"step {i} {step}, {last}");
            for (int j = 0; j < 4; j++)
                if (last.OrientationAnchors[j] != V(row.GetProperty("anchors")[j]) ||
                    (step.Heights[j] ?? 1.17549435e-38f) != row.GetProperty("heights")[j].GetSingle())
                    throw Error($"anchor {j} {last.OrientationAnchors[j]} height {step.Heights[j]}");
            check(jumping ? "106591C jump substeps" : "106591C stride substeps",
                result.Position.Z, V(row.GetProperty("position")).Z, 0);
        }
    }

    private static void TerrainCases(JsonElement cases, Action<string, double, double, double> check)
    {
        var samples = cases[0].GetProperty("samples").Deserialize<float[]>()!;
        Matrix4x4 basis = new(.6f,.8f,0,0, -.64f,.48f,.6f,0, .48f,-.36f,.8f,0, .5f,1,2,1);
        QuadrupedBody shape = new(QuadListener.Geometry, default, default, new(.125f, -.25f, .375f),
            default, 1, RotationFlags.Quadruped);
        foreach (var row in cases.EnumerateArray())
        {
            bool B(string name) => row.GetProperty(name).GetBoolean();
            Vector3 V(string name) => new(row.GetProperty(name).Deserialize<float[]>()!);
            int cx = row.GetProperty("coord")[0].GetInt32(), cy = row.GetProperty("coord")[1].GetInt32();
            int reads = 0;
            TerrainCell? Cell(int x, int y)
            {
                reads++;
                var cell = row.GetProperty("cell");
                if (cell[0].GetSingle() != -2048 || x != unchecked((int)cell[1].GetUInt32()) ||
                    y != unchecked((int)cell[2].GetUInt32())) throw new InvalidDataException($"Terrain grid: {row}");
                if (x != cx || y != cy || !B("present")) return null;
                return new(row.GetProperty("state").GetByte(),
                    !B("world") ? null : B("inherited") ? 254.25f : -312.125f,
                    B("loaded") ? new(cx, cy, 123.0625f, samples) : null, B("inside"), B("disabled"));
            }
            var point = V("point");
            var query = B("interior") ? null : new ExteriorTerrain(Cell).Query(point, B("supported"), B("blocked"));
            if (reads != (row.TryGetProperty("height", out var height) ? 1 : 0) ||
                query.HasValue != (reads == 1) || (query?.Target != null) != row.TryGetProperty("target", out _))
                throw new InvalidDataException($"Terrain gates: {row}");
            if (query is { } sample)
            {
                check("1A53D0 terrain height", sample.Height, height.GetSingle(), 0);
                if (sample.Triangle.HasValue != B("success"))
                    throw new InvalidDataException($"Terrain lookup: {sample} vs {row}");
                if (sample.Triangle is { } t)
                {
                    int[] indices = [t.Quadrant, t.A, t.B, t.C, t.Odd ? 1 : 0, t.Upper ? 1 : 0];
                    if (!indices.SequenceEqual(row.GetProperty("triangle").Deserialize<int[]>()!))
                        throw new InvalidDataException($"Terrain triangle: {t} vs {row}");
                }
            }
            QuadrupedProxy proxy = new(shape, basis, new(7, 8, 9), new(4, 5, 6), [default, default], default)
                { Controller = new(ControllerMode.InAir, new(new(-2, 3, 5), 321, .5f)) };
            NpcBody body = new(proxy, new(point, -500, 100));
            NpcJobFlags flags = new(0, B("supported") ? 385u : 129u);
            Vector3 node = new(1, 2, 3);
            if (query?.Target is { } target)
            {
                if (target != V("target")) throw new InvalidDataException($"Terrain target: {target} vs {row}");
                (body, flags) = body.Relocate(target, flags);
                node = target;
            }
            var p = body.Proxy;
            var motion = p.Controller.Motion;
            if (body.Actor.Position != V("actor") || node != V("node") || p.Phantom.Translation != V("position") ||
                motion.Velocity != V("output") || motion.FallStartZ != row.GetProperty("fall")[0].GetSingle() ||
                motion.FallTime != row.GetProperty("fall")[1].GetSingle() || p.Velocity != V("velocity") ||
                p.PreviousDisplacement != V("old") || p.Manifold.Count != row.GetProperty("contacts").GetInt32())
                throw new InvalidDataException($"Terrain placement: {body} vs {row}");
            check("6770A0 terrain flags", flags.Controller, row.GetProperty("flags").GetUInt32(), 0);
        }
    }

    private static PhysicsEpoch? Epoch(JsonElement spec) => spec.TryGetProperty("epoch",out var e)
        ? new(e[0].GetSingle(),e[1].GetSingle()) : null;

    private static void CheckMaintenance(JsonElement pass, PhysicsSubstep step, float[]? bases,
        Action<string,double,double,double> check)
    {
        if (!pass.TryGetProperty("maintained",out var expected)) return;
        var times = expected.GetProperty("step");
        if (step.Start != times[0].GetSingle() || step.End != times[1].GetSingle() ||
            step.Duration != times[2].GetSingle() || step.InverseDuration != times[3].GetSingle())
            throw new InvalidDataException("Maintenance interval.");
        var sweeps = expected.GetProperty("bases");
        if (bases == null || bases.Length != sweeps.GetArrayLength()) throw new InvalidDataException("Sweep snapshot.");
        for (int i = 0; i < bases.Length; i++)
            check("B80E4A maintained sweep",bases[i],sweeps[i].GetSingle(),0);
    }

    private static void SleepWorldCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0, seed = -1;
        foreach (var scene in cases.EnumerateArray())
        {
            seed++;
            var agents = new RigidAgents<IslandMotion>(new SkyrimCollisionFilter(),false);
            var islands = new List<RigidIsland<IslandMotion>>();
            int n = 0;
            List<(int,int,bool)> searches = [];
            List<(int,int,int)> merges = [];
            var config = scene.GetProperty("settings");
            var bodies = config.EnumerateArray().Select(c =>
                new IslandMotion(ReadFree(c.GetProperty("initial")),c.GetProperty("radius").GetSingle())).ToArray();
            float[]? bases = null;
            float[] Times() => bodies.Select(b => b.Motion.Frame.Sweep!.Value.BaseTime).ToArray();
            var world = new RigidIslands<IslandMotion>(agents)
            {
                Rebased = _ => bases = Times(),
                MinimumIslandSize = scene.TryGetProperty("minimumSize",out var sizeLimit) ? sizeLimit.GetInt32() : 0,
                Searching = (i,size,wake) => searches.Add((Id(i),size,wake)),
                Consolidating = (a,b) => merges.Add((n,Id(a),Id(b)))
            };
            int start = 0;
            foreach (var size in scene.GetProperty("counts").EnumerateArray())
            {
                var key = new object();
                int count = size.GetInt32();
                var members = bodies[start..(start+count)];
                foreach (var b in members)
                    agents.Register(b,new(key,4,2,new(1,.125f,default),() => b.Motion.Frame.Current)
                        { EntityId = config[start++].GetProperty("uid").GetUInt32() });
                islands.Add(world.Add(key,members,default,flags32:5));
            }
            var clock = new PhysicsClock(0,0,scene.GetProperty("tolerance").GetSingle(),Epoch(scene));
            var queue = new ToiQueue(0,0);
            int attempt = 0;
            float fixedStep = scene.GetProperty("fixed").GetSingle();
            float limit = scene.GetProperty("limit").GetSingle();
            PhysicsSelection selection = default;
            int Id(RigidIsland<IslandMotion>? i) => i == null ? -1 : islands.IndexOf(i);
            FreeMotionSettings Settings(IslandMotion b) => new(3,0,0,0,1,limit,limit,b.Radius,new(10000),new(16));
            foreach (var row in scene.GetProperty("rows").EnumerateArray())
            {
                n = 0;
                searches.Clear();
                merges.Clear();
                int events = 0;
                var changes = row.GetProperty("changes");
                void Changed(RigidIsland<IslandMotion> i)
                {
                    var change = changes[events++];
                    if (change[0].GetInt32() != n || change[1].GetInt32() != Id(i))
                        throw new InvalidDataException($"Sleep notification {index}:{n}.");
                    check("B6BC60 live activity",i.Sleeping ? 0 : 1,change[2].GetInt32(),0);
                }
                if (row.TryGetProperty("queued",out var queued) && queued.GetArrayLength() > 0)
                {
                    var a = bodies[queued[0].GetInt32()];
                    var b = bodies[queued[1].GetInt32()];
                    bool sleeping = world.Owner(a).Sleeping && world.Owner(b).Sleeping;
                    world.Queue(new(a,b));
                    world.Drain(merging:world.Consolidating,activity:new(clock.Discrete,selection,m => m,Changed));
                    if (world.Owner(a) != world.Owner(b) || world.Retained(a) != 0 || world.Retained(b) != 0)
                        throw new InvalidDataException("Sleeping merge ownership.");
                    int survivor = row.GetProperty("merges")[0][1].GetInt32();
                    check("B5EF92 sleeping survivor",Id(world.Owner(a)),survivor,0);
                    if (world.Owner(a).Sleeping != sleeping) throw new InvalidDataException("Sleeping merge activity.");
                }
                if (row.TryGetProperty("cancel",out var cancel))
                    foreach (var i in cancel.EnumerateArray())
                    {
                        world.RequestSleep(islands[i.GetInt32()]);
                        world.RequestActive(islands[i.GetInt32()]);
                    }
                foreach (var i in row.GetProperty("wake").EnumerateArray())
                    world.RequestActive(islands[i.GetInt32()]);
                var passes = row.GetProperty("passes");
                float interval = row.GetProperty("interval").GetSingle();
                int count = 0;
                void Solved(RigidIsland<IslandMotion> i, int minimum)
                {
                    var solve = passes[n].GetProperty("solves")[count++];
                    if (Id(i) != solve[0].GetInt32()) throw new InvalidDataException($"Free order {index}:{n}.");
                    check("B6E5AA live minimum",minimum,solve[1].GetInt32(),0);
                }
                void Budget(PhysicsSubstep step, IslandBudget<IslandMotion> budget)
                {
                    var pass = passes[n];
                    CheckMaintenance(pass,step,bases,check);
                    var expected = pass.GetProperty("budget");
                    if (!world.Active.Select(Id).SequenceEqual(pass.GetProperty("active").Deserialize<int[]>()!) ||
                        !world.Inactive.Select(Id).SequenceEqual(pass.GetProperty("inactive").Deserialize<int[]>()!) ||
                        budget.TotalBytes != expected[1].GetInt32() || Id(budget.Largest) != expected[2].GetInt32())
                        throw new InvalidDataException($"Sleep budget {index}:{n}.");
                    check("B6E286 sleeping budget",budget.PeakBytes,expected[0].GetInt32(),0);
                }
                void EndPass()
                {
                    if (count != passes[n].GetProperty("solves").GetArrayLength())
                        throw new InvalidDataException($"Free solves {index}:{n}.");
                    count = 0;
                    n++;
                }
                if (row.TryGetProperty("before",out var before))
                {
                    int visit = 0;
                    void Before(float fraction, float delta)
                    {
                        var e = before[visit++];
                        if (clock.Current != e[2].GetSingle() || clock.Discrete != e[3].GetSingle())
                            throw new InvalidDataException($"Free clock {index}:{n}.");
                        check("104AF64 free retry",fraction,e[0].GetSingle(),0);
                        check("104AF64 free retry",delta,e[1].GetSingle(),0);
                    }
                    int Prepare(PhysicsSubstep step)
                    {
                        bases = Times();
                        var budget = world.Prepare(activity:new(step.Start,selection,b => b,Changed));
                        Budget(step,budget);
                        return budget.PeakBytes;
                    }
                    bool Admit(int peak)
                    {
                        attempt++;
                        bool ok = peak == 0 || (seed+attempt)%7 >= 2;
                        check("B6E295 free admission",ok ? 1 : 0,passes[n].GetProperty("admit").GetBoolean() ? 1 : 0,0);
                        check("B6E295 free admission",(int)queue.Status,passes[n].GetProperty("status").GetInt32(),0);
                        if (!ok) EndPass();
                        return ok;
                    }
                    void Integrate(PhysicsSubstep step)
                    {
                        world.IntegrateFree(step,ref selection,b => b,Settings,Vector3.Zero,true,Solved);
                        EndPass();
                    }
                    clock.AdvanceContinuous(interval,fixedStep,new(queue,0,Before,Integrate,_ => true,
                        _ => throw new InvalidDataException(),() => throw new InvalidDataException())
                    {
                        Memory = new(Prepare,Admit), Rebase = shift => world.RebaseFree(shift,b => b)
                    });
                    var times = row.GetProperty("times");
                    if (visit != before.GetArrayLength() || clock.Current != times[0].GetSingle() ||
                        clock.Discrete != times[1].GetSingle() || clock.LastDelta != times[2].GetSingle() ||
                        clock.Marker != times[3].GetSingle()) throw new InvalidDataException($"Free marker {index}.");
                }
                else foreach (var step in clock.Advance(interval,fixedStep))
                {
                    if (step.Delta == 0) continue;
                    bases = clock.Epoch != null && step.Rebase == null ? Times() : null;
                    Budget(step,world.AdvanceFree(step,ref selection,b => b,Settings,Vector3.Zero,true,Changed,Solved));
                    EndPass();
                }
                var bits = row.GetProperty("selection");
                if (n != passes.GetArrayLength() || events != changes.GetArrayLength() ||
                    !world.Dirty.Select(Id).SequenceEqual(row.GetProperty("dirty").Deserialize<int[]>()!) ||
                    !islands.Select(i => i.Slot < 0 ? -1 : (int)i.Flags32).SequenceEqual(row.GetProperty("flags").Deserialize<int[]>()!) ||
                    selection != new PhysicsSelection(bits[0].GetByte(),bits[1].GetByte(),bits[2].GetByte()))
                    throw new InvalidDataException($"Sleep scheduling {index}.");
                if (row.TryGetProperty("ownership",out var owners))
                {
                    var expectedSearches = row.GetProperty("searches");
                    if (!merges.SequenceEqual(row.GetProperty("merges").EnumerateArray().Select(m =>
                        (m[0].GetInt32(),m[1].GetInt32(),m[2].GetInt32()))) ||
                        searches.Count != expectedSearches.GetArrayLength())
                        throw new InvalidDataException($"Small island merges {index}: {string.Join(',',merges)} vs {row.GetProperty("merges")}; searches {searches.Count} vs {expectedSearches}.");
                    for (int j = 0; j < searches.Count; j++)
                    {
                        var (id,size,wake) = searches[j];
                        var expected = expectedSearches[j];
                        if (id != expected[1].GetInt32() || wake != (expected[0].GetInt32() is 0xb5ec88 or 0xb5ecd1))
                            throw new InvalidDataException($"Small island search {index}:{j}.");
                        check("B62160 consolidation search",size,expected[2].GetInt32(),0);
                    }
                    for (int j = 0; j < bodies.Length; j++)
                    {
                        var i = world.Owner(bodies[j]);
                        if (i.Bodies[owners[j][1].GetInt32()] != bodies[j] || i.Flags31 != owners[j][2].GetByte())
                            throw new InvalidDataException($"Small island slot {index}:{j}.");
                        check("B5EC9A consolidated owner",Id(i),owners[j][0].GetInt32(),0);
                    }
                }
                for (int j = 0; j < bodies.Length; j++)
                {
                    var native = ReadFree(row.GetProperty("states")[j]);
                    if (bodies[j].Motion != native)
                        throw new InvalidDataException($"Sleep world {index}:{j}: {bodies[j].Motion} vs {native}.");
                    check("B838A0 sleeping world",bodies[j].Motion.Phase,native.Phase,0);
                }
                index++;
            }
        }
    }

    private static void IslandSleepCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var scene in cases.EnumerateArray())
        {
            bool linked = scene.TryGetProperty("agents",out var entries);
            List<(RigidAgent<object> Entry,float Old,float New)> warped = [];
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),false)
            {
                Warped = (entry,oldTime,newTime) => warped.Add((entry,oldTime,newTime))
            };
            var world = new RigidIslands<object>(agents);
            var islands = new List<RigidIsland<object>>();
            var initial = scene.GetProperty("initial").GetProperty("states");
            var records = initial.EnumerateArray().Select((r,j) =>
                new IslandMotion(ReadFree(r),scene.GetProperty("radii")[j].GetSingle())).ToArray();
            static RigidPrimitive Shape(int kind) => kind switch
            {
                1 => new(1,.125f,default),
                4 => new(4,.125f,Vector3.One),
                5 => new(5,.125f,Vector3.UnitZ,-Vector3.UnitZ),
                _ => throw new InvalidDataException("Agent shape.")
            };
            foreach (var size in scene.GetProperty("counts").EnumerateArray())
            {
                var key = new object();
                var members = Enumerable.Range(0,size.GetInt32()).Select(_ => new object()).ToArray();
                for (int k = 0; k < members.Length; k++)
                {
                    int kind = linked && islands.Count == 1 ? scene.GetProperty("kinds")[k].GetInt32() : 1;
                    agents.Register(members[k],new(key,0x10004,2,Shape(kind),() => Matrix4x4.Identity));
                }
                islands.Add(world.Add(key,members,default,flags32:5));
            }
            var item = islands[1];
            var handles = item.Bodies.ToList();
            var track = agents.Track(item.Key);
            if (linked)
            {
                foreach (var e in entries.EnumerateArray())
                {
                    var target = new object();
                    agents.Register(target,new(new(),0x20004,0,Shape(e[1].GetInt32()),() => Matrix4x4.Identity) { Fixed = true });
                    agents.Dispatch([],[new(handles[e[0].GetInt32()],target)]);
                    check("C07140 wake slot",track[^1].Route.Slot,e[2].GetInt32(),0);
                    if (track[^1].Route.Slot == 10) track[^1].SetSeparatingTime(e[3].GetSingle());
                }
            }
            var tested = scene.GetProperty("tested");
            var calls = scene.GetProperty("callbacks");
            int visits = 0, called = 0;
            var bits = scene.GetProperty("selection");
            PhysicsSelection selection = new(bits[0].GetByte(),bits[1].GetByte(),bits[2].GetByte());
            float time = scene.GetProperty("time").GetSingle();
            for (int j = 0; j < 2; j++)
                world.AfterSolve(item,scene.GetProperty("minimum").GetInt32(),scene.GetProperty("enabled").GetBoolean());
            if (scene.GetProperty("cancel").GetBoolean()) world.RequestActive(item);
            var pending = scene.GetProperty("pending");
            check("B6E65B pending sleep",world.Dirty.Count,pending[0].GetInt32(),0);
            check("B6E65B pending sleep",item.Flags32,pending[1].GetInt32(),0);
            Prepare(scene.GetProperty("after"));
            if (scene.TryGetProperty("awake",out var awake))
            {
                world.RequestActive(item);
                world.RequestActive(item);
                time += 1.25f;
                Prepare(awake);
            }
            if (called != calls.GetArrayLength() || visits != tested.GetArrayLength())
                throw new InvalidDataException($"Missing activity calls in scene {index}.");
            if (linked)
            {
                var visitsByEntry = scene.GetProperty("visits");
                if (warped.Count != visitsByEntry.GetArrayLength() ||
                    !warped.Where(w => w.Entry.Route.Slot == 1).Select(w => w.Entry.TrackIndex)
                        .SequenceEqual(scene.GetProperty("children").Deserialize<int[]>()!))
                    throw new InvalidDataException($"Agent wake dispatch {index}.");
                for (int j = 0; j < warped.Count; j++)
                {
                    var (entry,oldTime,newTime) = warped[j];
                    var visit = visitsByEntry[j];
                    if (entry != track[visit[0].GetInt32()] || oldTime != visit[1].GetSingle())
                        throw new InvalidDataException($"Agent wake order {index}:{j}.");
                    check("B7F270 wake time",newTime,visit[2].GetSingle(),0);
                }
                for (int j = 0; j < track.Count; j++)
                    if (track[j].SeparatingTime is float stamp)
                        check("C07189 separating timestamp",stamp,scene.GetProperty("stamps")[j].GetSingle(),0);
                    else if (scene.GetProperty("stamps")[j].GetSingle() != entries[j][3].GetSingle())
                        throw new InvalidDataException("Unexpected change at +28 on an untimed agent.");
            }
            index++;

            void Prepare(JsonElement row)
            {
                var budget = world.Prepare(activity:new(time,selection,body =>
                {
                    int j = handles.IndexOf(body);
                    if (!item.Sleeping) check("B869F4 speed veto order",j,tested[visits++].GetInt32(),0);
                    return records[j];
                },i =>
                {
                    var call = calls[called++];
                    if (i != item || i.Slot != call[1].GetInt32()) throw new InvalidDataException("Activity slot.");
                    if (warped.Count != (i.Sleeping ? 0 : track.Count)) throw new InvalidDataException("Wake notification order.");
                    check("B6B930 activity notification",i.Sleeping ? 0xb6bc60 : 0xb6b930,call[0].GetInt32(),0);
                }));
                if (!world.Active.Select(i => islands.IndexOf(i)).SequenceEqual(row.GetProperty("active").Deserialize<int[]>()!) ||
                    !world.Inactive.Select(i => islands.IndexOf(i)).SequenceEqual(row.GetProperty("inactive").Deserialize<int[]>()!) ||
                    islands.Any(i => i.DirtySlot != -1 || (i.Sleeping ? world.Inactive : world.Active)[i.Slot] != i) ||
                    world.Dirty.Count != 0 || item.Flags32 != row.GetProperty("flags").GetByte() ||
                    item.SleepTime != row.GetProperty("time").GetSingle())
                    throw new InvalidDataException($"Activity state {index}.");
                var expected = row.GetProperty("budget");
                check("B58080 awake budget",budget.PeakBytes,expected[0].GetInt32(),0);
                check("B58080 awake budget",budget.TotalBytes,expected[1].GetInt32(),0);
                check("B58080 awake budget",islands.IndexOf(budget.Largest!),expected[2].GetInt32(),0);
                for (int j = 0; j < records.Length; j++)
                {
                    var actual = records[j].Motion;
                    var native = ReadFree(row.GetProperty("states")[j]);
                    if (actual != native)
                        throw new InvalidDataException($"Activity motion {index}:{j}: {actual} vs {native}.");
                    check("C02DC0 sleep motion",actual.Fast.Counter,native.Fast.Counter,0);
                }
            }
        }
    }

    private static void IslandSplitCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var scene in cases.EnumerateArray())
        {
            seed++;
            List<RigidAgent<object>> warped = [];
            bool activity = scene.TryGetProperty("initial",out var initial);
            bool grouping = scene.TryGetProperty("threshold",out var threshold);
            bool consolidate = scene.TryGetProperty("minimum",out var minimum);
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),false)
            {
                Warped = (entry,oldTime,newTime) =>
                {
                    if (oldTime != .5f || newTime != 1.5f) throw new InvalidDataException("Split agent times.");
                    warped.Add(entry);
                }
            };
            RigidIsland<object>[] parts = [];
            List<int> searches = [], merges = [], cleanup = [];
            int Id(RigidIsland<object>? part) => part == null ? -1 : Array.IndexOf(parts,part);
            var world = new RigidIslands<object>(agents)
            {
                MinimumIslandSize = grouping ? threshold.GetInt32() : consolidate ? minimum.GetInt32() : 0,
                Searching = (i,size,wake) => searches.AddRange([Id(i),size,wake ? 1 : 0]),
                Consolidating = (a,b) => merges.AddRange([Id(a),Id(b)])
            };
            var key = new object();
            int n = scene.GetProperty("n").GetInt32();
            var bodies = Enumerable.Range(0,n+1).Select(_ => new object()).ToArray();
            for (int j = 0; j <= n; j++)
                agents.Register(bodies[j],new(j == n ? new object() : key,(uint)((j+1)<<16)|4,2,
                    new(1,.125f,default),() => Matrix4x4.Identity)
                    { Fixed = j == n, EntityId = activity && j < n ? initial[j].GetProperty("uid").GetUInt32() : 0 });
            var lists = bodies.ToDictionary(b => b,_ => new List<IslandMaster<object>>());
            foreach (var e in scene.GetProperty("masters").EnumerateArray())
            {
                var b = bodies[e[0].GetInt32()];
                lists[b].Add(new(b,bodies[e[1].GetInt32()],e[2].GetInt32(),e[3].GetInt32(),e[4].GetInt32()));
            }
            var queries = scene.GetProperty("queries").EnumerateArray()
                .Select(q => q.EnumerateArray().Select(i => bodies[i.GetInt32()]).ToArray()).ToArray();
            var actions = queries.Select(_ => new object()).ToArray();
            var u = scene.GetProperty("usage");
            var home = world.Add(key,bodies[..n],new(u[0].GetInt32(),u[1].GetInt32(),u[2].GetInt32(),
                u[3].GetInt32(),u[4].GetInt32()),scene.GetProperty("flags").GetByte(),5,actions,scene.GetProperty("phase").GetByte());
            if (scene.GetProperty("pending").GetBoolean()) world.RequestSleep(home);
            agents.Dispatch([],scene.GetProperty("links").EnumerateArray()
                .Select(p => new SweepPair<object>(bodies[p[0].GetInt32()],bodies[p[1].GetInt32()])));
            var original = agents.Track(key).ToArray();
            List<int> calls = [], edges = [], moves = [], mapping = [];
            IslandActivity<object>? counters = null;
            if (grouping && scene.GetProperty("deactivation").GetBoolean())
            {
                var select = scene.GetProperty("selection");
                var history = scene.GetProperty("counters").EnumerateArray().Select(c =>
                    new IslandMotion(new FreeMotion { Fast = new() { Counter = c[0].GetUInt16() },
                        Slow = new() { Counter = c[1].GetUInt16() } },1)).ToArray();
                counters = new(0,new(select[0].GetByte(),select[1].GetByte(),0),b => history[Array.IndexOf(bodies,b)]);
            }
            int visits = 0;
            IReadOnlyList<object> Entities(object a)
            {
                int id = Array.IndexOf(actions,a);
                calls.Add(id);
                return queries[id];
            }
            void Edge(int a,int b) { edges.Add(a); edges.Add(b); }
            void Move(bool compact) => moves.Add(compact ? 0xb603d9 : 0xb60562);
            if (scene.TryGetProperty("trace",out var trace))
            {
                int cursor = 0, probes = 0;
                int target = scene.GetProperty("target").GetInt32(), cutoff = scene.GetProperty("cutoff").GetInt32();
                void Observe(string kind, params int[] values)
                {
                    var item = trace[cursor++];
                    if (item[0].GetString() != kind || item.GetArrayLength() != values.Length+2)
                        throw new InvalidDataException($"Watchdog {seed}:{cursor} {kind} vs {item}.");
                    string label = "B7C320 island "+kind;
                    check(label,world.MinimumIslandSize,item[1].GetInt32(),0);
                    for (int j = 0; j < values.Length; j++) check(label,values[j],item[j+2].GetInt32(),0);
                }
                IslandBudget<object> Scan(PhysicsSubstep step)
                {
                    var result = world.Prepare(activity:counters);
                    var part = result.Largest!;
                    Observe("scan",result.PeakBytes,result.TotalBytes,part.Slot,part.Flags31);
                    return result;
                }
                bool Probe(int bytes)
                {
                    bool ok = ++probes > 1 && (bytes <= target || probes >= cutoff);
                    Observe("probe",bytes,ok ? 1 : 0);
                    return ok;
                }
                var memory = world.CreateSolverMemory(Scan,Probe,b => lists[b],Entities,_ => counters,
                    part => { visits++; Observe("split",part.Slot); },
                    (part,ok) => Observe("connected",part.Slot,ok ? 1 : 0),Edge,Move,mapping.AddRange);
                var clock = new PhysicsClock(0,0,0);
                clock.AdvanceContinuous(.125f,.125f,new(new(0,0),0,(_,_) => {},
                    _ => check("B7C47C restored threshold",world.MinimumIslandSize,threshold.GetInt32(),0),
                    _ => true,_ => throw new InvalidDataException(),() => throw new InvalidDataException())
                {
                    Memory = memory,
                    Watchdog = new(() => true,() => throw new InvalidDataException(),
                        (peak,attempt) => Observe("reduce",peak,attempt))
                });
                if (cursor != trace.GetArrayLength()) throw new InvalidDataException($"Short watchdog trace {seed}.");
            }
            else world.SplitActive(scene.GetProperty("enabled").GetBoolean(),b => lists[b],Entities,
                _ => visits++,Edge,Move,counters,mapping.AddRange);
            void Match(string label, IEnumerable<int> values, JsonElement expected)
            {
                var actual = values.ToArray();
                if (!actual.SequenceEqual(expected.EnumerateArray().Select(v => v.GetInt32())))
                    throw new InvalidDataException($"{label} seed {seed}: {string.Join(',',actual)} vs {expected}.");
                for (int j = 0; j < actual.Length; j++) check(label,actual[j],expected[j].GetInt32(),0);
            }
            check("B608C0 maintenance visit",visits,trace.ValueKind == JsonValueKind.Array
                ? trace.EnumerateArray().Count(t => t[0].GetString() == "split")
                : scene.GetProperty("visited").GetBoolean() ? 1 : 0,0);
            if (grouping) Match("C12900 split grouping",mapping,scene.GetProperty("remap"));
            Match("B7BFFC action queries",calls,scene.GetProperty("calls"));
            int k = 0;
            foreach (var pair in scene.GetProperty("edges").EnumerateArray())
                Match("C125B0 union order",[edges[k++],edges[k++]],pair);
            if (k != edges.Count) throw new InvalidDataException($"Extra edges {seed}.");
            Match("C06F60 split copies",moves,scene.GetProperty("moves"));
            Match("B6095B split requests",world.Dirty.Select(i => i!.Slot),scene.GetProperty("dirty"));
            var active = scene.GetProperty("active");
            if (world.Active.Count != active.GetArrayLength() || world.Active[0] != home)
                throw new InvalidDataException($"Split count {seed}.");
            void MatchPart(RigidIsland<object> part,JsonElement expected)
            {
                var usage = part.Usage;
                Match("C12AA0 split bodies",part.Bodies.Select(b => Array.IndexOf(bodies,b)),expected.GetProperty("bodies"));
                Match("B6014C split usage",[usage.Peak,usage.Schema,usage.Results,usage.Scratch,usage.Constraints,
                    part.Phase,part.Flags31,part.Flags32],expected.GetProperty("usage"));
                Match("B6022D split actions",part.Actions.Select(a => Array.IndexOf(actions,a)),expected.GetProperty("actions"));
                var track = agents.Track(part.Key);
                Match("B60562 split tracks",track.Select(e => Array.IndexOf(original,e)),expected.GetProperty("track"));
                if (part.Bodies.Any(b => world.Owner(b) != part) || part.DirtySlot >= 0 && world.Dirty[part.DirtySlot] != part)
                    throw new InvalidDataException($"Split ownership {seed}.");
                for (int j = 0; j < track.Count; j++)
                {
                    var e = track[j];
                    if (e.Island != part.Key || e.TrackIndex != j || agents.Links(e.First)[e.FirstIndex] != e ||
                        agents.Links(e.Second)[e.SecondIndex] != e) throw new InvalidDataException($"Split link {seed}.");
                }
            }
            foreach (var part in world.Active) MatchPart(part,active[part.Slot]);
            if (!activity) continue;
            parts = world.Active.ToArray();
            var motions = initial.EnumerateArray().Select(s => new IslandMotion(ReadFree(s.GetProperty("state")),1)).ToArray();
            float time = .5f;
            foreach (var pass in scene.GetProperty("passes").EnumerateArray())
            {
                warped.Clear();
                searches.Clear();
                merges.Clear();
                cleanup.Clear();
                List<int> tests = [];
                int notified = 0;
                var changes = pass.GetProperty("changes");
                foreach (var id in pass.GetProperty("offers").EnumerateArray()) world.RequestActive(parts[id.GetInt32()]);
                var budget = world.Prepare(i => cleanup.Add(Id(i)),new(time,new(2,1,9),body =>
                {
                    int id = Array.IndexOf(bodies,body);
                    if (!world.Owner(body).Sleeping) tests.Add(id);
                    return motions[id];
                },i => Match("B6BC60 split notifications",[Array.IndexOf(parts,i),i.Flags32,i.Slot],changes[notified++])));
                if (notified != changes.GetArrayLength() || world.Dirty.Count != 0 || parts.Any(p => p.DirtySlot != -1))
                    throw new InvalidDataException("Split dirty list.");
                Match("B61CBB split activity",parts.Select(p => p.Slot < 0 ? -1 : (int)p.Flags32),pass.GetProperty("flags"));
                if (consolidate)
                {
                    void Sequence(string label,List<int> actual,string field)
                    {
                        int index = 0;
                        foreach (var item in pass.GetProperty(field).EnumerateArray())
                        {
                            int count = item.GetArrayLength();
                            Match(label,actual.GetRange(index,count),item);
                            index += count;
                        }
                        if (index != actual.Count) throw new InvalidDataException($"Extra {field} in {seed}.");
                    }
                    Sequence("B62160 split searches",searches,"searches");
                    Sequence("B5EF36 split consolidation",merges,"merges");
                    Match("B61BF3 split cleanup",cleanup,pass.GetProperty("cleanup"));
                    int slot = 0;
                    foreach (var part in world.Active.Concat(world.Inactive))
                        MatchPart(part,pass.GetProperty("slots")[slot++]);
                }
                Match("B869F4 split speed tests",tests,pass.GetProperty("tests"));
                Match("C07140 split wake",warped.Select(e => Array.IndexOf(original,e)),pass.GetProperty("warped"));
                Match("B5EB5D split active",world.Active.Select(i => Array.IndexOf(parts,i)),pass.GetProperty("active"));
                Match("B5EDEB split inactive",world.Inactive.Select(i => Array.IndexOf(parts,i)),pass.GetProperty("inactive"));
                Match("B58080 split budget",[budget.PeakBytes,budget.TotalBytes,Array.IndexOf(parts,budget.Largest!)],
                    pass.GetProperty("budget"));
                for (int j = 0; j < n; j++)
                {
                    var state = ReadFree(pass.GetProperty("states")[j]);
                    if (motions[j].Motion != state) throw new InvalidDataException($"Split motion {seed}:{time}:{j}.");
                    check("C02DC0 split motion",motions[j].Motion.Fast.Counter,state.Fast.Counter,0);
                }
                time++;
            }
        }
    }

    private static void IslandMergeCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var scene in cases.EnumerateArray())
        {
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),false);
            var world = new RigidIslands<object>(agents);
            var bodies = new List<object>();
            var keys = new List<object>();
            var actions = new List<object>();
            var registered = new List<RigidIsland<object>>();
            foreach (var spec in scene.GetProperty("islands").EnumerateArray())
            {
                var key = new object();
                keys.Add(key);
                bool scheduled = spec.GetArrayLength() > 7;
                var slots = new List<object?>();
                if (scheduled)
                    foreach (var id in spec[9].EnumerateArray())
                    {
                        if (id.GetInt32() < 0) slots.Add(null);
                        else
                        {
                            if (id.GetInt32() != actions.Count) throw new InvalidDataException("Action identity.");
                            actions.Add(new());
                            slots.Add(actions[^1]);
                        }
                    }
                var members = new object[spec[0].GetInt32()];
                for (int j = 0; j < members.Length; j++)
                {
                    var body = members[j] = new object();
                    bodies.Add(body);
                    agents.Register(body,new(key,(uint)(bodies.Count<<16)|4,2,new(1,.125f,default),() => Matrix4x4.Identity)
                        { EntityId = scheduled && j == 0 ? spec[8].GetUInt32() : 0 });
                }
                registered.Add(world.Add(key,members,new(spec[1].GetInt32(),spec[2].GetInt32(),spec[3].GetInt32(),
                    spec[4].GetInt32(),scheduled ? spec[7].GetInt32() : members.Length-1),
                    spec[5].GetByte(),spec[6].GetByte(),slots));
            }
            SweepPair<object> Pair(JsonElement p) => new(bodies[p[0].GetInt32()],bodies[p[1].GetInt32()]);
            void Match(string label, JsonElement expected, params int[] actual)
            {
                if (actual.Length != expected.GetArrayLength()) throw new InvalidDataException(label);
                for (int k = 0; k < actual.Length; k++) check(label,actual[k],expected[k].GetInt32(),0);
            }
            agents.Dispatch([],scene.GetProperty("initial").EnumerateArray().Select(Pair),merge:world.Queue);
            foreach (var row in scene.GetProperty("rounds").EnumerateArray())
            {
                if (row.TryGetProperty("marks",out var marks))
                    foreach (var mark in marks.EnumerateArray()) world.RequestActive(registered[mark.GetInt32()]);
                var queued = row.GetProperty("queued");
                var added = row.GetProperty("added");
                bool mixed = row.TryGetProperty("commands",out var commands);
                int prefix = mixed ? row.GetProperty("prefix").GetInt32() : 0;
                void Enqueue(JsonElement command)
                {
                    byte Arg(int index) => command.GetArrayLength() > index ? command[index].GetByte() : (byte)0;
                    world.QueueBody(new((RigidRequestKind)Arg(0),bodies[command[1].GetInt32()],Arg(2),Arg(3),Arg(4)));
                }
                for (int i = 0; i < prefix; i++) Enqueue(commands[i]);
                int offered = 0;
                agents.Dispatch([],added.EnumerateArray().Select(Pair),merge:pair =>
                {
                    if (pair != Pair(queued[offered++])) throw new InvalidDataException("Agent merge order.");
                    world.Queue(pair);
                });
                if (offered != added.GetArrayLength()) throw new InvalidDataException("Missing agent merge.");
                while (offered < queued.GetArrayLength()) world.Queue(Pair(queued[offered++]));
                if (mixed)
                    for (int i = prefix; i < commands.GetArrayLength(); i++) Enqueue(commands[i]);
                check("B7F71D operation capacity",world.Capacity,row.GetProperty("capacity").GetInt32(),0);
                Match("B7F6BB retained endpoints",row.GetProperty("refs"),bodies.Select(world.Retained).ToArray());
                var blocked = row.GetProperty("blocked").EnumerateArray().Select(e => bodies[e.GetInt32()]).ToHashSet();
                var visits = row.GetProperty("visits");
                var merges = row.GetProperty("merges");
                int v = 0, m = 0;
                int seen = 0, delivered = 0, released = 0, child = 0;
                RigidServices<object>? services = null;
                if (mixed)
                {
                    var detached = row.GetProperty("detached").EnumerateArray().Select(e => bodies[e.GetInt32()]).ToHashSet();
                    var children = row.GetProperty("children");
                    check("B7F51D request storage",world.RequestCapacity,row.GetProperty("storage").GetInt32(),0);
                    check("B7F54E outstanding operations",world.OperationCount,commands.GetArrayLength()+offered,0);
                    services = new(body => !detached.Contains(body),request =>
                    {
                        int op = (int)request.Kind, id = bodies.IndexOf(request.Body);
                        int[] actual = request.Kind switch
                        {
                            RigidRequestKind.Motion => [op,id,request.First,request.Second,request.Third],
                            RigidRequestKind.Filter => [op,id,request.First,request.Second],
                            RigidRequestKind.Moved => [op,id],
                            _ => throw new InvalidDataException()
                        };
                        Match("B7FB2B body dispatch",row.GetProperty("delivered")[delivered++],actual);
                        if (child < children.GetArrayLength()) Enqueue(children[child++]);
                    })
                    {
                        Visit = request =>
                        {
                            if (world.Pending != 0) throw new InvalidDataException("Expected a detached operation array.");
                            Match("B7FB10 detached requests",row.GetProperty("seen")[seen++],(int)request.Kind,
                                bodies.IndexOf(request.Body),world.OperationDepth,world.Retained(request.Body),
                                world.Owner(request.Body).Slot,v);
                        },
                        Releasing = body => Match("B80126 request release",row.GetProperty("released")[released++],
                            bodies.IndexOf(body),world.OperationDepth,world.Retained(body))
                    };
                }
                world.Drain(body => !blocked.Contains(body),
                    p => Match("B7FA83 operation order",visits[v++],bodies.IndexOf(p.Moving),bodies.IndexOf(p.Other)),
                    (a,b) => Match("B5EF36 merge choice",merges[m++],keys.IndexOf(a.Key),keys.IndexOf(b.Key)),services:services);
                if (mixed)
                {
                    if (seen != row.GetProperty("seen").GetArrayLength() || delivered != row.GetProperty("delivered").GetArrayLength() ||
                        released != seen || world.OperationDepth != 0) throw new InvalidDataException("Body dispatch count.");
                    check("B80139 residual operations",world.OperationCount,row.GetProperty("residual").GetInt32(),0);
                    check("B7F51D request storage",world.RequestCapacity,row.GetProperty("storage").GetInt32(),0);
                    if (world.OperationCount != 0) world.Drain();
                }
                var active = row.GetProperty("active");
                if (v != visits.GetArrayLength() || m != merges.GetArrayLength() || world.Pending != 0 ||
                    bodies.Any(b => world.Retained(b) != 0) || world.Active.Count != active.GetArrayLength())
                    throw new InvalidDataException("Island drain count.");
                for (int i = 0; i < world.Active.Count; i++)
                {
                    var island = world.Active[i];
                    var expected = active[i];
                    if (island.Slot != i || island.Bodies.Any(b => world.Owner(b) != island))
                        throw new InvalidDataException("Stale island slot.");
                    check("B5F2BB active island order",keys.IndexOf(island.Key),expected[0].GetInt32(),0);
                    Match("B5F064 island body order",expected[1],island.Bodies.Select(b => bodies.IndexOf(b)).ToArray());
                    var track = agents.Track(island.Key);
                    if (track.Count != expected[2].GetArrayLength()) throw new InvalidDataException("Agent count.");
                    for (int j = 0; j < track.Count; j++)
                    {
                        var e = track[j];
                        if (e.Island != island.Key || e.TrackIndex != j || agents.Links(e.First)[e.FirstIndex] != e ||
                            agents.Links(e.Second)[e.SecondIndex] != e) throw new InvalidDataException("Stale agent slot.");
                        Match("C05AA0 migrated track",expected[2][j],bodies.IndexOf(e.First),bodies.IndexOf(e.Second),
                            e.FirstIndex,e.SecondIndex);
                    }
                    var usage = island.Usage;
                    int[] fields = [usage.Peak,usage.Schema,usage.Results,usage.Scratch,usage.Constraints,island.Flags31,island.Flags32];
                    for (int j = 0; j < fields.Length; j++)
                        check("B7C160 merged accounting",fields[j],expected[j+3].GetInt32(),0);
                }
                if (!row.TryGetProperty("budget",out var expectedBudget)) continue;
                int Id(RigidIsland<object>? island) => island == null ? -1 : registered.IndexOf(island);
                Match("B61F30 dirty slots",row.GetProperty("dirty"),world.Dirty.Select(Id).ToArray());
                var dirty = world.Dirty.ToList();
                foreach (var island in world.Active)
                {
                    if (island.DirtySlot != dirty.IndexOf(island)) throw new InvalidDataException("Dirty slot.");
                    Match("B5F0E2 migrated actions",row.GetProperty("slots")[island.Slot],
                        [island.ActionCapacity,..island.Actions.Select(a => a == null ? -1 : actions.IndexOf(a))]);
                }
                List<int> popped = [];
                var budget = world.Prepare(i => popped.Add(Id(i)));
                Match("B61BF3 dirty order",row.GetProperty("cleanup"),popped.ToArray());
                Match("B58080 serial budget",expectedBudget,budget.PeakBytes,budget.TotalBytes,Id(budget.Largest));
                if (world.Dirty.Count != 0 || registered.Any(i => i.DirtySlot != -1) ||
                    world.Active.Any(i => (i.Flags31&48) != 0)) throw new InvalidDataException("Dirty cleanup.");
                var calls = row.GetProperty("calls");
                int called = 0;
                world.DispatchActions(new(1,.125f,0,0,.125f),(i,a,_) =>
                    Match("B6E857 action order",calls[called++],Id(i),actions.IndexOf(a)));
                if (called != calls.GetArrayLength()) throw new InvalidDataException("Missing action call.");
            }
        }
    }

    private static void ToiFrameCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var scene in cases.EnumerateArray())
        {
            seed++;
            float start = scene.GetProperty("start").GetSingle();
            var clock = new PhysicsClock(start,start,scene.GetProperty("tolerance").GetSingle(),PhysicsEpoch.Default);
            var queue = new ToiQueue(32,start);
            int collision = 0, solved = 0, frame = -1, cursor = 0;
            bool memory = scene.TryGetProperty("guarded",out var guarded);
            bool watchdog = memory && guarded.GetBoolean();
            int probes = 0, reserves = 0, schema = 0;
            JsonElement events = default;
            void Visit(string label,params float[] values)
            {
                var call = events[cursor++];
                if (call[0].GetString() != label || call.GetArrayLength() != values.Length+1)
                    throw new InvalidDataException($"TOI frame {seed}:{frame}:{cursor} {label} vs {call}.");
                for (int j = 0; j < values.Length; j++)
                {
                    if (values[j] != call[j+1].GetSingle())
                        throw new InvalidDataException($"TOI frame {seed}:{frame}:{cursor} {label} {string.Join(',',values)} vs {call}.");
                    check("104AF64 continuous "+label,values[j],call[j+1].GetSingle(),0);
                }
            }
            var listeners = new ContactListeners
            {
                World = [new(RemoveToi:(e,_) => Visit("remove",e.Properties.Span[0],queue.Pending.Count))]
            };
            var pair = new ToiPair(new(new object(),0),new(new object(),0),listeners,false);
            var reports = new JointReports(0);
            MotorConstraint collisionJoint = new(true,false,true,[null],null);
            MotorConstraint responseJoint = new(true,false,true,[null],null);
            reports.Violations.Add(joint => Visit("pivot",joint == collisionJoint ? 0 : 1,
                reports.Queued,(int)queue.Status,clock.Current,clock.Discrete));
            bool Collide(ToiInterval step)
            {
                reports.Queue(collisionJoint);
                bool fail = (++collision+seed)%7 < 2 || memory && seed%8 == 4 && collision <= 12;
                Visit("collide",step.Start,step.End,step.Duration,step.InverseDuration,(int)queue.Status,fail ? 1 : 0);
                ReadOnlySpan<float> fractions = [.875f,.25f,1,.5f];
                for (int j = 0; j < (fail ? 2 : 4); j++)
                {
                    var p = new byte[60];
                    p[0] = checked((byte)(4*collision+j));
                    // The fixture supplies collision records by rounding
                    // Python's fractional timestamp once on store.
                    float time = (float)(step.Start+(double)step.Duration*fractions[j]);
                    queue.Add(pair,time,-1,default,default,p);
                }
                return !fail;
            }
            bool Resolve(ToiResolution hit)
            {
                reports.Queue(responseJoint);
                bool fail = (++solved+seed)%13 == 0;
                Visit("resolve",hit.Contact.Properties.Span[0],clock.Current,hit.Delta,hit.End,fail ? 1 : 0);
                return !fail;
            }
            Action<ToiInterval> Post(int i) => step =>
                Visit("post",i,(int)queue.Status,clock.CollisionComplete ? 1 : 0,clock.Discrete,
                    step.Start,step.End,step.Duration,step.InverseDuration);
            PhysicsSubstep interval = default;
            int Prepare(PhysicsSubstep step)
            {
                interval = step;
                Visit("prepare",(int)queue.Status,schema);
                return new IslandUsage(0,schema,0,3*frame,4*seed).Required(1);
            }
            bool Available(int peak)
            {
                bool ok = (++probes+seed)%9 >= (watchdog ? 5 : 2);
                Visit("probe",peak,(int)queue.Status,clock.CollisionComplete ? 1 : 0,ok ? 1 : 0,
                    interval.Start,interval.End,interval.Duration,interval.InverseDuration);
                return ok;
            }
            bool Reserve()
            {
                bool ok = (++reserves+seed)%3 != 0;
                Visit("reserve",1024*(seed+frame+1),(int)queue.Status,ok ? 1 : 0);
                return ok;
            }
            void Reduce(int peak, int attempt)
            {
                Visit("reduce",peak,attempt);
                schema = schema/32*16;
            }
            var pass = new ContinuousPass(queue,0,
                (fraction,delta) =>
                {
                    schema = 16*(seed+frame+1);
                    Visit("before",fraction,delta,clock.Current,clock.Discrete,(int)queue.Status,reports.Queued);
                },
                step =>
                {
                    if (memory) Visit("integrate",step.Start,step.End,step.Duration,step.InverseDuration,(int)queue.Status);
                    else Visit("integrate",step.Start,step.End,step.Duration,step.InverseDuration);
                },Collide,Resolve,
                () => Visit("refresh",(int)queue.Status,queue.Pending.Count))
            {
                Memory = memory ? new(Prepare,Available) : null,
                Watchdog = watchdog ? new(Reserve,
                    () => Visit("recover",(int)queue.Status,queue.Pending.Count,reports.Queued),Reduce) : null,
                Rebase = shift => Visit("shift",shift.Offset,queue.Pending.Count),
                PostCollision = [Post(0),null,Post(1),Post(2)],
                Reports = reports
            };
            var slots = pass.PostSimulation;
            Action Marker(int i) => () =>
            {
                Visit("marker",i,slots.Count,(int)queue.Status,queue.Pending.Count,queue.Processed,
                    clock.Current,clock.Discrete,clock.LastDelta,clock.Marker);
                if (frame != 0 || i != 3) return;
                switch (seed%4)
                {
                    case 0: slots.RemoveAt(0); break;
                    case 1: slots[2] = null; break;
                    case 2: slots.Add(Marker(4)); break;
                    case 3: slots.RemoveAt(4); break;
                }
            };
            slots.AddRange([Marker(0),null,Marker(1),Marker(2),Marker(3)]);
            foreach (var row in scene.GetProperty("rows").EnumerateArray())
            {
                frame++;
                cursor = 0;
                events = row.GetProperty("events");
                clock.AdvanceContinuous(row.GetProperty("interval").GetSingle(),row.GetProperty("fixed").GetSingle(),pass);
                var times = row.GetProperty("times");
                var pending = row.GetProperty("pending");
                if (cursor != events.GetArrayLength() || pending.GetArrayLength() != queue.Pending.Count ||
                    queue.Interrupted || queue.Processed != solved || clock.Current != queue.Current || !clock.CollisionComplete)
                    throw new InvalidDataException($"Continuous frame {seed}:{frame}.");
                float[] actual = [clock.Current,clock.Discrete,clock.LastDelta,clock.Marker];
                for (int j = 0; j < actual.Length; j++)
                    check("10D4310 frame times",actual[j],times[j].GetSingle(),0);
                for (int j = 0; j < queue.Pending.Count; j++)
                {
                    check("10D4310 frame queue",queue.Pending[j].Time,pending[j][0].GetSingle(),0);
                    check("10D4310 frame queue",queue.Pending[j].Properties.Span[0],pending[j][1].GetByte(),0);
                }
            }
        }
    }

    private static void ToiLimitCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var scene in cases.EnumerateArray())
        {
            int capacity = scene.GetProperty("capacity").GetInt32(), stop = scene.GetProperty("stop").GetInt32();
            int fail = scene.GetProperty("fail").GetInt32(), solved = 0, attempt = 0, cursor = 0, id = 0;
            var queue = new ToiQueue(capacity,1);
            JsonElement events = default;
            void Visit(string label,params float[] values)
            {
                var call = events[cursor++];
                if (call[0].GetString() != label || call.GetArrayLength() != values.Length+1)
                    throw new InvalidDataException($"TOI retry {attempt}: {label} vs {call}.");
                for (int i = 0; i < values.Length; i++)
                    check("10D5600 TOI visits",values[i],call[i+1].GetSingle(),0);
            }
            var listeners = new ContactListeners
            {
                World = [new(RemoveToi:(e,_) => Visit("cancel",e.Properties.Span[0],queue.Pending.Count))]
            };
            var pair = new ToiPair(new(new object(),0),new(new object(),0),listeners,false);
            var tracks = scene.GetProperty("tracks").EnumerateArray().Select(part =>
                part.EnumerateArray().Select(length =>
                {
                    var values = Enumerable.Range(id,length.GetInt32()).ToArray();
                    id += values.Length;
                    return values;
                }).ToArray()).ToArray();
            int[] active = Enumerable.Range(0,tracks.Length).ToArray();
            bool Collide(ToiInterval interval)
            {
                var times = scene.GetProperty("times")[attempt];
                // 10D5600 receives the step before issuing cancellation
                // callbacks. Check the rebuilt interval independently.
                var collision = events[attempt == 0 ? 0 : 1];
                check("B6DCE7 TOI interval",interval.Start,collision[1].GetSingle(),0);
                check("B6DCE7 TOI interval",interval.End,collision[2].GetSingle(),0);
                check("B6DCE7 TOI interval",interval.Duration,collision[3].GetSingle(),0);
                check("B6DCE7 TOI interval",interval.InverseDuration,collision[4].GetSingle(),0);
                return interval.Visit<int,int>(() => active,(_,k) =>
                {
                    Visit("bounds",k);
                    return attempt != 2 || fail != -2-k;
                },() => { },(k,type) => tracks[k][2-type],(_,_,j) =>
                {
                    Visit("query",j);
                    if (attempt == 2 && j == fail) return false;
                    float time = times[j].GetSingle();
                    if (time == -1) return true;
                    var p = new byte[60];
                    p[0] = (byte)(j+64*attempt);
                    if (!queue.TryAdd(pair,time,-1,default,default,p)) Visit("full",queue.Pending.Count);
                    return true;
                });
            }
            foreach (var row in scene.GetProperty("rows").EnumerateArray())
            {
                events = row.GetProperty("events");
                cursor = 0;
                void Begin()
                {
                    if (events[cursor++][0].GetString() != "collision") throw new InvalidDataException("TOI retry start.");
                }
                if (attempt == 0)
                {
                    Begin();
                    if (!Collide(new(1,1.125f))) throw new InvalidDataException("Unexpected initial query failure.");
                }
                else if (!queue.Interrupted || queue.Retry(1.125f,() =>
                {
                    Visit("refresh",queue.Pending.Count);
                    Begin();
                },Collide))
                {
                    queue.AdvanceUntil(1.09375f,1.125f,.125f,0,hit =>
                    {
                        Visit("resolve",hit.Contact.Properties.Span[0]);
                        return ++solved != stop;
                    });
                }
                var pending = row.GetProperty("pending");
                if (cursor != events.GetArrayLength() || pending.GetArrayLength() != queue.Pending.Count)
                    throw new InvalidDataException($"TOI retry counts at {attempt}.");
                check("10D5B1C TOI status",queue.Interrupted ? 3 : 0,row.GetProperty("status").GetInt32(),0);
                check("10D5B1C TOI status",queue.Current,row.GetProperty("current").GetSingle(),0);
                check("10D5B1C TOI status",queue.Processed,row.GetProperty("count").GetInt32(),0);
                for (int i = 0; i < queue.Pending.Count; i++)
                {
                    check("10D5B1C TOI status",queue.Pending[i].Time,pending[i][0].GetSingle(),0);
                    check("10D5B1C TOI status",queue.Pending[i].Properties.Span[0],pending[i][1].GetInt32(),0);
                }
                attempt++;
            }
        }
    }

    private static byte PredictiveBodyClass(byte quality) => quality switch
    {
        2 => 3, 3 => 9, 4 => 4, 5 => 5, 6 => 8, _ => throw new InvalidDataException()
    };

    private static void ToiCastCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var row in cases.EnumerateArray())
        {
            seed++;
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),true);
            object island = new(), left = new(), right = new();
            var shapes = row.GetProperty("shapes");
            var motions = row.GetProperty("motions");
            byte q = row.GetProperty("quality").GetByte();
            bool integrated = row.TryGetProperty("initial",out var initial);
            var moving = integrated ? ReadFree(initial) : default;
            var obstacle = new FreeMotion { Frame = ReadBody(motions[1])!.Value };
            agents.Register(left,new(island,4,PredictiveBodyClass(q),ReadPrimitive(shapes[0]),
                () => integrated ? moving.Frame.Current : BodyMatrix(motions[0])) { EntityId = 1 });
            agents.Register(right,new(island,4,0,ReadPrimitive(shapes[1]),() => obstacle.Frame.Current)
                { Fixed = obstacle.Frame.Sweep!.Value.InverseDelta == 0, EntityId = 2 });
            agents.Dispatch([],[new(left,right)]);
            var link = agents.Track(island).Single();
            var step = row.GetProperty("step");
            ToiInterval interval = new(step[0].GetSingle(),step[1].GetSingle());
            float levels = row.GetProperty("levels")[Math.Min((int)q,5)-2].GetSingle();
            GskBody Body(int i)
            {
                var m = motions[i];
                return new(ReadBody(m)!.Value.Sweep!.Value,m[39].GetSingle(),m[40].GetSingle(),shapes[i][1].GetSingle())
                    { AngularDelta = SweepVector(m,36) };
            }
            void Exact(string name, float actual, float expected)
            {
                if (actual != expected)
                    throw new InvalidDataException($"{name} {seed}: {actual:R} vs {expected:R}.");
                check(name,actual,expected,0);
            }
            void Series(string name, string key, List<float> actual)
            {
                int count = row.TryGetProperty(key,out var expected) ? expected.GetArrayLength() : 0;
                for (int i = 0; i < Math.Min(count,actual.Count); i++) Exact(name,actual[i],expected[i].GetSingle());
                if (count != actual.Count) throw new InvalidDataException($"{key} {seed}: {actual.Count} vs {count}.");
            }
            GskCastTrace trace = new();
            var hit = agents.CastCapsuleBox(link,Body(0),Body(1),interval,.05f,
                new(q,levels,.1f) { MaxVelocity = row.GetProperty("speed").GetSingle() },out var prediction,trace);
            Series("C9B751 conservative advance","steps",trace.Steps);
            Series("C9B6F5 angular limit","angular",trace.AngularLimits);
            Series("C9BA47 refinement","refine",trace.Refinements.Select(x => x.Fraction).ToList());
            int j = 0;
            foreach (var sample in trace.Refinements)
            {
                var values = row.GetProperty("local")[j++];
                for (int i = 0; i < 7; i++)
                    Exact("C9BC26 local contact",i < 4 ? sample.LocalPlane[i] : sample.Point[i-4],values[i].GetSingle());
            }
            bool discovery = row.TryGetProperty("events",out var events);
            bool queued = row.TryGetProperty("hit",out var native);
            if (trace.AdjustedSpeed != (row.TryGetProperty("calls",out var calls) &&
                calls.EnumerateArray().Any(x => x.GetString() == "0xc9c970")) ||
                prediction.Search.HasValue != row.TryGetProperty("search",out _) ||
                hit.HasValue != (discovery ? events.GetArrayLength() > 0 : queued))
                throw new InvalidDataException($"TOI cast path {seed}.");
            void Cache(JsonElement state, string name)
            {
                var plane = state.GetProperty("plane");
                Exact(name,link.SeparatingTime!.Value,plane[0].GetSingle());
                for (int i = 0; i < 4; i++) Exact(name,link.SeparatingNormal[i],plane[i+1].GetSingle());
                var f = link.GskCache!.Value;
                int[] ids = [f.V0,f.V1,f.V2,f.V3,f.CountA,f.CountB];
                for (int i = 0; i < 6; i++) Exact(name,ids[i],state.GetProperty("cache")[i].GetInt32());
            }
            if (integrated)
                agents.FinishCapsuleBox(link,.05f,.1f,.1f,_ => throw new InvalidDataException("Expected a clear endpoint."));
            Cache(row,integrated ? "C9A905 end cache" : "C9C52F cast cache");
            if (!hit.HasValue) continue;
            ContactMaterial Material(int i)
            {
                var m = row.GetProperty("materials")[i];
                return new(0,m[0].GetSingle(),m[1].GetSingle(),0);
            }
            var queue = new ToiQueue(1,interval.Start);
            ToiPair pair = new(new(left,1),new(right,2),new(),link.Route.Quality == 2);
            int cursor = 0;
            if (discovery)
            {
                var lists = new[] { pair.Listeners.World,pair.Listeners.First,pair.Listeners.Second };
                for (int i = 0; i < lists.Length; i++)
                {
                    lists[i].Add(Listener(i*2));
                    lists[i].Add(null);
                    lists[i].Add(Listener(i*2+1));
                }
            }
            ContactListener Listener(int index) => new(AddToi:edit =>
            {
                var c = edit.Contact;
                var record = events[cursor++];
                Exact("B7DAC3 TOI discovery",index,record[0].GetInt32());
                Exact("B7DAC3 TOI discovery",edit.Source,record[1].GetInt32());
                Exact("B7DAC3 TOI discovery",c.Speed,record[2].GetSingle());
                Exact("B7DAC3 TOI discovery",edit.Reject ? 1 : 0,record[3].GetInt32());
                Exact("B7DAC3 TOI discovery",edit.Time,record[4].GetSingle());
                for (int k = 0; k < 7; k++)
                    Exact("B7DAC3 TOI discovery",k < 3 ? c.Position[k] : c.Normal[k-3],record[5+k].GetSingle());
                for (int k = 0; k < 60; k++)
                    Exact("B7DAC3 TOI discovery",c.Properties.Span[k],record[12+k].GetByte());
                var f = edit.Features!.Value;
                int[] feature = [f.CountA,f.CountB,f.V0,f.V1,f.V2,f.V3];
                for (int k = 0; k < 2+f.CountA+f.CountB; k++)
                    Exact("C9C3D7 TOI features",feature[k],row.GetProperty("feature")[k].GetInt32());
                c.Speed = c.Speed*.5f+index*.25f;
                edit.Time += .125f;
                c.Position = c.Position with { Y = c.Position.Y+(index+1)/32f };
                c.Normal = c.Normal with { X = c.Normal.X-.25f, W = c.Normal.W+.03125f };
                c.Properties.Span[16] = unchecked((byte)(c.Properties.Span[16]+index+1));
                c.Flags ^= (byte)(1<<index);
                BitConverter.TryWriteBytes(c.Properties.Span[56..],0x12340000+index);
                if (index == row.GetProperty("reject").GetInt32()) edit.Reject = true;
                if (index == row.GetProperty("restore").GetInt32()) edit.Reject = false;
            }, RemoveToi:(c,source) =>
            {
                var record = events[cursor++];
                Exact("B7DB0D rejected TOI",index,record[0].GetInt32());
                Exact("B7DB0D rejected TOI",source,record[1].GetInt32());
                for (int k = 0; k < 60; k++)
                    Exact("B7DB0D rejected TOI",c.Properties.Span[k],record[2+k].GetByte());
            });
            bool offered = hit.Value.Offer(queue,pair,Material(0),Material(1));
            if (offered != queued || queue.Pending.Count != (queued ? 1 : 0) ||
                discovery && cursor != events.GetArrayLength())
                throw new InvalidDataException($"TOI offer {seed}.");
            if (!queued) continue;
            var e = queue.Pending.Single();
            Exact("C9C4B1 collision output",e.Time,native[0].GetSingle());
            Exact("C9C4B1 collision output",e.Speed,native[1].GetSingle());
            Exact("C9C4B1 collision output",e.Pair.Simple ? 1 : 0,native[2].GetSingle());
            for (int i = 0; i < 7; i++)
                Exact("C9C4B1 collision output",i < 3 ? e.Position[i] : e.Normal[i-3],native[3+i].GetSingle());
            for (int i = 0; i < 60; i++) Exact("B7E370 TOI material",e.Properties.Span[i],row.GetProperty("properties")[i].GetByte());
            if (!integrated) continue;
            var pass = new SimpleToi<object>(queue,agents,
                body => body == left ? new(3,moving,new(.75f,.5f,1.25f,1)) : new(5,obstacle,default),
                (_,motion) => moving = motion);
            int visits = 0;
            pass.Advance(interval.End,interval.End,interval.Duration,.25f,(entry,early) =>
            {
                if (early || entry != link) throw new InvalidDataException("Unexpected continuous recheck.");
                var body = Body(0);
                var frozen = GskBody.FromMotion(moving,body.Radius,body.AllowedPenetration);
                ToiInterval remaining = new(frozen.Sweep.BaseTime,interval.End);
                var time = row.GetProperty("ends")[++visits];
                Exact("10D6B4D frozen recheck",remaining.Start,time[0].GetSingle());
                Exact("10D6B4D frozen recheck",remaining.InverseDuration,time[3].GetSingle());
                var retry = agents.PredictCapsuleBox(entry,frozen,Body(1),remaining,.05f,new(1,0,.1f));
                if (retry.Path != GskPath.Manifold) throw new InvalidDataException($"Frozen recheck {seed}.");
                var accepted = agents.FinishCapsuleBox(entry,.05f,.1f,.1f,p =>
                {
                    var add = row.GetProperty("add");
                    for (int i = 0; i < 3; i++)
                    {
                        Exact("C99EB0 frozen contact",p.Position[i],add[i].GetSingle());
                        Exact("C99EB0 frozen contact",p.Normal[i],add[i+3].GetSingle());
                    }
                    Exact("C99EB0 frozen contact",p.Distance,add[6].GetSingle());
                    return row.GetProperty("id").GetInt32();
                });
                if (accepted.HasValue != row.TryGetProperty("process",out _) ||
                    accepted.HasValue != (row.GetProperty("points").GetInt32()==1))
                    throw new InvalidDataException($"Frozen contact count {seed}.");
                if (accepted is { } contact)
                {
                    Exact("C99EB0 frozen contact",contact.Id,row.GetProperty("id").GetInt32());
                    var f = contact.Features;
                    int[] ids = [f.V0,f.V1,f.V2,f.V3];
                    for (int i = 0; i < f.CountA+f.CountB; i++)
                        Exact("C99EB0 frozen contact",ids[i],row.GetProperty("feature")[i].GetInt32());
                }
            });
            if (visits != 1 || queue.Pending.Count != 0 || moving != ReadFree(row.GetProperty("final")))
                throw new InvalidDataException($"Frozen cast {seed}: {moving} vs {ReadFree(row.GetProperty("final"))}.");
            Cache(row.GetProperty("after"),"10D6B4D frozen recheck");
        }
    }

    private static void ClockedCastCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var row in cases.EnumerateArray())
        {
            seed++;
            var shapes = row.GetProperty("shapes");
            var motions = row.GetProperty("motions");
            var moving = ReadFree(row.GetProperty("initial"));
            var obstacle = new FreeMotion { Frame = ReadBody(motions[1])!.Value };
            float start = row.GetProperty("step")[0].GetSingle();
            var clock = new PhysicsClock(start,start,0,PhysicsEpoch.Default);
            var queue = new ToiQueue(1,start);
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),true);
            object island = new(), left = new(), right = new();
            var capsule = ReadPrimitive(shapes[0]);
            byte q = row.GetProperty("quality").GetByte();
            bool full = row.TryGetProperty("queries",out var visits);
            bool managed = row.TryGetProperty("managed",out var snapshots);
            bool constrained = full && managed;
            ushort Delay(int i) => managed ? row.GetProperty("delays")[i].GetUInt16() : (ushort)0;
            agents.Register(left,new(island,4,PredictiveBodyClass(q),capsule,() => moving.Frame.Current)
                { EntityId = 1, Material = managed ? Material(0) : null, ProcessDelay = Delay(0) });
            agents.Register(right,new(island,4,0,ReadPrimitive(shapes[1]),() => obstacle.Frame.Current)
                { Fixed = true, EntityId = 2, Material = managed ? Material(1) : null, ProcessDelay = Delay(1) });
            var owner = managed ? new RigidIslands<object>(agents).Add(island,[left],default) : null;
            agents.Dispatch([],[new(left,right)]);
            var link = agents.Track(island).Single();
            ToiMotion Read(object body) => body == left ? new(3,moving,new(.75f,.5f,1.25f,1)) : new(5,obstacle,default);
            void Write(object body, FreeMotion motion)
            {
                if (body != left) throw new InvalidDataException("Unexpected fixed write.");
                moving = motion;
            }
            var simple = new SimpleToi<object>(queue,agents,Read,Write);
            var s = row.GetProperty("settings");
            FreeMotionSettings settings = new(3,s[3].GetSingle(),s[0].GetSingle(),s[1].GetSingle(),s[2].GetSingle(),
                s[4].GetSingle(),s[5].GetSingle(),motions[0][40].GetSingle(),default,default)
                { InverseInertia = Read(left).Inverse.AsVector3() };
            GskQuality quality = new(q,row.GetProperty("levels")[Math.Min((int)q,5)-2].GetSingle(),.1f)
                { MaxVelocity = row.GetProperty("speed").GetSingle() };
            ToiCritical? critical = constrained && q >= 5 ?
                new(Math.Min(shapes[0][1].GetSingle(),shapes[1][1].GetSingle()),quality.Levels) : null;
            bool budget = row.TryGetProperty("weights",out var weights);
            var workspace = budget ? ToiWorkspace.Partition(32768,SweepVector(weights)) : ToiWorkspace.Default(32768);
            var limits = budget ? row.GetProperty("limits").Deserialize<int[]>() : null;
            ToiResources resources = limits == null ? new() :
                new(limits[0],limits[1],limits[2],limits[3],limits[4],limits[5]);
            JsonElement frame = default;
            int before = 0, solved = 0, queries = 0, adds = 0, processes = 0, offers = 0, refits = 0;
            void Match(string label, float value, float expected)
            {
                if (value != expected)
                    throw new InvalidDataException($"Clocked cast {seed} {label}: {value:R} vs {expected:R}.");
                check(label,value,expected,0);
            }
            void Values(string label, JsonElement record, params float[] actual)
            {
                if (actual.Length != record.GetArrayLength()) throw new InvalidDataException(label);
                for (int i = 0; i < actual.Length; i++) Match(label,actual[i],record[i].GetSingle());
            }
            void Cache(JsonElement state)
            {
                var plane = link.SeparatingNormal;
                var f = link.GskCache!.Value;
                Values("C05D80 frame plane",state.GetProperty("plane"),link.SeparatingTime!.Value,plane.X,plane.Y,plane.Z,plane.W);
                Values("C05D80 frame simplex",state.GetProperty("cache"),f.V0,f.V1,f.V2,f.V3,f.CountA,f.CountB,
                    link.InitialSupport!.Value.Dimensions);
            }
            void Integrate(PhysicsSubstep step)
            {
                Values("B6E1B0 cast step",frame.GetProperty("steps")[solved++],step.Start,step.End,step.Duration,step.InverseDuration);
                moving = moving.Step(settings,step,new(.125f,-.25f,-9.81f),false,false).Next;
                if (moving != ReadFree(row.GetProperty("solved"))) throw new InvalidDataException($"Cast integration {seed}.");
                Bounds(row.GetProperty("expanded"));
            }
            void Bounds(JsonElement expected)
            {
                Span<int> keys = stackalloc int[6];
                Span<byte> expansion = stackalloc byte[6];
                var bounds = capsule.Bounds(moving.Frame.Current,.025f);
                BodyRefit.Create(moving,bounds,settings.Radius,.05f).Encode(new(new(16),new(16.00003f),new(67104768)),
                    keys,expansion,out int shift);
                BodyRefit.ExpandKeys(keys,expansion,shift);
                for (int i = 0; i < 6; i++)
                    check("10D4790 cast keys",keys[i],expected[i].GetInt32(),0);
            }
            ContactMaterial Material(int i)
            {
                var m = row.GetProperty("materials")[i];
                return new(0,m[0].GetSingle(),m[1].GetSingle(),0);
            }
            GskManager? bound = null;
            GskManager manager = new(Material(0),Material(1),link.Support?.Manager?.Listeners ?? new(),p =>
            {
                adds++;
                Values("C99EB0 frame contact",(full ? visits[queries-1] : row).GetProperty("add"),p.Position.X,p.Position.Y,p.Position.Z,
                    p.Normal.X,p.Normal.Y,p.Normal.Z,p.Distance);
                return bound?.Add(p) ?? row.GetProperty("id").GetInt32();
            },id =>
            {
                if (bound == null) throw new InvalidDataException("Unexpected point removal.");
                bound.Remove(id);
            },points =>
            {
                processes++;
                if (!constrained) Match("C99EB0 frame contact",points.Single().Id,row.GetProperty("id").GetInt32());
                bound?.Process(points);
            });
            void CheckManager(JsonElement state)
            {
                var patch = link.Support!;
                var m = patch.Manager!;
                var u = owner!.Usage;
                Match("B7D190 cast priority",patch.Priority,row.GetProperty("priority").GetByte());
                Match("B7D840 cast delay",m.ProcessCountdown,state.GetProperty("delay").GetUInt16());
                Values("B82800 cast storage",state.GetProperty("usage"),u.Peak,u.Schema,u.Results,u.Scratch);
                bool active = state.TryGetProperty("point",out var point);
                int count = active ? 1 : 0;
                int extra = state.TryGetProperty("extra",out var more) ? more.GetArrayLength() : 0;
                if (u.Constraints != count || m.Points.Count != count+extra || agents.Constraints(right).Count != count ||
                    link.ConstraintIndex != count-1)
                    throw new InvalidDataException($"Cast attachment {seed}.");
                if (!active) return;
                var size = m.MasterSize();
                int flags = (m.CallbackPending ? 1 : 0) | (patch.RequestFullManifold ? 8 : 0);
                Values("B82800 cast master",state.GetProperty("master"),flags,patch.Priority,size.Schema,size.Results,size.Scratch);
                for (int i = 0; i < m.Points.Count; i++)
                {
                    var p = m.Points[i];
                    var g = p.Geometry;
                    Values("B7D840 cast geometry",i == 0 ? point : more[i-1][0],g.Position.X,g.Position.Y,g.Position.Z,
                        g.Normal.X,g.Normal.Y,g.Normal.Z,g.Distance);
                    Values("B7D3B0 cast properties",i == 0 ? state.GetProperty("props") : more[i-1][1],
                        p.History.Result.Impulse,p.History.Result.Error,HavokByte.Encode(g.Coefficient),p.Restitution,
                        HavokByte.Encode(g.ImpulseLimit ?? 0),(p.Fresh ? 1 : 0) | (p.Paired ? 2 : 0),p.History.Offset);
                }
            }
            int passes = 0, responses = 0, tests = 0, reports = 0, failures = 0;
            if (constrained)
                manager.Listeners.World.Add(new(Respond:response =>
                {
                    var expected = visits[queries-1].GetProperty("confirm")[responses++];
                    if (!response.IsToi || response.Source != 2 || response.Slot != expected[0].GetInt32() ||
                        response.Full != (expected[1].GetInt32() != 0) || response.First != (expected[2].GetInt32() != 0) ||
                        response.Last != (expected[3].GetInt32() != 0) || response.Speed.HasValue != (expected[4].ValueKind != JsonValueKind.Null))
                        throw new InvalidDataException($"Impact response flags {seed}:{queries}.");
                    if (response.Speed is float speed) Match("B89EE3 impact callback",speed,expected[4].GetSingle());
                }));
            void Pass(int pass, Vector3 center, ReadOnlySpan<JointRow> rows, SolverVelocities v, ReadOnlySpan<AngularImpulse> impulses)
            {
                var solve = visits[queries-1].GetProperty("solve");
                int n = solve.GetProperty("linear").GetArrayLength();
                if (pass == 0)
                {
                    CheckManager(solve.GetProperty("manager"));
                    var visit = visits[queries-1];
                    if (responses != (visit.TryGetProperty("confirm",out var notices) ? notices.GetArrayLength() : 0))
                        throw new InvalidDataException($"Impact callback count {seed}:{queries}.");
                    responses = 0;
                    Values("B89660 impact center",solve.GetProperty("center"),center.X,center.Y,center.Z);
                    for (int i = 0; i < n; i++)
                    {
                        var r = rows[i].Linear;
                        Values("B89F22 impact normal",solve.GetProperty("linear")[i],r.Linear.X,r.Linear.Y,r.Linear.Z,r.Rhs,
                            r.First.X,r.First.Y,r.First.Z,r.Mass,r.Second.X,r.Second.Y,r.Second.Z,r.Limit);
                    }
                    if (n >= 2) Match("B89F22 impact normal",rows[0].Coupling!.Value,solve.GetProperty("cross").GetSingle());
                    Match("B89F22 impact normal",rows.Length == n ? 0 : rows[n].Opcode,solve.GetProperty("friction").GetByte());
                    if (rows.Length > n)
                    {
                        var f = rows[n].Friction!;
                        Values("C24F5F impact friction",solve.GetProperty("gains"),f.Spin.HasValue ?
                            [f.Coupling,f.Limit,f.Radius] : [f.Coupling,f.Limit]);
                    }
                }
                float[] actual = new float[6+n];
                v.Linear.CopyTo(actual);
                v.Angular.CopyTo(actual,3);
                for (int i = 0; i < n; i++) actual[6+i] = impulses[i].Total;
                Values("C1AB60 impact pass",solve.GetProperty("passes")[pass],actual);
                passes++;
            }
            void Test(float duration, ToiCritical limits, ReadOnlySpan<float> speeds, int slot, bool reporting)
            {
                var solve = visits[queries-1].GetProperty("solve");
                var expected = solve.GetProperty("tests")[tests++];
                Match("10D8A10 critical check",duration,expected.GetProperty("duration").GetSingle());
                Match("10D8A10 critical check",limits.Factor,expected.GetProperty("factor").GetSingle());
                Match("10D8A10 critical check",limits.AllowedPenetration,expected.GetProperty("allowed").GetSingle());
                Match("10D8A10 critical check",slot,expected.GetProperty("slot").GetInt32());
                Values("1106E90 closing velocity",expected.GetProperty("speed"),speeds.ToArray());
                if (reporting != (tests == solve.GetProperty("tests").GetArrayLength() && solve.TryGetProperty("failed",out _)))
                    throw new InvalidDataException($"Impact reporting pass {seed}.");
            }
            bool Query(ToiInterval interval, GskQuality config)
            {
                if (full)
                {
                    var visit = visits[queries];
                    Match("10D7820 cast class",config.Class,visit.GetProperty("level").GetByte());
                    Values("10D7820 cast interval",visit.GetProperty("step"),interval.Start,interval.End,
                        interval.Duration,interval.InverseDuration);
                    if (queries > 0) Cache(visit.GetProperty("before"));
                    var expected = ReadFree(visit.GetProperty("state"));
                    if (moving != expected)
                        throw new InvalidDataException($"Full cast {seed}:{queries} {moving} vs {expected}.");
                }
                else Values("C9A890 frame query",row.GetProperty("ends")[queries],interval.Start,interval.End,
                    interval.Duration,interval.InverseDuration);
                queries++;
                if (managed) bound = agents.CapsuleBoxManager(link,Read(left),row.GetProperty("fast").GetInt32() != 0);
                bool offered = agents.ProcessCapsuleBox(link,GskBody.FromMotion(moving,settings.Radius,shapes[0][1].GetSingle()),
                    GskBody.FromMotion(obstacle,motions[1][40].GetSingle(),shapes[1][1].GetSingle()),
                    interval,.05f,config,.1f,.1f,manager,queue);
                if (full && offered)
                {
                    var e = queue.Pending.Single();
                    Values("10D664C full cast",row.GetProperty("offers")[offers++],e.Time,e.Speed,e.Position.X,
                        e.Position.Y,e.Position.Z,e.Normal.X,e.Normal.Y,e.Normal.Z,e.Normal.W);
                }
                return offered;
            }
            bool Collide(ToiInterval interval)
            {
                bool offered = Query(interval,quality);
                Cache(row);
                if (offered != row.TryGetProperty("hit",out var hit)) throw new InvalidDataException($"Cast offer {seed}.");
                if (offered)
                {
                    var e = queue.Pending.Single();
                    Values("10D5BE0 frame impact",hit,e.Time,e.Speed,e.Pair.Simple ? 1 : 0,e.Position.X,e.Position.Y,
                        e.Position.Z,e.Normal.X,e.Normal.Y,e.Normal.Z,e.Normal.W);
                    for (int j = 0; j < 60; j++)
                        Match("10D5BE0 frame impact",e.Properties.Span[j],row.GetProperty("properties")[j].GetByte());
                }
                return true;
            }
            void Recheck(RigidAgent<object> entry, bool early)
            {
                if (early || entry != link || Query(queue.ResponseInterval!.Value,new(1,0,.1f)))
                    throw new InvalidDataException($"Cast recheck {seed}.");
            }
            var response = new FullToi<object>(queue,
                h => new(Read(h),h == left ? settings : new FreeMotionSettings { Type = 5 }),Write)
            {
                ImpactQuery = (_,interval) =>
                {
                    Query(interval,new(7,0,.1f));
                    return link.GskContacts.Count != 0;
                },
                Invalidate = _ => link.SetSeparation(-1,default),
                AfterPass = Pass,
                AfterCheck = Test,
                Resources = resources,
                FreezeOnFailure = reason =>
                {
                    var visit = visits[queries-1];
                    failures++;
                    if (reason != ToiFailure.Critical)
                    {
                        Match("10D812E resource gate",(int)reason,visit.GetProperty("gate").GetInt32());
                        CheckManager(visit.GetProperty("exhausted"));
                    }
                    bool freeze = budget && row.GetProperty("freeze").GetBoolean();
                    if (visit.TryGetProperty("freeze",out _) != freeze)
                        throw new InvalidDataException($"Resource decision {seed}.");
                    return freeze;
                },
                Unresolved = (patch,slot) =>
                {
                    if (patch != link.Support || slot < 0 || slot >= patch.Points.Length)
                        throw new InvalidDataException($"Critical support report {seed}.");
                    reports++;
                },
                Microsteps = constrained ? row.GetProperty("micro").GetInt32() : 1,
                Release = () =>
                {
                    if (!constrained) return;
                    var visit = visits[queries-1];
                    bool resolved = visit.TryGetProperty("solve",out var solve);
                    bool failed = resolved && solve.TryGetProperty("failed",out _);
                    if (tests != (resolved && critical.HasValue ? solve.GetProperty("tests").GetArrayLength() : 0) ||
                        reports != (failed ? 1 : 0) || failures != (failed || visit.TryGetProperty("exhausted",out _) ? 1 : 0))
                        throw new InvalidDataException($"Critical response count {seed}.");
                    tests = reports = failures = 0;
                    if (budget)
                    {
                        Values("B8A6F0 resource layout",visit.GetProperty("storage"),workspace.Accumulators,workspace.Axes,
                            workspace.First,workspace.Second,workspace.Third,workspace.Results,workspace.End);
                        Match("10D8D9F resource priority",link.ConstraintIndex >= 0 && link.Support!.Priority >= resources.MinimumPriority ? 1 : 0,
                            visit.GetProperty("constraints").GetInt32());
                        CheckManager(visit.GetProperty("after"));
                        if (moving != ReadFree(visit.GetProperty("response")))
                            throw new InvalidDataException($"Resource response motion {seed}:{queries}.");
                    }
                }
            };
            bool Resolve(ToiResolution hit)
            {
                if (!full)
                {
                    simple.Resolve(hit,Recheck);
                    return true;
                }
                bool Refit(IReadOnlyList<object> batch)
                {
                    if (batch.Single() != left) throw new InvalidDataException("Unexpected impact batch.");
                    Bounds(row.GetProperty("refits")[refits++]);
                    return true;
                }
                void Recast(IReadOnlyList<object> batch) => Query(queue.ResponseInterval!.Value,quality);
                return constrained
                    ? response.ResolveSupport(hit,workspace,link.Support!,1,(_,_) => {},Refit,Recast,out _,critical)
                    : response.ResolveFree(hit,workspace,(_,_) => {},Refit,Recast,out _);
            }
            var pass = new ContinuousPass(queue,.25f,
                (fraction,delta) => Values("104AF64 cast callback",frame.GetProperty("before")[before++],
                    fraction,delta,clock.Current,clock.Discrete),Integrate,Collide,
                Resolve,
                () => throw new InvalidDataException("Unexpected cast retry."))
            {
                Rebase = shift => moving = moving.Rebase(shift),
                FinishDrain = () => simple.FinishDrain(Recheck)
            };
            int marker = 0;
            foreach (var state in row.GetProperty("frames").EnumerateArray())
            {
                frame = state;
                before = solved = 0;
                clock.AdvanceContinuous(frame.GetProperty("interval").GetSingle(),frame.GetProperty("fixed").GetSingle(),pass);
                Values("104AF64 cast frame",frame.GetProperty("times"),clock.Current,clock.Discrete,clock.LastDelta,clock.Marker);
                Cache(frame);
                if (managed) CheckManager(snapshots[marker++]);
                if (before != frame.GetProperty("before").GetArrayLength() || solved != frame.GetProperty("steps").GetArrayLength() ||
                    queue.Pending.Count != frame.GetProperty("pending").GetInt32() || queue.Processed != frame.GetProperty("processed").GetInt32() ||
                    moving != ReadFree(frame.GetProperty("motion")) || link.GskContacts.Count != frame.GetProperty("points").GetInt32())
                    throw new InvalidDataException($"Clocked cast {seed} at {clock.Current:R}.");
            }
            if (full && (offers != row.GetProperty("offers").GetArrayLength() || refits != row.GetProperty("refits").GetArrayLength()))
                throw new InvalidDataException($"Full cast response count {seed}.");
            if (queries != (full ? visits : row.GetProperty("ends")).GetArrayLength() ||
                adds != (full ? visits.EnumerateArray().Count(v => v.TryGetProperty("add",out _)) : row.TryGetProperty("add",out _) ? 1 : 0) ||
                processes != (constrained ? visits.EnumerateArray().Count(v => v.TryGetProperty("process",out _)) :
                    row.TryGetProperty("process",out _) ? 1 : 0) ||
                constrained && passes != visits.EnumerateArray().Sum(v => v.TryGetProperty("solve",out var solve) ?
                    solve.GetProperty("passes").GetArrayLength() : 0))
                throw new InvalidDataException($"Clocked cast lifecycle {seed}.");
        }
    }

    private static void GskReductionCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var row in cases.EnumerateArray())
        {
            seed++;
            var points = row.GetProperty("points");
            ProxyClosestPoint Point(int i) => new(SweepVector(points[i]),Vector3.UnitZ,points[i][3].GetSingle());
            List<GskContact> stored = [];
            for (int i = 0; i < 4; i++)
                stored.Add(new((ushort)(10+i),new(16,0,1+i,i,2,2),Point(i)));
            int id = row.GetProperty("id").GetInt32();
            List<int> events = [];
            var reduced = GskReduction.Replace(stored,new(16,0,7,6,2,2),Point(4),
                _ => { events.Add(id); return id; },events.Add);
            var output = reduced.Output;
            int result = reduced.Discard == 4 ? 5 : output.Count == 3 ? 6 : reduced.Discard;
            if (!events.SequenceEqual(row.GetProperty("events").Deserialize<int[]>()!) ||
                stored.Count != row.GetProperty("stored").GetArrayLength() ||
                output.Count != row.GetProperty("output").GetArrayLength() ||
                reduced.UsedDepth != row.TryGetProperty("depth",out _))
                throw new InvalidDataException($"Reduction {seed}: {reduced}.");
            check("C9A3A0 discard",reduced.Discard,row.GetProperty("choice").GetInt32(),0);
            check("C99EB0 replacement",result,row.GetProperty("result").GetInt32(),0);
            for (int i = 0; i < stored.Count; i++)
            {
                var f = stored[i].Features;
                int[] ids = [stored[i].Id,f.V0,f.V1,f.V2,f.V3];
                var p = row.GetProperty("output")[i];
                for (int k = 0; k < 5; k++)
                    check("C99EB0 replacement",ids[k],row.GetProperty("stored")[i][k].GetInt32(),0);
                if (output[i].Point.Position != SweepVector(p) || output[i].Point.Distance != p[3].GetSingle())
                    throw new InvalidDataException($"Reduction geometry {seed}:{i}.");
                check("C99EB0 replacement",output[i].Id,p[4].GetInt32(),0);
            }
        }
    }

    private static void GskManifoldCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var scene in cases.EnumerateArray())
        {
            seed++;
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),true);
            object island = new(), left = new(), right = new();
            var shapes = scene.GetProperty("shapes");
            var quality = scene.GetProperty("quality");
            var rows = scene.GetProperty("rows");
            var motions = rows[0].GetProperty("motions");
            agents.Register(left,new(island,4,2,ReadPrimitive(shapes[0]),() => BodyMatrix(motions[0])));
            agents.Register(right,new(island,4,0,ReadPrimitive(shapes[1]),() => BodyMatrix(motions[1])));
            agents.Dispatch([],[new(left,right)]);
            var link = agents.Track(island).Single();
            int j = -1;
            foreach (var row in rows.EnumerateArray())
            {
                j++;
                motions = row.GetProperty("motions");
                GskBody Body(int i)
                {
                    var m = motions[i];
                    return new(ReadBody(m)!.Value.Sweep!.Value,m[39].GetSingle(),m[40].GetSingle(),.05f);
                }
                void Exact(string name, float actual, float expected)
                {
                    if (actual != expected)
                        throw new InvalidDataException($"{name} {seed}:{j}: {actual:R} vs {expected:R}.");
                    check(name,actual,expected,0);
                }
                void Point(string name, ProxyClosestPoint point, JsonElement values, int start)
                {
                    for (int i = 0; i < 7; i++)
                        Exact(name,i < 3 ? point.Position[i] : i < 6 ? point.Normal[i-3] : point.Distance,
                            values[start+i].GetSingle());
                }
                float start = Body(0).Sweep.BaseTime;
                var prediction = agents.PredictCapsuleBox(link,Body(0),Body(1),new(start,start+.125f),.05f,
                    new(1,0,quality[2].GetSingle()));
                var events = row.GetProperty("events");
                int cursor = 0;
                var output = agents.UpdateCapsuleBox(link,prediction.Path,.05f,quality[1].GetSingle(),quality[0].GetSingle(),
                    point =>
                    {
                        if (cursor >= events.GetArrayLength()) throw new InvalidDataException($"Extra add {seed}:{j} {point}.");
                        var e = events[cursor++];
                        Point("C99EB0 discovery",point,e,1);
                        Exact("C99EB0 discovery",row.GetProperty("id").GetInt32(),e[0].GetInt32());
                        return row.GetProperty("id").GetInt32();
                    },id =>
                    {
                        var e = events[cursor++];
                        if (e.GetArrayLength() != 1) throw new InvalidDataException($"Unexpected removal {seed}:{j}.");
                        Exact("C9A310/C99D67 remove",id,e[0].GetInt32());
                    },scene.TryGetProperty("retry",out var retry) && retry.GetBoolean());
                var stored = row.GetProperty("stored");
                var expected = row.GetProperty("output");
                if (events.GetArrayLength() != cursor || output.Count != expected.GetArrayLength() ||
                    link.GskContacts.Count != stored.GetArrayLength())
                    throw new InvalidDataException($"Manifold counts {seed}:{j} {cursor} {output.Count} vs {events} {stored}.");
                var plane = row.GetProperty("plane");
                Exact("C2F410 persistent plane",link.SeparatingTime!.Value,plane[0].GetSingle());
                for (int i = 0; i < 4; i++) Exact("C2F410 persistent plane",link.SeparatingNormal[i],plane[i+1].GetSingle());
                var cache = link.GskCache!.Value;
                int[] ids = [cache.V0,cache.V1,cache.V2,cache.V3,cache.CountA,cache.CountB];
                for (int i = 0; i < 6; i++) Exact("C2F410 persistent plane",ids[i],row.GetProperty("cache")[i].GetInt32());
                for (int i = 0; i < output.Count; i++)
                {
                    var contact = link.GskContacts[i];
                    var f = contact.Features;
                    int[] feature = [contact.Id,f.CountA,f.CountB,f.V0,f.V1,f.V2,f.V3];
                    if (stored[i].GetArrayLength() != 3+f.CountA+f.CountB) throw new InvalidDataException("Feature size.");
                    for (int k = 0; k < stored[i].GetArrayLength(); k++)
                        Exact("C99170 manifold order",feature[k],stored[i][k].GetInt32());
                    Exact("C99320 process order",output[i].Id,expected[i][7].GetInt32());
                    Point("C99320 process order",output[i].Point,expected[i],0);
                }
            }
        }
    }

    private static void ToiPlaneCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var scene in cases.EnumerateArray())
        {
            seed++;
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),true);
            object island = new(), left = new(), right = new();
            var shapes = scene.GetProperty("shapes");
            var rows = scene.GetProperty("rows");
            var initial = rows[0].GetProperty("motions");
            byte bodyClass = PredictiveBodyClass(rows[0].GetProperty("quality").GetByte());
            agents.Register(left,new(island,4,bodyClass,ReadPrimitive(shapes[0]),() => BodyMatrix(initial[0])));
            agents.Register(right,new(island,4,0,ReadPrimitive(shapes[1]),() => BodyMatrix(initial[1])));
            agents.Dispatch([],[new(left,right)]);
            var link = agents.Track(island).Single();
            var ids = scene.GetProperty("initial");
            if (link.InitialSupport != new RigidSupport(ids[0].GetInt32(),ids[1].GetInt32(),ids[6].GetInt32()))
                throw new InvalidDataException($"Slot-10 seed {seed}.");
            int j = -1;
            foreach (var row in rows.EnumerateArray())
            {
                j++;
                var step = row.GetProperty("step");
                ToiInterval interval = new(step[0].GetSingle(),step[1].GetSingle());
                byte q = row.GetProperty("quality").GetByte();
                float levels = q == 1 ? 0 : scene.GetProperty("levels")[Math.Min((int)q,5)-2].GetSingle();
                void Exact(string name, float actual, float expected)
                {
                    if (actual != expected)
                        throw new InvalidDataException($"{name} {seed}:{j}: {actual:R} vs {expected:R}.");
                    check(name,actual,expected,0);
                }
                GskBody Body(int i)
                {
                    var m = row.GetProperty("motions")[i];
                    var sweep = ReadBody(m)!.Value.Sweep!.Value;
                    if (row.TryGetProperty("start",out var frames))
                    {
                        var frame = sweep.SampleCollision(interval.Start);
                        for (int r = 0; r < 4; r++)
                            for (int c = 0; c < 3; c++)
                                Exact("C023C0 collision frame",frame[r,c],frames[i][4*r+c].GetSingle());
                    }
                    return new(sweep,m[39].GetSingle(),m[40].GetSingle(),shapes[i][1].GetSingle());
                }
                var result = agents.PredictCapsuleBox(link,Body(0),Body(1),interval,row.GetProperty("tolerance").GetSingle(),
                    new(q,levels,.1f),row.GetProperty("force").GetBoolean());
                bool process = row.TryGetProperty("process",out var call);
                bool search = row.TryGetProperty("search",out var args);
                var expected = !process ? GskPath.Separated : search ? GskPath.SearchThenManifold :
                    row.TryGetProperty("manifold",out _) ? GskPath.Manifold : GskPath.Keep;
                if (result.Path != expected || result.Sampled != row.TryGetProperty("start",out _))
                    throw new InvalidDataException($"GSK path {seed}:{j} {result} vs {expected}.");
                if (process)
                {
                    Exact("C2F410 end bound",result.Bound,call[0].GetSingle());
                    for (int k = 0; k < 4; k++)
                        Exact("C2F410 end bound",result.Travel[k],call[1+k].GetSingle());
                }
                if (search)
                {
                    var limits = result.Search!.Value;
                    Exact("C2F53B TOI thresholds",limits.Allowed,args[0].GetSingle());
                    Exact("C2F53B TOI thresholds",limits.Minimum,args[1].GetSingle());
                    Exact("C2F53B TOI thresholds",limits.Target,args[2].GetSingle());
                }
                var plane = row.GetProperty("plane");
                Exact("C061CB timed plane",link.SeparatingTime!.Value,plane[0].GetSingle());
                for (int k = 0; k < 4; k++)
                    Exact("C061CB timed plane",link.SeparatingNormal[k],plane[1+k].GetSingle());
                var cache = link.GskCache!.Value;
                int[] actual = [cache.V0,cache.V1,cache.V2,cache.V3,cache.CountA,cache.CountB];
                for (int k = 0; k < 6; k++)
                    Exact("C2F90E timed features",actual[k],row.GetProperty("cache")[k].GetInt32());
            }
        }
    }

    private static void SimpleToiCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = 0;
        foreach (var scene in cases.EnumerateArray())
        {
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),true);
            object island = new();
            var handles = scene.GetProperty("ids").EnumerateArray().Select(id => new ToiBody(new object(),id.GetUInt32())).ToArray();
            var indices = handles.Select((b,i) => (b.Handle,i)).ToDictionary(x => x.Handle,x => x.i);
            var motions = scene.GetProperty("initial").EnumerateArray().Select(ReadFree).ToArray();
            for (int i = 0; i < handles.Length; i++)
            {
                int k = i;
                agents.Register(handles[i].Handle,new(island,4,scene.GetProperty("qualities")[i].GetByte(),
                    new(4,.05f,Vector3.One),() => motions[k].Frame.Current)
                    { Fixed = i >= 7, EntityId = handles[i].EntityId });
            }
            var track = agents.Track(island);
            foreach (var pair in scene.GetProperty("pairs").EnumerateArray())
            {
                agents.Dispatch([],[new(handles[pair[0].GetInt32()].Handle,handles[pair[1].GetInt32()].Handle)]);
                if (track[^1].Route.Command == 4) track[^1].SetSeparation(1.125f,new(1,2,3,4));
            }
            var calls = scene.GetProperty("calls");
            int cursor = 0;
            void Visit(string label,int id,int? source = null)
            {
                var call = calls[cursor++];
                if (call[0].GetString() != label || source != (call.GetArrayLength()==3 ? call[2].GetInt32() : (int?)null))
                    throw new InvalidDataException($"Simple TOI {seed}:{cursor} {label} {id} {source} vs {call}.");
                check("10D4310 TOI visits",id,call[1].GetInt32(),0);
            }
            var listener = new ContactListener(Confirm:r => Visit("confirm",r.Contact.Properties.Span[0],r.Source),
                RemoveToi:(e,s) => Visit("remove",e.Properties.Span[0],s));
            var listeners = new ContactListeners { World = [listener], First = [listener], Second = [listener] };
            var queue = new ToiQueue(48,1);
            void Emit(RigidAgent<object> link,int j,float time)
            {
                var pair = new ToiPair(handles[indices[link.First]],handles[indices[link.Second]],listeners,link.Route.Quality == 2);
                var p = new byte[60];
                p[0] = (byte)j;
                p[16] = 44;
                p[17] = 64;
                p[18] = (byte)(j%4 == 0 ? 39 : 0);
                p[19] = (byte)(j%7 == 0 ? 8 : 0);
                queue.Add(pair,time,-2-j*.125f,new(.25f*j,-.5f,.75f,0),new(0,.6f,.8f,-.25f),p);
            }
            foreach (var offer in scene.GetProperty("offers").EnumerateArray())
            {
                int j = offer[0].GetInt32();
                Emit(track[j],j,offer[1].GetSingle());
            }
            ToiMotion Read(object body) => indices[body] >= 7 ? new(5,motions[indices[body]],default) :
                new(3,motions[indices[body]],new(.75f,.5f,1.25f,1));
            void Write(object body,FreeMotion motion)
            {
                if (motion.Frame.Sweep!.Value.InverseDelta == 0) Visit("freeze",indices[body]);
                motions[indices[body]] = motion;
            }
            var pass = new SimpleToi<object>(queue,agents,Read,Write,scene.GetProperty("capacity").GetInt32())
            {
                Breached = (e,_) => Visit("breach",e.Properties.Span[0]),
                Invalidated = link => Visit("invalidate",link.TrackIndex),
                ReferenceChanged = (body,add) => Visit(add ? "retain" : "release",indices[body])
            };
            pass.Advance(1.09375f,1.125f,.125f,.25f,(link,early) =>
            {
                int j = link.TrackIndex;
                Visit(early ? "early" : "late",j);
                if (early && j%2 == seed%2) Emit(link,j+64,1.125f);
            });
            var pending = scene.GetProperty("pending");
            if (cursor != calls.GetArrayLength() || pass.DeferredCapacity != scene.GetProperty("retained").GetInt32() ||
                queue.Pending.Count != pending.GetArrayLength()) throw new InvalidDataException($"Simple TOI {seed} lifecycle.");
            for (int i = 0; i < queue.Pending.Count; i++)
            {
                check("10D6EDF TOI removal",queue.Pending[i].Properties.Span[0],pending[i][1].GetInt32(),0);
                check("10D6EDF TOI removal",queue.Pending[i].Time,pending[i][0].GetSingle(),0);
            }
            foreach (var link in track)
            {
                if (link.SeparatingTime is not float t) continue;
                var expected = scene.GetProperty("cache")[link.TrackIndex];
                check("C070C9 TOI cache",t,expected[0].GetSingle(),0);
                for (int k = 0; k < 4; k++)
                    check("C070C9 TOI cache",link.SeparatingNormal[k],expected[k+1].GetSingle(),0);
            }
            for (int i = 0; i < motions.Length; i++)
            {
                var expected = ReadFree(scene.GetProperty("final")[i]);
                if (motions[i] != expected) throw new InvalidDataException($"Simple TOI {seed}:{i} {motions[i]} vs {expected}.");
                check("10D6E6A TOI motion",motions[i].Linear.Z,expected.Linear.Z,0);
            }
            seed++;
        }
    }

    private static void ToiFrontierCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int seed = -1;
        foreach (var row in cases.EnumerateArray())
        {
            seed++;
            var members = row.GetProperty("members");
            var motions = new FreeMotion[members.GetArrayLength()];
            var axes = new Matrix4x4[motions.Length];
            var states = new SolverVelocities[motions.Length];
            for (int i = 0; i < motions.Length; i++)
            {
                var s = members[i].GetProperty("sweep");
                var v = members[i].GetProperty("velocity");
                var a = members[i].GetProperty("axes").Deserialize<float[]>()!;
                axes[i] = new(a[0],a[1],a[2],0,a[3],a[4],a[5],0,a[6],a[7],a[8],0,0,0,0,1);
                var sweep = new SweptBody(SweepVector(s),1,SweepVector(s,3),s[6].GetSingle(),
                    Quaternion.Identity,Quaternion.Identity,default);
                motions[i] = new(new(default,sweep),SweepVector(v),SweepVector(v,3),new(SweepVector(s,7),0),0,default,default);
                var initial = row.GetProperty("initial")[i];
                states[i] = new(SweepVector(initial),SweepVector(initial,3),default,default);
            }
            var links = row.GetProperty("agents").EnumerateArray().Select(e =>
                new ToiLink(e[0].GetInt32(),e[1].GetInt32(),e[2].GetInt32())).ToArray();
            bool solve = row.TryGetProperty("inverse",out var inverse);
            var edges = row.GetProperty("edges").EnumerateArray().Select(e =>
            {
                int p = e.GetProperty("priority").GetInt32();
                return new ToiConstraint(e.GetProperty("a").GetInt32(),e.GetProperty("b").GetInt32(),
                    e.GetProperty("master").GetInt32(),p,e.GetProperty("allowed").GetSingle(),
                    row.GetProperty("factors")[p-3].GetSingle());
            }).ToArray();
            var rows = row.GetProperty("edges").EnumerateArray().Select(e =>
                e.GetProperty("rows").EnumerateArray().Select(r =>
                {
                    byte op = e.GetProperty("op").GetByte();
                    return solve ? new LinearJacobian(op,SweepVector(r),r[3].GetSingle(),SweepVector(r,4),r[7].GetSingle(),
                        SweepVector(r,8),r[11].GetSingle()) : new LinearJacobian(op,SweepVector(r),0,SweepVector(r,3),1,SweepVector(r,6),1);
                }).ToArray()).ToArray();
            int wave = 0, tests = 0;
            JsonElement stage = default;
            void Match(string name, string key, IEnumerable<int> values)
            {
                var actual = values.ToArray();
                var expected = stage.GetProperty(key);
                if (!actual.SequenceEqual(expected.Deserialize<int[]>()!))
                    throw new InvalidDataException($"TOI frontier {seed}:{wave} {key} {string.Join(',',actual)} vs {expected}.");
                check(name,actual.Length,expected.GetArrayLength(),0);
                for (int i = 0; i < actual.Length; i++) check(name,actual[i],expected[i].GetInt32(),0);
            }
            JsonElement[]? scans = null;
            var frontier = new ToiFrontier(row.GetProperty("kinds").EnumerateArray().Select(x => x.GetByte()).ToArray(),
                row.GetProperty("uids").Deserialize<uint[]>()!,[0,1],row.GetProperty("minimum").GetInt32())
            {
                AfterCheck = (edge,speeds,slot) =>
                {
                    var test = scans == null ? stage.GetProperty("tests")[tests++] : scans[tests++];
                    if (edge != test[0].GetInt32() || speeds.Length != test[1].GetArrayLength() || slot != test[2].GetInt32())
                        throw new InvalidDataException($"TOI frontier test {seed}:{wave}:{tests}.");
                    for (int j = 0; j < speeds.Length; j++)
                        check(scans == null ? "10D88B0 projected speed" : "10D93B5 critical projections",
                            speeds[j],test[1][j].GetSingle(),0);
                }
            };
            int[] Flags() => frontier.Flags.ToArray().Select(x => (int)x).ToArray();
            ToiStreams? streams = null;
            SolverIsland? solver = null;
            int calls = 0;
            JsonElement[] passes = [];
            int Slot(int i) => row.GetProperty("kinds")[i].GetInt32() == 5 ? 0 : i+1;
            if (solve)
            {
                var acc = new VelocityAccumulator[states.Length];
                acc[0] = VelocityAccumulator.Fixed;
                for (int i = 0; i < states.Length; i++)
                    if (Slot(i) != 0)
                        acc[Slot(i)] = new(0,null,0,states[i].Linear,states[i].Angular,
                            new(SweepVector(inverse[i]),inverse[i][3].GetSingle()),Matrix4x4.Identity,default);
                solver = new SolverIsland(new(1,default,0,1,1),acc,new SolverDamping[acc.Length]);
                streams = new(solver)
                {
                    AfterStream = (priority,start,velocities,impulses) =>
                    {
                        var pass = passes[calls++];
                        check("B8A470 stream cursor",priority,pass.GetProperty("stream").GetInt32()+3,0);
                        check("B8A470 stream cursor",start,pass.GetProperty("start").GetInt32(),0);
                        var scratch = pass.GetProperty("impulses");
                        if (scratch.GetArrayLength() != impulses.Length) throw new InvalidDataException("TOI scratch size.");
                        for (int i = 0; i < impulses.Length; i++)
                            check("B8A4EF shared impulses",impulses[i].Total,scratch[i].GetSingle(),0);
                        for (int i = 0; i < states.Length; i++)
                        {
                            var current = velocities[Slot(i)];
                            var value = pass.GetProperty("state")[i];
                            for (int j = 0; j < 3; j++)
                            {
                                check("C1AB60 mixed velocities",current.Linear[j],value[j].GetSingle(),0);
                                check("C1AB60 mixed velocities",current.Angular[j],value[j+3].GetSingle(),0);
                            }
                        }
                    }
                };
            }
            void Run(JsonElement records, bool incremental)
            {
                passes = records.EnumerateArray().ToArray();
                calls = 0;
                for (int i = 0; i < (incremental ? 1 : 3); i++) streams!.Solve(incremental);
                if (calls != passes.Length) throw new InvalidDataException($"TOI stream count {seed}:{wave}.");
                for (int i = 0; i < states.Length; i++) states[i] = solver!.States[Slot(i)];
            }
            var selected = row.GetProperty("start").Deserialize<int[]>()!;
            foreach (var expected in row.GetProperty("stages").EnumerateArray())
            {
                stage = expected;
                tests = 0;
                List<int> sampled = [];
                var gathered = frontier.Gather(selected,links,edges,sampled.Add,agents =>
                {
                    Match("10D95F0 agent walk","agents",agents);
                    Match("10D95F0 agent walk","atQuery",Flags());
                });
                Match("10D8B10 constraint walk","sampled",sampled);
                Match("10D8B10 constraint walk","flags",Flags());
                Match("10D8B10 constraint walk","added",gathered.Added);
                Match("10D8B10 constraint walk","constraints",gathered.Constraints);
                Match("10D9100 partitions","order",frontier.Order);
                check("10D9100 partitions",frontier.Boundary,stage.GetProperty("boundary").GetInt32(),0);
                if (streams != null)
                {
                    foreach (int k in gathered.Constraints)
                    {
                        var edge = edges[k];
                        int a = Slot(edge.First), b = Slot(edge.Second);
                        var block = rows[k];
                        if (block.Length == 1) streams.Append(edge.Priority,[new JointRow(a,b,block[0])]);
                        else
                        {
                            var pair = new ContactPair(block[0],block[1],row.GetProperty("edges")[k].GetProperty("cross").GetSingle());
                            var (one,two) = pair.Rows(a,b);
                            streams.Append(edge.Priority,[one,two]);
                        }
                    }
                    Run(stage.GetProperty("passes"),true);
                }
                selected = frontier.Expand(row.GetProperty("duration").GetSingle(),edges,i => rows[i],states,motions);
                Match("10D8690 expansion","next",selected);
                Match("10D8690 expansion","after",frontier.Order);
                Match("10D8690 expansion","marked",Flags());
                check("10D8690 expansion",frontier.Boundary,stage.GetProperty("front").GetInt32(),0);
                check("10D8690 expansion",tests,stage.GetProperty("tests").GetArrayLength(),0);
                wave++;
            }
            if (streams != null) Run(row.GetProperty("rewind"),false);
            if (!solve || row.GetProperty("critical").GetArrayLength() > 0) frontier.Reload(states,motions,axes);
            for (int i = 0; i < states.Length; i++)
            {
                var v = row.GetProperty("restored")[i];
                for (int j = 0; j < 3; j++)
                {
                    check("10D9270 pending velocities",states[i].Linear[j],v[j].GetSingle(),0);
                    check("10D9270 pending velocities",states[i].Angular[j],v[j+3].GetSingle(),0);
                }
            }
            if (streams != null)
            {
                var rounds = row.GetProperty("critical").EnumerateArray().ToArray();
                scans = rounds.SelectMany(q => q.GetProperty("tests").EnumerateArray()).ToArray();
                passes = rounds.Where(q => q.TryGetProperty("retry",out _)).Select(q => q.GetProperty("retry")[0]).ToArray();
                tests = calls = 0;
                var failures = streams.FinishCritical(frontier,row.GetProperty("duration").GetSingle(),
                    edges,i => rows[i],Enumerable.Range(0,states.Length).Select(Slot).ToArray(),motions,axes);
                var expected = rounds.Where(q => q.TryGetProperty("reports",out _))
                    .SelectMany(q => q.GetProperty("reports").EnumerateArray())
                    .Select(r => new ToiViolation(r[0].GetInt32(),r[1].ValueKind == JsonValueKind.Null ? null : r[1].GetInt32()));
                if (tests != scans.Length || calls != passes.Length || !failures.SequenceEqual(expected))
                    throw new InvalidDataException($"TOI critical report {seed}.");
                for (int i = 0; i < states.Length; i++)
                {
                    var v = row.GetProperty("final")[i];
                    var current = solver!.States[Slot(i)];
                    for (int j = 0; j < 3; j++)
                    {
                        check("10D9310 checked velocities",current.Linear[j],v[j].GetSingle(),0);
                        check("10D9310 checked velocities",current.Angular[j],v[j+3].GetSingle(),0);
                    }
                }
            }
        }
    }

    private static void FullToiCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = -1;
        SweepGrid grid = new(new(16),new(16.00003f),new(67104768));
        var sweep = new AxisSweep<object>(new(new(-16),new(16)),grid);
        var initial = cases[0].GetProperty("initial");
        var handles = initial.EnumerateArray().Select(_ => new object()).ToArray();
        for (int j = 0; j < handles.Length; j++)
            sweep.Add(handles[j],new(SweepVector(initial[j]),SweepVector(initial[j],3)));
        int Index(object h) => Array.IndexOf(handles,h);
        foreach (var row in cases.EnumerateArray())
        {
            index++;
            void Match(string name, string key, params float[] values)
            {
                var expected = row.GetProperty(key);
                for (int i = 0; i < values.Length; i++) check(name,values[i],expected[i].GetSingle(),0);
            }
            var weights = row.TryGetProperty("weights",out var ratios) ? SweepVector(ratios) : new Vector3(.3333f);
            var workspace = ToiWorkspace.Partition(row.GetProperty("requested").GetInt32(),weights,row.GetProperty("offset").GetInt32());
            Match("B894B0 TOI scratch","layout",workspace.Accumulators,workspace.Axes,workspace.First,
                workspace.Second,workspace.Third,workspace.Results,workspace.End);
            float time = row.GetProperty("time").GetSingle(), end = row.GetProperty("end").GetSingle();
            float delta = row.GetProperty("dt").GetSingle();
            var step = new ToiStep(new(time,end),delta,row.GetProperty("scale").GetSingle());
            Match("10D733A TOI timing","times",time,end,step.Remaining.Duration,step.Remaining.InverseDuration,
                delta,step.ScaledDelta,step.InverseDelta,step.Remaining.Duration,step.Remaining.InverseDuration);
            Match("10D733A TOI timing","factors",step.TauOverDamping,step.Damping,step.HalfTauOverDamping);
            var motions = row.GetProperty("bodies").EnumerateArray().Select(ReadFree).ToArray();
            ToiEndpoint Read(object handle)
            {
                int j = Index(handle);
                byte type = row.GetProperty("kinds")[j].GetByte();
                var inv = row.GetProperty("inverse")[j];
                var f = row.GetProperty("factorsIn")[j];
                var l = row.GetProperty("limits")[j];
                return new(new(type,motions[j],new(SweepVector(inv),inv[3].GetSingle())),
                    new FreeMotionSettings(type,0,f[0].GetSingle(),f[1].GetSingle(),f[2].GetSingle(),
                        l[0].GetSingle(),l[1].GetSingle(),.75f,default,default) { InverseInertia = SweepVector(inv) });
            }
            var queue = new ToiQueue(6,time);
            List<string> calls = [];
            var listeners = new ContactListeners();
            listeners.World.Add(new(RemoveToi:(e,_) => calls.Add(e.Properties.Span[0].ToString())));
            ToiPair Pair(int a,int b) => new(new(handles[a],(uint)a+1),new(handles[b],(uint)b+1),listeners,false);
            var properties = new byte[60];
            for (int j = 0; j < 3; j++) properties[16+j] = row.GetProperty("codes")[j].GetByte();
            var p = row.GetProperty("point");
            foreach (var (a,b) in new[] { (0,1),(2,3),(2,1),(0,2),(3,2) })
            {
                properties[0]++;
                queue.Add(Pair(a,b),end,0,default,default,properties);
            }
            properties[0] = 0;
            queue.Add(Pair(0,1),time,row.GetProperty("speed").GetSingle(),new(SweepVector(p),0),
                new(SweepVector(p,3),p[6].GetSingle()),properties);
            bool detach = row.TryGetProperty("detach",out var mask);
            bool budgets = row.TryGetProperty("resources",out var limits);
            int failures = 0;
            bool held = false;
            int retained = 0, detached = 0;
            var full = new FullToi<object>(queue,Read,(h,m) => motions[Index(h)] = m)
            {
                Microsteps = row.TryGetProperty("microsteps",out var steps) ? steps.GetInt32() : 1,
                Resources = budgets ? new(limits[0].GetInt32(),limits[1].GetInt32(),limits[2].GetInt32(),
                    limits[3].GetInt32(),limits[4].GetInt32(),limits[5].GetInt32()) : new(),
                FreezeOnFailure = !budgets ? null : reason =>
                {
                    int gate = row.GetProperty("failures")[failures++].GetInt32();
                    check("10D812E island refusal",(int)reason,Math.Max(0,gate-1),0);
                    return held = row.GetProperty("hold").GetBoolean();
                },
                Breached = (_,_) => calls.Add("breach"),
                Invalidate = h => calls.Add("invalidate"+Index(h)),
                ReferenceChanged = !detach ? null : (h,add) =>
                {
                    int slot = Index(h);
                    calls.Add((add ? "retain" : "drop")+slot);
                    if (((retained & (1<<slot)) != 0) == add) throw new InvalidDataException("Unbalanced TOI reference.");
                    retained ^= 1<<slot;
                },
                Release = () =>
                {
                    calls.Add("free");
                    if (!detach) return;
                    detached = mask.GetInt32();
                    check("10D7588 retained endpoints",retained,row.GetProperty("selected").EnumerateArray()
                        .Sum(j => 1<<j.GetInt32()),0);
                },
                InWorld = !detach ? null : h =>
                {
                    calls.Add("test"+Index(h));
                    return (detached & (1<<Index(h))) == 0;
                }
            };
            List<int> refits = [];
            var expanded = new int[motions.Length][];
            void Refit(object handle, FreeMotion motion)
            {
                int j = Index(handle);
                refits.Add(j);
                var record = row.GetProperty("refit")[j];
                var current = new RigidPrimitive(1,.25f,default).Bounds(motion.Frame.Current,.03125f);
                Span<int> keys = stackalloc int[6];
                Span<byte> expansion = stackalloc byte[6];
                BodyRefit.Create(motion,current,.75f,.0625f).Encode(grid,keys,expansion,out int shift);
                for (int k = 0; k < 6; k++)
                {
                    int slot = k < 3 ? k : k+4;
                    check("B8A65F TOI refit",keys[k],record[slot].GetInt32(),0);
                    check("B8A65F TOI refit",expansion[k],record[slot+3].GetByte(),0);
                }
                check("B8A65F TOI refit",shift,record[6].GetByte(),0);
                BodyRefit.ExpandKeys(keys,expansion,shift);
                expanded[j] = keys.ToArray();
            }
            bool Bounds(IReadOnlyList<object> batch)
            {
                calls.Add("bounds");
                if (!batch.Select(Index).SequenceEqual(row.GetProperty("bounds").Deserialize<int[]>()!))
                    throw new InvalidDataException($"Full TOI bounds {index}.");
                void Pairs(string name, IReadOnlyList<SweepPair<object>> pairs)
                {
                    calls.Add(name);
                    var expected = row.GetProperty(name);
                    if (pairs.Count != expected.GetArrayLength()) throw new InvalidDataException($"TOI {index} {name}.");
                    for (int j = 0; j < pairs.Count; j++)
                    {
                        check("10D4CA7 TOI pairs",Index(pairs[j].Moving),expected[j][0].GetInt32(),0);
                        check("10D4CA7 TOI pairs",Index(pairs[j].Other),expected[j][1].GetInt32(),0);
                    }
                }
                sweep.UpdateContinuous(batch,h => expanded[Index(h)],pairs => Pairs("removed",pairs),bytes =>
                {
                    calls.Add("reserve");
                    check("10D4CBF TOI reserve",bytes,row.GetProperty("bytes").GetInt32(),0);
                    return row.GetProperty("available").GetBoolean();
                },pairs => Pairs("added",pairs));
                for (int j = 0; j < batch.Count; j++)
                {
                    var keys = sweep.Endpoints(batch[j]);
                    for (int k = 0; k < 6; k++)
                    {
                        check("10D49D2 TOI expansion",expanded[Index(batch[j])][k],row.GetProperty("expanded")[j][k].GetInt32(),0);
                        check("10D4ACA TOI endpoints",keys[k],row.GetProperty("keys")[j][k].GetInt32(),0);
                    }
                }
                return !row.GetProperty("fail").GetBoolean();
            }
            ToiImpact result = default;
            ToiSocketIsland? island = null;
            int compiled = 0, waves = 0;
            int visits = 0, notices = 0;
            ToiMovingContact? contact = null;
            static FrictionHistory Manifold(JsonElement h) => new(h[0].GetUInt16(),h[1].GetUInt16(),
                h[2].GetSingle(),h[3].GetSingle(),h[4].GetSingle(),h[5].GetSingle(),h[6].GetSingle());
            if (row.TryGetProperty("contact",out var manifold))
            {
                var points = manifold.GetProperty("points").EnumerateArray().ToArray();
                var normals = points.Select(point =>
                {
                    var q = point.GetProperty("point");
                    return new ContactNormal(SweepVector(q),SweepVector(q,3),q[6].GetSingle(),
                        Coefficient:point.GetProperty("coefficient").GetSingle());
                }).ToArray();
                var history = points.Select(point =>
                {
                    var v = point.GetProperty("prior");
                    return new ContactHistory(new(v[0].GetSingle(),v[1].GetSingle()),v[2].GetSingle());
                }).ToArray();
                var observers = new ContactObservers();
                observers.World.Add(notice =>
                {
                    var expected = row.GetProperty("notices")[notices++];
                    if (!notice.IsToi || notice.Point != expected[0].GetInt32() || notice.Speed == null)
                        throw new InvalidDataException($"TOI contact notice {index}.");
                    check("B8D4F4 moving TOI speed",notice.Speed.Value,expected[1].GetSingle(),0);
                });
                int priority = manifold.GetProperty("priority").GetInt32();
                var patch = new RagdollPatch(0,priority,normals,history,Manifold(manifold.GetProperty("manifold")),
                    Enumerable.Range(0,points.Length).Select(i => i == 1).ToArray()) { Partner = 1, Observers = observers };
                for (int i = 0; i < points.Length; i++)
                    if (points[i].GetProperty("fresh").GetBoolean()) patch.MarkNew(i,points[i].GetProperty("restitution").GetByte());
                contact = new(new(0,1,manifold.GetProperty("master").GetInt32(),priority,
                    row.GetProperty("allowed").GetSingle(),row.GetProperty("factorsOut")[priority-3].GetSingle()),patch,.25f);
            }
            List<ToiViolation> reports = [];
            if (row.TryGetProperty("sockets",out var sockets))
            {
                var members = handles.Take(motions.Length).Select((h,j) => new ToiBody(h,(uint)j+1)).ToArray();
                var links = sockets.EnumerateArray().Select(s =>
                {
                    var anchors = s.GetProperty("anchors");
                    int priority = s.GetProperty("priority").GetInt32();
                    var c = new ToiConstraint(s.GetProperty("a").GetInt32(),s.GetProperty("b").GetInt32(),
                        s.GetProperty("master").GetInt32(),priority,row.GetProperty("allowed").GetSingle(),
                        row.GetProperty("factorsOut")[priority-3].GetSingle());
                    return new ToiSocket(c,SweepVector(anchors),SweepVector(anchors,3),
                        s.GetProperty("factor").GetSingle(),s.GetProperty("limit").Deserialize<float?>());
                }).ToArray();
                island = new(members,links)
                {
                    Contact = contact,
                    AfterStream = contact == null ? null : (_,_,_,scratch) =>
                    {
                        var data = row.GetProperty("scratch")[visits++];
                        if (scratch.Length != data.GetArrayLength()) throw new InvalidDataException($"TOI scratch size {index}.");
                        for (int j = 0; j < scratch.Length; j++)
                        {
                            float y = data[j].GetSingle();
                            if (scratch[j].Total != y)
                                throw new InvalidDataException($"TOI scratch {index}:{visits}:{j} {scratch[j].Total} vs {y}.");
                            check("C1AB60 mixed TOI scratch",scratch[j].Total,y,0);
                        }
                    },
                    Selected = batch =>
                    {
                        if (!batch.SequenceEqual(row.GetProperty("waves")[waves++].Deserialize<int[]>()!))
                            throw new InvalidDataException($"TOI wave {index}:{waves}.");
                    },
                    Unresolved = reports.AddRange,
                    Compiled = (k,block) =>
                    {
                        var entry = row.GetProperty("compiled")[compiled++];
                        check("B89F2F socket order",k,entry[0].GetInt32(),0);
                        int cursor = 0;
                        foreach (var r in block)
                        {
                            float[] values = [r.Linear.X,r.Linear.Y,r.Linear.Z,r.Rhs,r.First.X,r.First.Y,r.First.Z,
                                r.Mass,r.Second.X,r.Second.Y,r.Second.Z,r.Limit];
                            foreach (float x in values)
                            {
                                float y = entry[1][cursor++].GetSingle();
                                if (x != y) throw new InvalidDataException($"TOI socket {index}:{k}:{cursor-1} {x} vs {y}.");
                                check("C1F070 TOI sockets",x,y,0);
                            }
                        }
                    }
                };
            }
            queue.AdvanceUntil(end,end,delta,row.GetProperty("rotation").GetSingle(),
                hit => island == null ? full.ResolveFree(hit,workspace,Refit,Bounds,_ => calls.Add("query"),out result)
                    : full.ResolveSockets(hit,workspace,island,Refit,Bounds,_ => calls.Add("query"),out result));
            if (budgets)
            {
                check("10D812E island refusal",failures,row.GetProperty("failures").GetArrayLength(),0);
                check("10D94D0 island hold",held ? 1 : 0,row.GetProperty("held").GetBoolean() ? 1 : 0,0);
            }
            if (island != null)
            {
                check("10D7E7D socket waves",waves,row.GetProperty("waves").GetArrayLength(),0);
                check("B89F2F socket order",compiled,row.GetProperty("compiled").GetArrayLength(),0);
                if (!reports.SequenceEqual(row.GetProperty("reports").EnumerateArray().Select(k => k.ValueKind == JsonValueKind.Array
                    ? new ToiViolation(k[0].GetInt32(),k[1].GetInt32()) : new ToiViolation(k.GetInt32(),null))))
                    throw new InvalidDataException($"TOI socket reports {index}.");
            }
            if (contact != null)
            {
                var patch = contact.Patch;
                if (patch.Friction != Manifold(manifold.GetProperty("friction")) ||
                    visits != row.GetProperty("scratch").GetArrayLength() || notices != row.GetProperty("notices").GetArrayLength())
                    throw new InvalidDataException($"TOI manifold {index}.");
                for (int i = 0; i < patch.History.Length; i++)
                {
                    var h = patch.History[i];
                    var v = manifold.GetProperty("final")[i];
                    check("C24688 moving TOI history",h.Result.Impulse,v[0].GetSingle(),0);
                    check("C24688 moving TOI history",h.Result.Error,v[1].GetSingle(),0);
                    check("C24688 moving TOI history",h.Offset,v[2].GetSingle(),0);
                }
            }
            if (retained != 0 || !calls.SequenceEqual(row.GetProperty("calls").EnumerateArray().Select(t => t.ToString())) ||
                !refits.SequenceEqual(row.GetProperty(island == null ? "selected" : "affected").Deserialize<int[]>()!) ||
                !queue.Pending.Select(e => e.Properties.Span[0]).SequenceEqual(row.GetProperty("pending").EnumerateArray().Select(t => t.GetByte())) ||
                queue.Interrupted != row.GetProperty("failed").GetBoolean() ||
                queue.Processed != 1 || queue.Current != (queue.Interrupted ? time : end))
                throw new InvalidDataException($"Full TOI {index} {string.Join(',',calls)} vs {row.GetProperty("calls")}.");
            for (int j = 0; j < motions.Length; j++)
            {
                var expected = ReadFree(row.GetProperty("final")[j]);
                if (j < 2)
                {
                    var v = row.GetProperty("impact")[j];
                    var impact = result.Impact;
                    if ((j == 0 ? impact.Linear : impact.Second.Linear) != SweepVector(v) ||
                        (j == 0 ? impact.Angular : impact.Second.Angular) != SweepVector(v,3))
                        throw new InvalidDataException($"Full TOI {index}:{j} impact {impact} vs {v}.");
                }
                if (motions[j] != expected)
                    throw new InvalidDataException($"Full TOI {index}:{j} {motions[j]} vs {expected}.");
                check("10D9820 TOI motion",motions[j].Angular.X,expected.Angular.X,0);
            }
        }
    }

    private static void ToiResponseCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        var pair = new ToiPair(new(new object(),1),new(new object(),2),new(),true);
        foreach (var row in cases.EnumerateArray())
        {
            ToiMotion Body(int i)
            {
                var inv = row.GetProperty("inverse")[i];
                return new(row.GetProperty("kinds")[i].GetByte(),ReadFree(row.GetProperty("bodies")[i]),
                    new(SweepVector(inv),inv[3].GetSingle()));
            }
            var point = row.GetProperty("point");
            var properties = new byte[60];
            for (int j = 0; j < 3; j++) properties[16+j] = row.GetProperty("codes")[j].GetByte();
            properties[19] = 1;
            var queue = new ToiQueue(1,.75f);
            queue.Add(pair,row.GetProperty("time").GetSingle(),row.GetProperty("speed").GetSingle(),
                new(SweepVector(point),0),new(SweepVector(point,3),point[6].GetSingle()),properties);
            var result = ContactImpact.SolveToi(queue.Pending[0],row.GetProperty("rotation").GetSingle(),Body(0),Body(1));
            var hit = result.Impact;
            var mixed = row.GetProperty("mixed");
            var final = row.GetProperty("final");
            var selected = row.GetProperty("selected");
            int mask = selected.EnumerateArray().Sum(i => 1 << i.GetInt32());
            bool skipped = row.TryGetProperty("skipped",out _);
            Vector3 impulse = skipped ? default : SweepVector(row.GetProperty("impulse"));
            if (hit.Sliding != row.TryGetProperty("sliding",out _) || hit.Breached != row.TryGetProperty("breach",out _) ||
                hit.Skipped != skipped || hit.Impulse != impulse ||
                hit.Linear != SweepVector(final[0]) || hit.Angular != SweepVector(final[0],3) ||
                hit.Second.Linear != SweepVector(final[1]) || hit.Second.Angular != SweepVector(final[1],3) ||
                (int)result.Selected != mask || result.FirstSpeed != mixed[1].GetSingle() || result.SecondSpeed != mixed[2].GetSingle())
                throw new InvalidDataException($"TOI {index} {result} vs {impulse} {mixed} {final} {selected}.");
            if (queue.Pending[0].Speed >= 0) check("C27D56 TOI skip",hit.Skipped ? 1 : 0,skipped ? 1 : 0,0);
            check("B8AB84 TOI impulse",hit.Impulse.X,mixed[0].GetSingle(),0);
            check("B8ABD7 TOI first speed",result.FirstSpeed,mixed[1].GetSingle(),0);
            check("B8ABDC TOI second speed",result.SecondSpeed,mixed[2].GetSingle(),0);
            check("B6F414 TOI selection",(int)result.Selected,mask,0);
            index++;
        }
    }

    private static void ToiQueueCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var group in cases.EnumerateArray())
        {
            bool shift = group.GetProperty("shift").GetBoolean();
            var queue = new ToiQueue(24,shift ? 63 : 33);
            var bodies = group.GetProperty("ids").EnumerateArray().Select(id => new ToiBody(new object(),id.GetUInt32())).ToArray();
            JsonElement calls = default;
            int visits = 0;
            void Offer(ToiResponse response,int observer)
            {
                var contact = response.Contact;
                int j = contact.Properties.Span[0];
                var row = calls[visits++];
                int slot = 0;
                while (!ReferenceEquals(queue.Pending[slot],contact)) slot++;
                Compare("B7DBE0 TOI listeners",row,j,slot,response.Source,observer,contact.Flags,
                    contact.Speed,response.Rotation,contact.Normal.W);
                if (observer == 0)
                {
                    contact.Speed += .0625f;
                    response.Rotation -= .03125f;
                }
                if (observer == 1) contact.Normal = contact.Normal with { W = contact.Normal.W+.125f };
                if (observer == 2 && response.Source == 0 && j%5 == 0) contact.Flags ^= 8;
            }
            var observers = Enumerable.Range(0,4).Select(k => new ContactListener(Confirm:r => Offer(r,k))).ToArray();
            List<ContactListener?> world = [observers[0],null,observers[1],observers[0]];
            var lists = bodies.Select(_ => new List<ContactListener?> { observers[2],observers[3] }).ToArray();
            int id = 0;
            var properties = new byte[60];
            foreach (var input in group.GetProperty("inputs").EnumerateArray())
            {
                int a = input[0].GetInt32(), b = input[1].GetInt32(), j = id++;
                var listeners = new ContactListeners { World = world, First = lists[a], Second = lists[b] };
                var pair = new ToiPair(bodies[a],bodies[b],listeners,input[3].GetInt32() != 0,
                    input[5].GetInt32() == 0 ? null : (ImpactAtom)input[5].GetInt32());
                properties[0] = (byte)j;
                properties[19] = input[4].GetByte();
                for (int k = 0; k < 28; k++) properties[32+k] = (byte)(j+k);
                queue.Add(pair,input[2].GetSingle(),-j-.5f,new(j,j+1,j+2,j+3),new(j+4,j+5,j+6,-.25f*j),properties);
            }
            if (shift) queue.Rebase(new(63,63.125f,33));
            foreach (var row in group.GetProperty("rows").EnumerateArray())
            {
                calls = row.GetProperty("calls");
                visits = 0;
                int handled = 0;
                var accepted = row.GetProperty("accepted");
                queue.Advance(row.GetProperty("end").GetSingle(),33.125f,.125f,.375f,hit =>
                {
                    var e = hit.Contact;
                    int j = e.Properties.Span[0];
                    if (queue.Pending.Contains(e) || e.Position != new Vector4(j,j+1,j+2,j+3) ||
                        e.Normal.AsVector3() != new Vector3(j+4,j+5,j+6))
                        throw new InvalidDataException("TOI record copy.");
                    for (int k = 0; k < 28; k++)
                        if (e.Properties.Span[32+k] != j+k) throw new InvalidDataException("TOI key storage.");
                    Compare("10D6251 accepted TOI",accepted[handled++],j,e.Pair.Simple ? 1 : 0,e.Flags,e.Speed,e.Normal.W,
                        hit.Delta,hit.Rotation,queue.Current,hit.End,hit.Duration,hit.InverseDuration);
                });
                var pending = row.GetProperty("pending");
                if (pending.GetArrayLength() != queue.Pending.Count || visits != calls.GetArrayLength() ||
                    handled != accepted.GetArrayLength() || queue.Processed != row.GetProperty("count").GetInt32() ||
                    queue.Current != row.GetProperty("current").GetSingle()) throw new InvalidDataException("TOI drain.");
                for (int i = 0; i < queue.Pending.Count; i++)
                    Compare("10D6020 pending TOI",pending[i],queue.Pending[i].Time,queue.Pending[i].Properties.Span[0]);
            }
        }

        void Compare(string label,JsonElement row,params float[] actual)
        {
            for (int k = 0; k < actual.Length; k++) check(label,actual[k],row[k].GetSingle(),0);
        }
    }

    private static void WorldClockCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var group in cases.EnumerateArray())
        {
            PhysicsEpoch? epoch = group.TryGetProperty("target",out var target)
                ? new(target.GetSingle(),group.GetProperty("limit").GetSingle()) : null;
            var clock = new PhysicsClock(group.GetProperty("current").GetSingle(),
                group.GetProperty("discrete").GetSingle(), group.GetProperty("tolerance").GetSingle(),epoch);
            foreach (var row in group.GetProperty("rows").EnumerateArray())
            {
                float interval = row.GetProperty("interval").GetSingle();
                float marker = clock.Current+interval;
                int shifts = 0;
                var steps = clock.Advance(interval, row.GetProperty("fixed").GetSingle());
                var calls = row.GetProperty("before");
                var solves = row.GetProperty("steps");
                if (steps.Length != calls.GetArrayLength() || steps.Count(s => s.Delta > 0) != solves.GetArrayLength())
                    throw new InvalidDataException($"World callback count: {row}.");
                for (int i = 0; i < steps.Length; i++)
                {
                    var s = steps[i];
                    Compare("104B01B listener timing", calls[i], s.Fraction, s.Delta, s.Current, s.ListenerStart);
                    if (s.Delta > 0)
                    {
                        Compare("B6CE7C solver timing", solves[i], s.Start, s.End, s.Duration, s.InverseDuration);
                        if (s.Rebase is { } change)
                        {
                            Compare("B80D60 incoming step",row.GetProperty("shifts")[shifts++],i,change.OldStart,change.OldEnd,
                                change.Duration,s.InverseDuration,s.Current,change.OldStart,s.Delta,marker);
                            marker += change.Offset;
                        }
                        if (epoch != null)
                        {
                            Compare("B6CE74 rebased step",row.GetProperty("after")[i],s.Start,s.End,s.Duration,s.InverseDuration,
                                s.Current+(s.Rebase?.Offset ?? 0),s.Start,s.Delta,marker);
                            float dt = s.CollisionEnd-s.Start;
                            Compare("B6CF8E collision step",row.GetProperty("collision")[i],s.Start,s.CollisionEnd,dt,1/dt);
                        }
                    }
                }
                if (epoch != null && shifts != row.GetProperty("shifts").GetArrayLength())
                    throw new InvalidDataException("World rebase count.");
                Compare("B6E8A0 world clocks", row.GetProperty("times"), clock.Current, clock.Discrete,
                    clock.LastDelta, clock.Marker);
            }
        }

        void Compare(string name, JsonElement values, params float[] actual)
        {
            for (int i = 0; i < actual.Length; i++)
            {
                float expected = values[i].GetSingle();
                if (actual[i] != expected) throw new InvalidDataException($"{name}[{i}]: {actual[i]} vs {expected}.");
                check(name, actual[i], expected, 0);
            }
        }
    }

    private static void RagdollRegistrationCases(JsonElement cases, Action<string, double, double, double> check)
    {
        // Distinct wrapper identities with equal values.
        var wrappers = Enumerable.Range(0, 96).Select(_ => new string('w', 1)).ToArray();
        var names = new Dictionary<string, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < wrappers.Length; i++) names.Add(wrappers[i], i);
        object[] worlds = [new(), new()];
        RagdollStepListener<string> listener = new();
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var world = worlds[row.GetProperty("world").GetInt32()];
            if (row.TryGetProperty("add", out var add)) listener.Register(wrappers[add.GetInt32()], world);
            else
            {
                bool before = row.TryGetProperty("before", out var visits);
                if (!before) visits = row.GetProperty("after");
                int n = 0;
                void Visit(string wrapper)
                {
                    var expected = visits[n++];
                    int refs = listener.Pending.Count(w => ReferenceEquals(wrapper, w));
                    if (names[wrapper] != expected[0].GetInt32() || refs != expected[1].GetInt32())
                        throw new InvalidDataException($"Ragdoll visit {index}:{n}.");
                }
                if (before) listener.Before(world, .625f, .03125f, (w, fraction, dt) =>
                {
                    if (fraction != .625f || dt != .03125f) throw new InvalidDataException("Substep arguments.");
                    Visit(w);
                });
                else listener.After(world, Visit);
                check(before ? "BC9810 before physics" : "BC9920 after physics", n, visits.GetArrayLength(), 0);
            }
            var slots = listener.Pending.Select(w => names[w]).ToArray();
            var counts = new int[wrappers.Length];
            foreach (var slot in slots) counts[slot]++;
            if (!slots.SequenceEqual(row.GetProperty("slots").Deserialize<int[]>()!) ||
                !counts.SequenceEqual(row.GetProperty("refs").Deserialize<int[]>()!) ||
                !worlds.Select(w => listener.Attached(w) ? 1 : 0).SequenceEqual(row.GetProperty("attached").Deserialize<int[]>()!))
                throw new InvalidDataException($"Ragdoll registration {index}.");
            check("BD9AD0 overflow capacity", listener.OverflowCapacity, row.GetProperty("capacity").GetInt32(), 0);
            index++;
        }
    }

    private static Matrix4x4 BodyBasis(JsonElement row, int i = 0) => new(
        row[i].GetSingle(), row[i+1].GetSingle(), row[i+2].GetSingle(), 0,
        row[i+4].GetSingle(), row[i+5].GetSingle(), row[i+6].GetSingle(), 0,
        row[i+8].GetSingle(), row[i+9].GetSingle(), row[i+10].GetSingle(), 0, 0, 0, 0, 1);

    private static Matrix4x4 BodyMatrix(JsonElement row) => BodyBasis(row) with { Translation = SweepVector(row, 12) };

    private static RagdollBodyFrame? ReadBody(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Null) return null;
        Quaternion Q(int i) => new(data[i].GetSingle(), data[i+1].GetSingle(), data[i+2].GetSingle(), data[i+3].GetSingle());
        return new(BodyMatrix(data), new SweptBody(SweepVector(data, 16), data[19].GetSingle(),
            SweepVector(data, 20), data[23].GetSingle(), Q(24), Q(28), SweepVector(data, 32)));
    }

    private static RagdollDriveState DriveState(JsonElement a, int i = 0) => new(a[i].GetInt32() != 0, a[i+1].GetInt32() != 0,
        a[i+2].GetByte(), a[i+3].GetInt32() != 0, a[i+4].GetInt32() != 0);

    private static RagdollBodies ReadBodies(JsonElement row, JsonElement rig)
    {
        var skeleton = new Skeleton { Name = "capture", Bones = rig.GetProperty("parents").EnumerateArray()
            .Select((p, i) => new Bone(i.ToString(), p.GetInt32(), Read(rig.GetProperty("reference")[i]))).ToArray() };
        float? time = row.TryGetProperty("interpolate", out var enabled) && !enabled.GetBoolean()
            ? null : row.GetProperty("time").Deserialize<float?>();
        return new(skeleton, rig.GetProperty("mapping").Deserialize<int[]>()!,
            row.GetProperty("bodies").EnumerateArray().Select(ReadBody).ToArray(), time, row.GetProperty("mode").GetInt32());
    }

    private static RagdollMapper ReadMapper(JsonElement row)
    {
        static Matrix4x4 Pack(JsonElement t)
        {
            var a = t.Deserialize<float[]>()!;
            return new(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7],
                a[8], a[9], a[10], a[11], 0, 0, 0, 0);
        }
        return new RagdollMapper(new()
        {
            m_skeletonA = new() { m_parentIndices = row.GetProperty("parents").Deserialize<short[]>()! },
            m_skeletonB = new()
            {
                m_parentIndices = row.GetProperty("target").Deserialize<short[]>()!,
                m_bones = row.GetProperty("locks").EnumerateArray().Select(v =>
                    new hkaBone { m_lockTranslation = v.GetInt32() != 0 }).ToList(),
                m_referencePose = row.GetProperty("reference").EnumerateArray().Select(Pack).ToList()
            },
            m_keepUnmappedLocal = row.GetProperty("keep").GetBoolean(),
            m_unmappedBones = row.GetProperty("missing").Deserialize<short[]>()!,
            m_chainMappings = row.GetProperty("chains").EnumerateArray().Select(c =>
                new hkaSkeletonMapperDataChainMapping
                {
                    m_startBoneA = c[0].GetInt16(), m_endBoneA = c[1].GetInt16(),
                    m_startBoneB = c[2].GetInt16(), m_endBoneB = c[3].GetInt16(),
                    m_startAFromBTransform = Pack(c[4]), m_endAFromBTransform = Pack(c[5])
                }).ToList(),
            m_simpleMappings = row.GetProperty("pairs").EnumerateArray().Select(p =>
                new hkaSkeletonMapperDataSimpleMapping
                {
                    m_boneA = p[0].GetInt16(), m_boneB = p[1].GetInt16(), m_aFromBTransform = Pack(p[2])
                }).ToList()
        });
    }

    private static void RagdollInsertionCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static RagdollPose Pose(JsonElement row) => new(Read(row.GetProperty("root")),
            row.GetProperty("locals").EnumerateArray().Select(Read).ToArray(), false);
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            void Match(string group, JsonElement expected, BoneTransform[] actual)
            {
                if (expected.GetArrayLength() != actual.Length) throw new InvalidDataException(group);
                for (int i = 0; i < actual.Length; i++)
                {
                    var target = Read(expected[i]);
                    if (target != actual[i])
                        throw new InvalidDataException($"{group} {index}:{i}: {actual[i]} vs {target}.");
                    check(group, actual[i].Translation.Z, target.Translation.Z, 0);
                }
            }
            Vector2 Pair(string key) => new(row.GetProperty(key).Deserialize<float[]>()!);
            var input = row.GetProperty("input");
            var bodies = ReadBodies(input, input);
            var forward = row.TryGetProperty("forward", out var data) ? ReadMapper(data) : null;
            var recovery = new RagdollRecovery(ReadMapper(row.GetProperty("rig")), forward) { Fractions = Pair("previous") };
            var state = DriveState(row.GetProperty("flags"));
            short[] ids = row.TryGetProperty("indices", out var indices) ? indices.Deserialize<short[]>()! : [-1,-1,-1];
            var insertion = recovery.Insert(ref state, bodies, Read(input.GetProperty("character")), Pose(row),
                Pair("current"), new(ids[0], ids[1], ids[2], (sbyte)bodies.ModelMode));
            if (row.TryGetProperty("matched", out var matched))
                Match("ACA66E powered model", matched, insertion.Matched ?? []);
            else if (insertion.Matched != null) throw new InvalidDataException("Unexpected powered alignment.");
            if (state != DriveState(row.GetProperty("after")) || recovery.Fractions != Pair("fractions") ||
                insertion.Pose.World != Read(row.GetProperty("world")) ||
                insertion.AnimationWeight != (row.TryGetProperty("blend", out var w) ? w.GetSingle() : (float?)null))
                throw new InvalidDataException($"Ragdoll insertion state {index}: {insertion.Pose.World} vs {row.GetProperty("world")}, {state}.");
            Match("AC8D4D refreshed cache", row.GetProperty("cache"), recovery.Cache!.World);
            if (row.TryGetProperty("source", out var source))
            {
                Match("BF1590 physical model", source, insertion.Source);
                Match("AD8860 mapped model", row.GetProperty("mapped"), insertion.Mapped);
            }
            else if (insertion.Source.Length != 0) throw new InvalidDataException("Unexpected pose insertion.");
            Match("ACA440 inserted locals", row.GetProperty("result"), insertion.Pose.Locals);
            if (row.TryGetProperty("release", out var release))
            foreach (var step in release.EnumerateArray())
            {
                var pose = Pose(step);
                var result = recovery.Release(pose, step.GetProperty("elapsed").GetSingle(), .25f);
                if (result.World != pose.World || recovery.Fractions != Vector2.Zero ||
                    (recovery.Cache != null) != step.GetProperty("cached").GetBoolean())
                    throw new InvalidDataException($"Ragdoll release state {index}.");
                Match("AC9DD0 release snapshot", row.GetProperty("snapshot"), recovery.Snapshot!);
                Match("AC8C91 release locals", step.GetProperty("result"), result.Locals);
            }
            index++;
        }
    }

    private static void RagdollCaptureCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var input = row.GetProperty("instance").GetBoolean() ? ReadBodies(row, row) : null;
            var (next, capture) = DriveState(row.GetProperty("flags")).Prepare(input, Read(row.GetProperty("character")),
                row.GetProperty("cache").GetBoolean());
            if (next != DriveState(row.GetProperty("after")) || (capture != null) != row.TryGetProperty("raw", out _))
                throw new InvalidDataException($"Ragdoll driver reset {index}.");
            foreach (var sample in row.GetProperty("sampled").EnumerateArray())
            {
                var m = input!.Bodies[sample[0].GetInt32()]!.Value.Sweep!.Value.Sample(input.WorldTime!.Value);
                var expected = BodyMatrix(sample[1]);
                if (m != expected) throw new InvalidDataException($"Swept body {index}: {m} vs {expected}.");
                check("C02200 swept body", m.M43, expected.M43, 0);
            }
            if (capture != null)
            {
                if (capture.Basis != Read(row.GetProperty("basis")))
                    throw new InvalidDataException($"Capture basis {index}: {capture.Basis} vs {row.GetProperty("basis")}.");
                void Pose(string key, BoneTransform[] actual, string group)
                {
                    var expected = row.GetProperty(key);
                    for (int j = 0; j < actual.Length; j++)
                    {
                        var t = Read(expected[j]);
                        if (actual[j] != t) throw new InvalidDataException($"Capture {key} {index}:{j}: {actual[j]} vs {t}.");
                        check(group, actual[j].Translation.Z, t.Translation.Z, 0);
                    }
                }
                Pose("raw", capture.Raw, "BF3C40 ragdoll bodies");
                Pose("locals", capture.Locals, "ACA1F1 ragdoll locals");
                Pose("result", capture.World, "ACA21C ragdoll cache");
            }
            else if (row.GetProperty("result").EnumerateArray().Any(v => Read(v) != default))
                throw new InvalidDataException($"Unexpected cache write {index}.");
            check("AC6F60 capture", capture != null ? 1 : 0, row.TryGetProperty("raw", out _) ? 1 : 0, 0);
            index++;
        }
    }

    private static ContactImpact ReadImpact(JsonElement r)
    {
        var w = r.GetProperty("world");
        return new(SweepVector(r.GetProperty("impulse")),r.TryGetProperty("sliding",out _),
            SweepVector(w),SweepVector(w,3),SweepVector(r.GetProperty("core")))
        {
            Second = r.TryGetProperty("otherWorld",out var b)
                ? new(SweepVector(b),SweepVector(b,3),SweepVector(r.GetProperty("otherCore"))) : default
        };
    }

    private static void ImpactLimitCases(JsonElement cases, Action<string, double, double, double> check)
    {
        List<int> reports = [];
        Action<ContactImpact> repeat = _ => reports.Add(1);
        List<Action<ContactImpact>?> observers = [_ => reports.Add(0),null,repeat,repeat];
        foreach (var row in cases.EnumerateArray())
        {
            reports.Clear();
            var codes = row.GetProperty("codes");
            var initial = row.GetProperty("initial");
            var position = SweepVector(row.GetProperty("position"));
            var linear = SweepVector(initial);
            var angular = SweepVector(initial,3);
            var cap = codes[2].GetByte();
            bool moving = row.TryGetProperty("second",out var other);
            VelocityAccumulator b = moving ? new(0,0,0,SweepVector(other),SweepVector(other,3),
                new(SweepVector(other,6),other[9].GetSingle()),BodyBasis(other,10),SweepVector(other,22))
                : VelocityAccumulator.Fixed;
            ImpactModifiers? modifiers = row.TryGetProperty("chain",out var chain) ?
                new(BodyBasis(row.GetProperty("frame")),chain.EnumerateArray().Select(m =>
                    new ImpactModifier((ImpactAtom)m[0].GetInt32(),new(SweepVector(m,1),m[4].GetSingle()))
                    {
                        Second = m.GetArrayLength() == 9 ? new(SweepVector(m,5),m[8].GetSingle()) : null
                    }).ToArray()) { SecondFrame = moving ? BodyBasis(row.GetProperty("secondFrame")) : Matrix4x4.Identity } : null;
            Vector3 normal = modifiers == null ? Vector3.UnitZ : SweepVector(row.GetProperty("normal"));
            ContactNormal point = new(position,normal,-.125f,ImpulseLimit:cap == 0 ? null : HavokByte.Decode(cap),
                Coefficient:HavokByte.Decode(codes[0].GetByte()));
            var basis = modifiers == null ? Matrix4x4.Identity : BodyBasis(row.GetProperty("basis"));
            VelocityAccumulator a = new(0,0,0,linear,angular,new(1,1.25f,2,.5f),basis,default);
            float speed = RagdollPatch.SeparatingSpeed(point,linear,angular,a.Center,b.Linear,b.Angular,b.Center);
            var history = RagdollPatch.InitializePoint(a,point,new(new(.25f,.375f),-.5f),
                speed,.0078125f,codes[1].GetByte(),1,out var impact,observers,modifiers,b);
            var h = row.GetProperty("history");
            var v = row.GetProperty("velocity");
            if (!reports.SequenceEqual(row.GetProperty("reports").EnumerateArray().Select(i => i.GetInt32())) ||
                history != new ContactHistory(new(h[0].GetSingle(),h[1].GetSingle()),h[2].GetSingle()) ||
                impact.HasValue != row.TryGetProperty("impulse",out var impulse) ||
                impact is { } hit && (hit.Impulse != SweepVector(impulse) || hit.Sliding != row.TryGetProperty("sliding",out _)) ||
                (impact?.Linear ?? linear) != SweepVector(v) || (impact?.CoreAngular ?? angular) != SweepVector(v,3))
                throw new InvalidDataException($"Impact limit {impact} {history} vs {row}.");
            check("B8D5A0 impact gate",speed,row.GetProperty("speed").GetSingle(),0);
            check("B8D663 immediate reports",reports.Count,row.GetProperty("reports").GetArrayLength(),0);
            if (modifiers != null)
            {
                var body = row.GetProperty("body");
                if ((impact?.Linear ?? linear) != SweepVector(body) || (impact?.Angular ?? angular) != SweepVector(body,3))
                    throw new InvalidDataException($"Unwind {impact} vs {row}.");
                var right = impact?.Second ?? new(b.Linear,b.Angular,b.Angular);
                var velocity = row.GetProperty(moving ? "otherVelocity" : "fixed");
                if (right.Linear != SweepVector(velocity) || moving && (right.CoreAngular != SweepVector(velocity,3) ||
                    right.Linear != SweepVector(row.GetProperty("otherBody")) ||
                    right.Angular != SweepVector(row.GetProperty("otherBody"),3)))
                    throw new InvalidDataException($"Partner {right} vs {row}.");
                check(moving ? "B8AFE9 moving partner" : "B8D110 modifier unwind",right.Linear.X,velocity[0].GetSingle(),0);
            }
        }
    }

    private static void ImpactCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var frame in cases.EnumerateArray())
        foreach (var pass in frame.GetProperty("post").GetProperty("passes").EnumerateArray())
        {
            if (!pass.TryGetProperty("solved",out var solved)) continue;
            foreach (var island in solved.EnumerateArray())
            foreach (var r in island.GetProperty("impacts").EnumerateArray())
            {
                var a = r.GetProperty("initial");
                var p = r.GetProperty("point");
                var args = r.GetProperty("args");
                VelocityAccumulator acc = new(0,0,0,SweepVector(a),SweepVector(a,3),
                    new(SweepVector(a,6),a[9].GetSingle()),BodyBasis(a,10),SweepVector(a,22));
                var actual = ContactImpact.Solve(acc,new(SweepVector(p),SweepVector(p,3),p[6].GetSingle(),
                    Coefficient:args[0].GetSingle()),args[3].GetSingle(),(byte)(args[1].GetSingle()*128));
                if (actual != ReadImpact(r)) throw new InvalidDataException($"Impact {actual} vs {r}.");
                check("C27CE0 fixed impact",actual.Impulse.X,ReadImpact(r).Impulse.X,0);
            }
        }
    }

    private static void CapsuleFeatureCases(JsonElement cases, Action<string, double, double, double> check)
    {
        Span<ProxyClosestPoint?> points = stackalloc ProxyClosestPoint?[3];
        foreach (var row in cases.EnumerateArray())
        {
            ReadCapsule(row.GetProperty("a")).Contacts(Matrix4x4.Identity,ReadCapsule(row.GetProperty("b")),
                Matrix4x4.Identity,row.GetProperty("tolerance").GetSingle(),points);
            var expected = row.GetProperty("points");
            for (int j = 0; j < points.Length; j++)
            {
                var p = expected[j];
                if (points[j] is { } hit ? p.ValueKind == JsonValueKind.Null ||
                    hit.Position != SweepVector(p) || hit.Normal != SweepVector(p,3) : p.ValueKind != JsonValueKind.Null)
                    throw new InvalidDataException($"Capsule feature {j}: {points[j]} vs {row}.");
                check("C94190 capsule features",points[j]?.Distance ?? 0,
                    p.ValueKind == JsonValueKind.Null ? 0 : p[6].GetSingle(),0);
            }
        }
    }

    private static void CoefficientCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int i = 0;
        foreach (var row in cases.EnumerateArray())
        {
            float value = row[0].GetSingle();
            check("19BA8C0 decoded float", HavokByte.Decode((byte)i++), value, 0);
            for (int j = 0; j < 3; j++)
            {
                float input = j == 0 ? Math.Max(0, MathF.BitDecrement(value)) : j == 1 ? value : MathF.BitIncrement(value);
                check("AA4190 compact float", HavokByte.Encode(input), row[j+1].GetByte(), 0);
            }
        }
        if (i != 256) throw new InvalidDataException("Missing compact float codes.");
    }

    private static void ContactLifetimeCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            var materials = test.GetProperty("materials");
            static ContactMaterial Material(JsonElement m) => new(m[0].GetUInt16(),m[1].GetSingle(),
                m[2].GetSingle(),m[3].GetByte());
            List<ContactOperation> calls = [];
            byte cap = 0;
            int step = -1, notice = 0;
            bool reject = false;
            JsonElement notices = default;
            List<ContactListener?> Register(JsonElement list,int side)
            {
                List<ContactListener?> result = [];
                foreach (var item in list.EnumerateArray())
                {
                    int index = item.GetInt32();
                    result.Add(index < 0 ? null : new ContactListener(edit =>
                    {
                        var p = edit.Point;
                        var expected = notices[notice++];
                        if (side != edit.Source || index != expected[0].GetInt32() || p.Id != expected[1].GetInt32() ||
                            p.Geometry.Coefficient != HavokByte.Decode(expected[2].GetByte()) ||
                            p.Restitution != expected[3].GetByte() ||
                            (p.Geometry.ImpulseLimit ?? 0) != HavokByte.Decode(expected[4].GetByte()) ||
                            edit.Removing != (expected.GetArrayLength() == 5))
                            throw new InvalidDataException($"Discovery listener {index}, point {p.Id} vs {expected}.");
                        check("B68AB0 discovery callbacks",index,expected[0].GetInt32(),0);
                        if (edit.Removing) return;
                        if (edit.Reject != (expected[6].GetInt32()!=0) || edit.Delay != expected[5].GetUInt16())
                            throw new InvalidDataException("Discovery event edits.");
                        if (index == 5)
                        {
                            edit.Delay = (ushort)(step%6);
                            p.Geometry = p.Geometry with { Coefficient = HavokByte.Decode((byte)(24+step%20)),
                                ImpulseLimit = step%4 == 0 ? null : HavokByte.Decode(40) };
                            p.Restitution = (byte)(step%3 == 0 ? 64 : 0);
                            edit.Reject = reject;
                        }
                        if (index == 1 && step%5 == 0)
                        {
                            edit.Reject = false;
                            edit.Delay = 7;
                            p.Geometry = p.Geometry with { Coefficient = HavokByte.Decode(48), ImpulseLimit = null };
                            p.Restitution = 32;
                        }
                        if (index == 3 && step%7 == 0) edit.Reject = true;
                    }));
                }
                return result;
            }
            ContactListeners? listeners = test.TryGetProperty("listeners",out var lists) ? new()
                { First = Register(lists[0],0), Second = Register(lists[1],1), World = Register(lists[2],2) } : null;
            ContactManifold manager = null!;
            manager = new(Material(materials[0]),Material(materials[1])) { Listeners = listeners, Observe = op =>
            {
                calls.Add(op);
                if (cap != 0 && op.Change == ContactChange.Add)
                {
                    var point = manager.Points[manager.Slots[op.Id]];
                    point.Geometry = point.Geometry with { ImpulseLimit = HavokByte.Decode(cap) };
                }
            }};
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                calls.Clear();
                step++;
                notice = 0;
                if (listeners != null) notices = row.GetProperty("notices");
                if (row.TryGetProperty("reservations",out var reservations))
                    foreach (var request in reservations.EnumerateArray())
                    {
                        bool ok = manager.TryReserve(request[0].GetInt32());
                        if (ok != (request[1].GetInt32() == 0)) throw new InvalidDataException("Reservation outcome.");
                        check("B7D6F0 reserved points",manager.Reserved,request[2].GetInt32(),0);
                    }
                if (row.TryGetProperty("add", out var point))
                {
                    cap = row.TryGetProperty("cap",out var code) ? code.GetByte() : (byte)0;
                    reject = row.GetProperty("reject").GetBoolean();
                    ContactBody Body(int i)
                    {
                        var input = row.GetProperty("inputs")[i];
                        return new(SweepVector(input),SweepVector(input,3),SweepVector(input,6),
                            materials[i][4].GetSingle(),row.GetProperty("keys")[i].Deserialize<uint[]>()!);
                    }
                    var id = manager.Add(new(SweepVector(point),SweepVector(point,4),point[7].GetSingle()),
                        Body(0),Body(1),row.GetProperty("flip").GetInt32()!=0,row.GetProperty("fast").GetInt32()!=0,
                        listeners == null && reject);
                    check("B7D3B0 contact ID", id, row.GetProperty("result").GetInt32(), 0);
                }
                else manager.Remove(row.GetProperty("remove").GetInt32());
                if (listeners != null)
                {
                    var counts = row.GetProperty("counts");
                    if (notice != notices.GetArrayLength() || listeners.First.Count != counts[0].GetInt32() ||
                        listeners.Second.Count != counts[1].GetInt32() || listeners.World.Count != counts[2].GetInt32())
                        throw new InvalidDataException("Discovery listener counts.");
                    check("B7D5F2 accepted delay",manager.ProcessCountdown,row.GetProperty("delay").GetUInt16(),0);
                }
                var events = row.GetProperty("events");
                if (events.GetArrayLength() != calls.Count) throw new InvalidDataException("Contact lifetime calls.");
                for (int j = 0; j < calls.Count; j++)
                {
                    var e = events[j];
                    ContactOperation expected = new(Enum.Parse<ContactChange>(e[0].GetString()!,true),
                        e.GetArrayLength() > 1 ? e[1].GetInt32() : -1, e.GetArrayLength() > 2 ? e[2].GetSingle() : 0);
                    if (calls[j] != expected) throw new InvalidDataException($"Contact call {calls[j]} vs {expected}.");
                    check("B7D59B contact lifetime", calls[j].Speed,expected.Speed,0);
                }
                var stats = row.GetProperty("stats");
                var m = row.GetProperty("manifold");
                var slots = row.GetProperty("slots");
                if (row.TryGetProperty("idCapacity",out var idCapacity))
                {
                    uint capacity = manager.IdCapacity == 8 ? 0x80000008 : (uint)manager.IdCapacity;
                    check("B8D8DB ID capacity",capacity,idCapacity.GetUInt32(),0);
                    check("B8CC40 atom allocation",manager.AllocationBytes,row.GetProperty("allocation").GetInt32(),0);
                }
                if (manager.PeakSchemaBytes != stats[0].GetInt32() || manager.SchemaBytes != stats[1].GetInt32() ||
                    manager.ResultCount != stats[2].GetInt32() || manager.ResultCount != stats[3].GetInt32() ||
                    manager.Capacity != row.GetProperty("capacity").GetInt32() || manager.Limit != row.GetProperty("limit").GetInt32() ||
                    manager.AtomBytes != row.GetProperty("size").GetInt32() ||
                    manager.Friction.Flags != m[0].GetUInt16() || manager.Friction.Axis != m[1].GetUInt16() ||
                    manager.Friction.Radius != m[2].GetSingle() || manager.Friction.Rolling.Coefficient != m[3].GetUInt16() ||
                    !manager.Slots.SequenceEqual(row.GetProperty("ids").EnumerateArray().Select(v => v.GetByte())) ||
                    manager.Points.Count != slots.GetArrayLength())
                    throw new InvalidDataException($"Contact storage {manager.AtomBytes} {manager.SchemaBytes} vs {row}.");
                check("B8C8B0 contact storage", manager.Capacity,row.GetProperty("capacity").GetInt32(),0);
                for (int j = 0; j < manager.Points.Count; j++)
                {
                    var p = manager.Points[j];
                    var r = slots[j];
                    if (manager.Slots[p.Id] != j || p.Geometry.Position.X != r[0].GetSingle() ||
                        p.History != new ContactHistory(new(r[1].GetSingle(),r[2].GetSingle()),r[7].GetSingle()) ||
                        HavokByte.Encode(p.Geometry.Coefficient) != r[3].GetByte() || p.Restitution != r[4].GetByte() ||
                        (p.Geometry.ImpulseLimit ?? 0) != HavokByte.Decode(r[5].GetByte()) ||
                        (p.Fresh ? 1 : 0)+(p.Paired ? 2 : 0) != r[6].GetByte() ||
                        !p.Keys.SequenceEqual(r.EnumerateArray().Skip(8).Select(v => v.GetUInt32())))
                        throw new InvalidDataException($"Contact slot {j}: {p.Geometry} {p.History} vs {r}.");
                    check("B7E2B0 retained point",p.Geometry.Position.X,r[0].GetSingle(),0);
                }
            }
        }
    }

    private static FrictionHistory ReadManifold(JsonElement h) => new(h[0].GetUInt16(), h[1].GetUInt16(),
        h[2].GetSingle(), h[7].GetSingle(), h[8].GetSingle(), h[9].GetSingle(), h[10].GetSingle())
        { Rolling = new(h[3].GetUInt16(), h[4].GetUInt16(), h[5].GetUInt16(), h[6].GetUInt16()) };

    private sealed class LiveContactCallbacks
    {
        private readonly List<(int Listener, ContactNotice Notice)> calls = [];
        private readonly List<Action<ContactNotice>?> world;
        private ContactHistory[][] before = [];

        private readonly List<(int Calls, int Listener, IReadOnlyList<ImpulseBreach> Batch)> batches = [];
        public JointReports? Reports { get; }
        public LiveContactCallbacks(bool limited)
        {
            world = [n => calls.Add((0,n)), null, n => calls.Add((1,n))];
            if (!limited) return;
            Reports = new(float.PositiveInfinity);
            Action<IReadOnlyList<ImpulseBreach>> repeat = b => batches.Add((calls.Count,1,b));
            Reports.Batches.AddRange([b => batches.Add((calls.Count,0,b)), null, repeat, repeat]);
        }
        public ContactObservers Observers() => new()
        {
            World = world, Body = { n => calls.Add((2,n)) }, Partner = { n => calls.Add((3,n)) }
        };

        public void Request(JointRagdoll island, JsonElement rig, JsonElement input)
        {
            calls.Clear();
            batches.Clear();
            if (input.TryGetProperty("caps",out var caps))
                foreach (var cap in caps.EnumerateArray())
                {
                    ref var point = ref island.Patches[cap[0].GetInt32()].Points[0];
                    point = point with { ImpulseLimit = HavokByte.Decode(cap[1].GetByte()) };
                }
            before = new ContactHistory[island.Patches.Length][];
            for (int h = 0; h < before.Length; h++)
            {
                var patch = island.Patches[h];
                before[h] = patch.History.ToArray();
                patch.RequestFullManifold = (input.GetProperty("requests")[h].GetInt32() & 8) != 0;
                var points = rig.GetProperty("patches")[h].GetProperty("points");
                int mask = input.GetProperty("fresh")[h].GetInt32();
                for (int j = 0; j < points.GetArrayLength(); j++)
                    if ((mask & (1 << j)) != 0) patch.MarkNew(j, points[j].GetProperty("restitution").GetByte());
            }
        }

        public void Check(JointRagdoll island, RagdollMotors motors, JsonElement rig, JsonElement input, float duration,
            Action<string, double, double, double> check)
        {
            float? threshold = null;
            if (Reports != null)
            {
                threshold = rig.GetProperty("solver").GetProperty("impact").GetSingle();
                check("B8AC70 limited impacts",island.Impacts.Count,input.TryGetProperty("impacts",out var count) ? count.GetInt32() : 0,0);
                if (island.Patches[0].Partner.HasValue && island.Impacts.Count != 0)
                {
                    var pairs = input.GetProperty("pairs");
                    if (pairs.GetArrayLength() != island.Impacts.Count) throw new InvalidDataException("Moving impact count.");
                    for (int j = 0; j < island.Impacts.Count; j++)
                    {
                        var hit = island.Impacts[j].Response;
                        Compare(pairs[j][0],new(hit.Linear,hit.Angular,hit.CoreAngular));
                        Compare(pairs[j][1],hit.Second);
                    }
                    void Compare(JsonElement r, ImpactVelocity v)
                    {
                        if (v.Linear != SweepVector(r) || v.Angular != SweepVector(r,3) ||
                            v.Linear != SweepVector(r,6) || v.CoreAngular != SweepVector(r,9))
                            throw new InvalidDataException($"Moving impact velocity {v} vs {r}.");
                        check("B8B03A live impact bodies",v.Angular.X,r[3].GetSingle(),0);
                    }
                }
                var records = input.TryGetProperty("breaches",out var groups) ? groups.EnumerateArray().ToArray() : [];
                if (batches.Count != records.Length) throw new InvalidDataException("Breach callback count.");
                for (int i = 0; i < batches.Count; i++)
                {
                    var (time,listener,batch) = batches[i];
                    var r = records[i];
                    if (time != r[0].GetInt32() || listener != r[1].GetInt32() || batch.Count != r[2].GetArrayLength())
                        throw new InvalidDataException($"Breach callback {time}:{listener} vs {r}.");
                    for (int j = 0; j < batch.Count; j++)
                    {
                        var b = batch[j];
                        var entry = r[2][j];
                        int id = entry[1].GetInt32();
                        int flags = b.Patch == null ? 0 : b.Immediate ? 0x10001 : 0x10000;
                        if (b.Point != entry[2].GetInt32() ||
                            (b.Patch == null ? b.Joint != motors.Constraints[id] : b.Patch != island.Patches[id]))
                            throw new InvalidDataException($"Breach record {b} vs {entry}.");
                        check("B6C6B0 mixed reports",flags,entry[0].GetInt32(),0);
                    }
                }
            }
            var expected = input.GetProperty("calls");
            if (calls.Count != expected.GetArrayLength()) throw new InvalidDataException("Contact notice count.");
            float delta = duration * (1f / rig.GetProperty("solver").GetProperty("steps").GetInt32());
            for (int i = 0; i < calls.Count; i++)
            {
                var (observer, notice) = calls[i];
                var r = expected[i];
                int h = r[0].GetInt32(), j = r[1].GetInt32();
                if (notice.Patch != island.Patches[h] || notice.Point != j || observer != r[2].GetInt32() ||
                    notice.Source != r[3].GetInt32() || notice.Full != (r[4].GetInt32() != 0) ||
                    notice.First != (r[5].GetInt32() != 0) || notice.Last != (r[6].GetInt32() != 0) ||
                    notice.Speed != r[7].Deserialize<float?>())
                    throw new InvalidDataException($"Contact observer {observer} {notice} vs {r}.");
                check("B8D310 contact notice", observer, r[2].GetInt32(), 0);
                if (observer == 1 && notice.Speed is { } speed)
                {
                    var point = rig.GetProperty("patches")[h].GetProperty("points")[j];
                    float inverse = rig.GetProperty("inertia")[notice.Patch.Body][3].GetSingle();
                    if (notice.Patch.Partner is { } partner)
                        inverse += rig.GetProperty("inertia")[partner][3].GetSingle();
                    byte code = point.GetProperty("restitution").GetByte();
                    before[h][j] = code > 38 && speed < -threshold
                        ? new(new(0,before[h][j].Result.Error),0)
                        : RagdollPatch.InitialResponse(notice.Patch.Points[j], speed, inverse, delta, code, threshold);
                    check("B53110 separating velocity", speed, r[7].GetSingle(), 0);
                }
            }
            foreach (var group in input.GetProperty("prepared").EnumerateArray())
            {
                int h = group[0].GetInt32();
                if (island.Patches[h].RequestFullManifold) throw new InvalidDataException("Unconsumed contact request.");
                for (int j = 0; j < before[h].Length; j++)
                {
                    var r = group[1][j];
                    if (before[h][j] != new ContactHistory(new(r[0].GetSingle(), r[1].GetSingle()), r[3].GetSingle()) ||
                        (r[2].GetInt32() & 3) != (island.Patches[h].Paired[j] ? 2 : 0))
                        throw new InvalidDataException($"Contact initialization {before[h][j]} vs {r}.");
                    check("B8D671 point initialization", before[h][j].Offset, r[3].GetSingle(), 0);
                }
            }
        }
    }

    private static RagdollPatch ReadPatch(JsonElement patch, LiveContactCallbacks? callbacks)
    {
        if (patch.TryGetProperty("material", out var m))
        {
            ContactMaterial material = new(m[0].GetUInt16(),m[1].GetSingle(),m[2].GetSingle(),0);
            return new(0, patch.GetProperty("priority").GetInt32(), new ContactManifold(material,material));
        }
        var points = patch.GetProperty("points").EnumerateArray().ToArray();
        return new(patch.GetProperty("owner").GetInt32(), patch.GetProperty("priority").GetInt32(),
            points.Select(p => new ContactNormal(default, Vector3.UnitZ, 0,
                ImpulseLimit: p.TryGetProperty("cap",out var cap) && cap.GetByte() != 0 ? HavokByte.Decode(cap.GetByte()) : null,
                Coefficient: p.GetProperty("coefficient").GetSingle())).ToArray(),
            points.Select(p => new ContactHistory(new(p.GetProperty("impulse").GetSingle(), 0), 0)).ToArray(),
            ReadManifold(patch.GetProperty("manifold")), points.Select(p => p.GetProperty("paired").GetBoolean()).ToArray())
            {
                Observers = callbacks?.Observers(),
                Partner = patch.TryGetProperty("partner",out var partner) ? partner.GetInt32() : null,
                PropertiesAddress = patch.TryGetProperty("properties",out var address) ? address.GetUInt64() : null
            };
    }

    private sealed class LiveBodySweep
    {
        private readonly AxisSweep<object> sweep;
        private readonly object[] handles;
        private readonly RagdollIsland[] islands;
        private readonly RigidAgents<object>? agents;
        private readonly RigidIslands<object>? topology;
        public RigidIslands<object>? World => topology;
        public JointRagdoll? Joined => topology?.Active.Count == 1 && topology.Inactive.Count == 0
            ? (JointRagdoll)topology.Active[0].Key : null;
        public int Lead => Joined == null ? -1 : Array.IndexOf(handles,topology!.Active[0].Bodies[0])/4;
        private readonly List<(int A,int B,ushort[] Features,int Delay,ContactHistory[] History,float Old,float New)> warped = [];
        private float[]? bases;
        private float[] Times() => islands.SelectMany(i => i.Motions.ToArray().Select(m => m.Frame.Sweep!.Value.BaseTime)).ToArray();
        private readonly List<int> searches = [], consolidation = [];
        public void Maintain(JsonElement pass, Action<string, double, double, double> check, PhysicsSelection? selection = null)
        {
            if (pass.TryGetProperty("maintained",out _)) bases = Times();
            if (pass.TryGetProperty("maintenance",out var expected))
            {
                var previous = Joined;
                int visited = 0;
                bool any = pass.TryGetProperty("checks",out var checks);
                void Visit(RigidIsland<object> i) => check("B608C0 live split visit",i.Slot,checks[visited++].GetInt32(),0);
                if (selection is { } current)
                {
                    int count = 0;
                    bool mapped = pass.TryGetProperty("remap",out var remap);
                    topology!.SplitJoints(current,Visit,map =>
                    {
                        foreach (int id in map) check("C12900 joint grouping",id,remap[count++].GetInt32(),0);
                    });
                    if (count != (mapped ? remap.GetArrayLength() : 0)) throw new InvalidDataException("Joint remapping.");
                }
                else topology!.SplitActive(true,visit:Visit);
                if (visited != (any ? checks.GetArrayLength() : 0) ||
                    topology.Active.Count+topology.Inactive.Count != expected.GetArrayLength())
                    throw new InvalidDataException("Island maintenance traversal.");
                check("B5FF62 live separation",previous != null && Joined == null ? 1 : 0,pass.TryGetProperty("split",out _) ? 1 : 0,0);
                int Driver(RigidIsland<object> part) => Array.IndexOf(handles,part.Bodies[0])/4;
                if (pass.TryGetProperty("owners",out var owners) &&
                    (!topology.Active.Select(Driver).SequenceEqual(owners[0].Deserialize<int[]>()!) ||
                     !topology.Inactive.Select(Driver).SequenceEqual(owners[1].Deserialize<int[]>()!)))
                    throw new InvalidDataException("Maintenance owner order.");
                int slot = 0;
                foreach (var part in topology.Active.Concat(topology.Inactive))
                {
                    var u = part.Usage;
                    int[] actual = [u.Peak,u.Schema,u.Results,u.Scratch,u.Constraints,part.Phase,part.Flags31,part.Flags32];
                    for (int j = 0; j < actual.Length; j++)
                        check("B6CE74 maintained islands",actual[j],expected[slot][j].GetInt32(),0);
                    slot++;
                    if (part.Bodies.Any(b => topology.Owner(b) != part) ||
                        part.Bodies.Count == 4 && part.Key != islands[Driver(part)]) throw new InvalidDataException("Separated rig ownership.");
                }
            }
        }
        public void Prepare(JsonElement pass, Action<string, double, double, double> check)
        {
            Maintain(pass,check);
            var budget = pass.GetProperty("budget");
            var estimate = topology!.Prepare();
            check("B6E286 live peak bytes",estimate.PeakBytes,budget[0].GetInt32(),0);
            check("B6E286 live total bytes",estimate.TotalBytes,budget[1].GetInt32(),0);
            check("B6E286 largest island",estimate.Largest!.Slot,budget[2].GetInt32(),0);
        }
        private readonly bool fast;
        private readonly float? tolerance;
        private readonly GskDiscrete? gsk;
        public readonly int[][] Keys;
        public readonly bool Expanded;
        private readonly List<float[]> edits = [];
        private readonly List<int[]> growth = [];
        private readonly List<float?[]> responses = [];
        private readonly bool respond;
        private readonly bool internalContacts;
        private int responseCount;
        private int offer;

        private ContactListeners PairListeners(object moving, object obstacle)
        {
            int a = Array.IndexOf(handles,moving), b = Array.IndexOf(handles,obstacle);
            ContactListener Listener(int observer) => new(edit =>
            {
                var p = edit.Point;
                byte friction = HavokByte.Encode(p.Geometry.Coefficient);
                if (edit.Removing)
                {
                    edits.Add([1,a,b,observer,p.Id,friction,p.Restitution]);
                    return;
                }
                edits.Add([0,a,b,observer,p.Id,friction,p.Restitution,edit.Delay,edit.Reject ? 1 : 0]);
                if (observer == handles.Length)
                {
                    offer++;
                    edit.Reject = offer%4 == 0;
                    edit.Delay = (ushort)(offer%3);
                    p.Geometry = p.Geometry with { Coefficient = HavokByte.Decode((byte)(24+offer%16)) };
                    p.Restitution = (byte)(offer%2 == 0 ? 0 : 16);
                }
                else if (observer == b && offer%7 == 0) edit.Reject = false;
            }, output =>
            {
                List<float> row = [2,a,b,observer];
                for (int j = 0; j < output.Count; j++)
                {
                    var item = output[j];
                    var p = item.Properties;
                    row.AddRange([p.Id,HavokByte.Encode(p.Geometry.Coefficient),p.Restitution,
                        item.Hit.Distance,p.Geometry.Distance]);
                    if (observer == a)
                    {
                        p.Geometry = p.Geometry with { Coefficient = HavokByte.Decode((byte)(34+j)) };
                        item.Hit = item.Hit with { Distance = item.Hit.Distance - .00390625f*(j+1) };
                    }
                }
                edits.Add(row.ToArray());
            }, respond ? response =>
            {
                var p = response.Point;
                if (observer != (response.Source == 2 ? handles.Length : response.Source == 0 ? a : b))
                    throw new InvalidDataException("Response listener source.");
                int flags = (p.Fresh ? 1 : 0) | (p.Paired ? 2 : 0) | (p.Geometry.Disabled ? 8 : 0);
                responses.Add([a,b,observer,response.Slot,response.Full ? 1 : 0,response.First ? 1 : 0,
                    response.Last ? 1 : 0,HavokByte.Encode(p.Geometry.Coefficient),p.Restitution,flags,
                    p.Geometry.Distance,response.Speed]);
                if (response.Source == 2)
                {
                    responseCount++;
                    p.Geometry = p.Geometry with { Coefficient = HavokByte.Decode((byte)(28+responseCount%15)),
                        Distance = p.Geometry.Distance + .001953125f };
                    p.Restitution = (byte)(responseCount%3 == 0 ? 32 : 64);
                    if (response.Speed.HasValue)
                        response.SetSpeed((responseCount%3) switch { 0 => -2, 1 => -.5f, _ => .25f });
                }
                else if (response.Source == 0)
                {
                    p.Geometry = p.Geometry with { Disabled = responseCount%9 == 0 };
                    if (response.Speed.HasValue && responseCount%5 == 0) response.SetSpeed(-1.5f);
                }
            } : null);
            return new() { World = [Listener(handles.Length)], First = [Listener(a)], Second = [Listener(b)] };
        }

        public LiveBodySweep(JsonElement spec, JsonElement rigs, RagdollIsland[] islands, Action<string, double, double, double> check)
        {
            this.islands = islands;
            respond = spec.TryGetProperty("responses",out _);
            internalContacts = spec.TryGetProperty("internal",out _);
            bool join = spec.TryGetProperty("joined",out _);
            sweep = NewSweep<object>(spec);
            var boxes = spec.GetProperty("initial");
            handles = new object[boxes.GetArrayLength()];
            Keys = new int[handles.Length][];
            Expanded = spec.TryGetProperty("expanded",out _);
            if (spec.TryGetProperty("gsk",out var quality))
                gsk = new(default,quality[0].GetSingle(),quality[1].GetSingle(),quality[2].GetSingle());
            if (spec.TryGetProperty("matrix",out var matrix))
            {
                SkyrimCollisionFilter filter = new();
                if (spec.TryGetProperty("fast",out var immediate))
                {
                    fast = immediate.GetBoolean();
                    tolerance = rigs[0].GetProperty("refit").GetProperty("tolerance").GetSingle();
                    if (spec.TryGetProperty("layers",out var layers))
                    {
                        int layer = 4;
                        foreach (var mask in layers.EnumerateArray()) filter.SetLayer(layer++,mask.GetUInt64());
                    }
                    else
                    {
                        filter.SetLayer(4,1UL << (join ? 5 : internalContacts ? 4 : 6));
                        filter.SetLayer(5,1UL << (join ? 4 : internalContacts ? 5 : 7));
                    }
                }
                agents = new(filter,spec.GetProperty("continuous").GetBoolean())
                {
                    Warped = (entry,old,next) => warped.Add((Array.IndexOf(handles,entry.First),Array.IndexOf(handles,entry.Second),
                        entry.FeatureIds.ToArray(),entry.ProcessCountdown,entry.Support!.Manager!.Points.Select(p => p.History).ToArray(),old,next)),
                    Listeners = spec.TryGetProperty("edits",out _) ? PairListeners : null,
                    Growth = rigs[0].TryGetProperty("reserved",out _) ? (body,master,old,next) =>
                        growth.Add([Array.IndexOf(handles,body),master ? 1 : 0,old,next]) : null
                };
                for (int k = 0; k < 100; k++)
                    check("B35320 pair quality",RigidAgentRoute.PairQuality(k/10,k%10),matrix[k].GetByte(),0);
            }
            bool cluster = internalContacts || rigs[0].TryGetProperty("obstacles",out _);
            ContactMaterial? Material(int i, int bone = -1)
            {
                if (!cluster) return null;
                var m = bone >= 0 && rigs[i].TryGetProperty("materials",out var materials)
                    ? materials[bone] : rigs[i].GetProperty("patches")[0].GetProperty("material");
                return new(m[0].GetUInt16(),m[1].GetSingle(),m[2].GetSingle(),0);
            }
            for (int j = 0; j < handles.Length; j++)
            {
                handles[j] = new();
                Keys[j] = new int[6];
                if (j >= 4*islands.Length)
                {
                    int i = j%islands.Length;
                    var target = cluster ? rigs[i].GetProperty("obstacles")[j/islands.Length-4] : rigs[i].GetProperty("obstacle");
                    var frame = BodyMatrix(target.GetProperty("frame"));
                    var shape = ReadPrimitive(target.GetProperty("shape"));
                    var bounds = shape.Bounds(frame,tolerance!.Value*.5f);
                    if (bounds != SweepBox(boxes[j])) throw new InvalidDataException("Fixed obstacle bounds.");
                    sweep.Add(handles[j],bounds);
                    agents!.Register(handles[j],new(new(),spec.GetProperty("filters")[j].GetUInt32(),
                        spec.GetProperty("qualities")[j].GetByte(),shape,() => frame)
                        { Fixed = true, ProcessDelay = rigs[i].GetProperty("processDelay")[1].GetUInt16(),
                          EntityId = cluster ? target.GetProperty("uid").GetUInt32() : 0, Material = Material(i) });
                    if (!cluster) agents.BindSupport(handles[4*i],handles[j],((JointRagdoll)islands[i]).Patches[0]);
                    continue;
                }
                sweep.Add(handles[j],SweepBox(boxes[j]));
                var island = islands[j/4];
                int bone = j%4;
                ConstraintCapacity? reserved = null;
                if (rigs[j/4].TryGetProperty("reserved",out var slots))
                    reserved = new(slots[bone][0].GetInt32(),slots[bone][1].GetInt32());
                agents?.Register(handles[j],new(island,spec.GetProperty("filters")[j].GetUInt32(),
                    spec.GetProperty("qualities")[j].GetByte(),ReadPrimitive(rigs[j/4].GetProperty("refit").GetProperty("shapes")[bone]),
                    () => island.Motions[bone].Frame.Current)
                    { ProcessDelay = tolerance == null ? (ushort)0 : rigs[j/4].TryGetProperty("materials",out var materials)
                          ? materials[bone][3].GetUInt16() : rigs[j/4].GetProperty("processDelay")[0].GetUInt16(),
                      Body = bone, Material = Material(j/4,bone), Reserved = reserved,
                      MotionRadius = rigs[j/4].GetProperty("refit").GetProperty("shapes")[bone][1].GetSingle(),
                      IncludeJointSlaves = rigs[j/4].TryGetProperty("jointSlaves",out _),
                      EntityId = internalContacts ? rigs[j/4].GetProperty("entities")[bone].GetUInt32() :
                          rigs[j/4].TryGetProperty("sleep",out var sleep) ? sleep[bone].GetProperty("uid").GetUInt32() : 0 });
            }
            if (join || rigs[0].TryGetProperty("sleep",out _))
            {
                int Driver(RigidIsland<object> i) => Array.IndexOf(handles,i.Bodies[0])/4;
                bool grouped = spec.TryGetProperty("minimum",out var minimum);
                topology = new(agents!)
                {
                    Rebased = _ => bases = Times(),
                    MinimumIslandSize = grouped ? minimum.GetInt32() : 0,
                    Searching = grouped ? (i,size,wake) => searches.AddRange([Driver(i),size,wake ? 1 : 0]) : null,
                    Consolidating = grouped ? (a,b) => consolidation.AddRange([Driver(a),Driver(b)]) : null
                };
                for (int i = 0; i < islands.Length; i++)
                    topology.Add(islands[i],handles[(4*i)..(4*i+4)],new(spec.TryGetProperty("separate",out _) ? 768 : 0,0x900,0,128,3),flags32:5);
            }
        }

        public void Refused(JsonElement pass, PhysicsSubstep step, Action<string,double,double,double> check)
        {
            CheckMaintenance(pass,step,bases,check);
            CheckWarps(pass,check);
            if (pass.GetProperty("solved").GetArrayLength() != 0 || pass.TryGetProperty("sweep",out _) ||
                pass.TryGetProperty("agents",out _)) throw new InvalidDataException("Collision after solver refusal.");
        }

        private void CheckWarps(JsonElement pass, Action<string, double, double, double> check)
        {
            bool hasWarps = pass.TryGetProperty("warped",out var visits);
            if (warped.Count != (hasWarps ? visits.GetArrayLength() : 0)) throw new InvalidDataException("Warped agents.");
            for (int k = 0; k < warped.Count; k++)
            {
                var (a,b,features,delay,histories,old,next) = warped[k];
                var visit = visits[k];
                if (visit.TryGetProperty("times",out var times))
                {
                    check("B7F270 live old time",old,times[0].GetSingle(),0);
                    check("B7F270 live new time",next,times[1].GetSingle(),0);
                }
                var pair = visit.GetProperty("pair");
                if (b != pair[1].GetInt32()) throw new InvalidDataException("Warped partner.");
                check("C07140 live agent wake",a,pair[0].GetInt32(),0);
                var history = visit.GetProperty("history");
                if (histories.Length != history.GetArrayLength() || delay != visit.GetProperty("delay").GetInt32() ||
                    !features.SequenceEqual(visit.GetProperty("features").Deserialize<ushort[]>()!))
                    throw new InvalidDataException("Lost agent state on wake.");
                for (int h = 0; h < histories.Length; h++)
                {
                    var item = history[h];
                    if (histories[h] != new ContactHistory(new(item[0].GetSingle(),item[1].GetSingle()),item[2].GetSingle()))
                        throw new InvalidDataException("Lost point history on wake.");
                    check("B7F270 live point wake",histories[h].Result.Impulse,item[0].GetSingle(),0);
                }
            }
            warped.Clear();
        }

        // A retry can create links before the first bounds batch. Both
        // phases append to the same per-listener native trace.
        private int listeners, lifetimes;
        private int Id(object body) => Array.IndexOf(handles,body);

        private static int[] State(RigidAgent<object> e)
        {
            if (e.GskCache is { } cache)
            {
                var a = new HashSet<int>();
                var b = new HashSet<int>();
                foreach (var contact in e.GskContacts)
                {
                    var f = contact.Features;
                    int[] ids = [f.V0,f.V1,f.V2,f.V3];
                    for (int k = 0; k < f.CountA+f.CountB; k++)
                        (k < f.CountA ? a : b).Add(ids[k]);
                }
                return [cache.V0,cache.V1,cache.V2,cache.V3,cache.CountA,cache.CountB,0xf2,0,
                    a.Count | b.Count<<8 | e.GskContacts.Count<<16];
            }
            if (e.InitialSupport is { } support) return [support.First,support.Second,0,0,1,1,support.Dimensions,0,0];
            if (e.Route.Slot == 12) return new int[11];
            return [e.Route.Child,..e.FeatureIds.ToArray().Select(id => (int)id)];
        }

        public void Refresh(JsonElement pass, Action<string,double,double,double> check)
        {
            int cursor = 0;
            var rows = pass.GetProperty("refresh");
            void Visit(object body, IReadOnlyList<RigidAgent<object>> retained, IReadOnlyList<SweepPair<object>> added)
            {
                var row = rows[cursor++];
                check("B57B21 refresh order",Id(body),row.GetProperty("body").GetInt32(),0);
                void Pairs(string label, IEnumerable<SweepPair<object>> pairs, JsonElement values)
                {
                    int i = 0;
                    foreach (var p in pairs)
                    {
                        check(label,Id(p.Moving),values[i][0].GetInt32(),0);
                        check(label,Id(p.Other),values[i++][1].GetInt32(),0);
                    }
                    if (i != values.GetArrayLength()) throw new InvalidDataException(label);
                }
                Pairs("B5752C retained link",retained.Select(e => new SweepPair<object>(e.First,e.Second)),row.GetProperty("retained"));
                Pairs("B5754A refresh offers",added,row.GetProperty("added"));
            }
            topology!.RefreshFixed(sweep,Visit,(add,p) =>
            {
                var row = pass.GetProperty("listeners")[listeners++];
                if (!add || row[0].GetInt32() != 1 || row[1].GetInt32() != Id(p.Moving))
                    throw new InvalidDataException("Refresh listener.");
                check("B7B480 refreshed support",Id(p.Other),row[2].GetInt32(),0);
            },(add,e) =>
            {
                int[] actual = [add ? 1 : 0,Id(e.First),Id(e.Second),e.Route.Command,e.Route.Slot,e.Route.Quality,..State(e)];
                if (!actual.SequenceEqual(pass.GetProperty("lifetimes")[lifetimes++].Deserialize<int[]>()!))
                    throw new InvalidDataException("Refresh agent.");
            });
            if (cursor != rows.GetArrayLength()) throw new InvalidDataException("Refresh body count.");
        }

        public bool Update(JsonElement pass, Action<string, double, double, double> check,
            PhysicsSubstep step = default, LiveJointSleep? sleeping = null, Func<int,bool>? reserve = null)
        {
            CheckMaintenance(pass,step,bases,check);
            edits.Clear();
            growth.Clear();
            int j = 0, merges = 0;
            bool failed = false;
            void Match(string label, JsonElement expected, params int[] actual)
            {
                if (!actual.SequenceEqual(expected.EnumerateArray().Select(v => v.GetInt32())))
                    throw new InvalidDataException($"{label}: {string.Join(',',actual)} vs {expected}.");
                check(label,actual[0],expected[0].GetInt32(),0);
            }
            int batchIndex = 0;
            if (pass.TryGetProperty("sweep",out var batches))
            foreach (var row in batches.EnumerateArray())
            {
                List<SweepPair<object>> added = [], removed = [];
                var batch = row.GetProperty("batch");
                if (topology != null)
                    Match("B6DF23 active body batch",batch,topology.Active[batchIndex++].Bodies.Select(Id).ToArray());
                for (int k = 0; k < batch.GetArrayLength(); k++, j++)
                {
                    int body = batch[k].GetInt32();
                    if (topology == null && body != j) throw new InvalidDataException("Body sweep order.");
                    if (Expanded)
                    {
                        var expanded = row.GetProperty("expanded")[k];
                        for (int axis = 0; axis < 6; axis++)
                            check("10D49D2 expanded keys",Keys[body][axis],expanded[axis].GetInt32(),0);
                    }
                    if (!Expanded) sweep.MoveBody(handles[body],Keys[body],added,removed);
                }
                void Dispatch(IReadOnlyList<SweepPair<object>> minus, IReadOnlyList<SweepPair<object>> plus) =>
                    agents?.Dispatch(minus,plus,
                        (add,p) => Match("B7B480 entity listeners",pass.GetProperty("listeners")[listeners++],
                            add ? 1 : 0,Id(p.Moving),Id(p.Other)),
                        p =>
                        {
                            Match("B5EEA0 merge requests",pass.GetProperty("merges")[merges++],Id(p.Moving),Id(p.Other));
                            topology?.Queue(p);
                        },
                        (add,e) => Match("C05896 agent lifetimes",pass.GetProperty("lifetimes")[lifetimes++],
                            [add ? 1 : 0,Id(e.First),Id(e.Second),e.Route.Command,e.Route.Slot,e.Route.Quality,..State(e)]));
                if (Expanded)
                {
                    bool asked = false;
                    sweep.UpdateContinuous(batch.EnumerateArray().Select(b => handles[b.GetInt32()]).ToArray(),
                        h => Keys[Id(h)],minus =>
                        {
                            removed.AddRange(minus);
                            Dispatch(minus,[]);
                        },bytes =>
                        {
                            asked = true;
                            if (reserve == null) return true;
                            Match("10D4CBF rig bytes",row.GetProperty("reserve"),bytes,listeners,lifetimes);
                            failed = !reserve(bytes);
                            return !failed;
                        },plus =>
                        {
                            added.AddRange(plus);
                            Dispatch([],plus);
                        });
                    if (reserve != null && asked != row.TryGetProperty("reserve",out _))
                        throw new InvalidDataException("Missing reservation.");
                }
                else
                {
                    AxisSweep<object>.CancelPairs(added,removed);
                    Dispatch(removed,added);
                }
                for (int k = 0; k < batch.GetArrayLength(); k++)
                {
                    var expected = row.GetProperty("keys")[k];
                    var actual = sweep.Endpoints(handles[batch[k].GetInt32()]);
                    for (int axis = 0; axis < 6; axis++)
                        check("C0B130 live endpoints",actual[axis],expected[axis].GetInt32(),0);
                }
                void Pairs(string label, List<SweepPair<object>> actual, JsonElement list)
                {
                    if (list.GetArrayLength() != actual.Count) throw new InvalidDataException($"{label} count.");
                    for (int k = 0; k < actual.Count; k++)
                    {
                        if (actual[k] != new SweepPair<object>(handles[list[k][0].GetInt32()],handles[list[k][1].GetInt32()]))
                            throw new InvalidDataException($"{label} order.");
                        check(label,Array.IndexOf(handles,actual[k].Moving),list[k][0].GetInt32(),0);
                    }
                }
                Pairs("B6D7D7 live removals",removed,row.GetProperty("removed"));
                Pairs("B6D8F7 live additions",added,row.GetProperty("added"));
                if (failed) break;
            }
            int Count(string key) => pass.TryGetProperty(key,out var v) ? v.GetArrayLength() : 0;
            if (listeners != Count("listeners") || merges != Count("merges") || lifetimes != Count("lifetimes"))
                throw new InvalidDataException("Missing entity callbacks.");
            listeners = lifetimes = 0;
            if (failed != pass.TryGetProperty("failed",out _)) throw new InvalidDataException("Unexpected collision status.");
            if (failed)
            {
                if (batchIndex != Count("sweep") || Count("agents") != 0 || Count("queries") != 0)
                    throw new InvalidDataException("Collision continued after failed bounds.");
                CheckWarps(pass,check);
                return false;
            }
            if (j != (topology?.Active.Sum(i => i.Bodies.Count) ?? 4*islands.Length))
                throw new InvalidDataException("Missing body sweep.");
            if (agents == null) return true;
            if (topology != null)
            {
                if (topology.MinimumIslandSize > 0)
                {
                    int pos = 0;
                    if (pass.TryGetProperty("searches",out var calls))
                        foreach (var call in calls.EnumerateArray())
                            Match("B62160 joint search",call,searches[pos++],searches[pos++],searches[pos++]);
                    if (pos != searches.Count || Count("consolidation") != consolidation.Count)
                        throw new InvalidDataException("Joint consolidation count.");
                    if (consolidation.Count > 0)
                        Match("B5EF36 joint consolidation",pass.GetProperty("consolidation"),consolidation.ToArray());
                    searches.Clear();
                    consolidation.Clear();
                }
                int drained = 0;
                SweepPair<object> current = default;
                void Merge(RigidIsland<object> a,RigidIsland<object> b) =>
                    Match(Expanded ? "10D578B live merge" : "B6DF68 live merge",
                        pass.GetProperty("drained")[drained++],Id(current.Moving),Id(current.Other));
                if (sleeping != null) sleeping.Drain(step,pass,p => current = p,Merge);
                else topology.Drain(visit:p => current = p,merging:Merge);
                CheckWarps(pass,check);
                if (drained != Count("drained") || topology.Active.Count != Count("agents"))
                    throw new InvalidDataException("Live island drain.");
                if (pass.TryGetProperty("retained",out var retained))
                {
                    if (Joined == null || Joined.Patches.Length != retained.GetArrayLength())
                        throw new InvalidDataException("Lost contact constraints at merge.");
                    for (int k = 0; k < Joined.Patches.Length; k++)
                    {
                        var patch = Joined.Patches[k];
                        var manager = patch.Manager!;
                        Match("B5F16B retained contact",retained[k].GetProperty("pair"),patch.Body,patch.Partner!.Value);
                        var history = retained[k].GetProperty("history");
                        if (manager.Friction != ReadManifold(retained[k].GetProperty("manifold")) ||
                            manager.Points.Count != history.GetArrayLength())
                            throw new InvalidDataException("Changed manifold at merge.");
                        for (int t = 0; t < manager.Points.Count; t++)
                        {
                            var h = history[t];
                            var point = manager.Points[t].History;
                            if (point != new ContactHistory(new(h[0].GetSingle(),h[1].GetSingle()),h[2].GetSingle()))
                                throw new InvalidDataException("Changed point at merge.");
                            check(Expanded ? "10D5280 retained history" : "C066E0 retained history",
                                point.Result.Impulse,h[0].GetSingle(),0);
                        }
                    }
                }
            }
            if (responses.Count != Count("responses")) throw new InvalidDataException("Response count.");
            for (int k = 0; k < responses.Count; k++)
            {
                var expected = pass.GetProperty("responses")[k];
                if (!responses[k].SequenceEqual(expected.EnumerateArray().Select(v =>
                    v.ValueKind == JsonValueKind.Null ? (float?)null : v.GetSingle())))
                    throw new InvalidDataException($"Response {k}: {string.Join(',',responses[k])} vs {expected}.");
                check("B68940 response listeners",responses[k][2]!.Value,expected[2].GetInt32(),0);
            }
            responses.Clear();
            int queries = 0;
            for (int i = 0; i < (topology?.Active.Count ?? islands.Length); i++)
            {
                var owner = topology?.Active[i].Key ?? islands[i];
                var track = agents.Track(owner);
                var expected = pass.GetProperty("agents")[i];
                if (track.Count != expected.GetArrayLength()) throw new InvalidDataException("Agent count.");
                for (int k = 0; k < track.Count; k++)
                {
                    var e = track[k];
                    if (e.TrackIndex != k || agents.Links(e.First)[e.FirstIndex] != e || agents.Links(e.Second)[e.SecondIndex] != e)
                        throw new InvalidDataException("Broken agent links.");
                    Match("C06DE0 agent tracks",expected[k],Id(e.First),Id(e.Second),e.FirstIndex,e.SecondIndex,
                        e.Route.Command,e.Route.Slot,e.Route.Quality);
                    if (Expanded)
                        Match("10D53F5 continuous agent",pass.GetProperty("queries")[queries++],Id(e.First),Id(e.Second));
                }
                if (tolerance is not { } margin) continue;
                var island = (JointRagdoll)owner;
                int rig = Joined == null ? Array.IndexOf(islands,island) : Lead;
                int Global(int body) => topology == null ? 4*rig+body : Id(topology.Active[i].Bodies[body]);
                agents.Process(island,margin,fast,gsk is { } config ?
                    config with { Interval = new(step.Start,step.CollisionEnd) } : null);
                if (pass.TryGetProperty("cluster",out var cluster))
                {
                    if (cluster[i].TryGetProperty("usage",out var usage))
                    {
                        var current = topology!.Active[i];
                        var u = current.Usage;
                        Match("B8CE6F live island usage",usage,u.Peak,u.Schema,u.Results,u.Scratch,u.Constraints,
                            current.Flags31,current.Flags32);
                    }
                    if (cluster[i].TryGetProperty("capacity",out var capacity))
                        for (int k = 0; k < 4; k++)
                        {
                            var actual = agents.Capacity(handles[4*i+k]);
                            Match("B82C85 constraint capacity",capacity[k],actual.Masters,actual.Slaves);
                        }
                    var order = cluster[i].GetProperty("order");
                    var contacts = cluster[i].GetProperty("contacts");
                    if (contacts.GetArrayLength() != track.Count) throw new InvalidDataException("Cluster track size.");
                    if (cluster[i].TryGetProperty("reverse",out var reverse))
                    {
                        if (island.Masters.Length != order.GetArrayLength()) throw new InvalidDataException("Master count.");
                        for (int k = 0; k < island.Masters.Length; k++)
                        {
                            var (body,contact) = island.Masters[k];
                            int h = -1;
                            if (contact != null)
                            {
                                var e = track.Single(e => e.Support == contact);
                                if (Id(e.First) != Global(body)) throw new InvalidDataException("Master owner.");
                                if (internalContacts)
                                {
                                    h = contact.Partner!.Value;
                                    if (Global(h) != Id(e.Second)) throw new InvalidDataException("Slave owner.");
                                    check("B828AE moving slave",h,order[k][1].GetInt32(),0);
                                }
                                else h = (Id(e.Second)-8-rig)/islands.Length;
                            }
                            Match("B82A45 joint and contact order",order[k],body,h);
                        }
                        for (int h = 0; h < reverse.GetArrayLength(); h++)
                        {
                            var endpoint = handles[internalContacts ? Global(h) : 8+islands.Length*h+rig];
                            var children = agents.JointSlaves(endpoint);
                            var list = agents.Constraints(endpoint);
                            check("B82C85 slave count",children.Length+list.Count,reverse[h].GetArrayLength(),0);
                            for (int k = 0; k < children.Length; k++)
                                check("B82C53 joint slave prefix",children[k],-reverse[h][k].GetInt32(),0);
                            for (int k = 0; k < list.Count; k++)
                            {
                                int slot = children.Length+k;
                                if (list[k].ConstraintIndex != slot) throw new InvalidDataException("Slave index.");
                                check("B82D80 slave order",Id(list[k].First),Global(reverse[h][slot].GetInt32()),0);
                            }
                        }
                    }
                    else
                    {
                        check("B82800 attached contacts",island.Patches.Length,order.GetArrayLength(),0);
                        for (int k = 0; k < island.Patches.Length; k++)
                        {
                            var active = island.Patches[k];
                            var entry = track.Single(e => e.Support == active);
                            check("B82A45 master order",Id(entry.Second),8+islands.Length*order[k].GetInt32()+i,0);
                        }
                    }
                    for (int k = 0; k < track.Count; k++) CheckContact(track[k],contacts[k],check);
                    continue;
                }
                var record = pass.GetProperty("discovery")[i];
                var patch = island.Patches[0];
                if (record.ValueKind == JsonValueKind.Null)
                {
                    var manager = patch.Manager!;
                    if (track.Count != 0 || manager.Points.Count != 0 || manager.CallbackPending || patch.RequestFullManifold)
                        throw new InvalidDataException("Orphan support.");
                    continue;
                }
                CheckContact(track.Single(),record,check);
            }
            if (Expanded && queries != Count("queries")) throw new InvalidDataException("Continuous agent query count.");
            if (growth.Count != Count("growth")) throw new InvalidDataException("Constraint allocation count.");
            for (int k = 0; k < growth.Count; k++)
                Match(growth[k][1] == 1 ? "C01FC0 master growth" : "B82C75 slave growth",pass.GetProperty("growth")[k],growth[k]);
            if (edits.Count != Count("edits")) throw new InvalidDataException($"Listener count {edits.Count} vs {Count("edits")}.");
            for (int k = 0; k < edits.Count; k++)
            {
                var expected = pass.GetProperty("edits")[k];
                if (!edits[k].SequenceEqual(expected.EnumerateArray().Select(v => v.GetSingle())))
                    throw new InvalidDataException($"Contact listener {k}: {string.Join(',',edits[k])} vs {expected}.");
                check("B7D840 live listeners",edits[k][0],expected[0].GetInt32(),0);
            }
            return true;
        }

        private static void CheckContact(RigidAgent<object> entry, JsonElement record,
            Action<string, double, double, double> check)
        {
            var patch = entry.Support!;
            var manager = patch.Manager!;
            var properties = record.GetProperty("properties");
            check("B7D982 process delay",entry.ProcessCountdown,record.GetProperty("delay").GetInt32(),0);
            int request = (manager.CallbackPending ? 1 : 0) | (patch.RequestFullManifold ? 8 : 0);
            check("B7D977 solver requests",request,properties.GetProperty("request").GetInt32(),0);
            CheckProperties(manager,properties,check);
            if (record.TryGetProperty("codes",out var codes))
            {
                if (manager.Points.Count != codes.GetArrayLength()) throw new InvalidDataException("Material slot count.");
                for (int k = 0; k < manager.Points.Count; k++)
                {
                    var material = manager.Points[k];
                    check("B7E370 mixed friction",HavokByte.Encode(material.Geometry.Coefficient),codes[k][0].GetByte(),0);
                    check("B7E370 mixed restitution",material.Restitution,codes[k][1].GetByte(),0);
                }
            }
            if (record.TryGetProperty("features",out var features))
            {
                if (record.TryGetProperty("plane",out var plane))
                {
                    check("C2F410 live plane",entry.SeparatingTime!.Value,plane[0].GetSingle(),0);
                    for (int k = 0; k < 4; k++)
                        check("C2F410 live plane",entry.SeparatingNormal[k],plane[1+k].GetSingle(),0);
                    var f = entry.GskCache!.Value;
                    int[] ids = [f.V0,f.V1,f.V2,f.V3,f.CountA,f.CountB,0xf2,0];
                    for (int k = 0; k < ids.Length; k++)
                        check("C980D0 live cache",ids[k],record.GetProperty("cache")[k].GetInt32(),0);
                    if (entry.GskContacts.Count != features.GetArrayLength()) throw new InvalidDataException("GSK points.");
                    for (int k = 0; k < entry.GskContacts.Count; k++)
                        check("C99170 live feature ID",entry.GskContacts[k].Id,features[k].GetUInt16(),0);
                }
                else
                {
                    if (entry.FeatureIds.Length != 3 || features.GetArrayLength() != 3)
                        throw new InvalidDataException("Capsule features.");
                    for (int k = 0; k < 3; k++)
                        check("C84CD0 feature ID",entry.FeatureIds[k],features[k].GetUInt16(),0);
                }
                var points = record.GetProperty("geometry");
                if (points.GetArrayLength() != manager.Points.Count) throw new InvalidDataException("Capsule slot count.");
                for (int k = 0; k < manager.Points.Count; k++)
                {
                    var g = manager.Points[k].Geometry;
                    if (g.Position != SweepVector(points[k]) || g.Normal != SweepVector(points[k],3))
                        throw new InvalidDataException($"Capsule contact {k}: {g} vs {points[k]}.");
                    check("B7D9C8 capsule contacts",g.Distance,points[k][6].GetSingle(),0);
                }
                return;
            }
            var point = manager.Points.SingleOrDefault();
            check("C066E0 processed point ID",entry.FeatureIds[0],record.GetProperty("id").GetInt32(),0);
            var geometry = record.GetProperty("point");
            if (point == null)
            {
                if (geometry.ValueKind != JsonValueKind.Null) throw new InvalidDataException("Missing contact.");
                return;
            }
            var actual = point.Geometry;
            if (actual.Position != SweepVector(geometry) || actual.Normal != SweepVector(geometry,3))
                throw new InvalidDataException($"Discovered contact {actual} vs {geometry}.");
            check($"B7D9C8 sphere vs {entry.Route.Child}",actual.Distance,geometry[6].GetSingle(),0);
        }
    }

    private static RigidPrimitive ReadPrimitive(JsonElement shape) =>
        new(shape[0].GetByte(),shape[2].GetSingle(),shape[0].GetByte() == 1 ? default : SweepVector(shape,3),SweepVector(shape,6));

    private static void CheckRefit(FreeMotion motion, JsonElement spec, int j, JsonElement record, int[]? sweepKeys,
        bool expanded, Action<string, double, double, double> check)
    {
        var g = spec.GetProperty("grid");
        SweepGrid grid = new(SweepVector(g[0]), SweepVector(g[1]), SweepVector(g[2]));
        var shape = spec.GetProperty("shapes")[j];
        float tolerance = spec.GetProperty("tolerance").GetSingle();
        var current = ReadPrimitive(shape).Bounds(motion.Frame.Current,tolerance*.5f);
        var refit = BodyRefit.Create(motion,current,shape[1].GetSingle(),tolerance);
        Span<int> keys = stackalloc int[6];
        Span<byte> expansion = stackalloc byte[6];
        refit.Encode(grid,keys,expansion,out int shift);
        for (int k = 0; k < 6; k++)
        {
            int offset = k < 3 ? k : k+4;
            if (keys[k] != record[offset].GetInt32() || expansion[k] != record[offset+3].GetByte() ||
                shift != record[6].GetByte())
                throw new InvalidDataException($"Refit {j}:{k} {keys[k]} + {expansion[k]} << {shift} vs {record}.");
            check("B67C55 current grid",keys[k],record[offset].GetInt32(),0);
            check("B67DA2 sweep expansion",expansion[k],record[offset+3].GetByte(),0);
        }
        check("B67D9F sweep shift",shift,record[6].GetByte(),0);
        if (expanded) BodyRefit.ExpandKeys(keys,expansion,shift);
        if (sweepKeys != null) keys.CopyTo(sweepKeys);
    }

    private static void CheckProperties(ContactManifold manager, JsonElement expected,
        Action<string, double, double, double> check)
    {
        if (expected.TryGetProperty("idCapacity",out var capacity))
        {
            check("AA3780 live ID table",manager.IdCapacity,capacity.GetInt32(),0);
            check("B8C8B0 live atom capacity",manager.Capacity,expected.GetProperty("atomCapacity").GetInt32(),0);
        }
        var points = expected.GetProperty("points");
        if (manager.CallbackPending != ((expected.GetProperty("request").GetByte() & 1) != 0) ||
            manager.Points.Count != points.GetArrayLength())
            throw new InvalidDataException($"Live contact request {manager.CallbackPending} vs {expected}.");
        for (int j = 0; j < manager.Points.Count; j++)
        {
            var actual = manager.Points[j];
            var r = points[j];
            var flags = (actual.Fresh ? 1 : 0) + (actual.Paired ? 2 : 0) + (actual.Geometry.Disabled ? 8 : 0);
            if (actual.Id != expected.GetProperty("ids")[j].GetInt32() || flags != r[2].GetInt32() ||
                actual.History != new ContactHistory(new(r[0].GetSingle(),r[1].GetSingle()),r[3].GetSingle()))
                throw new InvalidDataException($"Live point {actual.Id} {flags} {actual.History} vs {r}.");
            check("B7D730 live properties",flags,r[2].GetInt32(),0);
        }
    }

    private static void PlacePatches(JointRagdoll island, JsonElement patches)
    {
        for (int h = 0; h < island.Patches.Length; h++)
        {
            var patch = island.Patches[h];
            var points = patches[h].GetProperty("points");
            float height = patches[h].GetProperty("height").GetSingle();
            var origin = island.Motions[patch.Body].Frame.Current.Translation;
            for (int k = 0; k < patch.Points.Length; k++)
            {
                var p = origin + SweepVector(points[k].GetProperty("offset"));
                patch.Points[k] = patch.Points[k] with { Position = p, Distance = p.Z-height };
            }
        }
    }

    private static RagdollIsland ReadIsland(JsonElement rig, RagdollMotors motors, JointReports? reports,
        LiveContactCallbacks? callbacks)
    {
        bool constrained = rig.TryGetProperty("inertia", out var inertia);
        var settings = rig.GetProperty("free").EnumerateArray().Select((a,j) =>
            new FreeMotionSettings((byte)(constrained ? 3 : 1), a[3].GetSingle(), a[0].GetSingle(), a[1].GetSingle(),
                a[2].GetSingle(), a[4].GetSingle(), a[5].GetSingle(), 0, default, default)
                { InverseInertia = constrained ? SweepVector(inertia[j]) : default }).ToArray();
        var v = rig.GetProperty("velocities");
        var initial = rig.GetProperty("bodies").EnumerateArray().Select((b,j) =>
            new FreeMotion(ReadBody(b)!.Value, SweepVector(v[j]), SweepVector(v[j], 3),
                default, 255, default, default)).ToArray();
        if (rig.TryGetProperty("sleep",out var sleep))
            for (int j = 0; j < initial.Length; j++)
            {
                initial[j] = ReadFree(sleep[j].GetProperty("initial"));
                settings[j] = settings[j] with { Radius = sleep[j].GetProperty("radius").GetSingle(),
                    DistanceSquared = new(10000), RotationSquared = new(16) };
            }
        if (!constrained) return new FreeRagdoll(settings, initial);
        var s = rig.GetProperty("solver");
        var g = s.GetProperty("gains");
        var e = s.GetProperty("export");
        var d = s.GetProperty("damping");
        JointSolver solver = new(s.GetProperty("steps").GetInt32(), s.GetProperty("micro").GetInt32(),
            g[0].GetSingle(), g[1].GetSingle(), g[2].GetSingle(), e[0].GetSingle(), e[1].GetSingle(),
            new(d[0].GetSingle(), d[1].GetSingle(), d[2].GetSingle(), d[3].GetSingle()));
        RagdollPatch[] patches = [];
        if (s.TryGetProperty("impact",out var threshold)) solver = solver with { ImpactThreshold = threshold.GetSingle() };
        if (s.TryGetProperty("friction", out var friction))
        {
            solver = solver with { FrictionScale = friction[0].GetSingle(), FrictionGain = friction[1].GetSingle() };
            if (!rig.TryGetProperty("obstacles",out _) && !rig.TryGetProperty("entities",out _))
                patches = rig.GetProperty("patches").EnumerateArray().Select(p => ReadPatch(p, callbacks)).ToArray();
        }
        var joints = rig.GetProperty("constraints").EnumerateArray().Select((c,j) =>
        {
            var p = c.GetProperty("pivots");
            var limits = c.GetProperty("limits");
            HingeLimit Limit(int i) => new(limits[i][0].GetSingle(), limits[i][1].GetSingle(), limits[i][2].GetSingle());
            return new JointSettings(rig.GetProperty("parents")[j+1].GetInt32(), c.GetProperty("priority").GetInt32(),
                SweepVector(p[0]), SweepVector(p[1]), c.GetProperty("torque").GetSingle(), c.GetProperty("factor").GetSingle(),
                Limit(0), limits.GetArrayLength() > 1 ? Limit(1) : null, limits.GetArrayLength() > 2 ? Limit(2) : null,
                ImpulseLimit: c.TryGetProperty("bound", out var bound) ? bound.Deserialize<float?>() : null)
            {
                ConstraintId = c.TryGetProperty("uid",out var uid) ? uid.GetUInt32() : 0,
                ParentEntityId = c.TryGetProperty("parentId",out var parentId) ? parentId.GetUInt32() : 0,
                MasterSize = c.TryGetProperty("sizes",out var size)
                    ? (size[0].GetUInt16(),size[1].GetUInt16(),size[2].GetUInt16()) : null
            };
        }).ToArray();
        return new JointRagdoll(settings, initial, inertia.EnumerateArray().Select(a => a[3].GetSingle()).ToArray(),
            solver, joints, motors, patches) { Reports = reports ?? callbacks?.Reports };
    }

    private sealed class LiveJointReports
    {
        private readonly List<(int Listener, int[] Ids, bool Batch)> calls = [];
        public JointReports World { get; }

        public LiveJointReports(JsonElement spec, RagdollMotors[] rigs)
        {
            World = new(spec.GetProperty("threshold").GetSingle());
            var joints = rigs.SelectMany(r => r.Constraints).ToArray();
            int Id(MotorConstraint c) => Array.IndexOf(joints, c);
            foreach (int i in new[] { 0, -1, 1, 0, 2 })
            {
                World.Breaches.Add(i < 0 ? null : batch => calls.Add((i, batch.Select(Id).ToArray(), true)));
                World.Violations.Add(i < 0 ? null : c => calls.Add((i, [Id(c)], false)));
            }
            for (int j = 0; j < spec.GetProperty("initial").GetInt32(); j++) World.Queue(joints[j%joints.Length]!);
        }

        public void Drain(JsonElement pass, Action<string, double, double, double> check)
        {
            check("B5C350 violation count", World.Queued, pass.GetProperty("queued").GetInt32(), 0);
            World.Drain();
            var expected = pass.TryGetProperty("reports", out var reports) ? reports.EnumerateArray().ToArray() : [];
            if (calls.Count != expected.Length || World.Queued != 0)
                throw new InvalidDataException($"Joint callback count {calls.Count} vs {expected.Length}.");
            for (int i = 0; i < calls.Count; i++)
            {
                var (listener, ids, batch) = calls[i];
                var row = expected[i];
                if (batch != (row[1].ValueKind == JsonValueKind.Array) ||
                    !ids.SequenceEqual(batch ? row[1].Deserialize<int[]>()! : new[] { row[1].GetInt32() }))
                    throw new InvalidDataException($"Joint callback {i}: {string.Join(',', ids)} vs {row}.");
                check(batch ? "B6C6B0 impulse batch" : "B6AC60 pivot violation", listener, row[0].GetInt32(), 0);
            }
            calls.Clear();
        }
    }

    private sealed class LiveJointSleep
    {
        private readonly RigidIslands<object> world;
        private PhysicsSelection selection;
        public PhysicsSelection Selection => selection;
        private readonly JointRagdoll[] drivers;
        private readonly object[] roots;
        private readonly List<(int,int)> offers = [], requests = [];
        private readonly Vector3 gravity;
        private readonly Action<string,double,double,double> check;

        public LiveJointSleep(JsonElement rigs, RagdollIsland[] islands, LiveBodySweep? sweep, Action<string,double,double,double> check)
        {
            this.check = check;
            drivers = islands.Cast<JointRagdoll>().ToArray();
            gravity = SweepVector(rigs[0].GetProperty("gravity"));
            if (sweep?.World is { } registered)
            {
                world = registered;
                roots = world.Active.Select(s => s.Bodies[0]).ToArray();
                return;
            }
            var agents = new RigidAgents<object>(new SkyrimCollisionFilter(),false);
            world = new(agents);
            for (int i = 0; i < islands.Length; i++)
            {
                var members = new object[islands[i].Bodies.Length];
                for (int j = 0; j < members.Length; j++)
                    agents.Register(members[j] = new(),new(islands[i],4,2,new(1,.125f,default),() => Matrix4x4.Identity)
                        { Body = j, EntityId = rigs[i].GetProperty("sleep")[j].GetProperty("uid").GetUInt32() });
                world.Add(islands[i],members,new(0,0x900,0,128,3),flags32:5);
            }
            roots = world.Active.Select(s => s.Bodies[0]).ToArray();
        }

        private int Driver(RigidIsland<object>? island) =>
            island == null ? -1 : Array.IndexOf(roots,island.Bodies[0]);

        public void Wake(JsonElement frame)
        {
            foreach (var i in frame.GetProperty("wake").EnumerateArray()) world.RequestActive(world.Owner(roots[i.GetInt32()]));
        }

        public void Apply(int i,RagdollDriveFrame drive) => world.ApplyDrive(world.Owner(roots[i]),drivers[i],drive,selection,(body,requested) =>
        {
            offers.Add((i,body));
            if (requested) requests.Add((i,body));
        });

        public void CheckDrive(JsonElement pass)
        {
            void Match(string label,List<(int,int)> list,JsonElement rows)
            {
                if (list.Count != rows.GetArrayLength()) throw new InvalidDataException($"{label}: {list.Count} vs {rows}.");
                for (int j = 0; j < list.Count; j++)
                {
                    if (list[j].Item1 != rows[j][0].GetInt32()) throw new InvalidDataException(label);
                    check(label,list[j].Item2,rows[j][1].GetInt32(),0);
                }
                list.Clear();
            }
            Match("B4AFF0 joint setters",offers,pass.GetProperty("offers"));
            Match("B4B03B joint activation",requests,pass.GetProperty("requests"));
        }

        public void Rebase(PhysicsRebase shift) => world.RebaseJoints(shift);

        public IslandBudget<object> Prepare(PhysicsSubstep step,JsonElement pass)
        {
            int visits = 0;
            bool notified = pass.TryGetProperty("activity",out var events);
            var budget = world.PrepareJoints(step,selection,true,i =>
            {
                var call = events[visits++];
                if (Driver(i) != call[1].GetInt32()) throw new InvalidDataException("Joint notification slot.");
                check("B6BC60 joint activity",i.Sleeping ? 0xb6bc60 : 0xb6b930,call[0].GetInt32(),0);
            });
            var bytes = pass.GetProperty("budget");
            if (visits != (notified ? events.GetArrayLength() : 0) ||
                !world.Active.Select(Driver).SequenceEqual(pass.GetProperty("active").Deserialize<int[]>()!) ||
                !world.Inactive.Select(Driver).SequenceEqual(pass.GetProperty("inactive").Deserialize<int[]>()!) ||
                budget.TotalBytes != bytes[1].GetInt32() || Driver(budget.Largest) != bytes[2].GetInt32())
                throw new InvalidDataException("Joint activity budget.");
            check("B6E286 joint budget",budget.PeakBytes,bytes[0].GetInt32(),0);
            return budget;
        }

        private int guardedSteps;
        public ContinuousPass Guard(ContinuousPass pass,int seed,Func<JsonElement> current)
        {
            int minimum = world.MinimumIslandSize;
            int probes = 0, cursor = 0, visits = 0, partitions = 0, maps = 0;
            JsonElement trace = default, recovery = default;
            bool Reserve()
            {
                guardedSteps++;
                probes = cursor = visits = partitions = maps = 0;
                trace = current().GetProperty("guard");
                current().TryGetProperty("recovery",out recovery);
                return true;
            }
            void Observe(string kind,params int[] values)
            {
                var row = trace[cursor++];
                if (row[0].GetString() != kind || row.GetArrayLength() != values.Length+2)
                    throw new InvalidDataException($"Watchdog rig step {guardedSteps}:{cursor} {kind} vs {row}.");
                string label = "B7C320 joint "+kind;
                check(label,world.MinimumIslandSize,row[1].GetInt32(),0);
                for (int i = 0; i < values.Length; i++) check(label,values[i],row[i+2].GetInt32(),0);
            }
            bool Probe(int peak)
            {
                probes++;
                bool ok = peak == 0 || probes >= 5+(seed+guardedSteps)%4;
                Observe("probe",peak,ok ? 1 : 0);
                return ok;
            }
            void Owners(JsonElement row)
            {
                if (!world.Active.Select(Driver).SequenceEqual(row[0].Deserialize<int[]>()!) ||
                    !world.Inactive.Select(Driver).SequenceEqual(row[1].Deserialize<int[]>()!))
                    throw new InvalidDataException("Watchdog owner order.");
            }
            IslandBudget<object> Scan(PhysicsSubstep step)
            {
                if (visits > partitions)
                {
                    var row = recovery.GetProperty("partitions")[partitions++];
                    Owners(row[0]);
                    int slot = 0;
                    foreach (var part in world.Active.Concat(world.Inactive))
                    {
                        var u = part.Usage;
                        int[] actual = [u.Peak,u.Schema,u.Results,u.Scratch,u.Constraints,part.Phase,part.Flags31,part.Flags32];
                        var expected = row[1][slot++];
                        for (int i = 0; i < actual.Length; i++)
                            check("B7C3B4 joint partition",actual[i],expected[i].GetInt32(),0);
                    }
                    if (slot != row[1].GetArrayLength()) throw new InvalidDataException("Watchdog partition count.");
                }
                var budget = cursor == 0 ? Prepare(step,current()) : world.PrepareJoints(step,selection,true);
                Observe("scan",budget.PeakBytes,budget.TotalBytes,budget.Largest?.Slot ?? -1,budget.Largest?.Flags31 ?? 0);
                return budget;
            }
            void Admitted(PhysicsSubstep step)
            {
                int Count(string name) => recovery.ValueKind == JsonValueKind.Object &&
                    recovery.TryGetProperty(name,out var list) ? list.GetArrayLength() : 0;
                if (world.MinimumIslandSize != minimum || cursor != trace.GetArrayLength() ||
                    visits != Count("checks") || partitions != Count("partitions") || maps != Count("remap"))
                    throw new InvalidDataException("Incomplete rig watchdog recovery.");
                Owners(current().GetProperty("admitted"));
                pass.Integrate(step);
            }
            return pass with
            {
                Integrate = Admitted,
                Watchdog = new(Reserve,() => throw new InvalidDataException(),(peak,attempt) => Observe("reduce",peak,attempt)),
                Memory = world.CreateSolverMemory(Scan,Probe,activity:step => world.JointActivity(step.Start,selection),
                    visit:i => check("B608C0 live split visit",i.Slot,recovery.GetProperty("checks")[visits++].GetInt32(),0),
                    connected:(i,ok) => Observe("connected",i.Slot,ok ? 1 : 0),
                    remap:ids =>
                    {
                        foreach (int id in ids) check("C12900 joint grouping",id,recovery.GetProperty("remap")[maps++].GetInt32(),0);
                    })
            };
        }

        public void Integrate(PhysicsSubstep step,JsonElement pass,Action<int,JsonElement> verify)
        {
            int solves = 0, groups = 0;
            bool grouped = pass.TryGetProperty("solveSizes",out var sizes);
            var expected = pass.GetProperty("solved");
            world.IntegrateJoints(step,ref selection,gravity,true,(i,minimum) =>
            {
                if (grouped && sizes[groups++].GetInt32() != i.Bodies.Count)
                    throw new InvalidDataException("Sleeping solver size.");
                int slot = Driver(i);
                if (i.Bodies.Count == 8)
                {
                    var second = expected[solves++];
                    if (second.GetProperty("slot").GetInt32() != 1-slot) throw new InvalidDataException("Combined readback.");
                    verify(1-slot,second);
                }
                var solved = expected[solves++];
                if (slot != solved.GetProperty("slot").GetInt32()) throw new InvalidDataException("Joint solve order.");
                check("B6E63E joint minimum",minimum,solved.GetProperty("minimum").GetInt32(),0);
                verify(slot,solved);
            });
            if (solves != expected.GetArrayLength() || grouped && groups != sizes.GetArrayLength())
                throw new InvalidDataException("Joint solve count.");
        }

        public void Drain(PhysicsSubstep step,JsonElement pass,Action<SweepPair<object>> visit,
            Action<RigidIsland<object>,RigidIsland<object>> merge)
        {
            int count = 0;
            bool called = pass.TryGetProperty("collisionWake",out var events);
            world.DrainJoints(step,selection,i =>
            {
                var item = events[count++];
                if (i.Sleeping || item[0].GetInt32() != 0xb6b930) throw new InvalidDataException("Collision wake state.");
                check("B5EF92 collision wake",Driver(i),item[1].GetInt32(),0);
            },visit,merge);
            if (count != (called ? events.GetArrayLength() : 0)) throw new InvalidDataException("Collision wake count.");
        }

        public void Finish(JsonElement frame,int index)
        {
            var bits = frame.GetProperty("selection");
            if (selection != new PhysicsSelection(bits[0].GetByte(),bits[1].GetByte(),bits[2].GetByte()) ||
                !world.Dirty.Select(Driver).SequenceEqual(frame.GetProperty("dirty").Deserialize<int[]>()!) ||
                !roots.Select(b => (int)world.Owner(b).Flags32).SequenceEqual(frame.GetProperty("flags").Deserialize<int[]>()!))
                throw new InvalidDataException($"Joint activity {index}.");
            for (int i = 0; i < drivers.Length; i++)
            {
                var motions = drivers[i].Motions;
                for (int j = 0; j < motions.Length; j++)
                {
                    var state = ReadFree(frame.GetProperty("states")[i][j]);
                    if (motions[j] != state)
                        throw new InvalidDataException($"Joint sleep {index}:{i}:{j}: {motions[j]} vs {state}.");
                    check("B860F0 joint history",motions[j].Fast.Counter,state.Fast.Counter,0);
                }
            }
        }
    }

    private static void RagdollManagerCases(JsonElement cases, Action<string, double, double, double> check)
    {
        GraphManager manager = null!;
        RagdollStepListener<RagdollGraph> listener = new();
        object physicsWorld = new();
        PhysicsClock? clock = null;
        RagdollIsland[]? islands = null;
        LiveJointReports? reports = null;
        LiveContactCallbacks? callbacks = null;
        LiveBodySweep? bodySweep = null;
        LiveJointSleep? sleeping = null;
        ToiQueue? pressureQueue = null;
        int pressureSeed = 0, attempts = 0, reservations = 0;
        JsonElement rigs = default;
        RagdollRecovery[] recovery = [];
        RagdollMotors[]? motors = null;
        RagdollBodies[] bodies = new RagdollBodies[2];
        BoneTransform[][] locals = [];
        LiveFeet[]? live = null;
        NpcJobState job = default;
        QuadrupedProxy proxy = null!;
        Vector3 position = default;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            bool gated = row.TryGetProperty("gates", out var gates);
            bool physics = row.TryGetProperty("post", out var post);
            bool powered = physics && post.TryGetProperty("controls", out _);
            if (row.TryGetProperty("references", out _))
            {
                if (physics) rigs = row.GetProperty("bodies");
                clock = physics && post.TryGetProperty("clock", out var initial)
                    ? new PhysicsClock(0, 0, initial.GetProperty("tolerance").GetSingle(),Epoch(rigs[0])) : null;
                if (powered) recovery = rigs.EnumerateArray().Select(b =>
                    new RagdollRecovery(ReadMapper(b.GetProperty("reverse")), ReadMapper(b.GetProperty("forward")))
                    {
                        ReleaseDuration = row.TryGetProperty("release", out var duration) ? duration.GetSingle() : 0
                    }).ToArray();
                if (row.TryGetProperty("forces", out _))
                    motors = rigs.EnumerateArray().Select(b => new RagdollMotors(b.GetProperty("mapping").Deserialize<int[]>()!,
                        b.GetProperty("axes").EnumerateArray().Select((a, j) =>
                        {
                            bool hinge = b.TryGetProperty("hinge", out var h) && h.GetInt32() == j;
                            return new MotorConstraint(true, false, true, Enumerable.Range(0, hinge ? 1 : 3)
                                .Select(_ => new RagdollMotor(1, -10, new(10, .25f, 1, 2, .5f))).ToArray(), new byte[hinge ? 80 : 128])
                            {
                                Frame = BodyBasis(a), SecondFrame = hinge ? BodyBasis(b.GetProperty("second")) : Matrix4x4.Identity
                            };
                        }).ToArray())).ToArray();
                reports = clock != null && rigs[0].TryGetProperty("reports", out var spec)
                    ? new(spec, motors!) : null;
                callbacks = clock != null && rigs[0].TryGetProperty("patches", out var support) &&
                    support[0].TryGetProperty("points", out var slots) && slots[0].TryGetProperty("restitution", out _)
                    ? new(slots[0].TryGetProperty("cap",out _)) : null;
                islands = clock != null && rigs[0].TryGetProperty("free", out _)
                    ? rigs.EnumerateArray().Select((rig,i) => ReadIsland(rig, motors![i], reports?.World, callbacks)).ToArray() : null;
                bodySweep = islands != null && rigs[0].TryGetProperty("sweep",out var sweep) ? new(sweep,rigs,islands,check) : null;
                sleeping = islands != null && rigs[0].TryGetProperty("sleep",out _) ? new(rigs,islands,bodySweep,check) : null;
                pressureQueue = null;
                if (sleeping != null && (rigs[0].TryGetProperty("pressure",out var pressure) ||
                    rigs[0].TryGetProperty("guarded",out pressure)))
                {
                    pressureQueue = new(0,0);
                    pressureSeed = pressure.GetInt32();
                    attempts = reservations = 0;
                }
                live = row.TryGetProperty("writers", out _) ? [new(row), new(row)] : null;
                manager = new(Enumerable.Range(0, 2).Select(i => new GraphBinding(
                    WrapperPlayer(false, .35f, row, i, live?[i].Words), [])
                    {
                        SceneFeet = live?[i].Binding,
                        BoneLevels = gated ? [new(300*300, 3), new(675*675, 2, false)] : []
                    }).ToArray());
                if (gated) locals = Enumerable.Range(0, 2).Select(_ => new BoneTransform[row.GetProperty("bones").GetInt32()]).ToArray();
                job = new(new(.125f,.25f,1.5f), new(-.4f,.1f), default, new(new(-.5f,.25f,.75f), new(.125f,-.2f,.4f)));
                proxy = StrideProxy(row) with { Tilt = new(job.Tilt.X,job.Tilt.Y,0) };
                position = new(12,21,33);
            }
            int selected = row.GetProperty("selected").GetInt32(), seen = 0;
            int mask = row.GetProperty("ragdolls").GetInt32();
            RagdollAttachment Attachment(int i)
            {
                if (!gated) return new(false, true, (mask & (1 << i)) != 0, false, false);
                var g = gates[i].Deserialize<bool[]>()!;
                return new(g[0], g[1], g[2], g[3], g[4]);
            }
            RagdollAttachment[] links = [Attachment(0), Attachment(1)];
            int sources = row.GetProperty("sources").GetInt32();
            var deliveries = row.GetProperty("deliveries");
            uint flags = row.GetProperty("flags").GetUInt32();
            if (job.Motion.TiltPending != ((flags & 64) != 0))
                throw new InvalidDataException($"Lost tilt request at {index}.");
            void CheckIsland(int i, JsonElement expected)
            {
                var island = islands![i];
                var owner = bodySweep?.Lead == i ? bodySweep.Joined! : island;
                if (expected.TryGetProperty("responseImpacts",out var count))
                    check("B8D62F edited impacts",((JointRagdoll)island).Impacts.Count,count.GetInt32(),0);
                if (expected.TryGetProperty("impacts",out var impacts))
                {
                    var records = ((JointRagdoll)owner).Impacts;
                    if (records.Count != impacts.GetArrayLength()) throw new InvalidDataException($"Impact count {index}:{i}.");
                    for (int k = 0; k < records.Count; k++)
                    {
                        var impact = records[k];
                        if (impact.Body != impacts[k].GetProperty("body").GetInt32() || impact.Response != ReadImpact(impacts[k]))
                            throw new InvalidDataException($"Live impact {index}:{i}:{k} {impact} vs {impacts[k]}.");
                        check("B8AC70 live impact",impact.Response.Impulse.X,ReadImpact(impacts[k]).Impulse.X,0);
                    }
                }
                if (expected.TryGetProperty("slot", out _) && expected.TryGetProperty("patches", out var patches))
                {
                    var actual = ((JointRagdoll)owner).Patches;
                    if (actual.Length != patches.GetArrayLength()) throw new InvalidDataException("Live manifold count.");
                    for (int j = 0; j < actual.Length; j++)
                    {
                        var history = patches[j].GetProperty("history");
                        if (actual[j].History.Length != history.GetArrayLength()) throw new InvalidDataException("Live contact count.");
                        for (int k = 0; k < actual[j].History.Length; k++)
                        {
                            var h = history[k];
                            var point = actual[j].History[k];
                            if (point != new ContactHistory(new(h[0].GetSingle(), h[1].GetSingle()), h[2].GetSingle()))
                                throw new InvalidDataException($"Live contact {index}:{i}:{j}:{k}: {point} vs {h}.");
                            check("C243C0 live contact", point.Result.Impulse, h[0].GetSingle(), 0);
                        }
                        var native = ReadManifold(patches[j].GetProperty("manifold"));
                        if (actual[j].Friction != native)
                            throw new InvalidDataException($"Live friction {index}:{i}:{j}: {actual[j].Friction} vs {native}.");
                        check("C269E7 live manifold", actual[j].Friction.ImpulseSquared, native.ImpulseSquared, 0);
                    }
                }
                if (expected.TryGetProperty("runtime", out var results))
                {
                    for (int j = 0; j < motors![i].Constraints.Length; j++)
                    {
                        var c = motors[i].Constraints[j]!;
                        int size = c.Motors.Length == 1 ? 64 : 96;
                        var data = c.Runtime!;
                        int k = 0;
                        void Field(float value)
                        {
                            float native = results[j][k].GetSingle();
                            if (value != native) throw new InvalidDataException(
                                $"Joint runtime {index}:{i}:{j}:{k}: {value} vs {native}.");
                            check("B889C0 live joint runtime", value, native, 0);
                            k++;
                        }
                        for (int b = 0; b < size; b += 4) Field(BitConverter.ToSingle(data,b));
                        for (int b = 0; b < c.Motors.Length; b++) Field(data[size+b]);
                        for (int b = size+4; k < results[j].GetArrayLength(); b += 4) Field(BitConverter.ToSingle(data,b));
                    }
                }
                for (int j = 0; j < island.Motions.Length; j++)
                {
                    var m = island.Motions[j];
                    if (expected.TryGetProperty("slot", out _) && expected.TryGetProperty("refit",out var refit))
                        CheckRefit(m,rigs[i].GetProperty("refit"),j,refit[j],bodySweep?.Keys[i*4+j],
                            bodySweep?.Expanded == true,check);
                    var v = expected.GetProperty("velocities")[j];
                    if (m.Frame != ReadBody(expected.GetProperty("bodies")[j]) ||
                        m.Linear != SweepVector(v) || m.Angular != SweepVector(v, 3))
                        throw new InvalidDataException($"Live island motion {index}:{i}:{j}: {m} vs {v}.");
                    check(island is JointRagdoll ? "B860F0 live motion" : "B838A0 live motion", m.Linear.Z, v[2].GetSingle(), 0);
                }
            }
            void Receive(int slot, WorldPublication world)
            {
                var delivery = deliveries[seen++];
                if (slot != delivery.GetProperty("slot").GetInt32() || world.Event != ReadNode(delivery.GetProperty("event")).Rigid)
                    throw new InvalidDataException($"Live ragdoll event {index}:{slot}.");
                var graphs = new RagdollWrapper?[] { new(manager.Character(0), links[0].HasRagdoll),
                    new(manager.Character(1), links[1].HasRagdoll) };
                var placement = RagdollPlacement.Receive(job, position, world.Event, graphs, selected,
                    new(Life: row.GetProperty("life").GetInt32()), proxy, flags, row.GetProperty("blocked").GetBoolean());
                if (delivery.TryGetProperty("read", out var read) != placement.Source.HasValue ||
                    placement.Source.HasValue && Read(read) != manager.Character(selected))
                    throw new InvalidDataException($"Live selected character {index}:{slot}.");
                job = placement.Next;
                position = placement.Position;
                proxy = placement.Proxy!;
                if (job.Motion.TiltPending) flags |= 64;
                Vector3 V(string key, int i = 0) => SweepVector(delivery.GetProperty(key), i);
                if (job.Angles != V("actor") || position != V("actor",3) || proxy.Phantom.Translation != V("phantom") ||
                    job.Tilt != new Vector2(delivery.GetProperty("tilt").Deserialize<float[]>()!) ||
                    job.Motion.Translation != V("stored") || job.Motion.Rotation != V("stored",3) ||
                    flags != delivery.GetProperty("flags").GetUInt32())
                    throw new InvalidDataException($"Live ragdoll placement {index}:{slot}: {job}, {position} vs {delivery}");
                check("6B1F8F live placement", position.Z, V("actor",3).Z, 0);
            }
            GraphInput Input(int i)
            {
                var input = ManagerInput(row, i);
                if (physics)
                {
                    var body = row.GetProperty("bodies")[i];
                    if (body.GetProperty("flags").ValueKind != JsonValueKind.Null)
                        manager.Ragdoll(i).State = DriveState(body.GetProperty("flags"));
                    bodies[i] = ReadBodies(body, rigs[i]);
                    if (islands != null)
                    {
                        CheckIsland(i, body);
                        bodies[i] = islands[i].Snapshot(bodies[i], bodies[i].WorldTime == null ? null : clock!.Current);
                    }
                    input = input with { Physics = new(listener, physicsWorld, bodies[i],
                        body.GetProperty("cache").GetBoolean()) };
                }
                return input with
                {
                    Frame = input.Frame with { Ragdoll = links[i] },
                    TransformSink = (sources & (1 << i)) != 0 ? world => Receive(i, world) : null
                };
            }
            if (live != null)
                for (int i = 0; i < 2; i++) live[i].Prepare(row.GetProperty("feet").GetProperty("drivers")[i]);
            var prior = physics ? new[] { manager.Ragdoll(0).LastCapture, manager.Ragdoll(1).LastCapture } : null;
            var frame = manager.Step(selected, Input(0), Input(1));
            if (!frame.Publications.Where(p => p.Update.HasValue).Select(p => p.Update!.Value)
                    .SequenceEqual(row.GetProperty("updates").Deserialize<float[]>()!) ||
                !Enumerable.Range(0, 2).Select(manager.Character).SequenceEqual(row.GetProperty("worlds").EnumerateArray().Select(Read)))
                throw new InvalidDataException($"Ragdoll manager publication {index}.");
            if (gated)
            {
                List<int> registrations = [];
                List<(int, int)> writes = [];
                int events = 0;
                if (live != null)
                {
                    var batches = frame.Updates.SelectMany(u => u?.WrapperPasses ?? []).ToArray();
                    var expected = row.GetProperty("passes");
                    if (batches.Length != expected.GetArrayLength() ||
                        batches.Where((b, j) => !b.Select(e => e.EventId).SequenceEqual(expected[j].Deserialize<int[]>()!)).Any())
                        throw new InvalidDataException($"Ragdoll foot events {index}.");
                }
                for (int i = 0; i < 2; i++)
                {
                    var p = frame.Publications[i];
                    var roots = row.GetProperty("roots")[i];
                    if (live != null)
                    {
                        var driver = row.GetProperty("feet").GetProperty("drivers")[i];
                        var pass = p.Feet!.Value;
                        if (pass.Reset != driver.TryGetProperty("reset", out _) ||
                            pass.Skipped != (!driver.TryGetProperty("input", out _) && !driver.TryGetProperty("reset", out _)))
                            throw new InvalidDataException($"Ragdoll foot dispatch {index}:{i} {pass} vs {driver}.");
                        check("BCC98D skipped driver", pass.Skipped ? 1 : 0,
                            p.Output == null && driver.GetProperty("path").GetString() == "blend" ? 1 : 0, 0);
                        live[i].Verify(frame, index, i, check);
                    }
                    if (p.RegisterRagdoll) registrations.Add(i);
                    p.CharacterLocals.Span.CopyTo(locals[i]);
                    if (p.Output is { } output)
                    {
                        if (output.World.Event != ReadNode(row.GetProperty("events")[events++]).Rigid)
                            throw new InvalidDataException($"Ragdoll transform {index}:{i}.");
                        if (output.Pose.Local.Length > 0) writes.Add((i, output.Pose.Local.Length));
                    }
                    RagdollDriveState reset = physics ? manager.Ragdoll(i).State : new(!p.RegisterRagdoll,
                        !p.RegisterRagdoll, 9, !p.RegisterRagdoll, !p.RegisterRagdoll);
                    if (reset != DriveState(row.GetProperty("resets")[i]) ||
                        p.Requested != row.GetProperty("requested")[i].GetInt32() ||
                        (p.Output?.Pose.Local.Length ?? p.Requested) != row.GetProperty("counts")[i].GetInt32() ||
                        p.Weights != new Vector2(row.GetProperty("weights")[i].Deserialize<float[]>()!) ||
                        p.BufferedRoot != (Read(roots[0]), Read(roots[1])) ||
                        !p.BufferedLocals.ToArray().SequenceEqual(row.GetProperty("bufferLocals")[i].EnumerateArray().Select(Read)) ||
                        !locals[i].SequenceEqual(row.GetProperty("locals")[i].EnumerateArray().Select(Read)))
                        throw new InvalidDataException($"Ragdoll buffers {index}:{i}: {p} vs {row}.");
                    check("BCC98D ragdoll weights", p.Weights.X, row.GetProperty("weights")[i][0].GetSingle(), 0);
                }
                if (events != row.GetProperty("events").GetArrayLength() ||
                    !registrations.SequenceEqual(row.GetProperty("registration").Deserialize<int[]>()!) ||
                    !writes.SequenceEqual(row.GetProperty("writes").EnumerateArray().Select(w => (w[0].GetInt32(), w[1].GetInt32()))))
                    throw new InvalidDataException($"Ragdoll dispatch {index}.");
                check("BCF196 ragdoll registration", registrations.Count, row.GetProperty("registration").GetArrayLength(), 0);
                check("BCF512 scene writes", writes.Count, row.GetProperty("writes").GetArrayLength(), 0);
            }
            if (physics)
            {
                static ModelMode Mode(JsonElement a) => new(a[0].GetInt16(), a[1].GetInt16(), a[2].GetInt16(), a[3].GetSByte());
                void Controls(JsonElement expected, RagdollControls? actual, bool active)
                {
                    if (expected.ValueKind == JsonValueKind.Object)
                    {
                        if (expected.GetProperty("active").GetBoolean() != active ||
                            actual == null && expected.GetProperty("fractions").EnumerateArray().Any(f => f.GetSingle() != 0))
                            throw new InvalidDataException($"Live drive buffer {index}.");
                        if (actual != null) DriveSample.Compare(actual, expected, check, wrapper: true);
                        return;
                    }
                    var f = actual?.Fractions ?? default;
                    if (expected[0].GetBoolean() != active || f.Powered != expected[1].GetSingle())
                        throw new InvalidDataException($"Powered buffer {index}: {active} {f} vs {expected}.");
                    check("BDA2C0 live controls", f.Powered, expected[1].GetSingle(), 0);
                    if (f.Powered == 0) return;
                    var mode = expected[2].ValueKind == JsonValueKind.Null ? null : Mode(expected[2]);
                    if (actual!.WorldFromModel != mode || f.WorldFromModel != (mode == null ? 0 : 1) ||
                        !actual.Powered!.SequenceEqual(expected[3].EnumerateArray().Select(p =>
                            new PoweredDrive(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle(), p[3].GetSingle(), p[4].GetSingle()))))
                        throw new InvalidDataException($"Live palette {index}: {actual.WorldFromModel} vs {expected}.");
                }
                if (!listener.Pending.Select(g => g.Index).SequenceEqual(post.GetProperty("pending").Deserialize<int[]>()!))
                    throw new InvalidDataException($"Live registration {index}.");
                List<(int, int)> calls = [], writes = [];
                for (int i = 0; i < 2; i++)
                {
                    var capture = manager.Ragdoll(i).LastCapture;
                    if (!ReferenceEquals(prior![i], capture)) calls.Add((0xaca000, i));
                    if (powered)
                    {
                        var pair = post.GetProperty("controls")[i];
                        var pub = frame.Publications[i];
                        Controls(pair[0], pub.BufferedDrives, true);
                        Controls(pair[1], pub.OlderDrives, pub.OlderPoseActive);
                    }
                    var raw = post.GetProperty(powered ? "initialCache" : "cache")[i];
                    if (raw.ValueKind == JsonValueKind.Null)
                    {
                        if (capture != null) throw new InvalidDataException($"Stale initial cache {index}:{i}.");
                        continue;
                    }
                    var cache = raw.EnumerateArray().Select(Read).ToArray();
                    if (!(capture?.World ?? new BoneTransform[cache.Length]).SequenceEqual(cache))
                        throw new InvalidDataException($"Live cache {index}:{i}.");
                    check("ACA000 live cache", capture?.World[0].Translation.Z ?? 0, cache[0].Translation.Z, 0);
                }
                int tracks = 0, events = 0, samples = 0;
                List<(int,int)> refresh = [];
                void VerifyPose(RagdollPose pose, int i, string group)
                {
                    var expected = post.GetProperty("tracks")[tracks++];
                    if (powered) Controls(expected.GetProperty("controls"), pose.Controls, true);
                    if (pose.World != Read(expected.GetProperty("world")) ||
                        !pose.Locals.SequenceEqual(expected.GetProperty("locals").EnumerateArray().Select(Read)))
                        throw new InvalidDataException($"Physics pose {index}:{i} {group}: {pose} vs {expected}.");
                    check(group, pose.Locals.Length, expected.GetProperty("locals").GetArrayLength(), 0);
                }
                HierarchyBody[]?[] carried = new HierarchyBody[2][];
                var pass = post;
                void Before(RagdollGraph graph, float t, float dt)
                {
                    if (powered)
                    {
                        int i = graph.Index;
                        var input = row.GetProperty("bodies")[i];
                        HierarchyBody[] motions = carried[i] ?? [];
                        if (islands != null) motions = islands[i].Bodies.ToArray();
                        else if (carried[i] == null && input.TryGetProperty("velocities", out var speeds))
                            motions = bodies[i].Bodies.Select((b, j) =>
                            {
                                var body = b!.Value;
                                var sweep = body.Sweep!.Value;
                                return new HierarchyBody(body.Current.Translation, sweep.LocalCenter,
                                    new(sweep.End, sweep.To, SweepVector(speeds[j]), SweepVector(speeds[j], 3)));
                            }).ToArray();
                        var drive = graph.Drive(t, dt, new(0, 1, 2, (sbyte)bodies[i].ModelMode), new(0, 1, 2, 1),
                            motors?[i], recovery[i], motions, locals[i]);
                        calls.Add((drive.Plan.Full ? 0xac6fb0 : 0xac8590, i));
                        VerifyPose(drive.Pose, i, "BCA840 powered input");
                        if (drive.Reactivation is { } start)
                        {
                            motions = start.Bodies.ToArray();
                            bodies[i] = bodies[i] with { Bodies = start.Frames.Select(b => (RagdollBodyFrame?)b).ToArray() };
                            for (int j = 0; j < motions.Length; j++) refresh.Add((i,j));
                        }
                        if (drive.Targets is { } targets)
                        {
                            var sample = post.GetProperty("motors").GetProperty("samples")[samples++];
                            var gains = sample.GetProperty("gains").Deserialize<float[]>()!;
                            if (!targets.Animation.SequenceEqual(sample.GetProperty("animation").EnumerateArray().Select(Read)) ||
                                !targets.Physics.SequenceEqual(sample.GetProperty(drive.Rigid?.Hierarchy != null ? "targets" : "physics")
                                    .EnumerateArray().Select(Read)) ||
                                !(drive.Rigid?.PoweredGains ?? [1,1,1,1]).SequenceEqual(gains))
                                throw new InvalidDataException($"Physical target {index}:{i}.");
                            if (drive.Rigid is { } rigid)
                            {
                                if (rigid.Reset != sample.TryGetProperty("reset", out _) ||
                                    rigid.Blended != sample.TryGetProperty("blend", out _) ||
                                    (rigid.Hierarchy != null) != sample.TryGetProperty("targets", out _))
                                    throw new InvalidDataException($"Live rigid route {index}:{i}.");
                                if (islands == null) rigid.ApplyVelocities(motions);
                            }
                            check("AC80AD live motors", targets.Update.Active, sample.GetProperty("active").GetInt32(), 0);
                        }
                        if (islands != null)
                        {
                            if (sleeping != null) sleeping.Apply(i,drive);
                            else islands[i].Apply(drive);
                            motions = islands[i].Bodies.ToArray();
                            bodies[i] = islands[i].Snapshot(bodies[i], bodies[i].WorldTime);
                        }
                        if (motions.Length > 0)
                        {
                            carried[i] = motions;
                            var expected = (clock == null ? post.GetProperty("motors") : pass).GetProperty("rigid")[i];
                            var controller = graph.RigidController;
                            if (expected.TryGetProperty("saved", out var saved))
                            {
                                if (graph.NeedsPlacement != (expected.GetProperty("reset").GetInt32() != 0) ||
                                    (graph.SavedCharacter == null) != (saved.ValueKind == JsonValueKind.Null) ||
                                    graph.SavedCharacter is { } priorPose &&
                                    (priorPose.Character != Read(expected.GetProperty("frame")) ||
                                     !priorPose.Locals.SequenceEqual(saved.EnumerateArray().Select(Read))) ||
                                    !bodies[i].Bodies.SequenceEqual(expected.GetProperty("bodies").EnumerateArray().Select(ReadBody)))
                                    throw new InvalidDataException($"Live release state {index}:{i}.");
                                check("AC776A live release clock", graph.ReleaseElapsed, expected.GetProperty("release").GetSingle(), 0);
                            }
                            if ((controller?.ResetPending ?? true) != (expected.GetProperty("pending").GetInt32() != 0))
                                throw new InvalidDataException($"Live rigid reset {index}:{i}.");
                            check("AC807C live rigid clock", controller?.Elapsed ?? 0, expected.GetProperty("elapsed").GetSingle(), 0);
                            for (int j = 0; j < motions.Length; j++)
                            {
                                var v = expected.GetProperty("velocities")[j];
                                var motion = motions[j].Motion;
                                var history = controller == null || controller.History.IsEmpty ? default : controller.History[j];
                                if (history != ReadMotion(expected.GetProperty("history")[j], 0, 7) ||
                                    motion.Linear != SweepVector(v) || motion.Angular != SweepVector(v, 3))
                                    throw new InvalidDataException($"Live rigid motion {index}:{i}:{j}.");
                                check("AC8055 live rigid velocity", motion.Linear.Y, v[1].GetSingle(), 0);
                            }
                        }
                        if (graph.State != DriveState(pass.GetProperty("pre")[i]) || drive.Step.Mode != Mode(pass.GetProperty("modes")[i]))
                            throw new InvalidDataException($"Live drive {index}:{i}: {drive.Step}.");
                        return;
                    }
                    calls.Add((0xac6fb0, graph.Index));
                    VerifyPose(graph.BeforePhysics(t), graph.Index, "AC6FB0 pre-step pose");
                }
                if (clock == null)
                    listener.Before(physicsWorld, .625f, powered ? post.GetProperty("delta").GetSingle() : .03125f, Before);
                else
                {
                    var timing = post.GetProperty("clock");
                    if (post.TryGetProperty("changes", out var changes))
                    {
                        for (int i = 0; i < islands!.Length; i++)
                        {
                            var island = (JointRagdoll)islands[i];
                            var contacts = island.Patches[0].Manager!;
                            var root = island.Motions[0];
                            ContactBody body = new(root.Frame.Sweep!.Value.End,root.Linear,root.Angular,
                                rigs[i].GetProperty("inertia")[0][3].GetSingle(),default);
                            foreach (var op in changes[i].GetProperty("ops").EnumerateArray())
                            {
                                if (op.TryGetProperty("add",out var p))
                                {
                                    var id = contacts.Add(new(SweepVector(p),SweepVector(p,4),p[7].GetSingle()),
                                        body,default,false,op.GetProperty("fast").GetInt32()!=0);
                                    check("B7D3B0 live point",id,op.GetProperty("result").GetInt32(),0);
                                }
                                else contacts.Remove(op.GetProperty("remove").GetInt32());
                            }
                            CheckProperties(contacts,changes[i].GetProperty("before"),check);
                        }
                    }
                    sleeping?.Wake(post.GetProperty("sleep"));
                    var passes = post.GetProperty("passes");
                    int visit = 0;
                    void Drive(float fraction,float delta)
                    {
                        int j = visit++;
                        pass = passes[j];
                        var call = timing.GetProperty("before")[j];
                        if (fraction != call[0].GetSingle() || delta != call[1].GetSingle())
                            throw new InvalidDataException($"Live substep {index}:{j}.");
                        if (pressureQueue != null && (call[2].GetSingle() != clock.Current || call[3].GetSingle() != clock.Discrete))
                            throw new InvalidDataException($"Pre-drive clock {index}:{j}.");
                        check("104B01B live substeps",fraction,call[0].GetSingle(),0);
                        listener.Before(physicsWorld,fraction,delta,Before);
                        sleeping?.CheckDrive(pass);
                        if (sleeping != null && delta > 0 && pressureQueue?.Status != ToiStatus.Collision)
                            bodySweep?.Maintain(pass,check,sleeping.Selection);
                    }
                    void Snapshot()
                    {
                        for (int i = 0; i < islands!.Length; i++)
                            bodies[i] = islands[i].Snapshot(bodies[i],bodies[i].WorldTime);
                    }
                    float interval = timing.GetProperty("interval").GetSingle(), fixedStep = timing.GetProperty("fixed").GetSingle();
                    if (pressureQueue != null)
                    {
                        PhysicsSubstep current = default;
                        int Prepare(PhysicsSubstep step)
                        {
                            current = step;
                            return sleeping!.Prepare(step,pass).PeakBytes;
                        }
                        bool Available(int peak)
                        {
                            attempts++;
                            bool ok = peak == 0 || (pressureSeed+attempts)%9 >= 2;
                            check("B6E295 rig admission",ok ? 1 : 0,pass.GetProperty("admit").GetBoolean() ? 1 : 0,0);
                            check("B6E295 rig admission",(int)pressureQueue.Status,pass.GetProperty("status").GetInt32(),0);
                            if (!ok)
                            {
                                bodySweep!.Refused(pass,current,check);
                                Snapshot();
                            }
                            return ok;
                        }
                        bool retry = rigs[0].TryGetProperty("retry",out _);
                        bool Reserve(int bytes) => bytes == 0 || (++reservations+pressureSeed)%7 != 0;
                        bool Collide(ToiInterval window)
                        {
                            if (window.Start != current.Start || window.End != current.CollisionEnd)
                                throw new InvalidDataException("Rig collision interval.");
                            if (retry)
                            {
                                var expected = pass.GetProperty("collision");
                                check("10D5600 rig retry",(int)pressureQueue.Status,pass.GetProperty("collisionStatus").GetInt32(),0);
                                check("10D5600 rig retry",window.Start,expected[0].GetSingle(),0);
                                check("10D5600 rig retry",window.End,expected[1].GetSingle(),0);
                                check("10D5600 rig retry",window.End-window.Start,expected[2].GetSingle(),0);
                                check("10D5600 rig retry",1/(window.End-window.Start),expected[3].GetSingle(),0);
                            }
                            bool ok = bodySweep!.Update(pass,check,current,sleeping,retry ? Reserve : null);
                            Snapshot();
                            return ok;
                        }
                        var services = new ContinuousPass(pressureQueue,0,Drive,
                            step => { current = step; sleeping!.Integrate(step,pass,CheckIsland); },Collide,
                            _ => throw new InvalidDataException(),() => bodySweep!.Refresh(pass,check))
                        {
                            Memory = new(Prepare,Available), Rebase = sleeping!.Rebase
                        };
                        if (rigs[0].TryGetProperty("guarded",out _))
                            services = sleeping.Guard(services,pressureSeed,() => pass);
                        clock.AdvanceContinuous(interval,fixedStep,services);
                    }
                    else foreach (var step in clock.Advance(interval,fixedStep))
                    {
                        Drive(step.Fraction,step.Delta);
                        if (sleeping != null)
                        {
                            if (step.Delta > 0)
                            {
                                if (step.Rebase is { } shift) sleeping.Rebase(shift);
                                sleeping.Prepare(step,pass);
                                sleeping.Integrate(step,pass,CheckIsland);
                                bodySweep?.Update(pass,check,step,sleeping);
                            }
                            Snapshot();
                            continue;
                        }
                        if (islands != null && step.Delta > 0)
                        {
                            var solved = pass.GetProperty("solved");
                            if (solved.GetArrayLength() != islands.Length)
                                throw new InvalidDataException($"Missing islands {index}:{visit-1}.");
                            if (pass.TryGetProperty("budget",out _)) bodySweep!.Prepare(pass,check);
                            var joined = bodySweep?.Joined;
                            if (pass.TryGetProperty("solveSizes",out var sizes))
                            {
                                if (sizes.GetArrayLength() != (joined == null ? islands.Length : 1))
                                    throw new InvalidDataException("Live island solve count.");
                                for (int k = 0; k < sizes.GetArrayLength(); k++)
                                    check("B889C0 joined body count",(joined ?? islands[islands.Length-1-k]).Motions.Length,
                                        sizes[k].GetInt32(),0);
                            }
                            joined?.Advance(step,SweepVector(rigs[0].GetProperty("gravity")));
                            for (int i = islands.Length-1; i >= 0; i--)
                            {
                                var expected = solved[islands.Length-1-i];
                                check("B6E530 live island", i, expected.GetProperty("slot").GetInt32(), 0);
                                if (bodySweep == null && changes.ValueKind == JsonValueKind.Undefined && rigs[i].TryGetProperty("patches", out var patches))
                                    PlacePatches((JointRagdoll)islands[i], patches);
                                var requests = callbacks == null ? default : pass.GetProperty("callbacks")[islands.Length-1-i];
                                callbacks?.Request((JointRagdoll)islands[i], rigs[i], requests);
                                if (joined == null) islands[i].Advance(step, SweepVector(rigs[i].GetProperty("gravity")));
                                callbacks?.Check((JointRagdoll)islands[i], motors![i], rigs[i], requests, step.Duration, check);
                                CheckIsland(i, expected);
                                bodies[i] = islands[i].Snapshot(bodies[i], bodies[i].WorldTime);
                            }
                            bodySweep?.Update(pass, check,step);
                            reports?.Drain(pass, check);
                        }
                    }
                    var times = timing.GetProperty("times");
                    if (visit != passes.GetArrayLength() || clock.Current != times[0].GetSingle() ||
                        clock.Discrete != times[1].GetSingle() || clock.LastDelta != times[2].GetSingle() ||
                        clock.Marker != times[3].GetSingle())
                        throw new InvalidDataException($"Live clock {index}.");
                    sleeping?.Finish(post.GetProperty("sleep"),index);
                    if (changes.ValueKind != JsonValueKind.Undefined)
                        for (int i = 0; i < islands!.Length; i++)
                            CheckProperties(((JointRagdoll)islands[i]).Patches[0].Manager!,changes[i].GetProperty("after"),check);
                    for (int i = 0; i < bodies.Length; i++)
                        if (bodies[i].WorldTime != null)
                            bodies[i] = bodies[i] with { WorldTime = clock.Current };
                }
                if (motors != null)
                {
                    var observed = post.GetProperty("motors");
                    if (observed.TryGetProperty("refresh", out var requests))
                    {
                        if (!refresh.SequenceEqual(requests.EnumerateArray().Select(Pair)))
                            throw new InvalidDataException($"Live reactivation requests {index}.");
                        check("BF45A0 live refresh", refresh.Count, requests.GetArrayLength(), 0);
                    }
                    if (samples != observed.GetProperty("samples").GetArrayLength())
                        throw new InvalidDataException($"Missing target samples {index}.");
                    for (int i = 0; i < motors.Length; i++)
                    for (int j = 0; j < motors[i].Constraints.Length; j++)
                    {
                        var joint = motors[i].Constraints[j]!;
                        var expected = observed.GetProperty("joints")[i][j];
                        if (joint.Enabled != (expected.GetProperty("enabled").GetInt32() != 0) ||
                            joint.Friction != (expected.GetProperty("friction").GetInt32() != 0))
                            throw new InvalidDataException($"Joint state {index}:{i}:{j}.");
                        if (expected.TryGetProperty("angle", out var angle))
                            check("BF09E0 live hinge", joint.Hinge?.Angle ?? 0, angle.GetSingle(), 0);
                        else
                        {
                            var basis = BodyBasis(expected.GetProperty("target"));
                            if ((joint.Target ?? new Matrix4x4 { M44 = 1 }) != basis)
                                throw new InvalidDataException($"Joint target {index}:{i}:{j}: {joint.Target} vs {basis}.");
                            check("BF07E0 motor basis", joint.Target?.M11 ?? 0, basis.M11, 0);
                        }
                        for (int k = 0; k < joint.Motors.Length; k++)
                        {
                            var m = joint.Motors[k]!;
                            var fields = expected.GetProperty("settings")[k];
                            if (m.MinForce != fields[0].GetSingle() || m.Settings != new PoweredDrive(fields[1].GetSingle(),
                                fields[2].GetSingle(), fields[3].GetSingle(), fields[4].GetSingle(), fields[5].GetSingle()))
                                throw new InvalidDataException($"Live motor {index}:{i}:{j}:{k}.");
                        }
                    }
                }
                listener.After(physicsWorld, graph =>
                {
                    int i = graph.Index;
                    calls.Add((0xac8b80, i));
                    RagdollPublication output;
                    if (powered)
                    {
                        if (graph.State.Powered || graph.State.Rigid) calls.Add((0xaca000, i));
                        output = graph.PublishDriven(bodies[i], recovery[i], out var animation);
                        VerifyPose(animation, i, "AC8B80 post-step pose");
                        if (post.TryGetProperty("snapshot", out var snapshots))
                        {
                            var snapshot = recovery[i].Snapshot;
                            if ((snapshot == null) != (snapshots[i].ValueKind == JsonValueKind.Null) ||
                                snapshot != null && !snapshot.SequenceEqual(snapshots[i].EnumerateArray().Select(Read)))
                                throw new InvalidDataException($"Live release snapshot {index}:{i}.");
                            if (snapshot != null)
                                check("AC9DD0 live release snapshot", snapshot[0].Translation.Z, Read(snapshots[i][0]).Translation.Z, 0);
                        }
                        var cache = post.GetProperty("cache")[i];
                        if (graph.State != DriveState(post.GetProperty("flags")[i]) ||
                            recovery[i].Fractions != new Vector2(post.GetProperty("fractions")[i].Deserialize<float[]>()!) ||
                            (graph.LastCapture == null) != (cache.ValueKind == JsonValueKind.Null) ||
                            graph.LastCapture != null && !graph.LastCapture.World.SequenceEqual(cache.EnumerateArray().Select(Read)))
                            throw new InvalidDataException($"Live insertion {index}:{i}.");
                    }
                    else
                    {
                        output = graph.PublishUndriven();
                        VerifyPose(output.Pose, i, "AC8B80 post-step pose");
                    }
                    output.Pose.Locals.CopyTo(locals[i], 0);
                    if (output.Pose.Locals.Length > 0) writes.Add((i, output.Pose.Locals.Length));
                    if (output.World.Event != ReadNode(post.GetProperty("events")[events++]).Rigid)
                        throw new InvalidDataException($"Post-physics transform {index}:{i}.");
                });
                static (int, int) Pair(JsonElement v) => (v[0].GetInt32(), v[1].GetInt32());
                if (events != post.GetProperty("events").GetArrayLength() || tracks != post.GetProperty("tracks").GetArrayLength() ||
                    !calls.SequenceEqual(post.GetProperty("calls").EnumerateArray().Select(Pair)) ||
                    !writes.SequenceEqual(post.GetProperty("writes").EnumerateArray().Select(Pair)) ||
                    !Enumerable.Range(0, 2).Select(manager.Character).SequenceEqual(post.GetProperty("worlds").EnumerateArray().Select(Read)) ||
                    locals.Where((values, i) => !values.SequenceEqual(post.GetProperty("locals")[i].EnumerateArray().Select(Read))).Any())
                    throw new InvalidDataException($"Post-physics publication {index}.");
                check("BCADC5 post-step writes", writes.Count, post.GetProperty("writes").GetArrayLength(), 0);
            }
            if (seen != deliveries.GetArrayLength()) throw new InvalidDataException($"Missing live deliveries {index}.");
            check("BCF480 live subscribers", seen, deliveries.GetArrayLength(), 0);
            index++;
        }
    }

    private static void RagdollEventCases(JsonElement cases, Action<string, double, double, double> check)
    {
        AttachedStride attached = null!;
        ProxyScene scene = null!;
        Matrix4x4 phantom = default;
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            bool B(string key) => row.GetProperty(key).GetBoolean();
            int I(string key) => row.GetProperty(key).GetInt32();
            Vector3 V(string key, int i = 0) => SweepVector(row.GetProperty(key), i);
            if (row.TryGetProperty("initial", out var initial)) phantom = CollisionFrame(initial);
            NpcJobState job = new(new(.125f,.25f,1.5f), new(-.4f,.1f), default,
                new(new(-.5f,.25f,.75f), new(.125f,-.2f,.4f)));
            var proxy = StrideProxy(row) with
            {
                Phantom = phantom, Velocity = new(7,8,9), PreviousDisplacement = new(4,5,6),
                Tilt = new(job.Tilt.X,job.Tilt.Y,0), Controller = new(default, new(default,77,9))
            };
            if (row.TryGetProperty("world", out var spec))
            {
                attached = new(spec, proxy);
                scene = attached.PlacementScene();
            }
            attached.Stores.Clear();
            RagdollWrapper?[] graphs = B("available") ? row.GetProperty("characters").EnumerateArray()
                .Select((c, i) => c.ValueKind == JsonValueKind.Null ? (RagdollWrapper?)null :
                    new RagdollWrapper(Read(c), (I("mask") & (1 << i)) != 0)).ToArray() : [];
            var result = RagdollPlacement.Receive(job, new(12,21,33), ReadNode(row.GetProperty("event")).Rigid,
                graphs, I("selected"), new(Life: I("life"), Knock: I("knock")), B("controlled") ? proxy : null,
                (uint)I("flags"), B("blocked"), B("flag4"), B("flag31"), scene);
            var next = result.Next;
            var motion = next.Motion;
            var after = result.Proxy ?? proxy;
            phantom = after.Phantom;
            int[] writes = result.Source == null ? [] : result.Proxy == null
                ? [0x2f0e20, 0x2f0ef0] : [0x1098800, 0x2f0e20, 0x2f0ef0];
            int? read = result.Source is int slot && graphs[slot] != null ? slot : null;
            if (!writes.SequenceEqual(row.GetProperty("writes").Deserialize<int[]>()!) ||
                read != row.GetProperty("read").Deserialize<int?>() || next.Angles != V("actor") ||
                result.Position != V("actor",3) || next.Tilt != new Vector2(row.GetProperty("tilt").Deserialize<float[]>()!) ||
                next.Tilt != new Vector2(after.Tilt.Pitch, after.Tilt.Roll) || motion.Translation != V("stored") ||
                motion.Rotation != V("stored",3) || (I("flags") | (motion.TiltPending ? 64 : 0)) != I("after"))
                throw new InvalidDataException($"Ragdoll event {index}: {next}, {result.Position} vs {row}");
            var fall = row.GetProperty("fall");
            if (phantom.Translation != V("phantom") || after.Velocity != V("velocity") ||
                after.PreviousDisplacement != V("previous") || after.Manifold.Count != I("contacts") ||
                after.Controller.Motion.FallStartZ != fall[0].GetSingle() || after.Controller.Motion.FallTime != fall[1].GetSingle() ||
                !attached.Stores.SequenceEqual(row.GetProperty("stores").EnumerateArray().Select(SweepBox)) ||
                !attached.Scene.Phantom!.Select(s => attached.Id[s]).SequenceEqual(row.GetProperty("order").Deserialize<int[]>()!))
                throw new InvalidDataException($"Ragdoll placement {index}: {phantom} vs {row}");
            check("6B1E70 selected character", read ?? -1, row.GetProperty("read").Deserialize<int?>() ?? -1, 0);
            check("6B1F55 controller placement", phantom.M43, V("phantom").Z, 0);
            index++;
        }
    }

    private static void DistantCases(JsonElement cases, Action<string, double, double, double> check)
    {
        AttachedStride? attached = null;
        ProxyScene physics = null!;
        QuadrupedProxy proxy = null!;
        foreach (var row in cases.EnumerateArray())
        {
            bool B(string name) => row.GetProperty(name).GetBoolean();
            float F(string name) => row.GetProperty(name).GetSingle();
            Vector3 V(string name, int i = 0) => new(row.GetProperty(name)[i].GetSingle(),
                row.GetProperty(name)[i+1].GetSingle(), row.GetProperty(name)[i+2].GetSingle());
            NpcControllerScene scene = new(new(10, -5, 30), V("viewer"), B("visible"), row.GetProperty("flags").GetUInt32(),
                (ControllerMode)row.GetProperty("mode").GetInt32(), B("graph"), B("race9"), B("state10"),
                B("cell13"), B("target") && B("active"), B("enabled"), Life9: B("life9"));
            var route = scene.Route(B("resolved"));
            int site = route switch
            {
                NpcControllerRoute.Simulate => 0x689c78,
                NpcControllerRoute.Alternate => 0x689c04,
                _ => 0x6c0470
            };
            if (scene.TestDistance != B("tested") || scene.QueryNavmesh != B("lookup") ||
                site != row.GetProperty("route").GetInt32())
                throw new InvalidDataException($"NPC controller dispatch {route}: {row}.");
            check("689370 controller dispatch", site, row.GetProperty("route").GetInt32(), 0);
            if (row.TryGetProperty("writes", out var writes))
            {
                var change = ControllerFilterChange.Dispatch(row.GetProperty("before").GetUInt32(), route,
                    scene.Flags, B("attached"));
                check("66CEA0 controller filter", change.Word, row.GetProperty("after").GetUInt32(), 0);
                check("66CEA0 controller filter", change.Written ? 1 : 0, writes.GetArrayLength(), 0);
                if (change.Written) check("66CEA0 controller filter", change.Word, writes[0].GetUInt32(), 0);
            }
            var move = V("move");
            NavTriangle triangle = new(V("vertices", 3), V("vertices"), V("vertices", 6));
            DistantPlacement? placement = null;
            if (row.TryGetProperty("stores", out var stores))
            {
                if (row.TryGetProperty("world", out var spec))
                {
                    float[] m0 = row.GetProperty("initial").Deserialize<float[]>()!;
                    Matrix4x4 initialFrame = new(m0[0],m0[1],m0[2],0, m0[4],m0[5],m0[6],0,
                        m0[8],m0[9],m0[10],0, m0[12],m0[13],m0[14],1);
                    proxy = StrideProxy(row) with { Phantom = initialFrame };
                    attached = new(spec, proxy);
                    physics = attached.PlacementScene();
                }
                var world = attached!;
                world.Stores.Clear();
                void Order(JsonElement expected)
                {
                    var ids = physics.LocalRays!.Phantom!.Select(s => world.Id[s]);
                    if (!ids.SequenceEqual(expected.Deserialize<int[]>()!))
                        throw new InvalidDataException($"Placement cache {string.Join(",", ids)} vs {row}");
                    check("B57710 placement cache", physics.LocalRays.Phantom!.Count, expected.GetArrayLength(), 0);
                }
                int refreshes = 0;
                world.Refresh = word =>
                {
                    var before = row.GetProperty("refresh");
                    if (word != row.GetProperty("after").GetUInt32()) throw new InvalidDataException($"Filter: {row}");
                    check("6BE94B store order", world.Stores.Count, before[0].GetInt32(), 0);
                    Order(before[1]);
                    refreshes++;
                };
                if (physics.LocalRays!.ControllerFilter != row.GetProperty("before").GetUInt32() ||
                    proxy.Phantom.Translation != V("initial", 12))
                    throw new InvalidDataException($"Placement state: {row}");
                ControllerFilterChange? actual;
                if (route == NpcControllerRoute.Navmesh)
                {
                    proxy = proxy with { Tilt = new(-.125f, .33f, 0) };
                    placement = scene.Place(triangle, move, F("yaw"), proxy, Vector3.UnitZ, ref physics);
                    actual = placement.Value.Filter;
                    proxy = proxy with { Phantom = placement.Value.Phantom };
                }
                else physics = physics.DispatchFilter(route, scene.Flags, out actual);
                if (actual != new ControllerFilterChange(row.GetProperty("after").GetUInt32(), writes.GetArrayLength() > 0) ||
                    refreshes != writes.GetArrayLength() || physics.LocalRays!.ControllerFilter != actual.Value.Word)
                    throw new InvalidDataException($"Placement refresh: {row}");
                Order(row.GetProperty("order"));
                if (row.TryGetProperty("relocate", out _))
                {
                    NpcBody body = new(proxy, new(scene.Position, -500, 100));
                    proxy = body.Relocate(V("relocate"), new(0, scene.Flags), physics).Body.Proxy;
                    if (proxy.Phantom.Translation != V("placed")) throw new InvalidDataException($"Relocate: {row}");
                    Order(row.GetProperty("moved"));
                }
                if (world.Stores.Count != stores.GetArrayLength()) throw new InvalidDataException($"Stores: {row}");
                for (int i = 0; i < world.Stores.Count; i++)
                {
                    if (world.Stores[i] != SweepBox(stores[i]))
                        throw new InvalidDataException($"Placement bounds {world.Stores[i]} vs {row}");
                    check("B65F06 placement bounds", world.Stores[i].Max.Z, stores[i][5].GetSingle(), 0);
                }
            }
            if (route != NpcControllerRoute.Navmesh)
            {
                var input = new ActorFrame(.03125f, move, F("yaw"), 0, 77, scene.Visible).Input(false, false);
                float[] frame = [input.Delta, 0, 0, input.Yaw, input.Displacement.X, input.Displacement.Y,
                    input.Displacement.Z, input.MovementSpeed, input.ForceSupport ? 1 : 0];
                for (int j = 0; j < frame.Length; j++)
                    check("689370 controller dispatch", frame[j], row.GetProperty("frame")[j].GetSingle(), 0);
                continue;
            }
            float A(int index) => row.GetProperty("basis")[index].GetSingle();
            Matrix4x4 initial = new(A(0), A(1), A(2), 0, A(4), A(5), A(6), 0, A(8), A(9), A(10), 0, .5f, 1, 2, 1);
            var result = placement ?? scene.Place(triangle, move, F("yaw"),
                initial, new(.125f, -.25f, .375f), new(-.125f, .33f, 0), Vector3.UnitZ);
            var m = result.Phantom;
            void Match(string key, params float[] actual)
            {
                for (int j = 0; j < actual.Length; j++)
                {
                    float expected = row.GetProperty(key)[j].GetSingle();
                    if (actual[j] != expected)
                        throw new InvalidDataException($"Navmesh {key}[{j}] {actual[j]} vs {expected}: {row}.");
                    check("6BE2F0 navmesh placement", actual[j], expected, 0);
                }
            }
            Match("event", result.EventPosition.X, result.EventPosition.Y, result.EventPosition.Z);
            Match("normal", result.Normal.X, result.Normal.Y, result.Normal.Z);
            Match("tilt", result.Tilt.Pitch, result.Tilt.Roll);
            check("6BE2F0 navmesh placement", result.TiltTime ?? 1.25f, F("time"), 0);
            Match("phantom", m.M11,m.M12,m.M13,0, m.M21,m.M22,m.M23,0, m.M31,m.M32,m.M33,0,
                m.M41,m.M42,m.M43,0);
            Match("output", result.ControllerOutput.X, result.ControllerOutput.Y, result.ControllerOutput.Z);
            if (V("previous") != default || F("contacts") != 0)
                throw new InvalidDataException("Distant placement left proxy history.");
        }
    }

    private static void RotationCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var test in cases.EnumerateArray())
        {
            float F(string key) => test.GetProperty(key).GetSingle();
            var input = test.GetProperty("input");
            Quaternion rotation = new(input[0].GetSingle(), input[1].GetSingle(), input[2].GetSingle(), input[3].GetSingle());
            if (!test.GetProperty("direct").GetBoolean())
            {
                var modifier = new ControllerYaw(F("rate"), F("time"));
                var plan = new ControllerFrame(F("dt"), default, F("yaw")).Plan(ref modifier);
                var state = test.GetProperty("state");
                if (modifier != new ControllerYaw(state[0].GetSingle(), state[1].GetSingle()) ||
                    plan.AdjustedYaw != F("adjusted") || plan.Rotation != rotation)
                    throw new InvalidDataException($"Yaw adjustment: {test}, managed {modifier}, {plan}");
                check("10660B0 yaw adjustment", plan.AdjustedYaw, F("adjusted"), 0);
            }
            Matrix4x4 frame = new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, .125f, -1.25f, 3, 1);
            bool wrote = ControllerRotation.Apply(ref frame, rotation, new(F("pitch"), F("roll"), 0),
                (RotationFlags)test.GetProperty("flags").GetInt32());
            var m = test.GetProperty("result");
            float A(int i) => m[i].GetSingle();
            if (wrote != test.GetProperty("wrote").GetBoolean() ||
                frame != new Matrix4x4(A(0), A(1), A(2), 0, A(4), A(5), A(6), 0,
                    A(8), A(9), A(10), 0, A(12), A(13), A(14), 1))
                throw new InvalidDataException($"Phantom rotation: {test}, managed {frame}");
            check("1066290 phantom rotation", frame.M11, A(0), 0);
        }
    }

    private static void FinishCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            bool B(string name) => test.GetProperty(name).GetBoolean();
            float F(string name) => test.GetProperty(name).GetSingle();
            var frame = Matrix4x4.CreateTranslation(V(test.GetProperty("position")));
            frame.M22 = frame.M33 = test.GetProperty("axis")[0].GetSingle();
            frame.M23 = test.GetProperty("axis")[1].GetSingle();
            frame.M32 = -frame.M23;
            var actor = new MoveFinishActor(new(11, 12, 0), F("water"), 100, B("player"), B("flies"),
                B("preserve"), B("noSim"), B("mesh"), B("cell"), B("attached"));
            List<(string, float)> calls = [];
            var result = ProxyMoveFinish.Publish(frame, V(test.GetProperty("offset")), actor, B("hit"), F("peak"),
                raw =>
                {
                    calls.Add(("perk", raw));
                    return test.GetProperty("override").ValueKind == JsonValueKind.Null ? raw * F("scale") : F("override");
                });
            if (result.Damage > 0)
            {
                calls.Add(("damage", result.Damage));
                if (result.PlayerFeedback != null) calls.Add((result.PlayerFeedback, 0));
                calls.Add(("reaction", 0));
            }
            if (result.EventPosition != V(test.GetProperty("event")) || result.ActorPosition != V(test.GetProperty("result")) ||
                result.HitPending != B("pending") || !calls.SequenceEqual(test.GetProperty("effects").EnumerateArray()
                    .Select(e => (e[0].GetString()!, e[1].GetSingle()))))
                throw new InvalidDataException($"Move finish: {test}, managed {result}, {string.Join("; ", calls)}");
            check("1098E20 move finish", result.EventPosition.Z, V(test.GetProperty("event")).Z, 0);
            if (B("hit")) check("6B21B0 landing dispatch", result.HitPending ? 1 : 0, B("pending") ? 1 : 0, 0);
        }
    }

    private static void IntegrationCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        static float? Optional(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetSingle();
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        foreach (var test in cases.EnumerateArray())
        {
            var origin = V(test.GetProperty("position"));
            var normal = V(test.GetProperty("normal"));
            var speed = V(test.GetProperty("speed"));
            var scene = new ProxyHalfSpace(origin, normal, test.GetProperty("distance").GetSingle());
            var casts = test.GetProperty("casts");
            int calls = 0;
            ProxyHits Cast(ProxySweep query)
            {
                var hits = scene.Cast(query, .075f);
                var expected = casts[calls++];
                if (query != new ProxySweep(V(expected[1]), V(expected[2]), expected[0].GetBoolean()) ||
                    hits != new ProxyHits(Optional(expected[3]), Optional(expected[4])))
                    throw new InvalidDataException($"Phantom cast {calls}: {test}, managed {query}, {hits}");
                check("B9E824 phantom sweeps", hits.Fraction ?? -1, Optional(expected[4]) ?? -1, 0);
                return hits;
            }
            float remaining = test.GetProperty("dt").GetSingle();
            var result = ProxyIntegration.Step(model, origin, V(test.GetProperty("velocity")), V(test.GetProperty("old")),
                remaining, normal, new(default, speed, default, speed == default ? 5 : 4), Cast,
                test.GetProperty("moving").GetBoolean(), test.GetProperty("quick").GetBoolean(),
                _ => test.GetProperty("allow").GetBoolean());
            if (calls != casts.GetArrayLength()) throw new InvalidDataException($"Missing phantom cast: {test}");
            CompareIntegration(test, result, false, check);
        }
    }

    private sealed class SolidCorners(JsonElement spec, Vector3 origin)
    {
        private readonly AttachedStride world = new(spec, Matrix4x4.CreateTranslation(origin));
        private readonly ProxyCapsule? source = spec.TryGetProperty("capsule", out var data) ? ReadCapsule(data) : null;
        private readonly Dictionary<int, CapsuleTriangleAgent> triangles = [];

        public IEnumerable<ProxyCastHit> Cast(JsonElement surfaces, ProxySweep query, JsonElement expected,
            Action<string, double, double, double> check)
        {
            int agents = 0, hits = 0, welds = 0;
            bool welded = expected.TryGetProperty("welds", out var statuses);
            var targets = expected.GetProperty("hits");
            void Match(int id, int kind, Vector3 position, Vector3 normal, float value)
            {
                var target = targets[hits++];
                var p = target[2];
                if (kind != target[0].GetInt32() || id != target[1].GetInt32() ||
                    position != SweepVector(p) || normal != SweepVector(p, 3))
                    throw new InvalidDataException($"Solid contact {id}: {position} {normal}, {target}");
                check(kind == 1 && value < 0 ? "10DD570 negative sweep" : "10DD570 sphere contacts",
                    value, p[6].GetSingle(), 0);
            }
            IEnumerable<ProxyCastHit> Agent(FootRayShape shape, ProxyLinearCast input)
            {
                int id = world.Id[shape];
                var b = spec.GetProperty("shapes")[id][2];
                bool capsule = b.GetArrayLength() == 7;
                bool triangle = b.GetArrayLength() == 12;
                check(triangle ? "C84F40 corner agents" : !capsule ? "CC1D30 corner agents" :
                    source.HasValue ? "C84390 corner agents" : "C81C70 corner agents",
                    id, expected.GetProperty("agents")[agents++].GetInt32(), 0);
                ProxyClosestPoint? Closest(Matrix4x4 frame, float range)
                {
                    if (!capsule) return ProxyClosestPoint.SphereBox(frame.Translation, .25f,
                        new(shape.Transform, SweepVector(b), b[3].GetSingle()), range);
                    var target = ReadCapsule(b);
                    return source is { } mover ? mover.Closest(frame, target, shape.Transform, range)
                        : target.Sphere(frame.Translation, .25f, shape.Transform, range);
                }
                var speed = SweepVector(surfaces[id][2]);
                ProxyBody body = new(default, speed, default, speed == default ? 5 : 4);
                var epsilon = spec.GetProperty("epsilon").GetSingle();
                int iterations = spec.GetProperty("iterations").GetInt32(), layer = surfaces[id][3].GetInt32();
                ProxyCastHit? hit;
                if (triangle)
                {
                    if (!triangles.TryGetValue(id, out var agent))
                        triangles[id] = agent = new(source!.Value, ReadTriangle(b), shape.Transform);
                    TriangleWelding? welding = spec.GetProperty("weld").GetBoolean()
                        ? new(b[10].GetUInt16(), (TriangleWeldMode)b[11].GetInt32()) : null;
                    hit = agent.Cast(input, id, body, epsilon, iterations, welding, layer,
                        result => check("C85161 corner welds", (int)result.Status, statuses[welds++].GetInt32(), 0));
                }
                else hit = input.Iterate(id, body, Closest, epsilon, iterations, BitConverter.Int32BitsToSingle(0x7f7fffee), layer);
                if (hit is not { } h) yield break;
                if (h.Hits.Separation is { } d) Match(id, 0, h.Position, h.Normal, d);
                if (h.Hits.Fraction is { } f) Match(id, 1, h.SweptPosition!.Value, h.SweptNormal!.Value, f);
                yield return h;
            }
            ProxyBroadphase sweep = new(world.Tolerance, .025f, Agent);
            var results = source is { } mover ? sweep.CastCapsule(world.Scene, mover, .05f, Matrix4x4.Identity, query)
                : sweep.CastSphere(world.Scene, .25f, .05f, query);
            foreach (var hit in results) yield return hit;
            if (welds != (welded ? statuses.GetArrayLength() : 0) ||
                agents != expected.GetProperty("agents").GetArrayLength() || hits != targets.GetArrayLength() ||
                expected.GetProperty("limit").GetSingle() != BitConverter.Int32BitsToSingle(0x7f7fffee))
                throw new InvalidDataException($"Solid cast {query}: {agents} agents, {hits} hits: {expected}");
        }

        public void Store(Vector3 position, JsonElement stores)
        {
            ProxyBroadphase sweep = new(world.Tolerance, .025f, (_, _) => throw new InvalidOperationException());
            if (source is { } mover) sweep.StoreCapsule(world.Scene, mover, .05f, Matrix4x4.CreateTranslation(position));
            else sweep.StoreSphere(world.Scene, .25f, .05f, position);
            if (!world.Stores.SequenceEqual(stores.EnumerateArray().Select(SweepBox)))
                throw new InvalidDataException($"Solid bounds: {string.Join("; ", world.Stores)} vs {stores}");
            world.Stores.Clear();
        }
    }

    private static ProxyCollectorPoint HistoryPoint(JsonElement row, int id, int offset) =>
        new(id, SweepVector(row, offset), SweepVector(row, offset+3), row[offset+6].GetSingle(),
            row[offset+7].GetUInt32(), row[offset+8].GetUInt32());

    private static void CheckHistory(ProxyCollectorHistory history, JsonElement snapshot)
    {
        var expected = snapshot[1].EnumerateArray().Select(row =>
            new ProxyTouch(HistoryPoint(row, row[0].GetInt32(), 2), (ProxyTouchState)row[1].GetInt32()));
        if (history.Capacity != snapshot[0].GetInt32() || !history.Entries.SequenceEqual(expected))
            throw new InvalidDataException($"Collector {history.Capacity}: {string.Join("; ", history.Entries)} vs {snapshot}");
    }

    private static TriangleWelding? Welding(JsonElement row) => row.TryGetProperty("info", out var info)
        ? new(info.GetUInt16(), (TriangleWeldMode)row.GetProperty("mode").GetInt32()) : null;

    private static void CapsuleTriangleCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static ProxyClosestPoint? Point(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null :
            new(SweepVector(v), SweepVector(v, 3), v[6].GetSingle());
        static TriangleFeature Feature(JsonElement v) => v.GetArrayLength() switch
        {
            0 => default,
            1 => new(1, v[0].GetInt32()),
            2 => new(2, v[0].GetInt32(), v[1].GetInt32()),
            3 => new(3, v[0].GetInt32(), v[1].GetInt32(), v[2].GetInt32()),
            _ => throw new InvalidDataException("Invalid triangle feature.")
        };
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var v = row.GetProperty("vertices");
            ProxyTriangle face = new(SweepVector(v), SweepVector(v, 3), SweepVector(v, 6), row.GetProperty("radius").GetSingle());
            var agent = new CapsuleTriangleAgent(ReadCapsule(row.GetProperty("capsule")), face, CollisionFrame(row.GetProperty("b")));
            var cache = row.GetProperty("cache");
            if (agent.InverseLengths != new Vector4(SweepVector(cache), cache[3].GetSingle()))
                throw new InvalidDataException($"Triangle cache {index}: {agent.InverseLengths} vs {row}");
            check("C93F60 triangle cache", agent.DoubleArea, cache[4].GetSingle(), 0);
            float tolerance = row.GetProperty("tolerance").GetSingle();
            var result = agent.Query(CollisionFrame(row.GetProperty("a")), tolerance);
            var planes = row.GetProperty("planes");
            var points = row.GetProperty("points");
            var features = row.GetProperty("features");
            var route = row.GetProperty("route").GetInt32() switch
            {
                0 => CapsuleTriangleRoute.Rejected,
                0xc94ef7 => CapsuleTriangleRoute.Crossing,
                0xc951c2 => CapsuleTriangleRoute.Endpoints,
                0xc953c1 => CapsuleTriangleRoute.SharedEdges,
                _ => throw new InvalidDataException("Unknown triangle path.")
            };
            CapsuleTriangleResult expected = new(new(SweepVector(planes), planes[3].GetSingle()),
                new(SweepVector(planes, 4), planes[7].GetSingle()), route, Point(points[0]), Point(points[1]),
                Feature(features[0]), Feature(features[1]));
            if (result != expected) throw new InvalidDataException($"Triangle {index}: {result} vs {expected}: {row}");
            var hit = row.TryGetProperty("hit", out var h) ? Point(h) : null;
            var actual = result.Hit(tolerance);
            if (Welding(row) is { } welding)
            {
                if (row.TryGetProperty("table", out var values))
                {
                    if (values.GetArrayLength() != TriangleWelding.DefaultTable.Length) throw new InvalidDataException();
                    int i = 0;
                    foreach (var value in values.EnumerateArray())
                        check("C05380 welding table", TriangleWelding.DefaultTable[i++], value.GetSingle(), 0);
                }
                actual = agent.WeldedClosest(CollisionFrame(row.GetProperty("a")), tolerance,
                    welding, row.GetProperty("force").GetBoolean(), out var scratch);
                TriangleWeldResult? expectedScratch = row.TryGetProperty("weld", out var w)
                    ? new((TriangleWeldStatus)w[0].GetInt32(), SweepVector(w[1]), w[1][3].GetSingle()) : null;
                if (scratch != expectedScratch)
                    throw new InvalidDataException($"Triangle weld {index}: {scratch} vs {expectedScratch}: {row}");
                if (scratch.HasValue)
                    check("B43D80 triangle welding", (int)scratch.Value.Status, w[0].GetInt32(), 0);
            }
            if (actual != hit) throw new InvalidDataException($"Triangle hit {index}: {actual} vs {row}");
            check("C94B90 triangle route", (int)result.Route, (int)route, 0);
            check("C84F40 capsule-triangle closest", actual?.Distance ?? 0, hit?.Distance ?? 0, 0);
            index++;
        }
    }

    private static void TriangleRayCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var row in cases.EnumerateArray())
        {
            var v = row.GetProperty("shape");
            ProxyTriangle shape = new(SweepVector(v), SweepVector(v, 3), SweepVector(v, 6),
                row.GetProperty("radius").GetSingle(), SweepVector(v, 9));
            var frame = CollisionFrame(row.GetProperty("frame"));
            var bounds = shape.Bounds(frame, row.GetProperty("extra").GetSingle());
            if (bounds != SweepBox(row.GetProperty("bounds")))
                throw new InvalidDataException($"Triangle bounds: {bounds} vs {row}");
            var r = row.GetProperty("ray");
            FootRay ray = new(SweepVector(r), SweepVector(r, 3), null);
            float limit = row.GetProperty("limit").GetSingle();
            var hit = limit == 1 ? FootRayShape.Triangle(1, frame, shape).Cast(ray) : ProxyRay.Triangle(ray, shape, limit);
            var h = row.GetProperty("hit");
            FootRayHit? expected = h.ValueKind == JsonValueKind.Null ? null : new(h[3].GetSingle(), SweepVector(h));
            if (hit != expected) throw new InvalidDataException($"Triangle ray: {hit} vs {row}");
            check("B445A0 triangle rays", hit?.Fraction ?? -1, expected?.Fraction ?? -1, 0);
        }
    }

    private static void TrianglePointCases(JsonElement cases, Action<string, double, double, double> check)
    {
        ProxyPointCollector start = new(), sweep = new(start);
        foreach (var row in cases.EnumerateArray())
        {
            uint key = row.GetProperty("index").GetUInt32();
            if (key == 0) { start.Reset(); sweep.Reset(); }
            var target = row.GetProperty("second").GetInt32() != 0 ? sweep : start;
            var frame = CollisionFrame(row.GetProperty("frame"));
            var v = row.GetProperty("vertices");
            var p = row.GetProperty("point");
            ProxyCollectorPoint point = new(row.GetProperty("body").GetInt32(), SweepVector(p), SweepVector(p, 3),
                p[6].GetSingle(), TargetKey: key);
            ProxyTriangle? triangle = v.ValueKind == JsonValueKind.Null ? null :
                new(SweepVector(v), SweepVector(v, 3), SweepVector(v, 6));
            if (triangle is { } face)
                check("10941A0 triangle agreement", face.Agreement(frame, point.Normal), row.GetProperty("score").GetSingle(), 0);
            target.Add(point, 1, 1, triangle, frame);
            var expected = row.GetProperty("points");
            var actual = target.Points.Select(t => (t.Point.TargetKey, (int)t.Kind));
            if (!actual.SequenceEqual(expected.EnumerateArray().Select(e => (e[0].GetUInt32(), e[1].GetInt32()))))
                throw new InvalidDataException($"Triangle collector {string.Join("; ", actual)} vs {row}");
            check("10DDAD0 point lists", target.Points.Count, expected.GetArrayLength(), 0);
        }
    }

    private static void CollectorCases(JsonElement cases, Action<string, double, double, double> check)
    {
        List<ProxyTouch> calls = [];
        ProxyCollectorHistory history = null!;
        JsonElement layers = default;
        bool enabled = false;
        foreach (var row in cases.EnumerateArray())
        {
            if (row.GetProperty("frame").GetInt32() == 0)
                history = new() { ListenerFilter = id => enabled ? layers[id].GetUInt32() : null, Notify = calls.Add };
            calls.Clear();
            enabled = row.GetProperty("enabled").GetBoolean();
            layers = row.GetProperty("layers");
            var accepted = row.GetProperty("accepted").EnumerateArray().Select(v => v.GetInt32()).ToHashSet();
            int i = 0;
            foreach (var offer in row.GetProperty("offers").EnumerateArray())
            {
                var point = HistoryPoint(offer, offer[0].GetInt32(), 1);
                bool result = history.Add(point, offer[10].GetInt32(), offer[11].GetUInt32());
                check("10DD570 point acceptance", result ? 1 : 0, accepted.Contains(i++) ? 1 : 0, 0);
            }
            CheckHistory(history, row.GetProperty("before"));
            history.Finish();
            CheckHistory(history, row.GetProperty("after"));
            var expected = row.GetProperty("calls").EnumerateArray().Select(c =>
                new ProxyTouch(HistoryPoint(c, c[1].GetInt32(), 2), (ProxyTouchState)c[0].GetInt32()));
            if (!calls.SequenceEqual(expected)) throw new InvalidDataException($"History callbacks: {row}");
            int id = 0;
            foreach (var count in row.GetProperty("refs").EnumerateArray())
            {
                check("10DD8A0 retained bodies", history.Entries.Count(e => e.Point.BodyId == id), count.GetInt32(), 0);
                id++;
            }
        }
    }

    private static void CornerCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        static float? Optional(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetSingle();
        var model = new ProxyManifold(.6f, .6f, .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
        ProxyResult previous = default;
        ControllerTilt tilt = default;
        Vector3 origin = default;
        SolidCorners? solid = null;
        ProxyCollectorHistory? history = null;
        JsonElement current = default;
        int inspected = 0;
        void Inspect(IReadOnlyList<ProxyCollectedPoint> starts, IReadOnlyList<ProxyCollectedPoint> sweeps)
        {
            if (current.TryGetProperty("capacity", out var capacity))
            {
                if (starts.Count != capacity[0][0].GetInt32() || sweeps.Count != capacity[1][0].GetInt32())
                    throw new InvalidDataException($"Point counts {starts.Count}/{sweeps.Count} vs {current}");
                return;
            }
            if (!current.TryGetProperty("arrays", out var arrays)) return;
            for (int i = 0; i < 2; i++)
            {
                var actual = (i == 0 ? starts : sweeps).Select(e => (e.Point.BodyId, (int)e.Kind));
                var expected = arrays[i].EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetInt32()));
                if (!actual.SequenceEqual(expected))
                    throw new InvalidDataException($"Collector {i}: {string.Join("; ", actual)} vs {current}");
            }
            inspected++;
        }
        void Sorted(int startCapacity, int sweepCapacity, IReadOnlyList<ProxyCollectedPoint> sweeps)
        {
            if (!current.TryGetProperty("capacity", out var capacity)) return;
            check("AA3780 start capacity", startCapacity, capacity[0][1].GetInt32(), 0);
            check("AA3780 sweep capacity", sweepCapacity, capacity[1][1].GetInt32(), 0);
            var order = current.GetProperty("sorted");
            if (sweeps.Count != order.GetArrayLength()) throw new InvalidDataException($"Sorted count: {current}");
            for (int i = 0; i < sweeps.Count; i++)
                check("7E9810 sorted offers", sweeps[i].Point.Position.X, order[i].GetInt32(), 0);
        }
        foreach (var test in cases.EnumerateArray())
        {
            bool first = test.GetProperty("frame").GetInt32() == 0;
            if (first) origin = V(test.GetProperty("position"));
            if (first) solid = test.TryGetProperty("solid", out var spec) ? new(spec, origin) : null;
            if (first) history = test.TryGetProperty("history", out _)
                ? new() { InspectCast = Inspect, InspectSorted = Sorted } : null;
            inspected = 0;
            var surfaces = test.GetProperty("surfaces");
            bool rotating = test.TryGetProperty("rotations", out var rotations);
            var start = first ? origin : previous.Position;
            var quad = test.TryGetProperty("quad", out var data) ? new QuadListener(data, start) : null;
            var casts = test.GetProperty("casts");
            List<int> probes = [];
            int calls = 0;
            IEnumerable<ProxyCastHit> Cast(ProxySweep query)
            {
                if (calls >= casts.GetArrayLength()) throw new InvalidDataException($"Unexpected cast {query}: {test}");
                var expected = casts[calls++];
                if (expected.ValueKind == JsonValueKind.Object)
                {
                    current = expected;
                    var q = expected.GetProperty("query");
                    if (query != new ProxySweep(V(q[1]), V(q[2]), q[0].GetBoolean()))
                        throw new InvalidDataException($"Solid cast {calls}: {test}, managed {query}");
                    if (solid != null)
                    {
                        foreach (var hit in solid.Cast(surfaces, query, expected, check)) yield return hit;
                        yield break;
                    }
                    int index = 0;
                    foreach (var offer in expected.GetProperty("dense").EnumerateArray())
                    {
                        int id = offer[0].GetInt32();
                        var s = surfaces[id];
                        var velocity = V(s[2]);
                        yield return new(id, new(index++, id, 0), V(s[0]),
                            new(default, velocity, default, velocity == default ? 5 : 4),
                            new(Optional(offer[1]), Optional(offer[2])), s[3].GetInt32());
                    }
                    yield break;
                }
                if (query != new ProxySweep(V(expected[1]), V(expected[2]), expected[0].GetBoolean()))
                    throw new InvalidDataException($"Corner cast {calls}: {test}, managed {query}");
                check(quad != null ? "B9E824 quadruped casts" : rotating ? "BA18F0 rotating casts" : "7E9810 multi-surface casts",
                    query.End.Z, V(expected[2]).Z, 0);
                for (int j = 0; j < surfaces.GetArrayLength(); j++)
                {
                    var row = surfaces[j];
                    var speed = V(row[2]);
                    var plane = new ProxyHalfSpace(origin, V(row[0]), row[1].GetSingle());
                    var hit = rotating
                        ? plane.CastSphere(query, .075f, .25f, j,
                            new(V(rotations[j][0]), speed, V(rotations[j][1]), 4), row[3].GetInt32())
                        : new ProxyCastHit(j, query.Start, plane.Normal, new(default, speed, default, speed == default ? 5 : 4),
                            plane.Cast(query, .075f), row[3].GetInt32());
                    var h = expected[3][j];
                    if (hit.Hits != new ProxyHits(Optional(h[0]), Optional(h[1])))
                        throw new InvalidDataException($"Corner scene {j}: {test}, managed {hit}");
                    yield return hit;
                }
            }
            bool Step(ProxyContact c)
            {
                probes.Add(c.SurfaceId);
                return quad?.Step(c) ?? surfaces[c.SurfaceId][4].GetBoolean();
            }
            float dt = test.GetProperty("dt").GetSingle();
            var settings = quad == null ? model : model with { NormalThreshold = QuadListener.Geometry.NormalThreshold };
            var result = ProxyIntegration.Step(settings, start, V(test.GetProperty("velocity")),
                first ? V(test.GetProperty("old")) : previous.PreviousDisplacement, dt,
                test.GetProperty("sensitivity").GetSingle(), Cast, test.GetProperty("moving").GetBoolean(),
                test.GetProperty("quick").GetBoolean(), Step, first ? null : previous.Advances[^1].Manifold,
                quad == null ? null : quad.Observe, quad?.Orientation, history: history);
            if (calls != casts.GetArrayLength() || !probes.SequenceEqual(test.GetProperty("probes").EnumerateArray().Select(p => p.GetInt32())))
                throw new InvalidDataException($"Corner probes: {test}, managed {string.Join(", ", probes)}");
            CompareIntegration(test, result, true, check);
            if (casts[0].ValueKind == JsonValueKind.Object && casts[0].TryGetProperty("arrays", out _))
                check("B663A2 linked arrays", inspected, calls, 0);
            solid?.Store(result.Position, test.GetProperty("stores"));
            if (history != null)
            {
                var snapshot = test.GetProperty("history");
                CheckHistory(history, snapshot);
                check("1098DC1 start history", history.Entries.Count, snapshot[1].GetArrayLength(), 0);
            }
            if (quad != null) tilt = quad.Verify(result, first ? null : tilt, dt, check);
            previous = result;
        }
    }

    private static void CompareIntegration(JsonElement test, ProxyResult result, bool multiple,
        Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        static bool Same(ProxyContact[] contacts, JsonElement rows) =>
            contacts.Select(c => (c.SurfaceId, c.Point.Position, c.Point.Distance))
                .SequenceEqual(rows.EnumerateArray().Select(r => (r[0].GetInt32(), V(r[1]), r[2].GetSingle())));
        float remaining = test.GetProperty("dt").GetSingle();
        var final = test.GetProperty("final");
        if (result.Advances.Length != test.GetProperty("advances").GetArrayLength() ||
            result.Position != V(test.GetProperty("result")) || result.Velocity != V(final) ||
            result.PreviousDisplacement != V(final, 3) || result.Fast != test.GetProperty("fast").GetBoolean())
            throw new InvalidDataException($"Proxy publication: {test}, managed {result}");
        bool rotating = test.TryGetProperty("rotations", out _);
        bool quad = test.TryGetProperty("quad", out _);
        check(quad ? "1098C90 quadruped integration" : rotating ? "1098C90 rotating integration" :
            multiple ? "1098C90 corner integration" : "1098C90 proxy integration",
            result.Position.Z, V(test.GetProperty("result")).Z, 0);
        for (int i = 0; i < result.Advances.Length; i++)
        {
            var step = result.Advances[i];
            var input = test.GetProperty("inputs")[i];
            var output = test.GetProperty("outputs")[i];
            var advance = test.GetProperty("advances")[i];
            var planes = input[1].EnumerateArray().Select(p => new ProxyPlane(V(p), p[3].GetSingle(),
                V(p, 4), p[7].GetSingle(), p[8].GetSingle(), p[9].GetSingle(), p[10].GetSingle(), p[11].GetInt32()));
            if (V(input[0]) != default || V(input[0], 3) != V(test.GetProperty("velocity")) ||
                input[0][6].GetSingle() != remaining || input[0][7].GetSingle() != step.MinimumTime ||
                !step.Constraints.SequenceEqual(planes) || step.Solve.Position != V(output) ||
                step.Solve.Velocity != V(output, 3) || step.Solve.Elapsed != output[6].GetSingle() ||
                step.Position != V(advance[0]) || step.Remaining != advance[1].GetSingle() ||
                (multiple ? !Same(step.Refreshed, test.GetProperty("refreshed")[i]) || !Same(step.Manifold, advance[2]) :
                    step.ContactDistance != (advance[2].ValueKind == JsonValueKind.Null ? null : advance[2].GetSingle())))
                throw new InvalidDataException($"Proxy advance {i}: {test}, managed {step}, {string.Join("; ", step.Constraints)}");
            check(quad ? "B9F720 quadruped refresh" : rotating ? "B9F720 rotating refresh" :
                multiple ? "B9F720 manifold refresh" : "B9E4E0 proxy advances",
                step.Remaining, advance[1].GetSingle(), 0);
            remaining = step.Remaining;
        }
    }

    private sealed class QuadListener
    {
        public static readonly ControllerGeometry Geometry = new(.25f, 1.5f, .375f);
        public readonly QuadrupedTilt Orientation;
        private readonly Matrix4x4 frame;
        private readonly JsonElement data;
        private readonly List<uint> lookups = [];
        private readonly List<(int, float)> rays = [];
        private ProxySurface surface;
        public QuadListener(JsonElement data, Vector3 start)
        {
            this.data = data;
            frame = Matrix4x4.CreateTranslation(start);
            frame.M22 = frame.M33 = data.GetProperty("axis")[0].GetSingle();
            frame.M23 = data.GetProperty("axis")[1].GetSingle();
            frame.M32 = -frame.M23;
            Orientation = new(Geometry, frame);
        }
        private static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        private bool IsStairs(uint id)
        {
            lookups.Add(id);
            return id == 899511101;
        }

        public bool Step(ProxyContact contact)
        {
            var box = data.GetProperty("boxes")[contact.SurfaceId];
            var query = new ProxyStep(frame, frame.Translation, new(0, .5f, .25f), new(0, -.5f, .25f),
                Geometry.Radius, Geometry.Rise, Geometry.Reach, true);
            var step = query.CheckBox(contact.Point.Position, contact.Point.Normal, Matrix4x4.CreateTranslation(V(box[0])),
                new(.475f), .025f, () => IsStairs(box[1].GetUInt32()), Orientation);
            if (step.LocalRay is StepRay ray) rays.Add((contact.SurfaceId, ray.Fraction));
            return step.Allowed;
        }

        public void Observe(ProxyContact c) =>
            surface = surface.Observe(c.Point, data.GetProperty("boxes")[c.SurfaceId][1].GetUInt32(), IsStairs);

        public ControllerTilt Verify(ProxyResult result, ControllerTilt? previous, float dt,
            Action<string, double, double, double> check)
        {
            var material = data.GetProperty("material");
            var notices = data.GetProperty("notices");
            if (surface != new ProxySurface(material[0].GetUInt32(), material[1].GetInt32(), V(data.GetProperty("linear")),
                    data.GetProperty("stairs").GetBoolean()) || notices.GetArrayLength() != result.Advances.Length ||
                !rays.SequenceEqual(data.GetProperty("stepRays").EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetSingle()))) ||
                !lookups.SequenceEqual(data.GetProperty("lookups").EnumerateArray().Select(e => e.GetUInt32())))
                throw new InvalidDataException($"Quadruped listener: {data}, managed {surface}, {string.Join("; ", rays)}");
            for (int i = 0; i < result.Advances.Length; i++)
                if (!result.Advances[i].OrientationAnchors.SequenceEqual(data.GetProperty("anchors")[i].EnumerateArray().Select(p => V(p))) ||
                    !result.Advances[i].OrientationContacts.Select(c => (c.SurfaceId, c.Point.Position))
                    .SequenceEqual(notices[i].EnumerateArray().Select(n => (n[0].GetInt32(), V(n[1])))))
                    throw new InvalidDataException($"Quadruped notifications {i}: {data}");
            var model = Orientation;
            for (int i = 0; i < 4; i++)
                if ((model.Height(i) ?? 1.17549435e-38f) != data.GetProperty("heights")[i].GetSingle())
                    throw new InvalidDataException($"Quadruped final height {i}: {data}");
            int calls = 0;
            float? Cast(Vector3 from, Vector3 to)
            {
                var ray = data.GetProperty("rays")[calls];
                if (from != V(ray) || to != V(ray, 3)) throw new InvalidDataException($"Quadruped ray: {data}");
                var fraction = data.GetProperty("fractions")[calls++];
                return fraction.ValueKind == JsonValueKind.Null ? null : fraction.GetSingle();
            }
            var before = V(data.GetProperty("before"));
            var after = V(data.GetProperty("after"));
            var initial = new ControllerTilt(before.X, before.Y, before.Z);
            var applied = model.Update(previous ?? initial, true, true, false, dt, true, Cast);
            if (previous != null && previous != initial || calls != data.GetProperty("rays").GetArrayLength() ||
                applied != new ControllerTilt(after.X, after.Y, after.Z))
                throw new InvalidDataException($"Quadruped tilt: {data}, managed {applied}");
            check("10CA460 integrated tilt", applied.Pitch, after.X, 0);
            return applied;
        }
    }

    private static void TiltCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            float F(string key) => test.GetProperty(key).GetSingle();
            var geometry = new ControllerGeometry(F("radius"), F("length"), F("rise"));
            if (geometry.Reach != F("reach") || geometry.NormalThreshold != F("threshold"))
                throw new InvalidDataException($"Controller geometry: {test}, managed {geometry}");
            var frame = Matrix4x4.CreateTranslation(.25f, -1, 2);
            frame.M22 = frame.M33 = test.GetProperty("axis")[0].GetSingle();
            frame.M23 = test.GetProperty("axis")[1].GetSingle();
            frame.M32 = -frame.M23;
            var model = new QuadrupedTilt(geometry, frame, test.GetProperty("special").GetBoolean());
            foreach (var point in test.GetProperty("contacts").EnumerateArray()) model.Observe(V(point));
            for (int i = 0; i < 4; i++)
            {
                float height = test.GetProperty("heights")[i].GetSingle();
                if (model.Anchors[i] != V(test.GetProperty("anchors")[i]) ||
                    model.Height(i) != (height == 1.17549435e-38f ? null : height))
                    throw new InvalidDataException($"Quadruped anchor {i}: {test}, managed {model.Anchors[i]}, {model.Height(i)}");
                check("10C9E60 orientation anchors", model.Height(i) ?? 0, model.Height(i) == null ? 0 : height, 0);
            }
            int flags = test.GetProperty("flags").GetInt32(), casts = 0;
            var rays = test.GetProperty("rays");
            var before = V(test.GetProperty("before"));
            var result = model.Update(new(before.X, before.Y, before.Z), (flags & 1<<25) != 0, (flags & 1<<26) != 0,
                (flags & 1<<17) != 0, F("time"), test.GetProperty("enabled").GetBoolean(), (start, end) =>
                {
                    if (start != V(rays[casts]) || end != V(rays[casts], 3))
                        throw new InvalidDataException($"Tilt probe: {test}, managed {start} to {end}");
                    var f = test.GetProperty("fractions")[casts++];
                    return f.ValueKind == JsonValueKind.Null ? null : f.GetSingle();
                });
            var after = V(test.GetProperty("after"));
            if (casts != rays.GetArrayLength() || result != new ControllerTilt(after.X, after.Y, after.Z))
                throw new InvalidDataException($"Tilt update: {test}, managed {result}");
            check("10CA460 quadruped tilt", result.Pitch, after.X, 0);
        }
    }

    private static void StepCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            var actor = Matrix4x4.Identity;
            if (test.GetProperty("tilt").GetBoolean())
            {
                actor.M22 = actor.M33 = .8f;
                actor.M23 = .6f;
                actor.M32 = -.6f;
            }
            var query = new ProxyStep(actor, default, new(0, .5f, .25f), new(0, -.5f, .25f),
                .25f, .3f, .125f, test.GetProperty("quad").GetBoolean());
            var box = Matrix4x4.Identity;
            box.Translation = V(test.GetProperty("center"));
            box.M11 = box.M22 = test.GetProperty("axis")[0].GetSingle();
            box.M12 = test.GetProperty("axis")[1].GetSingle();
            box.M21 = -box.M12;
            var result = query.CheckBox(V(test.GetProperty("point")), test.GetProperty("back").GetBoolean() ?
                Vector3.UnitX : -Vector3.UnitX, box, new(1, .475f, .475f), .025f);
            var ray = test.GetProperty("ray");
            StepRay? expected = ray.ValueKind == JsonValueKind.Null ? null :
                new(V(ray), V(ray, 3), test.GetProperty("fraction").GetSingle());
            if (result.CapsuleEnd != test.GetProperty("end").GetInt32() || result.LocalRay != expected ||
                result.Allowed != test.GetProperty("allowed").GetBoolean())
                throw new InvalidDataException($"Step decision: {test}, managed {result}");
            check("1067E90 step gate", result.CapsuleEnd, test.GetProperty("end").GetInt32(), 0);
            if (result.LocalRay is StepRay cast) check("B37200 step ray", cast.Fraction, expected!.Value.Fraction, 0);
        }
    }

    private static void ManifoldCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            var rows = test.GetProperty("rows");
            bool materials = test.TryGetProperty("shapes", out var shapes);
            var points = rows.EnumerateArray().Select((r, i) =>
            {
                int motion = r[2].GetInt32();
                var body = motion == 1 ? ProxyBody.Swept(new(.125f, 0, 0), new(.25f, 0, 0), new(0, .1f, 0), 10)
                    : new ProxyBody(new(.25f, 0, 0), new(i+.5f, 1, -.5f), new(0, 0, -.125f), motion);
                return new ProxyPoint(materials ? V(shapes[i][0]) : new(1, 2, 3), V(r[0]), r[1].GetSingle(), body, r[3].GetInt32());
            }).ToArray();
            var model = new ProxyManifold(test.GetProperty("threshold").GetSingle(), test.GetProperty("slope").GetSingle(),
                .05f, 2.5f, 20, .125f, .05f, .1f, .75f);
            for (int i = 0; i < points.Length; i++)
            {
                var p = test.GetProperty("raw")[i];
                var plane = model.Extract(points[i]);
                if (plane != new ProxyPlane(V(p), p[3].GetSingle(), V(p, 4), p[7].GetSingle(), p[8].GetSingle(),
                    p[9].GetSingle(), p[10].GetSingle(), p[11].GetInt32()))
                    throw new InvalidDataException($"Proxy plane {i}: {test}, managed {plane}");
                check(materials ? "BA04D0 stair extraction" : "BA04D0 contact extraction", plane.Offset, p[3].GetSingle(), 0);
            }
            bool moving = test.GetProperty("moving").GetBoolean(), chase = test.GetProperty("chase").GetBoolean();
            List<int> probes = [];
            var listener = materials ? new StairListener(test, points) : null;
            bool bit16 = !materials || test.GetProperty("bit16").GetBoolean();
            var result = model.Check(points, (ControllerMode)test.GetProperty("mode").GetInt32(),
                (ControllerMode)test.GetProperty("previous").GetInt32(), moving, chase,
                i => { probes.Add(i); return listener?.Step(i) ?? rows[i][4].GetBoolean(); },
                bit16, listener == null ? null : listener.Observe);
            listener?.Verify(check);
            var contact = result.Contact;
            int flags = (bit16 ? 0x10000 : 0) | (listener?.Surface.OnStairs == true ? 1 << 24 : 0) |
                (moving ? 8 : 0) | (chase ? 0x800 : 0) | (contact.Potential ? 512 : 0) |
                (contact.CanJump ? 1024 : 0) | (result.TryStep ? 4 : 0) | (result.HasLayerTwo ? 0x20000000 : 0);
            var expected = test.GetProperty("planes");
            if (flags != test.GetProperty("flags").GetInt32() || contact.Veto != test.GetProperty("veto").GetBoolean() ||
                contact.Normal != V(test.GetProperty("normal")) || result.SupportCount != test.GetProperty("count").GetInt32() ||
                (int)contact.Surface != test.GetProperty("surface").GetInt32() || result.SurfaceNormal != V(test.GetProperty("surfaceNormal")) ||
                result.SurfaceVelocity != V(test.GetProperty("velocity")) || expected.GetArrayLength() != result.Constraints.Length ||
                !probes.SequenceEqual(test.GetProperty("probes").EnumerateArray().Select(e => e.GetInt32())))
                throw new InvalidDataException($"Proxy check: {test}, managed {result}, flags {flags}");
            check(materials ? "1098E90 stair support" : "1098E90 proxy support", flags, test.GetProperty("flags").GetInt32(), 0);
            for (int i = 0; i < result.Constraints.Length; i++)
            {
                var p = expected[i];
                var plane = result.Constraints[i];
                if (plane with { Velocity = default } != new ProxyPlane(V(p), p[3].GetSingle(), default,
                    p[4].GetSingle(), p[5].GetSingle(), p[6].GetSingle(), p[7].GetSingle(), p[8].GetInt32()))
                    throw new InvalidDataException($"Proxy constraint {i}: {test}, managed {plane}");
                check(materials ? "10976A0 stair constraints" : "10976A0 support constraints", plane.Offset, p[3].GetSingle(), 0);
            }
        }
    }

    private sealed class StairListener(JsonElement test, ProxyPoint[] points)
    {
        private readonly QuadrupedTilt tilt = new(new(.25f, 1.5f, .3f), Matrix4x4.Identity);
        private readonly ProxyStep query = new(Matrix4x4.Identity, default, new(0, .5f, .25f),
            new(0, -.5f, .25f), .25f, .3f, .125f, true);
        private readonly List<uint> lookups = [];
        private readonly List<int> notices = [], support = [];
        private readonly List<(int, float)> rays = [];
        public ProxySurface Surface = new(test.GetProperty("cached").GetUInt32(), 7, new(7, 8, 9),
            test.GetProperty("initial").GetBoolean());

        private bool IsStairs(uint id)
        {
            lookups.Add(id);
            return id == 899511101; // Flagged entry in the supplied two-record MATT table.
        }

        public bool Step(int i)
        {
            var shape = test.GetProperty("shapes")[i];
            uint id = shape[2].GetUInt32();
            int kind = shape[3].GetInt32();
            if (kind != 3) return ProxyStep.CheckStairShape(kind, id, IsStairs).Allowed;
            var point = points[i];
            var box = Matrix4x4.CreateTranslation(point.Position.X + .5f, 0, shape[1].GetSingle() - .5f);
            box.M11 = box.M22 = 0;
            box.M12 = 1;
            box.M21 = -1;
            var step = query.CheckBox(point.Position, point.Normal, box, new(1, .475f, .475f), .025f, () => IsStairs(id), tilt);
            if (step.LocalRay is StepRay ray) rays.Add((i, ray.Fraction));
            return step.Allowed;
        }

        public void Observe(int i, bool notify)
        {
            if (notify)
            {
                notices.Add(i);
                tilt.Observe(points[i].Position);
            }
            support.Add(i);
            Surface = Surface.Observe(points[i], test.GetProperty("shapes")[i][2].GetUInt32(), IsStairs);
        }

        public void Verify(Action<string, double, double, double> check)
        {
            var material = test.GetProperty("material");
            var v = test.GetProperty("linear");
            if (Surface.MaterialId != material[0].GetUInt32() || Surface.Layer != material[1].GetInt32() ||
                Surface.LinearVelocity != new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) ||
                !lookups.SequenceEqual(test.GetProperty("lookups").EnumerateArray().Select(e => e.GetUInt32())) ||
                !rays.SequenceEqual(test.GetProperty("rays").EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetSingle()))) ||
                !notices.SequenceEqual(test.GetProperty("notices").EnumerateArray().Select(e => e.GetInt32())) ||
                !support.SequenceEqual(test.GetProperty("support").EnumerateArray().Select(e => e.GetInt32())))
                throw new InvalidDataException($"Stair listener: {test}, managed {Surface}, rays {string.Join("; ", rays)}, lookups {string.Join("; ", lookups)}");
            check("1067D50 surface material", Surface.MaterialId, material[0].GetUInt32(), 0);
            for (int i = 0; i < 4; i++)
                check("10C9E60 support heights", tilt.Height(i) ?? 1.17549435e-38f, test.GetProperty("heights")[i].GetSingle(), 0);
        }
    }

    private static void SimplexCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            var planes = test.GetProperty("planes").EnumerateArray().Select(p => new ProxyPlane(V(p),
                p[3].GetSingle(), V(p, 4), p[7].GetSingle(), p[8].GetSingle(), p[9].GetSingle(),
                p[10].GetSingle(), p[11].GetInt32())).ToArray();
            var result = ProxySimplex.Solve(V(test.GetProperty("position")), V(test.GetProperty("velocity")),
                test.GetProperty("dt").GetSingle(), test.GetProperty("minimum").GetSingle(),
                test.GetProperty("limit").GetSingle(), planes);
            var expected = test.GetProperty("result");
            if (result.Position != V(expected) || result.Velocity != V(expected, 3) || result.Elapsed != expected[6].GetSingle())
                throw new InvalidDataException($"Simplex step: {test}, managed {result}");
            check("C2CF30 simplex step", result.Elapsed, expected[6].GetSingle(), 0);
            int i = 0;
            foreach (var contact in test.GetProperty("contacts").EnumerateArray())
            {
                var hit = result.Interactions[i++];
                if (hit != new PlaneInteraction(contact[0].GetInt32() != 0, contact[1].GetSingle(),
                    contact[2].GetSingle(), contact[3].GetInt32()))
                    throw new InvalidDataException($"Simplex contact {i}: {test}, managed {hit}");
                check("C2D310 plane interaction", hit.Time, contact[1].GetSingle(), 0);
            }
        }
    }

    private static void ControllerFrames(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            bool Flag(string key) => test.GetProperty(key).GetBoolean();
            int flags = test.GetProperty("flags").GetInt32(), action = test.GetProperty("request").GetInt32();
            var input = new ControllerFrame(test.GetProperty("dt").GetSingle(), V(test.GetProperty("move")),
                test.GetProperty("yaw").GetSingle(), (flags & 4) != 0, (flags & 0x100000) != 0, (flags & 0x800) != 0,
                Flag("force"), Flag("fixed"));
            bool adjusted = test.TryGetProperty("modifier", out var initial);
            ControllerYaw modifier = adjusted ? new(initial[0].GetSingle(), initial[1].GetSingle()) : default;
            var plan = input.Plan(ref modifier);
            if (adjusted)
            {
                var next = test.GetProperty("remaining");
                if (modifier != new ControllerYaw(next[0].GetSingle(), next[1].GetSingle()))
                    throw new InvalidDataException($"Frame yaw modifier: {test}, managed {modifier}");
            }
            var applied = test.GetProperty("applied");
            var steps = test.GetProperty("steps");
            var checks = test.GetProperty("checks").EnumerateArray().Select(i => i.GetInt32()).ToArray();
            var request = CharacterJump.FromMovementMessage(64, action != 0, false);
            if (plan.Count != steps.GetArrayLength() || plan.FrameDelta != applied[0].GetSingle() ||
                plan.Displacement != V(applied, 4) || (plan.Count == 0 ? input.Yaw : plan.AdjustedYaw) != applied[3].GetSingle() ||
                (plan.Count == 0 && request.HasValue ? 1 : 11) != test.GetProperty("pending").GetInt32())
                throw new InvalidDataException($"Controller plan: {test}, managed {plan}");
            check(adjusted ? "1065476 yaw frames" : "10653B7 controller frames", plan.Count, steps.GetArrayLength(), 0);
            var state = new ControllerState(ControllerMode.Grounded, new(Vector3.Zero, 150, 0));
            var contact = new ControllerContact(SurfaceSupport.Supported, false, false, Vector3.UnitZ, .6f, action == 2);
            var movement = new CharacterMovement(plan.Forward, plan.VelocityMod, Vector3.Zero, input.ChaseBip);
            var normal = Flag("empty") ? Vector3.Zero : Vector3.UnitZ;
            for (int i = 0; i < plan.Count; i++)
            {
                var row = steps[i];
                Vector3 measured = i == 0 ? new(.75f, Flag("cancel") ? -.75f : .25f, -2) : new(-1.5f, 2.25f, 4);
                bool refresh = plan.RefreshSupport(state.Mode, measured, normal);
                if (refresh) normal = contact.Normal;
                var result = state.Step(contact, movement, new(0, 0, 2), plan.InputVelocity(state.Mode, measured),
                    new(0, 0, -9.81f), plan.StepDelta, i == 0 ? request : null, cachedSupport: refresh ? null : true);
                state = result.State;
                int mask = flags | (plan.Still ? 0 : 8) | (result.Supported ? 256 : 0) |
                    (contact.CanJump ? 1024 : 0) | (state.Jumping ? 8192 : 0);
                var fall = row.GetProperty("fall");
                var expected = new JumpAirState(V(row.GetProperty("output")), fall[0].GetSingle(), fall[1].GetSingle());
                if (refresh != checks.Contains(i) || row.GetProperty("dt").GetSingle() != plan.StepDelta ||
                    V(row.GetProperty("velocityMod")) != plan.VelocityMod || V(row.GetProperty("forward")) != plan.Forward ||
                    (int)state.Mode != row.GetProperty("state").GetInt32() || mask != row.GetProperty("flags").GetInt32() ||
                    (result.JumpPendingAtIntegration ? 1 : 11) != row.GetProperty("pending").GetInt32() || state.Motion != expected)
                    throw new InvalidDataException($"Controller frame step {i}: {test}, managed {plan}, {result}");
                check(adjusted ? "106591C yaw integration inputs" : "106591C controller integration inputs",
                    Vector3.Distance(state.Motion.Velocity, expected.Velocity), 0, 0);
            }
        }
    }

    private static void SupportCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        var jump = CharacterJump.FromMovementMessage(64, true, false);
        var movement = new CharacterMovement(Vector3.UnitY, new(1, -3, 0), Vector3.Zero);
        foreach (var test in cases.EnumerateArray())
        {
            int Word(string key) => test.GetProperty(key).GetInt32();
            bool Flag(string key) => test.GetProperty(key).GetBoolean();
            var mode = (ControllerMode)Word("mode");
            var velocity = V(test.GetProperty("velocity"));
            var contact = new ControllerContact((SurfaceSupport)Word("surface"), Flag("potential"), Flag("veto"),
                V(test.GetProperty("normal")), .6f, Flag("canJump"));
            var start = new ControllerState(mode, new(velocity, 150, 0), Flag("jumping"),
                mode == ControllerMode.Jumping ? jump : null);
            int casts = 0;
            var result = start.Step(contact, movement, new(0, 0, 2), velocity, new(0, 0, -9.81f), 1f/30,
                Flag("requested") ? jump : null, (_, _) => { casts++; return null; });
            int Mask(bool supported, bool jumping) => (supported ? 0x100 : 0) | (jumping ? 0x2000 : 0) |
                (contact.Potential ? 0x200 : 0) | (contact.CanJump ? 0x400 : 0);
            int before = Mask(result.BeforeDispatch.Supported, result.BeforeDispatch.Jumping);
            int after = Mask(result.Supported, result.State.Jumping) | (result.Hit ? 128 : 0) |
                (result.AllowJumpNoContact ? 16 : 0);
            var fall = test.GetProperty("fall");
            var expected = new JumpAirState(V(test.GetProperty("output")), fall[0].GetSingle(), fall[1].GetSingle());
            if (before != Word("before") || after != Word("after") || (int)result.State.Mode != Word("state") ||
                casts != Word("casts") || (result.JumpPendingAtIntegration ? 1 : 11) != Word("atIntegrate") ||
                result.State.Motion != expected || result.State.Launch != (Word("state") == 1 ? jump : null))
                throw new InvalidDataException($"Controller substep: {test}, managed {result}");
            check("1065827 support decision", before, Word("before"), 0);
            check("10658DB controller dispatch", after, Word("after"), 0);
        }
    }

    private static void GroundCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        foreach (var test in cases.EnumerateArray())
        {
            bool Flag(string key) => test.GetProperty(key).GetBoolean();
            Vector3 Vec(string key) => V(test.GetProperty(key));
            int flags = test.GetProperty("flags").GetInt32();
            var movement = new CharacterMovement(Vec("forward"), Vec("velocityMod"), Vec("surface"),
                (flags & 0x800) != 0, (flags & 0x1000) != 0);
            var anchor = test.GetProperty("anchor");
            var ground = new GroundInput(Vec("position"), Vec("velocity"), Vec("normal"), Flag("support"),
                Flag("canJump"), .6f, 99, Vec("initial"), test.GetProperty("carry").GetSingle(),
                anchor.ValueKind == JsonValueKind.Null ? null : V(anchor));
            var casts = test.GetProperty("casts");
            int count = 0;
            float? Cast(Vector3 from, Vector3 to)
            {
                if (count >= casts.GetArrayLength() || V(casts[count][0]) != from || V(casts[count][1]) != to)
                    throw new InvalidDataException($"Unsupported cast: {test}, managed {from} -> {to}");
                count++;
                return test.GetProperty("hit").Deserialize<float?>();
            }
            var result = movement.StepGround(ground, Vec("gravity"), test.GetProperty("dt").GetSingle(),
                Flag("requested"), Cast, Flag("enabled"), gravityFactor: .875f,
                acrobatics: test.GetProperty("acrobatics").GetSingle());
            var transition = (test.GetProperty("state").GetInt32(), test.GetProperty("pending").GetInt32()) switch
            {
                (0, 11) => GroundTransition.Grounded,
                (0, 1) => GroundTransition.JumpPending,
                (1, 11) => GroundTransition.Jumping,
                (2, 11) => GroundTransition.Falling,
                _ => throw new InvalidDataException("Unexpected OnGround transition.")
            };
            var fall = test.GetProperty("fall");
            var expected = new GroundResult(transition, new(Vec("output"), fall[0].GetSingle(), fall[1].GetSingle()),
                Vec("retained"), Flag("recovery") ? ground.RecoveryPosition : null, Flag("allow"));
            if (count != casts.GetArrayLength() || result != expected)
                throw new InvalidDataException($"OnGround update: {test}, managed {result}");
            check(ground.Supported ? "10C82D0 supported movement" : "10C8320 unsupported movement",
                Vector3.Distance(result.Motion.Velocity, expected.Motion.Velocity), 0, 0);
        }
    }

    private static JsonElement GetProperty(this Dictionary<string, JsonElement> groups, string key) => groups[key];

    public static int Run()
    {
        // JsonDocument.Parse(Stream) doubles a single contiguous buffer
        // and overflows past 1 GiB. Keep a separate document per group.
        using var vectors = Console.OpenStandardInput();
        var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(vectors)
            ?? throw new InvalidDataException("Expected native comparison groups.");
        Dictionary<string, (int Count, double Peak)> stats = [];
        void Check(string name, double value, double expected, double period = 0)
        {
            var (count, peak) = stats.GetValueOrDefault(name);
            double error = Math.Abs(value - expected);
            if (period > 0) error = Math.Min(error, Math.Abs(error - period));
            if (!double.IsFinite(error)) throw new InvalidDataException(name);
            stats[name] = (count + 1, Math.Max(error, peak));
        }
        LookCases(data.GetProperty("look"), Check);
        GroundCases(data.GetProperty("ground"), Check);
        SupportCases(data.GetProperty("support"), Check);
        ControllerFrames(data.GetProperty("controllerFrames"), Check);
        SimplexCases(data.GetProperty("simplex"), Check);
        ManifoldCases(data.GetProperty("manifold"), Check);
        StepCases(data.GetProperty("steps"), Check);
        TiltCases(data.GetProperty("tilt"), Check);
        IntegrationCases(data.GetProperty("integration"), Check);
        CornerCases(data.GetProperty("corners"), Check);
        CornerCases(data.GetProperty("rotating"), Check);
        ManifoldCases(data.GetProperty("stairs"), Check);
        CornerCases(data.GetProperty("quadruped"), Check);
        RotationCases(data.GetProperty("rotation"), Check);
        DistantCases(data.GetProperty("distant"), Check);
        DistantCases(data.GetProperty("distantFilters"), Check);
        DistantCases(data.GetProperty("distantSweep"), Check);
        TerrainCases(data.GetProperty("terrain"), Check);
        ControllerFrames(data.GetProperty("yawFrames"), Check);
        StrideCases(data.GetProperty("stride"), Check);
        StrideCases(data.GetProperty("attachedStride"), Check);
        StrideCases(data.GetProperty("solidStride"), Check);
        StrideCases(data.GetProperty("coreStride"), Check);
        LinearCastCases(data.GetProperty("sphereBoxes"), Check);
        CornerCases(data.GetProperty("solidCorners"), Check);
        CornerCases(data.GetProperty("negativeCasts"), Check);
        CornerCases(data.GetProperty("capsuleCorners"), Check);
        CollectorCases(data.GetProperty("collectorHistory"), Check);
        TriangleRayCases(data.GetProperty("triangleRays"), Check);
        TrianglePointCases(data.GetProperty("trianglePoints"), Check);
        CapsuleTriangleCases(data.GetProperty("capsuleTriangles"), Check);
        LinearCastCases(data.GetProperty("triangleCasts"), Check);
        CapsuleTriangleCases(data.GetProperty("triangleWeld"), Check);
        LinearCastCases(data.GetProperty("weldCasts"), Check);
        CornerCases(data.GetProperty("triangleCorners"), Check);
        CornerCases(data.GetProperty("densePoints"), Check);
        LinearCastCases(data.GetProperty("capsulePairs"), Check);
        LinearCastCases(data.GetProperty("sphereCapsules"), Check);
        CapsuleBoxSeeds(data.GetProperty("capsuleBoxSeeds"), Check);
        CapsuleBoxContacts(data.GetProperty("capsuleBoxContacts"), Check);
        CapsuleBoxContacts(data.GetProperty("tetrahedra"), Check);
        LinearCastCases(data.GetProperty("capsuleBoxCasts"), Check);
        LinearCastCases(data.GetProperty("coreCasts"), Check);
        LinearCastCases(data.GetProperty("staticCasts"), Check);
        CastBoundaries(data.GetProperty("castBoundaries"), Check);
        StrideCases(data.GetProperty("jumpStride"), Check);
        AirActions(data.GetProperty("airActions"), Check);
        StrideCases(data.GetProperty("actorStride"), Check);
        StrideCases(data.GetProperty("impulseStride"), Check);
        FinishCases(data.GetProperty("finish"), Check);
        foreach (var test in data.GetProperty("flight").EnumerateArray())
        {
            static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
            var start = new JumpAirState(V(test.GetProperty("velocity")), test.GetProperty("peak").GetSingle(),
                test.GetProperty("elapsed").GetSingle());
            var position = V(test.GetProperty("position"));
            bool support = test.GetProperty("support").GetBoolean();
            var steering = test.GetProperty("steering");
            CharacterMovement airMovement = default;
            float acrobatics = 0;
            if (steering.ValueKind != JsonValueKind.Null)
            {
                int flags = steering.GetProperty("flags").GetInt32();
                airMovement = new(V(steering.GetProperty("forward")), V(steering.GetProperty("velocityMod")),
                    V(steering.GetProperty("surface")), (flags & 0x800) != 0, (flags & 0x1000) != 0);
                acrobatics = steering.GetProperty("acrobatics").GetSingle();
            }
            var result = start.Step(position, V(test.GetProperty("gravity")), test.GetProperty("factor").GetSingle(),
                test.GetProperty("dt").GetSingle(), support, test.GetProperty("pending").GetBoolean(), airMovement, acrobatics);
            var fall = test.GetProperty("fall");
            var anchor = test.GetProperty("recovery");
            var expected = new JumpAirResult(new(V(test.GetProperty("output")), fall[0].GetSingle(), fall[1].GetSingle()),
                test.GetProperty("state").GetInt32() switch
                {
                    2 => JumpAirTransition.Airborne,
                    0 => support ? JumpAirTransition.Supported : JumpAirTransition.Recovered,
                    _ => throw new InvalidDataException("Unexpected in-air transition.")
                }, anchor.ValueKind == JsonValueKind.Null ? null : V(anchor));
            if (result != expected || start.FallDistance(position.Z) != test.GetProperty("distance").GetSingle())
                throw new InvalidDataException($"In-air update: {test}, managed {result}");
            Check(acrobatics > 0 ? "11033F0 air steering" : "10C7D20 support and recovery",
                Vector3.Distance(result.State.Velocity, expected.State.Velocity), 0);
        }
        foreach (var test in data.GetProperty("jumpActions").EnumerateArray())
        {
            var target = test.GetProperty("target").GetString() switch
            {
                "player" => JumpActionTarget.SelfPlayer,
                "mount" => JumpActionTarget.OtherMount,
                "npc" or "nonMountPartner" or "selfMount" => JumpActionTarget.SelfNpc,
                _ => throw new InvalidDataException("Unknown jump action target.")
            };
            bool Flag(string key) => test.GetProperty(key).GetBoolean();
            var request = CharacterJump.FromAction(target, test.GetProperty("scale").GetInt32() * .01f,
                Flag("swim"), Flag("accepted"), Flag("graph"), Flag("blocked"));
            float? stored = test.GetProperty("stored").Deserialize<float?>();
            if (request?.HavokHeight != stored)
                throw new InvalidDataException($"Jump action: {test}, managed {request}");
            Check("675110 direct jump action", request?.HavokHeight ?? 0, stored ?? 0);
        }
        foreach (var test in data.GetProperty("launches").EnumerateArray())
        {
            static Vector3 V(JsonElement v, int k = 0) => new(v[k].GetSingle(), v[k+1].GetSingle(), v[k+2].GetSingle());
            bool Flag(string key) => test.TryGetProperty(key, out var value) && value.GetBoolean();
            string path = test.GetProperty("path").GetString()!;
            float scale = test.GetProperty("scale").GetInt32() * .01f;
            if (test.TryGetProperty("npc", out var npc))
                scale *= test.GetProperty("race").GetSingle() * npc.GetSingle();
            var request = path == "message"
                ? CharacterJump.FromMovementMessage(test.GetProperty("height").GetSingle(),
                    !test.TryGetProperty("accepted", out var accepted) || accepted.GetBoolean(), Flag("flag"))
                : CharacterJump.FromAnimation(scale, path == "swim", Flag("flag"), Flag("interaction"));
            float? stored = test.GetProperty("stored").Deserialize<float?>();
            if (request?.HavokHeight != stored)
                throw new InvalidDataException($"Controller request: {test}, managed {request}");
            Check("10645E0 jump request", request?.HavokHeight ?? 0, stored ?? 0);
            if (!test.TryGetProperty("output", out var output)) continue;
            float z = test.GetProperty("z").GetSingle(), factor = test.GetProperty("factor").GetSingle();
            var gravity = V(test.GetProperty("gravity"));
            var incident = V(test.GetProperty("velocity"));
            if (request!.Value.LaunchFromGround(false, z, incident, gravity, factor) != null)
                throw new InvalidDataException("Launched without canJump.");
            var launch = request.Value.LaunchFromGround(true, z, incident, gravity, factor,
                test.GetProperty("elapsed").GetSingle())!.Value;
            if (launch != new JumpAirState(V(output), test.GetProperty("fall").GetSingle(), test.GetProperty("launchTime").GetSingle()))
                throw new InvalidDataException($"Controller launch: {test}, managed {launch}");
            Check("10C8030 jump velocity", Vector3.Distance(launch.Velocity, V(output)), 0);
            Check("10C819E fall start", launch.FallStartZ, test.GetProperty("fall").GetSingle());
            var air = launch;
            foreach (var row in test.GetProperty("air").EnumerateArray())
            {
                air = air.StepWithoutSupport(row[0].GetSingle(), gravity, factor, test.GetProperty("dt").GetSingle());
                if (air != new JumpAirState(V(row, 1), row[4].GetSingle(), row[5].GetSingle()))
                    throw new InvalidDataException($"In-air step {row}: {test}, managed {air}");
                Check("10C7CC0 airborne velocity", Vector3.Distance(air.Velocity, V(row, 1)), 0);
            }
        }
        Expressions(data.GetProperty("expressions"), Check);
        Machines(data.GetProperty("machines"), Check);
        static SyncPoint[] Points(JsonElement points) => points.EnumerateArray()
            .Select(p => new SyncPoint(p[0].ToString(), p[1].GetDouble())).ToArray();
        var rig = new Skeleton { Name = "clock", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        Graphs(data.GetProperty("activeDeadlines"), rig, Check);
        Graphs(data.GetProperty("interruptedReturns"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("syncPaths"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("sharedLadders"), rig, Check, "shared ladders");
        NativeTreeComparison.Run(data.GetProperty("splitAttacks"), rig, Check, "split attacks");
        NativeTreeComparison.Run(data.GetProperty("movingAttacks"), rig, Check, "moving attacks");
        NativeTreeComparison.Run(data.GetProperty("switchPaths"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("selectorSwitches"), rig, Check, "selector switches");
        NativeTreeComparison.Run(data.GetProperty("maskedPaths"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("cyclicTrees"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("jumpTrees"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("switchTrees"), rig, Check);
        Graphs(data.GetProperty("switchMachines"), rig, Check);
        Graphs(data.GetProperty("commonChildren"), rig, Check);
        Graphs(data.GetProperty("switchTurns"), rig, Check);
        Graphs(data.GetProperty("clipReturns"), rig, Check);
        Graphs(data.GetProperty("repeatedMachines"), rig, Check);
        Graphs(data.GetProperty("machineHands"), rig, Check);
        Graphs(data.GetProperty("switchDirect"), rig, Check);
        Graphs(data.GetProperty("switchOverlays"), rig, Check);
        Graphs(data.GetProperty("blendOverlays"), rig, Check);
        Graphs(data.GetProperty("splitMachines"), rig, Check);
        Graphs(data.GetProperty("unwrapMachines"), rig, Check);
        Graphs(data.GetProperty("directionMachines"), rig, Check);
        Graphs(data.GetProperty("blendLatches"), rig, Check);
        Graphs(data.GetProperty("sharedOverlays"), rig, Check);
        Graphs(data.GetProperty("machineReentry"), rig, Check);
        Graphs(data.GetProperty("transferredArms"), rig, Check);
        Graphs(data.GetProperty("graphs"), rig, Check);
        Graphs(data.GetProperty("machineNotifications"), rig, Check);
        Graphs(data.GetProperty("machineTrees"), rig, Check);
        Graphs(data.GetProperty("machineModifiers"), rig, Check);
        Graphs(data.GetProperty("generatedLatches"), rig, Check);
        Graphs(data.GetProperty("modifierPayloads"), rig, Check);
        Graphs(data.GetProperty("machineBranches"), rig, Check);
        Graphs(data.GetProperty("machineEnables"), rig, Check);
        Graphs(data.GetProperty("machineContainers"), rig, Check);
        Graphs(data.GetProperty("machineSignals"), rig, Check);
        Graphs(data.GetProperty("boundCounters"), rig, Check);
        Graphs(data.GetProperty("machineEdges"), rig, Check);
        SpeedDataFile VerifySpeed(JsonElement table, string metric)
        {
            var file = SpeedDataFile.Parse(table.GetProperty("cache").GetBytesFromBase64());
            foreach (var row in table.GetProperty("rows").EnumerateArray())
            {
                float actual = file.Blocks[row[0].GetInt32()].Sample(row[1].GetInt32(),
                    BitConverter.Int32BitsToSingle(row[2].GetInt32()), BitConverter.Int32BitsToSingle(row[3].GetInt32()));
                Check(metric, BitConverter.SingleToInt32Bits(actual), row[4].GetInt32());
            }
            return file;
        }
        var speed = data.GetProperty("speed");
        Graphs(speed.GetProperty("graphs"), rig, Check, VerifySpeed(speed, "63823 speed query").Blocks.Single());
        Graphs(data.GetProperty("machineDamping"), rig, Check);
        Graphs(data.GetProperty("machineTwists"), rig, Check);
        Graphs(data.GetProperty("machineTurns"), rig, Check);
        foreach (var test in data.GetProperty("turns").EnumerateArray())
        {
            static Vector3 Axis(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
            var turn = new CharacterTurn();
            var character = Read(test.GetProperty("pivot"));
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                if (row[0].GetBoolean()) turn.Activate();
                turn.Update(row[1].GetSingle(), test.GetProperty("rate").GetSingle(), row[2].GetSingle());
                if (turn.Pending != row[3].GetSingle()) throw new InvalidDataException($"Turn angle: {row}");
                Check("B172B0 turn angle", turn.Pending, row[3].GetSingle());
                if (row[5].ValueKind == JsonValueKind.Null) continue;
                var world = turn.Generate(character, Read(row[4]), Axis(test.GetProperty("axis")), Axis(test.GetProperty("up")));
                var expected = Read(row[5]);
                if (turn.Pending != 0 || expected.Scale != world.Scale) throw new InvalidDataException($"Turn scale: {row}");
                Check("B29250 turn position", Vector3.Distance(world.Translation, expected.Translation), 0);
                Check("B29250 turn rotation", (world.Rotation - expected.Rotation).Length(), 0);
            }
        }
        Graphs(data.GetProperty("machineLook"), rig, Check);
        Matching(data.GetProperty("matching"), Check);
        Recovery(data.GetProperty("recoveries"), Check);
        Drives(data.GetProperty("drives"), Check);
        Drives(data.GetProperty("driveTransitions"), Check);
        Drives(data.GetProperty("controlBlenders"), Check);
        Graphs(data.GetProperty("sharedDrives"), rig, Check);
        Graphs(data.GetProperty("machineContacts"), rig, Check);
        Graphs(data.GetProperty("machineInterpolation"), rig, Check);
        Graphs(data.GetProperty("machineProperties"), rig, Check);
        Graphs(data.GetProperty("machineExpressions"), rig, Check);
        Graphs(data.GetProperty("machineOnce"), rig, Check);
        Graphs(data.GetProperty("nestedMachines"), rig, Check);
        Graphs(data.GetProperty("deepGlobals"), rig, Check);
        Graphs(data.GetProperty("guardedGlobals"), rig, Check);
        Graphs(data.GetProperty("competingGlobals"), rig, Check);
        Graphs(data.GetProperty("boundGlobals"), rig, Check);
        Graphs(data.GetProperty("nestedTargets"), rig, Check);
        Graphs(data.GetProperty("wrappedGlobals"), rig, Check);
        Graphs(data.GetProperty("parentEffects"), rig, Check);
        Graphs(data.GetProperty("eventlessGlobals"), rig, Check);
        Graphs(data.GetProperty("interruptGlobals"), rig, Check);
        Graphs(data.GetProperty("linkedEffects"), rig, Check);
        Graphs(data.GetProperty("stockGlobalFlags"), rig, Check);
        Blenders(data.GetProperty("blenders"), rig, Check);
        NativeTreeComparison.Run(data.GetProperty("trees"), rig, Check);
        NativeTreeComparison.Selectors(data.GetProperty("selectorBindings"), Check);
        NativeTreeComparison.Run(data.GetProperty("selectorTrees"), rig, Check);
        Graphs(data.GetProperty("selectorMachines"), rig, Check);
        MotionClip Clip(string name, double duration, SyncPoint[] points) => new(name, rig, new()
        {
            Duration = (float)duration, TrackCount = 1, FrameCount = 2,
            FrameDuration = (float)duration, Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, points: points);
        StateTags(data.GetProperty("stateTags"), c => Clip(c.m_name, 1, []), Check);
        foreach (var row in data.GetProperty("curves").EnumerateArray())
        {
            var fade = new Fade(1, Curve: (BlendCurve)row[0].GetInt32());
            Check("58448 curve", fade.Weight(row[1].GetDouble()), row[2].GetDouble());
        }
        foreach (var pair in data.GetProperty("pairs").EnumerateArray())
        {
            double b = pair.GetProperty("b").GetDouble();
            double a = pair.GetProperty("a").GetDouble();
            var pa = Points(pair.GetProperty("pa"));
            var pb = Points(pair.GetProperty("pb"));
            var map = new PhaseMap(a, pa, b, pb);
            foreach (var row in pair.GetProperty("rows").EnumerateArray())
            {
                double t = row.GetProperty("t").GetDouble();
                double target = map.At(t).Time;
                Check("60047 local", target - b * Math.Floor(target / b), row.GetProperty("mapped").GetDouble(), b);
                var parent = map.Parent(t, row.GetProperty("w").GetDouble());
                Check("60046 duration", parent.Duration, row.GetProperty("duration").GetDouble());
                Check("60046 local", parent.Local, row.GetProperty("local").GetDouble(), parent.Duration);
                var points = Points(row.GetProperty("points"));
                if (!points.Select(p => p.Name).SequenceEqual(map.Shared))
                    throw new InvalidDataException("Common marker IDs differ.");
                for (int i = 0; i < points.Length; i++)
                    Check("60046 points", parent.Points[i].Time, points[i].Time);
            }
            var player = new MotionPlayer(Clip("A", a, pa), a * .81);
            player.Transition(Clip("B", b, pb), new Fade(2, Timing.Markers));
            var clocks = pair.GetProperty("clocks");
            int step = 0;
            foreach (var expected in clocks.EnumerateArray())
            {
                var frame = player.Step(1d / 30);
                if ((++step == clocks.GetArrayLength()) != (player.ActiveTransitions == 0))
                    throw new InvalidDataException($"Sync completion at step {step} differs.");
                Check("composed clocks", frame.Clocks[^1].Local, expected[1].GetDouble(), b);
                if (frame.Clocks.Length == 2)
                    Check("composed clocks", frame.Clocks[0].Local, expected[0].GetDouble(), a);
            }
        }
        foreach (var end in data.GetProperty("ends").EnumerateArray())
        {
            double dt = 1d / end.GetProperty("hz").GetInt32();
            int steps = end.GetProperty("steps").GetInt32();
            var player = new MotionPlayer(Clip("A", 2, []));
            player.Transition(Clip("B", 1, []), new Fade(end.GetProperty("seconds").GetSingle()));
            for (int i = 1; i <= steps; i++)
            {
                player.Step(dt);
                Check("59955 done", player.ActiveTransitions == 0 ? 1 : 0, i == steps ? 1 : 0);
            }
        }
        static GeneratorPose Pose(JsonElement values, bool additive = false, ulong? mask = null)
        {
            var t = values.EnumerateArray().Select(Read).ToArray();
            return new(t[0], t[1], t[2..], additive, mask is ulong m && (m >> (t.Length-2) & 1) == 0 ?
                Enumerable.Range(0, t.Length-2).Select(i => (m >> i & 1) != 0).ToArray() : null);
        }
        void Compare(string path, GeneratorPose pose, JsonElement result)
        {
            var native = Pose(result.GetProperty("tracks"), result.GetProperty("additive").GetBoolean());
            if (native.Additive != pose.Additive) throw new InvalidDataException($"{path} additive flag");
            ulong valid = result.GetProperty("valid").GetUInt64();
            void Match(BoneTransform a, BoneTransform b, string track)
            {
                var error = Math.Max(Vector3.Distance(a.Translation, b.Translation),
                    Math.Max(Vector3.Distance(a.Scale, b.Scale),
                        Math.Min((a.Rotation - b.Rotation).Length(), (a.Rotation + b.Rotation).Length())));
                Check($"{path} {track}", error, 0);
            }
            Match(pose.World, native.World, "world");
            Match(pose.Extracted, native.Extracted, "motion");
            for (int i = 0; i < native.Local.Length; i++)
            {
                if (pose.Has(i) != ((valid & (1UL << i)) != 0))
                    throw new InvalidDataException($"{path} validity of bone {i}");
                if (pose.Has(i)) Match(pose.Local[i], native.Local[i], "pose");
            }
        }
        foreach (var row in data.GetProperty("boneSwitch").EnumerateArray())
        {
            var children = row.GetProperty("children").EnumerateArray()
                .Select(c => Pose(c.GetProperty("tracks"), mask: c.GetProperty("valid").GetUInt64())).ToArray();
            var layers = row.GetProperty("masks").EnumerateArray()
                .Select((m, i) => (children[i+1], m.Deserialize<float[]>())).ToArray();
            var actual = BoneSwitch.Generate(children[0], layers);
            var result = row.GetProperty("result");
            var expected = Pose(result.GetProperty("tracks"), result.GetProperty("additive").GetBoolean(),
                result.GetProperty("valid").GetUInt64());
            if (actual.World != expected.World || actual.Extracted != expected.Extracted ||
                actual.Additive != expected.Additive || (actual.Valid == null) != (expected.Valid == null) ||
                !actual.Local.SequenceEqual(expected.Local) || !(actual.Valid ?? []).SequenceEqual(expected.Valid ?? []))
                throw new InvalidDataException($"Bone switch output mismatch on {actual.Local.Length} bones.");
            Check("63118 switch tracks", actual.Local.Length, expected.Local.Length, 0);
        }
        foreach (var row in data.GetProperty("mappings").EnumerateArray())
        {
            var mapper = ReadMapper(row);
            var local = row.GetProperty("pose").EnumerateArray().Select(Read).ToArray();
            void Mapped(string name, JsonElement expected, BoneTransform[] actual)
            {
                if (actual.Length != expected.GetArrayLength()) throw new InvalidDataException(name);
                for (int i = 0; i < actual.Length; i++)
                {
                    var t = Read(expected[i]);
                    if (actual[i] != t) throw new InvalidDataException($"{name} bone {i}: {actual[i]} vs {t}");
                    Check(name, Vector3.Distance(actual[i].Translation, t.Translation), 0);
                }
            }
            Mapped("64104 source model", row.GetProperty("model"), mapper.SourceModel(local));
            Mapped("64072 mapped model", row.GetProperty("result"), mapper.Map(local));
            if (!row.TryGetProperty("activation", out var activation)) continue;
            foreach (var test in row.GetProperty("getUp").EnumerateArray())
            {
                static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
                var s = test.GetProperty("settings");
                var node = new hkbGetUpModifier
                {
                    m_groundNormal = new(V(s), s[3].GetSingle()), m_duration = s[4].GetSingle(),
                    m_alignWithGroundDuration = s[5].GetSingle(), m_rootBoneIndex = s[6].GetInt16(),
                    m_otherBoneIndex = s[7].GetInt16(), m_anotherBoneIndex = s[8].GetInt16()
                };
                var live = new Dictionary<int, Vector3>();
                for (int j = 0; j < 3; j++) live[s[6+j].GetInt32()] = V(test.GetProperty("points")[j]);
                var op = new GetUp(node, new(mapper, V(test.GetProperty("up")), new(live, new Dictionary<int, Vector3>())));
                var input = local;
                bool partial = test.TryGetProperty("mask", out var mask) && mask.ValueKind == JsonValueKind.Number;
                if (partial)
                {
                    input = local.ToArray();
                    Complete(input, test.GetProperty("reference"), mask);
                }
                var rows = test.GetProperty("rows");
                int index = 0;
                foreach (var f in test.GetProperty("frames").EnumerateArray())
                {
                    var expected = rows[index++];
                    if (f[0].GetBoolean()) op.Activate();
                    op.Update(f[1].GetSingle());
                    var world = Read(f[4]);
                    if (f[2].GetBoolean())
                    {
                        world = op.Generate(input, world, V(test.GetProperty("worldUp")), f[3].GetBoolean());
                        if (op.InitialAlignment.HasValue != (expected[3].ValueKind != JsonValueKind.Null))
                            throw new InvalidDataException("Get-up alignment lifetime.");
                        if (op.InitialAlignment is { } initial)
                        {
                            var native = Read(expected[3]);
                            if (initial != native) throw new InvalidDataException($"Get-up alignment {s}: {initial} vs {native}");
                            Check(partial ? "64167 sparse get-up" : "64167 get-up alignment", (native.Rotation-initial.Rotation).Length(), 0);
                        }
                    }
                    if (op.Elapsed != expected[0].GetSingle() || op.Pending != expected[1].GetSingle() ||
                        op.Initialize != (expected[2].GetInt32() != 0)) throw new InvalidDataException("Get-up timing.");
                    Check("59763 get-up timing", op.Elapsed, expected[0].GetSingle());
                    var output = Read(expected[4]);
                    if (output.Translation != world.Translation || output.Scale != world.Scale)
                        throw new InvalidDataException("Get-up position or scale.");
                    Check("59321 get-up tilt", (world.Rotation-output.Rotation).Length(), 0);
                }
            }
            var bones = activation.GetProperty("bones").Deserialize<short[]>()!;
            var matcher = new hkbPoseMatchingGenerator
            {
                m_worldFromModelRotation = Quaternion.Identity,
                m_rootBoneIndex = bones[0], m_otherBoneIndex = bones[1], m_anotherBoneIndex = bones[2]
            };
            bool sparse = activation.TryGetProperty("bindings", out var bindings) && bindings.ValueKind == JsonValueKind.Array;
            var sourceRig = new Skeleton { Name = "mapper", Bones = row.GetProperty("parents").EnumerateArray()
                .Select((p, i) => new Bone(i.ToString(), p.GetInt32(), sparse ? local[i] : BoneTransform.Identity)).ToArray() };
            List<MatchPoints> points = [];
            var starts = activation.TryGetProperty("starts", out var times) ? times.Deserialize<float[]>() : null;
            var groups = activation.TryGetProperty("groups", out var layout) ? layout.Deserialize<float[][]>() : null;
            List<MotionClip> motions = [];
            foreach (var first in activation.GetProperty("poses").EnumerateArray())
            {
                int id = motions.Count;
                var map = sparse ? bindings[id][0].Deserialize<short[]>()! :
                    Enumerable.Range(0, sourceRig.Count).Reverse().Select(i => (short)i).ToArray();
                motions.Add(new MotionClip("candidate", sourceRig, new()
                {
                    Duration = 1, FrameCount = 2, FrameDuration = 1, TrackCount = map.Length,
                    TrackToBone = map, Transforms = [.. map.Select(i => Read(first[i])),
                        .. Enumerable.Repeat(BoneTransform.Identity, map.Length)]
                }, loop: false, start: starts?[id] ?? 0, additive: sparse && bindings[id][1].GetBoolean(),
                    fillMissing: sparse && bindings[id][2].GetBoolean()));
            }
            int offset = 0;
            while (offset < motions.Count)
            {
                var weights = groups?[points.Count];
                bool direct = weights is not { Length: > 0 };
                var inputs = direct ? [(motions[offset], 1f)] : weights!.Select((w, j) => (motions[offset+j], w)).ToArray();
                if (sparse) Mapped("59575 sparse published", activation.GetProperty("published")[points.Count],
                    mapper.CandidateLocals(inputs));
                var mapped = direct ? mapper.Candidate(motions[offset]) : mapper.Candidate(inputs);
                offset += Math.Max(1, weights?.Length ?? 0);
                Mapped(sparse ? "59575 sparse mapped" : "59575 candidate pose", activation.GetProperty("mapped")[points.Count], mapped);
                points.Add(MatchPoints.Read(matcher, mapped.Select(t => t.Translation).ToArray()));
            }
            var search = new PoseMatcher(matcher, Vector3.UnitZ, points, points[0]);
            for (int i = 0; i < points.Count; i++)
            {
                var q = activation.GetProperty("keys")[i].Deserialize<float[]>()!;
                var key = new Quaternion(q[0], q[1], q[2], q[3]);
                if (key != search.Keys[i]) throw new InvalidDataException($"Generated key {i}: {key} vs {search.Keys[i]}");
                Check(sparse ? "59575 sparse key" : "59575 generated key", (key - search.Keys[i]).Length(), 0);
            }
        }
        foreach (var row in data.GetProperty("twists").EnumerateArray())
        {
            var parents = row.GetProperty("parents").Deserialize<int[]>()!;
            var skeleton = new Skeleton { Name = "twist", Bones = parents.Select((p, i) =>
                new Bone($"bone{i}", p, BoneTransform.Identity)).ToArray() };
            var a = row.GetProperty("axis");
            var op = new Twist(skeleton, new()
            {
                m_axisOfRotation = new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle(), 0),
                m_startBoneIndex = row.GetProperty("start").GetInt16(), m_endBoneIndex = row.GetProperty("end").GetInt16(),
                m_setAngleMethod = row.GetProperty("ramp").GetSByte(), m_rotationAxisCoordinates = row.GetProperty("local").GetSByte(),
                m_isAdditive = row.GetProperty("additive").GetInt32() != 0
            });
            if (!op.Chain.SequenceEqual(row.GetProperty("chain").Deserialize<int[]>()) ||
                !op.Ancestors.SequenceEqual(row.GetProperty("ancestors").Deserialize<int[]>()))
                throw new InvalidDataException($"Twist chain mismatch: {row}");
            Check("59914 twist chain", op.Chain.Length, row.GetProperty("chain").GetArrayLength());
            static Quaternion Rotation(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle(), v[3].GetSingle());
            var bones = row.GetProperty("rotations").EnumerateArray().Select(v =>
                BoneTransform.Identity with { Rotation = Rotation(v) }).ToArray();
            bool partial = row.TryGetProperty("mask", out var mask);
            if (partial)
            {
                bones = row.GetProperty("input").EnumerateArray().Select(Read).ToArray();
                if (!op.Chain.IsEmpty) Complete(bones, row.GetProperty("reference"), mask);
            }
            op.Apply(bones, row.GetProperty("degrees").GetSingle());
            if (partial)
                for (int i = 0; i < bones.Length; i++)
                {
                    var expected = Read(row.GetProperty("output")[i]);
                    if (expected.Translation != bones[i].Translation || expected.Scale != bones[i].Scale)
                        throw new InvalidDataException($"Sparse twist bone {i}.");
                    Check("60075 sparse twist", (bones[i].Rotation - expected.Rotation).Length(), 0);
                }
            int j = 0;
            foreach (int i in op.Chain)
                Check("60075 twist rotation", (bones[i].Rotation - Rotation(row.GetProperty("result")[j++])).Length(), 0);
        }
        foreach (var row in data.GetProperty("clips").EnumerateArray())
        {
            var mapping = row.GetProperty("mapping").Deserialize<short[]>()!;
            bool sparse = row.TryGetProperty("reference", out var rest);
            var reference = sparse ? rest.EnumerateArray().Select(Read) : Enumerable.Repeat(BoneTransform.Identity, mapping.Length);
            var skeleton = new Skeleton { Name = "bound", Bones = reference.Select((t, i) =>
                new Bone($"bone{i}", i - 1, t)).ToArray() };
            var clip = new MotionClip("bound", skeleton, new()
            {
                Duration = 1, TrackCount = mapping.Length, FrameCount = 5,
                TrackToBone = sparse && row.GetProperty("implicit").GetBoolean() ? [] : mapping,
                FrameDuration = .25f, Transforms = row.GetProperty("keys").EnumerateArray().Select(Read).ToArray()
            }, loop: false, fillMissing: sparse && row.GetProperty("fill").GetBoolean(),
                additive: sparse && row.GetProperty("additive").GetBoolean());
            if (row.TryGetProperty("pairs", out var pairs))
                clip = clip.WithMirror(new(skeleton, new() { m_mirrorAxis = Vector4.UnitX,
                    m_bonePairMap = pairs.Deserialize<short[]>()! }));
            var generated = clip.Generate(row.GetProperty("time").GetSingle(), Read(row.GetProperty("world")),
                Read(row.GetProperty("delta")), row.GetProperty("scale").GetSingle());
            var result = row.GetProperty("result");
            Compare(sparse ? "59257 partial interleaved" : "59257", generated, result);
            if (sparse)
                for (int i = 0; i < skeleton.Count; i++)
                    if (generated.Has(i) && generated.Local[i] != Read(result.GetProperty("tracks")[i+2]))
                        throw new InvalidDataException($"Partial interleaved bone {i}: {generated.Local[i]} vs {result.GetProperty("tracks")[i+2]}");
        }
        foreach (var row in data.GetProperty("caches").EnumerateArray())
        {
            var times = row.GetProperty("times").Deserialize<float[]>()!;
            bool origin = row.GetProperty("implicit").GetBoolean();
            var sampler = new CacheSampler(new RootMotion
            {
                Translations = row.GetProperty("points").Deserialize<float[][]>()!.Select((p, i) =>
                    new TranslationKey(times[i], new(p[0], p[1], p[2]))).ToArray(),
                Rotations = row.GetProperty("rotations").Deserialize<float[][]>()!.Select((q, i) =>
                    new RotationKey(times[i], new(q[1], q[2], q[3], q[0]))).ToArray()
            }, origin, origin);
            foreach (var values in row.GetProperty("samples").EnumerateArray())
            {
                float[] a = values.Deserialize<float[]>()!;
                Check("32578 cache XYZ", Vector3.Distance(sampler.Translation(a[0]), new(a[1], a[2], a[3])), 0);
                Check("32579 cache WXYZ", (sampler.Rotation(a[0]) - new Quaternion(a[5], a[6], a[7], a[4])).Length(), 0);
            }
        }
        foreach (var row in data.GetProperty("annotations").EnumerateArray())
        {
            var g = new hkbClipGenerator
            {
                m_cropStartAmountLocalTime = row.GetProperty("head").GetSingle(),
                m_cropEndAmountLocalTime = row.GetProperty("tail").GetSingle(),
                m_enforcedDuration = row.TryGetProperty("enforced", out var enforced) ? enforced.GetSingle() : 0,
                m_flags = row.GetProperty("flags").GetSByte(),
                m_triggers = new() { m_triggers = row.GetProperty("clips").EnumerateArray().Select(c =>
                    new hkbClipTrigger { m_localTime = c[0].GetSingle(), m_event = new() { m_id = c[1].GetInt32() },
                        m_relativeToEndOfClip = c[2].GetInt32() != 0, m_acyclic = c[3].GetInt32() != 0 }).ToArray() }
            };
            float duration = g.m_enforcedDuration > 0 ? g.m_enforcedDuration : 1 - (g.m_cropStartAmountLocalTime + g.m_cropEndAmountLocalTime);
            var merged = ClipTriggers.Resolve(g, 1, row.GetProperty("annotations").EnumerateArray()
                .Select(a => (a[0].GetSingle(), a[1].GetInt32())));
            var expected = row.GetProperty("merged").EnumerateArray().Select(t =>
            {
                bool once = t[3].GetInt32() != 0;
                float local = t[0].GetSingle();
                if (!once) local = Math.Clamp(local + (t[2].GetInt32() == 0 ? 0 : duration), 0, duration);
                return new ClipTrigger(t[1].GetInt32(), local, once, t[4].GetInt32() != 0);
            });
            Check("59252 trigger order", merged.SequenceEqual(expected) ? 1 : 0, 1);
            var clip = new MotionClip("annotations", rig, Clip("test", 1, []).Animation, row.GetProperty("loop").GetBoolean(),
                row.GetProperty("start").GetSingle(), row.GetProperty("rate").GetSingle(),
                cues: merged.Select(c => new Cue(c.EventId.ToString(), c.Time, c.Acyclic)), enforcedDuration: g.m_enforcedDuration)
                .WithCrop(g.m_cropStartAmountLocalTime, g.m_cropEndAmountLocalTime);
            var clock = new ClipClock(clip);
            foreach (var step in row.GetProperty("steps").EnumerateArray())
            {
                List<Crossing> events = [];
                clock.Advance(.125f, (float)clip.Rate, events);
                Check("59253 annotation clock", clock.Local == step[0].GetSingle() &&
                    clock.Finished == (step[1].GetInt32() != 0) ? 1 : 0, 1);
                Check("59253 annotation queue", events.Select(e => e.Event).SequenceEqual(
                    step[2].EnumerateArray().Select(e => e.ToString())) ? 1 : 0, 1);
            }
        }
        var mirror = new BoneMirror(rig, new() { m_mirrorAxis = Vector4.UnitX, m_bonePairMap = [] });
        foreach (var row in data.GetProperty("clocks").EnumerateArray())
        {
            var cues = row.GetProperty("cues").EnumerateArray().Select((c, i) =>
                new Cue(i.ToString(), c[0].GetSingle(), c[1].GetInt32() != 0)).Where(c => c.Name != "6");
            var duration = row.GetProperty("duration").GetSingle();
            var samples = row.GetProperty("reference").Deserialize<float[][]>();
            float start = row.GetProperty("start").GetSingle();
            var clip = new MotionClip("native", rig, Clip("test", duration, []).Animation,
                row.GetProperty("loop").GetInt32() == 1, Math.Max(0, start),
                row.GetProperty("rate").GetSingle(), cues: cues, reference: samples == null ? null :
                    new AnimatedReference(duration, Vector3.UnitZ, samples.Select(v => new Vector4(v[0], v[1], v[2], v[3]))),
                enforcedDuration: row.TryGetProperty("enforced", out var enforced) ? enforced.GetSingle() : 0);
            int flags = row.TryGetProperty("flags", out var flag) ? flag.GetInt32() : 0;
            if ((flags & 4) != 0) clip = clip.WithMirror(mirror);
            if (row.TryGetProperty("crop", out var trim)) clip = clip.WithCrop(trim[0].GetSingle(), trim[1].GetSingle(), start);
            if ((flags & 33) != 0) clip = clip.WithExtraction((flags & 32) != 0 ? ExtractionMode.Ignore : ExtractionMode.ContinueAtEnd);
            if (row.GetProperty("loop").GetInt32() == 3)
                clip = clip.WithPingPong((flags & 2) != 0 ? PingPongMode.OneLeg : PingPongMode.RoundTrip);
            bool controlled = row.TryGetProperty("fractions", out var fractions) && fractions.ValueKind == JsonValueKind.Array;
            var clock = new ClipClock(clip, controlled ? clip.CropStart + clip.PlayDuration * ((float)clip.Start / duration) : null);
            if (row.TryGetProperty("initial", out var initial))
                Check("59279 activation time", clock.Local == initial.GetSingle() ? 1 : 0, 1);
            int i = 0;
            foreach (var dt in row.GetProperty("steps").EnumerateArray())
            {
                List<Crossing> events = [];
                if (controlled) clock.SetFraction(fractions[i].GetSingle(), events, row.GetProperty("scale").GetSingle());
                else clock.Advance(dt.GetSingle(), (float)clip.Rate, events, row.GetProperty("scale").GetSingle());
                var native = row.GetProperty("result")[i++];
                if (clip.PingPong != PingPongMode.Off)
                    Check("59253 ping-pong clock", clock.Local == native[0].GetSingle() && clock.Returning == (native[5].GetInt32() != 0) ? 1 : 0, 1);
                else if (clip.EnforcedDuration > 0)
                    Check("59253 enforced clock", clock.Local == native[0].GetSingle() ? 1 : 0, 1);
                else if (clip.Cropped)
                    Check("59253 trimmed clock", clock.Local == native[0].GetSingle() ? 1 : 0, 1);
                Check(controlled ? "59253 controlled" : "59253 time", clock.Local, native[0].GetSingle());
                Check("59253 elapsed", clock.Elapsed, native[1].GetSingle());
                Check("59253 finished", clock.Finished ? 1 : 0, native[2].GetInt32());
                Check("59253 queued", events.Select(e => e.Event).SequenceEqual(
                    native[3].EnumerateArray().Select(e => e.ToString())) ? 1 : 0, 1);
                var delta = Read(native[4]);
                if (clip.Mirrored) Check("59274 reflected motion", delta == clock.Extracted ? 1 : 0, 1);
                Check("59274 extracted XYZ", Vector3.Distance(delta.Translation, clock.Extracted.Translation), 0);
                Check("59274 extracted quaternion", (delta.Rotation - clock.Extracted.Rotation).Length(), 0);
                if ((flags & 33) != 0)
                    Check("59274 flagged motion", Vector3.Distance(delta.Translation, clock.Extracted.Translation), 0);
            }
        }
        foreach (var run in data.GetProperty("reentries").EnumerateArray())
        {
            var clip = new MotionClip("self", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 5, FrameDuration = .25f,
                Transforms = run.GetProperty("keys").EnumerateArray().Select(Read).ToArray()
            }, run.GetProperty("loop").GetInt32() == 1, run.GetProperty("start").GetSingle(),
                run.GetProperty("rate").GetSingle());
            if (run.GetProperty("loop").GetInt32() == 3) clip = clip.WithPingPong(PingPongMode.RoundTrip);
            if (run.TryGetProperty("crop", out var trim)) clip = clip.WithCrop(trim[0].GetSingle(), trim[1].GetSingle());
            var clock = new ClipClock(clip, run.GetProperty("at").GetSingle());
            var player = new MotionPlayer(clip, clock.Local, nativeClocks: true);
            var modes = run.GetProperty("modes");
            float dt = run.GetProperty("dt").GetSingle();
            int i = 0;
            foreach (var row in run.GetProperty("rows").EnumerateArray())
            {
                if (i < modes.GetArrayLength())
                {
                    var mode = (Reentry)modes[i][0].GetInt32();
                    float seconds = modes[i][1].GetSingle();
                    clock.Reenter(mode, seconds);
                    player.Transition(clip, new(seconds, Reentry: mode));
                }
                i++;
                clock.Advance(dt, (float)clip.Rate, []);
                var frame = player.Step(dt);
                Check("59490 time", frame.Clocks.Single().Local, row.GetProperty("local").GetSingle());
                Check("59490 elapsed", clock.Elapsed, row.GetProperty("elapsed").GetSingle());
                var echoes = row.GetProperty("echoes");
                if (echoes.GetArrayLength() != clock.Echoes.Count) throw new InvalidDataException("Echo count");
                for (int j = 0; j < echoes.GetArrayLength(); j++)
                {
                    Check("AE9230 offset", clock.Echoes[j].Offset, echoes[j][0].GetSingle());
                    Check("AE9230 weight", clock.Echoes[j].Weight, echoes[j][1].GetSingle());
                    Check("AE9230 slope", clock.Echoes[j].Slope, echoes[j][2].GetSingle());
                }
                Compare("59278 echo", new(frame.WorldFromIdentity!.Value, frame.Extracted!.Value, frame.Local),
                    row.GetProperty("pose"));
            }
        }
        foreach (var row in data.GetProperty("collections").EnumerateArray())
        {
            int flags = row.GetProperty("flags").GetInt32(), i = 0;
            var rows = row.GetProperty("rows");
            foreach (var c in row.GetProperty("children").EnumerateArray())
            {
                var entry = AnimationMovement.Collect(new(null, c[0].GetSingle(), c[1].GetSingle(), 1, c[4].GetInt32() != 0),
                    row.GetProperty("offset").GetSingle(), GeneratorBlend.Weight(c[2].GetSingle(), (flags & 4) != 0),
                    c[3].GetSingle(), (flags & 8) != 0);
                if (entry is not { } collected) continue;
                var e = collected.Motion;
                float[] a = rows[i++].Deserialize<float[]>()!;
                Check("65237 rate", e.Rate, a[0]);
                Check("65237 pose weight", collected.PoseWeight, a[1]);
                Check("65237 movement weight", e.Weight, a[2]);
                Check("65237 prediction", e.LocalTime, a[3]);
                Check("65237 mirror", e.Mirrored ? 1 : 0, a[4]);
            }
            if (i != rows.GetArrayLength()) throw new InvalidDataException("Playing entry count differs.");
        }
        foreach (var row in data.GetProperty("eventMasks").EnumerateArray())
        {
            var fade = new Fade(1, Events: (TransitionEvents)row[0].GetInt32());
            bool same = row[2].GetBoolean();
            var (from, to) = fade.EventMask((TransitionEvents)row[1].GetInt32(), same);
            Check("59491 event mask", to ? 0 : 1, row[3].GetInt32());
            if (!same) Check("59491 event mask", from ? 0 : 1, row[4].GetInt32());
        }
        foreach (var row in data.GetProperty("stacks").EnumerateArray())
        {
            var source = Clip("0", 2, []);
            var player = new MotionPlayer(source, nativeClocks: true);
            int i = 0;
            foreach (var layer in row.GetProperty("layers").EnumerateArray())
            {
                var root = layer[3].GetInt32() switch { 1 => RootSource.To, 4 => RootSource.From, _ => RootSource.Blend };
                if (row.GetProperty("shared").GetBoolean())
                {
                    var timing = layer[3].GetInt32() == 2 ? Timing.Markers : Timing.Independent;
                    player.Transition(source, new(.5, timing, Root: root));
                    continue;
                }
                var target = Clip((++i).ToString(), 2, []);
                player.Transition(target, new(1, Curve: (BlendCurve)layer[2].GetInt32(), Root: root), entry: .125*i);
                player.SetRate(target, 1 + .25*i);
                player.Step(.125);
            }
            var stack = player.Collect(_ => null, row.GetProperty("offset").GetSingle());
            var expected = row.GetProperty("rows");
            if (stack.Length != expected.GetArrayLength()) throw new InvalidDataException("Transition stack size.");
            for (int j = 0; j < stack.Length; j++)
            {
                var e = stack[j];
                Check("65237 stack rate", e.Motion.Rate, expected[j][0].GetSingle());
                Check("65237 stack pose", e.PoseWeight, expected[j][1].GetSingle());
                Check("65237 stack movement", e.Motion.Weight, expected[j][2].GetSingle());
                Check("65237 stack prediction", e.Motion.LocalTime, expected[j][3].GetSingle());
            }
        }
        var movement = data.GetProperty("movement");
        var curves = movement.GetProperty("curves").EnumerateArray().Select(c =>
        {
            var times = c.GetProperty("times").Deserialize<float[]>()!;
            var origin = c.GetProperty("origin").GetBoolean();
            return new CacheSampler(new RootMotion
            {
                Translations = c.GetProperty("xyz").Deserialize<float[][]>()!.Select((p, i) =>
                    new TranslationKey(times[i], new(p[0], p[1], p[2]))).ToArray(),
                Rotations = c.GetProperty("wxyz").Deserialize<float[][]>()!.Select((q, i) =>
                    new RotationKey(times[i], new(q[1], q[2], q[3], q[0]))).ToArray()
            }, origin, origin);
        }).ToArray();
        foreach (var row in movement.GetProperty("rows").EnumerateArray())
        {
            var entries = row.GetProperty("entries").EnumerateArray().Select(e =>
                new PlayingMotion(curves.ElementAtOrDefault(e[0].GetInt32()), e[1].GetSingle(),
                    e[2].GetSingle(), e[3].GetSingle(), e[4].GetInt32() != 0)).ToArray();
            var request = AnimationMovement.Request(entries, row.GetProperty("dt").GetSingle(),
                row.GetProperty("scale").GetSingle() * .01f);
            var a = row.GetProperty("result").Deserialize<float[]>()!;
            Check("32703 available", request.Available ? 1 : 0, a[0]);
            Check("32703 translation", Vector3.Distance(request.Translation, new(a[1], a[2], a[3])), 0);
            Check("32703 angles", Vector3.Distance(request.Angles, new(a[4], a[5], a[6])), 0);
        }
        var routes = data.GetProperty("arbiter");
        if (routes.GetArrayLength() != data.GetProperty("tweeners").GetArrayLength())
            throw new InvalidDataException("Missing routed tweener frames.");
        ArbiterCases(routes, Check);
        ArbiterCases(data.GetProperty("registry"), Check);
        SyncedCases(data.GetProperty("synced"), Check);
        SyncedCases(data.GetProperty("published"), Check);
        SyncedCases(data.GetProperty("managedActors"), Check);
        SyncedCases(data.GetProperty("embeddedActors"), Check);
        RagdollEventCases(data.GetProperty("ragdollEvents"), Check);
        RagdollManagerCases(data.GetProperty("ragdollManager"), Check);
        RagdollManagerCases(data.GetProperty("ragdollGates"), Check);
        RagdollManagerCases(data.GetProperty("ragdollFeet"), Check);
        RagdollCaptureCases(data.GetProperty("ragdollCapture"), Check);
        RagdollInsertionCases(data.GetProperty("ragdollInsertion"), Check);
        RagdollInsertionCases(data.GetProperty("ragdollAlignment"), Check);
        RagdollRegistrationCases(data.GetProperty("ragdollRegistration"), Check);
        WorldClockCases(data.GetProperty("worldClocks"), Check);
        WorldClockCases(data.GetProperty("rebasedClocks"), Check);
        ToiQueueCases(data.GetProperty("toiQueues"), Check);
        ToiResponseCases(data.GetProperty("toiResponses"), Check);
        ToiResponseCases(data.GetProperty("toiSeparating"), Check);
        FullToiCases(data.GetProperty("fullToi"), Check);
        FullToiCases(data.GetProperty("detachedToi"), Check);
        FullToiCases(data.GetProperty("socketToi"), Check);
        FullToiCases(data.GetProperty("mixedToi"), Check);
        FullToiCases(data.GetProperty("islandBudgets"), Check);
        SimpleToiCases(data.GetProperty("simpleToi"), Check);
        ToiLimitCases(data.GetProperty("toiLimits"), Check);
        ToiFrameCases(data.GetProperty("toiFrames"), Check);
        ToiFrameCases(data.GetProperty("memoryFrames"), Check);
        ToiPlaneCases(data.GetProperty("toiPlanes"), Check);
        ToiCastCases(data.GetProperty("toiCasts"), Check);
        ToiCastCases(data.GetProperty("toiFrozen"), Check);
        ClockedCastCases(data.GetProperty("clockedCasts"), Check);
        ClockedCastCases(data.GetProperty("fullCasts"), Check);
        ClockedCastCases(data.GetProperty("managedCasts"), Check);
        ClockedCastCases(data.GetProperty("constrainedCasts"), Check);
        ClockedCastCases(data.GetProperty("criticalCasts"), Check);
        ClockedCastCases(data.GetProperty("budgetCasts"), Check);
        ToiFrontierCases(data.GetProperty("toiFrontier"), Check);
        ToiFrontierCases(data.GetProperty("toiStreams"), Check);
        ToiCastCases(data.GetProperty("toiDiscovery"), Check);
        GskManifoldCases(data.GetProperty("gskManifolds"), Check);
        GskReductionCases(data.GetProperty("gskReduction"), Check);
        RagdollManagerCases(data.GetProperty("ragdollLive"), Check);
        RagdollManagerCases(data.GetProperty("poweredLive"), Check);
        RagdollManagerCases(data.GetProperty("motorLive"), Check);
        RagdollManagerCases(data.GetProperty("hingeLive"), Check);
        DriveRouteCases(data.GetProperty("driveRoutes"), Check);
        MotorCases(data.GetProperty("motors"), Check);
        HingeCases(data.GetProperty("hinges"), Check);
        KeyframeVelocityCases(data.GetProperty("keyframeVelocities"), Check);
        HardDriveCases(data.GetProperty("hardDrive"), Check);
        HardDriveCases(data.GetProperty("lockedDrive"), Check);
        HardDriveCases(data.GetProperty("queuedDrive"), Check);
        HierarchyCases(data.GetProperty("hierarchy"), Check);
        FreeMotionCases(data.GetProperty("freeMotion"), Check);
        FreeMotionCases(data.GetProperty("thinMotion"), Check);
        FreeMotionCases(data.GetProperty("freeWorld"), Check);
        AccumulatorCases(data.GetProperty("accumulators"), Check);
        AccumulatorCases(data.GetProperty("solverSteps"), Check);
        AccumulatorCases(data.GetProperty("angularRows"), Check);
        AccumulatorCases(data.GetProperty("angularAtoms"), Check);
        AccumulatorCases(data.GetProperty("hingeAtoms"), Check);
        AccumulatorCases(data.GetProperty("socketAtoms"), Check);
        AccumulatorCases(data.GetProperty("ragdollAtoms"), Check);
        AccumulatorCases(data.GetProperty("contactAtoms"), Check);
        AccumulatorCases(data.GetProperty("pairedContacts"), Check);
        AccumulatorCases(data.GetProperty("pairedLimits"), Check);
        AccumulatorCases(data.GetProperty("frictionContacts"), Check);
        AccumulatorCases(data.GetProperty("rollingContacts"), Check);
        RigidDriveCases(data.GetProperty("rigidDrive"), Check);
        RigidControllerCases(data.GetProperty("rigidControllers"), Check);
        ReactivationCases(data.GetProperty("reactivate"), Check);
        RigidDriveCases(data.GetProperty("mixedDrive"), Check);
        RagdollManagerCases(data.GetProperty("rigidLive"), Check);
        RagdollManagerCases(data.GetProperty("releaseLive"), Check);
        RagdollManagerCases(data.GetProperty("timedLive"), Check);
        RagdollManagerCases(data.GetProperty("freeLive"), Check);
        RagdollManagerCases(data.GetProperty("jointLive"), Check);
        RagdollManagerCases(data.GetProperty("sleepingLive"), Check);
        RagdollManagerCases(data.GetProperty("pressureRigs"), Check);
        RagdollManagerCases(data.GetProperty("retryRigs"), Check);
        RagdollManagerCases(data.GetProperty("sleepingSupport"), Check);
        RagdollManagerCases(data.GetProperty("sleepingInternal"), Check);
        RagdollManagerCases(data.GetProperty("sleepingBridge"), Check);
        RagdollManagerCases(data.GetProperty("sleepingPair"), Check);
        RagdollManagerCases(data.GetProperty("sleepingSeparate"), Check);
        RagdollManagerCases(data.GetProperty("groupedRigs"), Check);
        RagdollManagerCases(data.GetProperty("rebasedRigs"), Check);
        RagdollManagerCases(data.GetProperty("watchdogRigs"), Check);
        RagdollManagerCases(data.GetProperty("continuousRigs"), Check);
        RagdollManagerCases(data.GetProperty("jointReports"), Check);
        RagdollManagerCases(data.GetProperty("contactLive"), Check);
        RagdollManagerCases(data.GetProperty("contactCallbacks"), Check);
        RagdollManagerCases(data.GetProperty("limitedSupport"), Check);
        RagdollManagerCases(data.GetProperty("movingContacts"), Check);
        CoefficientCases(data.GetProperty("contactCoefficients"), Check);
        CapsuleFeatureCases(data.GetProperty("capsuleFeatures"), Check);
        ContactLifetimeCases(data.GetProperty("contactLifetimes"), Check);
        ContactLifetimeCases(data.GetProperty("contactGrowth"), Check);
        ContactLifetimeCases(data.GetProperty("contactListeners"), Check);
        RagdollManagerCases(data.GetProperty("changingContacts"), Check);
        RagdollManagerCases(data.GetProperty("growingContacts"), Check);
        RagdollManagerCases(data.GetProperty("refitContacts"), Check);
        RagdollManagerCases(data.GetProperty("sweptIslands"), Check);
        RagdollManagerCases(data.GetProperty("linkedIslands"), Check);
        RagdollManagerCases(data.GetProperty("continuousLinks"), Check);
        RagdollManagerCases(data.GetProperty("continuousSupport"), Check);
        RagdollManagerCases(data.GetProperty("gskSupport"), Check);
        IslandMergeCases(data.GetProperty("islandMerges"), Check);
        IslandMergeCases(data.GetProperty("islandActions"), Check);
        IslandMergeCases(data.GetProperty("bodyOperations"), Check);
        IslandSleepCases(data.GetProperty("islandSleep"), Check);
        IslandSleepCases(data.GetProperty("agentWake"), Check);
        SleepWorldCases(data.GetProperty("sleepWorld"), Check);
        SleepWorldCases(data.GetProperty("rebasedWorld"), Check);
        SleepWorldCases(data.GetProperty("pressureWorld"), Check);
        SleepWorldCases(data.GetProperty("smallIslands"), Check);
        SleepWorldCases(data.GetProperty("sleepMerges"), Check);
        IslandSplitCases(data.GetProperty("islandSplits"), Check);
        IslandSplitCases(data.GetProperty("splitActivity"), Check);
        IslandSplitCases(data.GetProperty("splitGrouping"), Check);
        IslandSplitCases(data.GetProperty("watchdogSplits"), Check);
        IslandSplitCases(data.GetProperty("splitConsolidation"), Check);
        RagdollManagerCases(data.GetProperty("joinedIslands"), Check);
        RagdollManagerCases(data.GetProperty("joinedMixed"), Check);
        RagdollManagerCases(data.GetProperty("warmIslands"), Check);
        RagdollManagerCases(data.GetProperty("separateIslands"), Check);
        RagdollManagerCases(data.GetProperty("sphereDiscovery"), Check);
        RagdollManagerCases(data.GetProperty("supportCluster"), Check);
        RagdollManagerCases(data.GetProperty("articulatedSupport"), Check);
        RagdollManagerCases(data.GetProperty("capsuleSupport"), Check);
        RagdollManagerCases(data.GetProperty("listenerSupport"), Check);
        RagdollManagerCases(data.GetProperty("responseSupport"), Check);
        ImpactCases(data.GetProperty("impactSupport"), Check);
        ImpactLimitCases(data.GetProperty("impactLimits"), Check);
        ImpactLimitCases(data.GetProperty("impactModifiers"), Check);
        ImpactLimitCases(data.GetProperty("impactPairs"), Check);
        RagdollManagerCases(data.GetProperty("impactSupport"), Check);
        RagdollManagerCases(data.GetProperty("internalContacts"), Check);
        RagdollManagerCases(data.GetProperty("mixedContacts"), Check);
        RagdollManagerCases(data.GetProperty("constraintStorage"), Check);
        FeedbackCases(data.GetProperty("feedback"), Check);
        FeedbackCases(data.GetProperty("actionFeedback"), Check);
        FeedbackCases(data.GetProperty("preparedFeedback"), Check);
        FeedbackCases(data.GetProperty("scheduledFeedback"), Check);
        ProcessListCases(data.GetProperty("processLists"), Check);
        FeedbackCases(data.GetProperty("ordinaryFeedback"), Check);
        FeedbackCases(data.GetProperty("physicalFeedback"), Check);
        FeedbackCases(data.GetProperty("terrainFeedback"), Check);
        FeedbackCases(data.GetProperty("footFeedback"), Check);
        FeedbackCases(data.GetProperty("boxFeedback"), Check);
        FeedbackCases(data.GetProperty("solidFeedback"), Check);
        FeedbackCases(data.GetProperty("ledgeFeedback"), Check);
        ActorUpdateCases(data.GetProperty("actorUpdate"), Check);
        SelectionCases(data.GetProperty("selection"), Check);
        ChannelCases(data.GetProperty("channels"), Check);
        ChannelBindingCases(data.GetProperty("channelBindings"), Check);
        PublicationCases(data.GetProperty("interpolated"), Check);
        PublicationCases(data.GetProperty("scaledPublication"), Check);
        DeadlineCases(data.GetProperty("deadlines"), Check);
        CadenceCases(data.GetProperty("cadence"), Check);
        CadenceCases(data.GetProperty("zeroCadence"), Check);
        SceneCases(data.GetProperty("sceneBones"), Check);
        SceneImportCases(data.GetProperty("sceneImport"), Check);
        PumpCases(data.GetProperty("pump"), Check);
        PumpCases(data.GetProperty("fadingPump"), Check);
        PumpCases(data.GetProperty("pairPump"), Check);
        PumpCases(data.GetProperty("nestedPump"), Check);
        ManagerCases(data.GetProperty("managers"), Check);
        ManagerCases(data.GetProperty("embeddedManager"), Check);
        ManagerCases(data.GetProperty("zeroManager"), Check);
        ManagerCases(data.GetProperty("partialManager"), Check);
        ManagerCases(data.GetProperty("sceneFeet"), Check);
        ManagerCases(data.GetProperty("liveFeet"), Check);
        ManagerCases(data.GetProperty("liveQuadruped"), Check);
        ManagerCases(data.GetProperty("liveBoxes"), Check);
        ManagerCases(data.GetProperty("movementTypes"), Check);
        ManagerCases(data.GetProperty("taggedTypes"), Check);
        ManagerCases(data.GetProperty("notifications"), Check);
        ManagerCases(data.GetProperty("fadingNotifications"), Check);
        ManagerCases(data.GetProperty("pairNotifications"), Check);
        ManagerCases(data.GetProperty("nestedNotifications"), Check);
        ManagerCases(data.GetProperty("actionGraphs"), Check);
        AnimationTweener tweener = new();
        int routeIndex = 0;
        foreach (var row in data.GetProperty("tweeners").EnumerateArray())
        {
            var route = routes[routeIndex++];
            if (!route.GetProperty("output").Deserialize<float[]>()!.SequenceEqual(row.GetProperty("output").Deserialize<float[]>()!) ||
                !route.GetProperty("raw").Deserialize<float[]>()!.SequenceEqual(row.GetProperty("raw").Deserialize<float[]>()!) ||
                route.GetProperty("state").GetInt32() != row.GetProperty("state").GetInt32() ||
                route.GetProperty("retained").GetBoolean() != row.GetProperty("retained").GetBoolean())
                throw new InvalidDataException($"Nested tweener mismatch at {routeIndex}.");
            if (row.GetProperty("start").GetBoolean()) tweener = new();
            var entries = row.GetProperty("entries").EnumerateArray().Select(e =>
                new PlayingClip(e[0].ToString(), e[3].GetSingle(), new(curves.ElementAtOrDefault(e[0].GetInt32()),
                    e[1].GetSingle(), e[2].GetSingle(), e[4].GetSingle(), e[5].GetInt32() != 0))).ToArray();
            float? pitch = row.GetProperty("pitch").Deserialize<float?>();
            bool apply = row.GetProperty("apply").GetBoolean();
            var result = tweener.Step(entries, row.GetProperty("dt").GetSingle(),
                row.GetProperty("scale").GetSingle() * .01f, pitch, apply, row.GetProperty("enabled").GetBoolean());
            if (result.RetainMotion != row.GetProperty("retained").GetBoolean() ||
                result.AnimationDrivenMotion != (row.GetProperty("state").GetInt32() == 1))
                throw new InvalidDataException($"Animation-driven process flag: {row}");
            var raw = row.GetProperty("raw").Deserialize<float[]>()!;
            var isolated = AnimationTweener.Compose(new(new(raw[0], raw[1], raw[2]),
                new(raw[3], raw[4], raw[5]), 1), apply ? pitch : null);
            var a = row.GetProperty("output").Deserialize<float[]>()!;
            var expected = new Matrix4x4(a[3], a[6], a[9], 0, a[4], a[7], a[10], 0,
                a[5], a[8], a[11], 0, a[0], a[1], a[2], 1);
            if (isolated != expected)
                throw new InvalidDataException($"7AAE50 composition {isolated}, expected {expected}: {row}");
            if (result.Transform != expected)
                throw new InvalidDataException($"7AAE50 from cache {result.Transform}, expected {expected}: {row}");
            Check("7AAE50 pitched displacement", Vector3.Distance(result.Transform.Translation, expected.Translation), 0);
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    Check("EDF900 tweener rotation", result.Transform[i, j], expected[i, j]);
        }
        bool stock = data.TryGetValue("stock", out var archive);
        if (data.TryGetValue("timedActors", out var actors))
        {
            foreach (var actor in actors.EnumerateArray())
            {
                var name = actor.GetProperty("name").GetString()!;
                float duration = actor.GetProperty("duration").GetSingle();
                var g = new hkbClipGenerator
                {
                    m_name = name, m_mode = actor.GetProperty("mode").GetSByte(),
                    m_cropStartAmountLocalTime = actor.GetProperty("head").GetSingle(),
                    m_cropEndAmountLocalTime = actor.GetProperty("tail").GetSingle(),
                    m_enforcedDuration = actor.GetProperty("enforced").GetSingle(),
                    m_flags = actor.GetProperty("flags").GetSByte(),
                    m_triggers = new() { m_triggers = actor.GetProperty("triggers").EnumerateArray().Select(c =>
                        new hkbClipTrigger { m_localTime = c[0].GetSingle(), m_event = new() { m_id = c[1].GetInt32() },
                            m_relativeToEndOfClip = c[2].GetInt32() != 0, m_acyclic = c[3].GetInt32() != 0 }).ToArray() }
                };
                float rate = actor.GetProperty("rate").GetSingle();
                var flags = actor.GetProperty("info").Deserialize<uint[]>()!;
                var merged = ClipTriggers.ResolveWithSync(g, duration, actor.GetProperty("annotations")
                    .EnumerateArray().Select(c => (c[0].GetSingle(), c[1].GetInt32())));
                var markers = merged.Where(c => (flags[c.Trigger.EventId] & 2) != 0)
                    .Select(c => new SyncPoint(c.Trigger.EventId.ToString(), c.SyncTime)).ToArray();
                if (!markers.Select(p => (p.Name, (float)p.Time * (1 / MathF.Abs(rate))))
                    .SequenceEqual(actor.GetProperty("markers").EnumerateArray().Select(m => (m[0].ToString(), m[1].GetSingle()))))
                    throw new InvalidDataException($"Published markers on {name}.");
                var clip = new MotionClip(name, rig, Clip(name, duration, []).Animation, g.m_mode == 1,
                    actor.GetProperty("start").GetSingle(), rate, markers, enforcedDuration: g.m_enforcedDuration,
                    cues: merged.Select(c => c.Trigger).Where(c => (flags[c.EventId] & 1) == 0)
                        .Select(c => new Cue(c.EventId.ToString(), c.Time, c.Acyclic)))
                    .WithCrop(g.m_cropStartAmountLocalTime, g.m_cropEndAmountLocalTime);
                if ((g.m_flags & 4) != 0) clip = clip.WithMirror(mirror);
                string kind = clip.Mirrored ? "mirrored" : rate <= 0 ? "reverse" : "enforced";
                var player = g.m_mode == 2 ? null : new MotionPlayer(clip, nativeClocks: true);
                var clock = new ClipClock(clip, g.m_mode == 2
                    ? clip.CropStart + clip.PlayDuration * actor.GetProperty("fraction").GetSingle() : null);
                if (clock.Local != actor.GetProperty("initial").GetSingle())
                    throw new InvalidDataException($"Activation time on {name}.");
                int index = 0;
                foreach (var row in actor.GetProperty("rows").EnumerateArray())
                {
                    List<Crossing> events = [];
                    if (g.m_mode == 2) clock.SetFraction((index % 31) / 30f, events);
                    else clock.Advance(1f / 30, rate, events);
                    index++;
                    player?.Step(1f / 30);
                    var playing = player?.Playing(null, 0) ?? new PlayingMotion(null, clock.Local, rate, 1);
                    Check($"59253 {kind} actor", clock.Local == row[0].GetSingle() && clock.Elapsed == row[1].GetSingle() &&
                        clock.Finished == (row[2].GetInt32() != 0) ? 1 : 0, 1);
                    Check($"59270 {kind} actor queue", events.Select(e => e.Event).SequenceEqual(
                        row[3].EnumerateArray().Select(e => e.ToString())) ? 1 : 0, 1);
                    Check($"65237 {kind} actor", playing.Rate == row[4].GetSingle() && playing.LocalTime == row[5].GetSingle() &&
                        playing.Mirrored == (row[6].GetInt32() != 0) ? 1 : 0, 1);
                }
            }
        }
        if (stock) VerifySpeed(speed.GetProperty("stock"), "63823 stock speed");
        if (stock)
        {
            var cache = HKSK.Cache.AnimationDataFile.Parse(archive.GetProperty("cache").Deserialize<string[]>()!);
            foreach (var table in archive.GetProperty("projects").EnumerateArray())
            {
                var p = cache.Projects.Single(p => p.Name == table.GetProperty("name").GetString());
                var dense = table.GetProperty("dense").Deserialize<int[]>()!;
                if (dense.Length != p.Block.Clips.Count) throw new InvalidDataException(p.Name);
                for (int i = 0; i < dense.Length; i++)
                    Check("32585 dense index", AnimationMovement.Resolve(p, p.Block.Clips[i]).DenseIndex, dense[i]);
                var requests = table.GetProperty("requests").EnumerateArray();
                foreach (var movementBlock in p.Movements!.Movements)
                {
                    var sampler = CacheSampler.FromBlock(movementBlock);
                    for (int i = 0; i < 2; i++)
                    {
                        if (!requests.MoveNext()) throw new InvalidDataException(p.Name);
                        var a = requests.Current.Deserialize<float[]>()!;
                        var r = AnimationMovement.Request([new(sampler, a[0], 1, 1)], 1f / 30);
                        if (!r.Available || r.Translation != new Vector3(a[1], a[2], a[3]) ||
                            r.Angles != new Vector3(a[4], a[5], a[6]))
                            throw new InvalidDataException($"32703 mismatch: {p.Name}/{movementBlock.CacheIndex} at {a[0]}");
                        Check("32584 -> 32703 stock XYZ", Vector3.Distance(r.Translation, new(a[1], a[2], a[3])), 0);
                        Check("32584 -> 32703 stock angles", Vector3.Distance(r.Angles, new(a[4], a[5], a[6])), 0);
                    }
                }
                if (requests.MoveNext()) throw new InvalidDataException(p.Name);
            }
            var project = cache.Projects.Single(p => p.Stem == "DragonProject");
            float dt = archive.GetProperty("dt").GetSingle();
            foreach (var item in archive.GetProperty("cases").EnumerateArray())
            {
                var name = item.GetProperty("clip").GetString()!;
                var binding = AnimationMovement.Resolve(project, project.Block.Clips.Single(c => c.Name == name));
                if (binding.CacheIndex != item.GetProperty("slot").GetInt32() || binding.Movement == null)
                    throw new InvalidDataException($"Missing or mismatched movement slot for {name}");
                var sampler = CacheSampler.FromBlock(binding.Movement);
                float duration = item.GetProperty("duration").GetSingle();
                var crop = item.GetProperty("crop");
                var samples = item.GetProperty("reference").Deserialize<float[][]>()!;
                var clip = new MotionClip(name, rig, Clip(name, duration, []).Animation, false, cache: sampler,
                    reference: new AnimatedReference(duration, Vector3.UnitZ, samples.Select(v => new Vector4(v[0], v[1], v[2], v[3]))))
                    .WithCrop(crop[0].GetSingle(), crop[1].GetSingle())
                    .WithExtraction(item.GetProperty("flags").GetInt32() == 1 ? ExtractionMode.ContinueAtEnd : ExtractionMode.Normal);
                var player = new MotionPlayer(clip, nativeClocks: true);
                foreach (var row in item.GetProperty("rows").EnumerateArray())
                {
                    var frame = player.Step(dt);
                    var playing = player.Playing(sampler, 0);
                    Check("65237 Dragon time", playing.LocalTime == row[0].GetSingle() ? 1 : 0, 1);
                    var delta = frame.Extracted!.Value;
                    var refDelta = row[2].Deserialize<float[]>()!;
                    Check("59274 Dragon XYZ", Vector3.Distance(delta.Translation, new(refDelta[0], refDelta[1], refDelta[2])), 0);
                    Check("59274 Dragon quaternion", (delta.Rotation - new Quaternion(refDelta[3], refDelta[4], refDelta[5], refDelta[6])).Length(), 0);
                    var request = AnimationMovement.Request([playing], dt);
                    float[] a = row[1].Deserialize<float[]>()!;
                    Check("32703 Dragon XYZ", Vector3.Distance(request.Translation, new(a[0], a[1], a[2])), 0);
                    Check("32703 Dragon angles", Vector3.Distance(request.Angles, new(a[3], a[4], a[5])), 0);
                }
            }
        }
        foreach (var row in data.GetProperty("weights").EnumerateArray())
        {
            int flags = row.GetProperty("flags").GetInt32(), master = row.GetProperty("master").GetInt32();
            float[] keys = row.GetProperty("keys").Deserialize<float[]>()!;
            var w = (flags & 16) == 0 ? keys.Select(k => GeneratorBlend.Weight(k, (flags & 4) != 0)).ToArray()
                : GeneratorBlend.Parametric(keys, row.GetProperty("at").GetSingle(),
                    (flags & 32) == 0 ? null : -1, (flags & 32) == 0 ? null : 1);
            for (int i = 0; i < w.Length; i++)
            {
                Check("60040 weights", w[i], row.GetProperty("values")[i].GetSingle());
                bool active = w[i] != 0 || master == i || (flags & 8) != 0;
                Check("59534 active", active ? 1 : 0, row.GetProperty("active")[i].GetInt32());
            }
        }
        foreach (var row in data.GetProperty("blends").EnumerateArray())
        {
            var children = row.GetProperty("children").EnumerateArray().Select(c => new BlendChild(
                Pose(c.GetProperty("tracks"), c.GetProperty("additive").GetBoolean()), c.GetProperty("weight").GetSingle(),
                c.GetProperty("world").GetSingle(), c.GetProperty("mask").Deserialize<float[]>())).ToArray();
            var reference = row.GetProperty("reference").EnumerateArray().Select(Read).ToArray();
            var pose = GeneratorBlend.Generate(children, reference, row.GetProperty("threshold").GetSingle(),
                row.GetProperty("subtract").GetBoolean());
            Compare("59528 " + row.GetProperty("types").GetString(), pose, row.GetProperty("result"));
        }
        void ExactLocals(string name, GeneratorPose pose, JsonElement result)
        {
            Compare(name, pose, result);
            if ((pose.Valid == null) != ((result.GetProperty("valid").GetUInt64() >> pose.Local.Length & 1) != 0))
                throw new InvalidDataException($"{name}: dense pose flag mismatch");
            for (int i = 0; i < pose.Local.Length; i++)
                if (pose.Has(i) && pose.Local[i] != Read(result.GetProperty("tracks")[i+2]))
                    throw new InvalidDataException($"{name} bone {i}: {pose.Local[i]} vs {result.GetProperty("tracks")[i+2]}");
        }
        foreach (var test in data.GetProperty("overlayEffects").EnumerateArray())
        {
            var skeleton = OverlayRig();
            var assets = test.GetProperty("assets");
            var clips = test.GetProperty("sync").EnumerateArray().Select((s, i) =>
                new MotionClip(i.ToString(), skeleton, BlendAsset(s[0].GetSingle(), assets[i]),
                    rate: s[1].GetSingle(), additive: assets[i].GetProperty("additive").GetBoolean(),
                    points: s[2].EnumerateArray().Select(p => new SyncPoint(p[0].ToString(), p[1].GetSingle())),
                    cues: test.GetProperty("cues").EnumerateArray().Select(c =>
                        new Cue((c[1].GetInt32() + i).ToString(), c[0].GetSingle())))).ToArray();
            var body = new MotionClip("body", skeleton, new()
            {
                Duration = 1, TrackCount = 4, FrameCount = 1, FrameDuration = 1,
                Transforms = Enumerable.Repeat(BoneTransform.Identity, 4).ToArray()
            });
            var slot = MotionPlayer.ForMixer(clips[0], capacity: 3, machineClock: true);
            var mixer = new MotionMixer([new(MotionPlayer.ForMixer(body), 1),
                new(slot, .625f, test.GetProperty("rows")[0][14][2].GetSingle())]);
            var fade = new Fade(.5, test.GetProperty("flags")[0].GetInt32() == 2 ? Timing.Markers : Timing.Independent,
                Events: TransitionEvents.Both);
            int step = 0, target = 0;
            foreach (var row in test.GetProperty("rows").EnumerateArray())
            {
                var input = test.GetProperty("frames")[step++];
                foreach (var _ in input[0].EnumerateArray()) slot.Transition(clips[++target], fade, targetState: target);
                var mixed = mixer.Step(input[1].GetSingle());
                var leaf = slot.Snapshot();
                if (leaf.Clocks.Length != row[2].GetArrayLength() || target != row[0].GetInt32() ||
                    !mixed.Crossings.Select(c => int.Parse(c.Event)).SequenceEqual(
                        row[5].EnumerateArray().Select(e => e.GetInt32()).Where(e => e is >= 5 and <= 13)))
                    throw new InvalidDataException($"Overlay membership or cues at step {step}.");
                var entries = slot.Collect(_ => null, .025f);
                var inherited = mixer.CollectClips(_ => null, .025f);
                if (entries.Length != row[13].GetArrayLength() || inherited.Length != entries.Length + 1 ||
                    entries.Length != row[14][3].GetArrayLength()) throw new InvalidDataException("Overlay visitor count.");
                for (int j = 0; j < entries.Length; j++)
                {
                    var c = leaf.Clocks[leaf.Clocks.Length-1-j];
                    var expected = row[13][j];
                    var entry = entries[j];
                    if (entry.Clip != c.Clip || c.Clip != row[2][j][0].ToString() || c.Local != row[2][j][1].GetSingle() ||
                        entry.Motion.LocalTime != expected[3].GetSingle() || entry.Motion.Rate != expected[0].GetSingle() ||
                        inherited[j+1].Motion.LocalTime != row[14][3][j][3].GetSingle() || inherited[j+1].Clip != entry.Clip)
                        throw new InvalidDataException($"Overlay clock {step}/{j}: {c} vs {row[2][j]}");
                    Check("65237 overlay effect", entry.Motion.Weight, expected[2].GetSingle());
                    Check("65237 inherited overlay", inherited[j+1].PoseWeight, row[14][3][j][1].GetSingle());
                    Check("65237 inherited motion", inherited[j+1].Motion.Weight, row[14][3][j][2].GetSingle());
                }
                static GeneratorPose Output(PoseFrame frame) => new(frame.WorldFromIdentity!.Value, frame.Extracted!.Value,
                    frame.Local, frame.Additive, frame.Dense ? null : Enumerable.Range(0, frame.Local.Length).Select(frame.Has).ToArray());
                ExactLocals("59952 live overlay", Output(leaf), row[14][0]);
                ExactLocals("59528 effect parent", Output(mixed), row[14][1]);
            }
        }
        foreach (var row in data.GetProperty("sparsePoses").EnumerateArray())
        {
            if (row.TryGetProperty("children", out var inputs))
            {
                var children = inputs.EnumerateArray().Select(c => new BlendChild(
                    Pose(c.GetProperty("tracks"), c.TryGetProperty("additive", out var hint) && hint.GetBoolean(),
                        c.GetProperty("valid").GetUInt64()),
                    c.GetProperty("weight").GetSingle(), Mask: c.GetProperty("mask").Deserialize<float[]>())).ToArray();
                var reference = row.GetProperty("reference").EnumerateArray().Select(Read).ToArray();
                bool subtract = row.TryGetProperty("base", out var normal);
                var blended = GeneratorBlend.Generate(children, reference, row.GetProperty("threshold").GetSingle(), subtract);
                ExactLocals(subtract ? "60043 difference" : row.TryGetProperty("overlays", out _) ? "59528 overlays" :
                    "59528 sparse", blended, row.GetProperty("result"));
                if (subtract)
                {
                    var body = Pose(normal.GetProperty("tracks"), mask: normal.GetProperty("valid").GetUInt64());
                    var nested = GeneratorBlend.Generate([new(body, 1), new(blended, .57f)], reference);
                    ExactLocals("59528 difference overlay", nested, row.GetProperty("nested"));
                }
                continue;
            }
            bool hints = row.TryGetProperty("additive", out var additive);
            var source = Pose(row.GetProperty("source"), hints && additive.GetBoolean(), row.GetProperty("valid").GetUInt64());
            foreach (var layer in row.GetProperty("layers").EnumerateArray())
            {
                var fade = Fade.FromEffect(new hkbBlendingTransitionEffect {
                    m_blendCurve = layer.GetProperty("curve").GetSByte(), m_flags = layer.GetProperty("flags").GetUInt16()
                });
                var dest = Pose(layer.GetProperty("dest"), hints && layer.GetProperty("additive").GetBoolean(),
                    layer.GetProperty("valid").GetUInt64());
                source = GeneratorBlend.Transition(source, dest, fade,
                    layer.GetProperty("age").GetSingle(), layer.GetProperty("remaining").GetSingle());
                var result = layer.GetProperty("result");
                ExactLocals(hints ? "59952 additive" : "59952 sparse", source, result);
            }
        }
        foreach (var chain in data.GetProperty("transitions").EnumerateArray())
        {
            var pose = Pose(chain.GetProperty("source"));
            int depth = 0;
            foreach (var row in chain.GetProperty("layers").EnumerateArray())
            {
                var fade = Fade.FromEffect(new hkbBlendingTransitionEffect
                {
                    m_blendCurve = row.GetProperty("curve").GetSByte(), m_flags = row.GetProperty("flags").GetUInt16()
                });
                pose = GeneratorBlend.Transition(pose, Pose(row.GetProperty("dest")), fade,
                    row.GetProperty("age").GetSingle(), row.GetProperty("remaining").GetSingle(),
                    row.GetProperty("offset").GetSingle(), row.GetProperty("same").GetBoolean());
                Compare($"59952 depth {++depth}", pose, row.GetProperty("result"));
            }
        }
        foreach (var row in data.GetProperty("retirements").EnumerateArray())
        {
            int done = row.GetProperty("done").GetInt32(), detached = row.GetProperty("detached").GetInt32();
            var effects = row.GetProperty("targets").EnumerateArray().Select((id, i) =>
                new ActiveEffect(id.GetInt32(), (done & (1 << i)) != 0, detached != i)).ToArray();
            Check("59398 retired", MotionPlayer.RetiredPrefix(effects), row.GetProperty("retired").GetInt32());
        }
        foreach (var row in data.GetProperty("modifiers").EnumerateArray())
        {
            int enabled = row.GetProperty("enabled").GetInt32();
            var modifiers = row.GetProperty("gains").EnumerateArray().Select((g, i) =>
                new FootControl((enabled & (1 << i)) != 0, g.Deserialize<float[]>()!, new LegFeedback[4])).ToArray();
            var result = FootControls.Apply(new(Enumerable.Repeat(.125f, 12).ToArray(), .5f),
                row.GetProperty("order").EnumerateArray().Select(i => modifiers[i.GetInt32()]),
                row.GetProperty("feedback").EnumerateArray().Select(Leg).ToArray(), row.GetProperty("offset").GetSingle());
            Check("60056 fraction", result.Fraction, row.GetProperty("fraction").GetSingle());
            for (int i = 0; i < 12; i++)
                Check("60056 controls", result.Gains[i], row.GetProperty("output")[i].GetSingle());
            for (int i = 0; i < modifiers.Length; i++)
                for (int j = 0; j < modifiers[i].Legs.Length; j++)
                    Check("60056 legs", modifiers[i].Legs[j] == Leg(row.GetProperty("legs")[i][j]) ? 1 : 0, 1);
        }
        foreach (var row in data.GetProperty("footRays").EnumerateArray())
        {
            static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
            int calls = 0;
            FootRayHit? Cast(FootRay ray)
            {
                var args = row[7][calls];
                if (ray.Filter != args[2].Deserialize<uint?>() || ray.From != V(args[0]) || ray.To != V(args[1]))
                    throw new InvalidDataException($"Foot query {calls}: {row} vs {ray}.");
                var response = row[6][calls++];
                return response.ValueKind == JsonValueKind.Null ? null :
                    new(response[0].GetSingle(), V(response[1]));
            }
            var support = FootPlacement.Cast(V(row[0]), V(row[1]), V(row[2]), row[3].GetSingle(),
                row[4].GetSingle(), row[5].Deserialize<uint?>(), Cast);
            if (calls != row[7].GetArrayLength() || support.HasValue != (row[8].ValueKind == JsonValueKind.Array))
                throw new InvalidDataException($"Foot query count or hit mismatch: {row}.");
            Check("56978 ray count", calls, row[7].GetArrayLength());
            if (support is { } hit)
            {
                if (hit.Position != V(row[8][0]) || hit.Normal != V(row[8][1]))
                    throw new InvalidDataException($"Foot support: {row} vs {hit}.");
                Check("56978 ground point", Vector3.Distance(hit.Position, V(row[8][0])), 0);
                Check("56978 ground normal", Vector3.Distance(hit.Normal, V(row[8][1])), 0);
            }
        }
        FootTargets(data.GetProperty("footTargets").EnumerateArray(), Check);
        FootModifiers(data.GetProperty("footModifiers"), Check);
        FootDriverCases(data.GetProperty("footDriver"), Check);
        FootDriverCases(data.GetProperty("footAlignment"), Check);
        FootDriverCases(data.GetProperty("footScale"), Check);
        FootCastCases(data.GetProperty("footCast"), Check);
        FootCastCases(data.GetProperty("rigidFootCast"), Check);
        FootCastCases(data.GetProperty("fallbackFootCast"), Check);
        BoxRayCases(data.GetProperty("boxRays"), Check);
        RoundRayCases(data.GetProperty("roundRays"), Check);
        CollisionFilterCases(data.GetProperty("collisionFilters"), Check);
        TiltRayCases(data.GetProperty("tiltRays"), Check);
        TiltRayCases(data.GetProperty("mixedTilt"), Check);
        FootCastCases(data.GetProperty("mixedFoot"), Check);
        PhantomContactCases(data.GetProperty("phantomContacts"), Check);
        SweepCases(data.GetProperty("sweeps"), Check);
        SweepPairCases(data.GetProperty("sweepPairs"), Check);
        PhantomRefreshCases(data.GetProperty("phantomRefresh"), Check);
        PhantomRefreshCases(data.GetProperty("phantomMotion"), Check);
        FootRegistryCases(data.GetProperty("footRegistry"), Check);
        FootDriverCases(data.GetProperty("footRoutes"), Check);
        FootWriters(data.GetProperty("footWriters"), data.GetProperty("footTransitions"), Check);
        foreach (var row in data.GetProperty("poses").EnumerateArray())
        {
            var a = Read(row.GetProperty("a"));
            var b = Read(row.GetProperty("b"));
            var w = row.GetProperty("w").GetSingle();
            var blended = MotionClip.Blend(a, b, w);
            var native = Read(row.GetProperty("result"));
            Check("64112 position", Vector3.Distance(blended.Translation, native.Translation), 0);
            Check("64112 quaternion", (blended.Rotation - native.Rotation).Length(), 0);
            Check("64112 scale", Vector3.Distance(blended.Scale, native.Scale), 0);
            var clip = new MotionClip("sample", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2,
                FrameDuration = 1, Transforms = [a, b]
            }, loop: false);
            var sampled = new MotionPlayer(clip, w).Snapshot().Local[0];
            var key = Read(row.GetProperty("sample"));
            Check("65508 position", Vector3.Distance(sampled.Translation, key.Translation), 0);
            Check("65508 quaternion", Math.Min((sampled.Rotation - key.Rotation).Length(),
                (sampled.Rotation + key.Rotation).Length()), 0);
            Check("65508 scale", Vector3.Distance(sampled.Scale, key.Scale), 0);
        }
        Console.WriteLine($"PE {data.GetProperty("sha256")}");
        foreach (var (key, stat) in stats)
            Console.WriteLine($"{key}: {stat.Count} comparisons, peak error {stat.Peak:G6}");
        return stats.Count == (stock ? 1184 : 1162) && stats.All(s => s.Value.Count > 0 &&
            s.Value.Peak < (s.Key == "composed clocks" ? 1e-5 : 2e-6)) ? 0 : 1;
    }

    private static LegFeedback Leg(JsonElement a) => new(new(a[0].GetSingle(), a[1].GetSingle(),
        a[2].GetSingle(), a[3].GetSingle()), a[4].GetSingle(), a[5].GetInt32() != 0, a[6].GetInt32() != 0);

    private static hkbFootIkGains Gains(float[] g) => new()
    {
        m_onOffGain = g[0], m_groundAscendingGain = g[1], m_groundDescendingGain = g[2],
        m_footPlantedGain = g[3], m_footRaisedGain = g[4], m_footUnlockGain = g[5],
        m_worldFromModelFeedbackGain = g[6], m_errorUpDownBias = g[7], m_maxKneeAngleDifference = g[10],
        m_alignWorldFromModelGain = g[8], m_hipOrientationGain = g[9], m_ankleOrientationGain = g[11]
    };

    private static hkbEventProperty LegSignal(int first, int leg) => new()
    {
        m_id = first + leg%2,
        m_payload = leg == 3 ? null : new hkbStringEventPayload { m_data = leg switch
            { 0 => "front", 1 => "", 2 => "rear", _ => throw new InvalidDataException() } }
    };

    private static IEnumerable<GraphEvent> LegSignals(JsonElement row) =>
        row.EnumerateArray().Select(e => new GraphEvent(e[0].GetInt32(), e[1].GetString()));

    private static void FootWriters(JsonElement cases, JsonElement transitions, Action<string, double, double, double> check)
    {
        static hkbVariableInfo Real() => new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_REAL };
        foreach (var spec in cases.EnumerateArray())
        {
            var writer = new hkbFootIkControlsModifier
            {
                m_enable = true, m_controlData = new() { m_gains = Gains(spec[2].Deserialize<float[]>()!) },
                m_legs = Enumerable.Range(0, spec[1].GetInt32()).Select(i =>
                    new hkbFootIkControlsModifierLeg { m_ungroundedEvent = LegSignal(30, i) }).ToArray()
            };
            if (spec[0].GetBoolean())
            {
                string[] paths = ["onOffGain", "worldFromModelFeedbackGain", "alignWorldFromModelGain", "ankleOrientationGain"];
                writer.m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = paths.Select((path, i) => new hkbVariableBindingSetBinding
                    {
                        m_memberPath = "controlData/gains/" + path, m_bitIndex = -1,
                        m_variableIndex = i == 3 ? 0 : i, m_bindingType = (sbyte)(i == 3 ? 1 : 0)
                    }).ToArray()
                };
            }
            var words = Variables.Of(new hkbBehaviorGraph { m_data = new()
            {
                m_stringData = new() { m_characterPropertyNames = ["ankle"] },
                m_characterPropertyInfos = [Real()], m_variableInfos = [Real(), Real(), Real()]
            }});
            var properties = Properties.Of(new hkbCharacterData
            {
                m_stringData = new() { m_characterPropertyNames = ["other", "ankle"] },
                m_characterPropertyInfos = [Real(), Real()],
                m_characterPropertyValues = new() { m_wordVariableValues = [new(), new() { m_value = 0x3f200000 }] }
            });
            var machine = WrapperPlayer(new hkbModifierGenerator
            {
                m_modifier = writer, m_generator = new hkbClipGenerator { m_name = "stand" }
            }, words, properties: properties);
            foreach (var row in spec[3].EnumerateArray())
            {
                for (int i = 0; i < row[1].GetArrayLength(); i++) words.Set(i, row[1][i].GetSingle());
                var step = machine.Step(1f/30, [], footDriver: row[0].ValueKind == JsonValueKind.Null ? null :
                    row[0].EnumerateArray().Select(Leg).ToArray());
                var sample = step.FootWriters.Single();
                if (step.FinalFootTrack != sample.Track || sample.Track.Fraction != 1)
                    throw new InvalidDataException("Missing foot control track.");
                check("B0A750 foot requests", step.After.Select(e => new GraphEvent(e.EventId, e.Payload))
                    .SequenceEqual(LegSignals(row[2])) ? 1 : 0, 1, 0);
                check("B27910 feedback array", sample.Legs.SequenceEqual(row[4].EnumerateArray().Select(Leg)) ? 1 : 0, 1, 0);
                for (int i = 0; i < 12; i++) check("B27890 gains", sample.Track.Gains[i], row[3][i].GetSingle(), 0);
            }
        }
        foreach (var spec in transitions.EnumerateArray())
        {
            var source = FootTrack(spec[0]);
            foreach (var step in spec[1].EnumerateArray())
            {
                source = FootControls.Transition(source, FootTrack(step[0]), step[1].GetSingle());
                var expected = FootTrack(step[2]);
                check("59952 foot fraction", source?.Fraction ?? 0, expected?.Fraction ?? 0, 0);
                if (expected != null)
                    for (int i = 0; i < 12; i++) check("59952 foot gain", source!.Gains[i], expected.Gains[i], 0);
            }
        }
    }

    private static FootControlTrack? FootTrack(JsonElement row) => row.ValueKind == JsonValueKind.Null ? null :
        new(row[1].Deserialize<float[]>()!, row[0].GetSingle());

    private static void FootRegistryCases(JsonElement cases, Action<string, double, double, double> check)
    {
        List<uint> refresh = [];
        List<int> reads = [];
        bool hit = false;
        SkyrimFootRegistry<int> registry = new(handle =>
        {
            refresh.Add(handle);
            return new(1 << 17, 0, null, _ => hit ? new(.5f, Vector3.UnitZ) : null);
        });
        int step = 0;
        foreach (var row in cases.EnumerateArray())
        {
            refresh.Clear();
            reads.Clear();
            uint owner = row.GetProperty("handle").GetUInt32();
            var ids = row.GetProperty("ids").Deserialize<int[]>()!.Where(id => id >= 0).ToArray();
            var active = row.GetProperty("attached").GetBoolean() ? ids : Array.Empty<int>();
            var words = row.GetProperty("words");
            string kind = row.GetProperty("kind").GetString()!;
            switch (kind)
            {
                case "register": registry.Register(owner, active); break;
                case "remove": registry.Remove(ids); break;
                case "clear": registry.ClearHits(); break;
                case "dirty": registry.MarkDirty(active); break;
                case "write":
                    registry.CopyGraphFlags(active, key =>
                    {
                        int id = key switch { "bIsSynced" => 0, "FootIKEnable" => 1, "bLegCastResults" => 2,
                            _ => throw new InvalidDataException(key) };
                        reads.Add(id);
                        return words[id].Deserialize<int?>() == 1;
                    });
                    break;
                case "read":
                    var flags = registry.ReadFlags(active);
                    // 54BA67..54BA78 return the last two bytes in reverse parameter order.
                    int[] values = flags is { } f ? [f.IsSynced ? 1 : 0, f.LegCastResults ? 1 : 0,
                        f.FootIkEnable ? 1 : 0] : [2, 2, 2];
                    if (!values.SequenceEqual(row.GetProperty("result").Deserialize<int[]>()!))
                        throw new InvalidDataException($"Foot flags {step}: {flags}.");
                    break;
                case "lookup":
                case "cast":
                    hit = words[0].GetInt32() != 0;
                    var caster = registry.Lookup(ids[0]);
                    int? expected = row.GetProperty("slot").Deserialize<int?>();
                    if (expected != registry.SlotIndex(ids[0]) || expected.HasValue != (caster != null))
                        throw new InvalidDataException($"Foot slot {step}: {ids[0]}.");
                    if (kind == "cast") caster?.Cast(new(Vector3.UnitZ*10, Vector3.UnitZ*-10, null));
                    break;
                default: throw new InvalidDataException(kind);
            }
            if (!refresh.SequenceEqual(row.GetProperty("refresh").Deserialize<uint[]>()!) ||
                !reads.SequenceEqual(row.GetProperty("reads").Deserialize<int[]>()!) ||
                registry.Registered != row.GetProperty("active").GetInt32() ||
                registry.PreserveZ(owner) != (row.GetProperty("preserve").Deserialize<int?>() is int z ? z != 0 : (bool?)null))
                throw new InvalidDataException($"Foot registration {step}: {kind}, {registry.Registered}, {registry.PreserveZ(owner)}.");
            var slots = row.GetProperty("slots");
            if (registry.Capacity != slots.GetArrayLength()) throw new InvalidDataException($"Foot storage {step}.");
            for (int i = 0; i < registry.Capacity; i++)
            {
                var s = slots[i];
                FootRaySlot target = new(s[0].Deserialize<uint?>(), s[1].GetInt32() != 0,
                    new(s[2].GetInt32() != 0, s[3].GetInt32() != 0, s[4].GetInt32() != 0));
                if (registry[i] != target)
                    throw new InvalidDataException($"Foot registry {step}:{i}: {registry[i]} vs {target}.");
                check("54AC90 caster slots", registry[i].Handle ?? 0, target.Handle ?? 0, 0);
            }
            step++;
        }
    }

    private static Vector3 SweepVector(JsonElement v, int i = 0) =>
        new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());

    private static SweepBounds SweepBox(JsonElement v) => new(SweepVector(v), SweepVector(v, 3));

    private static AxisSweep<T> NewSweep<T>(JsonElement row) where T : class
    {
        var g = row.GetProperty("grid");
        return new(SweepBox(row.GetProperty("bounds")), new(SweepVector(g[0]), SweepVector(g[1]), SweepVector(g[2])));
    }

    private static void PhantomRefreshCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            List<(int, FootRay)> visits = [];
            var spec = row.GetProperty("scene");
            var input = RayScene(spec, (id, segment) => visits.Add((id, segment)));
            var bodies = input.Phantom!;
            var volumes = row.GetProperty("volumes");
            var sweep = NewSweep<FootRayShape>(row);
            FootRayShape controller = new(input.ControllerFilter, Matrix4x4.Identity, _ => throw new InvalidOperationException());
            bool moving = spec.TryGetProperty("capsule", out var capsule);
            float tolerance = moving ? spec.GetProperty("tolerance").GetSingle() * .5f : 0;
            SweepBounds Capsule(Matrix4x4 frame, float extra) => SweepBounds.Capsule(frame, SweepVector(capsule, 1),
                SweepVector(capsule, 4), capsule[0].GetSingle(), tolerance + extra);
            SweepBounds Match(SweepBounds actual, JsonElement v)
            {
                var expected = SweepBox(v);
                if (actual != expected) throw new InvalidDataException($"World bounds {index}: {actual} vs {expected}.");
                check("B37190/B3B840 world bounds", actual.Max.Z, expected.Max.Z, 0);
                return actual;
            }
            sweep.Add(controller, moving ? Match(Capsule(Matrix4x4.Identity, 0), volumes[0]) : SweepBox(volumes[0]));
            Dictionary<FootRayShape, int> ids = new(ReferenceEqualityComparer.Instance);
            for (int j = 0; j < bodies.Count; j++)
            {
                ids.Add(bodies[j], j);
                var box = spec.GetProperty("shapes")[j][2];
                sweep.Add(bodies[j], moving ? Match(SweepBounds.Box(new(bodies[j].Transform, SweepVector(box),
                    box[3].GetSingle()), tolerance), volumes[j+1]) : SweepBox(volumes[j+1]));
            }
            int[] veto = [];
            List<(string, int)> changes = [];
            var cache = new FootPhantomContacts
            {
                World = new(sweep, controller)
                {
                    InspectPair = b => changes.Add(("pair", ids[b])),
                    Accept = b => { changes.Add(("add", ids[b])); return !veto.Contains(ids[b]); },
                    Removed = b => changes.Add(("remove", ids[b])),
                    UpdateAgent = b => changes.Add(("update", ids[b]))
                }
            };
            SkyrimCollisionFilter filter = new();
            var scene = input with { Phantom = cache, CollisionFilter = filter, LocalQuery = r => visits.Add((-2, r)) };
            SkyrimFootCaster caster = new(() => scene);
            foreach (var step in row.GetProperty("rows").EnumerateArray())
            {
                changes.Clear();
                visits.Clear();
                if (step.GetProperty("removed").Deserialize<int?>() is { } removed) sweep.Remove(bodies[removed]);
                filter.ControllerMask = step.GetProperty("mask").GetUInt64();
                veto = step.GetProperty("veto").Deserialize<int[]>()!;
                bool moved = step.TryGetProperty("motion", out var motion);
                if (moved)
                {
                    var m = motion.GetProperty("frame").Deserialize<float[]>()!;
                    Matrix4x4 frame = new(m[0], m[1], m[2], 0, m[3], m[4], m[5], 0, m[6], m[7], m[8], 0, m[9], m[10], m[11], 1);
                    var box = Match(Capsule(frame, motion.GetProperty("full").GetBoolean() ? 0 : .025f + .05f),
                        motion.GetProperty("box"));
                    var g = row.GetProperty("grid");
                    SweepGrid grid = new(SweepVector(g[0]), SweepVector(g[1]), SweepVector(g[2]));
                    int[] encoded = new int[6];
                    grid.Encode(box, encoded);
                    for (int k = 0; k < 6; k++)
                        check("B6FDB0 cached bounds", encoded[k], motion.GetProperty("cached")[k].GetInt32(), 0);
                    var crossings = scene.MovePhantom(box);
                    var targetPairs = motion.TryGetProperty("raw", out var raw) ?
                        new PhantomCrossings(raw[0].GetInt32(), raw[1].GetInt32(), motion.GetProperty("add").GetInt32(),
                            motion.GetProperty("remove").GetInt32()) : default;
                    if (crossings != targetPairs) throw new InvalidDataException($"World pairs {index}: {crossings} vs {targetPairs}.");
                    check("B6F9F0 phantom crossings", crossings.Added, targetPairs.Added, 0);
                }
                else scene = scene.Apply(new(step.GetProperty("word").GetUInt32(), true));
                var expected = step.GetProperty("changes").EnumerateArray()
                    .Where(e => e[0].GetString() != "agents").Select(e => (e[0].GetString()!, e[1].GetInt32()));
                if (!changes.SequenceEqual(expected)) throw new InvalidDataException($"Phantom refresh order {index}.");
                check(moved ? "B6F9F0 phantom crossings" : "B57710 phantom refresh",
                    changes.Count, step.GetProperty("changes").GetArrayLength()-(moved ? 0 : 1), 0);
                void Order(string key)
                {
                    if (!cache.Select(b => ids[b]).SequenceEqual(step.GetProperty(key).Deserialize<int[]>()!))
                        throw new InvalidDataException($"Phantom refresh {index} {key}.");
                }
                Order("before");
                check(moved ? "B6F9F0 phantom crossings" : "B57710 phantom refresh",
                    cache.Dirty ? 1 : 0, step.GetProperty("dirty").GetInt32(), 0);
                check(moved ? "10CA760 tilt height" : "104FB60 refreshed rays", QuadrupedTilt.SampleHeight(new(0, 0, .75f), scene.LocalTiltFraction),
                    step.GetProperty("height").GetSingle(), 0);
                var hit = caster.Cast(new(new(0, 0, 24), new(0, 0, -16), null));
                float[]? v = step.GetProperty("hit").Deserialize<float[]>();
                FootRayHit? target = v == null ? null : new(v[0], new(v.AsSpan(1)));
                if (hit != target) throw new InvalidDataException($"Refreshed ray {index}: {hit} vs {target}.");
                Order("after");
                VerifyCasts(visits, step.GetProperty("trace"), index++);
            }
        }
    }

    private static Matrix4x4 CollisionFrame(JsonElement value)
    {
        var m = value.Deserialize<float[]>()!;
        return new(m[0],m[1],m[2],0, m[3],m[4],m[5],0, m[6],m[7],m[8],0, m[9],m[10],m[11],1);
    }

    private static void CapsuleBoxSeeds(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var row in cases.EnumerateArray())
        {
            var a = CollisionFrame(row.GetProperty("a"));
            var b = CollisionFrame(row.GetProperty("b"));
            ProxyCapsule capsule = new(SweepVector(row.GetProperty("start")), SweepVector(row.GetProperty("end")), .25f);
            ProxyBox box = new(b, SweepVector(row.GetProperty("half")), .025f);
            var seed = CapsuleBoxCache.Create(capsule, a, box, out var u, out var v);
            var directions = row.GetProperty("directions");
            var native = row.GetProperty("seed").Deserialize<int[]>()!;
            if (CapsuleBoxCache.Relative(a,b) != CollisionFrame(row.GetProperty("relative")) ||
                u != SweepVector(directions[0]) || v != SweepVector(directions[1]) ||
                native is not [_, _, 0, 0, 1, 1, 0xf2, 0])
                throw new InvalidDataException($"Capsule-box seed {seed}: {u}, {v}, {row}");
            check("B3B730 capsule support", seed.CapsuleId, native[0], 0);
            check("B37060 box support", seed.BoxId, native[1], 0);
        }
    }

    private static void PenetrationTrace(int index, CapsuleBoxTrace trace, JsonElement sample,
        Action<string, double, double, double> check)
    {
        static CapsuleBoxVertex Vertex(JsonElement v, int start = 0) =>
            new(v[start].GetInt32(), v[start+1].GetInt32(), SweepVector(v[start+2]));
        void Compare(string name, CapsuleBoxVertex[] vertices, JsonElement rows)
        {
            if (!vertices.SequenceEqual(rows.EnumerateArray().Select(v => Vertex(v))))
                throw new InvalidDataException($"GSK {index} {name} {string.Join("; ", vertices)} vs {rows}");
            check(name, vertices.Length, rows.GetArrayLength(), 0);
        }
        Compare("C97D30 seed", trace.Seed, sample.GetProperty("seed"));
        var supports = sample.GetProperty("supports");
        for (int i = 0; i < trace.Supports.Count; i++)
        {
            var s = supports[i];
            var t = trace.Supports[i];
            if (t != (SweepVector(s[0]), SweepVector(s[1]), Vertex(s,2)))
                throw new InvalidDataException($"GSK {index} support {i}: {t} vs {s}");
            check("CC6280 penetration support", t.Vertex.B, s[3].GetInt32(), 0);
        }
        var hulls = sample.GetProperty("hulls");
        var walk = sample.GetProperty("walk");
        if (trace.Supports.Count != supports.GetArrayLength() || trace.Hulls.Count != hulls.GetArrayLength() ||
            trace.Walk.Count != walk.GetArrayLength() || sample.GetProperty("status").GetInt32() != 0)
            throw new InvalidDataException($"GSK {index} counts {trace.Supports.Count}/{trace.Hulls.Count}/{trace.Walk.Count}");
        for (int i = 0; i < trace.Hulls.Count; i++) Compare("CC8D50 hull", trace.Hulls[i], hulls[i]);
        for (int i = 0; i < trace.Walk.Count; i++)
        {
            var points = trace.Walk[i].Select(v => v.Delta);
            if (!points.SequenceEqual(walk[i].EnumerateArray().Select(v => SweepVector(v))))
                throw new InvalidDataException($"GSK {index} projection {i}");
            check("CC5FC0 projection", trace.Walk[i].Length, walk[i].GetArrayLength(), 0);
        }
        Compare("CC6055 face", trace.Walk[^1], sample.GetProperty("face"));
    }

    private static void CapsuleBoxContacts(JsonElement cases, Action<string, double, double, double> check)
    {
        static CapsuleBoxFeatures Features(JsonElement pair)
        {
            var ids = pair.Deserialize<int[][]>()!;
            int[] v = [.. ids[0], .. ids[1], 0, 0];
            return new(v[0], v[1], v[2], v[3], ids[0].Length, ids[1].Length);
        }

        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var frame = CollisionFrame(row.GetProperty("a"));
            ProxyCapsule capsule = new(SweepVector(row.GetProperty("start")), SweepVector(row.GetProperty("end")), .25f);
            ProxyBox box = new(CollisionFrame(row.GetProperty("b")), SweepVector(row.GetProperty("half")), .025f);
            CapsuleBoxFeatures cache = new(CapsuleBoxCache.Create(capsule, frame, box));
            if (row.TryGetProperty("warm", out var warm))
            {
                var ids = warm.Deserialize<int[]>()!;
                cache = new(ids[0], ids[1], ids[2], ids[3], ids[4], ids[5]);
            }
            foreach (var sample in row.GetProperty("samples").EnumerateArray())
            {
                frame.Translation = SweepVector(sample.GetProperty("position"));
                var passes = sample.GetProperty("passes");
                int pass = 0, reductions = 0;
                bool hasTetra = sample.TryGetProperty("tetra", out var tetra);
                bool penetration = sample.TryGetProperty("penetration", out _);
                CapsuleBoxTrace? trace = penetration ? new() : null;
                var search = CapsuleBoxSearch.Select(capsule, frame, box, cache, p =>
                {
                    if (pass >= passes.GetArrayLength()) throw new InvalidDataException($"Extra pass {index}: {sample}");
                    var q = passes[pass++];
                    if (p.DroppedCorner is { } drop)
                    {
                        var reduction = tetra[reductions++];
                        if (reduction[0].GetInt32() != pass-1 || p.NearTie != reduction[1].GetBoolean())
                            throw new InvalidDataException($"GSK {index}:{pass} tetrahedron route");
                        check(p.NearTie ? "C98FD0 tied faces" : "C98D80 face ranking", drop, reduction[2].GetInt32(), 0);
                    }
                    var ids = q[0].Deserialize<int[][]>()!;
                    if (!p.Capsule.SequenceEqual(ids[0]) || !p.Box.SequenceEqual(ids[1]) ||
                        (q.GetArrayLength() == 1 ? p.Reduced != null :
                         p.Reduced != Features(q[1]) || p.Axis != SweepVector(q[2]) || p.SkipCapsule != (q[3].GetInt32() != 0)))
                        throw new InvalidDataException($"GSK {index}:{pass} {JsonSerializer.Serialize(p)} {p.Axis} vs {sample}");
                    check("C95B84 GSK support", p.Capsule.Length + p.Box.Length, ids[0].Length + ids[1].Length, 0);
                }, trace);
                if (trace != null)
                {
                    PenetrationTrace(index, trace, sample, check);
                    if (search.PenetrationAxis != -SweepVector(sample.GetProperty("normal")))
                        throw new InvalidDataException($"GSK {index} penetration axis");
                }
                if (reductions != (hasTetra ? tetra.GetArrayLength() : 0) ||
                    pass != passes.GetArrayLength() || penetration != search.PenetrationAxis.HasValue ||
                    search.Change != sample.GetProperty("changed").GetBoolean() ||
                    search.Features != Features(sample.GetProperty("features")))
                    throw new InvalidDataException($"GSK search {index}: {search} vs {sample}");
                check("C95A90 GSK selection", pass, passes.GetArrayLength(), 0);
                index++;
                var features = search.Features;
                var axis = SweepVector(sample.GetProperty("axis"));
                var result = features.Publish(capsule, frame, box, sample.GetProperty("tolerance").GetSingle(),
                    search.PenetrationAxis);
                var plane = sample.GetProperty("plane");
                Vector3? edge = sample.TryGetProperty("edge", out var e) ? SweepVector(e) : null;
                ProxyClosestPoint? expected = sample.TryGetProperty("hit", out var h)
                    ? new(SweepVector(h), SweepVector(h, 3), h[6].GetSingle()) : null;
                if (result.Axis != axis || result.Edge != edge || result.Hit != expected ||
                    result.LocalPlane != new Vector4(SweepVector(plane), plane[3].GetSingle()))
                    throw new InvalidDataException($"GSK publication {features}: {result} vs {sample}");
                check("C977D0 GSK publication", result.LocalPlane.W, plane[3].GetSingle(), 0);
                if (search.Change) cache = features.Store(cache);
                var saved = sample.GetProperty("cache").Deserialize<int[]>()!;
                if (saved is not [_, _, _, _, _, _, 0xf2, 0] ||
                    cache != new CapsuleBoxFeatures(saved[0], saved[1], saved[2], saved[3], saved[4], saved[5]))
                    throw new InvalidDataException($"GSK writeback {cache} vs {sample}");
                check("C980D0 GSK cache", cache.V0, saved[0], 0);
            }
        }
    }

    private static int CastDeliveries(JsonElement row, int index, ProxyCastHit? hit)
    {
        var emitted = row.GetProperty("emitted");
        int calls = 0;
        void Match(int kind, Vector3 position, Vector3 normal, float value)
        {
            if (calls >= emitted.GetArrayLength()) throw new InvalidDataException($"Extra cast hit {index}: {hit}, {row}");
            var target = emitted[calls++];
            var p = target[1];
            if (target[0].GetInt32() != kind || position != SweepVector(p) || normal != SweepVector(p, 3) ||
                value != p[6].GetSingle()) throw new InvalidDataException($"Cast {index}: {hit}, {row}");
        }
        if (hit is { } h)
        {
            if (h.Hits.Separation is { } d) Match(0, h.Position, h.Normal, d);
            if (h.Hits.Fraction is { } f) Match(1, h.SweptPosition!.Value, h.SweptNormal!.Value, f);
        }
        return calls;
    }

    private static void CastBoundaries(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var origin = new Vector3(1,2,3);
            var path = new Vector3(-2,0,0);
            var samples = row.GetProperty("samples");
            int count = 0;
            ProxyClosestPoint? Sample(Matrix4x4 frame, float range)
            {
                var sample = samples[count++];
                if (frame.Translation != SweepVector(sample[0])) throw new InvalidDataException($"Cast frame {index}: {row}");
                check("B3B650 supplied closest", range, sample[1].GetSingle(), 0);
                var p = sample[2];
                return p.ValueKind == JsonValueKind.Null ? null :
                    new ProxyClosestPoint(SweepVector(p), SweepVector(p, 3), p[6].GetSingle())
                        { UnweldedNormal = SweepVector(p, 7) };
            }
            ProxyLinearCast cast = new(Matrix4x4.CreateTranslation(origin),
                new(origin, origin+path, true), .5f, .01f, path, 2)
            {
                WeldNormal = row.GetProperty("weld").GetBoolean(),
                ScratchNormal = SweepVector(row.GetProperty("scratch"))
            };
            bool dispatcher = row.GetProperty("static").GetBoolean();
            int budget = row.GetProperty("budget").GetInt32();
            ProxyBody body = new(default, default, default, 5);
            var hit = dispatcher ? cast.IterateStatic(0, body, Sample, .0625f, budget)
                : cast.Iterate(0, body, Sample, .0625f, budget);
            if (count != samples.GetArrayLength()) throw new InvalidDataException($"Cast boundary {index}: {row}");
            check(dispatcher ? "CC2466 static normal" : "CC2089 instance normal",
                CastDeliveries(row, index, hit), row.GetProperty("emitted").GetArrayLength(), 0);
            index++;
        }
    }

    private static void LinearCastCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            float F(string key) => row.GetProperty(key).GetSingle();
            var basis = CollisionFrame(row.GetProperty("frame"));
            bool movingCapsule = row.TryGetProperty("a", out var first);
            bool targetCapsule = row.TryGetProperty("b", out var second);
            var samples = row.GetProperty("samples");
            var start = SweepVector(samples[0][0]);
            var path = SweepVector(row.GetProperty("path"));
            var initial = Matrix4x4.CreateTranslation(start);
            ProxyBox box = default;
            ProxyCapsule a = default, b = default;
            if (row.TryGetProperty("moving", out var moving))
            {
                var r = moving.Deserialize<float[]>()!;
                initial = new(r[0],r[1],r[2],0, r[3],r[4],r[5],0, r[6],r[7],r[8],0, start.X,start.Y,start.Z,1);
                if (movingCapsule) a = ReadCapsule(first);
                if (targetCapsule) b = ReadCapsule(second);
            }
            CapsuleTriangleAgent? triangle = null;
            var welding = Welding(row);
            if (row.TryGetProperty("vertices", out var v))
                triangle = new(a, new(SweepVector(v), SweepVector(v, 3), SweepVector(v, 6), F("convex")), basis);
            else if (!targetCapsule) box = new(basis, SweepVector(row.GetProperty("half")), F("convex"));
            bool dispatcher = row.TryGetProperty("static", out _);
            CapsuleBoxAgent? agent = movingCapsule && !targetCapsule && triangle == null && !dispatcher ? new(a, initial, box) : null;
            ProxyLinearCast cast = new(initial,
                new(start, start+path, row.GetProperty("collect").GetBoolean()), F("tolerance"), F("extra"), path, F("length"))
                { WeldNormal = welding != null };
            int count = 0;
            ProxyClosestPoint? Sample(Matrix4x4 frame, float range)
            {
                var target = samples[count++];
                ProxyClosestPoint? value;
                if (triangle != null) value = welding is { } weld ? triangle.WeldedClosest(frame, range, weld, true, out _)
                    : triangle.Closest(frame, range);
                else if (agent != null)
                {
                    value = agent.Closest(frame, range);
                    var saved = target[3].Deserialize<int[]>()!;
                    if (saved is not [_, _, _, _, _, _, 0xf2, 0] ||
                        agent.Cache != new CapsuleBoxFeatures(saved[0], saved[1], saved[2], saved[3], saved[4], saved[5]))
                        throw new InvalidDataException($"Cast cache {index}:{count}: {agent.Cache} vs {row}");
                }
                else if (movingCapsule && !targetCapsule) value = ProxyClosestPoint.CapsuleBox(a, frame, box, range);
                else if (movingCapsule)
                {
                    value = a.Closest(frame, b, basis, range, out var pair);
                    var segment = target[3][1];
                    if (pair.First != SweepVector(segment) || pair.Delta != SweepVector(segment, 3) ||
                        pair.Features != target[3][0].GetInt32())
                        throw new InvalidDataException($"Segment pair {index}:{count}: {pair} vs {target[3]}: {row}");
                    check("C01870 segment pair", pair.SquaredDistance, segment[6].GetSingle(), 0);
                }
                else if (targetCapsule)
                {
                    value = b.Sphere(frame.Translation, F("radius"), basis, range, out var point, out int feature);
                    if (point != SweepVector(target[3][1]))
                        throw new InvalidDataException($"Segment projection {index}:{count}: {point} vs {target[3]}: {row}");
                    check("C01AC0 point on segment", feature, target[3][0].GetInt32(), 0);
                }
                else value = ProxyClosestPoint.SphereBox(frame.Translation, F("radius"), box, range);
                var p = target[2];
                ProxyClosestPoint? expected = p.ValueKind == JsonValueKind.Null ? null :
                    new(SweepVector(p), SweepVector(p, 3), p[6].GetSingle());
                if (frame.Translation != SweepVector(target[0]) || value != expected)
                    throw new InvalidDataException($"Closest {index}:{count}: {value} vs {expected} at {frame.Translation}: {row}");
                string metric = (movingCapsule, targetCapsule) switch
                {
                    (true, false) when welding != null => dispatcher ? "C85452 welded casts" : "C85161 welded casts",
                    (true, false) when triangle != null => dispatcher ? "C85210 triangle casts" : "C84F40 triangle casts",
                    (true, false) => dispatcher ? "CC2B00 static capsule-box" : "CC29A0 capsule-box closest",
                    (true, true) => dispatcher ? "C84590 static capsules" : "C84390 capsule closest",
                    (false, true) => dispatcher ? "C81FF0 static sphere-capsule" : "C81C70 sphere-capsule closest",
                    _ => dispatcher ? "C86DA0 static sphere-box" : "C86A90 sphere-box closest"
                };
                check(metric, range, target[1].GetSingle(), 0);
                return value;
            }
            int budget = row.GetProperty("iterations").GetInt32();
            ProxyBody body = new(default, default, default, 5);
            var hit = dispatcher ? cast.IterateStatic(0, body, Sample, F("epsilon"), budget, F("early"))
                : cast.Iterate(0, body, Sample, F("epsilon"), budget, F("early"));
            if (count != samples.GetArrayLength()) throw new InvalidDataException($"Cast {index} sample count: {row}");
            check(dispatcher ? "CC2120 static cast" :
                row.TryGetProperty("penetration", out _) ? "CC1D30 core cast" : "CC1D30 iterative cast",
                CastDeliveries(row, index, hit), row.GetProperty("emitted").GetArrayLength(), 0);
            index++;
        }
    }

    private static void SweepPairCases(JsonElement cases, Action<string, double, double, double> check)
    {
        var handles = Enumerable.Range(0, 128).Select(_ => new object()).ToArray();
        List<SweepPair<object>> Pairs(JsonElement pairs) => pairs.EnumerateArray()
            .Select(p => new SweepPair<object>(handles[p[0].GetInt32()], handles[p[1].GetInt32()])).ToList();
        foreach (var row in cases.EnumerateArray())
        {
            var added = Pairs(row[0]);
            var removed = Pairs(row[1]);
            AxisSweep<object>.CancelPairs(added, removed);
            check("C03D90 pair cancellation", added.SequenceEqual(Pairs(row[2])) ? 1 : 0, 1, 0);
            check("C03D90 pair cancellation", removed.SequenceEqual(Pairs(row[3])) ? 1 : 0, 1, 0);
        }
    }

    private static void SweepCases(JsonElement cases, Action<string, double, double, double> check)
    {
        foreach (var row in cases.EnumerateArray())
        {
            var sweep = NewSweep<object>(row);
            Dictionary<int, object> handles = [];
            foreach (var op in row.GetProperty("ops").EnumerateArray())
            {
                var ids = op[1].Deserialize<int[]>()!;
                List<SweepPair<object>> added = [], removed = [];
                for (int i = 0; i < ids.Length; i++)
                {
                    if (op[0].GetString() == "add") handles.Add(ids[i], new());
                    var h = handles[ids[i]];
                    switch (op[0].GetString())
                    {
                        case "add": added.AddRange(sweep.Add(h, SweepBox(op[2][i])).Select(t => new SweepPair<object>(h, t))); break;
                        case "remove": removed.AddRange(sweep.Remove(h).Select(t => new SweepPair<object>(h, t))); break;
                        case "move": sweep.Move(h, SweepBox(op[2][i]), added, removed); break;
                        case "query": added.AddRange(sweep.Query(h).Select(t => new SweepPair<object>(h, t))); break;
                        default: throw new InvalidDataException($"Unknown sweep operation {op}.");
                    }
                    if (op[3].GetArrayLength() > 0)
                        for (int k = 0; k < 6; k++)
                            check("C08250/C0A2F0 sweep endpoints", sweep.Endpoints(h)[k], op[3][i][k].GetInt32(), 0);
                }
                void Pairs(List<SweepPair<object>> actual, JsonElement expected)
                {
                    check("C11660/C0A2F0 sweep pairs", actual.Count, expected.GetArrayLength(), 0);
                    for (int i = 0; i < actual.Count; i++)
                        check("C11660/C0A2F0 sweep pairs", actual[i].Moving == handles[expected[i][0].GetInt32()] &&
                            actual[i].Other == handles[expected[i][1].GetInt32()] ? 1 : 0, 1, 0);
                }
                Pairs(added, op[4]);
                Pairs(removed, op[5]);
                check("C09300 sweep slots", sweep.Count, op[6].GetArrayLength(), 0);
                for (int i = 0; i < sweep.Count; i++)
                    check("C09300 sweep slots", sweep[i] == handles[op[6][i].GetInt32()] ? 1 : 0, 1, 0);
            }
        }
    }

    private static void PhantomContactCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            List<(int, FootRay)> visits = [];
            var input = row.GetProperty("scene");
            var source = RayScene(input, (id, segment) => visits.Add((id, segment)));
            var keys = row.GetProperty("keys").Deserialize<uint[]>()!;
            var cache = new FootPhantomContacts();
            var scene = source with
            {
                Phantom = cache, CollisionFilter = new(), LocalQuery = ray => visits.Add((-2, ray))
            };
            SkyrimFootCaster caster = new(() => scene);
            foreach (var op in row.GetProperty("ops").EnumerateArray())
            {
                visits.Clear();
                int j = op[1].GetInt32();
                var shape = j == input.GetProperty("missing").GetInt32() ? null : source.Phantom![j];
                void Match(int actual, int expected) => check("B66850 phantom overlaps", actual, expected, 0);
                switch (op[0].GetString())
                {
                    case "add": case "veto": cache.Add(new(keys[j], shape), op[0].GetString() == "add"); break;
                    case "remove": Match(cache.Remove(shape) switch { true => 1, false => 0, null => 2 }, op[2].GetInt32()); break;
                    case "sort": cache.EnsureOrder(); break;
                    case "foot":
                        var hit = caster.Cast(new(new(0, 0, 24), new(0, 0, -16), null));
                        float[]? v = op[2].Deserialize<float[]>();
                        FootRayHit? expected = v == null ? null : new(v[0], new(v.AsSpan(1)));
                        if (hit != expected) throw new InvalidDataException($"Phantom ray {index}: {hit} vs {expected}.");
                        break;
                    case "tilt":
                        check("10CA760 tilt height", QuadrupedTilt.SampleHeight(new(0, 0, .75f), scene.LocalTiltFraction),
                            op[2].GetSingle(), 0);
                        break;
                    default: throw new InvalidDataException($"Unexpected phantom operation {op}.");
                }
                VerifyCasts(visits, op[6], index++);
                Match(cache.Contains(shape) ? 1 : 0, op[3].GetInt32());
                Match(cache.Dirty ? 1 : 0, op[4].GetInt32());
                Match(cache.Count, op[5].GetArrayLength());
                for (int i = 0; i < cache.Count; i++)
                    check("B66660 phantom order", ReferenceEquals(cache[i], source.Phantom![op[5][i].GetInt32()]) ? 1 : 0, 1, 0);
            }
        }
    }

    private static void TiltRayCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            List<(int, FootRay)> visits = [];
            var scene = RayScene(row.GetProperty("scene"), (id, segment) => visits.Add((id, segment))) with
            {
                CollisionFilter = new() { ControllerMask = row.GetProperty("mask").GetUInt64() }
            };
            Vector3 start = new(row.GetProperty("start").Deserialize<float[]>()!);
            float z = QuadrupedTilt.SampleHeight(start, (a, b) =>
            {
                visits.Add((scene.Rigid == null ? -2 : -3, new(a, b, scene.ControllerFilter)));
                return scene.LocalTiltFraction(a, b);
            });
            VerifyCasts(visits, row.GetProperty("calls"), index++);
            check(row.GetProperty("scene").TryGetProperty("mixed", out _) ? "10CA760 mixed tilt" : "10CA760 tilt height",
                z, row.GetProperty("end")[2].GetSingle(), 0);
        }
    }

    private static void CollisionFilterCases(JsonElement cases, Action<string, double, double, double> check)
    {
        var filter = new SkyrimCollisionFilter();
        var caster = new SkyrimFootCaster(() => FootRayScene.FromReference(null, null) with { CollisionFilter = filter });
        foreach (var row in cases.EnumerateArray())
        {
            var op = row.GetProperty("op");
            if (op.GetArrayLength() > 0)
                switch (op[0].GetString())
                {
                    case "pair": filter.SetPair(op[1].GetInt32(), op[2].GetInt32(), op[3].GetInt32() != 0); break;
                    case "layer": filter.SetLayer(op[1].GetInt32(), op[2].GetUInt64()); break;
                    case "controller": filter.ControllerMask = op[1].GetUInt64(); break;
                    case "foot":
                        if (caster.Cast(default) != null) throw new InvalidDataException("Unexpected hit.");
                        break;
                    default: throw new InvalidDataException($"Filter operation {op}.");
                }
            var layers = row.GetProperty("layers").Deserialize<ulong[]>()!;
            if (filter.Layers.Length != layers.Length) throw new InvalidDataException($"Layer count after {op}.");
            for (int i = 0; i < layers.Length; i++)
                check("107CB70 collision masks", filter.Layers[i] == layers[i] ? 1 : 0, 1, 0);
            foreach (var q in row.GetProperty("queries").EnumerateArray())
                check("107C870 collision filter", filter.Allows(q[0].GetUInt32(), q[1].GetUInt32()) ? 1 : 0,
                    q[2].GetInt32(), 0);
        }
    }

    private static void RoundRayCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var shape = row[0];
            bool capsule = shape.GetArrayLength() == 7;
            FootRay ray = new(SweepVector(row[1]), SweepVector(row[2]), null);
            float limit = row[3].GetSingle();
            int feature = -1;
            var actual = capsule
                ? ProxyRay.Capsule(ray, new(SweepVector(shape), SweepVector(shape,3), shape[6].GetSingle()), out feature, limit)
                : ProxyRay.Sphere(ray, shape[0].GetSingle(), limit);
            FootRayHit? expected = row[4].ValueKind == JsonValueKind.Null ? null :
                new(row[4][3].GetSingle(), SweepVector(row[4]));
            if (actual != expected || feature != (expected.HasValue ? row[4][4].GetInt32() : -1))
                throw new InvalidDataException($"Round ray {index}: {actual}, feature {feature} vs {row}");
            check(capsule ? "B3B8F0 capsule rays" : "B3A9F0 sphere rays",
                actual?.Fraction ?? -1, expected?.Fraction ?? -1, 0);
            index++;
        }
    }

    private static void BoxRayCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 Point(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        foreach (var row in cases.EnumerateArray())
        {
            var box = FootRayShape.Box(0, new(Matrix4x4.Identity, Point(row[0]), row[0][3].GetSingle()));
            var actual = box.Cast(new(Point(row[1]), Point(row[2]), null));
            FootRayHit? expected = row[3].ValueKind == JsonValueKind.Null ? null :
                new(row[3][3].GetSingle(), Point(row[3]));
            if (actual != expected) throw new InvalidDataException($"Box ray {actual} vs {row}.");
            check("B37200 box rays", actual?.Fraction ?? -1, expected?.Fraction ?? -1, 0);
        }
    }

    private static FootRayScene RayScene(JsonElement row, Action<int, FootRay> visit)
    {
        static FootRayHit? Hit(JsonElement hit) => hit.ValueKind == JsonValueKind.Null ? null :
            new(hit[0].GetSingle(), new Vector3(hit[1].Deserialize<float[]>()!));
        var bodies = row.GetProperty("shapes").EnumerateArray().Select((s, i) =>
        {
            var m = s[1].Deserialize<float[]>()!;
            Matrix4x4 transform = new(m[0], m[1], m[2], 0, m[3], m[4], m[5], 0,
                m[6], m[7], m[8], 0, m[9], m[10], m[11], 1);
            uint filter = s[0].GetUInt32();
            FootRayShape? shape = null;
            if (row.TryGetProperty("boxes", out var boxes) && boxes.GetBoolean())
            {
                var b = s[2].Deserialize<float[]>()!;
                shape = b.Length switch
                {
                    1 => FootRayShape.Sphere(filter, transform, b[0]),
                    4 => FootRayShape.Box(filter, new(transform, new Vector3(b), b[3])),
                    7 => FootRayShape.Capsule(filter, transform, new(new Vector3(b), new Vector3(b.AsSpan(3)), b[6])),
                    12 => FootRayShape.Triangle(filter, transform, ReadTriangle(s[2])),
                    _ => throw new InvalidDataException("Unknown ray geometry.")
                };
            }
            return new FootRayShape(filter, transform, ray =>
            {
                visit(i, ray);
                return shape == null ? Hit(s[2]) : shape.Cast(ray);
            });
        }).ToArray();
        FootRigidContacts? rigid = null;
        if (row.TryGetProperty("motion", out var motion))
        {
            var keys = row.GetProperty("keys");
            int missing = row.GetProperty("missing").GetInt32();
            rigid = new(bodies.Select((body, j) => new FootRayContact(keys[j].GetUInt32(), j == missing ? null : body)),
                motion.GetInt32() == 5);
        }
        FootRayScene controller = new(row.GetProperty("race").Deserialize<uint?>() ?? 0, row.GetProperty("filter").GetUInt32(),
            row.GetProperty("proxy").GetBoolean() ? bodies : null,
            row.GetProperty("world").GetBoolean() ? _ => Hit(row.GetProperty("worldHit")) : null) { Rigid = rigid };
        if (!row.TryGetProperty("source", out var source)) return controller;
        FootRayNode? Node(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Null) return null;
            FootRayCollision? collision = null;
            if (node[0].ValueKind != JsonValueKind.Null)
                collision = node[0].GetInt64() < 0 ? new(0, null) : new(node[0].GetUInt32(), controller.World);
            return new(collision, node[1].EnumerateArray().Select(Node).ToArray());
        }
        bool attached = source.GetString() == "controller";
        return FootRayScene.FromReference(attached ? controller : null, source.GetString() == "missing" ? null :
            () => attached ? throw new InvalidDataException("Unexpected Get3D.") : Node(row.GetProperty("root")));
    }

    private static int QueryTarget(SkyrimFootCaster caster) => caster.UsedPhantom ? -2 : caster.UsedRigid ? -3 : -1;

    private static void FootCastCases(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        int index = 0;
        FootRayScene scene = null!;
        SkyrimFootCaster caster = new(() => scene);
        foreach (var row in cases.EnumerateArray())
        {
            var trace = row.GetProperty("trace");
            void Visit(int n, int target, FootRay ray)
            {
                var call = trace[n];
                var expected = new FootRay(V(call[1]), V(call[1], 3), call[1][6].GetUInt32());
                if (target != call[0].GetInt32() || ray != expected)
                    throw new InvalidDataException($"Foot cast {index}:{n} {target} {ray} vs {call}.");
                check(caster.UsedRigid ? "10542D0 rigid contacts" : "1096BD0 foot candidates",
                    target, call[0].GetInt32(), 0);
            }
            int visits = 0;
            scene = RayScene(row, (id, segment) => Visit(++visits, id, segment));
            if (row.TryGetProperty("resolved", out var resolved))
            {
                check("54B280 reference fallback", scene.ControllerFilter >> 16, resolved[0].GetUInt32(), 0);
                check("54B280 reference fallback", scene.RaceFlags >> 17 & 1, resolved[1].GetUInt32(), 0);
            }
            var ray = row.GetProperty("ray");
            var hit = caster.Cast(new(V(ray), V(ray, 3), row.GetProperty("mask").Deserialize<uint?>()));
            if (caster.LastQuery is { } query) Visit(0, QueryTarget(caster), query);
            var result = row.GetProperty("hit");
            FootRayHit? expected = result.ValueKind == JsonValueKind.Null ? null : new(result[0].GetSingle(), V(result, 1));
            if (hit != expected || visits + (caster.LastQuery.HasValue ? 1 : 0) != trace.GetArrayLength())
                throw new InvalidDataException($"Foot cast {index} {hit} vs {expected}: {trace}.");
            check(row.TryGetProperty("mixed", out _) ? "54AF00 mixed ray" : "54AF00 cached ray",
                caster.AnyHit ? 1 : 0, row.GetProperty("latched").GetInt32(), 0);
            if (++index % 4 == 0) caster.ClearHits();
        }
    }

    private static FootRayHit? TraceCast(SkyrimFootCaster caster, FootRay ray, List<(int, FootRay)> visits)
    {
        int next = visits.Count;
        var hit = caster.Cast(ray);
        if (caster.LastQuery is { } query)
            visits.Insert(next, (QueryTarget(caster), query));
        return hit;
    }

    private static void VerifyCasts(List<(int, FootRay)> visits, JsonElement trace, int index)
    {
        if (visits.Count != trace.GetArrayLength())
            throw new InvalidDataException($"Driver routing {index}: {visits.Count} vs {trace.GetArrayLength()}.");
        for (int j = 0; j < visits.Count; j++)
        {
            var (id, ray) = visits[j];
            var t = trace[j][1];
            var v = t.Deserialize<float[]>()!;
            if (trace[j][0].GetInt32() != id || ray != new FootRay(new(v), new(v.AsSpan(3)), t[6].GetUInt32()))
                throw new InvalidDataException($"Driver query {index}:{j}: {id}, {ray} vs {trace[j]}.");
        }
    }

    private static void DriverLegs(hkbFootIkDriverInfo info, int count, float limit)
    {
        for (int j = 0; j < count; j++)
            info.m_legs.Add(new()
            {
                m_hipIndex = (short)(1+3*j), m_kneeIndex = (short)(2+3*j), m_ankleIndex = (short)(3+3*j),
                m_footEndLS = new(0, 1, -4, 0), m_kneeAxisLS = new(1, 0, 0, 0),
                m_footPlantedAnkleHeightMS = 10, m_footRaisedAnkleHeightMS = 16,
                m_maxAnkleHeightMS = 60, m_minAnkleHeightMS = -10, m_maxKneeAngleDegrees = 179,
                m_maxAnkleAngleDegrees = limit
            });
    }

    private static void FootDriverCases(JsonElement cases, Action<string, double, double, double> check)
    {
        int index = 0;
        foreach (var spec in cases.EnumerateArray())
        {
            int count = spec.GetProperty("count").GetInt32();
            var gains = spec.GetProperty("gains").Deserialize<float[]>()!;
            var rig = new Skeleton { Name = "scene", Bones = spec.GetProperty("reference").EnumerateArray()
                .Select((v, i) => new Bone(i.ToString(), i%3 == 1 ? 0 : i-1, Read(v))).ToArray() };
            bool locked = spec.GetProperty("lock").GetBoolean();
            hkbFootIkDriverInfo info = new()
            {
                m_legs = [], m_lockFeetWhenPlanted = locked, m_useCharacterUpVector = !locked,
                m_verticalOffset = spec.GetProperty("offset").GetSingle(),
                m_originalGroundHeightMS = spec.TryGetProperty("ground", out var ground) ? ground.GetSingle() : 0,
                m_raycastDistanceUp = 16, m_raycastDistanceDown = 12, m_collisionFilterInfo = 34
            };
            DriverLegs(info, count, spec.GetProperty("limit").GetSingle());
            if (spec.TryGetProperty("width", out var width))
            {
                info.m_isQuadrupedNarrow = width.ValueKind != JsonValueKind.Null;
                info.m_forwardAlignFraction = spec.GetProperty("forward").GetSingle();
                info.m_sidewaysAlignFraction = spec.GetProperty("sideways").GetSingle();
                info.m_sidewaysSampleWidth = info.m_isQuadrupedNarrow ? width.GetSingle() : 0;
            }
            SceneFootDriver driver = new(rig, info, new FootAxes(Vector3.UnitY, Vector3.UnitX));
            foreach (var row in spec.GetProperty("rows").EnumerateArray())
            {
                int calls = 0;
                var rays = row.GetProperty("calls");
                FootRayHit? Cast(FootRay ray)
                {
                    static Vector3 V(JsonElement v) => new(v.Deserialize<float[]>()!);
                    var args = rays[calls];
                    if (ray.Filter != args[2].GetUInt32() || ray.From != V(args[0]) || ray.To != V(args[1]))
                        throw new InvalidDataException($"Driver ray {index}:{calls}: {ray} vs {args}.");
                    var hit = row.GetProperty("hits")[calls++];
                    return hit.ValueKind == JsonValueKind.Null ? null : new(hit[0].GetSingle(), V(hit[1]));
                }
                var pose = row.GetProperty("local").EnumerateArray().Select(Read).ToArray();
                var output = row.GetProperty("pose");
                var world = Read(row.GetProperty("world"));
                var fraction = row.GetProperty("fraction");
                FootControlTrack? track = fraction.ValueKind == JsonValueKind.Null ? null : new(gains, fraction.GetSingle());
                FootProbeScratch? scratch = null;
                if (row.TryGetProperty("scratch", out var slots))
                {
                    Vector3? Slot(int i) => slots[i].ValueKind == JsonValueKind.Null ? null :
                        new Vector3(slots[i].Deserialize<float[]>()!);
                    scratch = new() { Right = Slot(0), Left = Slot(1) };
                }
                var valid = row.TryGetProperty("valid", out var bits) ? bits.Deserialize<bool[]>() : null;
                SceneFootPass pass = new(true, row.GetProperty("dt").GetSingle(), world);
                Func<FootRay, FootRayHit?>? cast = Cast;
                SkyrimFootCaster? provider = null;
                List<(int, FootRay)> visits = [];
                if (row.TryGetProperty("scene", out var scene))
                {
                    bool Flag(string name) => row.GetProperty(name).GetBoolean();
                    driver.SetDisabled(Flag("disabled"));
                    pass = pass with { HasTrack12Driver = Flag("attached"),
                        Track12Fraction = row.GetProperty("track12").Deserialize<float?>() };
                    var source = RayScene(scene, (id, segment) => visits.Add((id, segment)));
                    provider = new(() => source);
                    FootRayHit? Fallback(FootRay ray) => Flag("character")
                        ? throw new InvalidDataException("World selected before character.") : Cast(ray);
                    cast = SceneFootDriver.ResolveCaster(Flag("registered") ? provider : null,
                        Flag("character") ? Cast : null, Flag("fallback") ? Fallback : null);
                    if (Flag("registered"))
                    {
                        if (cast != provider.Cast) throw new InvalidDataException("Registered provider was not selected.");
                        cast = ray => TraceCast(provider, ray, visits);
                    }
                }
                var result = driver.Step(pass, pose, track, cast, scratch,
                    row.TryGetProperty("characterScale", out var scale) ? scale.GetSingle() : 1, valid);
                if (provider != null)
                {
                    VerifyCasts(visits, row.GetProperty("trace"), index);
                    if (driver.ErrorTranslation != new Vector3(row.GetProperty("translation").Deserialize<float[]>()!))
                        throw new InvalidDataException($"Driver routing {index}: {visits.Count}, {driver.ErrorTranslation} vs {row}.");
                    check("AD2426 scene routes", provider.AnyHit ? 1 : 0, row.GetProperty("latched").GetInt32(), 0);
                }
                if (row.TryGetProperty("mask", out var mask))
                {
                    uint expected = mask.GetUInt32();
                    if (result != null && expected != uint.MaxValue)
                        throw new InvalidDataException($"Driver did not mark output dense at {index}.");
                    for (int j = 0; j < pose.Length; j++)
                        check("AD84B0 driver validity", valid == null || valid[j] ? 1 : 0, (expected >> j) & 1, 0);
                }
                if ((result != null) != (track is { Fraction: > 0 } && cast != null && !driver.Disabled) ||
                    (result?.World ?? world) != Read(output[0]) || calls != rays.GetArrayLength() ||
                    driver.Error != row.GetProperty("error").GetSingle())
                    throw new InvalidDataException($"Driver cycle {index}: {result} vs {row}.");
                check("AD3F75 driver feedback", driver.Error, row.GetProperty("error").GetSingle(), 0);
                for (int j = 0; j < count; j++)
                {
                    var leg = row.GetProperty("legs")[j];
                    Vector4 point = default;
                    if (row.TryGetProperty("points", out var points))
                    {
                        point = new(new Vector3(points[j].Deserialize<float[]>()!), 0);
                        var normal = new Vector3(row.GetProperty("normals")[j].Deserialize<float[]>()!);
                        if (driver.Normals[j] != normal)
                            throw new InvalidDataException($"Driver normal {index}:{j}: {driver.Normals[j]} vs {normal}.");
                        check("AD2FD7 driver points", Vector4.Distance(driver.Feedback.Span[j].GroundPosition, point), 0, 0);
                    }
                    if (driver.Feedback.Span[j] != new LegFeedback(point, leg[0].GetSingle(),
                            leg[1].GetInt32() != 0, leg[2].GetInt32() != 0))
                        throw new InvalidDataException($"Driver leg {index}:{j}: {driver.Feedback.Span[j]} vs {leg} at {point}.");
                }
                for (int j = 0; j < pose.Length; j++)
                {
                    var expected = Read(output[j+2]);
                    if (pose[j] != expected)
                        throw new InvalidDataException($"Driver pose {index}:{j}: {pose[j]} vs {expected}.");
                    check("AD2300 driver locals", (pose[j].Rotation - expected.Rotation).Length(), 0, 0);
                }
                index++;
            }
        }
    }

    private static void FootModifiers(JsonElement cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        foreach (var spec in cases.EnumerateArray())
        {
            int count = spec[0].GetInt32();
            var g = spec[2].Deserialize<float[]>()!;
            var node = new hkbFootIkModifier
            {
                m_legs = [], m_lockFeetWhenPlanted = spec[1].GetBoolean(), m_useCharacterUpVector = !spec[1].GetBoolean(),
                m_useTrackData = spec[5].GetBoolean(),
                m_raycastDistanceUp = 16, m_raycastDistanceDown = 12, m_collisionFilterInfo = 34,
                m_gains = Gains(g)
            };
            var parents = Enumerable.Range(0, count*3+1).Select(i => i % 3 == 1 ? 0 : i-1);
            if (spec.GetArrayLength() == 11)
            {
                parents = spec[7].Deserialize<int[]>()!;
                node.m_useCharacterUpVector = true;
                node.m_raycastDistanceUp = spec[8][0].GetSingle();
                node.m_raycastDistanceDown = spec[8][1].GetSingle();
                node.m_originalGroundHeightMS = spec[8][2].GetSingle();
                node.m_collisionFilterInfo = spec[9].GetUInt32();
                foreach (var f in spec[10].EnumerateArray())
                    node.m_legs.Add(new()
                    {
                        m_kneeAxisLS = new(V(f), 0), m_footEndLS = new(f[4].GetSingle(), f[5].GetSingle(), f[6].GetSingle(), 0),
                        m_ungroundedEvent = new() { m_id = f[8].GetInt32() },
                        m_footPlantedAnkleHeightMS = f[9].GetSingle(), m_footRaisedAnkleHeightMS = f[10].GetSingle(),
                        m_maxAnkleHeightMS = f[11].GetSingle(), m_minAnkleHeightMS = f[12].GetSingle(),
                        m_maxKneeAngleDegrees = f[13].GetSingle(), m_minKneeAngleDegrees = f[14].GetSingle(),
                        m_hipIndex = f[17].GetInt16(), m_kneeIndex = f[18].GetInt16(), m_ankleIndex = f[19].GetInt16()
                    });
            }
            else for (int j = 0; j < count; j++)
                node.m_legs.Add(new()
                {
                    m_hipIndex = (short)(1+3*j), m_kneeIndex = (short)(2+3*j), m_ankleIndex = (short)(3+3*j),
                    m_footEndLS = new(0, 1, -4, 0), m_kneeAxisLS = new(1, 0, 0, 0),
                    m_ungroundedEvent = LegSignal(71, j),
                    m_footPlantedAnkleHeightMS = 10, m_footRaisedAnkleHeightMS = 16,
                    m_maxAnkleHeightMS = 60, m_minAnkleHeightMS = -10, m_maxKneeAngleDegrees = 179
                });
            var rig = new Skeleton { Name = "foot", Bones = [.. parents
                .Select((p, i) => new Bone(i.ToString(), p, Read(spec[3][i])))] };
            FootAxes? axes = null;
            FootProbeScratch? scratch = null;
            if (spec.GetArrayLength() == 8)
            {
                var line = spec[7];
                node.m_alignMode = 1;
                node.m_forwardAlignFraction = line[0].GetSingle();
                node.m_sidewaysAlignFraction = line[1].GetSingle();
                node.m_sidewaysSampleWidth = line[2].GetSingle();
                axes = new(V(line[3]), V(line[4]));
                if (line[5].GetBoolean()) scratch = new();
            }
            var ik = new FootIk(rig, node, axes);
            foreach (var row in spec[4].EnumerateArray())
            {
                int calls = 0;
                FootRayHit? Cast(FootRay ray)
                {
                    var args = row[4][calls];
                    if (ray.Filter != args[2].GetUInt32() || ray.From != V(args[0]) || ray.To != V(args[1]))
                        throw new InvalidDataException($"Modifier query {calls}: {ray} vs {args}.");
                    var hit = row[3][calls++];
                    return hit.ValueKind == JsonValueKind.Null ? null : new(hit[0].GetSingle(), V(hit[1]));
                }
                var pose = row[1].EnumerateArray().Select(Read).ToArray();
                bool partial = row.GetArrayLength() > 15;
                if (partial) Complete(pose, spec[3], row[15]);
                var events = ik.UngroundedSignals().ToArray();
                if (!events.SequenceEqual(LegSignals(row[11])))
                    throw new InvalidDataException($"Foot update events {JsonSerializer.Serialize(events)} vs {row[11]}.");
                check("B0B0A0 ungrounded", events.Length, row[11].GetArrayLength(), 0);
                var result = ik.Generate(pose, Read(row[0]), row[8].GetSingle(), row[2].GetSingle(),
                    row[9].Deserialize<float[]>()!, Cast, row[10].ValueKind == JsonValueKind.Null ? null :
                        new FootControlTrack(spec[6].Deserialize<float[]>()!, row[10].GetSingle()), scratch);
                if (calls != row[4].GetArrayLength() || result.World != Read(row[7][0]) || result.Error != row[5].GetSingle())
                    throw new InvalidDataException($"Foot feedback: {result} vs {row}.");
                check("B0B670 foot feedback", result.Error, row[5].GetSingle(), 0);
                if (row.GetArrayLength() > 12)
                {
                    var q = row[13];
                    check("B0BEC1 feedback translation", Vector3.Distance(result.ErrorTranslation, V(row[12])), 0, 0);
                    check("B0DDD6 alignment rotation", (result.GroundRotation -
                        new Quaternion(V(q), q[3].GetSingle())).Length(), 0, 0);
                    if (result.SupportHistory.Length != row[14].GetArrayLength())
                        throw new InvalidDataException("Foot support history validity mismatch.");
                    for (int j = 0; j < result.SupportHistory.Length; j++)
                        check("B0C2E1 support history", Vector3.Distance(result.SupportHistory[j], V(row[14][j])), 0, 0);
                }
                for (int j = 0; j < count; j++)
                {
                    var leg = row[6][j];
                    if (result.Legs[j] != new FootResult(leg[0].GetSingle(), leg[1].GetInt32() != 0, leg[2].GetInt32() != 0))
                        throw new InvalidDataException($"Leg feedback {result.Legs[j]} vs {leg}.");
                    check("B0B670 leg feedback", result.Legs[j].VerticalError, leg[0].GetSingle(), 0);
                }
                for (int j = 0; j < pose.Length; j++)
                {
                    var expected = Read(row[7][2+j]);
                    check("B0B670 local position", Vector3.Distance(pose[j].Translation, expected.Translation), 0, 0);
                    check(partial ? "B0B670 sparse foot" : "B0B670 local rotation", (pose[j].Rotation - expected.Rotation).Length(), 0, 0);
                    if (pose[j] != expected)
                        throw new InvalidDataException($"Foot pose {j} {pose[j]} vs {expected} for {row}.");
                }
            }
        }
    }

    public static int FootBank()
    {
        int schedules = 0, steps = 0, calls = 0, solves = 0;
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            FootTargets([doc.RootElement], (metric, value, expected, _) =>
            {
                if (value != expected)
                    throw new InvalidDataException($"{metric} in leg schedule {schedules}: {value} vs {expected}.");
                if (metric == "56977 plant state") { steps++; calls += (int)value; }
                if (metric == "56977 joint target") solves++;
            });
            schedules++;
        }
        Console.WriteLine($"56977/57005 bank: {schedules} schedules, {steps} steps, {calls} rays, " +
            $"{solves} solves, {3 * steps} exact model transforms");
        return solves > 0 ? 0 : 1;
    }

    private static void FootTargets(IEnumerable<JsonElement> cases, Action<string, double, double, double> check)
    {
        static Vector3 V(JsonElement v, int i = 0) => new(v[i].GetSingle(), v[i+1].GetSingle(), v[i+2].GetSingle());
        foreach (var spec in cases)
        {
            var plant = new FootPlant(new(V(spec[1]), Vector3.UnitZ, Vector3.UnitZ, 0, spec[8].GetSingle(), 16, 18, -3,
                16, 12, spec[0].GetBoolean()));
            var g = spec[2].Deserialize<float[]>()!;
            var gains = new FootGains(g[0], g[1], g[2], g[3], g[4], g[5]);
            foreach (var row in spec[9].EnumerateArray())
            {
                int calls = 0;
                FootRayHit? Cast(FootRay ray)
                {
                    var args = row[4][calls];
                    if (ray.Filter != args[2].Deserialize<uint?>() || ray.From != V(args[0]) || ray.To != V(args[1]))
                        throw new InvalidDataException($"Plant query {calls}: {row} vs {ray}.");
                    var response = row[3][calls++];
                    return response.ValueKind == JsonValueKind.Null ? null :
                        new(response[0].GetSingle(), V(response[1]));
                }
                var ankle = Read(row[1]);
                var result = plant.Step(Read(row[0]), ankle, ankle, gains, row[2].GetBoolean(),
                    spec[3].Deserialize<uint?>(), Cast);
                if (calls != row[4].GetArrayLength() || result.Position.HasValue != (row[5].GetArrayLength() == 1) ||
                    result.WorldNormal != V(row[6]) || result.VerticalError != row[6][3].GetSingle() ||
                    result.Hit != (row[6][4].GetInt32() != 0) || result.Weight != row[7][0].GetSingle() ||
                    plant.PreviousHeight != row[7][1].GetSingle() || plant.PreviousOffset != row[8][0].GetSingle() ||
                    result.Locked != (row[8][1].GetInt32() != 0) || plant.Anchor != V(row[9]) ||
                    plant.EndAnchor != V(row[9], 3) || plant.UnlockOffset != V(row[9], 6))
                    throw new InvalidDataException($"Plant: {row} vs {result}, {plant.PreviousHeight}, " +
                        $"{plant.PreviousOffset}, {plant.Anchor}, {plant.EndAnchor}, {plant.UnlockOffset}.");
                check("56977 plant state", calls, row[4].GetArrayLength(), 0);
                check("56977 plant weight", result.Weight, row[7][0].GetSingle(), 0);
                if (result.Position is { } p)
                    check("56977 joint target", Vector3.Distance(p, V(row[5][0])), 0, 0);
                var rotation = new Quaternion(V(row[10]), row[10][3].GetSingle());
                check("56977 ankle tilt", (result.Rotation - rotation).Length(), 0, 0);
                var leg = new FootLeg(Read(row[11][0]), Read(row[11][1]), Read(row[11][2]));
                var solved = leg.Solve(result, V(row[12]), V(spec[4]), spec[5].GetSingle(), spec[6].GetSingle(),
                    spec[7].GetSingle());
                int i = 0;
                foreach (var bone in new[] { solved.Hip, solved.Knee, solved.Ankle })
                {
                    var expected = Read(row[13][i++]);
                    check("57005 leg position", Vector3.Distance(bone.Translation, expected.Translation), 0, 0);
                    check("57005 leg rotation", (bone.Rotation - expected.Rotation).Length(), 0, 0);
                    if (bone != expected)
                        throw new InvalidDataException($"Leg {i}: {bone} vs {expected}, {row}.");
                }
            }
        }
    }

    internal static Skeleton OverlayRig() => new() { Name = "overlays", Bones = Enumerable.Range(0, 4)
        .Select(i => new Bone(i.ToString(), i - 1, BoneTransform.Identity)).ToArray() };

    internal static SampledAnimation BlendAsset(float duration, JsonElement? asset)
    {
        short[] map = asset?.GetProperty("mapping").Deserialize<short[]>() ?? [0];
        return new()
        {
            Duration = duration, TrackCount = map.Length, TrackToBone = map, FrameCount = asset == null ? 2 : 5,
            FrameDuration = asset == null ? duration : duration / 4,
            Transforms = asset?.GetProperty("keys").EnumerateArray().Select(Read).ToArray() ??
                [BoneTransform.Identity, BoneTransform.Identity]
        };
    }

    internal static BoneTransform Read(JsonElement row)
    {
        float[] a = row.Deserialize<float[]>()!;
        return new(new(a[0], a[1], a[2]), new(a[4], a[5], a[6], a[7]), new(a[8], a[9], a[10]));
    }
}
