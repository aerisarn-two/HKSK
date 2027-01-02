# Offline motion simulation

`hksim` measures what happens to the body during playback. Supply changes
directly, drive a live blender or replay events through a saved state machine. All paths use
the same clip, pose, movement and contact calculations. The separate
[`HKSK.Engine`](../../docs/behavior-engine.md) steady-state queries use
settling passes that do not represent frames. A report lists `coverage`,
assumptions and exclusions. `requireFullGraph:true` rejects partial replay.

## Run

From the HKSK checkout:

```sh
dotnet build tools/hksim -c Release
sim=tools/hksim/bin/Release/net9.0/hksim.dll
dotnet "$sim" --check-bank /path/to/bank
dotnet "$sim" /path/to/bank case.json results.json
dotnet "$sim" /path/to/HBT_Sample_Project tools/hksim/cases/sync-point.json sample.json
```

Use a fresh output name. Asset paths in a scenario are relative to the
working directory. The HBT adapter is specific to the author's 6.6
`6.0_SyncPointTest.hkb` and its 4.0/5.5 assets. The other cases in `cases/`
are workspace regression inputs using a frozen Skyrim project or a motion bank.
For Skyrim, pass the **project HKX** as the first argument and set `cache` to
AnimationData, `machine` to a state machine or `capacity` to an explicit
limit. `behavior` selects a file; otherwise use the character's root file.
Use unique clip names.
This adapter accepts interleaved uncompressed or SE spline single-play, looping and ping-pong
animations, including fixed `enforcedDuration`. Supported flag bits: 1 (continue
extraction), 2 (one-leg sync in mode 3), 4 (mirror), 8 (fill missing bones),
16 (ignore slot annotations) and 32
(disable extraction). Native clocks support head and tail trims, including
loops, seeks, re-entry and signed playback. Check `bindingsNotEvaluated`:
serialized defaults need not match runtime values.

### Measuring general runtime coverage

```sh
dotnet "$sim" --probe-roots /path/to/extracted/meshes > roots.json
dotnet "$sim" --probe-roots /path/to/extracted/meshes --ground > grounded.json
```

The denominator is every AnimationData project with an animation cache,
including actors whose files fail to load. For each, the probe reloads the
character's actual root separately for `MachinePlayer.Step` and `StepWrapper`.
It uses saved defaults, SpeedData, RNG seed 0, no external events and 30
updates at 30 Hz. By default it supplies no scene services. `--ground`
shares a static triangle at Z=0 and a collision filter between the Skyrim
foot caster and limb batches for each fresh run. The report counts rays,
hits and limb pose writes. It records the first failure per route,
completed frame count, loaded clip count, and root references and wildcards.
`Complete` requires a finite model pose of the expected size on each frame.
Exit success means the report was produced; inspect individual outcomes.

The first stock run on 1.7.104 loaded 49 projects. 26 stopped at activation,
five stopped at their first direct step (linked `TargetLocation`), and 18
completed direct playback. All 49 roots declare wildcards. The wrapper's
local-transition guard rejected all 23 activated roots before the first
update. This is a startup regression baseline, not a native comparison.

After linking the root quad store, all 23 activated actors complete direct
playback, including Bear, Deer, Goat, Horker and Skeever. After replacing
the wrapper topology check with the same live graph execution used for
direct steps, those 23 also complete wrapper playback. The other 26 still
stop at activation. Neither probe requests absolute scene publication.
Independent fixed blender slots can now mix clips and state machines in
descriptor order. Dog, Highland Cow, Chaurus Flyer, Horse, Mammoth and
Mudcrab bring both startup routes to 29 of 49. The wrapper route uses
`GraphActivation.Skyrim`: `BCECB0` calls slot 4 (`ACBB50`) at `BCED53`
and clears the activation queue at `BCED71`. A native call with a stub
activation and populated queue verified zero head, tail and count with
the allocation preserved. Later child activations still enqueue events.
With explicit zeroed `footCloneScratch`, Giant, Vampire Brute and
Benthic Lurker also complete both routes (32 of 49). This is a supplied
allocator condition; the probe does not measure live heap contents.
`BSIStateManagerModifier` brings both routes to 35 of 49, adding
Spriggan, Vampire Lord and Werewolf Beast.
Fixed machine arms alongside weight-controlled masked clips bring both
routes to 37 of 49, adding Riekling and Hagraven. The startup inputs
leave the dialogue weights at their saved defaults.
String conditions and rejected expression guards add Draugr, Draugr
Skeleton and Troll. Combined transition root flags add Sabre Cat, for
41 of 49 on both routes. Resolving a linked machine beneath a blender
descriptor adds Wolf (`RootAnimBlend`), bringing both routes to 42 of 49.
Skipping the two disabled combat gates in HMDaedra brings both to 43.
Netch's two standing parents share a machine and have outgoing edges.
Starting them brings both routes to 44. This does not exercise the
simultaneous transition to their shared locomotion machine.
Dragon Priest's shared clip brings both routes to 45. Sharing the live
body blend across the two arm machines and resolving the nested twist
list adds DefaultFemale, DefaultMale and FirstPerson (48 of 49).
DragonProject requires a foot caster. With `--ground` both routes complete
**49 of 49**. Each Dragon run loads nine clips, hits the triangle with all
120 foot rays and misses with 270 tail rays in 30 batches. The control
without a scene stops at `FootIKModifier` (48 of 49). These are managed
startup checks with a supplied surface, not a reconstruction of a game cell.

### Distinct updates across stock event plans

```sh
dotnet "$sim" --probe-coverage /path/to/extracted/meshes \
  cases/stock-events.json cases/stock-stances.json cases/stock-synchronized.json > coverage.json
```

The denominator includes every selected project, counted separately even
when two characters share a behavior file. `MachineDescriptors` numbers
machines and ordinary clip generators during the same saved descent used
for playback. State slots are local to the owning machine. A state counts
when it is current at update entry, before retiring delayed transitions.
`MachineFrame.ClipUpdates` counts actual updates, including zero delta and
controls retired by later dispatch. Loading a clip, generating a pose or
mentioning a child in a saved descriptor does not count. Private synchronized
and offset inputs and transition-only subtrees are outside this clip metric.

Each schedule runs from a fresh load. The probe checks the ordered layout
before merging hits by project and discovery index. It lists failed runs
and discards their partial hits. A project with no inventory stops the report.
On 1.7.104 these plans completed 257 of 263 runs across 49 projects (30,945
frames); six requested event names were absent. Distinct updated counts:

| Projects | Machines | Current state slots | Ordinary clip generators |
|---|---:|---:|---:|
| All 49 | 630 / 4,378 | 906 / 12,405 | 346 / 11,500 |
| Excluding DefaultMale, DefaultFemale and FirstPerson | 515 / 1,327 | 770 / 3,808 | 318 / 4,193 |

These are paths exercised by these managed schedules, not native code
coverage or an estimate of how many other paths the simulator can execute.

### Stock event probes

```sh
dotnet "$sim" --probe-events /path/to/extracted/meshes cases/stock-events.json > events.json
```

Each project and schedule starts with a fresh Skyrim wrapper, seed 0,
zeroed foot-control scratch and the ground fixture above. To restrict
the run, set `"projects":["NetchProject"]` at the plan root; use
`"ground":false` to omit the scene. The schedule's `events` maps
zero-based frames to ordered lists of exact graph event names. `Notify`
runs immediately before the corresponding 30 Hz wrapper update.
Each schedule can restrict `projects` to a nonempty subset of the plan's
projects. `variables` supplies scalar graph values before activation;
`variableFrames` writes them before that frame's notifications. An invalid
scheduled write stops at `Input`. With `"tracePump":true` at plan level,
`passes` records the wrapper's queued deliveries by frame and one-based
pass, with the same machine-local visits as immediate notifications.

`frames` counts validated updates. On failure it is the first incomplete
frame. `Resolve` means the requested symbol was absent; `Notify` and
`Step` distinguish a dispatch failure from an update, pump or generation
failure. `notifications` records local machine visits in delivery order.
`transition` means a visit selected a transition or a global fired.
Delivery alone can leave all machines unchanged. `changes` records the
first published frame and subsequent changes of machine membership, state,
active or pending targets, with clip clocks at those frames. `last` retains
the last validated snapshot even on failure. Changes may also come from
the graph itself. The probe does not run inventory selection or AI.

The initial four-schedule baseline (49 actors, 196 runs) completed 163,
including 106 with a transition selected during an immediate delivery.
Six stopped on absent symbols and 27 reached unsupported operations.
The 17,699 validated frames included 25,134 clock samples. In particular,
all 44 completed weapon schedules delivered the events without selecting
an immediate transition. This is not a weapon action acceptance test.
Bound cyclic durations bring the total to 166 completed runs, adding the
151-frame locomotion schedules for AtronachFlame, DraugrProject and
DraugrSkeletonProject. All other results matched the baseline.
Shared machine handoff and single-child blenders add NetchProject,
MammothProject and SlaughterfishProject. Both immediate events selected a
transition in each of the three runs (169 complete, 112 with an immediate
transition, 18,587 validated frames and 26,535 clock samples overall).
Nested compasses and shared directional ladders add three locomotion
runs (AtronachStormProject, ChaurusProject and HMDaedra) and stagger
on DefaultFemale, DefaultMale and FirstPerson. Of 196 runs, 175 completed,
118 of those selected an immediate transition, six lacked a requested
event name and 15 stopped at an unsupported operation. Selector handoff
then added Dragon_Priest locomotion: `MT_Idle` continues through the
change at frame 3 and the return at 78. The 176 completed schedules
include 42 locomotion, 45 turn, 44 weapon and 45 stagger runs.
Allowing a clip-only blend tree opposite a selected machine adds
DefaultFemale, DefaultMale and FirstPerson locomotion. This brings
the total to 179 completions (122 with an immediate transition),
six missing event names and 11 unsupported executions.
Resolving expression destinations against the owning file adds
FalmerProject locomotion (180 completions, 123 with an immediate
transition). Its `State` assignment has no corresponding variable.
Independent cyclic machine arms add FalmerProject stagger (181 complete,
124 with an immediate transition, six missing names and nine unsupported
executions). The 20,015 validated frames contain 28,900 clock samples.
Child clip re-entry adds HighlandCowProject locomotion and weapon, and
MammothProject weapon. Of 184 completed runs, 125 selected an immediate
transition. Six names were absent and six executions remain unsupported
(20,216 validated frames and 29,690 clock samples across all runs).
Deferred state publication adds DragonProject and FrostbiteSpiderProject
stagger. Both return to state 0. Of 186 completed runs, 127 selected
an immediate transition. Six event names were absent and four executions
remain unsupported (20,273 validated frames and 29,776 clock samples).
Synchronized blender returns add BearProject locomotion. The 187
completed runs include 128 with an immediate transition. Across all
196 runs the probe validates 20,421 frames and 29,945 clock samples.
Reusing a live clip wrapper adds DragonProject turn. It reaches both
targets on frame 3 and retires the last effect on frame 21. Of 188
completed runs, 129 selected an immediate transition. Two executions
remain unsupported; six names are absent (20,482 validated frames and
30,024 clock samples).
Transferring live machines between a direct path and a masked pair adds
ChaurusFlyer locomotion and weapon. All 190 runs with resolved names
complete, including 130 with an immediate transition. The 196 attempts
validate 20,605 frames and 30,507 clock samples. The six missing symbols
are `turnRight` on AtronachStormProject, SlaughterfishProject and
WitchlightProject, `weaponDraw` on DragonProject, `weaponSheathe` on
WitchlightProject and `staggerStart` on HorseProject. None of the 47
completed weapon schedules selects an immediate transition.

[Stock stance probes](cases/stock-stances.json) exercise actual transition
inputs instead. The plan supplies graph words directly, including a
SphereCenturion 7/7 → 0/0 hand change modeled on the HLE set inspector
capture. The probe's frame numbers are test inputs, not recorded timings.
DefaultMale and DefaultFemale receive `WeapEquip` and `Unequip` on frames
3 and 78 with right/left types 1/0. `weaponDraw` and `weaponSheathe`
appear in pass 1 on frames 20 and 107; `WeapEquip_Out` and `Unequip_Out`
select the transitions on frames 46 and 138. Both finish on the idle path.

The initial 47 schedules across 43 projects resolve all requested names.
30 complete, 27 selecting both immediate transitions. Eleven stop during
notification and six during a step. The 4,824 validated updates contain
7,132 clock samples and 299 queued deliveries. These are execution probes;
the native comparisons below test the underlying operations separately.
Repeated machine choices add both FalmerProject schedules. The ready
selector starts `1HM_TurnRight` on frame 61 and adds `1HM_Idle` on 62.
Both immediate notifications select transitions (32 complete, 29 with
both transitions).
WispProject adds a third simultaneous machine with smoothed weights and
long masks. `Mouth OpenClose`, `Snarl Combat Idle` and `CombatIdle_H2H`
are all active on frame 28. The stance plan now completes 33 runs, 30
with both immediate transitions, with 5,127 validated frames, 7,590
clock samples and 315 queued deliveries overall.
Both DraugrProject and DraugrSkeletonProject complete the default and
one-handed runs. On frame 78 the upper and lower unequip selectors start
under a synchronized blender without a master. Both return to `MT_Idle`
by frame 128. Of 47 runs, 37 complete and 34 select both immediate
transitions (5,719 validated frames, 8,450 clocks and 367 queued deliveries).
ChaurusProject and FrostbiteSpiderProject retain their locomotion machine
while entering a wrapped combat state. Both use `unequip` on frame 78:
Chaurus event 38 has this name, not `combatStanceStop` as requested by
the initial plan. Both return to a single idle on frame 89. The revised
plan completes 39 runs, 36 with both immediate transitions (6,015 frames,
8,876 clocks and 372 queued deliveries).
VampireBruteProject also completes. `CombatIdle` retains its clock across
the interrupted equip transition (0.13333334 on frame 3, 0.33333334 on
frame 9). It retires during unequip and starts at zero on frame 93.
The plan now completes 40 runs, 37 with both immediate transitions
(6,163 frames, 9,041 clocks and 379 queued deliveries).
MudcrabProject adds a forced entry above two locomotion machines that
share `Standing_MG`. Six controls contribute on frame 3, three on
frame 14. The plan completes 41 runs, 38 with both immediate transitions
(6,311 frames, 9,539 clocks and 383 queued deliveries).
NetchProject keeps `StandingLocomotionBlend` across both parent changes.
The upper and lower body arms share one `MT_StandingBehavior` instance.
With these supplied inputs the one active control is `NetchTurnRight180`,
including during both fades. The plan completes 42 runs, 39 with both
immediate transitions (6,459 frames, 9,687 clocks and 388 queued deliveries).
Both SphereCenturion runs complete. `Unfold_Blend` keeps the running
locomotion machine alongside `Unfold` from frame 3. `Weap_Equip_Blend`
reaches `H2H_Equip` through a shared selector on frame 62. `weapUnequip`
on frame 78 precedes the transition to `Combat_Idle` on frame 92 and
selects no edge. The plan completes 44 of 47 runs, 39 with both immediate
transitions (6,755 frames, 10,119 clocks and 408 queued deliveries).
Three additional 215-frame SphereCenturion schedules request unequip
on frame 105. Default and switched hands reach `H2H_Equip`; keeping
7/7 reaches `Bow_Equip`. All three select both immediate transitions,
enter `Fold_Blend` on frame 109, restart the retained `MT_Idle` at
zero on frame 169 and reach a single control on frame 172. The expanded
plan completes 47 of 50 runs, 42 with both transitions (7,400 frames,
11,172 clocks and 461 queued deliveries).

HorseProject now completes both `DefaultBlend` transitions. The `Idle`
control is at 0.13333334 on frame 3 and 2.6333323 on frame 78, when
`TailBehavior` and `HeadBehavior` return with their own fresh controls.
The effects retire on frames 8 and 83. This brings the expanded plan
to 48 of 50 completed runs, 43 selecting both immediate transitions
(7,548 frames, 11,624 clocks and 464 queued deliveries).

SteamProject completes the two transitions as well. On frame 62
`Combat_iStateModifierGenerator` moves from `Weap_Equip_Blend` to the
path through `Weap_Readied_Behavior` and `H2H_Behavior`. On frame 137
`Default_iStateModifierGenerator` moves from `Weap_Unequip_Blend` to
the direct root state. The last effect retires on frame 143. This brings
the plan to 49 of 50 completed runs, 44 selecting both transitions
(7,637 frames, 11,786 clocks and 471 queued deliveries).

FirstPerson now enters `1HM_Readied_1stP_BoneSwitch` on frame 46.
The lower body and the selected upper body share one `1HM_Idle`
control. The equip effect retires on frame 52; `MT_Idle` is the only
remaining control on frame 144. All 50 runs complete, 45 selecting both
immediate transitions (7,742 frames, 11,908 clocks, 491 queued deliveries).

Three more schedules keep the original early requests as controls:
`after-equip` waits for BenthicLurkerProject's `CombatIdle` before
unequipping on frame 130. RieklingProject starts in `MT_Equip`, so
`initially-equipped` unequips first and equips again on frame 89.
`after-transform` waits until WerewolfBeastProject's initial howl and
fade have finished. All **53 runs complete**, with both immediate
transitions in **48 runs covering all 43 projects** (8,333 frames,
12,817 clocks, 534 queued deliveries). These are graph inputs with
supplied equipment variables, not actor inventory or action selection.

[Stock offset probes](cases/stock-offsets.json) deliberately select the
third-person path in all three character graphs. `weapAdj` (word 59)
feeds `WeaponAdjustment_OffsetAnimationGen.fOffsetVariable`. The male
and female assets are additive; the first-person file is normal. In
the latter case `BB513A` marks the output empty and `BB5146` reports
the binding. The base pose still plays. The private asset never adds
an active clock or a movement request.

`MachinePlayer` and `BlenderPlayer.FromGenerator` accept an optional
`offsetBinding` factory. `OffsetBinding.Acquire` can refuse on activation;
the generator passes through the base pose and retries on update. Once
accepted, `Lookup` may still return null. `Release` runs on retirement
only after acquisition. `NonAdditive` exposes the diagnostic branch.
With no factory the normal clip resolver supplies a resident asset.
`BB4940` clears both array sizes and readiness but keeps the cached
frame. An in-place `OffsetAnimation` reactivated in the same interval
therefore waits for a new lower key, even if the old sample was nonempty.
A fresh graph clone starts at −1 (`BB53D9`). Zero, negative and
one-epsilon ranges select zero percent.

| Scope | Evidence | What a pass does not establish |
|---|---|---|
| Assets and caches | Packfile round trips, stock spline and movement sampling | Activation of a reachable branch |
| Machine playback | Root probe, [event sequences](#machine-event-replay) and [linked cases](#nested-machines) | Arbitrary interruptions, bindings or manager scheduling |
| Actor and scene | [Manager and subscriber fixtures](#manager-selection-and-animation-subscribers), [controller feedback](#persistent-quadruped-frames) | Autonomous planning, paired actions or general scene synchronization |
| Physics | [Native differentials](#native-checks-skyrim-se-17104) on explicit world configurations | Arbitrary geometry, constraints, allocation or concurrent scheduling |

These are different denominators. Do not convert counts of comparisons,
loaded graphs, classes or completed startups into a completion percentage.

### Predicted movement weights

`C444C8` adds the visitor offset to transition age, divides by age plus
remaining time and clamps that quotient before `AD7280`. The latter
rounds both square and cube to float32 before evaluating the polynomial.
The pose path clamps time before division. Using a double polynomial
for predicted weights previously produced errors up to `2.98023E-07`
in nested machines. The cumulative stock replay now requires zero
numerical error across all 2,230,141 `65237` comparisons.

### Synchronized clip event filtering

```sh
dotnet "$sim" --sample-sync-events "$meshes" |
  python3 tools/hksim/native_sync.py "$exe"
```

`BSSynchronizedClipGenerator` uses the character behavior event names
at activation (`BB15E0`). The null prefix defaults to `NPC`; a non-null
empty prefix stays empty. Exact `PairEnd` maps to itself. For longer
names beginning with the exact prefix, the first exact suffix match
wins. Unmapped events are discarded.

`BB0D90 → BB1750` processes the **increase in queue length** by
popping that many events from the **front**, requeuing successful
translations at the tail with the same payload and sender. Older
events can be consumed while new child notifications remain untouched.
Without a symbol mapper all popped entries are lost. `SynchronizedEvents`
accepts IDs in the event table namespace, with a one-to-one mapper
or no mapper.

The stock probe supplies the owning file's table for each of the 37
file/prefix combinations across 30 files and 537 nodes (314 null, 223
`2_`). The native maps matched 495 entries over 15,226 names. With six
additional synthetic tables, 387 wrapped queue comparisons processed
91,509 entries, including both mapper directions. This checks supplied
tables, not live actor symbol linking.

### Synchronized actor bindings and marks

```sh
dotnet "$sim" --sample-sync-bindings "$meshes" |
  python3 tools/hksim/native_sync.py "$exe" --bindings "$meshes"
```

`SynchronizedBinding` reconstructs the local binding created by
`BBC840 → BBD390`. The first annotation named `prefix + boneName`
wins; later bones can overwrite the same track. Null means **no**
bone prefix but selects **NPC** for events and the initial model-space
mark. `BB1300` samples the first exact mark at zero through slot 6
(`C4CD50` for splines). A missing mark defaults to identity.

With any matches, the map has the larger of the source transform
count and the old map length. Unmatched entries are `boneCount + 1`.
With no matches the binding stays implicit. Pass the private binding
to `MotionClip.FromSpline` to sample all tracks, including later tracks
that map to earlier bones. `B1D750` skips out-of-pose destinations
before setting validity and counts only actual stores for the dense
bit. The private binding path is unmirrored.

Actor project traversal counts shared files again for each character:
769 node uses, 754 with resolved files, 737 distinct project/path/prefix
cases and 297 animation files. Fifteen uses had missing paths. The
comparison executed native binding construction, selective mark sampling,
`BFD590` and `AE87D0` on relocated stock spline data: 134,107 map words,
725 mark transforms, 1,968 finite poses and 185,889 destination slots
(180,675 written). Twelve cases had no mark and ten retained implicit
maps. Another 243 samples across 36 assets were rejected for physical
playback: the first invalid assigned track was `AnimObjectR` in each,
and native generation also wrote nonfinite data. Fifteen synthetic
bindings additionally cover duplicate names, absent matches and
different source map widths. This exercise requests local bindings
explicitly; runtime selection of a prebound index is a separate step.

### Synchronized character slots

```sh
dotnet "$sim" --sample-sync-slots "$meshes" |
  python3 tools/hksim/native_sync.py "$exe" --slots
```

All 537 saved nodes and their private children start with binding index
−1. `BE4800` enumerates synchronized nodes after ordinary clip linking.
With a valid child index, `BE49BB` appends a character slot and replaces
a wrapper index of −1 with its position. `BBC660` constructs the private
binding and resolves annotations on the first attachment. `BBC7C0`
clears the animation pointer; reattachment replaces that pointer while
retaining both the map and the original annotation objects.

`SynchronizedSlot` models this lifetime. `BBD0A0` strips the exact prefix
only from a strictly longer annotation, with `NPC` for both null and
empty prefixes. Other tags go to lookup unchanged. `BBC570` tries the
whole resulting name before dotted payload fallback. This happens before
merging with authored triggers and is independent of the later FIFO filter.

With one ordinary slot, reserved capacity and a supplied exact lookup
against each owning behavior's names, the native append, attach, detach
and reattach matched 754 stock uses: 126 annotations, 179 lookups, 96
resolved tags and 43 payloads. Five additional controls cover case,
prefix-only and nonmatching strings, duplicate tags and dotted names.
This does not establish project-wide symbol interning, actual slot
indices or live resource admission and reference-count scheduling.

### Resident animation provider

```sh
dotnet "$sim" --sample-resident-animations |
  python3 tools/hksim/native_sync.py "$exe" --resident
```

`AnimationProvider` takes an ordered resident table, per-project three-word
resource keys and appended character slots. `BE8630 → BE8CC0` selects the
first exact key. Empty keys set child user data 12 without taking a
reference. `BE8940` clears the user word and drops a reference only for
nonempty keys in state 12. `BCA110` retains one handle for multiple uses,
independently of the character's published binding. `BDFF30` takes the
first binding from the animation container. A decoded root marks the
ordinary index seen even when its binding is missing.

A conflicting resident handle returns user data 4, preserves the owner and
ordinary count, but clears the published binding and still increments the
private byte. The private byte wraps at 256. A release only detaches on a
nonzero-to-zero transition, preserving the private binding and annotations.
The comparison executes all these routines, including `B2EF70` named
variant lookup and `BBC660`/`BBC7C0`, for 1,016 calls across 36 schedules:
37 load callbacks, 18 conflicting acquisitions and 638 attached-slot
observations. Inputs include supplied TLS, resident keys, load callbacks,
unregistered named variants, empty annotation lists and preallocated
tables. These checks cover serial resident handling, not disk admission,
background completion, competing workers or the final handle destructor.

```sh
dotnet "$sim" --sample-animation-requests |
  python3 tools/hksim/native_sync.py "$exe" --requests
```

For delayed resources, pass the same `AnimationRequests` instance to
each provider sharing one request queue. `BE93F0` starts a single
transfer or increments its 16-bit user count. Other keys wait in a
max-heap by signed demand (`BE8F30`). Equal demand does not rise;
`BEB640` sinks through ties, choosing the left child. `BE87D0` pumps
completion **before** retrying the caller's key. `BE94D0` can start the
next transfer even if the caller is still waiting for a different key.
`BE90E0` cancels active, waiting or completed users; `BE9260` removes
the last completed user by tail swap. Acquiring an already completed
key does not consume an outstanding retry.

96 schedules compared 2,837 acquisitions, 2,604 retries and 2,837
releases, checking 21,471 waiting rows and 12,349 completed rows in
storage order. All schedules drained. The native fixture uses an empty
manager cache, positive existence queries, preallocated arrays, a
single thread, supplied `BC5230` admission (1,078 starts, 45 refusals)
and completion times, and handles with null decoded roots. It checks
provider bookkeeping, not I/O, synchronous backend completion, or
participant mark sampling during a pending load.

### Synchronized participant playback

```sh
dotnet "$sim" --sample-sync-players |
  python3 tools/hksim/native_sync.py "$exe" --players
```

`SynchronizedClipPlayer` owns a private control for one activation. Supply
the resolved child, initial character and model marks, character event
names and symbol-map availability. `SynchronizedResource` models acquisition,
pending user data 8, retries and release. `SynchronizedScene.Enter` can set
the destination mark. Each update queries `AllAtMarks` before `AllInScene`.
The former gates the child clock; the latter affects world generation.
Mark progress continues during waits and the proximity test latches.
Pass the **shared** event queue to `Update`, including any prior entries.

`Generate` needs initialized destination tracks during pending playback.
Before reaching the mark in scene, the wrapper replaces world motion with
the approach transform. Once ready, a positive scene prediction changes
the embedded motion interval, not the skeletal sample or the live clock
(`AE8837 → AEA1B0 → AEA3C0`). Root application composes the first parentless
local with the end mark, then clears that local independently of track 1.
`Deactivate` reports an interruption below 20% of the asset duration
before releasing the provider and leaving the scene.

The native comparison executes `BB0910`, `BB0C80`, `BB11F0` and `BB0B90`
with real interleaved child activation, triggers, clocks and generation,
including temporary index 0 over saved child index 3. Across 384 schedules
it matched 3,168 frames, 1,024 pending outputs, 1,632 advances, 2,144 child
generations, 1,120 prediction exchanges, 992 root applications and 176
interruptions. Provider decisions, character transforms, readiness, queue
input, prediction exchange and destination marks are fixture inputs.
This tests participant behavior, not Skyrim's scene ownership policy.

### Synchronized states in temporal graphs

```sh
dotnet "$sim" --sample-sync-graphs |
  python3 tools/hksim/native_sync.py "$exe" --graphs
dotnet "$sim" --probe-sync-states "$meshes" > sync-states.jsonl
dotnet "$sim" --probe-events "$meshes" tools/hksim/cases/stock-synchronized.json > sync-roots.json
```

In machine event replay and `--probe-events`, set `synchronizedSymbols`
to `true` for a mapped queue or `false` for an absent mapper. Omitting it
leaves the service unavailable. The project loader resolves each private
spline on first use, caches the binding and model mark by saved node,
and supplies immediate acquisition and a ready fallback scene. Linked
graphs share the FIFO name space. Listener discovery includes linked
files (the Sabre Cat paired state needs the ragdoll body map).

`MachinePlayer.Participants` exposes the wrappers. Their private controls
do not appear in active clocks or `BE03D0` deadlines. `C43A77` explicitly
visits the child for movement: `BE1C00` publishes zero time while pending,
otherwise control time plus visitor offset. Track 0 may be an absolute
mark instead of character-relative motion. Repeated pose reads reuse the
private output. Live participant ownership transfer is unsupported.

The direct native graph replay runs `ADAE70`, the movement visitor and
generation on 288 schedules (4,176 frames), checking 6,464 visits, 3,920
ordinary clocks, 6,548 machine deliveries, 24 string payloads, 288 retries
and 96 interruptions. Cases include selectors, independent blenders,
cuts, suppressed fade arms, simultaneous authored and `BBD0A0` annotation
triggers, zero steps and early retirement. Pending destinations start
initialized; scene readiness and provider responses are supplied.

The installed-state probe runs 30 forced manager steps per isolated state.
Of 769 project/node uses, 673 complete (20,190 updates, 2,962 raw crossings
and 2,873 subscriber deliveries); 15 lack an asset and 81 encounter native
nonfinite mapped transforms. The separate root plan completes 14 runs
across 13 projects, with 1,494 participant frames and 133 queued deliveries.
Rider and horse runs are independent. These are managed integration checks,
not native recordings of the installed actors or a shared scene.

```sh
dotnet "$sim" --sample-sync-wrappers |
  python3 tools/hksim/native_sync.py "$exe" --wrappers
```

The wrapper comparison runs `BCEDB0 → ACBC60 → BCCEA0` and `BCF480`
with two entries per schedule. A queued `PairEnd` can retire a participant
after update but before generation. Only surviving nodes request prediction
and pending destination storage. `BB0910` resets world marks, but for
nonzero approach time preserves progress at `+110`; neither it nor `BB0B90`
clears the three scene flags at `+12A`. In-place playback therefore keeps
these fields by node identity within the player. A fresh clone starts from
the template instead (`BB0783..BB07D4`).

All 72 schedules match across 5,184 frames, including 1,676 pose reuses,
112 zero-delta updates, 1,816 pump passes, 3,070 deliveries, 136 retries
and 930 prediction exchanges. Checks include the live mark fields,
private clock, callback order, buffered tracks 0–2, published local,
character world and all twelve transform-event words. The fixtures use
in-place nodes, a one-bone rig, externally supplied nonidentity character
frames, identity pending tracks and zero generation prediction offsets.

### Object graphs and Gamebryo sequences

```sh
objects="$meshes/dlc01/sharedbehaviors"
dotnet "$sim" --play-sequences "$objects/stagesnoloopssound/behaviors/behavior.hkx" \
  tools/hksim/cases/object-stages.json > stages.json
dotnet "$sim" --play-sequences "$objects/blendbetweenstatesvariables/behaviors/behavior.hkx" \
  tools/hksim/cases/object-blend.json > blend.json
dotnet "$sim" --play-sequences "$meshes/clutter/eyeofmagnus/eyeofmagnus01.hkx" \
  tools/hksim/cases/object-eye.json > eye.json
dotnet "$sim" --play-sequences "$meshes/weapons/boundweapons/boundbow/boundbowproject.hkx" \
  tools/hksim/cases/object-bow.json > bow.json
dotnet "$sim" --play-sequences \
  "$meshes/dungeons/nordic/doors/animated/rotatingdoor01/norrotatingdoor01.hkx" \
  tools/hksim/cases/object-door.json > door.json
dotnet "$sim" --probe-objects "$meshes" > objects.json
```

These are real behaviors with **supplied** controller intervals and text
keys. A standalone behavior uses a one-bone character. Pass the object
project instead to follow its character, skeleton and behavior links and
sample real HKX clips with the saved default event mode. Both routes use
the Skyrim wrapper pump without actor movement data. `controllers` maps
sequence names to `end`, optional `start`
(0), `frequency` (1), `loop` (false) and ordered `keys` (`time`, `text`).
Omit a name to simulate failed lookup. Optional `variables`, `variableFrames`
and `events` apply before zero-based updates at `hz` (30 by default).
The trace records controller callbacks, active clocks, immediate notifications,
nested updates, queued deliveries by pass and the combined export list.
No Ni scene graph is rendered.

`54CAD0` resolves the whole text first, then the prefix before the first
period, with the remaining text as payload. Controller and key lookup
ignore ASCII case (`EB0FD0`, `EB2C20`). The event uses the graph's
spelling; the payload keeps its original case, dots and empty suffix.
Unknown keys are ignored.
The stages example delivers the complete dotted `SoundPlay` name on
frame 0, changes state at 3 and 11, and sends `example.object` as a
payload at 4. In the blend example the two controller weights first
change to 0.97 and 0.03 at frame 5, one update after the input change.
The Eye example drives both FX controllers alongside a 62-bone skeleton.
The supplied notifications at 3, 90, 145 and 230 switch the skeletal arm
from `State01` through `Seq01`, `Seq01.hkx`, `Seq00.hkx` and back.
These are test inputs, not inferred controller timings.
Bound Bow supplies a key at 0.28 s on the zero-weight FX arm. It sends
`BoundBowFXEnd` at frame 8 and switches to `mLoop` while the skeletal
arm is in `DrawNock`. After `BowRelease` at 70 the skeletal clip itself
sends `BowReleaseOut` at 93, returning to `DrawHeavy_Still` by 94.
On the rotating door, the second arm has no pose weight. It switches
from `StationaryClip` to `RotateLeftClip` at 3 and back at 35, then
to `RotateRightClip` at 55 and back at 110. Its expressions drive
`fRotateSpeed` on the first arm. The stationary phase still drifts
at the native signed minimum rate.

`--probe-objects` discovers project packfiles and tagfiles by path, excluding stems
with actor movement caches. It preserves duplicate stems and reports
whether each name occurs in the merged object list. Each project gets
30 wrapper updates at 30 Hz, seed 0, one-second nonlooping sequence
controllers without text keys, and no external events. The 1.7.104
run completes 414 of 421 projects (401 of 408 without `.hkt` files),
including all 27 mixed behaviors: 12,420 updates, 7,440 skeletal clock
observations and 6,780 controller samples. Six unlisted projects point to
the absent `Fireball01HandEffects` character; `shoutimod.hkx` names none.
The 380 non-actor AnimationData entries are not a file inventory.

At `B1D834` Skyrim skips destinations
outside the output pose. The source stride stays intact. The native
comparison includes 100 interleaved samples across five widths and 99
samples of the actual 19-track Crossbow and Dwemer Repository splines
on their 10- and 7-bone rigs. Explicit maps still require valid, unique
destinations. Mirroring and private offset sampling of wider assets are
unverified.

Pass a `SequenceService` to the graph player for `BGSGamebryoSequenceGenerator`.
`Unavailable` represents a missing singleton. An omitted service is an
unsupplied dependency. `BAF630` defers lookup to `BAF650` after advancing
time. `SequenceService.GraphAvailable` can delay that lookup further
while time keeps advancing. A failed lookup with an available character
graph consumes the attempt. `54CA40` receives unwrapped generator time
with the clamped `BAFA60` weight. The key period is `(end-start)/frequency`.
Each interval compares its two float32 endpoints once, preserving key
storage order across a wrap. `BAF930` stops a bound controller on retirement.
`BAF4F0` copies character world and clears the local validity bits. A
sequence supplies neither a dense reference pose nor a movement entry.

`native_sequence.py` runs 112 cut/fade schedules on 1.7.104, including
all three percent modes, missing controllers, a missing service, looping,
event masks and unsorted keys. Controller lookup, resolved keys, external
sampling and stop are supplied; Skyrim executes the generator, weight and
duration calculations, queue insertion and parent generation. Comparisons
cover 4,032 frames, 1,800 controller samples and 1,140 delivered key events.
Another 96 schedules supply the graph pointer at `BAF6BD` on different
updates, including retirement before lookup and interrupted transitions:
3,264 frames, 486 delayed observations, 66 attempts and 294 samples.

`--play-sequences` uses `new SequenceService(scene.Open)` with a
`SequenceScene` built from the supplied controller definitions and graph
event names. Each sample records the generator's `time` and a separate
controller `clock`. `54C99E` sets the offset to minus the lookup delta;
`F57648` adds the offset and `F58A80` accumulates float32 differences times
frequency. The controller's `local` time clamps or loops within the keyed
interval. Looping retains the first exact upper endpoint. Two bindings
to one `SequenceController` share this clock. A second open replaces the
offset even if `F57D50` declines activation. Either stop deactivates it.

`native_sequence.lookups` executes `54C830`, `EEB7A0`, `54CAD0`, payload
allocation, `F57D50`, `BAFBA0`, `54CA40`, `F573E0`, `F58A80` and `F57ED0`
on supplied Ni objects. The fixture provides RTTI responses, fixed-string
storage, CRT calls, a single-thread heap and colliding name tables. There
are 84 lookup cases, 192 resolved keys and 324 controller clock samples,
including missing links, starts above zero, backward seeks and a second
binding to an active controller. These cases have no interpolator targets;
controller time is not a rendered NIF pose.

### Replay with an attached NIF

```sh
dotnet "$sim" --play-nif "$meshes" "$models/weapons/boundweapons/boundbow.nif" \
  < tools/hksim/cases/nif-bow.json > nif-bow.json
dotnet "$sim" --play-nif "$meshes" "$models/clutter/eyeofmagnus/eyeofmagnus01.nif" \
  < tools/hksim/cases/nif-eye.json > nif-eye.json
dotnet "$sim" --play-nif "$meshes" "$models/creationclub/bgssse001/effects/fishing/fishingeffectimperial01.nif" \
  < tools/hksim/cases/nif-fishing.json > nif-fishing.json
dotnet "$sim" --probe-nifs "$meshes" "$models" > scenes.json
```

`$meshes` is the extracted HKX tree. `$models` is the extracted NIF tree;
the directories may be the same. Use the same input plan as for
`--play-sequences` but omit `controllers`. `hksim` uses NIFSharp to read
the single footer root, its `BSBehaviorGraphExtraData` project path and
the first `NiControllerManager` in its controller chain. `sceneSource`
lists the manager and sequence block indices, names, clock intervals,
frequencies, loop flags and raw text keys. It accepts Skyrim streams
83 and 100. Boolean target writes are opt-in. Particle simulation and
rendering are excluded.

Add `"sampleFloats": true` to a `--play-nif` plan to inspect the raw
`NiFloatInterpolator` contributions at each active sequence's local
time. `calls[].floats` records the source block, controller block, node
name, interval index and nullable value. Reusing an interpolator block
preserves its cursor. This diagnostic samples before blending, including
zero-weight contributions. In `nif-bow.json` the two sequences overlap
at frame 90; their 121 controller samples yield 847 scalar samples.

```sh
dotnet "$sim" --sample-nif-floats "$models" > floats.jsonl
python3 tools/hksim/native_nif_float.py "$exe" < floats.jsonl
```

Of 61,117 controlled blocks on the 909 scene managers, 30,112 hold
`NiFloatInterpolator` across 781 scenes. The comparison includes all
80,412 keys: 25,556 quadratic curves, 2,106 linear, 14 TBC and 2,436
unkeyed poses. It reconstructs the scalar stream from NIFSharp fields
and runs `NiFloatData::LoadBinary` (`F60960`), the key readers, tangent
preparation and `NiFloatInterpolator` slot 41 (`F616A0`). The fixture
supplies stream reads and array storage. All 301,120 results, cached
times and cursor indices matched bitwise, including 120 unset results.
Five synthetic controls add 50 observations including step keys.

`F6ECB0` extrapolates before the first key and holds after the last.
It advances past an upper key only on strict greater-than. At a shared
endpoint the cached interval can depend on seek direction. `F8E240`
uses the second tangent of the left key and the first of the right.
`F94600` reflects TBC endpoints before `F94710` computes duration-scaled
tangents. `F98A10`, `F98A40` and `F98AB0` retain float32 operation order.

Set `"blendFloats": true` to evaluate manager-controlled scalar blends
once after each wrapper step. `blendTrace` reports the blend block, live
input count and nullable result. `floatStreams` contains the key data
for the native replay. `sampleFloats` uses separate cursors so raw
diagnostics cannot advance inactive blend inputs.

```sh
dotnet "$sim" --play-nif "$meshes" "$models/magic/runelightningprojectile01.nif" \
  < tools/hksim/cases/nif-lightning.json > lightning.json
python3 tools/hksim/native_nif_float.py "$exe" --replay < lightning.json
```

All 30,112 scalar inputs resolve to 7,185 manager-controlled blends
with zero threshold, ordinary weights and saved priority zero.
`FFD7F0` matches the nine lightning IDs case-sensitively; `F9B7A0`
matches emitter IDs case-insensitively. `F57D50` takes the first free
slot via `F5C410`. `F57670` writes only the single-source time when
one slot is active. Adding another drops that cache; `F5C550` restores
the surviving array time on removal. `F5C720` and `F5CF10` normalize
multiple sources differently. `F68A10` subtracts unavailable weights
from one before division. The 96 native schedules compare 2,496
membership and result snapshots and 9,984 source times, including
nonzero priorities, missing poses, interruptions and slot reuse.

Replaying the supplied controller calls for Bound Bow, Eye of Magnus,
Imperial fishing and rune lightning matched 840, 5,400, 3,360 and
4,350 native scalar results bitwise. Every Eye result has two inputs.
The fixture preallocates slots and supplies the post-step visit order;
it does not verify scene traversal, allocator growth, non-default easing
or application to shader and particle targets.

`"blendBools": true` adds `NiBoolInterpolator` and
`NiBoolTimelineInterpolator` inputs to the same `blendTrace`. Boolean
streams are listed separately in `boolStreams`. The lightning case
enables both kinds. The native `--replay` command checks both.

```sh
dotnet "$sim" --sample-nif-bools "$models" > bools.jsonl
python3 tools/hksim/native_nif_bool.py "$exe" < bools.jsonl
```

`F74E40` loads `NiBoolData` with one-byte values. `F8FE00` caches the
left interval even when `F920C0` returns the right key. The ordinary
update (`F75B20`) and timeline update (`F76330`) both cache successful
results only. When the raw value repeats, the timeline scans strictly
between the old and new interval indices, wrapping on backward seeks.
An opposite intermediate key inverts the output for that sample, not
the raw history. Repeating the same time returns the cached pulse.
`F72C00` uses the scalar slot rules and compares the surviving weighted
average against 0.5 inclusively.

The 578 scenes with boolean inputs contain 6,997 ordinary and 7,333
timeline blocks, 8,813 keys and 3,317 blend targets. All 171,960
samples matched, including both indices, raw history, 155 pulse
observations and 156 unset results. Eight controls add 96 samples.
The 96 mixed slot schedules compare another 2,496 boolean results.
Rune lightning, Eye of Magnus, Imperial fishing and the 180-frame
`dlc01/effects/dlc1eclipseburstfx01.nif` startup matched 8,200 boolean
results, including 534 unset and 3,600 with two sources.

`"writeBools": true` includes `blendBools` and visits each distinct
manager-controlled `NiVisController` and `NiPSysModifierActiveCtlr` in
first controlled-block order after each wrapper step. `boolTargets`
describes the links and `targetTrace` records the resulting object
flags, modifier activity, setter calls and cumulative update flags.
This is a supplied visit schedule, independent of the renderer's
scene traversal. Emitter and lightning booleans remain blend outputs.

The replay executes the `EE064F` flag normalization tail, `F8A340`
visibility update, `FA0E70` modifier lookup and `FC1790` active update.
The fixture supplies particle system RTTI and interned name identities.
`F8A426` changes only the application cull bit. A hidden-to-visible
edge ORs `0x1000` into the visit context. `FB57D0` calls slot 40
(`F9D7B0` for drag and bomb modifiers) only on an actual change.
Invalid blends preserve previous state.

The saved blocks include 820 visibility targets and 1,530 modifier
targets across 459 scenes. Six native replays matched 36,750 visibility
visits, 10,140 modifier visits and 88 setter calls. Use `writeBools`
with the Eye and lightning cases above, `cases/nif-soul.json` with
`effects/fxalduinsoulescape.nif`, and 180 frames at 30 Hz for
`water/dlc2oceanwavecurveouter.nif`, `effects/fxtg09nocturnalbirds.nif`
and `dlc01/effects/dlc1eclipseburstfx01.nif`. The last scene hides nine
objects on frame 0 and reveals them on frame 7.

`"blendPoints": true` adds `NiPoint3Interpolator` inputs and
three-component results to the same replay. `pointStreams` preserves
the float bits of the saved keys. To isolate the interpolators:

```sh
dotnet "$sim" --sample-nif-points "$models" > points.jsonl
python3 tools/hksim/native_nif_float.py "$exe" < points.jsonl
```

`NiPosData::LoadBinary` (`F714C0`) prepares cubic coefficients before
sampling. `F84CF0` rejects the full unset triple. `F6FDB0` retains the
last scanned upper time, initially zero, and `F8EF40` evaluates the
left key's polynomial even past the final key. With a nonzero final
tangent a second out-of-range sample can therefore differ from the
first. `F73DC0` normalizes a blend by multiplying each component by
the rounded reciprocal of the surviving weight.

All 2,467 saved point inputs (6,628 quadratic keys in 265 scenes)
link to 642 blends. The native comparison matched 29,604 samples
bitwise, plus 60 control samples covering poses, linear, quadratic,
TBC and step interpolation. Bound Bow, Eye of Magnus, rune lightning
and eclipse burst matched 4,200 blended triples including 1,200 with
two sources. This checks the interpolator output, before shader writes.

For isolated `NiTransformInterpolator` playback, including dormant
sequences, use:

```sh
dotnet "$sim" --sample-nif-transforms "$models" > transforms.jsonl
python3 tools/hksim/native_nif_transform.py "$exe" < transforms.jsonl
```

`NiTransformData::LoadBinary` (`F70500`) loads rotation, translation
and scale in that order. `F6F670` resolves quaternion signs in sequence
before clamping W. `F6E150` samples three independent scalar key
groups for XYZ rotations. Quaternion tracks use `EF8B30` directly
or three times via `EF8F90` for cubic interpolation. Scale cleanup
at `F70741` follows tangent preparation. The native fixture supplies
the stream, allocator, floating-point classification and host `acosf`
and `sinf`. `F63410` reads the saved pose and resolves its data link.

The comparison checks all eight output words, validity, cached time
and key indices after each `F63840` call, including repeated times,
backward seeks and two past-end samples. The 525 scenes contain
14,163 transform inputs: 618 poses and 13,545 animated inputs. Of the
rotation tracks, 10,332 use XYZ, 659 TBC and 44 linear quaternion
keys. All 155,793 installed samples matched bitwise. Synthetic inputs
also exercise unset poses, single keys, step and quadratic quaternions,
nonuniform TBC controls and invalid scale values.

`"writeShaders": true` enables both scalar and point blends and visits
the five supported effect, lighting and alpha-test controllers after
the graph step. `shaderTargets` identifies properties, selectors and
fields. `shaderTrace` records writes and previous values by property.
Fields with no observed write start unknown. UV scales and offsets have
two banks. `uvBanks` selects the effective bank (`First` or `Second`)
from a frame onward, defaulting to `Second` as in the PE initial data.
The game XORs `+20D69D0` and `+20D69D4`; `93DB08` and `93DB7B` switch
the second word around one scene update. The caller supplies the bank
schedule, controller visits and distinct material storage.

```sh
dotnet "$sim" --play-nif "$meshes" "$models/effects/trailerfx/tfxdragondissolve.nif" \
  < tools/hksim/cases/nif-shaders.json > shaders.json
python3 tools/hksim/native_nif_float.py "$exe" --replay < shaders.json
```

`157BED0` converts falloff angles from degrees with the imported `cosf`
and calls `152ADF0` for effect alpha (lower bound only). `157AC20`
stores lighting alpha unchanged and writes the emissive multiplier to
the property. `157C540` writes RGB without touching alpha. `157B890`
selects material specular or indirect emissive storage. `157CA50`
checks for an absent alpha target, clamps to [0,255] and truncates.
The fixture runs the native offset initializers, supplies host `cosf`
and checks every destination byte and write span. The dissolve,
`effects/ashpileghostdark01.nif` and `dlc01/traps/lighttrap/lighttrap01.nif`
startup cases together exercise all 24 installed selector combinations
in 10,200 writes. The Skull of Corruption destruction scene also
exercises negative alpha and nonzero falloff angles.

To check simultaneous controller inputs across an extracted corpus,
stream one 30-frame schedule per scene. A load failure is an explicit
excluded row; a native mismatch stops the comparison at that scene.

```sh
dotnet "$sim" --sample-nif-controllers "$meshes" "$models" > controllers.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < controllers.jsonl
```

The comparison supplies graph calls and checks controller clocks, slot
membership, blend values and target changes against the executable.
`withBlends` counts only scenes with at least one active scalar, point
or boolean blend. A scene can exercise clocks or inactive targets
without exercising any blend. Missing sequence lookups are counted
separately from failed scene loads.

To isolate the downward pass and controller ordering from their effects:

```sh
dotnet "$sim" --sample-nif-visits "$models" > visits.jsonl
python3 tools/hksim/native_nif_visits.py "$exe" < visits.jsonl
```

`EE0930` dispatches slot 44. `EE24D0` visits the node's controller
chain before reading its cull bit and passing inherited culling to
children in array order, skipping null links. Ordinary hidden nodes
still receive updates. `FE0040` skips hidden damage stages. `F99A30`
can defer particle systems and mark the shared update context. With
controllers enabled and object flag `0x40000`, `EFC7A0` and `F0B0D0`
visit shader then alpha. `EF26B0` follows the property's own controller
links. A sequence's controlled-block list is not a visit schedule.

All 909 models matched across four input flag combinations: 3,636
passes, 90,092 object entries, 24,932 controller calls and 954 passes
reporting deferred particles. This isolated fixture executes the native
traversal using supplied world-space particle setup, records slot 39
instead of running controller bodies and isolates transform and bounds
callbacks.

Set `"sceneVisits": true` with `writeBools` or `writeShaders` to run
those controller bodies during the downward pass instead of the direct
target tests. `--sample-nif-controllers` uses this mode with both groups.
`sceneTrace` records all controller IDs in visit order, inherited culling
and the final shared flags. `hierarchy` contains the root, child slots,
properties and controller chains used to reconstruct the native scene.
The comparator runs the selected controllers from the game's slot-39
calls, checking their results before the next sibling. Other calls,
including the manager in this schedule, are recorded without executing
their bodies. Graph publication and diagnostic blend sampling precede
the pass. The schedule does not infer a renderer clock.

907 of 909 installed scenes completed 27,210 frames. The native
comparison matched 675,000 object entries (27,508 inheriting culling),
437,640 controller calls, 312,550 blend samples in 788 scenes, 172,597
shader writes, 16,883 unchanged shader visits, 24,600 visibility visits
and 45,900 modifier visits. Only the missing ScorpionTrap project and
the zero-character ShoutImod project were excluded. In
`creationclub/vsvsse002/effects/webtrapmarker.nif` the sequence publishes
an input for controller 44 but no property chain visits that controller.
Its blend is still checked. Four detached color controllers in the
Sigil Stone assets likewise have no visits despite saved target links.

Supply `sceneTimes` with `sceneVisits` to execute the root manager as
well. Use one finite timestamp in seconds per frame, independent of
`hz`. The manager must be first on the root chain. The graph's sample
calls remain in `trace`; `managerTrace` records each additional update
before the targets read their blends. For a separate, deliberately
asynchronous clock with a hold, backward seek and large forward jump:

```sh
dotnet "$sim" --sample-nif-managers "$meshes" "$models" > managers.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < managers.jsonl
```

`54CA85` calls `F573E0` with generator time. An active manager's slot
39 (`F4FE10`) calls it again with context time. `F5B6E0` appends a
newly active controller only if absent. Stopping removes blend slots
immediately, but the array entry survives until the manager checks
the state after the call, removes the entry and revisits a moved tail.
The native comparator runs the manager inside `EE0930` and checks
identity, activity and all four clock words at `F4FE68`.

The 907 timed schedules matched on 27,210 manager passes, 31,787
sequence visits, 159 removals (158 tail swaps), 312,550 blend samples
and 172,750 shader writes. Relative to the graph-only clock, the test
timestamps changed 64,932 blend results in 546 scenes. These are
supplied context times; live frame timing and manager activation
policy still require a game trace.

Set `"writeTransforms": true` with `"sceneVisits": true` to run the
root `NiMultiTargetTransformController` on its actual visit. Use
`--sample-nif-locals` for this option together with the timed manager,
boolean and shader schedules:

```sh
dotnet "$sim" --sample-nif-locals "$meshes" "$models" > locals.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < locals.jsonl
```

`transformSource` supplies saved target slots (including holes), the
relevant object palette, key streams and initial locals. `F5A540`
resolves names through `F00A70`, searches for the object pointer before
using an empty slot and marks the corresponding blend manager-controlled.
An unresolved name does not bind: the Cyclone Shout projectile has no
palette entry for `DLC2CycloneShoutProjectile02`. The fixture supplies
interned symbols, a one-bucket dictionary and preallocated slots for an
existing non-cumulative controller. It checks the resulting blend
pointers before activation.

`F67D10` normalizes even a single rotation. `F68010` aligns quaternion
signs to the running sum and discounts missing translation and scale
weights independently. `F5DB00` keeps absent local channels and writes
the absolute value of a valid scale. `transformTrace` reports blend
inputs, sparse values and all 13 local words in native matrix order;
`SequenceTransformController.Update` writes `SceneLocal` values for
use with `SceneBones`. The comparator checks the slot-37 result inside
slot 39 and the resulting locals after the controller returns. This
does not execute world propagation, bounds updates or Havok pose import.

The initial transform-only pass (before path interpolation) matched
13,985 links, one palette miss, 122,160 visits and 120,750 valid writes
across 899 scenes, including 5,034 multi-source results and nine negative
input scales. Eight scenes required path interpolators in addition to
the two unavailable graph resources.

`NiPathInterpolator` now shares transform blend slots with ordinary
transform curves. For isolated coverage of dormant sequences too:

```sh
dotnet "$sim" --sample-nif-paths "$models" > paths.jsonl
python3 tools/hksim/native_nif_transform.py "$exe" --paths < paths.jsonl
```

`F64890` and `F649D0` load and link the position and percentage curves.
`F8ED20` samples curvature at 21 fractions per segment. Constant velocity
uses the five-point integral at `F66BF0` and up to 32 Newton corrections
at `F66680`; ordinary playback searches by key time, retaining the old
index on endpoint clamps. `F650E0` stores the sample time at `+74` but
tests `+10` for reuse. `F66098` builds the follow frame from the tangent
and world Z. Keep the two rounded products of each cross-product component
separate: fused arithmetic changes quaternion bits.

The native comparison matched 45 paths from eight installed scenes
(222 cumulative lengths and 3,240 samples), plus 234 samples on 18
controls covering all three follow axes, flip, position-only output,
negative laps, repeated timestamps and backward seeks. It checks the
curvature, lengths, both indices, time and sparse transform words.
The fixture supplies stream links, storage and host `fmodf`. The supported
position keys are quadratic; banking and `AllowFlip` remain unsupported.
With these paths enabled, `--sample-nif-locals` matched 14,128 links,
one palette miss, 123,750 visits and 122,340 writes over 27,210 frames
in all 907 runnable scenes. The Scorpion Trap project is missing and
ShoutImod has no character.

Supply `worldCounters` (one unsigned integer per frame) with `sceneVisits`
and `writeTransforms` to propagate globals. `worldSource` contains initial
locals and particle/value-node settings. `worldTrace` records the actual
update order, current and previous NiTransforms and the stored counter.
The supplied counter models `+33363F4` independently of `sceneTimes`.

```sh
dotnet "$sim" --sample-nif-worlds "$meshes" "$models" > worlds.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < worlds.jsonl
dotnet "$sim" --sample-world-history |
  python3 tools/hksim/native_nif_visits.py "$exe" --history
```

`EE2526` and `EE0B86` call slot 48 after controllers. `EEBF40` composes
the current parent and local via `3059A0` or copies the parent on bit 9.
It snapshots history on an increasing counter, zero or context bit 1.
`EF5C60` replaces identity history with the newly computed world; the
one-shot reset at `EEC122` does so regardless of old contents.
`FD36E0` can then replace orientation on a value node. `F02F60`
preserves billboard orientation. Particle `F99F40` runs **before**
controllers; world-space particles retain only the composed scale.

The comparison matched 674,850 world updates over 907 scenes, including
115,789 with different current and previous words. Five hidden damage
stages per pass explain the difference from 675,000 downward entries.
The 352 separate history checks include nonidentity starting rotations,
near-unit scale, counter wrap, parent copies and forced history resets.
The fixture starts installed objects at identity (`EE118C`), supplies
the resolved parent links and omits external transform providers,
camera-facing changes during rendering and bounding-volume evaluation.

Add `"writeBounds": true` to that schedule to enable bounds, or run:

```sh
dotnet "$sim" --sample-nif-bounds "$meshes" "$models" > bounds.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < bounds.jsonl
```

`boundSource` supplies model spheres, static alpha-sort bounds and skin
palettes. `boundTrace` follows the downward pass: geometry runs slot 47
after its world update but before property controllers. Nodes accumulate
children in storage order (`EE255B`, `EFECA0`), retaining the old center
if no radius word is nonzero. This also applies to billboards; the inline
pass does not call `F02ED0`. `157030B` sets bit 13 from an enabled,
nonzero alpha-sort radius. `15707F0` transforms this sphere instead of
using child bounds. The installed schedules exercise 101 such nodes and
two with zero radius.

`F097D9` links each bone to a live world transform. `F09CB0` combines
its bone spheres at the geometry's visit, then applies the skin transform
composed with the inverse skeleton-root world (`6BDFD0`, `3059A0`).
`EFC810` applies the shape world separately. A final-world palette is
incorrect: 357 of 7,118 linked bone slots occur later than their shape.
These are render bounds, not Havok collision shapes. The fixture supplies
resolved skin links and model data; it does not simulate particle births,
dynamic bound modifiers or alternate skin providers.

The 907-scene comparison matched 674,850 bounds (396,297 nonempty),
including 14,700 intermediate and final skin bounds from 213,540 bone
slots. Of 490 shapes with skins in the runnable scenes, 172 changed
their bound over the 30-frame schedule. `--sample-world-history` also
checks the inverse, sphere containment, near-coincident centers, signed
scaling, static geometry and bit 22 against native calls.

`"writeScalars": true` requires `sceneVisits` and enables particle
modifier parameters and `NiFloatExtraData` writes:

```sh
dotnet "$sim" --sample-nif-scalars "$meshes" "$models" > scalars.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < scalars.jsonl
```

`FA0C60` links the first matching modifier in list order. `F97180`
looks up extra data by interned name in a pointer-sorted array (`EEAE90`).
`scalarTargets` supplies the saved field words and link candidates.
`scalarTrace` records the resulting word and whether slot 39 actually
wrote it, even when unchanged. `FC0A70` dispatches slot 63 for speed,
declination, planar angle, initial radius, lifetime, gravity strength
and initial rotation speed. `F691A0` writes float data directly.

The 907-scene pass included 555 controllers across 198 scenes. Native
linking and dispatch matched 16,080 stores (1,170 two-source) and 570
holds, including 150 extra-data visits. The fixture supplies interned
symbols, particle-system RTTI and a single thread ID for the lookup lock.
This tests state publication, not particle integration or the consumer
of `hkVis:` data.

`NiPSysEmitterCtlr` consumes the **dominant source** of each of its two
blends, not their interpolated averages. `F5C9A0` returns the single
slot or the first strict positive maximum normalized weight. With
emitter visits enabled, these `blendTrace` entries report `dominant`
and `time` instead of `value`. Sampling just to show a value would change
the source cursor before the actual controller reads it.

```sh
dotnet "$sim" --sample-nif-emitters "$meshes" "$models" > emitters.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < emitters.jsonl
```

For `--play-nif`, supply `writeScalars`, `sceneVisits`, `sceneTimes`
and a `particleFrames` array with one `{ "time": 0, "scale": 1,
"previousScale": 1, "rateScratch": 0 }` per pass. These are supplied
particle-system words (`+18C`, `+180`, `+184`) and optional rate scratch,
independent of the graph and scene clocks. The CLI applies the same
system inputs to all emitters; `SequenceEmitter.Update` accepts them
per visit. The probe changes scale, repeats and reverses scene time,
and supplies either zero or 13.25 as the scratch float.

`F9AAF0` advances a controller clock (`EF86D0`), checks lifetime on
long loop gaps, and remembers the selected birth-rate interpolator.
Switching sources initializes the cursor without emitting. A backward
context timestamp resets the previous time to `-FLT_MAX`. Midpoint
extrapolation can then fail. `F9B0E7` ignores the failure and consumes
the output slot anyway. `usedScratch` marks these visits; if no word
is supplied or already written, the simulator rejects that sample.
`F9BCF0` carries the fractional count and caps each request after
16-bit narrowing. `emitterTrace` reports the fraction, callback time and
particle ages as signed float32 words. The native fixture preallocates
age storage and records slot 42 calls including zero counts. It does
not infer live stack contents, particle update times or actual births.

The 907-scene comparison included 922 attached emitters in 477 scenes,
27,660 controller visits and 53,280 dominant selections (7,316 with
multiple sources). All 11,482 calls matched, including 3,864 empty
calls, 570 at the 15-particle limit and 27,553 requested ages. The
1,226 scratch-dependent visits are conditional on the supplied words.
The installed looping emitters have saved nonzero phases; the random
phase draw for a zero phase (`F9A80C`) is not supplied here.

To check the next stage independently, feed requests to volume emitters:

```sh
dotnet "$sim" --sample-particle-births |
  python3 tools/hksim/native_particles.py "$exe"
```

`SequenceParticleBudget` accumulates the world count (`F05630`) and
consumes it at `F055E0`. Over budget, the factor is the square of the
rounded limit/count ratio. `SequenceParticleEmitter` carries the unused
fraction per emitter (`FA03B0`). Age rejection precedes reservation in
the system's shared pending range (`FA3E20`); a full range stops the
request. `EF2CA0` builds 512 direction entries by repeated addition.
`FC0620` uses the transposed system orientation and reciprocal scale
to place the emitter object. Position uses the relative scale, velocity
only the rotation. Box dimensions are XYZ, cylinder dimensions are
radius/height and sphere uses X as radius.

Both emitter constructors (`FA07E4`, `FA08B5`) start the remainder at
0.5. The fixture executes the volume constructors; half the schedules
retain this value and half restore a zero remainder. The 384 schedules
matched 1,920 calls and 39,991 supplied CRT draws, including 1,419
reduced-budget calls. All 4,699 births matched through `F999C0`
(1,568 box, 1,567 cylinder, 1,564 sphere), including all 16
combinations of optional color, radius, size and image storage. The test
supplies already allocated arrays, initial occupancy, global counts,
worlds and parameters. The callback observes the initial record before
modifier execution; mesh emission and simulation of surviving particles
are separate operations.

To drive these births inside the real controller traversal:

```sh
dotnet "$sim" --sample-nif-volumes "$meshes" "$models" > volumes.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < volumes.jsonl
```

In `--play-nif`, add `worldCounters`, `writeTransforms` and `volumeDraws`
to the emitter plan. `volumeDraws` supplies 15-bit CRT results in scene
order for volume emitters only. `volumeSource` contains their saved
settings and array descriptions. `emitterTrace.visits[].births` records
the consumed draws, current settings, relative transform, pending range
and initial particle records. Mesh emitters still report requests only.
The fixture uses the same objects as the live scalar and transform
controllers. It reads both worlds at the emitter visit: in three systems
the origin occurs later in the hierarchy. Capacity comes from `BS Max
Vertices`, not `Num Vertices`. Color and texture index storage are
optional; radius and size are allocated by `F139FB` and `F13AF9`.

This probe deliberately accumulates pending births without an intervening
`F99510` pass. The budget factor and system radius scale are one. It
requires one volume controller per system and stops before particle
initializers at `F999E8`. A full buffer here measures pending reservations,
not steady-state particle occupancy.

The comparison passed all 907 runnable scenes. The 473 volume emitters
in 251 scenes received 6,221 calls with 11,336 requested ages. After
67,716 draws, 7,456 records matched bitwise: 4,264 box, 2,346 cylinder
and 846 sphere. Of 14,190 visits, 1,115 saw fields different from the
saved values and 606 births used those changed settings. By the last
pass 113 systems had filled their pending storage.

### Particle updates

```sh
dotnet "$sim" --sample-particle-life |
  python3 tools/hksim/native_particles.py "$exe"
```

`SequenceParticleSystem.Update` runs an ordered schedule of active
modifiers over ordinary `NiPSysData` (`F99510`, slot 57). `FAB490`
admits pending records before the reset check. Backward time or an
explicit reset discards them. `FA68E0` visits particles in reverse,
clamps negative elapsed time to zero, and removes only ages strictly
above lifetime. `FAB3C0` copies the last surviving record, including
optional channels, into each hole. `FB74C0` advances positions and
overwrites the time word initially set to birth time. Changing the
order of these two modifiers changes the elapsed time seen by aging.
An empty emitter (`FA0380`) ends the pass. `157E280` uses supplied
view distance and flags to update the next emission scales. Missing
view data models a null property and retains all three words.

`FA80D0` computes a sphere from a rotating subset of particle extents.
Automatic skip initializes on the first nonempty bound update. The
pass starts with the center of particle zero and merges cached slots
starting at one. The system clears its model bound every pass; a skipped
modifier may retain an older data bound. `BoundPresenceChanged` reports
the zero/nonzero radius transition used to dirty the parent.

36 synthetic schedules executed the native emitter, initializer chain,
update and budget feedback for 1,368 passes. Comparisons covered 9,724
births, 85,114 active records, 6,348 modifier updates, 6,218 removals
including 4,255 tail copies, 48 resets, 50 early stops and 159 parent
notifications. The fixture supplies the ordered chains, times, random
draws, view and allocator. It uses no death-spawn callback, specialized
strip or mesh data, force modifiers, or post-update rendering callback.

### Particle controller clock and feedback

```sh
dotnet "$sim" --sample-nif-updates "$meshes" "$models" > updates.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < updates.jsonl
dotnet "$sim" --sample-particle-feedback |
  python3 tools/hksim/native_particles.py "$exe"
```

`"particleUpdates": true` in `--play-nif` takes the particle time from
the preceding update of that system instead of `particleFrames.time`.
It requires `writeTransforms` and `particleFrames`; scales and scratch
still come from the plan. `updateSource` and `updateTrace` identify
the clock, its state and whether it published. `systemTime` in each
emitter visit is the input *before* that publication.

All 922 installed update controllers follow a single emitter at the
tail of the chain and have flags 76, frequency one and zero phase.
`FA27F0` forces clamp, temporarily widens the limits, finds the first
emitter and checks **its** cycle and live lifetime. A large loop gap
can consume the input without advancing scaled time. `FA292E` clears
both limits before dispatch through `F99500` to slot 57. The stock
probe executes this path through slot 56, supplying the time store at
slot 57. Across 907 runnable scenes all 25,842 publications and 1,818
holds matched. Relative to the supplied 30 Hz particle clock, 10,359
request times and 5,905 birth timestamps changed.

The feedback probe executes slot 57 itself with the controlled modifier
chains above. It varies phase, positive, zero and negative frequency,
enable and force flags, looping lifetime and view. Pending particles
survive held updates. 36 schedules matched 975 publications, 393 holds,
9,666 births, 68,074 active records, 315 resets and 2,164 removals.
These schedules supply birth requests and use the previously integrated
system time to date the next batch. Full installed modifier chains are
not yet reproduced by this test.

### Particle appearance

```sh
dotnet "$sim" --sample-nif-appearance "$models" |
  python3 tools/hksim/native_particles.py "$exe" --appearance
```

`BSPSysSimpleColorModifier` (`157D420`) samples RGB and alpha separately.
An empty RGB interval selects the middle color rather than dividing by
zero. The final RGB endpoint still runs the interpolation arithmetic.
`BSPSysScaleModifier` (`1003BD0` → `1007700`) replaces the size multiplier
from an evenly spaced table, selecting the last entry directly at one.
Bounds then use size times radius.

The probe loads all saved curves and tests each boundary and its two
adjacent float32 values on ordinary particle arrays. Across 477 scenes,
914 color modifiers matched 23,764 RGBA samples and 805 scale modifiers
with 66,085 keys matched 204,695 sizes. This includes 162 zero-width
first RGB intervals and 97 zero-width second intervals. The fixture
supplies decoded parameters and unit lifetimes; mesh-particle material
propagation is separate.

### Installed particle chains

```sh
dotnet "$sim" --sample-nif-particles "$meshes" "$models" > particles.jsonl
python3 tools/hksim/native_nif_float.py "$exe" --controllers < particles.jsonl
```

`"particleLife": true` requires `particleUpdates`, `writeBounds` and
`volumeDraws`. `volumeSource[].simulation` describes each bound chain.
`updateTrace` records the resulting active rows, pending count, modifier
visits, bound cache and system/data spheres. Check `particleExclusions`
for **each** scene: unsupported volume chains stop at pending births
and unsupported mesh chains at emission requests. Other systems in the same scene
can still run. The probe supplies CRT draws, an unrestricted budget and
a view ignoring distance. It does not execute the post-update renderer.

The initial integrated comparison covered 29 systems in 22 scenes
(17 with all emitter chains bound). It ran the initializer list at
`F999C0` and `F99510` during the actual downward pass, including the
ancestor search through slot 5 at `F9971A`. The nearest `BSFadeNode`
receives the bound-presence notification even across a billboard.
Across 870 visits, 994 births, 4,769 modifier calls and 3,750 active
records matched. Compared with the clock-only run, 769 object bounds
changed, including 142 root bounds. Both probes covered 907 runnable
scenes; successful scene traversal alone does not imply particle coverage.

### Particle rotation

```sh
dotnet "$sim" --sample-particle-rotation |
  python3 tools/hksim/native_particles.py "$exe"
```

`NiPSysRotationModifier` initializes each particle inside the emission
loop (`FB8D60`). The optional axis and angle arrays independently gate
the draws. Only new particles receive changes in initial rotation speed.
`FB8C80` advances the angle using the particle's movement timestamp.
It preserves negative angles and exactly one turn, subtracts whole turns
up to five turns and clears larger values. The probe varies the position
modifier's order, tests both sides of the reset threshold and checks
retirement by tail copy. Across 36 schedules, 109,380 CRT draws, 9,723
births, 45,732 angle/speed pairs and 47,542 axes matched.

The installed-chain probe gained 36 systems across 33 additional scenes.
These all store angles and speeds without axes. Native replay matched
590 rotating births and 1,321 active angle/speed pairs. Live emitter
settings differed from the saved inputs for 113 of these births.

### Scene random stream and particle atlases

```sh
dotnet "$sim" --sample-scene-random |
  python3 tools/hksim/native_particles.py "$exe" --scene-random
dotnet "$sim" --sample-particle-atlas |
  python3 tools/hksim/native_particles.py "$exe"
```

`sceneSeed` supplies the initial seed for the shared `+219E810` stream.
The stock probe uses `0x85e2a41f` per scene. `CE4460` starts at word
623. `CE44E0` refreshes in place at cursor zero and reads the cursor
itself for the last lookahead. Four seeds matched all 7,496 native words
across repeated refreshes. The fixture supplies the independent CRT
draws; it does not reconstruct the game's initial time seed or other
consumers of either stream.

`BSPSysSubTexModifier` (`1003440`) stores signed progress and unsigned
frame count separately. It chooses the count on first update, then
uses `1D6E40` for the first image or loop restart, consuming a draw even
for zero variation. A jump across several steps increments the image
only once. The control matched 64,729 atlas observations across 36
schedules, including retirement, slot reuse and signed step overflow.
The installed probe gained 11 systems and matched 304 live atlas rows
and 198 draws. Without `sceneSeed`, systems needing the stream report
the missing dependency in `particleExclusions`.

### Particle gravity

```sh
dotnet "$sim" --sample-particle-gravity |
  python3 tools/hksim/native_particles.py "$exe"
```

`NiPSysGravityModifier` (`F9C7E0`) resolves the origin from the two
current world transforms. World-aligned direction uses the gravity
object's live **local** orientation. Strength is scaled by 1.6. Decay
uses absolute projected distance for planar forces and radial distance
for spherical forces. With both spherical decay and turbulence, `F9CFC2`
uses the modifier axis for acceleration. Turbulence consumes three CRT
draws per active row even for zero elapsed time, in the same stream as
births. The native harness supplies the host `expf` import.

The control compared all eight combinations of type, decay and
turbulence with one to three fields, different transforms and modifier
orders. 67,996 active rows and 125,295 turbulence draws matched.
The installed comparison gained 112 systems (95 single, 15 double and
two triple gravity chains) in 75 scenes. These systems produced 2,214
births and 8,196 active rows; the 1,458 gravity visits used saved
strengths. A live strength override is supported by the binding but
was not exercised by these visits.

### Particle drag and active force slots

```sh
dotnet "$sim" --sample-particle-drag |
  python3 tools/hksim/native_particles.py "$exe"
```

`NiPSysDragModifier` (`FACBF0`) reduces the velocity projected onto
its transformed axis. `Range Falloff` is the outer radius. The engine
divides by the squared length of the rounded normalized axis, scales
by elapsed time, percentage and the constant at `+1A62DF8`, and caps
the removed fraction at one. Drag and gravity read the previous
modifier's writes in list order.

Enable `writeBools` for live drag. `F996C3` checks the current active
byte at each modifier. `simulation.skipped` lists disabled force slots
in the saved list on a published visit; `visited` counts actual calls
through any early stop. The control matched 68,033 active rows with
interleaved forces. The installed probe gained 128 systems in 63 scenes.
Native replay matched 3,288 drag calls and 531 disabled slots; 69 gravity
calls also used strengths different from the saved words.

### Particle bomb forces

```sh
dotnet "$sim" --sample-particle-bomb |
  python3 tools/hksim/native_particles.py "$exe"
```

`FA71B0` skips particles unless the timestamp increased. With either
decay mode it tests full distance against the cutoff, then computes
attenuation using spherical, cylindrical or planar distance. The
unlinked case uses zero origin and the saved axis without normalization.
The control matched 68,074 active rows across all nine symmetry/decay
combinations. The installed probe added 20 systems in 15 scenes, with
169 bomb calls and 2,524 active rows. Installed cases use spherical and
planar symmetry; cylindrical and unlinked cases are synthetic.

### Inherited velocity and moving scene roots

```sh
dotnet "$sim" --sample-particle-inherit | python3 tools/hksim/native_particles.py "$exe"
dotnet "$sim" --sample-nif-moving "$meshes" "$models" |
  python3 tools/hksim/native_nif_float.py "$exe" --controllers
```

`BSPSysInheritVelocityModifier` caches the world translation and velocity
at `FBFFA0`. Equal timestamps retain both; `FC0100` clears velocity and
restores the initial time sentinel. `FC0050` uses the preceding cache at
birth, drawing a percentage and, on success, a multiplier from the scene
stream shared with the atlas. The synthetic schedules matched 1,368
cache states, 10,397 births and 65,791 active records.

With `worldCounters`, an optional `parentWorlds` array supplies one
external NiNode world per frame: nine row-major NiMatrix floats, XYZ
translation and nonzero uniform scale. The scene root is its only child.
With `writeBounds`, `boundTrace[].parent` records the upward bound after
the downward traversal (`EE0956` → `EE28E0` → `EE2920`).

The installed stationary comparison added 53 systems across 33 scenes.
All 1,590 inheritance observations had zero velocity. Replaying those
same scenes with the moving probe's supplied translation, rotation and
scale yielded 444 nonzero observations and 339 births with changed
velocity. All matched, including 990 upward bounds. The parent schedule
is supplied independently of the graph and controller clocks.

### Particle recycling

```sh
dotnet "$sim" --sample-particle-recycle | python3 tools/hksim/native_particles.py "$exe"
```

`BSPSysRecycleBoundModifier` (`FBF350`) operates directly on particle
positions using the linked object's world. It rotates the bound offset
without scaling it. The inverse point and inverse translation are rounded
separately. Each coordinate wraps with two `fmodf` calls before the
forward transform. A null link leaves positions alone.

The control matched 68,074 active rows including repeated recycling,
rotated non-unit worlds and null links. The moving probe gained 26
systems in 24 installed scenes, matching 540 calls and 4,939 active rows.

### Scene wind

```sh
dotnet "$sim" --sample-particle-wind | python3 tools/hksim/native_particles.py "$exe"
```

For `particleLife`, supply `wind` as one `{"speed":0.4,"angle":1.2}`
per frame (angle in radians). `1A158A` publishes both inputs to `FD8DD0`.
It multiplies speed by 100 and uses `15A8050` for the horizontal
(-sin, cos) vector. `FD8E40` applies it to velocity with the saved
strength and nonnegative time since the record's last movement.
Weather inputs are supplied, not derived from a cell or weather record.

The control matched 1,368 native vector publications and 68,074 active
rows. The moving probe gained nine systems in six installed scenes,
with 180 publications, 94 modifier calls and 457 active rows.

### Particle collider chains

```sh
dotnet "$sim" --sample-particle-colliders | python3 tools/hksim/native_particles.py "$exe"
```

`FA9E10` starts each query at the previous system time. In chain order,
`FB5FF0` (plane) and `FBA5F0` (sphere) shorten the same deadline through
`FC1EF0`. A point already inside the plane's open slab and rectangle
wins immediately. Sphere tangencies and exact deadline hits are misses.
The response applies bounce after two rounded subtractions, except for
the planar sliding branch. `FC1F30` publishes the point and may retire
the particle. `FA9F17` stamps the slot even on a miss or after a tail
copy; a copied particle skips that collision pass. `simulation.impacts`
reports the winning slot, point, timestamp and velocity before retirement.
NIF replay requires linked collider objects. See the spawn callback probe
below for the optional collision and death links.

The native control checked 1,008 boundary rays (244 hits), then 36
schedules with 67,191 active records, 742 spherical and 1,864 planar
contacts, 1,722 later-chain winners and 276 deaths. A stationary particle
inside a sphere can reach a reciprocal of zero. Both executions produced
35 nonfinite contacts. For opposite-sign indefinite NaN operands,
Unicorn and host SSE differed in 384 NaN signs in this synthetic run;
the comparison counts these separately and checks all finite words exactly.

The 42 installed systems in 27 scenes matched 107 stationary and 91
moving-parent contacts. The full moving run matched 27,210 frames across
907 scenes, including 37,472 active records in 466 bound systems. All
installed contacts were finite. At this stage the remaining exclusions
were 449 mesh emitters and seven volume systems with strip data.

### Particle strips

```sh
dotnet "$sim" --sample-particle-strips | python3 tools/hksim/native_particles.py "$exe"
```

`BSStripPSysData` keeps a separate ring per reserved row. `FBD5CB`
uses the saved point count times 1/60 for duration and adds three to
the storage count. `1002C80` resets the header at birth. `1002BE0`
tests the `+1C` timestamp, while `FBDB20` updates `+20` on append;
replacing a tip leaves that clock alone. `FBE3D0` and `FBED60` orient
the previous and new sections. A partially expired head interpolates
from its original four edges; a single initial point has no section.
`FBD9E0` retains expired rows with more than one sample, then swaps
ring headers when the particle is finally removed.

`FA8800` samples the first edge of each section in rings of at least
two points. It uses groups of ten particles for the bound update stride.
Saved order matters: a bound modifier preceding `StripUpdate` reads
the previous ribbon. `simulation.strips` exposes headers, sample times,
colors, sizes, axes, current and original edges. The native fixture
supplies ring storage and host `acosf`; renderer cap and depth passes
are outside this comparison.

The 36 schedules matched 81,613 particle records, 235,196 point
observations, 222,416 oriented sections, 27,401 clipped heads and
4,340 retained expired rows. Each of the stationary and moving-parent
replays of seven installed volume systems in four scenes matched
121 births, 536 strip records, 1,749 points and 202 clipped heads.

### Mesh particle emission

```sh
dotnet "$sim" --sample-particle-mesh | python3 tools/hksim/native_particles.py "$exe" --mesh
dotnet "$sim" --sample-nif-moving "$meshes" "$models" |
  python3 tools/hksim/native_nif_float.py "$exe" --controllers
```

With `particleLife` enabled, `volumeDraws` supplies the shared CRT
stream for volume and mesh births, initializers and update modifiers.
`volumeSource[].mesh` contains the separate BSTriShape particle streams,
with half-precision vertices and normals followed by triangle indices.
`FB3860` draws even for a single mesh. `FB3920` selects a triangle by
integer remainder, uses the `EDC130` square-root table for the mean
normal and a different approximation for the surface offset. The latter
adds the full first edge after the weighted difference of edges.
`FB3E70` transforms the result using both current worlds at dispatch.
The native fixture supplies allocator storage and executes the table
initializer, emitter constructor, half decoder and sampling routines.

The 72 controls matched 2,304 placements and 10,752 draws across face
center/surface and normal/random/direction modes. Vertex and edge
emission modes are unsupported. All 449 installed mesh emitters use
face surface and normals; seven reference two meshes. Three systems
omit the bound modifier. A disabled spawn slot in `fxtwinklelights01`
is skipped like other disabled slots at `F996C3`.

The moving run bound all 922 attached systems in 477 scenes without
particle exclusions. The 30-frame schedule produced births in 604
systems, including 296 mesh systems. It matched 24,929 births (15,466
mesh), 103,776 active records, 163,957 modifier calls and 53,748 strip
point observations. The two unresolved project/character dependencies
are still excluded from the 907-scene comparison.

### Shared particle budget and view inputs

```sh
dotnet "$sim" --sample-nif-budgets "$meshes" "$models" |
  python3 tools/hksim/native_nif_float.py "$exe" --controllers
```

In a `particleLife` replay, `particleContexts` optionally supplies one
entry per frame, for example:

```json
{"view":{"distance":0.12,"ignoreDistance":false},"limit":750,"external":900,
 "overrides":{"163":{"distance":0,"ignoreDistance":true}}}
```

`external` adds reports from outside the replay to the previous
accumulator before traversal. `limit` requests a `65B34F → F055E0`
exchange; omitting it retains both the factor and the accumulated count.
The installed initial limit word at `+20B5FE0` is 750. The squared
factor affects slot 42 across the scene. Each `F99510` publication,
including an early modifier stop, adds its remaining active count via
`F05630`. Held controllers add nothing. `budgetTrace` shows counts
before exchange and after traversal, plus the factor used during it.

`view` supplies the linked object's `+144` distance and bit 15 for
`157E280`; `overrides` keys are particle system block indices. A missing
shader property retains all three scales. `updateTrace` exposes their
raw words after each visit. The next emitter visit uses current and
previous emission scales for the request and radius scale for births.
The schedule supplies view values and exchange timing independently of
the graph. It does not derive distances from a camera.

The moving budget probe matched 14,310 scene frames with particles,
11,925 exchanges and 3,855 frames at reduced budget. Of 27,660 system
visits, 16,541 had a nonunit emission scale and 3,696 a nonunit radius
scale. The 17,444 births and 73,715 active records matched the native
replay, compared with 24,929 births and 103,776 active records on the
same movement schedule without budget or distance reductions.

### Death and collision spawn callbacks

```sh
dotnet "$sim" --sample-particle-spawns | python3 tools/hksim/native_particles.py "$exe"
```

In this executable `NiPSysSpawnModifier` slot 42 (`FB9820`) checks the
particle generation against the unsigned limit and draws only below
that limit. On `rand/32767 <= Percentage Spawned * budget factor` the
function tail-calls `rand` a second time and returns. Neither path
reserves a new particle. The slot 37 update (`FB9810`) is independent.
`simulation.spawns` records the affected row, current and event clocks
and number of draws, including zero.

With the death flag and a valid link, `FA6850` adds signed elapsed time
to age. The ordinary `FA68E0` path clamps it at zero. Expiry dispatches
with `(lifespan + time) - age` before removal. `FC1F30` publishes the
impact position before calling a linked spawner with the contact time,
then tests the independent death flag.

The 36 schedules matched 2,189 death and 2,053 contact callbacks,
757 generation rejections, 1,243 second draws, 4,728 total callback
draws and 67,284 active records. As in the collider probe, opposite
indefinite NaN signs are counted separately (264 here). Four modified
NIF controls linked their age and collider callbacks to existing spawn
modifiers with two generations and probability .61. The moving budget
replay matched 37 death and 62 contact callbacks and 150 draws. These
links were supplied for the test, not observed in the stock schedule.

### Pending ranges after retirement

```sh
dotnet "$sim" --sample-particle-gaps | python3 tools/hksim/native_particles.py "$exe"
```

`SequenceParticleSystem.Retire` invokes the active-row removal policy
without moving pending reservations. `FAB490` temporarily extends the
active prefix through the pending range and invokes slot 39 on successive
holes. Tail copies reverse the order of the rows filling the holes.
When pending rows run out first, the prefix shrinks to the first
unfilled hole. The same admission runs before reset and at `FB74C0`.

The 36 schedules issued 5,037 explicit retirement requests and matched
49,244 active records and 96,072 strip points. The gap was shorter than,
equal to or longer than the pending range on 167, 118 and 54 admissions
respectively, with 2,540 rows admitted from the tail. Another 143 gaps
persisted across a held update.

### Particle effect-lighting queue

```sh
dotnet "$sim" --sample-nif-lighting "$meshes" "$models" |
  python3 tools/hksim/native_nif_float.py "$exe" --controllers
```

`particleLighting` adds the callback installed at `14EAEF4` to the
particle lifecycle replay. After the world count is reported, `F99750`
calls `14EC060`. A shader with `Effect_Lighting` (bit 30 of Shader
Flags 2) submits the system even with zero active particles. Held
controllers do not submit. `150E780` selects the list at manager
`+1C8`; `222820` appends a strong reference, including duplicates.
`lightingTrace` records the new entries in order and the capacity
after each frame. The fixture supplies a single thread, fresh storage
on successful allocations and no intervening renderer consumption.

Across 907 runnable scenes the native comparison checked 25,842
callbacks, 6,649 appends (5,076 empty systems) and 557 allocations,
including the retained pointers and reference counts after growth.
236 of 922 systems had the flag. Renderer consumption, release and
allocation failures were not part of this comparison.

### Mesh particles with linked scene children

```sh
dotnet "$sim" --sample-particle-children | python3 tools/hksim/native_particles.py "$exe" --children
```

`NiMeshPSysData` assigns a scene child to each row, independently
of the choice of emitter. `SequenceMeshParticles.Reveal` clears the
pending children's cull bit (`FA3690`). `Update` writes position,
absolute size times radius and, only with both arrays present, an
axis-angle rotation using the supplied axis as-is. `FA1BE0` invokes
each child's downward pass immediately with particle **age**, controller
flag 1 and no inherited cull.

`FA8580` seeds its sphere from child zero, then merges child world
bounds in the selected residue class, with stride limited by groups
of twenty. A zero result falls back to the signed size-radius product.
It writes the child **node** sphere. `FA84B3` still copies the separate
data sphere into the particle system. An empty pass clears the data
sphere and resets the cursor without clearing the node sphere.

Twenty supplied child schedules matched 300 passes (40 empty) and
10,280 actual BSTriShape downward calls, including 2,570 axis-angle
updates. The node and system spheres differed in all 300 passes.
Slots, active rows, parent transforms and model bounds were supplied.
This tests linked children separately from cloning, pool management
and removal of mesh instances.

### Sequence linking and object examples

The manager links sequences in storage order (`F4F46B`). `F501F0`
rejects an already owned pointer. `F52F63` replaces the name lookup
when another object has the same fixed name. `native_sequence.lookups`
executes both insertions and a rejected relink before lookup. Seven of
the installed NIFs have duplicate sequence names.

The real Bound Bow `mBegin` key is at 2.9666667 s, just before its
2.9666767 s end. At 30 Hz `BoundBowFXEnd` arrives on frame 89 and
`mLoop` opens at 90. The independent skeletal `BowReleaseOut` still
arrives at 93. Both Eye of Magnus controllers loop at 9.333334 s.

The fishing plan supplies zeroed range clone storage. The NIF's `Cast`
key moves the graph into `IdleCheck` at frame 89. The population range
selects `IdleFull` at 90. `iFishBite` selects `FishMisses` at 140 and
`Nibble` at 155. Re-entry raises `Nibble` again at 185. The input change
at 195 reaches the next active check at 215 and raises `BiteFish`. The
plan sends `CatchSuccess` at 230 and `Reset` at 265.

`--probe-nifs` selects files containing both the behavior extra-data
and manager type names. It uses saved inputs and 30 wrapper steps at
30 Hz. Of 909 installed scenes, 907 completed (162 case-insensitive
project paths, 27,210 updates, 31,847 controller samples and 963 exports).
All 30 scenes backed by tagfile projects now start. The report
records 15 failed sequence lookups across 14 completed scenes; an absent
controller consumes its lookup normally. One scene requests the absent
ScorpionTrap project and ShoutImod names no character. This is a
managed startup check; it does not certify every graph path.

To test the individual sequence generators, including those outside the
startup state, run:

```sh
dotnet "$sim" --sample-nifs "$meshes" "$models" > samples.json
python3 tools/hksim/native_nif.py "$exe" < samples.json
```

`$exe` is the unpacked Skyrim SE 1.7.104 executable used by `native_check.py`.
Each reachable saved sequence starts alone with a fresh manager. The
managed run takes a 1/30 s step, then steps of 1/4, 1/2, 1/4 and 3/2 of
the controller period (one second if absent). Where `fPercent` is bound,
the corresponding variable receives −0.25, 0.25, 0.75, 1.25 and 0.5.
The native run uses these deltas and copied member inputs. It builds the
name table via `F501F0`, then executes `BAF630`, `BAF650` and `BAF930`
with a preallocated queue. It compares lookup success, resolved keys,
generator time, controller clock and weight, and raw events including
payloads, before wrapper filtering. The source NIF records and graph
event names are supplied to both sides. No target interpolators, parent
transitions or event remapping are involved.

On the 907 loadable scenes, 4,345 controllers link and 4,603 generator
instances run. 4,197 find a controller; 406 lookups miss on both sides.
The comparison matches 4,967 resolved keys, 23,015 updates, 20,985
controller samples and 5,433 queue entries. The native run also checks
retirement for each generator. `excluded` reports input failures.

### Binary tagfile verification

Object graph lookups try `.hkt` before `.hkx`, including an explicit
`.hkx` request. `BE2D50` installs loader slot 3 (`BE1770`). Project,
character, skeleton container and behavior calls at `BE100B`, `BE5CFD`,
`BE655B` and `BE5B50` pass the reflected classes initialized by `D2670`,
`CDC90`, `D4C40` and `CCCD0`. `BE13D9` passes `hkaAnimationBinding`.
The separate behavior lookup at `BDE908` also tries `t` then `x`; the
animation cache path at `BDF2C7` forces `x`. The simulator uses this
graph resolution policy for NIF projects and object dependencies.

`python3 tools/hksim/native_resources.py "$exe"` runs `BE183C`–`BE19A0`
with normalized paths and supplied `BC52E0` results. Across 256 schedules
and 384 requests, only nonzero lookup status triggers a second attempt.
An admitted handle without a payload fails without retry. This isolates
extension selection, not the archive manager or its error classification.

`HavokFile.Load` recognizes binary tagfiles by the two magic words
`CAB00D1E D011FACE`, including files named `.hkx`. `Save` writes an SE
packfile. The reader covers versions 0 and 3 and the member kinds used
by the installed files. It does not apply arbitrary class version patches.
Version 0 embeds objects and indexes remembered instances from zero.
Version 3 reserves index zero for null and permits forward references.
Struct arrays have one presence mask and column-major payloads, including
nested structs. Integer columns add a width in version 3.

```sh
python3 tools/hksim/native_tagfile.py "$exe" "$meshes" > native-tagfiles.jsonl
dotnet "$sim" --verify-tagfiles "$meshes" < native-tagfiles.jsonl
```

The fixture runs the game's `hkMemoryStreamReader` (`CBA4D0`),
`hkDataWorldDict` (`C5B870`) and `hkBinaryTagfileReader` (`C68420`,
`C6A190`) with a bounded heap. It checks full stream consumption and
walks the resulting native dictionaries, including shared identities,
instead of decoding the input in Python. `C69C20` creates objects;
`C68730` and `C68880` resolve pointers in arrays and individual members.
`C698C0` expands presence masks, `C68F20` selects integer column width.
The installed 58 `.hkt` and six binary tagfiles named `.hkx` match on
1,185 instances, 1,791 struct rows, 218 repeated references, 1,101 arrays
and vectors, 10,225 fields and 14,071 scalar values. Float comparisons
use raw bits. This covers the dictionary stage before runtime versioning.

### Object graph fixture coverage

The stock archive has 603 sequence generators in 146 behaviors. With
one-second controllers, no text keys and saved inputs, the 119 files
without skeletal clips all complete 30 wrapper updates (4,140 samples).
This includes LightTrap and PlantTrap with null string data, and four
graphs with parallel machines under `KeepActive`. The other 27 files mix
skeletal and scene animation. A successful startup need not visit every
node. The independent fixed `KeepActive` pair fixture compares 56 native
schedules, 3,139 clocks and movement entries, and 3,337 clip updates.
`native_nested.zero_arms` tests the Bound Bow and rotating door pattern:
one descriptor with pose and world weights zero, one with both weights
one, with no master or either master. `KeepActive` retains both update
paths. An explicit master supplies the parent clock without synchronizing
the other arm. Two machines or a machine and a clip in either order
cover 1,008 schedules, 25,200 generated poses, 55,758 clocks and visitor
entries (21,999 with zero weight), 58,770 clip updates and 55,518
machine deliveries. Native leaf poses are supplied by index.

### HLE stream differential

```sh
dotnet run -c Release --project tools/hksim -- --compare-hle \
    /path/to/meshes /path/to/stream.jsonl < tools/hksim/cases/bear-stream.json
```

Use the complete JSON Lines recording from the Havok Live Editor v1
graph socket. The plan selects a subject prefix in **updates**, not
draws. The reader checks the executable and behavior hashes, root and
local event tables, saved machine/clip offsets and names, publication
order, subject generation and final clock. Machine and clip names must
be unambiguous. Event clones resolve against the preceding frame or,
for entering machines, the next frame.

Use the graph RNG seed and effective frame deltas from the stream,
named scalar `channels` and immediate root notifications (`external`
or a channel action mapped to its resolved IDLE). Action completion
writes the sync variables. Only the first machine delivery of each
external event supplies an input. Generated events must instead come
from the simulator's FIFO, including child-only names. Compare local
IDs, recipient order and target states, including ignored deliveries.
`outputs` are independent word assertions. The frame hook observes
`ACBC60` **before** the pump: at bear step 68 the attack still plays
even though `returnToDefault` changes its state later in that update.

BearProject capture `stream-ida_xqd4` (FF000803, generation 17):
1,623 updates including eight zero steps, nine immediate notifications,
19 generated events, 118 machine deliveries, seven state changes,
6,649 active state IDs and ages, 1,707 ordered clip bindings and times,
and 6,492 output words. All exact. The plan supplies neither the turn
multiplier nor the turn state. Removing the attack input fails at
publication 50 (child event 63). This tests the graph update boundary,
not channel sampling, event payload contents, pose generation accuracy,
world movement or unobserved vector components.

HorseProject `stream-f3tlw774` uses [horse-stream.json](cases/horse-stream.json).
The first 452 steps include four simultaneous controls, the attack,
eight held updates, locomotion, headshake and pawing. All 3,223 state
observations, 1,421 clip bindings and clocks, 164 machine deliveries and
1,808 output words match. This older recording lacks RNG signals: seed 593
was **calibrated** to reproduce the first two tail/head selections
(3/0 and 5/3). Those choices are inputs, not seed validation. The first
idle entry's `HorseIdle` is cleared at activation, but the next entry's
notification is delivered after update 93.

HorseProject `stream-9o9fmdo1` uses [horse-rng-stream.json](cases/horse-rng-stream.json).
Omit `randomState` to take the initial seed from `randomState.before`.
Join the actor, generation and step; `.after` is an assertion on each
pre-pump word, never an input. Use `externalAt` to identify a specific
immediate notification by publication number when the same name is also
generated. `IdleStop` at 1271 comes from the FIFO; 2365 is supplied.
One saved machine can move between descriptor positions in independent
fixed blenders during a fade. Its incoming arm owns the continued clock
and descendants while the outgoing mask still consumes the same pose.
During the headshake the tail advances once; the outgoing head retires.
Seed 761373157 reproduced all 1,623 random words (18 draws), 13,744
state IDs and ages, 6,219 clip bindings and clocks, 572 machine deliveries,
19 state changes and 6,492 independent outputs exactly.

<a id="single-machine-event-replay"></a>
### Machine event replay

```json
{
  "cache":"meshes/animationdatasinglefile.txt",
  "machine":"Postures", "initial":"SitDown", "trace":true,
  "frames":180, "hz":30, "agent":{}, "changes":[],
  "events":{"132":["IdleStop"]}
}
```

`events` selects persistent playback. Use `{}` to rely on generated events
alone. Frame N inputs are appended in order before step N→N+1. Repeats
are significant. `initial` checks the name of the selected state generator;
it cannot force entry. `variables` initializes declared graph words.
`machine.machineWrites` records the ordered `isActive` and `currentStateId`
outputs, including activation on row zero. A clip event after the update
can change the state one row before the new `currentStateId` is copied.
Set `randomState` to the graph's unsigned 32-bit RNG word **before**
activation for random starts, random transitions, counters or expressions. Zero
is valid. `machine.randomState` shows the resulting state at each row.
The simulator does not infer a seed from an animation or a character.
For example, run [cow-tail.json](cases/cow-tail.json) on
`meshes/actors/cow/highlandcowproject.hkx`. Seed 37 selects state 3
from the saved order 3, 1, 2. Six `PickNewTailWag` events select
2, 1, 1, 1, 1, 1, ending at RNG word 1254543302. The eligible edges
name `TailWag`, a different event, and allow self-entry.
The Riekling's [idle machine](cases/riekling-idles.json) binds its blending
effect's `duration` to `defaultBlend`. Inspect `machine.durations` alongside
`machine.active` and `machine.ages`. On row 14 the age is .06666667 s
and the duration is .05 s; retirement occurs on row 15. Run this case on
`meshes/actors/dlc02/riekling/rieklingproject.hkx`.

For a local generator that needs machine scheduling, use
`"isolateStateGenerator": 0` with `machine`, `initial`, `events` and
`trace`. The number is the saved state **ID**, not its array position.
This explicitly selects the enabled state's generator and places it under
a synthetic one-state host. Its own wrappers, nested machines and event
queues run normally. The parent machine's transitions, listeners, state
notifications and bindings are absent. The trace labels this scope
`isolated state generator replay`. Tagged states and linked behaviors are
rejected in this mode.

Run [vampire-reference.json](cases/vampire-reference.json) on
`meshes/actors/vampirelord/vampirelord.hkx` to isolate the wrapped
`hkbReferencePoseGenerator` in `Dual_Cast_State`. Activation writes
`NotCasting=false`; all 30 steps have a 93-bone pose, no controls and
no AnimationData entries. The trace reports `start:null` when there is
no source clip. For a clockless initial state, supply `characterRig` to
`MachinePlayer` or `BlenderPlayer.FromGenerator`. `B05310` copies the
character world, emits identity extracted motion and marks the reference
locals dense. `ADC030` supplies no frequency. There is no synthetic clip
to advance, seek or send events.

The archive contains four reference pose nodes, including one in
`actors/dlc02/boarriekling/behaviors/behavior00.hkx`, outside the
character-selected `BoarProject` graph. Of 428 behavior files, 425
have a state-machine root. The remaining three are 816-byte LOD files:
`frostbitespiderbehavior_lod.hkx`, `goatbehavior_lod.hkx` and
`noncombatidle_lod.hkx`. Each has just a container and a behavior graph
with null root and data pointers.

Run [jump-crossbow.json](cases/jump-crossbow.json) on
`meshes/actors/character/defaultmale.hkx`. The selector in `JumpStanding_MG`
keeps `MT_Jump_Behavior` alive across slots 0, 1, 12 and 0. Slot 12
adds `CrossBow_IdleHeld` through a bone switch on row 9; row 19 updates
the overlay one last time and removes it. Only `MT_Jump` supplies
movement. It emits `JumpFall` on row 25; the synthetic host does not
transition. For the falling branch use state ID 2 and `ModifierGenerator00`.

For the saved parent, run [root-jumps.json](cases/root-jumps.json) on
the same project. This starts `0_master.hkx` at `RootBehaviorGraph`
state 14. Equip finishes on row 44. The standing sequence enters 0, 2,
4 and 14 on rows 55, 79, 99 and 100. `BlendJump` changes to .8 on row 99
and back to .6 at retirement on row 124. The directional sequence enters
1 on row 141. Row 150 delivers two `JumpFallDirectional` events; only
the first enters 3. Row 185 enters 5 before update and returns to 14
after `JumpLandEnd`. The last landing controls retire on row 203.
Both landings are external inputs. This tests the saved root machine
and active descendants, not scene contact or the game event pump.

Run [attack release](cases/attack-release.json) on
`meshes/actors/character/defaultmale.hkx`. The request on step 2 waits
for `InitiateWinBegin` on row 7. The transition starts on row 8 with
`machine.durations` of .09 s but `machine.remaining` of only .06666666 s:
end mode 2 caps the fade at the intro's end. The intro retires on row 10
and `HitFrame` arrives on row 20. This uses the named subtree in the
regular character project, not the separate `_1stperson` animations.

`variableFrames` can change scalar words before the first event pass of a
step. Conditions see the new words immediately; a playing clip still uses
its previously published control until its update. The adapter loads each
state on entry. Use direct clips or [live blender and selector trees](#live-blender-replay),
one phase and no directed overrides. Trees may synchronize their own
children. Use zero destination start fraction for shared trees or
trees with machine arms. A cut
with no active effect may keep the same tree root under a new wrapper.
Identity is the saved generator pointer, not a matching name or clip.
A synchronized effect skips its entry seek if either root has zero frequency.
Independent and synchronized effects can
interrupt one another. Unsupported active paths stop the run before
report creation. `machine.destinationElapsed` is null for a tree.

Direct state clips accept finite graph REAL `playbackSpeed`
and `startTime` (within the clip). The initial values are copied at
activation. Updating `startTime` moves the synchronization origin without
restarting the clip. Use distinct generators for fades to bound clips.
Independent fades can seek the destination with a fixed or graph REAL
`toGeneratorStartTimeFraction` in [0,1]. `machine.startFractions` reports
current inputs; `machine.seeks` records actual seeks. Changing the input
after the fade has advanced does not scrub the clip. A zero-frequency
destination ignores the fraction. Synchronization overrides it.

Machine clips and tree leaves also accept mode 2, with a
stored or graph REAL `userControlledTimeFraction`. Activate in [0,1];
later updates clamp to that range. The endpoint 1 selects the last key.
Scrubbing either way fires regular cues in file order over
`[min(old,new), max(old,new))`. Holding a pose emits nothing. The
acyclic clock stays frozen. A synchronization seek changes the pose but
does not move the previous fraction used for cues and extraction.
The movement visitor still reports the
published playback speed, not the derivative of the supplied fraction.

Mode 3 (`WithPingPong`) publishes a non-cyclic clock. The default period
is a round trip, or one leg with clip flag 2. At 75% of a one-second
animation, the default seek lands halfway back; flag 2 lands at .75 s
heading forward. `AE91CB` saves the return direction, `AEA30D` reflects
the predicted endpoint on odd wraps, and `AE843B` flips the direction
for the next update. `AEA4D3` extracts motion directly between endpoints,
without adding a cycle. The visitor still reports the stored speed.
Negative round-trip seeks that place the native control outside the
playable interval are rejected. Both modes support synchronized fades
and blenders. `machine.controls` exposes completion (`finished`) and
the mode 3 direction bit (`returning`) separately from elapsed time.

Each trace row shows the state **after** both dispatch passes. Inspect
`machine.before`, `initiatedOnUpdate`, `after`, `queued`, `active` and
`pending` alongside the clip crossings. `activated` and `deactivated`
include even the clips that entered and left within a single frame.
State notifications, authored clip triggers, timers, rising edges, counters,
modifier exits, ragdoll contacts, ungrounded legs and look-at limit events retain
`hkbStringEventPayload` through both passes. `payload` on a crossing or
delivery distinguishes missing text (`null`) from an empty string (`""`).
An object with a null data pointer retains its identity during filtering.
`pendingEvents` preserves the FIFO records for the next step; `queued`
lists just their names. IDs remap by file, independently of the payload.
Use `MachineRuntime.TryDequeueEvent` for the full record in flat replay.
For example, [left-hook.json](cases/left-hook.json) on `defaultmale.hkx`
delivers `HitFrame` with `payload: "Left"` on row 16. The preceding
`SoundPlay.WPNSwingUnarmed` is a single saved event name on row 14.
Game-side response parsing and effects are outside these dispatches.

`machine.seeks` lists every leaf seek in execution order, in sync seconds
before the clip's rate and start are applied. `machine.clipUpdates` shows
the mapped step before multiplication by the new playback speed.
`machine.controls` lists each active control once, in update order for
the next step, with its local time, elapsed time and fading pose echoes.
`clocks` can contain several weighted contributions from that same control.
A received event can have a null
target. Agent entries are collected after the first pass, before the clocks
advance. A cue accepted in the second pass can thus introduce a new clip
at time zero in the pose before it appears in the next movement request.

The [historical posture case](cases/posture-events.json) runs 180 steps
from the saved `PineCatPostures` machine. At 30 Hz, `pcSeated` selects
`SitLoop1` on row 31 and `pcSitBeat` selects `SitLoop2` on row 131. The
only external event, `IdleStop` at frame 132, interrupts `JoinPostures`
with `ShiftWeight` on row 133. Two effects and three movement entries
are live. `pcStanding` on row 168 has no local target. This is an offline
integration case; the native graph comparison below uses a synthetic graph.

The [historical swimming case](cases/swim-events.json) runs the saved
`SwimCycle` machine with external `SwimYaw` and `SwimClock` inputs.
`pcPrepared` selects `TreadWater` on row 31. `moveStart` selects
`SwimForward` on row 43, then `moveBackward` interrupts it with
`SwimReverse` on row 45. Six clips contribute across three synchronized
blenders and two independent effects. `moveStop` returns to `TreadWater`
on row 66. This tests scheduling and pose generation, not water physics.

### Child enumeration and graph visits (Skyrim SE 1.7.104)

Skyrim has two callers with different work to do, but both ask the node
for its children. [NodeChildren](../../src/HKSK/Engine/NodeChildren.cs)
implements that contract. [GraphVisitor](../../src/HKSK/Engine/GraphVisitor.cs)
owns the ordered recursion, identity table and return from each edge.
Descriptor discovery, [saved blender compilation](../../src/HKSK/Simulation/BlenderCompilation.cs),
active blender records and weighted SpeedData paths
supply their own inputs and callbacks. Weighted paths consume each pose
contribution; active records reuse a completed node on a repeated edge.

| Executable control flow | HKSK counterpart |
|---|---|
| `AD0519/AD05AB` and `AF1383/AF1408` call vtable `+40/+48` with flags `2` and `1` respectively. `AD2140` can return 2 even when `AD2110` emits nothing. | `ChildFlags.GeneratorsOnly` and `Active` select the same enumerator. Only returned edges determine descent. |
| `AF2AA0` lists states, local effects, then wildcard effects. `AD07B7` replaces the descent count with `machine+98`. `AF8C70` instead returns the newest live effect or the selected state. | `Discovery.Enter` takes the state prefix. `ChildSelection` supplies runtime state **slot** and optional effect. |
| `AF10E7` looks up the previous record; `AF130D/AF131E/AF133C` copy inputs, activate, then conditionally publish. `AF14A9` queries a separate, current-pass table; `AF14E4` passes that table through recursive calls. | `ActiveVisit.Enter` handles retained and fresh records before enumerating. Compilation keeps a single identity table through wrapper descendants. A repeated entry skips descent; it does not skip the incoming edge. |
| `AF151C` counts an edge after its child returns. `AF1593` appends the parent, `AF1671` indexes it, `AF1732/AF173D` assign suppression and event parent, `AF175D/AF177E` choose the delta parent, `AF17C0` synchronizes. | `Connect`, `Finish`, then `Publish`. `IndexParents` visits the emitted edges in order. Later parent writes cannot change an earlier seek. |
| `B01BB0` reads the active descriptor bytes; `B03600` reads the selected slot. `B03BB0` emits the generator before its optional modifier. `BB1130` and `BB5530` exclude the private clip on active visits. | Membership uses resolved weights, keep-active and the master. An explicit master and a synchronized edge are distinct from a selector clock alias. |
| `B1B7F0` emits destination before source, collapsing equal pointers. `B1CAE0` emits source/transition/destination, transition/destination or destination/transition by stage. `AF154A` combines the fourth edge byte across incoming paths; `AD0F92` uses it to force a zero step. | `ChildEdge` carries the four independent bytes: suppression, reset, synchronization and zero delta. `ChildSelection.ResetDestination` is the resolved one-shot request. |

`SavedVisit` compiles each saved generator once per tree, including
pose-matching candidates. `Connect` attaches the result to **every**
incoming slot. `B21E36`–`B21EDC` and `B2275A`–`B2277C` load bone weights
from the selected descriptor at `+38`, not from its generator. A shared
clip can therefore have complementary masks, one clock and one movement
visit. The isolated matcher regression supplies distinct query keys to
force a crossfade between those two slots. `B0453C`–`B045EC` separately
prepare each candidate in a temporary graph. Character property copies
apply to live output, not to the temporary candidate poses.

The blender visitor emits distinct records for modifier generators and
their children. Direct machine-state layers still manage wrapper stacks
and effect lifetimes across separate player objects. Transfers between
simultaneous effects have additional restrictions.

### Generator transition effects

`hkbGeneratorTransitionEffect` has its own live record, shared by the
machine and its player. The three saved inputs are source, transition
generator and destination. `B1CAE0` visits them in that order during
blend-in, drops the source while playing and reverses the remaining
pair during blend-out. A repeated pointer still supplies both inputs.
`AF154A` combines the zero-step requests from **all** incoming edges.
The destination updates from entry, but before blend-out it receives
zero delta unless another edge lets the same record advance.

`B1CDD0` follows the transition clock alias. A changed period rescales
age and both blend lengths. `B29EF0` shortens overlapping intervals,
rounding the first before subtracting it from the duration. `B1C9B0`
leaves blend-in at equality but enters blend-out only when the time
left is strictly shorter than the exit interval. `B29E00` blends the
first two enumerated poses through `AED200`, or copies the first while
playing. The movement visitor instead forwards both incoming weights
unchanged. `B1CFF0` waits for a positive age, elapsed duration **and**
an active destination. The surviving control keeps its clock and echoes.

Movement inspection matters here. `B1D080` requests a destination seek;
if alignment is unavailable, synchronization requests re-entry instead.
In Reset mode, the next `B1CAE0` consumes that request. A movement visit
can consume it without restarting the control. Without the visit, the
next active rebuild can retire and reactivate a previously live target
in the same frame (`AF1277`, `AF131E`). Pass `null` for `predictionOffset`
to omit pre-update collection; call `Collect` only at the desired visits.

`native_generator_effect.py "$exe" | dotnet "$hksim" --verify-graphs`
uses the native machine, cloned effect, active-list update and generation
job with indexed one-bone clip outputs. The mandatory `generatorEffects`
group covers 1,696 schedules, 30,912 frames, 45,312 clip updates, 43,456
clock samples, 2,656 pre-update and 42,560 post-dispatch movement entries,
960 echo requests and 304 seeks. Cases include delayed state publication,
all endpoint alias patterns, signed rates, all four event and re-entry
modes, no movement collection and a bound selector changing the period
twice. The isolated run matched 334,664 comparisons exactly.

`--bindings` supplies pre-resolved REAL and BOOL fields for the mandatory
`generatorBindings` group. `ADBA30` copies inputs into the clone, but
`B1C8F9`–`B1C90A` initializes the effective lengths only at activation.
Later changes to `blendInDuration` or `blendOutDuration` leave the scaled
lengths intact. `B1CF7B` instead reads `syncToGeneratorStartTime` live.
Both clip `playbackSpeed` and `startTime` continue to bind after handoff.
The 160 schedules cover 3,840 frames, 1,248 live input snapshots, 4,736
clip updates, 114 echo requests and 40 seeks (36,672 exact comparisons).

`--composite` tests handoff to live selectors and parametric blenders,
including synchronized, shared and nested inputs. `ACE230` and `ACDFE0`
mark descendants in reverse active order. Count actual `AE9230` clip
echo callbacks, not requests on a composite, and preserve the destination's
membership history when `AF8C70` returns it as the new root. The mandatory
`generatorComposite` group covers 640 schedules, 11,520 frames, 24,384
clip updates, 23,360 movement entries, 380 clip echoes and 1,200 clip
seeks (144,960 comparisons, peak absolute error 2.38419e-7).

These comparisons cover a direct clip source and one uninterrupted effect.
Composite sources, shared composite resets, machines inside the transition
generator, interruptions and absolute character-world publication need
separate coverage.

### Blender generation order

`ACF480` walks the active list, skipping non-generators at `ACF6A5`.
`ACF90B` packs the child outputs and `ACF9EF` calls generator slot `+B8`.
`BlenderPlayer.Generate` uses this same children-first order and an output
table keyed by the active node. `PoseTrace` reports contributions separately:
two descriptors can consume a single clip sample with different weights.

`ACF72A` excludes multiply referenced children from the single-input
in-place path. `B03DA4` compares the two addresses before copying the child
at `B03DE6`. Managed writable wrappers take private copies. The native
`--wrapper-paths` check captures the actual calls and output pointers in
7,200 frames. It checks generation order and uniqueness, 5,680 wrapper
inputs and 4,592 writable outputs over multiply referenced children.
This tests buffer independence, not allocator reuse.

### Movement collection

`C436B0` looks up the current generator at `C4376F` and inserts it at
`C43849` before visiting any child. [MovementVisit](../../src/HKSK/Simulation/MovementVisit.cs)
uses one `GraphVisitor` identity table across live trees, nested players,
effect destinations, sources and clip clocks. It follows the published
edges even when another parent owns the update. The first path reaching
a control supplies its pose and movement weights; later paths do not
repeat the cache lookup.

* `C438EE` checks for the exact blender class. `C43971`–`C4397A` skip
  a zero-weight descriptor unless `KeepActive` is set. `C439AB`–`C439DA`
  multiply pose by weight and movement by `(worldWeight * weight)`.
* `C43D72` visits the bone switch default, then `C43D94` clears the
  movement contribution for overlays. `C4436D`–`C4442B` enumerate
  active generator edges; `C44653` forwards both weights unchanged.
* `C44592` descends into the newest destination before reducing the
  source weights. A repeated destination still consumes its share.
  `C43A74`–`C43A98` explicitly visit a synchronized private clip.

The cumulative stock run checks 75 groups labelled `65237` (2,632,047
comparisons, zero numerical error). This covers the playing entries
with supplied visitor inputs. It does not derive actor movement policy.

### Nested machines

`MachinePlayer.Descriptors` is a graph-wide lookup built once before
activation. `ACE720 → AD03A0` enumerates generator edges through virtual
slots 8 and 9 with flags 2, including dormant states, zero-weight arms
and linked roots. Discovery order assigns each machine one index and
its first parent and parent **array slot**. Each successful visit writes
the current parent slot. On the first visit to a composite, the last
write wins, but `AD0C90` caches the first nonnegative result. A repeated
visit writes only that cached index (`AD04EE`). For example, two states
sharing the same selector `[clip, A, B]` point to B and A respectively.
The selected pose arm need not be either state's lookup target.

```sh
dotnet "$sim" --sample-descriptors "$meshes" |
  python3 tools/hksim/native_descriptors.py "$exe"
```

The [native comparison](native_descriptors.py) reconstructs the generator
topology with original virtual tables and a supplied class registry.
It calls both slots for both flags on every projected node, checking
pointer order and all four edge bytes, then runs `ACE720` and checks
every descriptor and lookup. All 49 actor projects matched: 25,019 nodes,
50,038 queries, 58,871 edges, 9,805 effect references, 4,378 descriptors,
12,405 state slots and 4,752 nonempty lookups (shared files counted per
project). Another 96 synthetic graphs matched 3,168 queries, 5,007 edges,
480 descriptors and 960 slots. Each places a machine behind a transition
generator, reachable by slot 9 but excluded by `AD07B7`.

The fixture projects direct state tags to their default generator.
Selections, descriptor membership, effect stages and endpoints are
supplied inputs. Modifier pointers are opaque, and the fixture does not
load resources or replay the complete actor. Borrowed machines can still
receive a cascading exit without a second update or dispatch.

A state may also reference another file whose root is a state machine.
Use the calling file as `behavior`. Events in the plan are names, including
names private to the child. `eventId` uses the replay table (calling file
first), `skippedRoot` marks a missing root name, and `child.localEventId`
is the ID received by the child. REAL bindings use the owning file's index
into the common variable space. External inputs use the calling file's names.
Nested state IDs and source guards may name states in a referenced root,
including through a modifier wrapper in the calling file.
`B1ECB0` maps the local symbol into the root words before indexing the
root quad storage. [Linked VECTOR4 bindings](native_properties.py) test
64 permutations and alias schedules, 768 reads/writes, 15,360 exact
components. This requires a root declaration. Child-only quad allocation,
arbitrary global routing and references in arbitrary blender arms remain open.

An event can also enter a dormant direct child, including a wrapped
reference. [falmer-global-pod.json](cases/falmer-global-pod.json) on
`meshes/actors/falmer/falmerproject.hkx` starts in `MTIdle`.
`idleSleepPodEnterInstant` on step 3 reaches the active machines first.
The global wildcard on inactive `PodBehavior` then takes `RootBehavior`
to state 9 and selects child state 8 (array index 0). Row 4 plays
`PodExitIdle.HKX` and publishes `bAnimationDriven = 1`.

The global route walks from the inactive owner to the nearest live
ancestor, which alone starts the transition. `global` on a delivery
identifies both machines and the ancestor's target. In
[falmer-master-pod.json](cases/falmer-master-pod.json) the same event
reaches `RootBehavior` while `Falmer_Master_Behavior` stays in state 0.
The trace therefore shows `global.targetState: 9` and a null root target.

In [chicken-global-sit.json](cases/chicken-global-sit.json) on
`meshes/actors/ambient/chicken/chickenproject.hkx`, both the owner and
its parent start inactive. `PickNewSit_Idle` on row 4 selects state 12
of `RootBehavior`. The new `IdleSleepBehavior` consumes array index 1,
then `IdleLayDownDefault_Behavior` consumes index 2. `MainIdle` retires
on row 18, leaving `Idle SitdHeadturn.HKX`. This is a routing probe;
it deliberately bypasses the normal lie-down animation.

Within an owner Skyrim registers only the highest-priority edge for each
event, retaining the first tie (`AD0999`). On delivery it tests that
edge's expression in the owner's graph. A false result does not try
the runner-up. `globalCondition` is `null` when no test ran, `false`
when the guard blocked entry and `true` when it passed. The dormant
path at `ACFFA1` tests a non-null condition even if flag `0x100`
disables the condition for local dispatch.

Native comparisons cover one and two dormant levels along direct machine
chains, including a reference, one dormant owner, no pending ancestor transition and a cut or
blend. A blend can bind `duration` and `toGeneratorStartTimeFraction`
to REAL words. Across a reference the effect uses the **playing machine's**
variable table (`AF15BA`), even if the template came from the other file.
For example, slot 0 can mean `fast` on the parent during global entry
and `slow` on the child when the same wildcard fires locally.
The live ancestor substitutes its own effect only at a
strictly higher priority. An already active owner needs the local wildcard bit. Routes
through arbitrary selector and blender arms remain outside this lookup.

The dormant route bypasses `0x20` (disabled) and `0x2` (initiate
interval), but still tests the guard. On an active child the same
wildcard follows local rules. For a waiting edge between direct clips
under a stable parent, `machine.nested.pending` lists the target IDs.
The old clip updates on the opening step. `AF7CE0` then starts the
edge, so the second FIFO pass sees the new state at time zero.

[jump-force-equip.json](cases/jump-force-equip.json) supplies an
interruption to `RootBehaviorGraph` on `defaultmale.hkx`. At row 91
the dormant `Default_Behavior` takes `MagicWeap_ForceEquip` (`0x2f00`).
The root returns to state 14 with both fades active. The owner enters
state 10 and the referenced `WeapEquipRoot` consumes index 0 for state
**4**, activating `1HM_BoundSwordEquip`. `MT_Jump` retires at row 94,
`MT_JumpFall` and `CrossBow_IdleHeld` at row 96. This tests routing
with a supplied event, not the game's permission to equip in midair.

[jump-hand-replace.json](cases/jump-hand-replace.json) interrupts the
same jump with `WeapOutRightReplaceForceEquip`. `H2H_Equip` starts at
row 91. The left-hand selector adds `Staff_Idle` at row 93 and retires
it at row 96, while `H2H_Equip` advances without restarting. At row 96
all cache entries resolve, but the jump's weight has reached zero and
both `H2H_Staff_EquipBlend` descriptors have zero world weight. The
pre-update movement request is unavailable for that step; row 97 uses
the direct clip again. The replay ends before the readied graph.

Two saved generators can share a cache key without sharing a clock.
`clips[].behavior` and `cacheName` identify the file and original
AnimationData name. The first resolved generator keeps its name in
the trace. Later collisions append `@file.hkx`, then `#2`, `#3`, etc.
These are run-local labels. [linked-idle-clocks.json](cases/linked-idle-clocks.json)
on `defaultmale.hkx` overlaps `1HM_Idle` from `1hm_behavior.hkx` with
`1HM_Idle@weapequip.hkx`. At row 211 they read 0.866667 and 0.033333 s
respectively, both using cache key 23 (dense index 24). They overlap
again on the return at row 253.

The ancestor's lookup at `AF4A70` searches by destination, ignoring
event IDs. It checks the trigger interval and the ancestor's own condition
unless `0x100` disables it. Both calls pass a null nested source, so an
edge requiring a particular nested source cannot supply the effect.
The local state edge wins a priority tie against the parent's wildcard.
`AD0362` can interrupt one playing fade to enter a dormant sibling,
even when the incumbent has higher priority or forbids interruption.
Subsequent **local** events still test the global owner's priority and
`0x4` protection (`0xc04` or `0xd04`), including when a parent effect won.

With `0x2000` on a dormant owner's global edge, `AF7258` checks the
original edge even when a parent effect wins. `AF7339` writes the
`toNestedStateId` index into the machine below the owner. This is
one level **below** the state selected by `AD022D`; `AD0277` instead
propagates entries **above** the owner.

An event ID of `-1` is not a request to check a condition every frame.
`AD0A70` builds a separate, priority-sorted list of eventless globals.
The tested `ADAE70` path does not call `AD0020` to poll it. Machine
replay accepts conditional `0x400` and `0xc00` eventless wildcards on
machines without random or return events. This says nothing about a
separate caller outside the tested scheduler.

Two dormant direct siblings of the replay root can receive the same
global event. `globalAttempts` records each guard and transition in
descriptor order; `global` reports the last transition. Priority ranks
edges **within** a machine. `ACFFDC` continues to the next owner, even
when its priority is lower. The root sends notifications for each state
change before the single rebuild. Surviving destinations activate newest
first. A cut can discard an intermediate generator without activating
it. Its forced entry survives until activation, unless another explicit
entry replaces it. The comparison uses disjoint sibling machines, a
clip or another machine as source and fixed or duration-bound effects
with zero start fractions. Direct `BSIsActiveModifier` wrappers may
share a fixed-enabled latch.

Run [spriggan-competing-spells.json](cases/spriggan-competing-spells.json)
on `meshes/actors/spriggan/spriggan.hkx`. `Spell_Ready` on row 4 routes
to `FFCastSelfBehavior` then `FFCallCastBehavior`. Two 0.2 s blends
start; the call clip activates before the self clip. `Spell_Release`
on row 6 reaches the call branch during the fade. The shared `IsCasting`
output stays true when the self branch leaves on row 9. `Spell_Stop`
returns to idle and the output clears on row 22. From idle the next
`Spell_Release` on row 33 starts both 0.1 s blends; the second stop
clears the output on row 52. This is a saved subtree replay, with all
60 movement requests available, not an in-game spell cast.

For `meshes/actors/goat/goatproject.hkx`, [goat-linked-idle.json](cases/goat-linked-idle.json)
starts `StandingIdleBehavior` in `quadrupedbehavior.hkx`. Its `NonCombatIdle_BFR`
enters `NonCombatIdleBehavior_Goat` in `noncombatidle.hkx`. `idleGoatCallStart`
maps 95 → 11 on row 3. The bleat on row 12 maps back from 41 to 211.

`native_goat.py` isolates that standing state, the reference and the
three exercised child states. It uses the two saved event tables, the
original wildcard edges, `SlowBlend` initial value, clip triggers,
annotations, animation bindings and 56-bone rig. The reference and graph
generate into separate outputs (`AE7230`, `ACC560`). All 110 steps, 166
active clocks, 24 ordered deliveries and 6,160 published local transforms
agree exactly. The fixture prelinks symbols and the duration word; it
does not run project loading or the combat branch.

A parent state may contain an `hkbStateMachine`, directly or inside a chain
of [modifier generators](#state-local-modifiers). Child states may use
direct clips, live blender/selector trees or another machine, with
their own modifier chains. A fade can keep both child machines active.
Use distinct active machines, except for the shared paths described below.
Child transitions must start on dispatch.
Cuts, independent fades and synchronized fades are tested through three levels.
Direct clips and synchronized blender trees support zero and subminimum
signed rates, including reactivation after a fade.

The first arm of an independent parametric blender (flags 16, no master)
can lead to a machine through more first arms and update wrappers.
The remaining arms must be
ordinary supported clips or trees. The machine may run its own synchronized
effects. An inactive arm consumes a forced entry only when its weight first
becomes positive. At zero weight its previous membership still updates
before retirement. The next activation starts normally. The child
machine composes its ragdoll and foot controls before its own wrapper
and then the parent blender run. During a fade
each state tree can own its own machine. If an arm retires during a
child fade, in-place replay keeps the change notification pending for
the first update after reactivation. A fresh clone clears that flag.

An independent parametric or cyclic blender can also put a single
direct machine among direct clips in either key order. `ACE720` finds
the machine even if its weight starts at zero. `B2A21E` retires the old
records in order: a clip preceding the machine leaves before the source
of a completed child fade. `weightedMachines` checks both descriptor
orders, cyclic wrap, repeated departures and returns, 112 forced entries,
cuts and independent fades. Across 224 native schedules it compares
6,720 frames, 11,776 clocks and movement entries, 13,986 deliveries,
11,008 machine updates and the generated pose. Falmer's `Stagger_Blend`
uses the cyclic form with keys 0 and 0.5.

Local and wildcard edges can re-enter a child machine's current direct
clip. The machine retains one control and the parent sees the sync clock
copied at `B1BB97`, even if `AE9230` has restarted that control. Explicit
reset (`B1B81D`) publishes the reactivated clock instead. The stock tail
and ear idle graphs use wildcard flags `0xB00`. `childClipReentry` compares
400 native schedules with both event passes, single and looping playback,
all four re-entry modes, cuts and independent or synchronized effects:
13,200 updates, 17,200 clocks and visitor entries, 20,648 deliveries and
1,508 echo records. This requires an independently owned, unwrapped
control and no interrupted fade or changing clip inputs.

`FLAG_DELAY_STATE_CHANGE` defers the state ID, local transition table
and entry notifications. The effect already plays its destination. On
deactivation `AF2974` calls `AF7730` through the final effect; `AF7839`
tests the flag and `AF7855` enters the destination before `AF2989` exits
it. This can produce both notifications in one pass. A repeated delayed
edge from a clip to a looping machine keeps two effects but only one
machine record. For matching effects the newer synchronized parent or
older independent parent supplies the step. The repeat case excludes
forced entries, wrappers, bound durations and further interruptions.
`deferredStates` checks 120 native schedules at the root and child levels:
5,280 frames, 7,174 clocks and visitor entries, 6,836 deliveries, 10,665
machine updates, 48 forced entries and 17,766 ordered output writes.

A fixed blender may instead have **two simultaneous machine children**,
each with pose weight 1 and an optional fixed bone mask. Use independent
timing (flags 0, master −1) or synchronization (flags 1, master 0).
Both machines update and receive eligible events in descriptor order.
The second is the target of nested entry, source guards and cascading
exit, even when the first is the timing master. The two paths can have
disjoint descendants, or the second machine can start in a state that
wraps the first machine in a character turn. In the latter case the
shared machine has a single clock and update. The second machine can
cut away from this wrapper while the first continues playing.

Independent fixed descriptors can also use `SmoothWeights` and more
than two machine arms. `fixedTriples` checks 128 schedules, 3,072 poses,
8,456 clocks and movement entries, 16,032 deliveries, 8,976 machine
updates and 64 forced entries into the third machine. `B01DF0` consumes
only the prefix of a bone mask covered by the pose. `longMasks` compares
40 native outputs before and after trimming, including the 72/72/68
weights from Wisp's `CombatStateBlend` on a 52-bone input. The comparison
includes single-child, additive, subtraction and reference-threshold cases.

Two machines can enter and leave a parametric blender independently.
`AF10B0` activates the first **live** edge, which need not be slot zero.
An inactive slot contributes no entry notification. A zero-weight explicit
master still updates and supplies timing, even when the movement visitor
skips it. An entering arm can be sought during a later synchronization
pass. When a child fade completes while an earlier sibling disappears,
the new clock is already available for synchronization, but `B2A21E`
retires the sibling before the child's detached sources.

```sh
python3 tools/hksim/native_nested.py "$exe" --changing-arms | dotnet "$sim" --verify-graphs
```

`changingArms` exercises both descriptor orders, independent and synchronized
timing, either master or none, masks, markers, cuts and overlapping fades.
The fixture pauses `ADAE70` at `ADAF01` after the first event pass, calls
`C436B0` and records `BE1C00` visits independently of `AE8210` updates.
The visitor and update lists differ on 1,648 of 11,520 frames. Across
384 schedules it checks 21,080 pre-update and 19,512 post-dispatch visits,
23,216 clip updates, 21,488 clocks, 490 seeks, 42,048 event deliveries,
3,648 machine lifetime changes and 58,112 ordered output writes. The
one-bone masked pose has peak translation error 4.77e−7. These machines
have disjoint clip controls; shared ownership across changing arms is
a separate case.

```sh
python3 tools/hksim/native_nested.py "$exe" --arm-entries | dotnet "$sim" --verify-graphs
```

`armEntries` gives both machines random start states and checks the graph
RNG word after each step. `AF8D6A` consumes a pending forced entry instead
of drawing a random state. The target is the static descriptor, even
when its slot has not yet contributed. `AF58A6` reads that machine's
`+80` for the parent's exit guard; the fixture checks the pointer in both
descriptor orders. In-place playback starts at the serialized zero and
retains the last state ID on retirement. Guard lookup does not activate
the machine or include it in event dispatch.

Across 216 schedules, 4,320 frames and 1,612 activations there are 1,376
random draws and 236 forced entries, 76 consumed on a later update. The
guard permits 196 exits with an inactive target: 24 using the initial zero
and 172 using a retired ID. The comparison covers 24,652 deliveries,
24,440 output writes, 5,652 clocks and 806 seeks. The RNG, entry indices
and clocks match exactly. These fixtures use in-place nodes.

```sh
python3 tools/hksim/native_nested.py "$exe" --shared-controls | dotnet "$sim" --verify-graphs
```

`sharedControls` uses the same direct clip in both machines. `AF14B1`
keeps one control even when the first path changes. The first active
path owns the update slot, the last direct machine supplies both parent
indices, and the first path reached by `BE1C00` supplies both visitor
weights. An explicit master at zero weight can own the update but be
skipped by the visitor. The native job checks parent pointers, reference
count, suppression and a single generation per leaf. The 384 schedules
cover 11,520 steps including 5,200 with both machines active, 784 seeks,
14,112 clip updates, 13,536 published clocks, 20,816 machine deliveries
and 58,112 output writes. The shared clip enters and leaves exactly once
per schedule. These cases change membership during parent effects with
independent and synchronized arms; neither child changes its own state.

```sh
python3 tools/hksim/native_nested.py "$exe" --control-cuts | dotnet "$sim" --verify-graphs
```

`controlCuts` adds private destinations, simultaneous cuts on the same
event and two successive events before a step. Reconcile all direct
destinations per event: moving an existing control retains its clock,
whereas losing the final edge and restoring it on the next event starts
a new control. A rebuild after a seek republishes from the actual clip
time. In schedule 96, the seek at step 17 leaves `1.272523045539856`
in the sync record; rebuilding from local time `1.0793923139572144`
changes it by one float ULP before the next delta mapping.

The 384 schedules compare 11,520 steps, 16,868 clocks, 17,620 clip
updates, 16,856 pre-update and 16,104 post-dispatch movement visits,
69,031 deliveries, 784 seeks and 58,112 writes. The shared clip has
1,768 activations and 1,768 retirements. The child cuts are between
unwrapped controls without variable bindings.

```sh
python3 tools/hksim/native_nested.py "$exe" --control-triples | dotnet "$sim" --verify-graphs
```

`controlTriples` exercises the same reconciliation with three live
machines. They can converge on one clip, diverge, exchange clips during
one event, or cycle through three controls. Each generated leaf runs
once; every contributing machine retains its own mask. Across 144
schedules and 3,456 frames the three machines share one control on
261 frames, use two on 1,383 and three on 750. The comparison checks
7,095 clocks and movement entries, 7,458 updates, 144 seeks, 30,705
deliveries and 18,072 ordered writes. The native fixture checks both
parent indices and the reference and suppression fields for each live
clip, plus absence of every unused clip.

```sh
python3 tools/hksim/native_nested.py "$exe" --timed-wrappers | dotnet "$sim" --verify-graphs
python3 tools/hksim/native_nested.py "$exe" --wrapper-paths | dotnet "$sim" --verify-graphs
```

`timedWrappers` shares a saved `hkbModifierGenerator` with a
`BSIsActiveModifier` and a machine child. The second descriptor points
at the same wrapper directly or through another blender. Its live weight
varies; synchronization, smoothed weights and `KeepActive` vary between
runs. Each wrapper has one modifier lifetime and one generated output.
`ACDFE0` can seek an ordinary clip and a wrapped machine on the same
descent. Keep their visitation order, including a second seek by the
outer blender before either control advances.

The 256 in-place and cloned-latch schedules check 6,400 frames,
9,476 clocks and movement entries, 9,884 clip updates, 844 seeks,
12,416 machine deliveries and 7,600 latch writes including 2,384
during generation. The child cuts between two clips; the parent uses
cuts or independent effects.

`wrapperPaths` gives two incoming paths to the **child**: a direct edge
and a wrapper in either order, or two distinct wrappers with opposing
latches. `B03BB0` marks the generator edge synchronized. `B03F45` looks
up the child, resolves a possible alias and `B03FA4` copies 80 bytes
of synchronization state. A later parent can change the child's selected
delta parent without changing a published wrapper clock. `B03DA4` tests
for an in-place output; otherwise `AECA70` copies the input before
`AEEF80` applies the modifier. This is why a saved generator, its wrapper
and each incoming descriptor need separate identities. The old active
list supplies retained controls; `B2A1D5` checks membership in the new
table before retiring each missing record at `B2A21E`–`B2A24B`.
When two state trees exchange a clip, resolve it against the current
and previous tables **before** the wrapper copies the clock. Replacing
the clip afterward leaves the wrapper at its fresh activation time.
The original `shared_arm_vectors` exercise this handoff in both directions
across 216 schedules (27,504 exact comparisons).

The 288 schedules compare `MachinePlayer.ActiveTreeParents` against the
native active array in publication order. The projection omits modifier
jobs, the machine's private subtree and the edge above the top-level
blender. All 10,756 local records matched on reference count, both
parent indices and synchronization, including 3,444 frames with two
references to the child and 584 with different delta and event parents.
The 7,200 frames include 9,144 clip updates, 8,712 clocks and movement
entries, 324 seeks, 13,848 machine deliveries and 10,024 latch writes
(3,032 during generation). The fixture uses one bone, supplied leaf poses
and either in-place or cloned latches.

A direct machine, optionally under a timer, can move into either slot
of an independent pair and back. The destination owns the active record
and movement entry. `AF175D` prefers the timer wrapper as delta parent,
otherwise the blender. `AF1732` keeps the source event mask except on a
bare direct return. `AF8107` looks up the **new** descriptor, `AF8139`
resolves its live instance and `AF8154` calls `AF9520`. A previously
exited first arm can therefore send entry notifications again without
restarting its state or clocks. The second arm still owns cascading exit.

`machineBridges` checks 156 native schedules, 7,176 generated frames,
11,982 clocks and visitor entries, 21,178 deliveries, 17,800 machine
updates, 36,640 ordered writes and 3,240 timer updates. The active list
contains 1,500 two-reference observations. Generation checks for duplicate
leaf calls. The fixture includes cuts, independently timed effects with
fixed or bound durations, all three event masks, both descriptor orders
and 104 timer-driven transitions. Forced entries, changing membership
and interruptions of the parent fade are outside this transfer case.

`mixedBridges` pairs the retained machine with a clip in either order.
The new blender activates the clip without restarting the machine, even
when the incoming effect requests Blend with zero duration. The return
to the direct machine uses a cut or default re-entry. Across 76 schedules
the fixture checks 2,736 generated frames, 4,522 clocks and movement
entries, 4,740 clip updates, 6,580 deliveries and 10,944 ordered machine
writes. Native records show two references in 420 overlapping frames.

`outerBridges` leaves that pair through an enclosing machine and returns
directly to the live arm. `AF8107` finds the arm through the old parent
for cascading entry. A cut retains the current clocks. A Blend re-entry
restarts descendant controls even when the effect lasts zero seconds.
The outgoing pair keeps sampling the arm without a second update. Tests
include another machine below the transferred arm, both descriptor
orders and all three event masks. Across 152 schedules there are 5,472
generated frames, 8,732 clocks and visitor entries, 9,274 clip updates,
18,326 deliveries, 24,448 machine writes and 336 overlapping frames.

`clipBridges` bypasses an enclosing machine and returns to it while
retaining one looping clip in an independent fixed blender. The clip
may precede or follow a machine, or follow two machines. `AF175D` keeps
the blender as delta parent in both directions. `AF1732` applies the
direct path's event mask, including to cues crossed during overlap.
Only the destination visits and advances the control. The 78 schedules
use cuts, fixed and bound durations, all three event masks and child
transitions. They check 3,120 generated frames, 6,694 clocks and visitor
entries, 6,922 clip updates, 11,716 deliveries, 16,800 ordered machine
writes and 612 frames with two references to the same active clip.

`machineWrappers` follows a machine across a direct path and a path
through an enabled or disabled `BSIsActiveModifier`. `AF14B1` retains
one machine. During the fade the wrapper supplies the delta parent,
even on the way out. A bare destination takes the effect's event mask
and can restart the machine. A simultaneous child transition must be
rebuilt before this restart. An ancestor self edge can also force the
child's selected state: `ACE230` visits the shared grandchild once,
while both cascading exit/entry sequences still produce notifications.
The 448 native schedules cover 17,008 generated frames, 18,556 clocks,
35,286 machine deliveries, 68,032 machine writes and 10,204 latch writes
(1,772 during generation). They use cuts or independent fixed-duration
effects with zero start fraction and no interruption of the parent fade.

`reparents` changes between two different machines whose initial states
reach the same child directly, through a shared wrapper or through distinct
latch wrappers. The destination owns the only child update, movement visit
and generation. During overlap the older parent supplies the step and
event mask, even when a third state interrupts the first fade. Suppressing
the destination parent need not suppress this child. The fixture checks
260 schedules, 10,400 generated frames, 13,460 clocks, 29,520 deliveries,
30,200 machine writes and 9,144 latch writes. It checks the reference
count and delta parent in native records, including 960 overlap frames.
These cases use cuts or independent default-reentry effects with fixed
or bound duration. Both parents keep their chosen state during overlap.

`reparentEntries` adds an outer self transition with a forced entry and
an independent blend in the machine beneath it. The shared child restarts
once, with its previously published clock used to map the first delta.
The return switches parents without the outer self transition. The
120 schedules check both directions, including simultaneous child cuts:
5,520 poses, 6,240 clocks, 18,500 deliveries, 22,080 machine writes and
4,296 latch writes. All 1,440 overlapping frames retain the older delta
parent and event mask. Delivery comparison walks the nested chain recursively.

`reparentTrees` transfers an independent fixed pair of machines as a
unit. The two arms can themselves share one machine. Both parents read
the same generated output; the destination visits the tree once, with
the old parent's delta and event mask. For a state that first discovers
the blender, both arms write the nested index, leaving the second arm
as the cascading exit target. `AD0C90` caches the **first** result.
Another state reaching the same saved blender gets just that cached
index at `AD04EE`. The native fixture checks both descriptor slots and
the resulting exit notifications in both directions. Its 240 schedules
cover 8,640 generated frames, 1,350 overlap frames, 14,930 clocks and
movement entries, 41,105 deliveries, 28,800 machine writes and 5,892
latch writes. Transfers here use cuts or fixed, independent default
effects with zero start fraction and stable parent states.

```sh
python3 tools/hksim/native_nested.py "$exe" --parent-cuts | dotnet "$sim" --verify-graphs
```

`parentCuts` lets the old parent, the new parent or both cut from a
shared machine to private clips before the outer effect finishes.
If only the new parent leaves, restore the active child to its former
path. A common wrapper follows the surviving edge without deactivation.
Suppression still determines which parents receive the request.
The 300 schedules include 350 frames with only the old path retaining
the child, 350 with only the new path and 170 with neither, while both
parent machines are live. They check 11,100 frames, 14,970 clocks and
movement entries, 15,830 clip updates, 34,035 deliveries, 33,300 machine
writes and 7,164 latch writes with fixed and bound effect durations.

```sh
python3 tools/hksim/native_nested.py "$exe" --parent-returns | dotnet "$sim" --verify-graphs
```

`parentReturns` revisits the shared child during the same outer effect.
If an edge survived, `AF14B1` keeps the child's selected state and clock.
If both left, even a return on the next queued event of the same frame
activates a fresh child. In 240 schedules the child stays in state 32;
in 60 it re-enters state 22. The 300 schedules check 11,100 frames,
14,320 clocks and movement entries, 14,920 clip updates, 41,805 deliveries,
1,920 machine lifetime calls, 33,300 machine writes and 10,330 latch writes.

`--parent-exchanges` switches the two parents in one event, then sends
an event to the child between two such switches in a single frame.
Resolve the incoming edges against the old active list before retiring
a parent path. A surviving child keeps its clock, but the outgoing path
no longer supplies its delta or suppression. For each of these three
parent suites the fixture checks both parent indices, reference count
and suppression on the native child record. `parentExchanges` compares
120 schedules, 4,440 frames, 5,920 clocks and movement entries, 6,240
clip updates, 19,965 deliveries, 13,320 machine writes and 3,440 latch
writes. The native fixture restores identity mappings for preallocated
nodes between frames; it excludes twice retiring the same preallocated
node in a single frame.

`reparentArms` and `directArms` transfer an individual machine or its
saved wrapper out of a fixed independent blender. A synchronized edge
from the new machine path supplies the delta (`AF175D`), even when
`AF1732` keeps the old blender's suppression bit. A direct effect
destination instead gets its own event mask. On a simultaneous child
cut, `B2A21E` releases the old clip at the arm's position in the old
active list. The tests vary descriptor order, nested depth, event
masks, cuts and fixed-duration fades. Across 160 schedules they cover
6,400 generated frames, 9,960 clocks and visitor entries, 10,320 clip
updates, 18,580 deliveries, 18,400 machine writes and 3,504 latch
writes. The native wrapper here is a latch; the stock SteamProject
probe uses the saved expression lists.

With the same fixed weights and timing, a **machine followed by a clip**
keeps the first arm as the nested target. Both masks affect the pose;
the movement visitor still uses the two world weights. In 112 native
schedules the clocks, seeks, deliveries and writes matched across 2,800
updates; the largest one-bone translation error was 4.77e−7.
Run [spider-locomotion.json](cases/spider-locomotion.json) on
`meshes/actors/dwarvenspider/dwarvenspidercenturionproject.hkx`.
`NonCombatBlend` updates `Idle HeadParts_NonCombat` once per step
while its first arm changes from idle to forward (row 4), right (32),
backward (56), idle (81), mirrored turn (101) and idle (121).
The outgoing locomotion generator still responds to direction on row 82.

The machine arm may have a direct fixed-enabled `BSIsActiveModifier`
wrapper. On the same project, [spider-stagger.json](cases/spider-stagger.json)
starts `Root` with `RootBehavior` already active. Its **local** wildcard
selects `StaggerBehavior` state 0, not the dormant global destination 1.
Magnitudes 0, .5 and 1 select Small, Med and Back on rows 4, 54 and 131.
The clips emit `ReturnToDefault` on rows 23, 101 and 167. Each return
enters `DefaultBehavior` state 1 (`MeleeCombatBlend`) and sets
`IsAttackReady` and `bMLh_Ready`; the first two wrappers retire on rows
59 and 136. These are graph outputs, not game-side attack decisions.

Two sibling machines can also carry a **shared second clip** between
distinct independent, fixed-weight pairs. The new blender owns the
update, delta and movement entry. Both paths use that pose with their
own weights and masks. The old path still determines cue suppression
through its last update. A cut carries the control without restarting
it. Changing either owning state mid-fade, synchronized pairs and
nonzero entry fractions are outside this comparison.

On the same spider project, [spider-attacks.json](cases/spider-attacks.json)
plays Spin, RightStab, LeftStab, ComboHigh and ComboLow from `Root`.
`Idle HeadParts_Combat` activates once on row 4. Every row through 475
then has one active control, one update and one movement entry for it,
including the returns on rows 38, 124, 219, 318 and 409. `clocks` can
show both weighted pose paths; `machine.controls` counts live controls.
The eight `HitFrame` deliveries are animation events.

Two distinct independent pairs can also keep the **first machine arm**
alive while the second clip changes or stays shared. A direct arm can
gain or lose a fixed-enabled latch. When both arms have wrappers the
older wrapper drives the child delta; otherwise the sole wrapper wins,
or the new blender for two direct arms. The last path sets suppression.
The child may change state on the same event as its parent. This requires
an unforced transfer with no previous parent fade still running.

[spider-stances.json](cases/spider-stances.json) starts at `DefaultBehavior`.
NonCombat, MeleeCombat and Spit use one `IdleLocomotionBehavior` through
six stance changes. `Forward_Walk` updates once per row from 18 through
204, including five changes while moving. The shared `IsAttackReady`
latch turns on at 4 and 100 and off at 79 and 175. The outer
`RootBehavior` also has a `combatStanceStart` edge back to its own state
with a nested target; this case isolates the three blenders below it.

[spider-root-stance.json](cases/spider-root-stance.json) runs the same
inputs from `Root`, then adds an aim event, another stance change, Spin,
RightStab and unequip. At row 132 the outer self effect restarts the one
`Forward_Walk` control, retaining its old offset (0.6185916 s) as a pose
echo. The child-only case keeps advancing instead. At row 207
`MLh_SpellAimState` requests index 2; `DefaultBehavior` consumes it but
stays in state 0 (machine self mode 0). The attack clips deliver `HitFrame`
on rows 258, 264 and 336 and `ReturnToDefault` on rows 275 and 346.
`Idle HeadParts_Combat` advances exactly once per row from 221 through 407.
All 425 AnimationData requests are available. This is a saved machine
replay, not an observation of spell casting or hit resolution in a scene.

A state can also use a bone switch with two machine arms. Both receive
independent time steps even if the mask selects no bones. The override
is the nested target, while the default supplies world and movement
tracks. A turn in the override can drive the shared child's clock without
rotating the switch output.

`ACE720` follows modifier wrappers on either switch arm. The override
remains the nested target for guards and forced entries. `wrappedSwitches`
executes 224 schedules through the native update and generation jobs:
5,600 frames, 112 forced entries, 12,556 clocks and movement entries,
18,212 deliveries, 13,936 machine updates and 29,568 ordered writes.
`B29250` runs 2,000 times per wrapper position. Only the default arm's
turns reach the published world rotation, even with a nonzero upper mask.

`switchClips` follows distinct nested machines down to one saved clip,
directly on the default side and through a selector on the override.
The native record has two references, one default-side delta parent
and one leaf generation. The overlay consumes the shared clock without
another activation, update, cue or movement entry. The 96 schedules
vary selector depth, turn wrapper, masks and exit effects while keeping
the selection stable. They compare 3,072 poses, 3,792 clocks and
movement entries, 3,936 clip updates, 8,616 deliveries and 16,320
ordered writes, including 2,280 frames with both paths active.

The default arm can instead contain a turn around the override machine.
In this orientation, the turn rotates the switch output and supplies the
shared machine's update delta. The override reads its pose without a second
update or movement entry. [magic-equip-switch.json](cases/magic-equip-switch.json)
exercises this in `0_master.hkx`: `MLh_EquipLowerBody` wraps
`MLh_Equip_StandingBehavior` with `Default_RotateModifier`. Its sneak
branch contains a second switch. At 30 Hz, `Magic_Equip_Out` arrives on
rows 14, 34 and 54; only `SneakMTIdle` contributes movement. The default
must retain the shared machine for the lifetime of this switch.

The default can also point **directly** at the override machine.
[jump-magic-left.json](cases/jump-magic-left.json) interrupts the standing
jump on row 91. `MagicForceEquipLowerBody` enters the same
`MagicForceEquip_StandingBehavior` used by the override. Both clips update
once per step, the jump controls retire on row 92 and `weaponDraw` fires
on row 101. Replacing `MagicForceEquipLeft` with `MagicForceEquipRight`
changes the forced array index in `Magic_Equip_Behavior` from 2 to 4
and `fMagicForceEquipBlendValue` from −1 to +1. This 103-step case ends
before the transition to the ready stance.

An independent blender can contain further independent blenders on fixed
positive descriptors. Walk these edges in descriptor order for the nested
state lookup, even through modifier wrappers. A dormant slot may refer
to a clip active in a sibling machine. Test for overlapping playback
after membership reconciliation. `native_nested.parallel_arms(inner=True)`
covers 112 schedules, 2,800 frames, 7,319 clocks, 7,119 event deliveries
and 6,024 machine updates with a second machine or a direct clip beside
the inner blender.

Independent descriptors can also reuse the same modifier-wrapped
machine directly or through another blender. Only one active record
updates and generates the wrapper; each descriptor still applies its own
mask and world weight. `wrapperAliases` switches the second path between
zero, partial and full weight using a bound REAL. Its 224 schedules cover
5,600 frames, 9,104 clocks, 9,400 deliveries, 10,160 machine updates and
6,112 observed latch writes across cloned and in-place modifiers.

The second machine of a parallel blender may itself start on the
first machine. In `directSiblings`, `AF175D` selects the second machine
as delta parent for independent arms, but keeps the synchronized blender
when the first arm is master. After a cut to a private clip, the blender
is the sole parent. The native probe checks the actual reference count
and parent index alongside 112 schedules, 2,800 frames, 4,464 clocks,
7,352 deliveries and 7,088 machine updates.

Two independent machines can start on the same saved clip, directly or
via a manual selector on the first path. The first path owns playback
and movement enumeration. The second samples the same control and can
cut to a private clip. `siblingClips` checks 56 schedules, 1,400 frames,
2,140 clocks, 2,968 deliveries and 3,544 machine updates. The second
machine supplies the delta edge until its cut. Both machines receive
the same incoming step here.

The first machine can leave the selector for another selector and
return while the second keeps playing the direct clip. The shared
control changes position in the active array without reactivation,
even when both selectors also reference a common dormant clip. `+78`
and `+84` still come from the second machine while the first fades.
`clipHandoffs` covers cuts, zero-duration effects and independent fades
in all three explicit event modes: 56 schedules, 2,408 frames, 3,760
clocks and visitor entries, 5,180 deliveries and 6,776 machine updates.
Changing the selection during the handoff is not covered.

A state can also consume an independent blender that has already
entered through an earlier descriptor. Reuse its generated tracks,
including any enclosing modifier, without activating its children again.
Keep the inner machine link for the cascading exit: the second parent
exits before the inner machine even though only the first path owns its
update. `sharedGroups` covers 56 schedules with 1,400 frames, 2,484
clocks, 3,524 deliveries, 3,544 machine updates and 20 timer deliveries.
Changing the owning path or synchronizing the shared group is not covered.

An independent clip selector reached again through a later machine
retains its first visitor entry and generated pose. `AF175D` selects the
machine as the delta parent until it cuts away. The machine-to-selector
clock mapping matters even at a constant frame rate. `sharedSelectors`
checks 64 schedules with changing slots, repeated clips, independent
masks and three event modes: 1,792 frames, 2,436 clocks and visitor
entries, 2,556 clip updates, 2,336 deliveries and 6,320 output writes.
The native probe checks the selector's reference count, delta parent
and suppression byte on each active frame.

`sharedMachineSelectors` adds machine alternatives. A slot change can
retire one machine and activate another while retaining their common
clip, including its mapped time, velocity and motion delta. The later
parent gets the selector's cached **first** machine descriptor at
`AD04EE`. Its nested guard follows that descriptor even with another
slot playing. `AF5AD4` calls `ACE3B0`, which falls back to the original
object on a clone-map miss. `AF58A6` reads `+80` without testing `+88`.
All 3,643 stock machine records have zero in that serialized field.
In-place execution leaves the last state ID there after retirement;
the inactive descriptor can satisfy a guard without receiving events.
The fixture checks the descriptor table and guard operand directly,
including zero, 22 and 32. The 288 in-place schedules cover 8,064 frames,
10,717 clocks and visitor entries, 11,247 clip updates, 21,484 deliveries,
1,512 machine lifetime calls and 32,412 ordered output writes.

```sh
python3 tools/hksim/native_nested.py "$exe" --nested-slots | dotnet "$sim" --verify-graphs
```

`nestedSlots` makes the borrowed selector choose a second selector,
with an alias to either the entire inner selector or a machine inside
it. Both selectors have independent live inputs. `AF14B1` preserves the
same clip across changes of machine owner, including a change between
different depths. The previous active list identifies the source; a
second saved path alone does not mean that two owners are live.
The 192 schedules cover 5,376 frames, 7,064 clocks and movement entries,
7,400 clip updates, 18,004 deliveries, 2,496 machine lifetime calls and
24,102 output writes. In 48 changes of machine the clip was neither
retired nor reactivated. The case uses single direct controls on both
sides of each handoff and checks that generation visits each leaf once.

Two fixed machine descriptors can synchronize by weighted phase or use
either descriptor as master. Only non-master arms seek on entry. A seek
propagated through a machine and its selector is one leaf operation, not
another activation seek. `syncedPairs` checks 192 schedules, 5,376 poses,
11,100 clocks, 256 seeks, 14,010 deliveries and 28,704 output writes,
including marker synchronization, changing selections and simultaneous
child transitions.

Both kinds of parallel parents may also point directly to the **same
child machine**. The first path owns the child and its visitor entry.
The second consumes its output without another update, dispatch or
retirement. The child can transition while both parents have outgoing
edges. The second parent can leave for a distinct clip by cut or
independent fade with both event streams enabled. `native_nested.common_child`
adds 12 exit schedules with 300 frames, 548 clocks, 1,334 deliveries
and 1,116 machine updates. [body-camera-idle.json](cases/body-camera-idle.json) selects the
first-person branch of `1HM_Idle_RootBehavior` in `0_master.hkx`.
Body and camera both reference `1HM_CameraNoTurn`. Each of 60 steps
has one `1HM_Idle` update, clock and movement entry. This isolates the
body/camera switch, not the complete first-person graph.

Two independent parents may also switch together from one common child
machine to another. Both cut, or both fade independently from fraction
zero, with the same event mask (both streams or destination only).
`AF175D` prefers a direct machine edge over an independent effect for
the delta. If the first fade finishes early the outgoing child moves to
the second path without restarting. If the second finishes early its
clock drives the shared destination while the first path still owns
the update. `native_nested.common_pairs` checks reference counts, delta
parents and suppression directly on the live records. The 28 schedules
cover 1,176 frames, 1,696 clocks, 5,304 deliveries and 4,740 machine
updates. Interruptions and forced nested entries are outside this case.

A manual selector can also choose between two distinct state machines.
Only the selected machine is live. When the bound index changes, the
outgoing machine updates once more, the new one enters, then the old
one retires. A nested target belongs to the second descriptor even if
the first machine is initially selected.

With more slots, the last **occurrence** of a machine determines the
nested target. In `[A, B, B, clip, A]`, `ACE720` builds descriptors
for A and B in that order, but `AD03A0` leaves the state pointing to A.
The same applies when B is the default of a masked switch or a third
machine appears under another selector. `selectorChoices` checks 448
native schedules with 12,544 generated frames, 18,912 clocks and movement
entries, 34,333 deliveries, 22,240 machine updates, 4,128 lifetime calls,
224 forced entries and 51,840 ordered state outputs.

A selector may also alternate between one machine and one direct clip.
Multiple slots can point to either generator. Selecting another slot
with the same pointer preserves the active machine, including its
current state and any transitions.

An alternative composed entirely of blenders and clips contributes
no nested machine index. `selectedLadders` alternates a machine and
two synchronized speed ladders under an independent parent, including
duplicate selector slots and a second ladder with zero movement weight.
The 112 schedules compare 3,136 frames, 6,704 clocks and movement entries,
5,624 event deliveries and 4,376 machine updates. The parent exits to
a separate clip.

The exit can also target an unbound clip on one of those ladders.
The effect owns its update, visitor entry and suppression byte, while
the synchronized source edge supplies the delta as long as it exists.
The selector can enter that source path during the fade: the new
ladder seeks its children using the existing destination clock.
`overlapLadders` checks the native record count, parent and suppression
alongside 224 schedules, 6,272 frames, 12,928 clocks and visitor entries,
1,296 seeks, 11,064 deliveries and 8,752 machine updates. This covers
cuts and independent fades from a stable tree with zero start fraction.

An alternative may be a clip selector or a masked base clip with a
selector override. If it bypasses a machine to reach the same controls,
`AF14B1` retains those clocks in both directions. The outgoing machine
finishes its update, but only the surviving paths rebuild. Compare
machine lifetimes with clip activations: a machine can retire without
retiring either hand. This handoff requires independent unwrapped clip
states or clip selectors, a stable outer selection input during the
child update and no simultaneous sharing across parent trees.

[jump-magic-ready.json](cases/jump-magic-ready.json) runs the male
`RootBehaviorGraph` through `MagicForceEquipRight` on row 91.
`Magic_Equip_Out` reaches the linked magic graph on row 105. The
outgoing and incoming `MLh_Idle` generators have independent clocks.
At row 124 `i1stPerson` bypasses `MagicReadyIdleTurnBehavior` without
restarting the left hand. The right hand joins at row 132. On row 141
the machine reenters with the two hands at 0.3 and 1.2 s. The next
bypass and return (150 and 160) also preserve both controls. These
are supplied graph words, not camera changes observed in a scene.

[sneak-ready-turn.json](cases/sneak-ready-turn.json) starts at
`SneakMagicReadyBehavior` in `magicbehavior.hkx`. `Sneak_Idle` survives
the switch to a masked hand selector and back (rows 2 and 32). With
`TurnDelta` −26 and +90, the right and left turns start on rows 40
and 77. The mask returns on row 108 with `Sneak_Idle` at 0.6333 s.

[magic-standing.json](cases/magic-standing.json) exercises a different
layout under `MagicForceEquipStanding_MSG`. The shield arm has a
two-clip base followed by **two descriptors for one machine**. The first
descriptor copies `fIsFirstPerson` as its weight, and the second stays
active at weight 1. Base controls precede the machine on entry, update
and retirement. At row 12 `Shd_BlockIdle` contributes with weights 0.5
and 1, both at 0.2 s, and has one update and one movement entry.
`Shd_Pose_Behavior` enters on rows 6 and 29 and retires on 15 and 38.
The staff-to-magic change on row 21 retains `MRh_Idle` at 0.1 s. The
case uses the saved standing machine on `defaultmale.hkx`, with input
words supplied externally. Sharing across parent effects is excluded.

* `machine.nested` reports the child's current and previous IDs, time and
  effects. Follow `child` for deeper levels, `sibling` for the older
  branch during a fade. Only the current state's child supplies a source guard.
  `nestedUpdates` records its actual delta, effect steps and any forced
  `entryIndex` consumed during live re-entry. `nestedLifetimes`
  records activation, the optional forced entry **index**, and deactivation.
* In `before` and `after`, `child` identifies a delivery to the child.
  A null child means no delivery, while a null target means no transition.
  Visit `child` recursively before its owner, then `sibling`. Suppressed
  branches are absent from deliveries but still appear in the live state.
  All levels share the queue. An event that selects a child does not
  also reach that newly activated child.
* In the native fixture the child starts in ID 32, then event 2 selects
  ID 22. The parent accepts a guard for 22 on that **same** event. With
  a cut the child sends entry and exit notifications for 22 but its clip
  never activates. With a fade the clip activates and can keep playing
  after the child's state exit notification.

On the unmodified historical 81aw root, send one of `pcIdle1`–`pcIdle7`
or `pcPlay` at step 2 at 30 Hz with `footPlaneZ: 0` and project SpeedData.
The eight runs emit `IdleStop` on rows 102, 177, 127, 198, 227, 189, 136
and 102 respectively. All return to `Idle_1`. `Idle_2` through `Idle_7`
and `Act_Play` read the live `pcIdleRate` word.

On that same root and schedule, `pcSitOnce`, `pcNapBelly` and `pcNapSide`
emit `pcStanding` on rows 169, 263 and 313. `bAnimationDriven` clears five
rows later in each case. Interrupting `pcSit` with `IdleStop` at step 3
returns to standing on row 39. In separate sitting and belly-down runs,
`pcCaress` at step 50 queues the purr on row 56 and `pcPetDone` on 150.
These runs exercise the animal's branch only.

For the [historical gait replay](cases/root-gaits.json), start the same
root at Speed 40, send `moveStart` at step 2 and supply 120, 300, 120
and 40 at steps 28, 57, 84 and 114. At 30 Hz `pcTrot`, `pcRun`, `pcTrot`
and `pcWalk` arrive on rows 29, 58, 85 and 115. Separate runs at fixed
40, 120 and 300 with `moveStop` at step 75 all reach full `Idle_1` on
row 87. At 120, `moveBackward` and `moveForward` at steps 26 and 80
reach full `Trot_B_RM` and `Trot_F_RM` on rows 29 and 84. On separate
runs `attackStart_PineBite` and `attackStart_PineGuardBite` at step 20
produce `HitFrame` on rows 35 and 38 and `attackStop` on 64 and 62.
These are offline graph events with external speed inputs.

Four historical controls exercise shared branches on the unmodified root,
with `build/hksim/skin81aw.json` and a synthetic ground plane:

* [Early guard return](cases/root-guard-return.json): stop three steps
  after starting. `GuardOnFoot` is still live. On row 49 the two echoes
  belong to `Act_Combat_loop` and `Guard_Walk_F_RM`. Full guard returns on
  row 54. The front-right paw reaches −0.725454 on row 51 and slips
  5.230138 on row 52. Moving the stop to 5, 8, 11, 17 or 28 steps after
  departure gives no echoes and full guard on rows 59, 62, 65, 71 or 82.
* [Guard interruption](cases/root-guard-interruption.json): `combatStanceStart`
  at step 2, `moveStart` at 45, a turn and speed change, `moveStop` at 50.
  `Guard_Walk_L_RM` and `Guard_Walk_F_RM` enter on row 47, the two trot
  clips on 49 and `Act_PlantTrot10` through `TrotLanding` on 52. Full
  `Act_Combat_loop` returns on 59. Loaded rear-left slip reaches 3.311285
  at vertex 104 on row 53.
* [Guard reversal](cases/root-guard-check.json): from a sprint, change
  `Direction` to 0.5 at step 63 and speed to 110 at 64. `GuardCheck`
  selects `Act_CheckBound5` on row 65. `pcCheckAt5` arrives on 69,
  backwards trot on 72, forward trot on 87 and `Act_PlantTrot16` on 102.
  Full guard returns on 109. The abrupt sprint departure gives 11.731441
  loaded front-left slip on row 47.
* [Bite from backwards trot](cases/root-guard-attack.json): turn at
  −100°/s, reverse at step 58, then attack and zero Speed at 70. Row 72
  still includes `Guard_Trot_B_RM` in the movement request, while the
  generated source pose has switched to guard idle and two backward walk
  clips. The request is available with zero XYZ. Rear-right vertex 2671
  slips 12.253921 and front-left minimum Z is −1.596071 on that row.
  For a control, set only `TurnDelta: 0` at 70, then zero Speed and
  Direction at 76. The source stays in backwards trot through the fade.
  Slip still reaches 8.769688. Both runs emit `HitFrame` on 88 and
  `attackStop` on 112. With either turn sign, forward or backward travel
  and `attackStart_PineGuardLeft` or `attackStart_PineGuardRight` at 70,
  the two events arrive on rows 85 and 114.

These are negative physical controls. The measurements use projected
motion, not observed controller travel or ground contact in Skyrim.

An offline control isolated the historical 81aw `Standing` and `RestPosture`
states, substituting `Idle_1` for the standing subtree. It retained the
saved entry edges, `PostureMotion`, `PineCatPostures` and the `pcStanding`
return. At 30 Hz, `pcNapBelly` and `pcNapSide` entered IDs 22 and 32.
The sleep timers started on rows 55 and 66 and fired on rows 206 and 217
at 5.03333 s. The parent returned to `Standing` on rows 261 and 311;
`bAnimationDriven` went false on rows 266 and 316, when the child retired.
These are graph writes, not observations of the controller reading them.

### State-local modifiers

The state generator can be a chain of `hkbModifierGenerator` wrappers around
a direct clip, a supported blender/selector tree or a child machine.
Use a timer, `BSIsActiveModifier`,
`hkbEvaluateExpressionModifier`, `BSModifyOnceModifier`, `BSEventEveryNEventsModifier`,
`BSEventOnDeactivateModifier`, `BSEventOnFalseToTrueModifier`, `hkbEventsFromRangeModifier`,
`BSSpeedSamplerModifier`, `BSInterpValueModifier`, `BSGetTimeStepModifier`, `hkbDampingModifier`, `hkbTwistModifier`,
`hkbRotateCharacterModifier`, `BSLookAtModifier`, `BSLimbIKModifier`,
`hkbKeyframeBonesModifier`, `hkbRigidBodyRagdollControlsModifier`, `hkbPoweredRagdollControlsModifier`,
`hkbGetUpModifier`, `BSRagdollContactListenerModifier`, `hkbFootIkControlsModifier`, `hkbFootIkModifier`
or a list of these. Use distinct nodes
across active branches except for fixed-enabled `BSIsActiveModifier` nodes
owned by wrappers or their fixed latch lists, and fixed, enabled, unbound ragdoll drives
and keyframe masks without target rows in cloned graphs. The replay rejects unsupported modifiers,
event payloads, bit fields and property bindings other than BOOL `enable` and REAL foot control gains.

`hkbEventsFromRangeModifier` tests the inclusive lower bound once and
selects the first inclusive upper bound in storage order. Even a silent
slot consumes the match. Activation (`B0A030`) clears history. `B0A110`
updates it even when event delivery is suppressed. Both `MachinePlayer.Step`
and `StepWrapper` can run a zero-delta update: the active records still run.
`RangeUpdates` reports the two REAL inputs and previous/current slot
(`-1` outside). `B0A390` → `B09FC0` leaves both inputs untouched on a
fresh clone. If either is unbound, supply `rangeCloneScratch` to the
player, or `{"rangeCloneScratch":{"inputValue":0,"lowerBound":0}}`
in a sequence plan for a zeroed allocation. In-place playback uses the
saved members. The actual live heap bytes are not inferred.

`BSGetTimeStepModifier.timeStep` is a REAL output (`19FE708`, `AFFBEC`).
`BB8110` copies its stored value on cloning. `BB80D0` writes the mapped
record delta, which need not equal the enclosing graph step. Use the
stock generation-skip flag. `native_interp.time_steps` compares 24
cloned and in-place schedules, 480 frames, 652 mapped updates and
948 ordered writes after initialization, including cuts, fades and gates.

For `BSLimbIKModifier`, pass `limbScene` to `MachinePlayer`. It receives
the whole cast batch's bounds in Havok units. Return a `LimbBatch` with
the actor's group, shared filter and a closest-hit query on those candidates.
`5499A2` installs the service (`552760`, vtable `18EAB58`); `5527D0`
resolves the actor and world, `552A10` sets layer 43 and casts. Unlike
the foot caster, this path accepts downward normals. Missing service or
failed batch preparation freezes the angle and skips pose writeback.
An accepted batch with no hit instead filters toward zero. `BB8F9B` selects
the first strict maximum height above the lower endpoint. `BB91E4` passes
the start bone twice to `BF2560`: only that joint rotates, around model
negative X expressed in the parent's frame. Currently requires dense
local input, an ordered bone range and unbound settings.

[`native_limb.py`](native_limb.py) executes `BB8930`, the Skyrim service
and scratch release with supplied allocation, actor group, cell world,
broadphase and world hits. Across 36 schedules, all 432 angles, 1,440
filtered segments and 2,736 local transforms matched exactly. The actor
startup probe supplies no service; it does not test live scene geometry.

[Riekling NextIdle](cases/riekling-next-idle.json) uses the original
`defaultBlend` and six random events. States 2 and 0 share
`BSIsActive_NOHeadTracking`. On rows 13–21 `bHeadTrackingOn` gets one
false update per row, with no release at the handoff. It returns to true
on row 31 when the last owner retires. The native modifier fixture checks
3,840 ordered BOOL writes over 144 schedules and 2,880 steps.

For a fixed-enabled latch directly under a wrapper, a current-pose
generation job can write the same output again **after** retirement
of another writer. `B03E71` calls `AEEF80` per surviving wrapper.
`AEEFE3` tests bit 1 on the original node, even when `ACE3B0` returned
a clone. With the bit set, as on the spider, generation skips the latch.
With it clear, `AE6FF0` sets the bit on the runtime object and `AEF0C8`
publishes the outputs. In-place this happens once; a clone already has
bit 1 from `BB86A3`, but the original stays clear, so each wrapper
publishes on every generation. The 144 schedules with `C41730` produced
5,842 writes, 2,002 of them during generation. The mixed blender fixture
checks both saved bits and both execution modes: 448 schedules, 11,200
steps and 12,224 latch writes, including 2,320 during generation.

`latchLists` compares 180 schedules with direct latches and fixed lists
of one to three latches. Distinct nodes write the same BOOL, including
opposite values and reversed list order. Sharing a saved latch between
lists or with a direct wrapper retains one update and one final release.
Generation still visits each surviving path. The 3,600 frames include
7,334 ordered writes, 1,630 of them during generation. The lists here
are distinct; sharing an entire machine subtree requires separate ownership.

Inside machine-owned trees, individual clip or group arms can carry
chains of update and event modifiers. Each modifier follows its own
child's cues, before the next sibling updates. A retiring arm receives
that last update; when reactivated its timers start fresh. Arm-local
damping, twists, get-up and foot placement run on private child poses
before blending. A zero bone mask does not disable a foot probe or
remove that arm's control tracks. Selectors forward the selected output.
Normal blenders use the ordinary child weights for drives, keyframe
masks and foot gains, independently of bone masks and world weights.
Additive clip and group outputs can carry damping, twist, look-at, foot
placement, get-up and control writers. Additive controls follow normal-track
normalization. Fractions can exceed one, and a zero additive gain can
leave a previously absent lane unset.
See [control tracks through blenders](../../docs/behavior-engine.md#control-tracks-through-blenders).

* `machine.enables` shows `enable` copies and lifecycle calls in order,
  including the initial rebuild on row zero. A leaf may use its stored
  flag or a graph BOOL. The binding set's `indexOfBindingToEnable` must
  point at that member. Leaves and modifier lists can also use a
  character BOOL, resolved by name from the project's character file.
  An outer list or event gate may bind `enable` to a graph BOOL.
  Inner lists require a fixed flag or property; timers inside a nested
  machine require a fixed true flag. On reactivation a
  timer starts at zero and the expression array gets fresh event history.
  The child animation keeps running.
* `machine.timers` shows each update in execution order. `hkbTimerModifier`
  and `BSTimerModifier` start at zero and fire on `old <= alarm < new`.
  An exact endpoint waits for the next positive step. A repeating Bethesda
  timer subtracts the threshold **once**, even if the step spans several
  periods. `alarmTimeSeconds` accepts a graph REAL, `resetAlarm` a BOOL.
  Suppression blocks delivery, not the clock update.
* `machine.signals` records counter activations, matching inputs and
  exit events. A counter starts with `seen: 0`. On a match, `seen` wraps
  to zero when it sends `raised`; `threshold` then shows the **next**
  period. `input` is null on activation and deactivation; `seen` and
  `threshold` are null for exit events. Both outputs accept string
  payloads. The exit modifier requires fixed enable. Counters accept
  fixed enable or a cloned graph INT32 `enable` binding, a payload-free
  input and
  `1 <= minimumNumberOfEventsBeforeSend <= numberOfEventsBeforeSend`.
  [sabrecat-growl.json](cases/sabrecat-growl.json) runs the saved
  `ForwardLocomotion` on `meshes/actors/sabrecat/sabrecatproject.hkx`.
  With seed 37, `iCombatStance` starts at 1 and drops to 0 at step 90.
  The clone retains its activation value. The twelfth `FootFront`
  queues `SoundPlay` with `NPCSabreCatAttack` on row 203; the next
  threshold is 19. The first pass of row 204 delivers the sound event.
* `machine.edges` shows all three `BSEventOnFalseToTrueModifier` slots
  on each update, in slot order. `enabled` and `value` are the stored or
  graph BOOL inputs `bEnableEventN` and `bVariableToTestN`. `active` is
  their conjunction. The event fires when `previous` was false and `active`
  is true. `raised` is the event ID before suppression. An ID of −1
  disables that send but still updates the slot's history. A suppressed
  edge is consumed even though it never reaches the machine's FIFO.
* `machine.speedWrites` traces the REAL `speedOut` binding. Supply
  `"speedCache": "path/to/speeddatasinglefile.txt"` in the machine case
  or use `"passThroughSpeed": true` to simulate a disabled database.
  Without either, entry into a state containing a sampler fails. An
  absent project or state in a supplied cache passes the goal through.
  `state` is an INT32; `direction` and `goalSpeed` are REAL. Each input
  can be stored or bound. `query` is null when activation or retirement
  publishes an existing member rather than computing a new one.
* `machine.interpolationWrites` traces the REAL `result` binding on
  `BSInterpValueModifier`. `input` is null for a cached publication.
  At update it contains `source`, `target`, `gain` and the mapped
  modifier `delta` in seconds. Use stored REALs or graph bindings for
  the three inputs. Binding `source` to the same word as `result`
  makes the previous publication the starting point of the next update.
* `machine.dampingWrites` records each REAL `dampedValue` publication,
  including activation and retirement. `dampingWritesBeforeGenerate` is
  the number of writes before the current-pose pass. Only `Generate`
  has a `rawValue`; `errorSum` and `previousError` are the filter state.
  Bind `rawValue` and `kP` to graph REALs or use stored values. `kI` and
  `kD` are fixed. The output must be bound. The replay supports leaf
  `enable`, fixed lists and event gates, but rejects graph-controlled
  container enables around damping.
* `machine.vectorDampingWrites` and `vectorDampingWritesBeforeGenerate`
  trace the independent VECTOR4 channel. Bind `dampedVector` and supply
  `rawVector` as a stored value or a graph-local VECTOR4 via `vectorFrames`.
  The input, output and both error terms include W. Both damping channels
  can run together with the same gains.
* `machine.twists` lists the `twistAngle` in degrees at each actual
  current-pose call. Use a stored angle or graph REAL, fixed axis and
  bone indices, and a normal pose. The same container restrictions as
  damping apply. The trace's model transforms include the twist. The
  root trajectory and movement request do not inherit bone rotations.
* `machine.turns` lists the radians consumed by each `hkbRotateCharacterModifier`
  and its private world transform. Bind `degreesPerSecond` and `speedMultiplier`
  to graph REALs or use their saved values. A near-zero axis selects the
  character's model up. Machine playback uses the identity character frame;
  `CharacterTurn.Generate` also accepts an explicit frame. The modifier
  changes `worldFromIdentity`, leaving extracted motion and local bones intact.
* `machine.looks` records [Bethesda look-at](../../docs/behavior-engine.md#bethesda-look-at)
  generation calls, including the mapped update delta, raw target, optional
  camera override, tracking request, rig validity, outside latch and event.
  For a saved graph with a `TargetLocation` VECTOR4, use e.g.
  `"vectorFrames":{"0":{"TargetLocation":[20,90,12,0]},"9":{"TargetLocation":[-60,80,40,0]}}`.
  These are zero-based steps, in the same world frame as the incoming
  pose. Set `bHeadTracking` through `variables` or `variableFrames` if
  it drives `lookAtTarget`. `machine.writes` includes `targetOutsideLimits`
  feedback. An out-of-limit event enters the next step's first pass.
  Use the camera fields on the modifier for a camera override. No scene
  target or camera is inferred. Vector inputs require a single graph.
* `machine.feet` records each [foot modifier](../../docs/behavior-engine.md#foot-support-queries)
  in generation order. Set `"footPlaneZ": 0` for an explicit horizontal
  plane in the world-from-identity frame. All filters hit this plane
  if their segments intersect it. This is separate from `contactZ` and
  the material trajectory. In C# pass `castFootRay` to `MachinePlayer`
  for other scene responses. Each sample contains the mapped delta, root
  offset, ankle limits, rays and responses, private world transform,
  aggregate error and per-leg feedback. `errorTranslation` and
  `groundRotation` report the modifier's raw output fields. `supportHistory`
  contains the world points saved for the next alignment. The next update raises an
  ungrounded event for each planted leg reporting a miss. Skipping
  generation retains this feedback. A snapshot never casts new rays.
  Narrow alignment reads the saved character forward and right axes
  (`footAxes` in C#). It assumes fresh lateral probe slots in the CLI;
  pass `footScratch` in C# to model temporary allocator reuse.
  Bind `verticalOffset`, `gains/<name>` (all twelve REAL fields),
  `raycastDistanceUp`, `raycastDistanceDown` and `legs:N/` followed by
  `footPlantedAnkleHeightMS`, `footRaisedAnkleHeightMS`, `maxAnkleHeightMS`,
  `minAnkleHeightMS` or `maxAnkleAngleDegrees`. `B0BA65` calls `B0D360`
  on first generation: ordinary probes and the plant solver retain that
  setup until deactivation. The planted report reads the live threshold.
  Bind outputs `errorOut`, `errorOutTranslation` (VECTOR4),
  `alignWithGroundRotation` (QUATERNION), `legs:N/verticalError`,
  `legs:N/hitSomething` and `legs:N/isPlantedMS`. The clone copies its
  starting quads from the saved modifier. Zero feedback preserves the
  previous translation, including W. Rotation resets to identity at
  generation before alignment. Output copies follow binding order, even
  when the vector and quaternion words index the same root quad.
  `inputTrack` shows track 11 at the instant this modifier ran.
* `machine.footWriters` lists the [control writers](../../docs/behavior-engine.md#foot-control-tracks)
  and their driver feedback. `machine.finalFootTrack` includes nested
  effects, blender arms and outer overrides. Use `controlData/gains/<name>` to bind
  REAL gains. The saved project uses cloned modifiers: writers with a
  binding set copy their gains but start with no feedback rows.
  Binding `errorOutTranslation` requires `"footCloneScratch":[0,0,0,0]`
  or another explicit four-component allocation value in machine or HLE
  replay. The C# `footCloneScratch` callback supplies it per clone.
  `B0A580` leaves +90 untouched, and `B27910` only updates leg records.
  The VECTOR4 output therefore differs from the scene driver's error.
  In-place execution uses the saved field.
  Supply optional scene-driver samples by zero-based step, for example
  `"footDriver":{"0":[{"groundPosition":[0,1,2,1],"verticalError":0.5,"hit":true,"planted":true}],"1":[]}`.
  An empty list clears feedback at update. A missing step models an absent
  driver: update retains the previous feedback until generation clears it.
* `machine.drives` reports [ragdoll controls](../../docs/behavior-engine.md#ragdoll-control-tracks)
  per surviving modifier generator, destination first, before transition
  blending. The CLI uses the ragdoll skeleton's bone count. In C# pass
  `ragdollBoneCount` to `MachinePlayer` or supply a `RagdollInput`.
  `rigid` and `powered` are expanded by bone. A null element has no
  assignment; a powered drive with zero force is still assigned.
  `keyframed` is a mask, not a pose. Saved `keyframeInfo` rows lose
  validity on activation; bindings that repopulate them aren't supported.
  For externally resolved live rows, call `RagdollControls.Generate`
  directly and read `Targets`. `ModifierTracks.Blend` accepts up to one
  child with a live target track alongside masks and foot gains.
  The same container restrictions
  as damping apply. These are commands, not simulated rigid-body motion.
* `machine.finalDrives` reports the result after the active blenders and
  transition stack. Check `fractions` separately from field values: a 25% powered
  track can still specify full force. `replacedSourcePose` describes the
  outermost effect. On a powered-only to rigid fade the source pose can
  come from character memory. The CLI uses a reference-initialized
  character with writeback off. To supply the current local animation
  transforms in C#, pass `characterPose` to `MachinePlayer.Step`.
* `machine.getUps` records the [get-up alignment](../../docs/behavior-engine.md#get-up-alignment)
  of each surviving wrapper. Supply `ragdoll` as for [pose matching](#pose-matching).
  `pending` is accumulated update time before generation. `initialAlignment`
  is the one-time transform before tilt; `world` is the result after tilt.
  The machine uses the child's world track from identity and Z-up, without
  feeding the last output into the next input. For external world tracks or
  temporary driver loss call `GetUp.Update` and `GetUp.Generate` directly.
* `machine.contacts` records [ragdoll contact listeners](../../docs/behavior-engine.md#ragdoll-contact-listeners)
  at update. Supply `contacts` by zero-based step, for example
  `"contacts": {"3": [{"a": 3, "b": -1, "distance": -0.1}]}`.
  Use ragdoll **bone** indices for `a` and `b`, or `-1` for the other
  object. The loader resolves `m_boneToRigidBodyMap`; in C# pass
  `ragdollBodyMap` to `MachinePlayer` and `contacts` to `Step`.
  Points reach the listeners registered before the first event pass and
  expire after the step. The output lists registered **body IDs**, the
  hit latch, the local event request and its suppression. Only cloned,
  fixed-enabled listeners with fixed indices and optional string payloads are supported.
  This assumes synchronous registration, not a live scene or physics pump.
* `machine.writes` shows graph BOOL writes from `bIsActive0` through
  `bIsActive4`, including initial activation on row zero. A later modifier
  can read the value immediately. An active non-inverted slot writes true
  after each update and false on deactivation. In a native two-branch test
  with both slots bound to the same word, the retirement step wrote
  **true, true, false**. The surviving branch restored true on the next
  update. Check writer lifetimes before using such a word for movement.
* `machine.expressions` records each statement in order. `resultBits` is
  the raw float as a signed 32-bit word, so the trace can represent NaN
  and infinities. For an assignment, `word` is the stored value **after**
  conversion and limits. Later statements see it immediately. `raised`
  is the graph-local event ID before suppression. For `Event if value`,
  the test is **positive**, not merely nonzero. Mode 0 sends once, 1
  whenever positive, 2 on a rising edge, and 3 every update after the
  first positive value, including that update. Activation clears the
  history. Use graph-local names. See [expression semantics](../../docs/behavior-engine.md#skyrim-expression-semantics).
* Sibling machines can share an enabled assignment-only expression or a
  fixed list of such expressions. `AF151C` retains the first update
  position and `AF1732` takes suppression from the last path. Assignments
  and RNG draws still happen once, even when that path is muted.
  `siblingAssignments` compares 96 cloned and in-place schedules over
  3,840 steps, 9,792 ordered writes and 3,264 RNG draws. The four Draugr
  stance probes reach the unequip request at frame 78 using the same
  `iStateDefaultModifierList` across the preceding change of machine.
* `BSModifyOnceModifier` accepts fixed, enabled assignment modifiers on
  entry, exit or both. Each private child is activated, updated once at
  zero seconds and deactivated. Row zero (`InitialExpressions`) includes
  initial assignments. A cut activates the destination before retiring
  the source; a fade delays the source's exit assignment until retirement.
  Run [jump-crossbow.json](cases/jump-crossbow.json) with state ID 4 and
  `initial: "JumpLand_MG"` to see `BlendJump = 0.8` on row zero and
  `JumpLandEnd` on row 2. The isolated host stays active, so its exit
  assignment (`BlendJump = 0.6`) does not run in that example.
* `machine.modifierEvents` records each event received by a state-local
  `hkbEventDrivenModifier`, including its active bit before and after the
  handler. A gate can surround the modifier or its whole list. Lists
  can contain multiple gates, including under another gate. A gate
  inside a fixed list can bind `enable` to a graph BOOL for update-only
  children. Their children write to the same wrapper output in list order.
  An unbound disabled gate does not listen. `native_modifiers.disabled_gates`
  checks this on outer and sibling gates, cloned and in place: 64 schedules,
  960 frames, 1,286 handler visits, 148 timer updates and 308 BOOL writes.
  A closed enabled gate listens for activation; an open one listens for
  deactivation. Equal IDs toggle. `-1` disables that direction. Reopening
  starts the timer at zero without restarting the underlying animation.
  A branch whose events are suppressed cannot receive the gate event.
* **A cloned list or gate samples `enable` on entry.** Changing the
  graph word afterward does not affect membership until re-entry.
  An enabled gate still responds to events. Bind the timer itself if it
  must keep reading the word. See the [native checks](#native-checks-skyrim-se-17104).

[equip-attachment.json](cases/equip-attachment.json) starts the stock
`meshes/actors/character/defaultmale.hkx` at `Default_Behavior` state 10.
`WeapEquipRoot` publishes `IsEquipping` on entry. `weaponDrawEDM`
opens in the second event pass of row 18 (`weaponDraw`, root 36,
child 15). `bAttached` still reads 0 on that row. Rows 19–30 write
0 and then 1 during each update. This checks the equip branch before
its exit to locomotion.

[equip-to-idle.json](cases/equip-to-idle.json) explicitly selects third
person and supplies RNG state 1. The original `WeapEquip_Out` cue takes
`Default_Behavior` into state 1 on row 44. `1HM_Readied_MSG` selects the
standing machine in `1hm_behavior.hkx`. The source retires on row 50.
`Weap_1HM_Idle_MSG` changes from `1HM_PickIdle` to `DW1HM1HMIdle` on
row 51 and back on row 63. The slot changes on rows 57 and 71 preserve
the current clock. Only the two actual machine entries consume RNG words,
yielding 1015568748 and 1586005467 respectively.

For a direct `BSiStateTaggingGenerator` on a machine state, Skyrim installs
a listener and replaces the generator with its default child (`C44D70`).
The tag adds no playback clock. The simulator preserves the saved wrapper
and exposes the live listener order through `VariableSpace.ActiveStateTags`.
`machine.machineWrites` records actual `iStateToSetAs` writes on state
entry and exit, even if the child never reactivates. The highest signed
priority wins. A tie inserts before the first equal binary-search midpoint,
so the most recent entry need not win. Only a change of winning value,
first entry or last exit writes the word. Last exit clears it to zero.
An unrelated write can therefore survive a lower-priority entry or exit.
This models the direct state rewrite, not arbitrary serialized listeners.

`BSIStateManagerModifier` uses a different listener. `BE534A` attaches
the template listener to each resolved state descriptor. At entry,
`BB2D00` looks for the manager's live clone. A child entering before
its enclosing manager is cloned does not seed the output. `BB2D60`
selects the first matching machine and state row using the newest
effect destination when present. Its value comes from the **previous**
input copy. The callback clears the skip-update bit, so the next update
refreshes the row inputs and publishes `iStateVar` once. Multiple entries
before update can replace that pending value. Activation and retirement
also publish; untouched updates do not overwrite external writes. See
`machine.machineWrites`. This path requires enabled, cloned managers
and INT32 variable bindings; the steady-state key walk is separate.

[equip-to-move.json](cases/equip-to-move.json) continues the third-person
handoff into `1hm_locomotion.hkx` and back. Supply both `Speed` and
`SpeedSampled`: the external sampler is outside this subtree. `moveStart`
enters `Melee_Direction_Behavior` and writes `iState = 6` on row 61.
The new direction is copied on row 73 and changes the active ladder on
row 74. `CyclicFreeze` holds forward-right at 0.125 on row 78. The cross
starts at age zero on row 81; backward clips contribute on row 82.
Row 84 shows why pose and movement weights are separate: two disjoint
ladders contribute about 0.5 each to the pose, but the movement visitor
passes the full incoming weight to each (total ≈2 before normalization).
The clone leaves on row 88. `moveStop` clears `iState` on row 101,
before the last walking clips retire on row 109. All 115 pre-step
requests resolve. These are replay inputs and requests, not measured
controller displacement or evidence of the scene's steering policy.

[unequip-to-equip.json](cases/unequip-to-equip.json) exercises the same
stock project starting in state 12 instead. `Weap_UnequipBlend` reads
`1HM_Unequip` once, with a private turn on the lower path. Row 4 takes
`weapChangeTransition` with a 0.35 s duration and seeks `1HM_Equip` to
0.17916666 s (fraction 0.125). Row 14 retires the source and its turn.
In this isolated replay the shared attachment list retains its original
gate membership: `weaponDraw` on row 15 reaches `weaponSheatheEDM`,
and `bAttached` stays zero. This is a simulator trace, not an observation
of weapon attachment in a running scene.

The [historical jump case](cases/jump-events.json) runs `JumpPhysics` at
30 Hz without external events. The clip raises `pcAir` on row 12; timers
select `Apex`, `Dropping` and `Bracing` on rows 18, 24 and 30. The
last alarm is set to 0.2 s and fires at 0.20000002 s. This isolates the
animation machine from the parent landing guard and the physical jump.

### Jump requests and controller velocity

The directional jump cases above test animation. The independent
[`CharacterJump`](../../src/HKSK/Simulation/CharacterJump.cs) API models
the controller boundary on 1.7.104. It assumes a valid controller and
world. Supply the actual response or movement request, not the name of
a selected clip.

* `FromAnimation` models `JumpBegin` → `JumpAnimEventHandler` (`7CF1E0`).
  The stock horse's `ForwardJumpBegin.hkx` and `JumpStart Sprint.hkx`
  trigger local event 100 `jumpBegin` at 0.467 and 0.333 seconds. Use
  the actor's effective scale, including NPC and race height. The image
  defaults for `fJumpHeightMin` and `fJumpSwimmingMult` are 64 and 2.
  Supply effective settings if overridden. Mount status bypasses both
  the interaction rejection and the swimming multiplier.
* `FromAction` models the direct request in `675110`. Supply the target
  resolved by `6D3890` and the action service's result. Getting on or off
  a mount blocks dispatch. Otherwise the player uses `7AE440` and NPCs
  use `78DB80`. A swimming player can still jump after failed dispatch.
  `bForceJumpingFromGraph:HAVOK` disables the direct store **after**
  dispatch. A rider redirected to another actor also skips it. A mount
  acting on itself takes the ordinary swimming multiplier on this route.
* `FromMovementMessage` models `6A9681` after the action result. The
  `MovementMessageJump` height at `+18` is already in game units. This
  route rejects mounts. `11C0A10` resolves a linked triangle edge to
  extra info type 2 (`LedgeDown`). After successful geometry checks,
  `11C0E26` uses `fLedgeJumpHeightBuffer:Pathfinding` (image default 16)
  to construct this message. Water changes also reach the geometry
  checks but do not by themselves create a jump message. This site
  does not establish automatic climbing over unmarked obstacles.
* All three routes call `10645E0`. `LaunchFromGround` tests the supplied
  `canJump` flag at the `10C862D` decision. When false the request
  remains pending only until the outer controller clears it at `106592E`.
  With vertical gravity, launch keeps horizontal
  velocity and replaces vertical velocity with `sqrt(2 |g| |h|)`.
  `JumpAirState` captures the instant **before** the first in-air update.
* Call `JumpAirState.Step` immediately on the same step, then for each
  subsequent air update. Supply measured controller position in Havok
  units and the support bit. `10C7EE3` uses normal gravity when Z sets a
  new peak; otherwise the default multiplier is 1.35, including equality
  at takeoff. `StepWithoutSupport` is a convenience for continued flight
  with zero acrobatics and no pending request.
* Support takes priority over a pending jump. Without support, another
  jump skips recovery once and is discarded. Otherwise, when the **old**
  fall time exceeds one second and `FallDistance` is strictly below 0.1
  **game units**, the controller saves its position at `+E0`, sets
  `+31E` and switches to ground. A zero peak makes the distance zero.
  Both ground transitions reset fall time and skip steering and gravity.
* For positive acrobatics, `CharacterMovement` supplies the forward
  vector, velocity modifier and surface velocity. `11033F0` corrects
  relative velocity in a local contact frame. The default gain is
  `fJumpMoveBase + acrobatics * fJumpMoveMult` (0 and 0.3); chase or
  ragdoll following selects 1. The InAir constructor sets the correction
  limit to 2,000. The original vertical speed is restored before gravity.

### Ground movement and support loss

[`CharacterMovement.StepGround`](../../src/HKSK/Simulation/CharacterMovement.cs)
models the `OnGround` update (`10C82D0`) with measured support, controller
velocity and contact normal. The normal used for movement and the downward
probe's hit normal are separate inputs. Only the latter is returned by
the caller's `cast(from, to)` callback.

* With no support, anchor or request, the default probe goes down one
  Havok unit from the controller position. A hit keeps ground movement
  active and scales gravity by four. A hit normal Z below the supplied
  threshold sets `AllowJumpNoContact`. A miss or disabled probe clears
  incoming vertical speed and runs `InAir` immediately. `Falling` includes
  that first air step. A missing callback is an error when a cast is due.
* The recovery anchor bypasses the cast. Moving more than 0.9144 Havok
  units in 3D or requesting a jump clears it **after** that decision.
  A pending jump also bypasses the cast independently of `CanJump`.
  The result distinguishes `JumpPending` and `Jumping`; pass the actual
  velocity read by the next `Jumping` update to `LaunchFromGround`.
* Ground movement uses a correction limit of 500, adds carried velocity
  according to the controller flags and adjusts upward velocity relative
  to the moving surface. `StepGround` assumes the default ground-state
  constructor, zero initial fall time, and no competing state requests.

These are velocity and state calculations. Graph replay does not infer
scene contacts, integrate positions, select actions or emit landing events.

### Controller dispatch with a fresh support query

[`ControllerState.Step`](../../src/HKSK/Simulation/ControllerState.cs)
combines these state handlers for the `10657FA`–`1065938` part of one
substep. Pass the current position and velocity, the movement inputs
and a `ControllerContact` from a fresh query. Carry `result.State` to the
next call. The native comparison supplies orientation and contact results,
allows the original state manager to call `OnGround`, `Jumping` or `InAir`,
and observes the request at the integration boundary.

* Without the jump flag, either potential support or a supported surface
  without the `+31C` veto suffices. Sliding alone does not.
* While the jump flag is set, support remains false for this check even
  if it clears the flag. Upward movement can retain the flag. With both
  contacts present, a sufficiently steep normal or a normal component
  above 0.05 of normalized velocity retains it.
* An accepted jump enters `Jumping`. Its next dispatch launches and runs
  `InAir`. A blocked jump is still visible at the integration callback
  in `JumpPendingAtIntegration`. `106592E` resets `wantState` to 11
  regardless; do not retry it automatically.

### Controller frame scheduling

[`ControllerFrame.Plan`](../../src/HKSK/Simulation/ControllerFrame.cs)
takes the **controller input** displacement in game units and yaw in
radians. The agent's `MovementRequest` is upstream of actor policy;
substituting it directly has not been verified. This path assumes a
valid world and ordinary
simulated ground, jumping or air states.

1. `Count` is zero at or below 0.0001 s. No integration occurs and an
   incoming request is not cleared. Otherwise the ordinary path uses
   at most two substeps, even for a 0.15 s frame. At 0.05 s or above,
   displacement length squared at least 10 permits splitting. `TryStep`
   bypasses this length test. `QuickSim`, near-zero motion (all components
   at most 0.05 in magnitude and all `+A0` components at most 0.001)
   and the fixed body path prevent splitting.
2. Splitting halves both the input interval and displacement, leaving
   velocity unchanged. The fixed path keeps the input fields intact
   but uses the image setting 0.016 s for `StepDelta`. `VelocityMod`
   uses `1 / StepDelta` before the Havok conversion. Only `ChaseBip`
   retains input Z in the tested modes.
3. Before each substep, read measured velocity again. Call
   `RefreshSupport` with the previous normal. On a skipped check pass
   the previous support bit as `cachedSupport` to `ControllerState.Step`.
   Use `InputVelocity`, `StepDelta` and a `CharacterMovement` with the
   planned `Forward`, `VelocityMod`, measured surface velocity and the
   frame's `ChaseBip` flag. Apply a new request only on the first substep.
   The integration callback can change the next measured velocity.

The [native fixture](native_jump.py) runs `1064D20` from entry to return
with supplied contact and integration callbacks. It observes 80 frames
that accept a ground jump on the first substep and launch on the second.
It measures the inputs to integration, not the resulting displacement.

### Controller yaw and phantom rotation

Use `Plan(ref modifier)` to carry a `ControllerYaw` across frames.
Skipped frames preserve both words. A displacement component above
0.05 in magnitude clears both before rotation, even on quick frames.
Otherwise `10660B0` adds the old rate times the lesser of remaining
time and frame interval, subtracts 0.05 from the rate and consumes the
whole interval. The timer may go negative. Its next inactive call
clears the rate. The fixed path uses the input interval here, before
selecting the 0.016 s integration clock.

On an executed frame call `ControllerRotation.Apply(ref phantom,
plan.Rotation, previousTilt, flags)` once before integration. The
quadruped and shape-Z flags enable the yaw store. `CanPitch` and
`CanRoll` also enable it and independently compose the saved angles
around local negative X then negative Y. `NoSim` enables both axes.
With none of these flags the old transform survives. Translation is
preserved. The controller's `Forward` still uses the yaw quaternion
alone. Update tilt **after** integration for the next frame.

The fixture executes the proxy setter down to `B65E30` with no attached
world. This verifies phantom orientation, not the actor skeleton or
world broadphase update.

### Proxy collision solver

[`ProxySimplex.Solve`](../../src/HKSK/Simulation/ProxySimplex.cs) runs the
plane solver called by both the proxy support check (`B9D767`) and the
proxy integrator (`B9EFFF`). Supply a start position, incident velocity,
duration, minimum advance, component limit on surface speeds and ordered
`ProxyPlane` constraints. Coordinates use Havok units and +Z up. Plane
distance is `dot(normal, position) + offset` at time zero. With
`Dynamic = 1`, sliding removes the component into the plane; smaller
values can transfer speed to the tangent.

`Elapsed` can be shorter than the duration. An advance past `minimumTime`
returns **before** resolving that impact, allowing the caller to update
the manifold. With `minimumTime = delta` the solver can instead resolve
multiple contacts. `Touched` records time spent on a constraint, not
just a candidate hit. Degenerate edges and corners can mark planes with
status 2 or 1. This computes motion against the supplied planes; the
proxy also performs scene casts and can change the manifold between calls.

### Proxy support from existing contacts

[`ProxyManifold.Check`](../../src/HKSK/Simulation/ProxyManifold.cs) takes
ordered `ProxyPoint` contacts on rigid bodies in layers 1 and 2. Supply
the current and previous controller modes, movement bit, `ChaseBip`
and a callback for the `1067E90` step decision on steep contacts. The
comparison executes `1098E90` with the actual `10976A0` listener and
the proxy's `BA04D0` extraction slot, a cached material and a supplied
manifold. It covers motion types 1, 4 and 5, with a Z-up character.

* `result.Contact` is the input to `ControllerState.Step`. In the
  tested path, walkable and accepted step contacts set `CanJump` only
  when the current mode matches the previous one. A rejected steep
  contact with normal Z at least 0.2 can still give potential support.
* Keep `Contact.Normal` separate from `SurfaceNormal`. The first
  accumulates candidates in listener order. The second uses the
  constraints touched by a 1/60 s downward solve, with normal Z above
  0.08. The solve temporarily removes plane velocities; the reported
  `SurfaceVelocity` averages the original contributing velocities.
* `Constraints` retains those velocities and the extra slope planes.
  These are support-query constraints. The integration callback can
  apply different adjustments.
* The optional `onSupport(index, notify)` runs in listener order. Pass
  the contact position to `QuadrupedTilt.Observe` when `notify` is true.
  With `checkSupport` (bit 16), walkable planes skip the notification;
  accepted steps still notify. A rejected steep plane can contribute
  support without notifying the orientation.
* Feed each support candidate to `ProxySurface.Observe` with its unkeyed
  material ID and an `isStairs` lookup. `1067D50` records the layer,
  body's linear velocity and stairs flag until the first nonzero ID
  locks the cache. Zero allows the next candidate to replace all three.
  This velocity differs from the solver's velocity at the contact.

### Integrating a proxy against multiple surfaces

[`ProxyIntegration.Step`](../../src/HKSK/Simulation/ProxyIntegration.cs)
starts at `1098C90` with the controller's output velocity and ends at
the phantom position store in `B65EB0`. The verified path uses fixed
or keyframed layer-1/2 surfaces and ordinary
grounded movement. Supply `canStep` for steep
contacts. `ProxyHalfSpace.Cast` provides an analytical test scene:
`Distance` is the clearance at `Origin`, with the shape radius already
accounted for. The comparison uses a proximity of 0.075 Havok units.
The same scene geometry is queried throughout a step. A moving surface
changes plane velocity and offset at the elapsed time.

The first cast uses `PreviousDisplacement` and collects nearby contacts.
A proposal differing by more than 0.001 on any axis gets a second cast.
For a new impact, `BA0AE0` backs off by the keep distance and consumes
only the accepted fraction of the solve time. The next iteration uses
the **full** proposal as its prediction and reloads the original
incident velocity. The proxy publishes the last solver velocity. Use
`result.Position - start` to measure proxy travel, not the prediction.
`quick` permits one iteration instead of ten and can leave time unused.
`Fast` is independent: squared velocity above 500 skips the accepted
step's constraint edits.

The single-surface overload starts with an empty manifold. For corners,
supply the proxy's `+B0` contact angle sensitivity and `ProxyCastHit`
records in collector order (verified through 65 start contacts and 65
swept hits, on up to four bodies). Pass `result.Advances[^1].Manifold` as `previous` on the next
frame, alongside `Position` and `PreviousDisplacement`.

* `B9F720` refreshes prior contacts in reverse order, matching by
  separation, normal and surface velocity rather than body identity.
  It adds the closest remaining start contacts at the original minimum
  separation, then considers the first swept hit. `Refreshed` records
  the contacts before solving; `Manifold` includes any new recast impact.
* `7E9810` partitions swept hits by fraction. For two equal fractions
  it swaps them. A stable sort can therefore change which wall stops
  the proxy first, even when both casts have identical lengths.
  `ProxyCollectorHistory.InspectSorted` receives both point capacities
  and the sorted sweep array before conversion to signed distances.
  With the exact-size allocator the eight inline points grow to 16,
  32, 64 and 128. Start capacity survives frame boundaries with the
  history instance; sweep capacity survives only within one integration.
  The dense fixture uses repeated offers with tagged positions. It does
  not establish support for 65 independent solver constraints.
* For rotating bodies, `ProxyPoint.SurfaceVelocity` is the linear
  velocity plus angular velocity crossed with the radius from the body
  center to the contact. Both matching and constraint extraction use it.
  `ProxyHalfSpace.CastSphere` provides separate closest and swept points
  for a sphere against a plane. The fixture varies angular velocity across
  scenes and keeps the supplied geometry and body motion fixed within
  each three-frame sequence.

The native fixture runs the collectors, manifold refresh, Bethesda
listener, repeated simplex solves and phantom position store. It supplies
phantom queries. The quadruped fixture also executes the step decision
and material lookup. World broadphase updates and dynamic body impulses
remain outside this path.

`ProxyLinearCast.Iterate` implements the cached agent's `CC1D30` loop.
Supply a closest-point function, the world's convergence threshold and
iteration budget, and the sweep collector's current fraction limit.
`ProxyClosestPoint.SphereBox` is the `C86A90` query for a sphere against
an oriented box. Each sample uses tolerance plus path length. The start
collector requires a distance **strictly below** the original tolerance.
The sweep collector may receive a different position and normal; use
`SweptPosition` and `SweptNormal` for that hit.

The instance path applies the final distance correction even on the
last iteration. Three zero-threshold cases produced slightly negative
fractions at the native collector. `Iterate` and `ProxyIntegration`
retain the signed value: `B9EB60` and `B9F220` multiply it by the
closing displacement to form a manifold distance. Only `BA0AE0` clamps
the accepted portion of a recast after subtracting the keep distance.
In `negativeCasts` all 32 such recasts kept the new contact without
moving the proxy or consuming solver time.
For dispatcher calls use `IterateStatic` (`CC2120`). Both routes use
the same input units and expanded tolerance. Static casts emit fraction
zero for an accepted initial gap within the threshold. During refinement
they publish the sampled fraction, before the next correction. If the
residual already meets the threshold, they skip the fraction-limit test.
In 969 of 20,480 calls the collector received a fraction above its limit.
The geometry fixtures use matching geometric and reported normals.

When they differ, set `ProxyClosestPoint.Normal` to the reported normal
and `UnweldedNormal` to the geometric one. Both routes use the geometric
normal to test closing motion. The initial and immediate contacts use
the geometric normal on the instance path and the reported one on the
static path. After a refinement sample `ProxyLinearCast.WeldNormal`
selects the reported normal. A missing intermediate sample cancels the
sweep but preserves a delivered start contact.

For zero iterations with a gap above threshold, the instance passes
the first estimated fraction; the static route passes the gap itself.
Neither samples another position. With welding enabled the native code
reads the untouched temporary normal; supply `ScratchNormal` explicitly
to replay this case. The boundary fixture supplies both normals to
the real closest collector; it does not generate triangle welding.

With a capsule against a box, use `ProxyClosestPoint.CapsuleBox` as the
static callback. `CC2B00` starts each query with fresh support IDs,
offsets the capsule core point by its radius and the remaining gap, then
converts through box space. Rounding can differ even on the first query
of a cast. The caching phantom calls `Iterate` with its persistent agent.

For capsule targets, construct `ProxyCapsule` with local endpoints and
radius, and supply absolute frames to the closest-point callback.
`moving.Closest(frame, target, targetFrame, range)` casts a capsule;
`target.Sphere(frame.Translation, radius, targetFrame, range)` casts a
sphere. The squared range comparison includes equality for capsule pairs
but excludes it for a sphere against a capsule. The `out` overloads expose
the segment projection even on a miss. For crossing shafts, the oriented
cross product can set the normal; coincident endpoints instead use a
perpendicular to the moving axis. Do not substitute a zero-length capsule
for a sphere.

For spherical movement, initialize the sweep with `SweepBounds.Sphere`
at half the world tolerance. Pass `q => broadphase.CastSphere(scene,
radius, settings.KeepDistance, q)` to `ProxyIntegration.Step`, then
call `broadphase.StoreSphere(scene, radius, settings.KeepDistance,
result.Position)`. Keep the same cache between frames. `solidCorners`
uses geometry for every movement contact, including recasts. Native
registration and cache membership drive agent creation and retirement.
The fixture supplies raw heap blocks, body velocities and the
steep step decision. The native box constructor (`B36FE0`) writes shape type
4; type 3 would take the triangle branch in `10DD570`.

For a capsule with fixed orientation, initialize with `SweepBounds.Capsule`
and use `q => broadphase.CastCapsule(scene, capsule, settings.KeepDistance,
frame, q)`. Each cast replaces the translation with `q.Start`. Set
`frame.Translation = result.Position` before calling
`broadphase.StoreCapsule(scene, capsule, settings.KeepDistance, frame)`.
`capsuleCorners` tests both movers against two to four oriented capsules,
retaining the phantom, manifold and previous proposal over three frames.
The targets have fixed transforms and supplied surface velocities.

Use one `ProxyCollectorHistory` per controller. Pass it as `history` to
`ProxyIntegration.Step` or set `ProxyScene.History` for quadrupeds. Use
stable root body IDs for `SurfaceId`. `1098C90` keeps the start collector
across integration calls, but destroys the temporary sweep collector.
Per-cast resets clear the point list, not the history. All predictions in
one integration contribute before `Finish()` runs once, even on a quick
step. Do not reconstruct history from the final manifold: their sets of
bodies differed in 311 of the 1,536 capsule corner frames.

For separate collector replay, `Add` saves the first point and both
original leaf keys per target body before checking solver eligibility.
Repeated contacts renew the body without replacing that point. Set
`ListenerFilter` to resolve the current target filter at finish time
(null if unavailable). `Notify` receives ordered enter and exit records
on layers 14 and 16. After delivery, stable compaction releases absent
bodies and retains capacity. These tests cover the calls to the listener,
not the game effects of its implementation.

`ProxyPointCollector` models the point array independently. Construct a
start collector and pass it to the sweep collector. Reset each array at
the start of its own cast. Pass the original `ProxyTriangle` and frame
to `Add` for ordinary type-3 contacts. `10941A0` rotates the normalized
face normal, then tests agreement with the supplied contact normal.
Negative scores reject the point. Only scores strictly above
`0.9999619126319885` mark a face. Other accepted triangle points are
oblique. `10DDAD0` runs even after a back-face rejection. It removes
non-face points behind earlier face planes by swapping in the tail.
Within one array the immediately preceding point is skipped; across
the linked arrays every start face participates. The fixture supplies
contact geometry; it does not exercise triangle welding or a mesh tree.

For an ordinary, non-extruded triangle use
`new CapsuleTriangleAgent(capsule, triangle, triangleFrame)`. Pass
`agent.Closest` to `ProxyLinearCast.Iterate` or `IterateStatic`. The
five cached values are local inverse lengths and double area. The four
planes use transformed vertices and the cached local scales. Rebuilding
those scales from the transformed edges changes boundary decisions.
`Query` exposes both endpoint plane tuples, contact slots and feature
IDs. An interior crossing chooses the shallowest escape, whereas a
shared outside half-plane uses one edge search. An edge can overwrite
the feature IDs even if it loses the distance test. The second slot
wins ties and the final tolerance test is strict. These comparisons
use unwelded geometry, including welding mode 6 in the cast fixture.

`agent.WeldedClosest` runs the triangle's own welding rule. Supply the
packed edge codes and mode 0, 4, 5 or 6. The default table uses the
`hkpWorldCinfo` constructor's two angles (`.524f`, `.698f`); imported
CRT sine and cosine are supplied by the harness. Mode 5 projects the
normal onto the allowed face direction and the edge, then normalizes
again. Modes 0 and 4 check the transformed capsule midpoint. A direct
query can suppress a rejected point. In iterative casts set `force`
to true: a rejection preserves the original point. A modified point
retains its original separation even when `TriangleWeldResult.Distance`
differs. Both normal slots sent to `B3B650` contain the same corrected
normal on this path. These tests use supplied edge codes, ordinary
triangles and the default world settings.

Use `CapsuleTriangleAgent.Cast` for a caching phantom. Unlike a bare
closest-point callback it tags the hit with `TriangleAgent`, so
`ProxyIntegration.Step` can apply the face test to each start and swept
point in delivery order. `B9F0D1` clears only the sweep array before
recasting a solver proposal. The linked start planes remain available,
even though this second cast collects no starts. Disconnecting just that
link in the native fixture changed nine published positions across four
worlds. `ProxyCollectorHistory.InspectCast` observes both arrays before
sorting and matching. Copy them inside the callback if needed later.

The standard dispatcher with the world extension (`104AB4E`, `104D647`)
uses 18 alternate types and 47 slots with optional hooks absent. The
`B66850` phantom reads `+2B0[32*A+B]` and calls the factory at
`+AB0 + 40*slot` with a null contact manager. Sphere-box uses slot 35,
sphere-capsule 31 and capsule-capsule 36. Capsule-box inherits convex
slot 27, so `C79A50` creates an `hkpGskBaseAgent`. `CapsuleBoxCache.Create`
computes its initial vertex IDs. A capsule support tie selects the second
endpoint (byte offset 16). The box takes all three sign bits, including
negative zero. The initial IDs alone do not determine a contact.

`CapsuleBoxSearch.Select` starts from the previous cache and the current
geometry. Each pass reduces the active vertices before asking for a new
support, alternating which shape gets the first attempt. Box improvement
is measured in box space. Preserve signed zero when reversing a face
normal: recomputing the cross after swapping vertices can select a
different corner. A failed reduction or a small separation requests
`C97D30` penetration resolution. `CapsuleBoxPass` traces transient
supports, reduced vertices, search axes and capsule suppression.

The penetration solver builds a difference polytope in capsule space.
An edge pair contributes just one initial vertex. `CC5600` grows a
tetrahedron; each expansion replaces the visible faces in reverse
completion order. Face storage order breaks distance ties. The closest
plane may project outside its triangle, so `CC8300` can walk to a
neighbor before the final reduction. `CapsuleBoxTrace` records the seed,
support calls, tetrahedra and projection attempts. A restart can shift
the working translation without shifting the original contact geometry.
Use the returned `PenetrationAxis` when calling `Publish` directly.

`CapsuleBoxFeatures.Publish` takes the selected vertices in solver
order. It reconstructs the local separation plane, the closest point on
the capsule axis for two edges, and the world-space contact. The native
penetration branch supplies its own axis. `Store` takes the *previous*
cache, keeps unused IDs and rotates the largest box ID to the front
without reversing a triangle. Publish before storing. Even a miss can
update the next query's cache. Of 2,048 four-query sequences, 210
returned different contacts at identical first and last transforms
when both queries hit. All 8,192 queries now run from geometry and the
preceding cache, including 828 penetration solves. `tetrahedra` separately
starts with a supplied point/triangle cache in each cyclic order. When
two faces have almost equal signed squared distances, `C98FD0` resolves
the choice geometrically. `CapsuleBoxPass.DroppedCorner` is the index
in the incoming box vertex list, or −1 on failure. `NearTie` distinguishes
the fallback even if the same face would have won by rank alone.

For iterative casts create one `CapsuleBoxAgent` per live pair and
pass `agent.Closest` to `ProxyLinearCast.Iterate`. Its `Cache` advances
on each closest-point query, including intermediate transforms and
misses. Both rounded surface overlap and core penetration are supported.
Degenerate projections, flat hulls and exhausted expansion or restart
limits are outside the verified path and can throw.

### Finding overlapping world volumes

[`AxisSweep<T>`](../../src/HKSK/Simulation/AxisSweep.cs) models the
marker-free `hkp3AxisSweep`. Supply the world bounds in Havok units and
the three `C10200` vectors (`SweepGrid` low offset, high offset, scale).
Use one persistent object per handle. `Add`, `Query` and `Remove` return
the other handles in native slot order, before collision filtering.
Removing a handle moves the last slot into the hole. Keep object
identities rather than indices across calls.

`Move` appends raw crossings to the two lists for the batch. Update
handles in the original order, sharing both lists. A translation can
cross a whole obstacle in one call: both lists can contain the same
pair. Do not treat each addition as a final overlap. Use `Query` for
the current set. `Endpoints` exposes min XYZ and max XYZ; even minima
and odd maxima make touching volumes overlap. Insertion first truncates
on the 31-bit grid. Motion instead uses float32 offsets and a 65536
bias on a 16-bit grid, so reinserting an object can change its keys.
This fixture supplies the bounds; it does not cook shapes or apply
world listeners to the raw crossing lists.

For discrete rigid bodies, `MoveBody` takes the six **current** keys
from `BodyRefit.Encode`. Unlike `Move`, it reduces the 31-bit keys
directly. `B6DE30` visits islands in forward order after the reverse
solver pass. Append crossings in body order and call `CancelPairs` once
per island. Dispatch removals before additions. The compressed sweep
expansion bytes do not enlarge these endpoints.

For continuous scheduling (`10D5600`), apply `BodyRefit.ExpandKeys`
to a **copy** of the current keys before `MoveBody`. `10D4790`
subtracts the three shifted low bytes and adds the three shifted high
bytes. Encoding the full-precision swept box instead loses the native
truncation. Keep the current keys for subsequent refits. With the same
capsule support fixture, the continuous run visited 10,319 agents vs
9,264 discrete and changed 157 of 480 published local-pose frames and
two Actor frames. These are ordinary contact agents under continuous
scheduling; predictive slot-10 geometry is a separate dispatch path.

`AxisSweep.UpdateContinuous` takes a batch and a getter for those
expanded keys. It cancels pairs once. If either list survives, it
dispatches removals, checks availability for `1024 * added.Count`
bytes (even zero), then dispatches additions only on success. A
negative answer leaves both the new endpoints and removals in place.
Check the world error flag separately: only that flag prevents the
immediate recollision at `10D7717`.

[`RigidAgents<T>`](../../src/HKSK/Simulation/RigidAgents.cs) consumes
those cancelled batches, one island at a time. Register stable body
handles with a shared island identity, filter word, collision quality,
local primitive and current-frame getter. The `continuousQualities`
switch belongs to the dispatcher quality table, independently of the
world scheduler. Each removal reaches the entity listener even when
there is no link. An addition must pass the ordered Skyrim filter and
then a nonzero pair quality to create an agent.

`Track(island)` and `Links(handle)` are separate dense lists. Removal
swaps each tail independently. `RigidAgent.First` and `Second` follow
the selected agent's orientation; the original first body determines
the owning track before any flip. Slot 1 constructs an ordinary child,
slot 10 initializes a two-vertex support cache and slot 12 initializes
an empty box manifold. These are initial states, not contact points.
This path observes merge requests without servicing them. `linkedIslands`
uses two dynamic rigs, supplied material manager tokens and no
narrowphase processing of the newly created agents.

Choose `RigidShape` for each primitive and `BodyQuality` for its
collidable. `RigidAgentRoute.PairQuality` returns a `CollisionClass`.
For example, `DebrisSimpleToi` (3) against `Fixed` (0) selects
`SimpleToi` (2), whereas `KeyframedReporting` (9) against the same
obstacle selects `FullToi` (3). The dispatcher slot, stream command
and delegated child are separate enums. The native comparison checks
all 100 matrix entries and the resulting route bytes.

For `AgentSlot.Gsk` (10) with capsule first and box second, use
[`RigidAgents.PredictCapsuleBox`](../../src/HKSK/Simulation/GskPrediction.cs)
on the persistent link before contact generation. `GskBody` takes
the swept center, scalar angular displacement, motion radius and
allowed penetration. `GskQuality` uses the pair class, its configured
level count and the quality keep distance, separately from the query
tolerance. A matching timestamp reuses the plane. A stale predictive
entry samples both `SweptBody.SampleCollision` transforms and updates
the feature cache. The midpoint interpolation differs from capture.
The result selects separation, retention, manifold work or a TOI search
followed by manifold work. This stage ends at dispatch; the predicted
distance is not an impact point.

Use [`CastCapsuleBox`](../../src/HKSK/Simulation/GskCast.cs) **instead**
of `PredictCapsuleBox` to run the search as well. Supply
`GskBody.FromMotion` for each swept body and set `GskQuality.MaxVelocity`
from the dispatcher configuration. The search advances conservatively,
limits angular travel using both capsule endpoints, then refines a
bracket with either the current simplex or a fresh support search.
`C02580` computes `(start - baseTime) + offset` before scaling by
inverse duration, which matters for short steps late in an epoch.
Keep the resulting agent plane separate from the refined contact normal.
`GskHit.Offer` writes the candidate to a bounded `ToiQueue` for unkeyed
materials. Supply the pair in link order with
`Simple` set for class 2. A hit can have zero speed. The end manifold
is a separate pass.

For a complete entry visit, `RigidAgents.ProcessCapsuleBox` combines
the cast, material discovery, endpoint manifold and queue publication.
Pass a `GskManager` with persistent listeners, unkeyed materials and
the manager's add, remove and process callbacks. `10D542D` processes
nonempty discrete output before `10D5449` copies any accepted TOI.
The return value indicates queue insertion, not the presence of points.

Keep the link, body motions, queue and `SimpleToi` across frame markers.
In `ContinuousPass.Resolve`, call `SimpleToi.Resolve` for class 2.
In `ContinuousPass.FinishDrain`, call `SimpleToi.FinishDrain` even if
the clock has not integrated a new step. Use `Queue.ResponseInterval`
and class 1 for the deferred capsule/box query. `ClockedCastCases` in
[NativeComparison.cs](NativeComparison.cs) shows the whole sequence,
including the solver interval and the compressed broadphase keys.

For classes 1–6 with a real contact manager, register a single moving
capsule (`Body` unset) and a fixed box with unkeyed materials. Add the
capsule to `RigidIslands` before dispatch. `SimplePriority` is the
dispatcher configuration word at +22 (3 for classes 2 and 3);
`HigherPriority` is +24 (4 for class 4) and `CriticalPriority` is
+26 (5 for classes 5 and 6). For each
visit, including the deferred recheck, pass `CapsuleBoxManager(link,
currentMotion, fast)` to `ProcessCapsuleBox`. This reads the latest
velocity and sweep center while retaining `link.Support.Manager`.
The first accepted point attaches the master and slave and charges the
island. `MasterSize()` gives the current entry size, distinct from the
peak allocation estimate. The fixture ends before the next positive solve.

`ProcessCapsuleBox` binds `RigidAgents.Continuous` on a predictive visit.
For manual offers, supply that same queue and set `ToiPair.Manager` to
`link.ManagerIdentity`. A filter teardown (`B7EFF0`) discards records by
manager identity before destroying the agent. `10D46D0` scans backwards,
swaps in the tail and sends no TOI removal notice. Matching endpoints
alone are insufficient. Ordinary broadphase removal (`B7B51C`) enters
`B7EF10` directly and skips this operation.

`crossingCasts` exercises that difference by forcing new sweeps before
draining the queue. `10D4790` refits the capsule, removes every link
through real endpoint crossings, and creates new links on return.
The second `10D5280` uses the new caches and managers. The final filter
removes only the new managers' records. This is a teardown stress test:
the deliberately retained records are inspected by slot, never resolved
through a destroyed manager. The sweeps are supplied, not a clock run.

`ContactListener.AddToi` runs before queue insertion, in reverse list
order within the world, first body and second body. The listeners share
`ToiDiscovery`: speed, geometry and property edits on `Contact` reach
the queue. Edits to `Time` are visible to later listeners but the queue
receives the original time. A later listener can clear `Reject`. Final
rejection sends `RemoveToi` and returns false from `Offer`. `Confirm`
is a separate callback during the subsequent horizon drain.

Call `UpdateCapsuleBox` after every prediction, including separated
exits. Pass the predicted path, tolerance, ordinary and four-vertex
creation distances, manager `add` and `remove`, and `retryInvalid`
for cache flag `0x80`. Return the manager's point ID from `add`, or
`65535` to reject it. Use the returned order for process callbacks:
the persistent `GskContacts` order puts the matched or new feature
first, whereas ordinary process output puts it last. On a full
manifold, `GskReduction.Replace` selects among five positions with a
separate depth test. Keeping the incoming feature replaces the old
output slot but puts the new feature first in storage. Removal precedes
the add callback: rejection leaves three points and compacts each
order separately. Call `ClearGskContacts` on link destruction.

For automatic class-1 capsule support against fixed boxes, register
both materials, the moving `Body` index and its `MotionRadius`
(motion +C0). Pass `GskDiscrete` to `RigidAgents.Process` with
`[step.Start, step.CollisionEnd]` and the three dispatcher values.
The shared manager handles ID reuse, process delay, constraint
attachment, solver requests and destruction. The next positive step
consumes these points. The continuous scheduler can run this discrete
pair class without creating TOIs.

`FinishCapsuleBox` is a shortcut for the first point on an empty
link dispatched to `Manifold` or `SearchThenManifold`. For a simple
impact on a fixed box, repeat prediction
with class 1 after the freeze, then use the recomputed point. In 484
of 494 impacts even the position differed from the queued candidate.

For **active islands**, [`RigidIslands<T>`](../../src/HKSK/Simulation/RigidIslands.cs)
services the separate operation-13 queue. Register the complete moving
body lists with `Add` in world slot order. Pass `world.Queue` as the
`merge` callback to `RigidAgents.Dispatch`. In the serial discrete path
`B6DF68` drains once after all broadphase batches, before `B6E01C`
traverses the resulting tracks. Supply `stillDynamicHere` if world
membership or motion type changed after queuing.

`B80560` sorts by the two current island slots in offer order, swapping
equal keys too. `B7FA50` pops from the end and rechecks ownership.
`B5EEF0` keeps the larger island (lower current slot on a tie), appends
the other bodies, combines solver counts and removes the retired island
by tail swap. A strictly larger result moves to slot zero. Reacquire
the active list and use `Owner(handle)` after each drain.
`C05AA0` fills a partial six-entry sector from the other track's tail,
then transfers its remaining sectors in order. Endpoint link indices
survive migration. The `islandMerges` comparison uses supplied type-2
entries, counted bodies, constraint headers and an exact-size heap.
It covers topology and accounting, not combining skeleton-local solvers,
sleeping islands, splitting or concurrent queue mutation.

For the serial pre-solve pass supply the island's current `IslandUsage`
and optional action identities in slot order. Set `flags32: 5` for
an active island requested to stay active. Repeated `RequestActive`
requests keep the old dirty slot. Retiring a dirty island leaves a hole
and appends the survivor if needed. Migration reserves space for the
entire source action array but only copies occupied slots.

`Prepare` runs the `B61B50` cleanup before returning the `B58080`
peak, total and largest island. Dirty keys are the unsigned entity IDs
of each island's **first body**. Equal keys can swap. Pop in reverse,
compact action holes stably and clear flags `+31 & 0x30`. On equal
budgets the last active slot wins. Run `DispatchActions` after a
successful memory check and before reverse-order solving. Both the
island and action loops run forward. The caller supplies action behavior.
Threaded budget overrides and callbacks changing the lists are
outside this comparison.

For isolated type-3 bodies, retain one `IslandMotion` per body.
Call `AfterSolve` with the minimum returned by integration and the
world's deactivation switch. A minimum above five can queue sleep.
`RequestActive` can cancel that request or wake a sleeping island.
Pass `IslandActivity` to the next `Prepare` with the step start and
selection **before** `PhysicsSelection.Next()`. `B869C0` checks each
body against its longer history (slow on ties) and can veto sleep.
`C02DC0` freezes the sweep at or after its base time, interpolating
through a polynomial quaternion midpoint. Waking restores neither
velocity nor the old count. `Inactive` has its own slot numbering.
These requests require external motion records and no pending merges.
`agentWake` also covers type-2 tracks against fixed partners. `B7F270`
visits each entry in order after resetting body counters and before the
wake notification. `RigidAgents.Warped` receives the old sleep time
and new step start. For slot 10 supply `SetSeparatingTime` when
importing a previously updated cache. `C07189` changes an exact match
to the new time, otherwise it invalidates the timestamp with −1.
Slot 12 has no callback. Ordinary sphere and capsule children use an
empty `+50` virtual. This comparison supplies the entries and timestamps;
it does not run the slot-10 narrowphase.

`AdvanceFree` combines preparation, selection, reverse-order free
integration and `AfterSolve` for these bodies without actions or
constraints. Keep the same `PhysicsSelection` for the whole world.
Call it on every positive `PhysicsClock` interval, including those
with no active islands. Zero-only frames retain pending requests.

For a continuous world with solver admission, use `RebaseFree` in
`ContinuousPass.Rebase`, `Prepare(activity: ...)` in `Memory.Prepare`,
and `IntegrateFree` in `Integrate`. Pass the current selection and
step start to `IslandActivity` and return `budget.PeakBytes`. A refused
attempt keeps the updated active list and sweep bases but does not
advance selection or solve bodies. Run `Prepare` again on each retry.

For these free islands, set `MinimumIslandSize` from world `+124`
when `+148` is enabled. `B62160` searches active slots backwards
on wake or cancellation of a pending sleep. The combined size must
be **strictly below** the threshold. On wake the search allows for one
extra body and three constraints. Each merge can change the survivor;
resolve `Owner` again before issuing further requests.

For operation 13 between free islands, drain before offering activity
requests and pass `activity` to `Drain` if an endpoint sleeps. `B5EEF0`
chooses the survivor before any wake. A mixed pair wakes the sleeping
endpoint immediately without a consolidation search, even if it is
about to be retired. Two sleeping islands stay inactive. The comparison
uses explicit queue offers between frames, without collision agents.

`RigidIslands.Add` takes `IslandMaintenance` (+31) and `IslandActivityFlags`
(+32). Use `IslandActivityFlags.Awake` for an active island with activity
requested. `Active` alone describes list membership. `ActiveRequested`
can change before `Sleeping` changes. Each field occupies two bits;
`Flags31` and `Flags32` expose the packed bytes for trace comparison.

Run `RigidIslands.SplitActive` before `Prepare` on each positive step
when replaying `hkpDefaultWorldMaintenanceMgr` (`B6CE71` → `B80A80`).
Pass world `+148`, ordered `IslandMaster` entries and stable action
entity queries with at least one moving body per action. `B60870`
scans the original active slots backwards, visiting flagged islands.
`B7BE60` joins dynamic endpoints of agent links even without contact
points, then checks master constraints and finally actions. It stops
when all bodies connect. Fixed bodies cannot bridge components.

At zero minimum size the first largest component retains the old
island. `C12AA0` swaps that component with the first; body order within
each component is stable. If fewer than one eighth of the bodies leave,
`B603D9` moves only departing entries and swaps tails into their slots.
Otherwise `B60562` rebuilds all tracks in traversal order. Reacquire
owners, slots and tracks after this call. `islandSplits` supplies
type-2 agent links, action responses and master headers; it excludes
time rebasing, grouped components and live skeletal solvers.

`splitActivity` continues from the actual pending `B6095B` requests
through preparation, wake and a repeated active request. Pass the same
motion records and entity IDs to `Prepare` across all three passes.
New children enter with flags `17` (decimal). Bit 4 survives sleep
(`16`), veto or wake (`21`). A matching active request clears it
before the consolidation search (`5`); cancelling a pending sleep
also takes that search. `B7F270` visits the redistributed agents.

`splitGrouping` covers grouping for supplied topology. Set
`MinimumIslandSize` from world `+124`. When world `+155` is enabled,
pass `activity` to `SplitActive` with the selection **before** the
world advances. A matching two-bit selector reads the previous count
from bits 7–13. A component qualifies if any body has both counts at
most five. With island `+31 & 12` set and deactivation enabled, Havok
puts every qualifying component in group zero. Otherwise the greedy
scan charges `max(1, masterCount)` per body. It continues only while
`cost + 10 < minimum` and accepts a candidate only if the total remains
strictly below the minimum. The largest group exchange uses actual
body counts. If regrouping leaves just one group, no tracks move.

`splitConsolidation` follows separation through three preparations
with minima 4–11. Supply the live constraint counts, action lists,
stable entity IDs and internal or fixed agent links. `B62160` uses
the larger of body and constraint counts for an existing candidate.
Reacquire owners after each preparation: even a child still waiting
in the dirty list can be absorbed. This comparison uses supplied
masters. For live skeletal solvers see `groupedRigs` below.

`joinedIslands` extends this path through two live graph drivers.
Register each `JointRagdoll` as its own key, in skeleton
order, with common solver settings, type-3 bodies and ordinary unkeyed
capsules. `joinedMixed` also enables spheres with per-body materials.
Only cross-rig pairs are enabled. The manager is created
before the drain; the patch acquires its final body indices afterwards.
Reacquire `Active[i].Key` for `Process` and for the next positive
`Advance`. The combined solver keeps both roots, shares the original
motors and joint runtime, and writes the results back into each rig.
Keep calling `Apply` and `Snapshot` on the **original** rigs.
Supply initial skeletal accounting in `Usage` before dispatch. Automatic
managers update the owner's schema, results, scratch and constraint counts
on attachment, point changes and detachment. The maximum schema size
survives removal. A merge combines both sets of counters and redirects
subsequent updates to the survivor. Removing a dynamic pair marks the
island for a split even if the agent never generated a point.
The comparison supplies an unlocked
world at discrete collision entry, observes placement refresh requests
separately, and keeps the merged island even after complete separation.

`warmIslands` starts with internal collisions enabled and one eligible
cross-rig pair. Its first overlap occurs after two to five independent
steps. At the drain, contacts from both rigs retain their managers,
feature IDs, friction and point histories. Both indices of each absorbed
pair move by the original survivor body count, even for an agent without
a current contact. Read `Patches` and `Masters` from the combined solver
afterwards. This covers automatic dynamic contacts, not pre-bound support
patches, fixed partners during migration or a third skeleton.

For deactivation with a live bridge, keep each rig and one of its
original handles. Use `ApplyDrive(Owner(handle), rig, drive, selection)`
and `AdvanceJoints`. After dispatching all active batches with `Queue`,
call `DrainJoints(step, selection)` using the already advanced selection.
`B5EF92` wakes a sleeping partner before transferring the track. The
survivor inherits the union of **pre-wake** activation requests.
Reacquire owners before processing contacts. A sleeping combined island
still receives both drivers' writes; the next solver reads each rig's
latest motions and publishes its own results back to both. The comparisons
use two four-body skeletons, a single eligible bridge and no maintenance
split or external wake requests.

`separateIslands` enables default maintenance on the same pair of rigs.
Supply `JointSettings.MasterSize` from each joint entry and pass no
external master list to `SplitActive(true)`. The solver derives the
contact sizes from live manifolds. When the last inter-rig link goes
away, the next positive step can restore both original solver keys.
Use the current keys immediately, before the budget check and solve.
Another broadphase crossing can rejoin them in that same step.
The comparison supplies a per-joint breakdown of the original scratch
budget and tests intact skeletons, zero grouping threshold and no actions.
Across 480 frames, enabling maintenance changed solver grouping but
preserved every solved velocity, published local, world and transform
event from `warmIslands`.

`sleepingSeparate` combines both paths. Run `SplitJoints(selection)` after
the graph drives and before `AdvanceJoints` on each positive step.
Use the first body of each current island to identify its leading
driver, including for a sleeping group. After the first rig sleeps,
the second rig can absorb it and occupy solver indices 0–3. During
the next separation the second rig may therefore retain the old
island. Keep graph and solver indices distinct in both directions.

`groupedRigs` supplies a positive `MinimumIslandSize` on the same pair.
Run `SplitJoints` with the pre-step selection and `AdvanceJoints` with
deactivation enabled. A cancellation or a wake can merge the rigs
during preparation, before the solve. Read the resulting solver and
its contact lists in the solve callback. `DrainJoints` still handles
later collision-driven joins. These fixtures use two intact rigs with
common solver settings, automatic dynamic contacts and no actions.

For articulated worlds with solver admission, run `ApplyDrive` on every
`Before`, including status-1 retries. Run any split maintenance after the
drives on positive integration attempts. Use `RebaseJoints` in `Rebase`,
return `PrepareJoints(...).PeakBytes` from `Memory.Prepare`, and call
`IntegrateJoints` in `Integrate`. Reacquire active owners for `Collide`.
Sleeping rigs keep their agents and manager histories, but only active
tracks contribute queries. Publish to the scene after the marker loop.
`pressureRigs` verifies this with fixed supports and discrete-quality
capsule agents inside a continuous world.

For these capsule worlds, call `RigidIslands.RefreshFixed(sweep)` from
`ContinuousPass.Refresh` after restoring the memory service. `B57A30`
visits active then sleeping islands in slot order. `B56FD0` queries the
**published** bounds, cancels existing pairs, refreshes retained children
and dispatches the remaining offers through the filter. Keep managers
and warm points on retained pairs. A failed `10D4790` can leave one
island's endpoints current and another's stale. On status 2 repeat the
drives and collision with the original keys, skipping preparation and
integration. `retryRigs` supplies an unlocked refresh, unchanged filters
and no phantoms or pending operations. It sets the failure flag alongside
the allocator refusal; a refusal alone only skips the addition batch.

If filters changed during recovery, pass `routes` to `RefreshFixed`.
Supply every moving capsule's current filter word and quality (1 or 2)
before the first query. Fixed supports have quality 0. `B5744A` directly
destroys links rejected by the filter or by zero pair quality. It marks
the island for splitting and rechecks the swapped link at the same slot.
Destruction reaches the lifetime observer without a broadphase removal
notice. A later refresh can rediscover the support from published bounds.

`sphereDiscovery` continues through the contact manager factory and
discrete narrowphase. For this path, put an empty manager-backed
`RagdollPatch` in the `JointRagdoll` for each potential support pair.
Register the moving sphere with that island and the obstacle with
`Fixed = true`. Call `BindSupport(moving, obstacle, patch)` before
the first overlap. Use ordinary quality 1 for the pair and unkeyed
materials. The verified configuration has one root sphere and one
fixed sphere, oriented box or capsule per rig.

After **all** `Dispatch` calls, call `Process(island, tolerance, fast)`
in forward island order, once per positive step. Use the full collision
tolerance here and half for bounds. `fast` selects input byte `+89`;
body listeners can still prevent fast initialization. Read current geometry from `patch.Manager`;
`patch.History` describes the preceding solve. The new contact enters
the **next positive solve**, possibly within the same animation frame.
An agent can survive a miss. Only nonempty outputs advance its process
countdown, which reloads the smaller `ProcessDelay` of the two bodies.
The full-manifold request (8) and new-point initialization (1) are
independent. Destroying the agent removes any remaining point, and
re-entry starts with fresh manifold state.

The native fixture reserves one master entry on the root and one
slave pointer on the obstacle. `B7BD50` → `B5E900` → `B82800` inserts
the constraint on first contact. `B7BD90` ORs requests into the entry.
`B7BD70` → `B5E940` → `B82CC0` removes it on separation. The fixture
checks the links, active counts and solver storage against the three
skeletal joints alone; storage growth and island merges are separate paths.

For automatic attachment (`supportCluster`), start the `JointRagdoll`
without root patches. Set `Body = 0` on the moving sphere, `Fixed = true`
and `EntityId` on each obstacle, and supply `Material` on both sides.
Omit `BindSupport`. The dispatcher creates a manager for each eligible
agent. Its patch joins `JointRagdoll.Patches` on the first hit and leaves
on separation. Read the span again after `Dispatch` and `Process`.
The verified ordinary constraints have priority 1 and constraint UID
`0xffffffff`. The remaining sort key is the obstacle's unsigned entity
ID. Equal IDs retain **attachment** order, even after the dense agent
track has swapped entries. Removal shifts later constraints down.

`articulatedSupport` extends automatic attachment to every moving
sphere in a parent-first rig. Set `Body` to its skeleton index and
provide `JointSettings.ConstraintId` and `ParentEntityId` for the
joint owned by each child. `JointRagdoll.Masters` lists both joints
and contacts in body order before priority deferral. On equal priority,
the unsigned constraint ID precedes the opposite entity ID in the
comparison. `RigidAgents.Constraints(obstacle)` is the independent
reverse list: removal swaps in its last element and repairs that
agent's `ConstraintIndex`. The fixture reserves both list capacities.

Supply `RigidCollidable.Reserved` in **entries**, excluding the native
ownership flags. `IncludeJointSlaves` seeds the reverse list with the
parent's existing child joints in skeleton order. `JointSlaves(handle)`
exposes this prefix; `Constraints(handle)` exposes the following contacts.
`ConstraintIndex` includes the prefix. For the exact-size allocator,
`RigidAgents.Growth` reports master relocation before slave relocation,
and `Capacity(handle)` retains the new capacities after separation.
`B83390` doubles the full 64-byte entry array (one slot if empty);
`B82C75` grows the opposite array of eight-byte pointers independently.
After a master relocation `B82AD0` repairs **all** backpointers,
including joints preceding the new entry. Runtime storage for new
non-contact constraints and allocator failure are outside this comparison.

For an ordinary moving capsule against a fixed capsule, use the same
automatic path. `ProxyCapsule.Contacts` produces three nullable slots:
the closest segment pair, then the two ends after aligning the axes.
`C94190` only considers end features for sufficiently parallel segments.
The first normal uses division by length except near coincidence; the
ends use a refined reciprocal square root or inherit the first normal.
`C84B20` tests each separation strictly against the full tolerance.
Preserve holes in `RigidAgent.FeatureIds`. Each live ID indexes
`ContactManifold.Slots`, which resolves the current dense point index.
One feature can release an ID before another adds a point in the same
pass. The patch detaches only on loss of the last point.

For automatic sphere and capsule contacts inside a `JointRagdoll`, register both
bodies with that island and distinct `Body` indices. Supply each
`EntityId`, material, filter and current transform. `B828AE` chooses
the first body as master when both move. The second body supplies the
reverse list and the sort key, even when its skeleton index is lower.
`internalContacts` uses contact-only reverse lists, supplied joint
masters and reserved capacities. Both rigs run in one world with
separate collision layers; no island merge is needed.
`mixedContacts` also exercises sphere/sphere and sphere/capsule. The
dispatcher selects the island before orienting the agent. `B7EE69`
puts the sphere first for mixed shapes **before** creating the manager.
Use that order for the materials, listeners, contact normal, master
and reverse links. Each endpoint contributes its own `ProcessDelay`.

For automatic support, `RigidAgents.Listeners` supplies `ContactListeners`
at manager creation. Register a `ContactListener` per native list entry.
`Edit` handles add and remove; rejection leaves a vacant feature and
rolls back the attachment if the manager is empty. When the countdown
expires, `Process` receives accepted outputs in **feature order**. Edit
`ContactOutput.Hit` for the pending geometry and `Properties` for the
live material. `Properties.Geometry` still contains the preceding hit
on a retained point. `B7D9C8` copies the pending geometry only after
the world and both bodies have finished processing it.

`ContactListener.Respond` runs during the next notified solve. For a
fresh point `ContactResponse.SetSpeed` edits the separating velocity
seen by subsequent listeners and the impact test. A retained point
in a full-manifold callback has no speed storage. `Point.Geometry`
and `Point.Restitution` edits persist on the manager. The isolated
`ContactObservers` hook records the incoming state before these edits.

For continuous collision outputs keep one `ToiQueue` per world.
`Add` copies the position, normal, time, speed and 60 property bytes
from the agent's output. Supply `ToiPair` in agent order, using stable
handles, unsigned entity IDs and the dispatcher's simple-handling flag.
Pass `queue.Rebase` to `RigidIslands.Rebased`. `Advance` takes the
snapped horizon, discrete time, fixed delta, world `+15C` and an
accepted-event handler. An event **at** the horizon remains pending.
Earlier events are selected by time, first UID, second UID and current
array order. Removal swaps in the tail before another search.

`ContactListener.Confirm` edits the shared `ToiResponse` before the
decision. A leading ignore atom or flag 8 after all observers rejects
the event. The handler sees the shortened interval from impact to
discrete time, plus the original delta. `toiQueues` supplies both
response handlers and collision outputs. This verifies queue dispatch
independently of continuous geometry and impact response.

`ContactImpact.SolveToi` implements the manager's accepted-event
response (`B7DCF0`) for finite event speeds with a type-3 motion and
a type-3, keyframed or fixed partner, in either order, without modifiers.
Pass the edited event and rotation. Inertia uses the current orientation
but contact arms use the swept centers at impact. Sliding includes
rotation gain on the remaining tangent speed. Apply the returned world
velocities. `FirstSpeed` and `SecondSpeed` each combine one original
sweep with the opposite updated velocity. `Selected` gives the bodies
to revisit; a breach requests a type-2 report instead.
`Skipped` means the actual normal speed was strictly above the supplied
speed and the latter was at least `0.1`. The manager still evaluates
both mixed speeds. Equal speeds and zero-speed events still solve.

`SimpleToi<T>.Advance` runs the simple path for a quality-3 box motion
against a fixed quality-0 obstacle. Share the queue and `RigidAgents<T>`
with the world; pass the initial UID table capacity (power of two, at
least eight) and keep the instance across steps. This path freezes the
sweep **without clearing the new velocities**, even after an impulse
breach. It invalidates links in endpoint order, cancels pending contacts
in reverse and sends `RemoveToi` for the handled contact last. Source
2 is the world, followed by 0 and 1 for the two bodies.

The supplied `recheck` implements `C05D80` for slot 10/12 links. On
`true`, process the continuous pair immediately and use `Queue.Add`
for a replacement event. On `false`, process the discrete result after
the horizon drain. This latter pass follows the retained UID table's
slot order and visits a shared agent once. `ReferenceChanged` observes
body retention and release. The fixture supplies narrowphase outputs;
full-response TOIs and live geometry generation are separate paths.

For an unconstrained **full** response, pass `FullToi<T>.ResolveFree`
to `ToiQueue.AdvanceUntil`. Supply `ToiWorkspace.Default(requested,
offset)` with the requested byte count and the low four address bits
of the returned allocation. The release service uses the allocator's
actual size. `ToiStep` keeps the remaining interval separate from the
fixed delta used for solver coefficients.

`10D7A70` samples moving endpoint orientations at impact **before**
calling the manager. Without a breach it prepares both accumulators,
shortens only the selected sweeps (`C02BD0`) and integrates those
bodies over the remaining time. Deactivation counters do not advance.
An unselected partner recovers its end transform but can retain a
different velocity. A breach restores both moving transforms and skips
reintegration. The handled contact's removal precedes a single reverse
scan for all affected bodies. Release comes before bounds and immediate
recollision. Return false from bounds to interrupt with status 3.
The fixture uses moving type 3 against types 3/4/5, empty agent and
constraint lists, real sphere refits and a persistent 12-handle
broadphase. Pair callbacks and memory availability are supplied.

`ReferenceChanged` observes forward retention after cancellation.
After `Release`, `InWorld` tests the selected bodies backwards. A
detached body is dropped immediately by tail swap. Only survivors
enter the bounds batch; their references are released in forward order
even on status 3. If all bodies left the world, the batch is skipped.

For a single predictive capsule/box link (class 3–6), also supply
`FullToi.ImpactQuery`. `10D8C84` runs this visit on the sampled pose
and damped velocities, before shortening the sweep. Pass class 7
and the zero-length impact interval to `ProcessCapsuleBox`. Return
whether a constraint was attached; `ResolveFree` requires none.
Invalidate the plane on the selected body, keeping its simplex.
After refit and bounds, run the link again at its original quality
with `Queue.ResponseInterval`. A replacement impact can be selected
in the **same drain**. The full-cast fixture rejects discrete points
at the manager to isolate these two visits.

For classes 3–6 **with** a contact constraint, use `ResolveSupport`
with `link.Support` and the response threshold (input +80 → +70).
Set `Microsteps` from the world solver. Keep refreshing the manager
with the current motion before every query. The class-7 query can
remove, retain or add points. `B89EE3` processes fresh points even
when both master request bits are clear. `ContactResponse.IsToi`
distinguishes this callback from the ordinary discrete solve.

Restitution uses fixed delta. `C24634` limits recovery by the remaining
duration, while `C24F5F` scales the friction budget by the reciprocal
microstep count. With default resources, the newly compiled stream
runs once and then three more times with the same scratch. `AfterPass`
exposes rows, velocities and impulses. The manager keeps compiler
edits to history; the solver does not export the iteration impulses.
This path covers one type-3 capsule, fixed boxes with a common priority 3–5,
uncapped normal and friction rows, and storage for the initial bodies.

For priority 5 pass `ToiCritical` with the smaller allowed penetration
and the level count at dispatcher configuration +1C. `1106E90` keeps
only closing velocities. `10D8A10` chooses the first largest projected
distance strictly above `allowed * (.6f / (levels - 1))` over the
remaining interval. A violation retries the third stream up to four
times with the existing impulses. `AfterCheck` sees each test, including
the final reporting scan on exhaustion. `Unresolved` receives the patch
and point index before the default resource manager continues.

`ResolveSupport` reads `Resources` for the minimum priority, body,
selection and constraint limits, full sweeps and critical retries.
`10D966D` filters the impact query by agent class; `10D8D9F` filters
the constraint independently by priority. With minimum 6 a class-6
agent can refresh its points without solving the priority-5 constraint.
Use `ToiWorkspace.Partition` for custom schema weights. `B8A6F0` needs
four spare bytes per stream plus four bytes per scratch slot.

On exhaustion the default manager continues without compiling the new
constraint. `FreezeOnFailure` can instead request decision 2, also
available after an unresolved critical report. `10D94D0` shortens the
sweep and holds that pose for the remaining duration. The body keeps
its damped velocities and the shortened angular delta. The agent is
invalidated but there is no refit or immediate recollision.

For multi-body traversal use one `ToiFrontier` per impact. `Flags` uses
`ToiBodyState`: a rejected selection can return as `Selected | Marked`.
Provide
distinct unsigned entity IDs, the prepared moving endpoints and stable
slot indices. `Gather` samples previously unseen neighbors, delivers
agent indices to the impact query, then walks masters and slaves. Only
each new slave suffix is sorted. Use the returned wave for accumulator
preparation and compilation; `Order` is the separately partitioned
list for expansion tests. Preserve master storage order for ties.

After solving the new rows, call `Expand` with body-indexed velocities
and motions. Pending dynamic bodies contribute sweep displacement and
angular delta times inverse duration, without an angular basis change.
Socket rows test either sign; normal rows test only closing motion.
Repeat with the selected slots until empty. `Reload` reads the remaining
candidates' world velocities and saved axes before critical checks.
This models traversal with supplied narrowphase and linear rows.
`ResolveSupport` handles live fixed boxes separately.

`ToiStreams` runs the three priority streams for a shared `SolverIsland`.
Append one constraint at a time in compilation order, using socket rows
5/6 or contact rows 17/19/21 and optional friction 23/24. Pass the
master's scratch count to `Append` when it includes reserved slots.
`Solve(true)` starts at each stream's
previous end. `Solve(false)` rewinds all three. Every nonempty visit
starts at **scratch slot zero**, even when the schema cursor starts
partway through the stream. Only newly allocated scratch is cleared.
Use `FinishCritical` after the full sweeps. It reloads pending velocities
before each priority-5 check, retries only the third stream, then collects
all residual violations in partition order. A socket violation has no
contact point. The caller supplies compiled rows and the member-to-slot
mapping, and schedules expansion and full sweeps.

`FullToi.ResolveSockets` integrates that loop for type-3 bodies connected
by method-1 ball sockets. Pass a `ToiSocketIsland` with the two ordered
impact endpoints first, other members in stable slots and constraints in
master storage order. Pivots are local to the bodies. Atom 3 combines the
Z product with translation before adding X and Y; using a full atom-2
transform instead changes the compiled Jacobians. Use decoded socket
factors, dispatcher factors by priority and the smaller allowed penetration
of each pair. The call requires enough workspace for the initial
accumulators and no additional collision agents.
`ToiImpact.Selected` records the initial choice. `Selected` on the island
observes each wave, including newly affected bodies after a full sweep.
The refit batch contains all selected members in wave order. Unselected
candidates recover their sweep endpoints and solved velocities.

For an already attached contact between those two moving endpoints,
set `ToiSocketIsland.Contact` to a `ToiMovingContact`. Its `RagdollPatch`
uses body 0 and partner 1. Put it last in its owner's master list.
Supply one to three enabled, uncapped points without rolling friction.
Fresh confirmations, restitution and history updates use the same
`CompileToi` path as the fixed support. `AfterStream` exposes the
shared scalar scratch: a friction block uses three consecutive slots
for U, V and fraction, or four for U, V, spin and fraction. A later
stream can reinterpret those slots as individual normal impulses.

`Resources` and `FreezeOnFailure` apply at every wave. The storage
check adds each new master estimate to the actual compiled byte cursor.
Refusal restores the old partition cursor but preserves entry swaps.
Unless the resource service requests a hold, later sweeps can retry the
same candidates. If no wave succeeds, including with zero full sweeps,
the original selection is reintegrated. Otherwise a rejected candidate
in state 8 retains the sampled pose and receives accumulator velocities.
An island hold shortens every sweep. Invalidation visits prior selections
first, then the remaining members in island order. Queue cancellation
still covers the whole island even though the refit batch is empty.

Use `ToiQueue.TryAdd` for the native bounded queue. False means warning
`F0323454`: the new offer is dropped, even if it is earlier than the
stored events. `Add` is the strict variant. `AdvanceUntil` accepts a
response handler returning false for an interrupted simulation. Status
3 preserves the impact time and counts that response. Before resuming,
call `Retry` with the discrete endpoint, world filter refresh and
collision callback. Old events receive removal notices in reverse,
with the old count visible throughout. Another failure retains the
partial queue for the next retry. `ToiInterval.Visit` processes active
bounds, runs the post-bounds drain and reacquires the active list
before traversing each island's type-2 and type-1 tracks.

For a live queue call `PhysicsClock.AdvanceContinuous(interval,
fixedStep, pass)` **instead of** precomputing the substeps. Keep one
`ContinuousPass.Queue` synchronized with the clock. The initial drain
can resolve pending impacts with the previous fixed delta before any
`Before` call. Supply integration, collision records, impact
responses, and refresh. Rebase active bodies and links in `Rebase`;
the clock shifts the queue immediately afterwards. Run the scene
listener's `After` once on return.

Set `Memory` to a `SolverMemory` to check the solver pool. `Prepare`
runs after maintenance, including any origin shift. Return the largest
active island's `PeakBytes` after dirty cleanup. Without a watchdog,
refusal sets status 1. The next `Before` repeats preparation, using the
already shifted clock. `Integrate` runs only on admission, with the old
status still visible. `CollisionComplete` stays set until it returns.

An optional `WorldWatchdog` checks general memory before each positive
outer step, including retries. With automatic splitting disabled,
`B7C320` recomputes the solver budget under a nested lock and probes
again before invoking `Reduce(peak, attempt)`. A reduction can change
the largest island, so `Prepare` must read current accounting every time.
The supplied service must eventually free enough memory or cancel.

For automatic splitting use `world.CreateSolverMemory(prepare, available,
masters, entities, activity)` with the watchdog. Return the **whole**
`IslandBudget` from `prepare` and supply the same topology as `SplitActive`.
`B7C320` tries the current largest grouped island, rescans and halves
`MinimumIslandSize` only if both its identity and peak bytes were unchanged.
The next candidate can be a new child. After another failed probe, `B7B970`
tests connectivity without changing the topology. A disconnected island
with a positive threshold is marked for grouping instead of calling
`Reduce`. This still consumes an attempt. The threshold is restored before
integration; the resulting split and ownership changes persist.

On two articulated rigs with automatic dynamic contacts, use
`step => world.PrepareJoints(step, selection, true)` for preparation
and `activity: step => world.JointActivity(step.Start, selection)`.
Read the current selection on each call. A watchdog split can change
the number of solvers between the first budget and `IntegrateJoints`.
Run `DrainJoints` after all active bounds batches, before traversing
the resulting tracks (`B6DF68` discrete, `10D578B` continuous).

Status 2 retries `[discrete, discrete + lastDelta]`,
advances discrete time and visits `PostCollision` in reverse with
`CollisionComplete` still false. Status 3 retries `[current, discrete]`
and resumes the drain without replaying `PostCollision`. A failed
retry preserves the original status. Neither repeats integration.
With a watchdog, `B7C4A0` calls `Recover` and retries up to ten times
within one `Before`, retaining pivot reports. Without one, or after
the tenth failure, control returns to the outer listener loop.
`FinishDrain` also runs after
an interrupted response. Cancellation aborts the frame; use a fresh
world snapshot before restarting a cancelled simulation.

`PostSimulation` is the world `+208` list, distinct from both
`PostCollision` and scene `After`. `10D4310` visits it when the
marker is reached, after deferred contacts. In a frame without a new
integration this can precede `Before(1,0)`. Traversal is backwards;
shrinking the list also moves the cursor back by the count change.
New entries wait for the next traversal. Null slots compact afterwards.

For listeners with both callbacks, keep one `WorldListeners<T>` for
the world. Register `listeners.PostSimulation` in the continuous pass
and `listeners.InactiveMoved` on the island set. Put the actual observers
in `listeners.Slots` in native order. The two traversals see the same
edits. Only the marker traversal adjusts its cursor when the count shrinks;
use null for removal during an inactive-body visit.

Set `ContinuousPass.Reports` to the shared `JointReports` for pivot
violations. A fresh collision success drains before `PostCollision`;
a successful retry skips that drain. Reaching the marker drains before
`PostSimulation`. The serial fallback at `104B08F` dispatches remaining
entries even on failure, leaving their count visible to the next
positive `Before`. `104B047` clears it just after that callback.

For the attached motion path, use `SweepBounds.Box` for each oriented
rigid box and `SweepBounds.Capsule` for the controller. A full phantom
transform store uses half the world's collision tolerance. A position
store from `B9DDA0` adds the sum of proxy `+AC` and `+A8` first.
`SweepGrid.Encode` returns the six 31-bit keys cached at phantom `+50`
and `+60`, independently of the sweep's motion grid.

`FootRayScene.MovePhantom(bounds)` updates the attached sweep, cancels
transient pairs, dispatches all removals, then filters additions before
the listener. Removal can run even if an earlier filter or listener
refused that candidate. Retain the same cache for subsequent casts.
For raw batches, `AxisSweep<T>.CancelPairs` modifies both lists in
place. Below 32 entries in either list, each removal cancels the first
unordered match. With at least 32 in both, repeated additions count
toward cancellation but only their first occurrence can survive.
The comparison uses one phantom, rigid candidates and supplied listener
decisions; it stops at agent callbacks rather than computing contact
points for those agents.

### Publishing a proxy position to the actor

[`ProxyMoveFinish.Publish`](../../src/HKSK/Simulation/ProxyMoveFinish.cs)
models the `bhkCharacterMoveFinishEvent` sent at the end of the frame.
Use the final phantom transform and the controller's local `+C0` offset,
both in Havok units. Skyrim subtracts the rotated offset, then converts
the result to game units. `EventPosition` is that position. Subtract
the old actor position from `ActorPosition` to measure applied travel.

* The registered actor sink requires 3D and a parent cell. Missing
  either leaves position and the pending impact bit unchanged. `PreserveZ`
  is the resolved registry flag from `54ABE0`. It retains the old actor
  height unless the attached controller has `NoSim` set. For a live registry,
  set `FootHit = () => registry.PreserveZ(handle)` on `MoveFinishActor`.
  This replaces the constant flag. A missing entry supplies false.
* Pass the pending controller bit 7 (`Hit` on a supported air transition)
  and peak Z in game units. An attached controller clears the bit after
  handling the impact, even for a flying race. The fall distance uses
  the offset-corrected **controller** Z. The immersion test uses the
  newly applied **actor** Z. At 70% immersion or above, damage is skipped.
* The stock thresholds are 300 game units for NPCs and 600 for the
  player. Above threshold, supply the perk service as `adjustFallDamage`
  (`d => d` for no adjustment). Positive adjusted damage requests a
  reaction and, for the player, `FSTLandHardLight` through 500 or
  `FSTLandHardHeavy` above 500.

The fixture runs the event source, actor and player sink, position
setter and damage calculation. It supplies engine services including
reference handles, water level, actor height and perk adjustments.
The comparison ends at requests for damage, feedback and reaction;
it does not change health or establish delivery of `JumpLand` to a graph.

### Testing a step against a box

[`ProxyStep.CheckBox`](../../src/HKSK/Simulation/ProxyStep.cs) provides a
`canStep` decision for an existing contact between a phantom capsule and
an unkeyed rigid box. Supply the actual capsule endpoints in actor space,
the actor and box transforms, and the controller's radius, rise and reach
in Havok units. Box half extents exclude its convex radius. `LocalRay`
is in **box space** and is absent on rejection before the cast.

The quadruped orientation slot transforms both capsule ends, adds the
rise to Z and picks the closer end in 3D (second on a tie). The biped
slot uses the supplied controller position plus rise. After facing and
height checks, Skyrim casts horizontally toward the contact for radius
plus reach. A clear ray accepts the step. On a hit, the optional box
material callback can still accept it if the material has the stairs
flag. For unkeyed types 16, 24, 31 and 32, `CheckStairShape` covers
the earlier positive material shortcut before any capsule test. It
rejects a fallback requiring a different shape cast.

Pass `decision.Allowed` back to `ProxyManifold.Check` for that contact.
Step acceptance, the controller's cached `OnStairs` bit and route planning
are separate. The native fixture runs the installed `3227B0` callback
and `3226F0` lookup against a synthetic material table. The decision
uses bit 0 of the resolved MATT flags, not a hardcoded list of material
names or IDs. Keyed mesh casts and discovery of scene contacts remain
outside this comparison.

### Quadruped orientation

[`ControllerGeometry` and `QuadrupedTilt`](../../src/HKSK/Simulation/QuadrupedTilt.cs)
use the radius, full length and rise supplied to the controller. In the
tested image the slope setting is 47 degrees. Its cosine is the controller
normal threshold. At `1063BB8`, the sine call receives that **cosine**,
so `Reach` is `rise / sin(threshold) * threshold`. `MaxSlopeCosine` on
the proxy is a separate input.

Create one tilt pass from the actor transform, then call `Observe` for
each contact notification in order. The four anchors are independent
of foot IK. Each contact contributes to the nearest member of each
horizontal pair. A repeated contribution averages the prior height and
the new one equally, so changing contact order can change the tilt.
`Update` uses the post-integration gate (`time` at `+22C`, `enabled`
at `+31F`), previous angles and gain. An active axis lacking a height
queries 2.5 Havok units downward. Supply a fraction in [0,1] or null
for a miss. The near-world path uses the bottom of the ray on a miss.
The output is controller pitch and roll in radians; this comparison
does not apply the angles to a skeleton or emulate distant-world casts.

For integrated movement, create `QuadrupedTilt` from the **initial**
phantom transform and pass that same instance as `orientation` to both
`ProxyIntegration.Step` and the `ProxyStep.CheckBox` callback. Call
`Update` once after integration, then carry the returned `ControllerTilt`
into the next frame. `OrientationContacts` and `OrientationAnchors` on
each advance expose the intermediate passes.

* `1065ED0` calls `10CA590` on each listener pass. It clears the four
  heights, so only the last pass contributes contact heights to `Update`.
  The material cache can still belong to an earlier pass.
* `10CA084` overwrites the two longitudinal anchors with the raised
  capsule ends **before** testing facing and clearance. Even a rejected
  attempt can change the next pitch ray. The lateral anchors stay in
  place. `ResetHeights` preserves this change.

The combined fixture uses analytical sphere/plane hits for the phantom,
unkeyed boxes for the step probes, and supplied near-world ray fractions.
It compares the controller calculations with these inputs, not collision
discovery in a loaded scene.

### Persistent quadruped frames

[`QuadrupedProxy.Step`](../../src/HKSK/Simulation/QuadrupedProxy.cs) combines
ground, jump and air dispatch, support, integration, orientation and actor
publication. Start with the current phantom, velocity, previous solver
proposal and contact manifold. Supply a `ProxyScene` with collector-order
casts, unkeyed box and material lookups, a downward support query returning
**normal Z**, and tilt queries returning **fractions**. On each frame:

```csharp
var result = proxy.Step(input, scene, actor);
proxy = result.State;
if (result.Finish is { } finish)
    actor = actor with { Position = finish.ActorPosition };
```

`input` is a `ControllerFrame` after actor policy. Measure world travel
using the actor position. Even with a stationary phantom, turning can
move the actor because `1098920` rotates the controller offset.

* `106581B` rebuilds anchors only on a fresh support check. A rotated
  phantom can retain anchors from the preceding frame. `106591F` leaves
  the last listener normal for cached ground movement. Support itself
  remains the dispatch decision. A split frame uses the first integration's
  accepted position, velocity and contacts for the second check.
  To start from an existing grounded controller, use `WithGroundCache`
  with its contact, resolved support bit, surface velocity and orientation
  from **before** the next rotation. Otherwise the first step refreshes.
* `1065461` clears the material ID and layer once per proxy frame. The
  previous stairs bit can survive when no material replaces it. `10656BB`
  sets a five-second tilt timer on motion or a forward component change
  above 0.001. `1065A31` consumes the **original** frame interval once.

Pass a resolved `CharacterJump` as `request` once. `Pending` preserves
it across a skipped frame. A blocked request expires after the first
integration, whereas `Controller.Launch` retains an accepted jump for
the next substep. This can occur within the same frame. The air solver
uses the measured proxy velocity, and the peak and unsupported-ground
cast use `ProxyMoveFinish.Position`, including the rotated offset.
`Steps[i].Dispatch.Hit` indicates physical landing. A first-substep hit
survives until the one move-finish event at the end of the frame. This
does not imply delivery of an animation graph event.

The [native stride fixture](native_stride.py) executes `1064D20` without
replacing support, state dispatch, integration, rotation, tilt or the
actor sink. It supplies fixed floor/wall queries, step boxes, materials,
near-world hits and a loaded NPC in one cell. The tests use unit gravity
factor, no `ChaseBip` and the controller's previous
state word (`+204`) set to ground throughout. No external state manager
changes this word in the tested calls.

For a live caching phantom, set `ProxyScene.LocalRays` to the attached
`FootRayScene` and `ProxyScene.Broadphase` to `new ProxyBroadphase(
worldTolerance, keepContactTolerance, agent)`. The argument at proxy
`+AC` is additional to `Body.Settings.KeepDistance` at `+A8`. Each
`agent(shape, input)` returns collector hits for just that candidate.
For direct `Step` calls, supply `LocalRays.LocalTiltFraction` as the tilt
callback when bit 18 is set. `NpcBody.Move` selects it automatically.

The rotation store, every predictive cast and recast, and every final
position store update the same sweep. `B661D0` stores the start point,
expands its padded box by the signed path, then visits the cache in
reverse storage order **without sorting**. A step test after partial
travel therefore sees the latest cast start. The tilt pass can sort the
same cache for the next frame. The attached stride fixture uses real
box intersections for tilt. Two agents supply analytical floor and wall
contacts; twelve other boxes supply no movement contacts.

The solid stride fixture instead uses the same two boxes for movement,
steps and local tilt. Set `FootPhantomWorld.CreateCapsuleBox` to construct
`new CapsuleBoxAgent(capsule, pose, box)` for each accepted pair. Set the
controller's initial transform before the first filter refresh. Subsequent
`QuadrupedProxy.Step` stores pass the current transform automatically;
manual `MovePhantom` calls must also pass it. The agent follows its cache
entry through swaps and sorting. Removal destroys that pairing, so a
later overlap starts with a new seed even for the same object. Inside the
broadphase callback pass `input.CapsuleBox!.Closest` to `input.Iterate`.
For an unkeyed box set the native collidable key to `0xffffffff`: a
zero key takes `1067E11` and can lose the material after the first refresh.

`solidStride` exercises jumps, drops and turns against a fixed floor and
ledge. It supplies the initial manifold, ground probe responses, material
records, controller inputs and collector storage. The test geometry keeps
the capsule core outside the boxes. Actor move-finish positions are
compared after every frame.

`coreStride` starts 64 of the same schedules with the ledge already
intersecting the capsule core. Only the floor is in the supplied
manifold. The first movement discovers the ledge and subsequent casts
reuse its live agent until separation. Of 674 penetration queries, 546
occurred after the first frame and 334 during recasts. To inspect the
axis before cache reordering, use `Closest(frame, range, out var search)`
and read `search.PenetrationAxis`.

For a timed velocity input, use
`proxy = proxy with { Impulse = proxy.Impulse.Offer(gameVelocity, duration) }`.
`1065F50` converts to Havok units and multiplies by the reciprocal
duration. Only a strictly larger squared rate replaces both words. A
ground substep adds the rate times the remaining time before correcting
for slope. Both halves of a split frame see the same timer. `1065A00`
consumes the original interval once, including in air, and clears both
fields on expiry. Skipped frames preserve them.

An impulse can make the controller move without `ControllerPlan.Commanded`
being true. Only the displacement gate cancels yaw and clears a nonzero
push count and its rotation center. With a zero count even a nonzero center
survives. `Plan(ref yaw, impulse.Rate)` exposes the same gate separately.

### Actor movement and air actions

For a loaded standing NPC with an attached proxy and world, first check
`NpcControllerScene.Route`. Race flag 9 or Life 9 selects `Alternate`
(`1065C60`). On the ordinary path `689370` can call `6BE2F0` before
building a controller frame. With the actor graph enabled, state bit 10
and cell bit 13 clear, and no active mode-4 timer targeting the actor,
`QueryNavmesh` tests a grounded, simulated proxy against the squared
3D viewer distance. The default limit is 4,096 game units if the scene
test passes and controller bit 18 is clear, otherwise 2,048. Equality
stays on the simulated path. Supply the `4D71A0` lookup for the current
actor only when requested. A failed lookup falls through to `Simulate`.

On `Navmesh`, `Place` rotates the requested XY by actor yaw, evaluates
the current triangle plane at the new XY (even outside the triangle)
and replaces Z. `NavTriangle` uses saved vertex order. The old phantom
basis converts the triangle normal to local space for pitch/roll filtering;
the new basis rotates the proxy offset. The move-finish event uses the
target in game units. Controller `+90` is the actual delta in Havok units,
without division by time. Clear the old manifold and previous displacement.
The comparisons supply visibility and lookup and stop at event dispatch
or either controller call.

With an attached sweep use `Place(triangle, move, yaw, proxy, normal,
ref scene)`. `1066290` can first publish rotation at the **old** center
with half the world tolerance. `1098800` then stores the new center with
both proxy margins added. Only then does `6BE94B` mark the controller
and refresh overlaps. Carry `scene` forward; `DistantPlacement.Filter`
reports the write. For a direct actor relocation, pass the current scene
to `NpcBody.Relocate(target, flags, scene)`. This does only the padded
position store. `NpcBody.Move` passes the scene during terrain correction.

Carry `ControllerFilterChange.Dispatch(word, route, flags, attached).Word`
between calls for the collidable attached at `+18`. Navmesh placement
sets bit 15 on layer 30 and skips the write if already set. Other layers
receive the unchanged word, **with** a write. Both controller routes
clear the mark on layer 30 unless controller bit 17 (`NoSim`) is set.
`Written` reports the `66CEA0` call independently of word equality.
`distantFilters` isolates writes with a null refresh target. `distantSweep`
retains the filter, transform and caching phantom across 32 calls per
world, including extra actor relocations. The scene and controller
inputs (including tilt, actor position and mode) are supplied each call.

For an attached, unlocked world, create `FootPhantomContacts` with a
`World` built from an `AxisSweep<FootRayShape>` and its controller handle.
Insert the controller and rigid candidates into the sweep first. Use
`scene = scene.Apply(change)` for each setter decision, sharing a
`SkyrimCollisionFilter`. `NpcBody.Move` does this before tilt queries.
Carry its returned word forward without running the setter twice.
`B57710` queries the controller's current overlaps. `B5D5A0` inserts
missing allowed contacts (subject to `Accept`) and removes present
denied contacts. It does not rebuild the list. `UpdateAgent` runs in
the resulting storage order before ray sorting. Of 256 successive writes
with unchanged words, 59 dirtied the cache in the fixture. The changing
listener decisions and the shared filter matter even on identical writes.
World entry/exit, other phantoms and deferred updates are separate paths.

`ActorFrame.Step` wraps `QuadrupedProxy.Step` for the ordinary branch of
`689370` (Actor and PlayerCharacter slot `C8`). Supply the displacement
already selected by actor policy, actor yaw, the global tilt interval
(`3275608`), process movement speed and the resolved scene refresh test.
`689971` copies XYZ directly on this path. `689B8E` writes tilt gain as
`fQuadrupedPitchMult:HAVOK` (default 10) times the global interval, even
when the movement interval differs. The tilt update itself caps the gain.
`723330` supplies frame `+1C` only for nonzero displacement. Player
frames force support refresh. `ChaseBip` and the separate `1065C60`
branch are outside this model.

For exterior scenes pass `terrain` to `NpcBody.Move`. The secondary
query at `68A011` runs **after** move finish, air actions and the yaw
write. It skips supported actors and actors with `PreserveZ`. Supply an
`ExteriorTerrain` resolver for signed 4,096-unit cell coordinates. Return
null for an unresolved cell; omit the terrain object for an interior.
The [terrain comparison](native_terrain.py) executes the native loaded
grid lookup (`1A3A00` → `227120`) with no external world lookup.

* `TerrainCell` uses states 3–7, an exterior cell, and a worldspace with
  `+A0` bit 4 clear. Supply the worldspace default height after inheritance.
  `TerrainLand` takes **runtime** offsets for four 17×17 quadrants and the
  separate base height. Keep duplicated borders. `2AEEF0` tests truncated
  integers at 2,048 and 128 units: even 128.25 selects the preceding patch.
  `2B04B0` adds the base to each vertex before interpolating one of the
  two alternating diagonals.
* `68A05F` ignores the lookup success byte. The output may be an inherited
  default or even the initial −2,048. A difference **strictly greater
  than 30** above the controller position calls Actor `+548` (`6770A0`).
  `Terrain.Target` is the new scene root translation. `Body` contains the
  corrected actor and phantom; `Simulation.Proxy` retains the earlier
  event and solve. `6C2C50` rotates the offset in the existing basis.
  Relocation clears contacts, previous displacement, measured velocity,
  fall peak and impact bit, preserving elapsed fall time and controller
  output. This comparison uses a proxy outside the broadphase.

Read `result.Proxy` for the physical result and `result.Request` for
the subsequent action-service call. The action gate uses the **incoming**
mode (jump or air) or a pending jump. If the **outgoing** mode is ground,
write `VelocityZ` using the previous controller `+98` times `69.991249`
and request `Land`. Otherwise request `Fall` on every eligible frame with
nonpositive outgoing controller Z. These are controller outputs **before**
collision response, not the measured proxy velocities. In 50 of 80
physical landings the preceding proxy Z would give the wrong graph value.
The [actor fixture](native_actor.py) observes the graph setter and player
or NPC action request. Use `NpcActions.Request` for subsequent ordinary
NPC selection and dispatch as described below.

### Input before assembly

A directory containing `bank.json` takes precedence over HBT detection.
The index has parallel `bones`, `parents` (root −1, parent before child)
and `reference` arrays, and a `clips` object keyed by name, each value
`{"loop":true,"sha256":"..."}`. Each `clips/<name>.json` contains `duration`
in seconds, `frames` (one array of bone-local transforms per sample) and
`motion` (one extracted root transform per sample). Each transform is
`[x,y,z,qx,qy,qz,qw]`, unit scale. Uniform sampling includes both endpoints.
`--check-bank` reads every indexed clip and verifies its hash and shape.
The bank has no graph: use explicit fades or cuts.

```json
{
  "initial": "Walk", "hz": 30, "frames": 18, "phases": 120,
  "compare": ["Independent", "Duration", "Markers"],
  "scanMarkers": true,
  "inputs": {
    "Walk": {"points": [{"name":"L","time":0.1},{"name":"R","time":0.6}]},
    "Run":  {"points": [{"name":"R","time":0.2},{"name":"L","time":0.5}]}
  },
  "changes": [{"frame":2, "to":"Run", "fade":{"seconds":0.16}}]
}
```

* Frame 0 is the initial snapshot. A change at frame N precedes step N→N+1.
  Supply exactly one of `fade`, `effect` (named saved effect) or `cut:true`.
  The original chain stays live under a new fade until retirement. A cue
  crossing is a time observation, not an engine event receipt.
* `phases` sweeps source start times, **before** the lead-in. For one
  independent fade, `destinationPhases` also sweeps the target entry time.
  `initialTime` selects a live source time for a single directed run.
  In contrast, `inputs.<clip>.start` changes the generator's stored start
  and hence its sync origin. Neither option replays earlier events.
  For marker scans, use `scanMarkers` with one fade to test every nonempty
  common subset in compatible cyclic order. Markers must be unique, sorted,
  at most eight, in `[0,duration)`. Without a shared marker the clock uses
  normalized duration. `detect` takes bone names and `contactZ`; `detectSkin`
  uses the lowest weighted point of each skin group. Ambiguous crossings fail.
* For a continuous pair use `changes:[]` and
  `blend:{"other":"Run","weight":0.25,"timing":"Duration"}`. Use
  `controls:{"4":{"weight":0.6,"rates":{"Walk":1.1,"Run":0.9}}}` to supply
  resolved inputs before a step. Rates are positive and apply to active
  instances; weights select the second child. A master of 0 or 1 selects
  one child's timing; −1 mixes the clocks.
* `trace:true` requires one phase. Matrix arrays are row-vector linear rows
  followed by XYZ. World = model × root. Steps are distances per draw;
  speeds and accelerations use seconds; angular measurements are local
  radians. Inspect the worst joint, frame, root displacement and support
  coverage together. Comparing peaks from different sampling rates is unsafe.

### Independent clocks and movement

```json
{
  "initial":"Walk", "frames":20, "hz":30, "trace":true,
  "agent":{"scale":1,"lag":0},
  "changes":[
    {"frame":2,"to":"Trot","fade":{"seconds":0.22}},
    {"frame":4,"to":"Run","fade":{"seconds":0.17,"root":"From"}}
  ]
}
```

Use the clip names from your bank or project. `nativeClocks` defaults on for
fixed playback and agent traces. It supports independent single/loop/ping-pong clocks,
distinct active transition layers and isolated self-reentry. A self-blend uses
one event clock and up to two fading pose echoes. Set `nativeClocks:true`
for synchronized fades between distinct single-play, looping or ping-pong generators at fixed
rates. Synchronization takes precedence over a start fraction. Interrupted fades may mix
independent and synchronized effects. `Duration` removes all markers.
`Markers` follows the first active child's shared IDs in order, including
repeats. A continuous two-child
`blend` uses the analytical path. `targetState` supplies
the machine's integer ID for effect retirement. `fade.events` can be `Both`,
`IgnoreFrom`, `IgnoreTo` or `Default` (project setting). Native clocks visit
the newest destination first, then its source recursively. Crossings retain
the `suppressed` mask; only unsuppressed events reach `MachinePlayer`'s FIFO.
For distinct generators, `startFraction` seeks in sync time relative to
the destination's stored start, with wrapping beyond the endpoint.

`BlenderNodeState.Cyclic` and `Points` report the published clock. At
`B2687D` the first active child supplies cyclicity on initialization or
when the shared marker count changes. Otherwise the previous parent
keeps its bit, even after that child leaves. A non-cyclic donor measures
the first segment from zero (`B26A1A`) and adds a separately averaged
tail after the last marker (`B26B91`). Even one marker splits playback.
The parent time can wrap while single-play controls hold their final pose
and keep accumulating mapped elapsed time.

[Native single-play and mixed-clock checks](native_noncyclic.py) cover
144 blender schedules: 5,040 parent clocks and cyclic bits, 6,864 markers,
12,204 clip clocks, 11,880 updates, 396 seeks, 1,707 events and 11,340
visitor entries exactly. Another 108 direct and 24 tree schedules check
4,392 machine steps, including interrupted fades and endpoint markers.

`agent` requires `trace:true`. `request` uses the pre-step control time plus
`dt - lag` in seconds. `entries` for a transition are newest destination first.
Pose and movement weights can differ. The Skyrim adapter resolves the cache by
clip name and reports the file's `cacheIndex` and remapped `denseIndex`. A bank
instead proposes dense movement keys, including time zero. `request.xyz` and
`angles` are actor-local, before collision. `root` is the projected material
trajectory, not an integration of these requests. `worldFromIdentity` and
`extracted` are Havok tracks 0 and 1, separate from both.

Use `"agent":{"tweener":{"pitch":-0.37}}` to add `request.tweener`.
One run models one activation of `MovementTweenerAgentAnimationDriven`
on a resolved actor. Omit `pitch` for no controller, or use
`"applyPitch":false` for `bApplyPitchToExtractedMotion:Animation` off.
`"animationDriven":false` models actor `+204` bit 8 clear: no sample.
`transform` contains the three rows of a row-vector rotation followed by
XYZ. At `7AAFA2` the controller pitch `p` (radians, `+24C`) changes
`(y,z)` to `(y cos p + z sin p, z cos p - y sin p)` for `|p| >= 2^-23`.
The rotation uses the original cache angles. `AnimationTweener.Step`
accepts new pitch and gate inputs on every call. The tweener output
precedes movement selection; it is not a direct `ActorFrame` input.

`retainMotion` is the separate byte from `548900`. With `e = 2^-23`,
any resolved entry with movement weight `>= 1-e` and pose weight `< 1`,
or both weights `< e`, sets it. This includes some zero-weight entries.
When false, `7AB0BA` clears the high-process `animationDrivenMotion`
flag (`+46D`) and moves the agent from state 1 to 2. A later true byte
does not rearm the flag. New activations start in state 1.

The [native fixture](native_movement.py) runs activation, sampling and
retirement with supplied handle resolution and collected entries. The
576 compositions match exactly both from identical raw requests and
with managed cache sampling.
In `cases/werewolf-directional.json` at pitch `-0.37`, 50 of 116 requests
change translation. A separate replay of the 197 collected entries through
the native tweener and stock cache matched all flags, rotations and
translations exactly.

#### NPC movement arbitration

To follow a request to the physical controller, replace `agent` in
`cases/werewolf-directional.json` with:

```json
{"tweener":{"pitch":-0.37,"arbiter":{
  "initialAngles":[0.35,0,0.8],
  "commands":{
    "24":{"direction":[0,0,-0.62],"speed":18,"angularRate":[0,0,0.37]},
    "60":{"direction":[0.15,0,2.8],"speed":60,"angularRate":[-0.33,0,0.1]},
    "87":{}
  }
}}}
```

Commands replace the previous handler input before the numbered step
(step 0 produces row 1). Missing fields default to zero. Angles are XYZ
radians, speed is in game units/s, angular rates in radians/s. The trace
feeds back `request.actor.angles` while controller pitch is supplied
independently. `actor.displacement` is the input at `689C78`, before
collision. Use `NpcMotion.Frame(...).Step(...)` with a `QuadrupedProxy`
and scene to measure accepted travel separately.

`MovementControllerNPC` (`1213180`) dispatches a supplied handler then
`MovementTweenerArbiter` (`1230E20` → `1231980`). Keep `MovementArbiter`
alive across steps: the agent, handler and combined transforms have
separate histories. A rotation below .0001 radians on every axis can
advance the agent without adding angular rate. `animationVelocity` and
`animationYawRate` are the intermediate fields at `+C4` and `+D0`.
The selected direction and speed reconstruct a new displacement. The NPC
veto (`6B1580`, controller `+31D` and nonzero `+314`) can remove it
after the process speed store while preserving the turn.

The CLI models one active agent, an ordinary unmounted NPC, `bIsSynced`
false, no veto, and no collision feedback. The handler, actor queries,
visitor entries and scene availability are inputs. Replay the trace
against the unpacked executable and extracted stock cache:

```sh
python3 native_arbiter.py "$EXE" "$TRACE" "$MESHES/animationdatasinglefile.txt"
```

This checks native sampling through actor publication, given the listed
entries (at most eight per step). All 116 steps and 197 entries match.
The actor displacement differs from the tweener translation on 78 steps,
including 15 with a zero handler command.

For a fixed registry use `MovementArbiter(position, angles, agentCount)`
and `StepAgents` with rigid deltas in registration order. Each agent
starts with `7AADC0` yaw-only initialisation. Skyrim sums the transformed
translations and decomposed Euler angles, then applies the .0001 angular
threshold to the sum. Two individually small turns can move the actor.
With zero agents `12327EF` copies the handler command directly, preserving
even a speed of .01 that a silent registered agent would filter out.
Supplemental agent sampling is supplied; registration changes and other
initialisers are outside this model.

#### NPC movement selection

`NpcMovement.Step` runs the loaded unmounted NPC path from `67C380` to
the call at `67D142`. Keep `Output.Next`, `Output.Process`, `Output.Angles`
and `Output.Tilt` between frames. Supply a persistent `ActorGraphWords` for
the wrapper attached to the middle process at `+1B0`, separately from the
manager at `+1A8`. Its `VariableSpace` must represent the project's exposed
word slots. A missing attachment is `null`.

* `687C20` tests `+E8` bit 31, Life 1/2/5 unless `+CC` bit 4 is set,
  Knock other than 0/6, and Life 3. Movement also bypasses on Knock 6
  or `+CC` bit 4 itself. Bypass skips graph reads and sets controller
  `+218` bit 12. Otherwise `bIsSynced` selects stored motion
  even without a manager. Only this route tests process `+137`.
* The ordinary route requires a manager. `bSpeedSynced` writes `Speed`
  times the resolved actor scale **before** the mover runs. A missing
  `Speed` supplies zero. The callback receives the resulting process speed;
  return a `MovementCommand`, e.g. from `arbiter.SelectAgents(...)`. Skyrim
  then stores the selected speed, which can differ from the earlier write.
* Fly 0 and 5 retain process pitch and pitch rate on the ordinary path.
  The selected direction and rates still drive displacement and turning.
  The previous roll rate survives all tested routes.

The [native fixture](native_selection.py) uses the real Actor getters,
one project hash bucket with collisions, the NPC registry with no agents
and a supplied handler. `BEC540` and `BEC3D0` share a cache including null
entries. An enabled cache with zero capacity fails immediately. A full
nonempty cache falls back to direct lookup on an uncached name, as does a
disabled cache. Rebuild the adapter when the project or slot layout changes.
The fixture excludes mounted actors, special race yaw, registered flight
correction and downstream controller physics.

#### Synchronized actor movement

When `bIsSynced` is true at `67C58D`, the actor reads a different source.
Pass each `BSTransformDeltaEvent` to `SyncedMotion.Receive` in delivery
order. Use the returned value on the next delivery or `Step`. Supply the
current NPC angles, controller pitch/roll, previous process fields and
`NpcMovementState` (the numeric sit/sleep, flight, life and knock fields
at actor `+C8`). Keep `result.Next`, `Angles`, `Tilt` and `Process` between
updates. The input gate `blocked` is process `+137`, independently sampled
at each delivery and movement update.

* `6B1AB0` overwrites the high-process delta rather than accumulating it.
  Flight states 0 and 5 use inverse yaw; the other tested states use the
  full inverse orientation. With `NoSim` clear, pitch is **zero** on the
  yaw-only path, while the previous roll survives on both paths.
* `NoSim` writes all angles and sets controller bit 6. `67CE22` adds X/Y
  to controller tilt and clears the bit. Without a fresh event, a later
  update can reuse the delta and apply X to actor pitch instead.
* `6C2D40` normalizes a copy for process speed and direction. Lengths
  at or below `1e-6` yield zero speed but can still move the actor.
  A nonzero sit/sleep field rotates Y/Z by the resulting actor pitch.

For the ragdoll branch use `RagdollPlacement.Receive` **instead of** the
single-event `SyncedMotion.Receive`. It stores the ordinary delta first,
then executes the independent `6B1D94` check even if process `+137` blocked
the store. Supply the live wrapper slots in manager order. `6B7C40` visits
non-null slots until `BD3660` finds a ragdoll driver (`wrapper +F0`)
with a non-null instance (`driver +88`). This is a
weaker predicate than the `BCAE00` publication gate. When `687C20` also
inhibits the actor, `6B1E48` reads the **selected** wrapper's absolute
character frame, regardless of which wrapper passed the predicate. A null
slot at a valid selection yields identity. An out-of-range selection on
this path is unsupported.

The direct controller call `1098800` places the phantom using its existing
basis and the rotated `+C0` offset. It clears the previous displacement
and manifold but keeps measured velocity, fall state and the impact bit.
The controller receives absolute pitch and roll. `2F0E20` sets wrapped
yaw directly, bypassing normal life/knock restrictions; `2F0EF0` sets
the actor position even without a controller. Retain `Next`, `Position`
and `Proxy` between events. `Next.Motion.TiltPending` tracks bit 6. The
test supplies ragdoll pointers and an unlocked world; it does not solve
ragdoll bodies or model a manager changing between the two acquisitions.

`WorldPublication.Publish(previous, worldFromModel)` models the source
of these events. Use the actual character frame and absolute generator
output track 0, both with positive uniform scales. Feed `Character` back on the next
publication and pass `Event` to `Receive`. `BCB640` normalizes the new
character quaternion, subtracts world positions and computes the change
in rotation using the full cofactor inverse of the previous basis.
`BCB780` copies the scale into the character. It can drift by a few
float32 steps even from unit inputs because blender normalization uses
a rounded reciprocal. Preserve it for subsequent clip composition. Varying
only the scale left all 480 transform events unchanged in the paired test.
The identity-frame diagnostic `worldFromIdentity` is not a sequence of
absolute scene frames.

The [native comparison](native_transform.py) tests supplied event matrices
and, separately, `BCC7E0` → `BCB640` → `BDA400` → `6B1AB0` with an actual
subscription. Changing only track 1 (`ExtractedMotion`) leaves all 1,764
event transforms identical, with zero or one requested pose bone. The
world/ragdoll gate `BCAE00` can skip publication. Inputs include the
graph BOOL query, event cadence and an unmounted NPC without flight
correction. Both comparisons end at `67D142`, before physics.
`SyncedResult.Frame` is for the ordinary simulated actor path only.

For a scheduled manager frame call `motion.Receive(frame, sources, angles,
state, noSim, blocked)` before the corresponding movement `Step`. Supply
one transform subscription per wrapper in manager order. These subscriptions
are independent of both the selected animation source and `GraphInput.Subscribed`.
An identity event on the second wrapper can overwrite movement published
by the first. With neither source attached, the prior process values persist.
The integrated fixture runs `BC0680` with actual `BDA400` subscriptions to
one NPC, then calls `67C380` with `bIsSynced` supplied true. This exercises
the chosen update order, not the game's outer scheduling policy.

When a subscriber needs another wrapper's live character, use
`GraphInput.TransformSink` during `GraphManager.Step` instead of replaying
the finished frame. The callback runs synchronously on each subscribed
publication, including reuse. Read `manager.Character(i)` inside it.
Earlier wrappers and the sender already have their new transforms;
later wrappers still have their input overrides or previous transforms.
Do not re-enter the manager or replay the same event again after `Step`.
In `ragdollManager`, 264 of 276 placements from wrapper 0 with wrapper 1
selected read a different position than wrapper 1's eventual output.
On 12 of these frames only wrapper 0 was subscribed, so this affected the
final actor position too. The fixture supplies driver instance pointers
with no attached ragdoll world.

For two dense outputs use `PosePublication.Publish`. Pass the buffers in
older/current order (`+228`, `+220`), the two scheduled time offsets
(`+1E8`, `+1EC`), the pose request and the preceding `Weights`. Keep the
returned `World.Character` and `Weights` for the next publication.

* With a positive request and both pose tracks enabled, `BCC95C`
  interpolates when `low < 0 <= high`, using `1 - high / (high - low)`.
  The offset order does not select the buffer order. The fraction can
  round to either endpoint while still taking the interpolation path.
* `BCCD60` blends tracks 0 and 1 through `AED200` and the common requested
  bone prefix through `BF1D70`. These routines use different quaternion
  sign tests at full weight. The event uses the resulting track 0.
* Outside that interval or with a disabled pose track, a positive request
  copies **all** current locals and sets weights to `(1, 0)`. A zero
  request leaves both weights and the character locals untouched, yet
  still publishes the current world frame. `Pose.Local` then has length 0.

This boundary assumes positive uniform world scales, no ragdoll gate or scene
foot pass, and already populated dense normal outputs.

#### Graph cadence and trigger horizon

`GraphCadence` owns two output buffers, their time offsets, interpolation
weights and the published character frame. Start one instance per active
wrapper. Supply `GraphFrame` with the scene delta, node translation minus
eye position (null for no eye), bound radius, scale and update flags.
Pass `MachinePlayer.Deadline()` **before** advancing the graph. For a
custom control set use `ClipHorizon.Earliest` over `clock.Horizon(boundSpeed)`.
`Step` calls
the supplied generator with graph seconds and a nonnegative bone count;
return a fresh absolute dense output and keep its arrays immutable.
An update of `null` reuses both buffers. An update of `0` still calls
the generator and swaps buffers. Consume `Output.World.Event` on every
publication, including reuse, when `Output` is non-null.

Set `GraphFrame.Ragdoll` from the live pointer chain. `BD3660` only needs
the driver and instance. `BCAE00` additionally requires a wrapper world,
the first body in the instance's array, and a world on that body. The
world pointers need not match. With all five links present:

* `BCEDB0` still schedules updates and `BCF480` can generate new prediction
  buffers. `GraphPublication.Weights` advances on positive requests. No
  `BDA400` transform or `BDFA20` scene write occurs during that
  animation pass. `Output` is null;
  keep the incoming character and use `BufferedRoot` and `BufferedLocals`
  to inspect generation. Both `TransformSink` and `SyncedMotion.Receive`
  skip the absent event.
* `GraphInput.SuppressEvents` (`+243`) skips the `AC6F60` driver reset
  and the registration calls but does not restore scene publication.
  `RegisterRagdoll` reports the unmuted request, including on reuse.
  The gate fixture has no cached ragdoll pose (`driver +90`), supplies the
  registration services and does not simulate their physics callbacks.

For the pre-registration driver call use `RagdollDriveState.Prepare`.
Pass the current character frame, the `+90` allocation flag and the
ragdoll skeleton with its bone-to-body index table. Keep `Next`; replace
the world cache only on a non-null `Capture`. A missing instance preserves
all five bytes at `+C7`. Otherwise `AC6F60` clears C7/C8 and CA/CB,
preserving C9. Either powered or rigid control triggers a capture if the
cache exists.

* `RagdollBodyFrame.Current` is the body's `+170` rigid matrix in Havok
  units. A missing mapping or null slot composes the reference local with
  the sampled parent. Mapped scales use the reference chain leaf-first.
* For asynchronous capture pass the first body's world time and `+1B0`
  sweeps. `C02200` uses `(time - baseTime) * inverseDelta` without
  clamping or quaternion sign correction. It subtracts the rotated local
  center of mass from the interpolated world center. No world means
  current transforms even if the driver requested asynchronous stepping.
* `5499FE` initializes `AC9010` via `AC8FE0` with `69.99124908447266`,
  not the executable's initial 1. `Raw` is still in physics units.
  `Basis`, `Locals` and `World` are in game units. Mode 4 uses the
  **current** root for the unit-scale basis even when sampling a swept
  pose. Other tested modes use the incoming character basis. Local
  translations are divided by positive character scale X, otherwise
  left at unit scale, before rebuilding `World`. The driver reads
  supplied rigid-body states; this is not constraint integration.

Share one `RagdollStepListener<T>` across the worlds of a serial replay.
Pass stable wrapper and world objects to `Register`. Run `Before` for
each substep and `After` at the end of the world's step. The callbacks
represent `BCA840` and `BCAB40`; their arguments identify the graph,
not the actor. Two details affect callback counts:

* `BD9AD0` deduplicates by pointer within the active storage only.
  At 30 inline entries it switches to a separate dynamic array. An
  inline graph reoffered then can appear twice, including two visits
  and two retained references. `BC9920` releases each inline slot as
  it goes, then releases the overflow array after its final visit.
* `104FA60` registers the singleton once per world. A registered
  world's callbacks see the **whole** singleton list. `After` drains
  that list but removes the subscription only for this world. The
  differential drives the two world loops and clear explicitly with
  empty wrapper outputs, supplied heap blocks and a single thread.

For serial world timing keep a `PhysicsClock(current, discrete, tolerance)`
per world. Pass the frame interval (`+20D1748`) and fixed step (`+20D1750`)
to `Advance`. Call `Before` for every returned entry. When `Delta` is
positive, integrate over `[Start, End]` before the next callback. The
listener gets the fixed delta even when the solver sees a different
`Duration` due to float rounding. When the discrete clock has already
reached the marker, the listener still receives `(1, 0)`. Call `After`
once at `clock.Current`. The marker snaps to the discrete time only
**inside** the tolerance. Fractions use the original rounded endpoint.
This models successful serial steps without time-of-impact interruptions.

For the default maintenance manager pass `epoch: PhysicsEpoch.Default`
and initialize a fresh world at current and discrete time 33 (`B80A60`).
At a positive step whose start is at least 63, `B80D60` shifts the
origin to 33 after the listener. `ListenerStart` is the old discrete
time. `Rebase` records the shift. The solver keeps the rounded duration
from the old interval, but `B6CF54` adds the fixed delta to the new
start for collision detection. Use `CollisionEnd` for that endpoint.
Later listener fractions in the same frame can be zero because they
still subtract the original frame time. Omit the epoch for a world
without this maintenance routine.

`AdvanceFree` and `AdvanceJoints` apply the change before dirty-list
preparation. Complete any `SplitJoints` pass first. `B80E42` shifts
the sweep base of every active body, then `B7F270` visits that island's
agents with the old and new **solver endpoints**. Sleeping bodies retain
their original times until wake. The `Rebased` observer runs after all
active tracks. For individual motion records outside those world APIs
apply `FreeMotion.Rebase` only to active sweeps.

For an unconstrained island, keep a `FreeMotion` per body. On positive
steps call `PhysicsSelection.Next()` once per world, then `Step` on
each body with the shared selection, world gravity and decoded motion
settings. `Body` reads the end-of-sweep motion for
the controller. Use the minimum `Inactive` across the island as the
input to the separate deactivation decision.

* Motion types 1–3 and 6 apply gravity and damping, 7 only damping,
  4 neither. Type 5 preserves the body and contributes `int.MaxValue`.
  For type 6 supply positive local `InverseInertia`. `AngularTransfer`
  exposes world angular momentum saved before the increment and angular
  velocity restored in the new basis before both speeds are limited again.
* Velocity limits apply before updating the center and rotation.
  `TimeFactor` scales displacement and angular increment, not the
  base time, inverse step, gravity or damping. The new origin subtracts
  the rotated local center. Preserve the angular `Delta` separately.
* The fast and slow references keep packed orientations, peak speeds
  and counters. Phase 255 disables both checks. Settings use the decoded
  high-word floats and limits from `19BA8C0`, not the original unrounded
  authoring values.
* The fast selection cycles through 0, 1, 3 and 2, four steps per value.
  The slow selection toggles every sixteen steps. Both high bits of the
  fast counter matter, independently of the body's own phase.
* After the last substep, including a zero-only frame, call `FinishFrame`
  on active bodies before late graph publication. For type 4, Skyrim
  clears linear and angular velocity independently, in that order, if
  any absolute component exceeds .001. Layers 8, 32 and 33 (low seven
  bits) are exempt. Missing references are eligible.

For constrained islands `SolverMotion.Prepare` and `WriteBack` model
the boundaries around the constraint solver. `JointRagdoll` runs the
complete joint loop, or use these two methods with `SolverVelocities`
from a separate solve.

* `B88CB3` assigns byte offsets in body order starting at 128 after
  `VelocityAccumulator.Fixed`. `B85200` damps velocities in place.
  Keep the resulting `Damped` motion. The accumulator center samples
  the old sweep at the new start time, including extrapolation.
* Types 0, 3 and 6 transform angular velocity to local axes. Types 2
  and 7 keep world axes. Type 4 takes the sweep endpoint, and type 5
  builds a fixed accumulator. Type 1 advances past an **unwritten**
  slot: do not infer a valid constrained body from a free type-1 test.
* The solver reuses the basis slots at +40 and +50 for integration
  velocities. These move the body independently of the final velocities
  at +10 and +20. Type 4 uses the body's own velocities instead. Type 6
  restores angular momentum using the final local velocity and new basis.
  Types 1 and 5 skip the sweep but still run limits and history updates.
* `SolverIteration.Begin` converts the core basis to a quaternion,
  clears both sums and applies the first gravity increment to type-0
  accumulators. Call `End` once per outer iteration, after all constraint
  passes. The working velocity includes the previous sum. The loop
  subtracts that sum, updates it and on the last iteration exports
  separate final and integration velocities. `Scale` and `InverseScale`
  are solver +30 and +40; do not infer one from the other.
* `SolverDamping` uses per-component absolute velocities and a class
  table, with a second threshold for stopping. Fixed accumulators skip
  this test. Type 2 uses the damping test but receives no gravity.
* `AngularJacobian.Apply` updates both working velocities immediately.
  Visit rows in stream order, retaining one `AngularImpulse` per row
  across microsteps and outer iterations. Opcodes 12–15 cover angular
  equality, limit, friction and motor rows. Only the first microstep
  advances the motor offset. Friction scales by a rounded ratio;
  the motor assigns its bound directly.
* `AngularConstraint.Create` takes current body frames and interval
  settings. Apply `LocalFrames` for atom 2, then `Hinge` (12), `Lock`
  (13) or `Friction` (17). Atom IDs and solver opcodes are separate.
  `B88D70` scans each body's attached list in order, deferring priorities
  4 and above to a second pass in encounter order. The mass calculation
  uses the original axes. Only then add float epsilon to the first X
  component and overwrite its low byte with the opcode.
* Keep `AngularResult` per runtime slot. `AngularJacobian.Export` uses
  the two integration sums before writeback. A disabled or zero-torque
  friction atom reserves its runtime slots but emits no active rows;
  preserve both fields. The next friction target reads the prior error.
* `AngularConstraint.LimitedHinge` returns five runtime slots in order:
  motor, friction, limit and two angular locks. Skip null rows during
  solve and export. Preserve `HingeState` separately: the first enabled
  motor starts at the measured angle, then remembers the commanded angle.
  The limit error in slot 2 determines winding even when limits are off.
  Limit gain (solver +4), damping (+8) and correction (+54) are independent.
  `AngularMotor.FromPosition` takes the live `RagdollMotor`; `C25BC0`
  uses symmetric bounds from MaxForce even if MinForce differs.
* `BallSocket` adds the three linear rows of atom 5, method 1. Pass
  the decoded +4 factor and a nullable impulse limit. `LinearJacobian`
  uses the accumulated impulse for clipping. `Breached` tests strictly
  above 99% of the limit; report once per run of capped rows in export
  order. The residual uses solver +50 as its separate export scale.
* `AngularConstraint.RagdollJoint` compiles the three motor, three
  friction, twist, cone and plane slots of a `B64E80` joint. Append
  `BallSocket` for the final three. Keep `RagdollJointState` between
  solves. The motor goal uses the second body's unmodified basis and
  the target written by `BF07E0`. A skipped cone row preserves its
  previous result and offset. The plane uses the complementary angle.
* `AngularConstraint.Contact` compiles an independent frictionless
  point of atom 25. Preserve `ContactHistory` across steps: compilation
  changes the offset, export changes the impulse and residual. Code zero
  means no impulse cap. Even a disabled point has a row and an export.
  `C26630` reports each saturated point individually.
* A capped point at the very start of the schema stream needs special
  handling. On breach, `C26672` writes the properties pointer at stream
  +20, overwriting the first normal's X/Y **before** `C266F6` reads it.
  Pass `firstInStream` and the observed `properties` address to `Export`.
  This affects the residual, not the current impulse or body motion.
  Replaying 64 batches at three other bases changed seven residuals per
  relocation while every solver pass and writeback stayed identical.
* For a point with property flag 2, call `AngularConstraint.Pair` with
  the preceding point first. Append the two `Rows` together. Both
  residuals use incoming velocities. `C139A4` either applies both
  impulses or updates one, retaining the other's previous total.
  The first cap replaces its diagonal denominator before `C2475A`;
  the second point skips the cap load entirely. The resulting schema 21
  has neither individual clamping nor point breach reports. This rule
  applies to the solver, independently of fresh-point impacts.
* `AngularConstraint.Friction` takes the whole manifold and the previous
  point results. The limit depends on the sum of those impulses and the
  mean coefficient, divided across solver passes. Append the returned
  block after all point rows when non-null. Persist `FrictionHistory`
  through compilation and `ContactFriction.Export`; solver +5C controls
  error correction and +58 controls export. Flag 4 recomputes the mean
  radius. Coincident points can retain that flag and use two tangents
  without spin. The three-axis solve limits spin before rescaling by
  radius, and rounds its limiter differently from the two-axis solve.
* With a rolling coefficient, use the overload with `out rolling`.
  Append that block **before** the tangents. `RollingHistory` stores
  the upper 16 bits of each float, not IEEE half values. Export its two
  errors with the iteration duration, independently of solver +58.
  Changing the tangent basis clears both pairs of cached errors.
* Use `SolverIsland.Order` on resolved constraints before compilation.
  Build `JointRow` entries in that order and keep the runtime slot of
  each active row. For each outer iteration call `Microstep` for every
  pass with the same initially zero scratch array, then `EndIteration`.
  Export joint results from `States` before `SolverMotion.WriteBack`.

For live wrappers, keep `manager.Ragdoll(i)` and update its `State`
from the previous physical drive. Set `GraphInput.Physics` to a
`GraphPhysicsInput` with a shared `RagdollStepListener<RagdollGraph>`,
world identity, current bodies and cache availability. `Step` now
performs the gated capture and registration, including on pose reuse.
`LastCapture` persists until replaced. Dispatch the listener after
the manager, before the next animation frame:

* In `Before`, `graph.BeforePhysics(fraction)` returns the `AC6FB0`
  input. `BCA8C7` interpolates from the previous publication weight to
  the current one. The caller supplies the substep fraction and delta.
* In `After`, call `graph.PublishUndriven()` for `+C6 == 0`. This is a
  **second publication phase**. `BCAB40` blends at the current weight
  whenever the older pose is active, with no request cap. Otherwise it
  copies the current pose, using the character frame for an empty pose.
  It restores character scale and reads the buffers, not the private
  foot solve. It updates `manager.Character(i)` and invokes the
  registered `TransformSink` before returning `Pose.Locals` for scene
  writeback. An empty prefix still sends the transform.

For an enabled powered or all-bone rigid writer on a direct clip state:

* `GraphPublication.BufferedDrives` and `OlderDrives` expose independent
  copies of the prediction palettes. Reuse retains both. The wrapper
  has two allocated buffers, so a missing older pose means a cleared
  table for route selection.
* In `Before`, use `graph.Drive(fraction, delta, mode, fallback)` for
  an initialized driver with dynamic bodies. A zero
  step preserves the incoming mode. Positive `AC8590` takes track 7
  from the current buffer, using the fallback if the writer omitted it.
  For positive full steps pass `motors` and `recovery` as well. The
  powered-only route requires coverage on every ragdoll bone
  and attached ragdoll or limited-hinge joints. `Targets` exposes the completed
  animation and the commanded local pose in physics units.
* For rigid and powered states on one rig, also pass `bodies` on every
  full step. Use one dynamic body per bone in skeleton order
  and stable drive tracks across substeps. The graph retains `RigidController`
  across publications. Apply `drive.Rigid.ApplyVelocities(bodies)`
  before world integration. For an asynchronous capture the controller
  still reads the actual body origin and end-of-sweep motion.
* In `After`, use `graph.PublishDriven(bodies, recovery, out animation)`
  with one persistent `RagdollRecovery` per wrapper. `animation` is the
  temporary input to `AC8B80`; the returned pose includes insertion.
  An empty direct pose skips the control copy at `BCAC41`. An empty
  **interpolated** pose can still carry powered controls.
* To release into a bare clip, set `recovery.ReleaseDuration` and pass
  the full current `characterLocals` to `Drive` through reactivation.
  `OlderPoseActive` distinguishes an older pose without controls from
  a cleared buffer. Each inactive step refreshes `SavedCharacter` (+A8)
  and sets `NeedsPlacement`. The post-step local `Snapshot` (+A0) is
  taken once. Only an actual fade discards the world cache.
* On re-entry to the same attached instance, replace the incoming body
  frames and velocities with `Reactivation.Frames` and `Reactivation.Bodies`
  before applying drive writes. Release resets controller history on the
  next rigid step but preserves C9 and the blend clock. The placement
  refreshes are requests in a locked world; automatic removal is disabled.
* Carry the body velocities between `PhysicsClock` substeps. Sample
  asynchronous bodies at the incoming current time for registration
  and the final current time for publication. A zero-delta callback
  can still place the bodies, even on a bare clip, without advancing
  either blend clock. `AC8B80` chooses release by C7/C8 independently
  of the placement flag C4.
* For a free-body control experiment retain one `FreeRagdoll` per rig
  with type-1 motions, phase 255, in skeleton order. Use `Snapshot` for
  registration, pass `Bodies` to `Drive` and call `Apply(drive)` once
  per callback, including zero steps. After **all** callbacks for a
  positive step, `Advance(step, gravity)` each island in reverse order.
  Supply a fresh `Snapshot` to `PublishDriven`. These islands have no
  contacts or solver constraints: the controllers write velocities and
  motor commands, but only the velocity writes move these bodies.
* Use `JointRagdoll` with the same `RagdollIsland` call sequence for
  constrained type-3 bodies. Supply the inverse inertia and mass for
  each body, one `JointSettings` per child in body order and the **same**
  `RagdollMotors` used by `Drive`. Give each `MotorConstraint` its own
  runtime (80 bytes per hinge, 128 per ragdoll). The solver writes the
  results there, so motor toggles clear the correct subset next time.
  `B64E80` initializes the ragdoll target to identity before the first
  powered write. Parents precede children; body zero is the root.
  Direct `Advance` covers one damping class, phase 255, position motors
  and method-1 sockets.
* For type-3 phases 0–15 register each independent `JointRagdoll` in
  `RigidIslands` with `flags32:5`, body indices in skeleton order and
  actual entity IDs. Retain one `PhysicsSelection` for the whole world.
  Call `ApplyDrive` instead of `Apply` on every callback, including
  zero steps. `B4AFF0` tests the requested activity bits before each
  linear and angular setter. The first write to an island with no
  active request resets just that body's counters and calls `B61EA0`.
  The island may still be active with a pending sleep. After all
  drives, call `AdvanceJoints` once per positive interval: it prepares
  activity, advances the selection, runs active solvers in reverse slot
  order and queues sleep using the minimum returned by `B889C0`.
  Supply motion radii and the decoded deactivation thresholds. The
  `sleepingLive` fixture uses deliberately permissive thresholds,
  independent wake requests and two separate rigs without contacts.
  `sleepingSupport` adds fixed capsule obstacles. `sleepingInternal`
  uses mixed sphere and capsule contacts within each skeleton.
  Share the `RigidAgents` instance with `RigidIslands`. After each
  positive step, refit and dispatch only `Active` islands in current
  slot order, then process only their tracks. Keep inactive agents,
  feature IDs, countdowns and manifold histories intact. A waking
  island solves with these records before its next narrowphase pass.
* Optional `RagdollPatch` entries attach a body to fixed accumulator
  zero or to `Partner`, another zero-based body in the same island.
  Refresh `Points` in world coordinates after `Apply` and before
  each positive `Advance`. Preserve patch and slot identities.
  Each body's joint precedes its supplied patches before priority grouping.
  Supply points, friction settings and initial histories;
  subsequent solves update those histories in place. The live fixture
  supplies planar samples; it does not discover collisions.
* Use `MarkNew(slot, restitutionByte)` and `RequestFullManifold` to
  request `B8D310` processing on the next positive step. Entry requests
  are consumed once, before testing that entry's priority. `ContactObservers`
  receives world, body and partner notices in that order; only new points
  carry a separating velocity. First/last refer to all slots, not the
  subset notified. The initial velocity uses damped world motion and the
  accumulator center before solver gravity. Observers are passive.
* For restitution bytes above 38 set `JointSolver.ImpactThreshold` from
  world `+C8` → `+80` → `+70`. `B8D5A0` selects the separate impact
  response only when separating speed is strictly below the negative
  threshold. `ContactImpact.Solve` takes a point and a dynamic
  accumulator against a stationary fixed body. `JointRagdoll.Impacts`
  exposes the contact impulse and both world and core velocities.
  Later points see the updated velocities. `B88E08` and primary row
  compilation interleave: `C23041` uses angular velocity at that entry,
  even if a later impact changes it again. Priorities 4 and above still
  compile after the full traversal. Both moving bodies receive the
  immediate response before the next point. The live comparison excludes
  modifier chains.
* `RagdollPatch.InitializePoint` also accepts a decoded impulse cap for
  an isolated point. `C27DF3` scales the full impulse before the cone
  test; the sliding branch limits the normal and its correction separately.
  `ContactImpact.Breached` retains any violation. `B8D663` dispatches one
  immediate report per breached impact, independently of later solver
  export. Impact initialization clears impulse and offset but preserves
  the previous error. Apply the returned velocities before the next point.
* For the isolated immediate response pass `ImpactModifiers` to
  `InitializePoint` with the current body rotation and atoms in chain
  order. `B8CF20` applies them before solving; `B8D030` unwinds them
  in reverse after recording the impulse. Atom 30 suppresses initialization
  only at the head. Atom 26 uses a **single** velocity snapshot even
  when repeated. Atom 27 scales the diagonal in the body frame, which
  can differ from the accumulator basis. Atom 29 adds `v - dot(n,v)*v`
  to the second velocity. Atom 31 shifts the arm and corrects linear
  velocity using the incoming and outgoing angular velocities. Read
  `FixedLinear` for the accumulator-zero residual; the fixed body does
  not receive it. This comparison stops before modifier schema generation.
* For two moving bodies use `RagdollPatch.SeparatingSpeed` with their
  **world** velocities and accumulator centers. Pass the second accumulator
  as `partner` to `InitializePoint` (matching body inverse masses).
  `ContactImpact.SolvePair` uses each accumulator's own angular basis.
  Supply `ImpactModifiers.SecondFrame` and `ImpactModifier.Second` for
  independent mass factors and center shifts. Apply `Second.Linear` and
  `Second.Angular` to the partner body and `Second.Linear` and
  `Second.CoreAngular` to its accumulator.
* For capped support, set `ContactNormal.ImpulseLimit` to the decoded
  nonzero byte or null. Supply `RagdollPatch.PropertiesAddress` for a
  leading schema-19 breach (see the stream alias above). On a notified
  point, `B8D53D` and `B8D85A` clear pairing if the **previous** point
  has a cap. Skipped points retain their flags. Read `Paired` again after
  `Advance`. A cap on the second point alone can still limit its immediate
  impact even though the pair solver ignores that cap.
* `ContactManifold` retains point IDs, properties and pair adjacency
  for one collidable pair. Pass the bodies in manager order, keys
  leaf-first, and indicate reversed agent order with `flipped`.
  `Add` returns `65535` after an observer rejection, including the
  corresponding `Remove`. The highest vacant ID is reused; surviving
  slots compact stably. Read `Slots` again after each operation.
  Supply the collision input `+89` as `fast`. `ContactListeners` visits
  the world first, then the bodies in agent order on add and manager
  order on remove. This includes rollback of a flipped add. Lists run
  backwards, preserve duplicates and compact nulls. The same `ContactEdit`
  carries material edits, `Delay` and `Reject` through all add listeners.
  Only accepted points commit `ProcessCountdown`. Fast initialization
  checks the edited restitution and the remaining body listener counts.
  `HavokByte` encodes friction and decodes the common 256-value table.
  `TryReserve` checks the proposed count against `Limit-2`; `Add`
  checks the existing count including reservations, without consuming
  them. Capacity failure returns `65535` **before** attachment or notices.
  Release reservations with a matching negative delta. With no keys or
  reservations, 255 points fit (slot 255 is the vacant-ID sentinel).
  `IdCapacity` starts at eight and doubles under the exact-size allocator.
  `Capacity` belongs to the atom and can shrink while the ID array stays
  external. `AllocationBytes` includes the TLS heap bucket rounding.
  The manager comparison supplies collision candidates, heap blocks,
  owner callbacks and listener policies. It covers up to three shape
  keys per side. Setting a cap during the add notice also prevents
  pairing of the next point at `B8CDA7`.
* For changing support use `new RagdollPatch(body, priority, manager)`
  with one `ContactManifold` per dynamic/fixed pair. Insert and remove
  points on the manager between steps. Refresh retained `Geometry`
  there. A positive solve reads the current slots and writes history
  back to their owners. A zero-only frame can still change membership;
  it does not consume pending solver callbacks. The fast initialization
  leaves the fresh bit set without requesting a callback by itself.
* For primitive bodies after a positive `Advance`, compute shape
  `SweepBounds` at `Frame.Current` with **half** the collision tolerance.
  `BodyRefit.Create` takes that box, the motion, the body radius and
  the **full** tolerance. `Encode` uses the collision input grid to
  write six current keys, six expansion bytes and their shared shift.
  The original box survives even if the body radius is too small to
  enclose it. The expanded box is not the current box.
* Share one `JointReports` across islands in a world. `Batches` receives
  immediate impact reports, then the island's mixed socket and point
  reports in export order. `Breaches` is the joint-only view of the latter.
  Separately, `C231D7` queues violations
  when the angular-corrected squared pivot error exceeds world +3E8.
  Call `Drain()` once after all islands and collision processing on
  each positive step. `Queued` counts every offer; only the first 128
  reach `Violations`. Listener lists run backwards and preserve
  duplicates. The tests use observers without callback-side mutation.

The live comparisons keep the bodies in the same world through both
callbacks and supply the `BD72C0` temporary pool. `freeLive`,
`jointLive`, `sleepingLive`, `sleepingSupport`, `sleepingInternal`, `sleepingBridge`, `sleepingPair`, `sleepingSeparate`, `groupedRigs`, `rebasedClocks`, `rebasedWorld`, `rebasedRigs`, `jointReports`, `contactLive`, `contactCallbacks`, `limitedSupport`, `movingContacts`,
`changingContacts`, `growingContacts`, `refitContacts`, `sweptIslands`, `linkedIslands`, `islandMerges`, `islandActions`, `islandSleep`, `agentWake`, `sleepWorld`, `smallIslands`, `sleepMerges`, `islandSplits`, `splitActivity`, `splitGrouping`, `splitConsolidation`, `joinedIslands`, `joinedMixed`, `warmIslands`, `separateIslands`,
`sphereDiscovery`, `supportCluster`, `articulatedSupport`, `capsuleSupport`,
`internalContacts`, `mixedContacts`, `constraintStorage`,
`listenerSupport`, `responseSupport`
and `impactSupport` carry the initial bodies
across frames; the other cases supply new snapshots.
The zero-force comparison uses zero delta for full-route calls. The
motor comparison uses positive steps throughout, including transitions
to and from zero force. It verifies commands through `BF07E0`, not
constraint solving or body migration.

`AC9350` maps the reference-completed animation before converting the
result back to local space. `AC9010` scales translations by character
scale X times the reciprocal at `+325BB84`; this is one float32 step
above the controller conversion constant. `BF07E0` writes the mapped
rotation composed with the joint frame. The passive route can leave
previously enabled motors and their targets in place.

For a limited hinge, supply both `Frame` and `SecondFrame`. The
command is `Hinge.Angle` in radians. `BF0897` converts both bases to
quaternions and removes the swing of local X before extracting signed
twist. `AA4A50` uses distinct near-parallel and near-opposite branches.
A disabled hinge preserves the last angle.

`RagdollHardDrive.Apply` uses a full animation pose, a forward mapper,
and active body sweeps in physical bone order. A unit track-8 mask
alone does not override an assigned motor. Unassigned bones take their
world targets from `BF17B0`; track 9 supplies absolute Havok-space
positions and rotations directly, even on motorized bones. Protected
bodies receive no command. `SweptBody.Keyframe` computes linear velocity
at the center of mass and shortest-arc angular velocity using the new
inverse step. Body motion types are assumed to match the assignments.

Use `RagdollHardDrive.Locked` for an attached, locked world with an
explicit bone-to-body map. `AC7942` reads the keyframe flag by **body
slot** when requesting a change of motion type. `AC8140` instead
visits **bones**, resolves the mapped body and sends velocity writes
in that order. Apply every write, including repeats. `Operations` are
queue requests; a refresh request follows an immediate quality-9 write.
`Changes` uses the original motion types, before queue execution.

Motion settings, proxy bodies, ragdoll links and TOI bodies take
`HKX2.MotionType` directly. `MOTION_DYNAMIC` requests dynamic motion;
`MOTION_BOX_INERTIA` identifies the concrete box motion. The native
check reads the enum tables at `19EE360` and `19EC4C0`–`19EC510`.

Call `RigidIslands.QueueDrive` with handles in body order for the locked
pass. Apply velocity writes before `Drain` or `DrainJoints`. For explicit
requests use `QueueBody` with `RigidRequest<T>.Motion(body, type)` or
`RigidRequest<T>.Filter(body)`. Motion defaults to `EntityActivation.Activate`
and `FilterUpdate.FullCheck`; filter updates default to a full check and
`CollectionFilter.Process`. A `Moved` request takes only the body.
Supply `RigidServices` for unlocked dispatch. `InWorld` gates only 19;
4 and 23 reach their handlers even after detachment.

`B7F9C0` takes the ordinary queue out of service, drains the sorted
merge pairs first, then walks the detached records in insertion order.
`Dispatch` may queue body requests. By default `B80139` runs the nested
batch after releasing the current reference and before the next sibling.
`Pending` counts live entries; `OperationCount` models world `+F0`,
including increments left by nested calls. A subsequent outer drain
clears these even when `Pending` is zero. Keep merge and release
observers read-only. Nested pair offers are unsupported.

For operation 23 with automatic dispatch enabled, set
`MovedServices.AtUnlock` to the body handlers. `B4DDC6` calls `B5C3E0`
after the flush and **before** releasing the parent. It clears `+F0`
on each nested entry. With world `+100` set, leave `AtUnlock` null:
a queued parent falls back to `B80139` and can leave `+F0` positive.

For active box motions, keep a `RigidMotionState`
per handle and use `world.ApplyMotion(request, selection, services)`
directly or as `RigidServices.Dispatch`. Supply the current selection
and a filter entry observer. `Current` is the writable motion
slot; keep the same state object when writing a new sweep or velocity.
`B61450` saves the dynamic slot and the **current** quality, then sets
keyframed quality 1, unit gravity and zero inverse mass and inertia.
Restoring the box keeps the live sweep, velocities, phase, damping and
limits. It restores the saved quality, gravity, inverse properties and
history vectors, resets both counts and installs the world selection
bits. A generic dynamic request on an existing box replaces only those
bits and refreshes the filter. A keyframed body without a saved motion
stays keyframed. Even no-op requests notify world then body.

For a moving capsule with fixed box or capsule overlaps, supply
`MotionServices.Fixed = new FixedRefresh<T>(sweep)` and the corresponding
read-only observers. Without it, supply only unlinked bodies with empty
overlaps. `RefreshBody` also runs a standalone filter update and accepts
a new moving filter word and quality. `FullCheck` queries the published
sweep; `ExistingOnly` only scans existing links. With `CollectionFilter.Process`, `Retained` observes
`C05C10` for each matching nonzero pair quality. A different nonzero
quality appends the agent's pair **after** the unmatched overlaps, then
tears down the link immediately. Recheck the swapped slot. Dispatch the
entire offer list only after the scan. This also recreates changed links
in mode 1. `linkedConversions` uses the real manager factory and empty
manifolds, moving quality 1–9 and quality-0 partners. Use no materials
on this path. No narrowphase, pending TOIs or solver steps in this fixture.

For conversions with contact constraints, register one moving capsule
on its own island and fixed boxes with unkeyed materials. Use the same
`FixedRefresh` and pass the current type-3 motion to `CapsuleBoxManager`
on each discrete class-1 visit. `FixedMasters(body)` gives contact
constraints in priority and unsigned partner UID order; ties preserve
attachment order. Keyframing to quality 1 drops the fixed links, removes
the points and shifts the master entries. Restoring dynamic motion
with a full query creates new managers. A matching quality retains
the point IDs and process countdown. A change to quality 9 reopens
these pairs at class 3 with empty manifolds.

`solvedConversions` continues from the last discrete visit with physical
integration. Use `Prepare()` for admission and `IntegrateFixedSupports`
once per admitted interval, with the same motion states and selection
used by `ApplyMotion`. The **master count**, not the number of links,
selects free integration or the constraint solver. The managers retain
normal and friction history. Refit and publish the expanded bounds with
`AxisSweep.UpdateContinuous`, dispatch removals and additions, then call
`agents.ProcessFixedSupports` with the updated `MotionSlot` and class-1
`GskDiscrete` settings. This track feeds the next solve. Use one awake
body per island, phase 255, damping class zero and no pending operations.
The keyframed intervals have no links. The fixture supplies velocities
for departure, return and settling, and uses fixed positive intervals.

`timedSupports` runs the same bodies under the serial `104AF64` loop.
Pass `Prepare` through `ContinuousPass.Memory`, integrate on admission,
and publish and process the track in `Collide`. Use the collision
interval passed to that callback. Call `FinishFixedFrame` once after
`AdvanceContinuous`, including when the marker needed no integration.
The fixture applies conversions and external velocity writes at frame
boundaries, before the clock runs. The layer lookup is null.

For `DebrisSimpleToi` against fixed boxes, also supply `PredictiveSupports`
to `ProcessFixedSupports`: class-2 levels, dispatcher maximum velocity,
allowed penetration and each fixed `GskBody`. Use the same `ToiQueue`
and `SimpleToi` across markers. `MotionSlot.Toi` supplies the current
moving input. Write the response back to the persistent motion, then
call `SimpleToi.FinishDrain` from the clock's matching callback and
`RecheckFixedSupport` for each deferred link. Pass the response interval
and class-1 distances, including on a frame with no new integration.
The next positive solve uses the resulting contact masters.

`impactSupports` switches quality before departure. In these schedules
every new `B6E1B0` started with an empty queue, even after a marker
retained multiple offers. The intervening drain either handled the
impact or cancelled its siblings. A final filter refresh silently
discarded the four records still pending at the end of the schedules.
This explains why the normal crossings here did not need the filter's
manager purge. It does not cover arbitrary world edits between markers.

`fullSupports` exercises one live class-3–6 link through successive
steps. Use `PredictiveSupports` with the actual pair class and pass
`QueryFixedImpact` as the `FullToi.ImpactQuery` service. It runs class 7
on the sampled transform with damped velocities, before sweep shortening.
Pass the persistent patch to `ResolveSupport`, including critical limits
for priority 5. Invalidate the separating plane, publish the reintegrated
bounds and run `RecastFixedSupports` at the original quality over
`ResponseInterval`. This recast can enqueue another impact in the same
solver interval. The tests use a supplied 32 KiB workspace and no
rolling friction or impulse caps.

With multiple fixed boxes, pass `supports: agents` to `ResolveSupport`
and use `QueryFixedImpacts` inside `ImpactQuery`. `10D962E` and `10D6522`
both call `C03870`, which preserves moving link order (`C03930` sorts
only fixed collidables). The first visit refreshes every eligible manifold
at the sampled transform. Only then read `FixedMasters`: some links have
no points, and the master list can differ from both query and track order.
The contacts share one accumulator, priority stream and solver scratch.
Invalidate every affected plane before the remaining-interval recast.
`multiSupports` uses common critical limits. Its 201 critical checks
passed on the first scan; retries with multiple fixed contacts remain
unverified.

On always-active free islands, build `RagdollHardDrive.Locked` from
the current `state.Body.Motion` sweeps and `state.Settings.Type` values.
`ApplyFreeDrive` queues the requests and writes velocities in bone order.
Drain with `ApplyMotion` using the **preceding** selection. Then call
`IntegrateFree` with `b => state(b).Body`, `b => state(b).Settings` and
deactivation disabled. The same `IslandMotion` survives both conversions.
Untargeted bodies retain velocity between substeps. With `PhysicsClock`,
use the listener delta for the hard drive and the rounded interval for
`AdvanceFree`. Keep the returned driver state across callbacks. A zero
callback with `+C4` clear updates the drive flags without writing bodies.
After the last callback, **even on zero-only frames**, call
`FinishFreeFrame` once. Supply the layer word resolved through body `+18`
or null. Only keyframed bodies outside layers 8, 32 and 33 are eligible;
linear and angular velocities are tested separately, in that order.

After an external transform write to an awake primitive, call
`ApplyMoved` directly or dispatch queued `Moved` requests to it. Supply
the current motion, `MotionRadius` and the continuous world's `ToiQueue`
(null for discrete). Both paths invalidate each slot-10/12 or discrete
capsule-pair link twice and invalidate the cached integer box.
`10D5F40` cancels matching TOIs
**forward**, rechecking the swapped tail at the same slot. `B6D390`
then publishes a one-body batch using the current keys even in a
continuous world. Handle the optional flush after publication.

For a fixed box with moving partners, supply `FixedActivity` and
`SortKey` (normally `sweep.SortKey`). `C03870` sorts a **copy** of
the links by the opposite unsigned broadphase key. Equal keys can swap.
The original link slots and track stay intact. Fixed bodies with no
activity request receive inactive notices but never auto-wake. During
the reverse traversal, remove a listener by setting its slot to null;
appended listeners wait for the next traversal. Set `MovedServices.InWorld`
to check attachment at the terminal call. A detached body returns before
invalidation and flush, even if the request was queued while attached.
The fixed-box tests supply the links and a sweep without crossings.

On an unlocked graph reactivation, pass a `moved` callback to
`RagdollIsland.Apply`. Call `ApplyMoved` for that body immediately:
the new transform and collapsed sweep are visible with the **old**
velocities. Earlier bones already have their placement velocities;
later bones still have their old transforms. In `Publish`, encode the
current keys and call `AxisSweep.UpdateDiscrete` for that one handle.
Dispatch removals and additions through the same `RigidAgents` used
by the island solver. The discrete path checks **640 bytes per addition**
after removals, even requesting zero bytes if all raw crossings cancel.
The continuous integration path checks 1,024 and skips an empty result.
This placement path covers moving capsules and fixed capsule supports
without pending merges.

Share `AxisSweep.Memory` with `MovedServices.Memory` and any other
sweeps in the simulated process. On a discrete reservation refusal,
`B6D801` sets the flag after removals and skips additions. Remaining
placements still run. With the flag set, `B6F0D6` exits after the first
link's two invalidations, then the body still publishes its bounds.
Success on another reservation does not clear the flag. On the continuous
path the allocator supplies any `Fail()` side effect. Check `Failed`
after each island's `UpdateContinuous`, even if it made no reservation.
Return false from `ContinuousPass.Collide` on failure. In `Refresh`,
call `Recover()` when memory is restored, then `RefreshFixed` before
retrying the interval. The tests supply recovery at `B57A30`.

For an intact rig with deactivation, pass the same callback to
`RigidIslands.ApplyDrive`. Set `MovedServices.AutoWake` to the current
selection when world `+156` is enabled. After publishing bounds,
`B4B240` tests requested activity, including a pending sleep. If it is
zero, auto-wake resets the writer's counters and requests activity.
`InactiveMoved` then visits the world's `+208` listeners in reverse
through slot `+10`, even if auto-wake already requested activity.
With auto-wake disabled, listeners see the old counters before the
first velocity setter requests activity. The physical island changes
lists during preparation.

With an outer lock around the listener loop, use `ApplyLockedDrive`
on each intact rig. At unlock, call `Drain` with `RigidServices.Dispatch`
forwarding `Moved` to `ApplyMoved`. These requests retain body handles.
The entire listener's transforms and velocity writes are already visible
when the first body publishes its bounds. A setter may already have
requested activity, suppressing the inactive-body notices. Drain even on
zero callbacks, before preparing any positive step. The fixture supplies
the lock boundary; it does not infer a lock from the presence of a graph.

Retain a `RagdollHierarchy` for each initialized rigid controller.
Supply current body origins, local centers of mass, end-of-sweep
motions, expanded controls and optional gains in **body order**.
`Step` takes physical locals in **bone order**. Equal counts bypass
the map even for a nonidentity mapping; unequal counts use the last
mapped local for each body. Set `reset` to copy the current motions
into the history before calculating the next targets.

`RagdollHierarchy.Create` reproduces `BF0BB0` from bone parents, body
indices and the initial body motions. With unequal counts the parent
of each body is its nearest mapped ancestor. Equal counts copy the
bone hierarchy directly. The overload of `Step` without controls
uses the constructor's single default palette entry. Construction
seeds history immediately, even when body velocities change before
the first step.

Call `RagdollActivation.Initialize` when the driver requests placement
(`+C4`). Without a release snapshot, the output prefix is completed
from reference. With a snapshot, current character locals replace that
input, and positive steps restore velocities from the saved frame and
locals. `BF45A0` differences body origins, not centers of mass. Only the
current pose uses character scale X. Reusing an instance preserves its
controller history; changing instance identity seeds a new controller
from the newly placed bodies. This path assumes an unchanged skeleton,
one attached dynamic body per bone and a locked world; the comparison
stops at the operation-23 refresh requests.

`World` propagates raw animation through parents. Hierarchy gain
blends each target toward the same local attached to its physical
parent. `History` stores these target centers, orientations and rates.
`Writes` contains the resulting velocities after damping, acceleration,
velocity and position feedback, and snap toward the raw animation.
An unassigned control skips the body; zero gain still applies damping.
The optional stress value is written only for nonzero snap gain.

`RagdollRigidDrive.Step` runs the positive `AC6FB0` path on a full
animation pose with rigid or powered tracks, including fractional
contributions from transitions.
It requires one dynamic body per physical bone, in skeleton order,
and attached joints. Supply the `+90` world cache
in game units when present. During blend-in the driver converts that
cache to locals relative to track 0, blends toward the mapped animation
and then converts translations to Havok units. Missing cache skips the
fade. `Elapsed` is the rigid blend clock at `+BC`, distinct from the
release clock at `+C0`.

For fractions in [0,1] an overlap removes the rigid assignment **and**
leaves the powered gain at zero. Only surviving rigid assignments keep
the controller active. Losing the last one sets `ResetPending`; the
next active step seeds history from current body motion again.

For gaps in either palette that leave a bone uncovered, or for explicit
keyframes, supply locked-world `links` and `qualityMask`. `Hard` includes
the queued commands and hard targets. `ApplyVelocities` applies hierarchy
writes first and hard overrides last, without changing controller history.
Reconstructed targets use the post-blend physical pose.

For populated controls, `RagdollDrivePlan.Select` takes the current
and older `RagdollControls`, publication weights and substep fraction.
Use `null` for a missing older output; for a cleared one pass empty
controls and `olderPoseActive: false`. `BDA2C0` checks both outputs
before blending. With the default global byte, only an active powered
track with no assigned nonzero force and no rigid, keyframe or target
track allows `AC8590`. This route uses the current controls directly.
A cleared older output can therefore select `AC6FB0` without blending.

`Advance` covers a disabled driver, nonpositive steps with `+C4`
clear, positive zero-force drive and release without automatic body
removal. Release snapshots the character frame and full locals.
`RagdollLinks.LockedCommands` returns queued dynamic motion requests
and ordered constraint toggles using the still-current motion types.
The fixture stops at the world queue and constraint setter. Rigid
velocity and motor commands are verified before world integration.

`RagdollMotors.Apply` implements the motor setup at `AC90E0`. Supply
expanded controls and per-bone gains. The constraint index is the mapped
body index minus one, so body zero has no parent constraint. Keep the
same joints and runtime blocks across updates. A change in motor enable
also toggles friction and clears 16 bytes of solver results per axis.
Ragdoll joints visit axes 1, 2, 0. Only type-1 motors receive a write;
the gain scales the upper force limit, leaving the lower limit intact.
`Active` counts enabled joint visits even if no motor accepts the write.

For the enabled post-step driver use `RagdollRecovery` with the
ragdoll-to-animation mapper. `Insert` takes the body snapshots **after**
physics, character frame, temporary animation pose, rigid and powered
fractions and the current world-from-model mode. `AC8B80` refreshes
the world cache even when `+CA` or `+CB` blocks insertion. `ACA440`
maps from that cache using the **current** animation locals for locked
translations and unmapped bones. A short pose uses reference locals
for the missing tail. Mode 4 uses the current physical root with the
incoming track's scale X broadcast to all axes.

Insertion restores the original local scales after replacing or
blending the pose. A partial drive does not by itself imply a partial
pose: `ACA98D` blends only when one fraction falls and the other is
zero, or both fall. `Release` snapshots the mapped locals once before
testing the duration. While `elapsed < duration` it frees the world
cache and blends **including scale**. At the exact deadline it returns
the animation, even if this was the first release call.

For powered mode 2, also pass the animation-to-ragdoll mapper to
`RagdollRecovery`. With all three indices set, `ACA618` maps the
reference-completed animation into the physical skeleton. `ACA66E`
aligns those three points with the refreshed cache, using the full
rotation and unit scale even for an empty local prefix. A rigid-only
drive or a missing index skips alignment.

The comparisons supply dense prefixes, simple mappings and body
snapshots. Require a fully
defined destination for release: `AC9DD0` does not initialize its
model-space scratch for uncovered bones. Growing a prefix beyond the
snapshot and chain mappings during insertion are unverified.

Trigger and prediction rules:

* `BE03D0` reads raw control time `+10`, even with a trimmed head or
  enforced duration. It divides speed by enforced duration before
  multiplying by trimmed length. Equality belongs to the forward side;
  reverse playback searches strictly earlier cues. Acyclic triggers
  participate without clamping. The result can be negative. No active
  trigger gives `float.MaxValue`. This is a prediction limit, not a list
  of delivered events.
* `ActiveHorizons` uses the last copied playback speed of each live
  generator, including fading sources and nested children. `BE0460`
  walks active records, `ACE3B0` resolves the instance and `BE04BB`
  reads the generator field before the next binding update. Do not use
  the target state's rate, mapped step or current graph variable instead.
* `MotionClip.Triggers` includes `Cue.Silent` entries. These shorten
  prediction without entering `MotionClip.Cues` or the FIFO. Supply the
  trigger time separately from the sync point: relative markers can use
  different end times for the two purposes. `SkyrimProject` retains both.
  In 3,432 live scans, dropping silent markers would delay 615 deadlines;
  inspecting just the first clip would delay 970 (overlapping counts).
* `BCEDB0` subtracts frame time from both offsets. When a usable pair
  still covers the frame, the ordinary path skips update and generation.
  Otherwise it swaps the buffers. With default settings and distance
  prediction enabled, the engine scales 3D distance by `80 / radius`
  for nonzero radius. Above 400 units, prediction ranges from .08 to
  .25 seconds at 800 units. A nearer or equal trigger deadline shortens
  it to deadline minus half a frame. The resulting future offset must
  exceed `1.25 * frameDelta`.
* `BCC2C0` selects bone counts separately using **horizontal** distance
  and inverse node scale. Each passed threshold compares its count to
  the original capped request, taking the larger. `BoneLod` entries
  use squared distances in saved order. `Force`, `AllowPrediction` and
  `UseDistance` describe the tested effects of update bytes `+2A..+2C`;
  `PredictionDisabled` is wrapper `+248`. Clearing `+2C` starts the
  prediction distance at `FLT_MAX`.
* With `UseDistance` clear and limit zero, `BCC3DA` requests one local
  only if the first mapped bone is strictly outside the scene bound.
  Supply `GraphFrame.RootOffset` as its world translation minus the
  bound center, or null for a missing slot. A zero request still needs
  tracks 0 and 1 on generation; return an empty local array. `BCC855`
  skips interpolation and preserves local slots and weights on that
  publication. When a later positive request interpolates with a
  zero-length buffer the resulting prefix can still be empty.

[The fixture](native_cadence.py) runs `BCD150`, `BCEDB0` and `BCF480`
with an active graph and a root node. It supplies clip records, graph
update and synchronous generator callbacks, scratch storage and an event
observer. It checks full persistent local poses, including untouched tails.
It does not select the manager's graph, run queued jobs or pump external
events through the caller.

#### Manager selection and animation subscribers

`GraphManager` runs independent `GraphBinding` instances in manager order.
Bind each player to its own exported event table. Pass one `GraphInput`
per wrapper with the same frame delta, its own eye offset and an optional
absolute character frame. Omitting the frame carries the previous publication
forward. `Updates[i]` is null on reuse; `Publications[i]` still contains
the character pose and transform event. Keep returned pose arrays immutable.

* `BC0680` updates all wrappers before sending animation events. Only the
  selected index (`+B0`) collects exported events; an out-of-range index
  collects none. At `BCD022` the selected project's name count filters the
  export, **not** the machine's internal dispatch.
* `BCF360` sends that list in order through **each subscribed wrapper**,
  using the receiving wrapper's actor. `AnimationDelivery.Recipient` identifies
  that wrapper. The game converts missing payloads to empty strings here.
  `SuppressEvents` (`+243`) instead clears the internal queue before dispatch.
* `AF0470` filters each batch by event ID and **payload object identity**.
  Reusing a single payload drops the duplicate. Two distinct payloads
  containing `"Left"` both survive, as do an empty string and a null
  payload. `BCCF7A` repeats the filter on the combined export list:
  the machines can receive a notification on successive passes while
  the subscriber receives it only once. `BCD037` masks the low pointer
  bit; `BCD05A` → `17EED0` substitutes the shared empty fixed string
  for a present payload with no text. The 18 additional manager schedules
  compare 648 passes, 990 machine deliveries and 390 subscriber calls.
  The `ADAE70` replay retains its separate FIFO policy.
* After delivery `BC0999` publishes all wrappers in order. With job byte
  `+2D` set and both queue services available, `BCB53A` calls `C41730` →
  `ACD1D0` for generation. This does not switch the graph update to `ADAE70`.

[The manager fixture](native_manager.py) runs two live machines with
independent controls and buffers. It supplies thread identity, storage,
string interning, job synchronization and observing subscribers. It checks
both generation routes against each other, including changing absolute
frames, prediction reuse and different event-name tables. The API covers
direct clip cuts and fades between looping clips, synchronized clip
pairs or one direct child machine with looping clip states.
The partial-prefix fixture uses cuts. Set `GraphBinding.BoneLevels` in native table order. Distinguish
`GraphPublication.Requested` from `BufferedLocals.Length` (last generation)
and `Output.Pose.Local.Length` (published prefix after interpolation).
On reuse the three can differ. Keep scene slots beyond the published prefix
intact. Reentrant callbacks and deferred manager queues are outside this
comparison.

For a character with foot info and a driver, set `GraphFrame.SceneFootEnabled`
to the global setting (`20C5B00`). `ActorUpdate.Apply` supplies `WrapperFlag`
from `+2E`. `BCEDFB` copies it to `+249`. When the setting is on, `BCF2FF`
also sends **frame time**, even on reuse, and masks the flag with the
last crossed `BoneLod.FootIk` byte. Force starts with that mask set;
disabling distance selection clears it on a non-forced frame.

`GraphPublication.Feet` describes the call on the temporary output.
`Reset` means `AD41C0`: this includes zero requests and interpolation to
zero locals. Only entries owning a solver release it and clear leg feedback.
Otherwise `AD2300` receives the **input character frame** on interpolation
(`BCCA33`) and the current generated track 0 on direct copy (`BCCC0A`).
The transform event still uses the saved publication world. The three-track
dispatch fixture reaches `AD234C` and returns before solving.

With `BCAE00` true, inspect `Feet` separately from the nullable `Output`:

* `BCC98D` exits an interpolated pass after updating weights, before
  either foot call. `Feet.Skipped` preserves solver feedback even when
  the current frame would otherwise reset the driver.
* `BCCB46` takes the direct path. An enabled pass can still run `AD2300`
  and copy the corrected prefix into character memory at `BCCC5A`.
  `CharacterLocals` exposes this copy. `BCCCB7` then skips the transform
  event and the caller skips scene nodes. Disabled direct passes reset
  the driver, as do zero requests at `BCCD00`.

`SceneFootDriver` takes the character's `hkbFootIkDriverInfo` and skeleton.
Keep one instance per character. Set `GraphBinding.SceneFeet = new(driver,
cast)` to attach it to the manager with a twelve-track output. A clip may
sit under one enabled `hkbFootIkControlsModifier` in a modifier generator.
The writer reads the preceding publication's feedback. A planted leg with
no hit can enqueue its ungrounded event before the wrapper pump. Generation
uses the final state after that pump.

`BufferedFoot` holds the generated control track. On interpolation,
`BCCD60` → `AED200` blends it with the older buffer at the pose weight.
`DriverInput` is this temporary track or the direct copy. An inactive
writer in twelve-track storage yields a zero fraction. The manager runs
the driver once per publication, including prediction reuse. Read corrected
locals from `Output.Pose.Local` and the temporary world from `FootResult`;
neither the prediction buffers nor `Output.World` receive IK corrections.
The single-leg live fixture supplies the changing writer gain, world hits
and storage. The quadruped fixture runs two 13-bone characters with separate
registered casters for the same actor. It varies uniform scale, visible
prefix, caster route and prior support, with both plane and narrow alignment.
Even when the prefix ends before the first ankle, all four legs can feed
the next writer. `liveQuadruped` supplies sorted candidates and shape/world
hits. `liveBoxes` supplies ordered candidates and box geometry instead.

For standalone replay call `Step` with a private local copy, the dispatch
record, the temporary track and a world ray caster. `Feedback` is the leg
array for subsequent writers. The [driver comparison](native_scene_foot.py) runs
`AD2300` both directly and via `AFEE20` with a sparse character table.

* Missing track 11 preserves history. A present track with zero fraction
  calls `AD42A0` → `AD41C0`. A steady positive partial fraction casts;
  a falling fraction fades without casting. `AF0820` scales even unit
  gains by frame seconds × 30 and clamps them.
* `AD2B63` uses the previous solve's weighted vertical error. `AD3F75`
  computes the next one after all leg writes. `AD325A` only replaces the
  solved ankle rotation with its filtered value if at least one of the
  filtered quaternion's XYZ components differs from the previous value
  by more than 0.75. `AD7100` takes the shortest angle for the limit.
* Supply `FootAxes.FromCharacter(data)` for partial or narrow alignment.
  Two legs use the sum of the previous contact normals. Three or more
  use the previous support plane or a narrow fit. The latter centers
  projected points before fitting the line (`AD6957`). With zero lateral
  width it uses the normals; otherwise it casts to either side. A missed
  probe leaves its temporary slot untouched. Supply `FootProbeScratch`
  to reproduce occupied slots; omitted slots start invalid. `AD41C0`
  clears the support points and invalidates the fit but retains normals.
* `characterScale` is sampled at solver construction from character `+88`.
  It scales foot ends, height limits, planting thresholds and ray lengths.
  The published planted flag still uses the original threshold (`AD2EFC`).
  Track 0's uniform scale is independent and sampled every solve. Skyrim
  scales the supplied local translations and root scale, then fills sparse
  holes and the missing suffix from the unscaled reference pose. It solves
  every leg but writes back only the prefix, marks it dense and reverses
  the track scale. Pass a writable `valid` span for sparse inputs.
* These rules differ from `hkbFootIkModifier`. The comparison covers
  Z-up poses, positive uniform world scale, independent legs, vertical
  offset, hip gain and supplied ray hits.

For a registered NPC controller, use `new SkyrimFootCaster(resolve).Cast`
as the ray callback. `resolve` supplies a `FootRayScene` per ray. Skyrim
installs `BGSFootIkRaycastInterfaceDB` at `54A7F6`; a cached character
lookup (`54AC90`) still refreshes the actor, race and controller at
`54B280` on **each** probe. Its scale accessor `54AEF0` returns one.

For multiple characters use one `SkyrimFootRegistry<T>` with stable character
keys. `Register(handle, characters)` preserves the first owner of a repeated
key. `Lookup(character)` allocates lazily in the lowest free slot, growing
the initial 50 slots by 50. `MarkDirty` does not force an existing lookup
to refresh. The next cast does. After `Remove`, resolve the caster again.

* `CopyGraphFlags` reads `bIsSynced`, `FootIKEnable` and `bLegCastResults`
  for each allocated character. `FootIKEnable` shares byte `+30` with
  `AnyHit`. `ClearHits` clears this byte only on occupied slots. Free slots
  retain all three flags, including across reuse by another handle.
* `ReadFlags` returns the **last** allocated character in manager order.
  `PreserveZ(handle)` instead uses the **first** occupied slot for the
  handle in storage order. A later hit cannot override an earlier miss.
  A null result means no match; the movement callers initialize it to false.
  Registration and flag copies are explicit serial operations.

Use `FootRayScene.FromReference(controller, get3D)` inside the resolver
when the handle or controller can disappear. A missing handle has neither
input. A non-Actor reference or an Actor without a controller uses the
scene tree: `1052030` checks the current node, then searches children in
order, depth first, skipping empty slots. The first collision object ends
the search even when its body is missing. Supply `new FootRayCollision(0,
null)` in that case. The fallback uses the object's world and filter group,
never a local cast. A valid controller bypasses `get3D` entirely.

* `CachedRaycastData` discards the modifier filter (`54B1E0`), converts
  the segment to Havok units and combines the controller's upper 16 bits
  with layer 43. `107CB70` sets the mask to `0x10002200E`.
* Share a [`SkyrimCollisionFilter`](../../src/HKSK/Simulation/SkyrimCollisionFilter.cs)
  through `FootRayScene.CollisionFilter` when replaying multiple queries
  against the same world. `SetPair` writes both directions. `SetLayer`
  replaces the row and its reciprocal bits across all 47 named layers.
  Even a foot ray with a missing actor rewrites `CUSTOMPICK1` (43).
  `Allows(source, target)` takes **ordered** filter words: only a source
  on `CUSTOMPICK2` (44) bypasses bit 14. For nonzero groups, preserve
  part bits 8–12 and bit 15. Equal groups can interact through the biped
  part table or the two-bit-15 distance rule. For special layer-30
  controllers set `ControllerMask` from `+3D0` (initially zero).
  The caller supplies subsequent global changes and serial query order.
* Actor `+1F8` race bit 17 selects the world callback. Otherwise use
  the type-2 phantom or the type-1 rigid body when available. Supply
  `null` for an unavailable target and an empty collection for a target
  with no candidates. Neither local route retries the world on a miss.
* Supply candidates in native sorted order or use a persistent
  [`FootPhantomContacts`](../../src/HKSK/Simulation/FootPhantomContacts.cs)
  as `FootRayScene.Phantom`. Share it between foot and tilt queries.
  `Add` takes a `FootRayContact` with the unsigned `+24` key and the final
  listener decision. Use one shape instance per collidable. Additions
  can repeat. `Remove` replaces the last matching entry with the tail;
  its result is the listener's `wasAdded`, or null for a shapeless input.
  Membership and enumeration preserve storage order. The first local
  query after a mutation calls `EnsureOrder`, even for zero or one entry.
  Re-sorting every frame would reshuffle equal keys.
* `1096BD0` walks backwards,
  filters each pair at `107C870`, casts in shape space, keeps the first
  equal fraction and rotates the closest normal back. Bit 14 vetoes a
  candidate even with group zero. Otherwise a zero group on either side
  bypasses the mask. Nonzero groups must differ and the layer must be
  1, 2, 3, 13, 17 or 32.
* `FootRayShape.Box(filter, box)` shares the `B37200` intersection with
  `ProxyStep.CheckBox`. Supply the rigid frame and the **inner** half extents
  in Havok units. Skyrim adds the convex radius along each axis. A ray
  starting inside misses. A ray starting on a face and heading inward can
  hit at fraction zero. Equal entry times use the last face tested: positive
  Z, Y, X, then negative Z, Y, X. The caster rotates the local normal.
* `FootRayShape.Sphere(filter, frame, radius)` uses the frame origin.
  `FootRayShape.Capsule(filter, frame, capsule)` takes local endpoints.
  `ProxyRay.Sphere` and `ProxyRay.Capsule` also accept an exclusive
  fraction limit. The sphere test rejects tangencies and recenters the
  quadratic for distant starts. Capsule rays first test infinite lines,
  then the open shaft (feature 2) or a spherical end (0 or 1). Do not
  use the clamped segment pair from the movement solver here. Both local
  controller paths reset the limit to one for each candidate and compare
  the returned fractions separately.
* `FootRayShape.Triangle(filter, frame, triangle)` uses the unexpanded
  local face. `ProxyTriangle.Bounds` transforms all three vertices,
  extends the world bounds by the signed extrusion and then pads by
  radius plus tolerance. `ProxyRay.Triangle` accepts a non-coplanar
  departure from the plane at zero, rejects arrivals on the plane and
  tests edge products against `-0.0001` times the squared face axis.
* For a rigid controller set `FootRayScene.Rigid` to a `FootRigidContacts`
  snapshot in linked-agent order. Supply the opposite collidable's unsigned
  `+24` key and its shape (possibly null). `10542D0` reads the contacts in
  forward order. For fixed bodies only (motion type 5), `C03870` first
  sorts a copy using `C03A10`. Its swaps of equal keys can affect the
  winning normal. Keep shapeless entries until after sorting. Replace
  the snapshot when the underlying agents or their order change.
* `54B11E` rejects a nonpositive world Z normal **after** reduction.
  An upward surface farther away cannot rescue that ray. `AnyHit`
  stays set across misses until `ClearHits()`. The fixture supplies
  handle resolution, an existing database entry, sorted candidate lists,
  local shape hits and world hits. The rigid-body test supplies linked
  contacts rather than discovering them in a physics world.

`SceneFootDriver.ResolveCaster` tries the registered caster, the character's
`+70` and then the world's `+148`. This is a lookup order, not a series
of retries after a miss. With no caster, a positive fraction leaves the
pose, solver and previous feedback intact. `SetDisabled(true)` instead
resets immediately (`AD4260`). `AD41C0` clears the weighted error at `+40`
but retains `ErrorTranslation` at `+20`.

For standalone outputs with track 12, set `SceneFootPass.HasTrack12Driver`
from character `+38` and `Track12Fraction` from `+D8`. When both the pointer
and a positive fraction are present, `AD2B44` skips application of the
previous error to the temporary world. The legs still solve and `AD3F75`
still computes the next weighted error. The manager fixture uses twelve
tracks (indices 0–11); it does not generate track 12.

`GraphPublication.BufferedRoot` exposes both tracks of the current output
before interpolation. On generation, `AE8881` composes the clip delta with
the **absolute** character frame. For a fade, compose each leaf first and
blend those absolute frames in effect order. Blend the extracted deltas
separately. Effect flag 1 selects the destination world, flag 4 the
source world. With both bits set, the destination wins on both track 0
(`B29D68`) and the movement visitor (`C444EE`), independently of the
sync bit. Neither overrides track 1. Composing a single blended
delta changes the float32 results.
Graph finalization normalizes track 0's
rotation; track 1 retains the raw extracted delta. Reuse preserves both
buffered tracks, even when interpolation produces a new character position
and a nonzero transform event. Pass `GraphInput.Character` only to replace
the preceding publication. This path does not change AnimationData requests.

#### External notifications

`GraphManager.Notify(name)` runs `BC0C90` between manager steps. Supply
the resolved project spelling. Every active wrapper looks up the name in
its own event table, independently of selection or subscription. The return
value counts **consuming wrappers**, not name matches. `BCF690` calls
`ACC300` → `ACFC70` immediately: successive calls can take cuts or stack
fades before the next update. Entry and exit notifications append to the existing
`MachinePlayer.PendingEvents` FIFO. A reused pose leaves that queue intact.
The next actual update advances the new control before pumping the queue.
The [fixture](native_notify.py) covers direct clip cuts and up to three
simultaneous looping clip fades with null input payloads, no linked managers
and no scene event listener. The two wrappers use different event tables,
clip triggers and prediction distances. Both synchronous and job generation
see the same effect stack after the pump.

With one local child machine, immediate delivery follows the active records,
including unsuppressed retiring children. A child transition alone counts
as consumption by that wrapper. Both levels share the pending queue.
Each level blends its own absolute frames and extracted deltas; only the
outer graph applies the final track-0 quaternion normalization.

#### Actor channels

Keep one `ActorChannels` per registration. For a fresh registry, call
`manager.BindActorChannels(attached, actorScale)` with the actor's word
getter. `BC0B20` retains a channel if **any** project exposes its name.
Initial Speed, Direction and TurnDelta come only from the attached getter;
a failed read leaves the constructor's zero. Speed starts with the raw
graph value and stores the scale separately (below `2^-23` it uses 1).
Offer a subset or a different order with the optional third argument.
For an existing registration supply the ordered names, history and scale
directly. `Sample` reads the middle
process `MovementCommand`, target speed and actor inputs, including resolved
weapon data and actor values. `TimeDelta` uses the global timer and NPC
multiplier, independently of the wrapper's predicted update delta.

`GraphManager.StepActor` executes the graph-holder gate before sampling.
`553FC0` checks Actor `+204` bit 8 through `6B1160` unless `Force` is set.
Both paths require a manager at middle-process `+1A8`. A null result skips
sampling, scheduling and publication altogether. The attached `+1B0` getter
can still read the last graph values, and `NpcMovement.Step` can still run.

The [feedback fixture](native_feedback.py) alternates this graph call and
`67C380` on the same actor. Deliver `result.Graphs` to `SyncedMotion.Receive`
when the graph ran, then feed the selected `Output.Process` to the next
`ActorChannelInput`. It uses live slots in two wrappers, a supplied handler,
the native zero-agent registry and externally set synchronization flags.
This tests that particular call order; outer frame scheduling is separate.

For an NPC participating in both `Main prepare render` groups use
`NpcJobState.Step` and carry `Next` to the next frame. Movement reads
the preceding publication. Animation samples the resulting process in
the **same** frame; its transform subscribers then replace stored motion
for the next movement job. A pending tilt is consumed even when the
subsequent animation call is skipped. `Movement.Output` ends at Actor
slot `+640`; it does not include physical integration.

`60EF30` compiles the table at `20B4D90`. `60D720` is a marker, not a
wait function: the builder inserts signal and wait records. The native
serial worker dispatched movement before animation; a second worker
starting at the first wait made no progress with one or two outstanding
jobs. The [job fixture](native_jobs.py) observes the outer callbacks
and runs the two actor workers separately with an enabled, positive-delta
row, an ordinary timer, empty mover queues and no motion-driven control
interface. Handle resolution and scene work around `2FDEB0` are supplied.
This tests the worker bodies independently of eligibility.

`NpcJobPlan.Build` models the NPC portion of the two process lists
with stable handles and flags. Supply the ordered handles, their resolved
actors, the `NpcJobTimer` and the separate `+1E5` and `+1E6` gates.
`77C950` takes the first 128 handles **before** resolution and queues
each resolved occurrence, even if its process is missing. `789320`
requires a process. It resets high-process `+1FC` and `67BAC0` expands
the zero row delta to global seconds unless process `+137` is set.
Null movement delta means no `67C380` call. Timer mode 4 applies
`8083D0` to movement only for the target. Animation always multiplies
global seconds by `TimeScale`, even for other actors, and can call
`2FDEB0` with zero seconds.

For live foot feedback call `NpcJobPlan.Dispatch(jobs, run, registry.ClearHits)`
once per **complete** serial plan. Use the same registry for all actors.
Movement sees the preceding animation's hits. After the movement wait,
`6E5280` → `54ABA0` clears the occupied slots, then `6E5170` schedules
animation. The clear runs even if either group is empty. Clearing per actor
or after publication would discard hits needed by another movement job.

`78A2D0` scans the full list and checks actor flags, process, scene
root, parent and attached cell. `7836E0` queues the eligible animation
handles, then additional `7899B0` jobs for cell flag 13. The list
comparison executes both producers and child dispatchers inside the
outer serial worker. It observes `67C380`, `2FDEB0` and `675E50` call
sites, supplying stable handles, memory, OS services and actor work.
The cell callback body, player, concurrent scheduling, handle changes
and the explicit delta path at `744945` remain outside this comparison.

For separate dispatch, call `NpcJobState.Move` only for a movement
job with a non-null delta. Use the resulting state for `Animate`, even
when the two jobs have different deltas. If no movement ran, animate
from the previous state. Supply `timer.GlobalDelta` and `timer.TimeScale`
to the channels and the animation delta to each `GraphFrame`.

On the ordinary loaded, unmounted controller path, apply
`NpcJobFlags.AfterMovement` before preparing the actor graph policy.
`67BD2D` sets actor bit 2; `6B1620` copies scene `+F4` bit 20 into
controller bit 18, and `67D370` writes controller bit 20 from `323042C`.
Without a movement call these writes are skipped. The ordinary feedback
probe runs the complete movement worker with a zero initial row delta
and observes the command in place of integration at actor slot `+640`.
It uses Fly 0/5, a loaded root, no mount and no `NoSim` flag.

For the ordinary simulated quadruped route, `NpcBody.Move` runs the
movement job **including** physical integration and post-movement writes.
Pass the resolved job delta (including null), the separate global delta,
the same actor and action queue as `Animate`, and the incoming flags.
Keep `Body` for the next movement, pass `Next` to `Animate` and use
`Flags.Actor` in its update policy. Retain `Flags.Controller` across
jobs. A null delta retains an issued jump without running the controller.

* `Movement.Output` is the command at `67D142`. `Simulation.Proxy` has
  collision-adjusted velocity, the phantom and move-finish position.
  `689FEF` passes the controller-adjusted yaw to `6740B0`, subject to
  the actor's life and knock gates. Use `Next.Angles` for graph feedback.
* The bypass sets controller bit 12 before integration. `1097D28`
  preserves dynamic friction on accepted steps and `10C7D99` selects
  unit steering gain for positive acrobatics. `1065A4B` clears the bit
  after integration. `ControllerAfterCall` exposes the intermediate word
  before the worker replaces bits 18 and 20.
* The **incoming** bit 20 selects quick simulation. Bit 18 selects
  `PhantomTiltFraction` through `10CA8EB` → `1096BD0` instead of the
  world cast. Both callbacks return a fraction or null for a miss.
  To compute this fraction from geometry, supply `ProxyScene.LocalRays`
  with an attached phantom and a shared `SkyrimCollisionFilter`.
  `NpcBody.Move` applies the controller filter change before the cast;
  pass `NpcPhysicalFrame.Filter.Value.Word` to the subsequent animation
  and movement queries. A skipped movement retains the original word.
  `LocalTiltFraction` also works with standalone rigid contacts. It uses
  Havok units and the whole controller word, without rewriting layer 43.
  `QuadrupedTilt.SampleHeight` measures down 2.5 units and returns the
  segment end on a miss. `LocalQuery` observes even fully filtered rays.
* `AirAction` has already run before channel sampling. It can change
  state tags and queues even when the subsequent manager call is skipped.
  `ActorGraphFrame.ActionResults` contains only the later queue drain.

The [continuous comparison](native_physical.py) shares the NPC, proxy,
contacts, high process and two live wrappers across 40 jobs per schedule.
It supplies analytical collision hits, a single filtered phantom candidate,
ray fractions, scene visibility, mover commands and IDLE inputs. It uses
one loaded actor cell and runs with and without a four-cell exterior
landscape. Enabling correction changed 389 actor positions, 25 graph
update sequences and 29 subsequent displacement commands. It does not
test broadphase discovery, ragdoll simulation or arbitrary graph layouts.

`footFeedback` adds two registered 13-bone characters with four legs each,
using the movement actor, controller, world and phantom candidate. Registry
order alternates independently of the selected event source. `7DD894` reads
the previous hit for the move-finish position. `68A00C` reads it again after
air actions and yaw, before the exterior and support gates. A hit can keep
the actor at its previous Z while the phantom and move-finish event move.
In a native control with an empty registry only during movement (restore
the registered database before `6E5280`), 266 actor positions, 110 phantom
transforms, eight update sequences and four later displacement commands
differed. Both runs made 55 terrain corrections, but 15 shifted to different
frames. Scene visibility, intersections, initial slot allocation and the
unrelated `7839C0` tail are supplied.

`boxFeedback` uses the same five changing boxes and collision table for
local tilt and foot queries. World tilt fractions and sweep contacts
are still supplied. In a native A/B control, reinitializing the filter
before every movement discarded the reciprocal layer-43 changes made
by preceding foot casts. It changed 207 tilt query sequences, 538 tilt
states and 514 actor positions over 1,120 frames. The displacement
commands were identical. Keep this table across frames and actors.

`solidFeedback` shares **one persistent phantom** between movement, tilt
and both four-leg scene drivers. The capsule casts and local rays use the
same geometry. The fixture supplies the initial manifold, material records,
ground probes and world tilt fractions. On this schedule only the floor
enters the cache. Use `GraphManager.Character(i)` to obtain each wrapper's
last absolute frame. Here the supplied scene update replaces only its
translation with the post-movement actor position before animation, even
after a height correction. Hip height is 38 on this synthetic rig.
This tests the consequences of that scene input; it does not establish
Skyrim's general scene-to-character synchronization policy.

The animation pass changed the cache dirty flag or order on 82 frames.
Keep that same cache for the next movement. A native control exposing
zero registered slots only during movement changed 145 actor positions,
34 phantom transforms, eight terrain corrections, 68 frames of local
poses and five subsequent displacement commands. All initial and swept
contact offers were identical in this control.

`ledgeFeedback` brings a second rigid box into reach, including initial
core overlaps. Animation changed the cache on 194 frames, reordering the
two entries on 54. The same empty-registry control changed 177 actor
positions, 115 frames of published locals and eight later displacement
commands. The phantom transforms remained identical: the actor's height
is a separate result, even when both bodies constrain the controller.

Call `ActorUpdate.Prepare` before sampling channels. Supply the actor,
manager selection and `ActorUpdateInput` (including the result of the
default-object keyword query and extra-data lookup). Pass `Enabled` to
the graph gate, use `Apply` on each wrapper's scene frame and retain
`NextFlags` even if the gate fails. `2FCB40` tests the base NPC flag;
`6B6300` adds Actor `+204` bits 17 and 29 or a keyword match with weapon
state 9, then clears bit 17. Inhibition disables the job request and
selects `65535` bones. Otherwise SitSleep 3 takes the configured count
(5 here), then bit 23 selects 3, otherwise the limit is zero.

`6B13D0` requires prediction enabled and SitSleep zero. It checks the
**selected** wrapper's `bIsSynced`, `bSpeedSynced`, `bDisableInterp`
in that order, stopping at the first nonzero word. Missing slots,
no selection and no manager do not veto prediction. Loaded scene nodes
use distance unless node flag 20 is set without race flag 7. A process
stamp can also enable distance: compare the unsigned counter difference
strictly below the saved threshold. The job and `+249` flags are
reported separately from synchronous simulation. The viewer, keyword,
handle, extra-data and locking services are supplied in the fixture.

`GraphManager.StepNpc(ActorUpdateInput, ...)` combines preparation and
the graph pass. `NpcGraphUpdate.Prepared` is valid even when `Frame`
is null. The native comparison runs `2FDEB0` with an empty secondary
equipment list; it builds the update on its own stack and installs both
Actor callbacks. A channel action can change `iState` immediately even
when both poses will be reused. Compare `GraphPublication.Requested`
at `BCF480` entry and `Output.Pose.Local.Length` after publication:
`BCC9D6` can shorten the prefix against an older buffer with no locals.

`NpcMovement.ActorScale` uses the reference percentage times the product
of NPC height and the base race's sex-specific height (one without
a base race). Supply this live scale to both `MovementTypeInput` and
`NpcMovement.Step`. The registered Speed channel retains its own scale.

#### Movement type changes during graph update

Set `GraphBinding.MovementNames` to each project's ordered runtime
`+E8` table and `GraphManager.MovementTypes` to a persistent
`MovementTypeRuntime`. Use canonical names and pass the same profile
objects to the registry and race overrides. Supply `Input` each frame
with actor scale, AV 30, resolved load, actor `+CC` bits 5–7, high
process `+2D8`, process `+137` and message interface presence.

* `BCF2A6` invokes `6B2320` after a wrapper update and **before** its
  `BCCEA0` event pump. Reuse and byte `+243` skip it. Every invocation
  queries the manager's selected graph, even on another wrapper's turn.
  `ManagerFrame.MovementVisits` distinguishes the calling wrapper,
  actual lookup, process store and optional message.
  `MovementTypeVisit.State` records the signed word at that instant.
  Direct clip states may use `BSiStateTaggingGenerator`: the listener
  can change the selected word in the first pump, so a second callback
  in the same frame can observe another value and send another change.
  Do not sample just once at manager entry or exit.
* `BD0560` reads `iState` as a signed index. `3937D0` looks up that
  entry by interned name. A missing selection, slot, valid index or
  record yields an unnamed profile with zero speeds and three
  `FLT_MAX` interpolation values. Process `+137` skips this entire path.
* `3E6280` uses the first matching race override for all eleven speeds
  and preserves the MOVT interpolation values. `6AE3E0` scales the
  four walk/run pairs by actor scale, then absolute SpeedMult times
  `.01` (zero becomes one). `+2D8 == 7` copies walk over run including
  rotation. Otherwise `4208A0` reduces the four run speeds using load,
  clamping each to at least walk. The simulator uses stock settings.
* `6B52EB` compares names only. A changed scale or SpeedMult alone
  leaves the stored speeds intact. On a name change `702560` stores
  first, then `1213580` looks up `IMovementMessageInterface`.
  `7A7340` copies both profiles to `MovementMessageMovementTypeChange`.
  The fixture supplies the records, actor values, memory allocation
  and receiving interface; downstream message processing is separate.

#### Actor post-channel actions

Use `GraphManager.StepNpc` for the Actor post-channel callback. The
`6B63F0` fragment of Actor slot `+3C8` stores `Actor+E0` at frame `+20`.
`BC07B1` invokes it after both projects have their new words and **before**
`BC0805` schedules either graph. Supply an `ActionActor` referencing
this manager (null manager on lookup failure), and keep `NpcActions`
across calls. A skipped graph call retains pending actions. On a real
call the queue drains even if a wrapper reuses its output. `ActionResults`
reports service calls in order, while `Channels.Actions` reports only
new entries. `StepActor` remains available for an isolated channel pass
or a supplied callback.

For callers sampling directly, pass `frame.Channels` to
`GraphManager.StepWithChannels` on **every manager call**.
`BCF570` copies the raw 32-bit words by name into each project's exposed
variables. Missing names are skipped. The optional `afterChannels` callback
runs once after all copies and before any wrapper schedules an update.
The [fixture](native_channels.py) executes all twelve Actor vtable methods,
the high-process action queue and two live wrappers with different name
tables. The weapon actor values and temporary storage are supplied.

* `Speed` is process speed divided by scale. Start/stop actions 97 and 98
  use **unscaled** speed crossing 5. High-process `+46E` inhibits 98.
* `TurnDelta` negates yaw rate and converts to degrees/s. Crossing a
  magnitude of one degree/s queues 99/100 on entry and 101 on exit.
* `Direction` is a fraction of a turn. Forward is outside `[.25,.75)`,
  right is `(0,.5]`. Changes queue 102/103 before 104/105. Exact positive
  and negative full turns both yield 1 rather than 0.
* High-process `+46D` freezes those three values and their history. In
  contrast, names in manager list `+28` still output live values but skip
  history updates and actions. `ChannelFrame.Actions` contains ordered
  integer queue entries, not delivered graph events.

#### NPC actions and IDLE selection

`NpcActions.Enqueue(frame.Actions)` appends numeric channel actions.
`Drain(actor)` follows `6B62E0` → `6F31A0`: retain duplicates, skip absent
default forms, recheck the count after each request and clear at the end.
`Request(actor, air)` submits Fall (57) or Land (58) directly; `VelocityZ`
is written before Land. Both paths use priority 2 with no target.

Supply the default-form to `BGSAction +28` index mapping (null for missing),
runtime-ordered `ActionIdle` trees by interned behavior key, and a condition
callback. `3B8E80` uses the base NPC's race and sex, not the manager's
selected event source. `3B78D0` skips disabled subtrees before testing
conditions. It tries children in order, then falls back to the node itself.
An actor exclusion blocks that fallback but still permits descendants.
Keep object identity across calls. `Delays` receives a positive IDLE `+2C`
only on success; callers supply changes to the exclusion list between calls.

`78DB80` returns false immediately without a manager. Otherwise `6E2250`
writes these raw integers to every matching graph even on failure:

| Action IDs | Variable | Values in ID order |
|---|---|---|
| 97, 98 | `iSyncIdleLocomotion` | 1, 0 |
| 99, 100, 101 | `iSyncTurnState` | 0, 2, 1 |
| 102, 103 | `iSyncForwardState` | 0, 1 |
| 104, 105 | `iSyncStrafeState` | 1, 0 |

If `687C20` vetoes the request, `6E1D52` completes once **before** IDLE
selection and `6DFDAE` completes again afterwards. Otherwise a resolved
event goes to `GraphManager.Notify` immediately. Success requires at least
one consuming wrapper. The [fixture](native_actions.py) uses synthetic
NPC, race, action and IDLE records, real project lookups and empty attack
maps. It supplies condition failures and controller outputs. It excludes
paired actions, sequential IDLEs, synchronized interaction checks,
player policy, and construction of runtime tables from plugins.

#### Scene bone import and publication

`SceneBones.Import(locals, targets, scene, character, rootWorld)` reads
the resolved slots into an existing Havok pose and returns the character
frame. `BD02F0` reads every mapped local independently, including aliases.
Missing slots and the unmapped tail retain their values. `EF9250` converts
each NiMatrix to a quaternion. A zero trace takes the largest diagonal
branch, keeping the first tie. Only local rotations get the subsequent
reciprocal-square-root refinement. A present root supplies its **world**
rotation and translation; otherwise the character frame survives. Both
paths preserve all three Havok scale components.

The wrapper setup path calls this at `BD02BC`. The visitor at `5492F0`
also imports non-null wrappers in manager order (`24B8F3`, `2E1D70`,
`69AAD1`). These are explicit imports, not a rule to reload every frame.
Use `SceneBones.Export(character)` for `BD3000` world readback. `551C60`
normalizes the quaternion and takes scale from X, unlike local publication.

`GraphPublication.WriteScene(targets, scene)` applies the published prefix
to persistent `SceneLocal` slots. Resolve each skeleton index to a slot,
or `-1` for an absent node. `BDFA20` writes direct node locals at `+48`.
For nonnegative flattened indices it reads the array at `+130`, stride
`0x80`, then uses the entry itself or the node referenced at entry `+70`.
Aliases share one destination; the last visited bone wins.

The engine normalizes the quaternion using scalar square root and division,
then writes the rotation and translation. It preserves the node's uniform
scale, even for nonuniform animated scales. `SceneLocal.Rigid` uses row
vectors; `Scale` is separate. `SceneBones.Write` also accepts an explicit
count: a negative or oversized count selects the entire mapping. These are
local writes, before scene hierarchy propagation or skinning.

#### Fixed blenders

For a fixed Skyrim blender, set `subtree:true`, `initial` to the blender name
and `variables` to the required scalar bindings. For explicit children use
`"mix":{"children":[{"clip":"Walk","weight":0.7},{"clip":"Trot","weight":0.3}]}`.
The first leaf must match `initial`. Child fields include `worldWeight`, `mask`,
`additive` and nested `group`; mixer fields include `referenceThreshold` and
`subtractLast`. Supply top-level `controls` with `weights` in child order.
The active set is fixed; shared or synchronized saved branches are rejected.
`MotionPlayer.ForMixer` preserves the binding's additive hint, including
sparse spline overlays. The mixer combines deltas with a normal base
before publication. A direct `MotionPlayer` requires an absolute clip.

An explicit fixed mix can run directed transitions **inside a slot**.
Set `changes[].slot` to its original leaf name, even on the return trip.
Destinations belong to one slot. Each changed slot uses native clocks,
the specified effect capacity and the state-machine clock alias when
only one clip remains (`ForMixer(..., machineClock: true)`). Other slots
keep advancing independently. `MotionMixer.CollectClips` resolves each
playing clip's own movement cache, newest destination first per slot.
Use [idle-offset-fade.json](cases/idle-offset-fade.json) with
`meshes/actors/character/defaultmale.hkx` or `defaultfemale.hkx`.
The 8-track muscular and 10-track skinny overlays fade over `MT_Idle`
on rows 9–23 and 33–47. Their pose weights vary while their movement
weights stay zero. These are caller-directed changes using stock assets.

### Live blender replay

```json
{
  "initial":"Walk", "changes":[], "frames":45, "hz":30, "trace":true,
  "mix":{"live":{"flags":17,"parameter":0},
         "children":[{"clip":"Walk","weight":0},{"clip":"Trot","weight":1}]},
  "controls":{"10":{"parameter":0.25},"14":{"parameter":0.75},"18":{"parameter":1}}
}
```

`mix.live` selects a persistent `BlenderPlayer`. Flags: 1 synchronizes,
4 smooths ordinary weights, 8 keeps all children active, 16 interprets
`weight` as a fixed parameter key, 32 closes the parameter interval
(`minimum`, `maximum`, default −1 and 1). For ordinary playback supply
`weights` in child order instead of `parameter`. Settings persist. `master`
is a zero-based child index or −1. A master stays active even at zero
weight. With flag 1 it supplies the timing weight; without it only the
master receives a mapped step.

The trace at row N+1 shows the result of control N. `updates` lists the
previous children in execution order; even an outgoing child can emit a
trigger. `active` indexes the new pose's `clocks` and `elapsed` back into
the full child list. `weights` covers **all** slots. An independent child
restarts at its stored start on reactivation. A synchronized one receives
a `seek` in sync seconds with zero elapsed playback. Keep-active children
continue updating at zero weight, including triggers. `agent` samples the
published entries **before** the next control is applied.

For `mix.live` use distinct direct clips, an active normal base and at least
one contributor. The file binding supplies the additive hint. Overlays can
enter, leave and re-enter as weights change. The [wolf example](cases/wolf-overlay.json)
uses `meshes/actors/canine/wolfproject.hkx`: on row 9 the face layer leaves;
on row 15 it returns at its cropped head while `GetUpLeft` reaches 0.5 s.
This is a directed blend, separate from the saved recovery matcher.
Sparse normal clips retain their bone validity through the tree.
Synchronization and explicit masters use looping
clips. `AE902F` publishes the binding hint at
sync offset `+4F`. Without an explicit master, `B02085` gives additive
clips zero timing weight. They still participate in marker intersection,
seeks and mapped updates. `mix.live` requires an absolute output. The
[gait example](cases/gait-blender.json) uses the clean PineCat bank from
the workspace root. It deliberately tests duration-only synchronization;
the measured slip is a diagnostic, not an accepted gait.

Across a chain of manual selectors, switching paths to the same clip
preserves its clock and does not repeat activation cues. Run
[equip-selector.json](cases/equip-selector.json) on
`meshes/actors/character/defaultmale.hkx` to switch between the direct
and nested paths to `1HM_Equip` and `Stf_Equip`. The native fixture checks
1,200 snapshots across 48 schedules, including sparse poses and changes
of rate and start time. This also works through fixed independent
blenders with positive weights. Multiple active paths to the same clip
share one update and one cue stream. The pose uses every descriptor's
own mask and weight, while the movement visitor keeps the first path.
On mutually exclusive selector paths a fixed synchronized blender can
also retain a clip. `B021B0` seeks a non-master input on **descriptor**
entry even if that control was already active. With equal one-second
clips and master 1, a retained first clip at 0.25 s supplies the phase
and receives a seek to 0.25 s. The newly activated master stays at zero
until the next 0.125 s step advances both clips to 0.375 s. Simultaneous
shared synchronized parents, wrappers and subtraction are outside this scope.

A selector can also keep the **same synchronized blender** when adding
or removing masked overlays. Its existing inputs keep their timing
parent. [magic-turn-staves.json](cases/magic-turn-staves.json) exercises
this on the male `DefaultMagicReadyBehavior`. `TurnDelta` −26 mixes
`Magic_TurnRight60` and `Magic_TurnRightSlow` at 0.32/0.68. Adding staves
on rows 13 and 20 and removing them on rows 28 and 34 never restarts
the turn. At +90 the left turn mixes 60 and 180 at 0.75/0.25. Both
staff masks leave together on row 84. Each staff has zero movement
weight. The supported synchronized group has flags 17, automatic
timing, private direct clips and unbound child descriptors.

For a saved tree set `subtree:true`, `initial` to the root blender, bone switch, cyclic transition or selector
name and `variableFrames` to a dictionary of frame numbers and graph
variable writes (use `{}` to keep the initial values). See
[bound-blender.json](cases/bound-blender.json). `variables` overrides the
graph's initial words. Changes persist; input N first affects row N+1.
The adapter checks every child, including inactive ones. It supports
graph-local REAL bindings to `blendParameter`, `referencePoseWeightThreshold`,
ordinary child `weight`, `worldFromModelWeight`, finite signed clip `playbackSpeed`
and `startTime` (0 through clip duration). A changed start shifts
the synchronization origin; it does not restart an already playing clip.
Explicit `mix.live` uses fixed rates and starts. The `blender.inputs`
trace records the published fields before smoothing or parameter selection.
`blender.rates` and `blender.starts` retain the last values copied to each
leaf, including inactive slots. `blender.order` records operations: `Copy`
indexes graph variables. Other operations index nodes: groups from −1
down in preorder, clips from 0 in file traversal order. `blender.nodes`
lists active records child first, with each group's child IDs, local weights,
inputs and sync clock. `additive` is the published blend hint; `subtracting`
reports whether the saved `subtractLastChild` is effective on this row.
Saved groups and manual selectors can switch between normal and additive
output under a normal parent. A selector forwards the selected child's
hint, including through another selector. An unwrapped group or selector
can also supply the final subtraction descriptor. Selecting an additive
arm disables subtraction immediately. Top-level `weights` are products
along each leaf path.

For a blender child with a `boneWeights` binding, a fixed character
property replaces the saved mask, even if the descriptor already contains
one. This binding may appear before, between or after scalar `weight`
and `worldFromModelWeight` bindings. `CopyProperty` records the local
character property index separately from `Copy` variable indices. The
pointer is immutable in this model; copying continues even on inactive
slots. An independent machine with a fixed positive weight keeps its
clock while its sibling clips enter and retire.
`AFFAF0` resolves the member, `ADBACC` dispatches the child copy and
`B1EFAC` → `B1F0A3` dereferences the character's variant index and stores
the pointer. For instance, `weapequip.hkx` maps local slot 0 (`LeftArm`)
to character slot 16 and variant 6 in `characters/defaultmale.hkx`. The
live mask has 27 unit weights, not the 43 in the saved placeholder.
The [spider spin](cases/spider-spin.json) on
`meshes/actors/dwarvenspider/dwarvenspidercenturionproject.hkx` starts
with a null descriptor mask and obtains four bones from `HeadPartsBlend`.
The stock differential checks both cases and `RightArm` across 273
snapshots, 546 clocks, 15 deliveries and 21,749 exact published locals.

`BSBoneSwitchGenerator` supports normal clips, with a default and
ordered overrides. A single override can also be a manual selector of
clips or a fixed independent two-clip blend. A positive mask entry replaces translation and
rotation if the override has that bone. The last such write wins, even
at 0.001. Scale stays in the default buffer, including when a previously
invalid slot becomes valid. Missing and short masks skip the entire
override. A successful write can promote a complete sparse pose to dense.
The switch publishes an inactive clock. All children advance and retain
their incoming pose weight, but only the default contributes movement.
`ACBF23` skips the switch update when `userData & 1` is set; otherwise
the first update (`AD21E0`) sets it. All 69 switches in the stock
character behaviors already have this bit set.

[magic-force-blend.json](cases/magic-force-blend.json) isolates
`MagicForceEquipBlend` from `0_master.hkx` on the male rig. Its
independent parametric keys run from 1 to −1. Both switches and the
direct middle arm share `MRh_and_MLh_ForceEquip`. At row 7 it contributes
twice to the pose (0.25 and 0.75) with one update. The next movement
request sees only the first path, at weight 0.25. `weaponDraw` arrives
once on row 11 and `Magic_Equip_Out` once on row 15. The override selector
changes to `StaffRight_Idle` at row 16 and back to `MRh_Idle` at row 22.
This tests the saved blend, not entry through the outer equip machine.

[magic-ready-hands.json](cases/magic-ready-hands.json) isolates
`MagicReady_LHSelector_MSG` in `magicbehavior.hkx`. The same two hand
selectors feed the single-hand paths and `DualMagicReady_BoneSwitchGen`.
Row 5 keeps `MRh_Idle` at 1/6 s and adds `MLh_Idle` at zero. Row 17
removes the right staff, retaining `Staff_Idle` at 4/30 s. The movement
request first uses that left hand alone on row 18. Both hands return
on row 25; only `MRh_Idle` restarts.

[sneak-equip-switch.json](cases/sneak-equip-switch.json) resolves the
saved `spBoneWeight` property by name: behavior slot 5 → `LeftArm` →
male character slot 16 → variant 6. This selects 27 of 99 bones; the
one-element placeholder in the behavior would select none.
`SneakMTIdle` drives movement. `MLh_Equip` still emits `Magic_Equip_Out`
on rows 14 and 34. Dynamic mask entries and additive arms are unsupported.

Keep a one-child `hkbBlenderGenerator` in the tree. A noncyclic parametric
parent gives the child weight 1 even when its only key is 400 and the
parameter is zero. A fixed parent still copies a bound `blendParameter`
but uses the descriptor weight. `native_tree.single_children` checks
independent and synchronized parents, standalone and nested, over 64
schedules: 1,088 snapshots, 8,736 ordered operations, 1,216 movement
entries and 2,816 valid locals.

`BSCyclicBlendTransitionGenerator` accepts graph-local REAL bindings for
`fBlendParameter` and `fTransitionDuration`, an unbound cyclic compass
(flags 48 or 49, master −1) and ordinary clips or parametric speed
ladders. A synchronized compass may mix independent and synchronized
ladders. With direct clips it also supports master 0.
In [jump-direction.json](cases/jump-direction.json)
the forward clip remains active as the clock source even at zero pose
weight. It does not contribute movement at zero weight. The character's
rightward jump freezes on row 7, starts crossing on row 11 and reaches
tracking again on row 17. To isolate directional fall and landing in
the same file use state ID 3 with `ModifierGenerator04` and state ID 5
with `ModifierGenerator03`, respectively.
Use `events` with `trace:true` and `variableFrames` for an isolated
wrapper. `blender.cyclic` or `machine.cyclicTransitions` reports the
live parameter, mode, age and remaining time. Compass groups keep their
preorder IDs; the wrapper and private clone follow them.
Activation copies the parameter before descent. On update the compass
resolves first, so the wrapper's new value applies one update later.
Freeze stops writes to that field only. Cross while tracking is ignored;
cross while frozen arms the clone for the next update when the duration
exceeds float epsilon (2⁻²³). A repeated cross during the fade copies
the current direction and reflects the effect age. `BB3E27` reads the last
copied duration, before the next update's inputs. `BB3E49` latches that
duration on a new effect. `BB3EAE` reflects a running effect using
`(1 - age / copiedDuration) * latchedDuration`; it does not replace the
effect's duration. `native_tree.cyclic_vectors(bound_duration=True)`
checks 64 schedules, 1,600 snapshots (232 crossing), 8,880 active records
and 4,088 movement entries, including duration changes around event delivery.
The clone shares descendants with the live compass. Shared controls
update once. A synchronized compass takes their delta and seek phase
from the clone (`+78`, `ACE0F2`); independent edges leave the first
parent in `+78`. The movement visitor takes the first path in both cases.
The same ladder can appear at both ends of an independent compass.
`native_tree.compass_paths` checks 96 schedules including masked parents,
direct and indirect selector aliases, and a shared ladder at the seam.
Across 2,400 snapshots it checks 45,922 ordered operations, 438 crossing
frames, 7,356 visitor entries and 9,600 valid local transforms.
External seeks into a running
cross-blend and arbitrary wrapped or additive compass arms are unsupported.

### Shared active records

```sh
python3 tools/hksim/native_tree.py "$exe" | dotnet "$sim" --verify-trees
```

`BlenderPlayer.ActiveParents` exposes the local postorder records, incoming
edge counts and the node IDs selected for time and event propagation. The
root has no local parent. `AF14B1` reuses a record even when reached through
another synchronized blender. Each live descriptor counts, including two
slots of the same parent. `AF173D` records the last event parent. `AF177E`
keeps the first delta parent unless a synchronized edge replaces it
(`AF175D`); `B01C79` also marks an explicit master in an independent blend.
These writes precede that parent's synchronization callback (`AF17C0`).
A later parent can therefore change the next update's time source after
an earlier seek has already read it.

`B021B0` checks membership per descriptor. A newly contributing edge can
seek a control that never retired. `ACDFE0` marks descendants once in
reverse record order and `ACE0F2` reads their actual delta parents, even
outside the selected subtree. `B03820` makes the selector's clock an alias:
seeking its child from another path also changes the selector's publication.

`native_tree.parent_vectors` compares 384 schedules over 12 layouts with
changing weights, repeated slots, shared clips and subtrees, selectors,
markers, explicit masters and kept arms. Across 6,528 snapshots it checks
28,808 active records (2,516 with two incoming edges, 1,136 with different
time and event parents), 103,452 ordered operations including 2,460 seeks,
3,669 events, 12,336 movement entries and 21,952 valid local transforms.
These fixtures test parent selection within a blender tree; suppression
across machine effects and transfers between separate trees require their
own comparisons.

### Split attacks

[werewolf-dual.json](cases/werewolf-dual.json) starts at `MovementBehavior00`
on `meshes/actors/werewolfbeast/werewolfbeastproject.hkx`. `AttackStartDual`
reaches `Behavior16` state 45 on row 5. `HowlExplodeBlend` uses the very
same clip directly and under a masked independent pair. The pair adds
`LocomotionCombatBlend` on row 9. On row 21 the attack contributes twice
at 0.7083 s but has one update, one movement entry and one `HitFrame`.
The compass is crossing, so the visitor includes both directional paths:
the total movement weight is 1.38806. `AttackStop` returns to state 83
on row 41. The attack retires on row 56 after 52 updates.

The direct descriptor supplies the attack's mapped step while it
contributes. At full speed only the independent pair remains and supplies
raw seconds. Reentry tests the direct descriptor's previous membership
even if the clip never retired. The second input of the pair may be a
distinct clip or a cyclic compass. External seeks into a running cyclic
cross-blend remain unsupported. The case supplies `SampledSpeed` and `Direction`; it
does not predict the actor's speed or collision response.

[werewolf-backhand.json](cases/werewolf-backhand.json) repeats a **machine**
instead of a clip. With seed 37, `AttackBackhandBehavior` selects state 2.
`WW AttackLeftBackHandL.hkx` updates once per row from 5 through 44.
`HitFrame` and `00NextClip` arrive in that order on row 19, during a
directional cross-blend. The latter moves `Behavior16` from 70 to 71
without restarting the machine, the compass or its private clone.
`AttackStop` returns the parent to state 83 on row 29.

The zero-duration Continue effect bypasses a fixed `BSIsActiveModifier`
with generation skipped (`userData & 2`). The source wrapper supplies
the shared tree's mapped delta (`+78`); the direct destination supplies
its event mask and the first movement visit. The second queue pass leaves
the effect at age zero until the next update. On row 20 all seven cache
entries resolve, but their weights are zero, so the movement request is
unavailable. The latch writes `bFailMoveStart` true once more, then false
on retirement. Row 21 has a nonzero request again.

The native split-machine fixtures exercise 312 schedules and 9,672 updates,
including 3,840 two-parent machine records. In all 80 snapshots taken
between a cue-driven bypass and retirement the native visitor also reports
zero movement weight. The fixtures use a single independent locomotion
clip; the stock replay combines this with separately tested cyclic playback.

`native_nested.py --tree-bypasses` checks the same saved child identity
without requiring that attack layout. A cut retains the tree and retires
the old wrapper. During an independent Continue effect the tree has one
record with two incoming edges: `+78` points to the wrapper, `+7C` to
the effect. Both paths participate in delta composition. The 1,152
schedules cover cuts, zero and 0.1875-second effects, both generation
settings on an enabled latch, six blender flag combinations, changing
membership, nested cuts and fades. Across 35,712 frames the comparison
checks 75,328 clocks and movement visits each, 78,584 clip updates,
2,510 seeks, 77,234 deliveries and 17,664 latch writes. Peak one-bone
translation error was `2.38419E-07`. These effects have no bound timing
inputs, start at fraction zero and blend the root.

### Directional attack machines

[werewolf-directional.json](cases/werewolf-directional.json) uses the same
project. A flags-17 speed blender selects a random standing machine and a
flags-49 directional blender with eight single-state machines. `AttackStartLeft`
lands a `HitFrame` on row 16. `AttackStartRight` interrupts it on row 37,
before the first `AttackStop`. On row 41 six attack poses contribute:
three at 1.23333 s and three at 0.16667 s. The left attack retires on row 44,
the second hit arrives on row 48 and `AttackStop` on row 70. All 116
movement requests resolve.

The saved order matters. On the right, the 0.5 direction precedes 0.375.
When both enter, the compass seeks its new children in descriptor order;
the outer seek then traverses them in reverse. Only actual activation of
the standing machine draws a random state. Each running machine writes
`IsAttacking` independently. An outgoing direction can clear that word
after a new direction has set it. Do not treat it as a reference count.

The native test isolates one speed blender with three directions, ordered
and permuted keys, both loop modes and three event masks. It checks the
random word, ordered writes, seeks, lifecycle, deliveries, updates,
movement weights and generated pose. The two-attack replay is a stock
integration case. These arms use the common active-record visit. The
directional fixture covers direct clips without internal transitions;
forced nested entry and external seeks are not verified by that fixture.

The [steering case](cases/bound-steering.json) changes rate and direction
on the same frame. Unknown writes, property or bit bindings, changing
parameter keys, other clip bindings and unverified sharing layouts are rejected.
Two different state trees may reference a common dormant group or clip.
Independent paths in sibling state trees can share a live clip, including
a direct handoff on the same update. A single control supplies both pose
paths. The first path supplies the movement weights, even if they do not
sum to one. The last parent sets cue suppression. Sharing a live
synchronized leaf between unrelated timing parents is unsupported. Two independent
parents can instead share a whole blender, including its synchronized
children, modifiers and gated timers. Only one parent updates the group.
Nested blender trees support explicit masters and independent groups
below synchronized parents. Use distinct clip leaves. In
[staff-master.json](cases/staff-master.json), run against
`meshes/actors/character/defaultmale.hkx`, `Stf_Equip` sets the period
even though its world weight is zero. Its sibling has no frequency.
`fMagicForceEquipBlendValue` moves the sibling between two clips; the
retimed equip clip leaves on row 36 and starts again at zero on row 54.

`native_tree.slow_masters` varies signed bound rates across zero on
three leaves under two nested blenders, with automatic and explicit
masters, independent roots and kept arms. Across 972 schedules, 69,552
active records, 225,490 operations, 29,253 events and 36,936 movement
entries match. On 1,604 zero-rate leaf records, `AE8FC9` clears only
frequency. The fixture checks that the original bytes at `+44` survive
unchanged in 1,524 cases (unpublished time, represented as zero). In
the other 80 cases `ACDFE0` seeks through the subtree and publishes
seconds even on the inactive clock. These values are compared exactly.

Two saved stagger trees exercise the clock donor through real bindings.
Run [sabrecat-stagger.json](cases/sabrecat-stagger.json) against
`meshes/actors/sabrecat/sabrecatproject.hkx`. The three single-play
clips publish a non-cyclic parent. Row 77 delivers `SyncPoint`,
`returnToDefault` twice, once from each active clip. In
[twohand-stagger.json](cases/twohand-stagger.json) on `defaultmale.hkx`,
only `2HM_StaggerBackLargest` loops. Starting on that child leaves the
parent cyclic even after the child exits on row 36. Both active children
emit `InitiateWinBegin` on row 59 and `staggerStop` on row 62. These
isolated subtrees have no parent state machine consuming the events.

Run [riekling-right.json](cases/riekling-right.json) on
`meshes/actors/dlc02/riekling/rieklingproject.hkx`. The original four
clips play backwards. `MT WalkR` has two coincident `SyncRight` records;
the parent publishes three markers while walking and two while running.
On row 87 the slow walk gets a **31.406908 s** update before the rate
of −0.029865546 is applied. Both walk controls travel about −0.938 s
in one 30 Hz frame and each delivers `FootLeft`, `SyncLeft`, `SyncRight`,
`SyncRight`. The stock differential checks 91 parent clocks, 255 marker
records, 182 control clocks, 180 mapped updates, 76 ordered events and
7,826 published bone transforms exactly.

In [nested-backstep.json](cases/nested-backstep.json)
the historical `BackStep` enters `BackArc` at row 6. The two walking clips
are first sought to zero in slot order, then to 0.3 s in reverse order.
With a 0.125 s start both draw at 0.425 s. Neither has elapsed playback yet.

#### Pose matching

For a saved matcher, selector or machine, supply `ragdoll`, `trace: true`
and `events` (use `{}` for no external events). See the historical
[RecoveryType case](cases/recovery-selector.json). Each `ragdoll` key is
a **trace row**: row 0 is required for activation, and row 1 supplies the
first step. A sample replaces the entire previous sample and is held until
the next row specified. As elsewhere, `events` and `variableFrames` use
zero-based **steps**, so step 15 and sample 16 produce row 16.

Index `positions` and `velocities` by ragdoll bone, after resolving any
bone-to-body permutation. Supply the three world XYZ positions in one
coordinate system and the pelvis linear velocity in physics units.
The loader uses the character's model up and selects the forward mapper
by the ragdoll instance's skeleton and animation bone names. This path
requires unit character scale and simple or chain mappings. Each candidate
can be a direct clip or a fixed independent blender of ordinary clips
with fixed starts and no embedded motion. It replays externally
supplied bodies; it does not integrate physics or apply controller events.
Read `blender.nodes[].match` or `machine.matches` for the current clip,
best candidate, delay, error, mode, pending reset and raw child weights.

`BlenderPlayer.FromGenerator` and `MachinePlayer` accept a `RagdollInput`.
Set its `Sample` before each step. `BlenderPlayer.StepEvents` dispatches
external events to the old membership, updates the tree and delivers clip
cues to the new membership. A matching cue in that second pass sets
`resetPending`; the seek happens on the next synchronization pass.
Selector re-entry creates fresh matching state, even for an arm that was
playing when it last deactivated. A cut replacing only the wrapper does
not deactivate the selector. The matcher keeps the event it just received.

`native_recovery.py` exercises AE 58510 with 72 selector schedules and
the same 72 under a single-state machine, using actual matcher clones,
temporary candidate graphs and synthetic rigid bodies. The comparison
covers 7,488 snapshots, 11,860 active clocks, 11,660 updates, 748 seeks and
2,402 event deliveries. An additional historical check used 81aw's six
first poses, forward mapper, duration, trigger times and IDs. At 30 Hz
with `GetUpStart` on step 10, each clip sent its first two events on row
34 and `GetUpEnd` on row 72. In the selector case the step-15 event goes
to the outgoing arm. `Rest_ShoulderR` enters frozen on row 16; the blend
to `Rest_RecoverR` starts on row 19. Its final two simultaneous cues
arrive on row 47 as the selector re-enters the other arm.

Another 24 two-state schedules combine complementary gates, a 0/0.125/0.5 s
timer, a shared selector, a cut and the AE 65198 generation job. In all
1,224 steps the state, powered force/mode and final world translation
agree; peak quaternion distance is 5.97e-8 or less. `machine.getUps[].world`
is the private result. The public `worldFromIdentity` includes the final
track-0 quaternion normalization at `ACDE1C`.

Historical 81aw control: start the root at `Falling`, substitute `Idle_1`
for the destination course's `Ground` subtree and omit the standing
modifier list. With a bone-3/external penetration at step 3 and
`GetUpBegin` at step 12, 30 Hz, all six choices cut on row 28 without
restarting the chosen clip. The .5 s timer crossed its threshold at
.53333336 s. `Reanimated` or `Getup` and `AddCharacterControllerToWorld`
arrived on row 51, `GetUpEnd` on row 89. The two-state native fixture
agreed on all 510 matcher snapshots (rows 4–88) and 366 final world
transforms (28–88). Repeating with the original `PineCatRoot_MG` list
and project SpeedData retained both `KeyframeLowerBody` and `DriveRagdollRB`
on the incoming and outgoing branches on rows 89–94. Both fade windows
matched native control tracks on all 72 rows. This verifies event timing with supplied contacts
and poses; actual controller insertion and the standing subtree are outside
the test.

A further isolated replay kept the saved `DockStanding` blender and
its 30-leaf `DockPhase` arm. It substituted `Idle_1` for the
`PineCatStanding` machine, selected the initial `PineCatMotion` branch
directly and omitted the two `hkbFootIkModifier` wrappers. All six
recoveries reached `Idle_1` at full weight on row 95 with 133 expression
evaluations on that row. This does not exercise the dock arm or leg IK.

Restoring `PadLevel_f` and `PadLevel_b` with `footPlaneZ` set to zero
preserved all six recoveries and both fade windows (72 control rows).
Replaying the saved modifier settings against the same child poses and
scene responses in `B0B670` reproduced all 144 private world tracks,
288 leg feedback records, 576 rays and 6,624 local transforms on rows
89–100. The first generation, on entry after update, used delta zero
and bound limits of zero. The next used 45° front and 65° rear. The
test still substitutes the standing machine and bypasses motion selection.

With the machine arm enabled, a separate historical replay opens the
**unmodified** 81aw project at `PineCatRootBehavior` / `PineCatRoot_MG`.
It reaches `PineCatCourse` → `PineCatMotion` → `DockStanding` →
`PineCatStanding` → `PineCatIdles` without substituting a standing clip.
At 30 Hz, supply `DeathAnimation` at step 4, a bone-3/external penetration
at step 15 and `GetUpBegin` at step 24, with the same six external
ragdoll samples and the synthetic plane. All six enter `FullyRagdoll`
on row 16, `GetUpFromRagdoll` on 40, and `AliveState` on 101. `Idle_1`
has full weight and `bAnimationDriven` clears on 107. The first generation
on return already sees ankle limits of 45° and 65° from the earlier
standing phase. This is a managed integration test of one path through
the saved root, not a native comparison of the entire project.

The `agent` trace is independent of the displayed blend. AE 65237 checks
the **exact** blender class at `C438EE`. A matcher instead takes `C43E20`
and forwards the incoming visitor weights to **each active leaf**, ignoring
both its matching weight and `worldFromModelWeight`. An ordinary blender
under a matcher still applies its own child weights. The 11,860 playing
entries agree exactly, including 56 four-leaf snapshots and zero world
weight controls. In the example, row 19 draws a 0.2667/0.7333 pose. Both
pre-step entries in row 20 have weight 1. Neither clip has a movement block.

Use `MachinePlayer.Collect(offset, poseWeight, motionWeight)` or
`BlenderPlayer.Collect(cache, offset, poseWeight, motionWeight)` to replay
an incoming parent contribution. Across all 168 schedules, the second
native visit of each row used one of `(0,0)`, `(0,1)`, `(1,0)`, `(.1,.8)`
or `(.75,.125)`. All 13,300 entries matched, including 2,700 with both inputs
zero. The visitor still emits them; the movement request ignores entries
with zero movement weight.

For already mapped candidates,
`BlenderPlayer.FromPoseMatching` takes a saved `hkbPoseMatchingGenerator`,
a clip resolver, character up, one `MatchPoints` per child in ragdoll model
space and the initial world-space body positions. `MatchPoints.Read` indexes
the **ragdoll** skeleton, in root/other/another order. `StepMatching` takes
the next sample, pelvis linear velocity in physics units and ordered event
IDs. This API supports an isolated, independent root without property
bindings. It requires a live initial
pose. The lower-level `PoseMatcher.Update` accepts a null pose after activation
to model driver loss: weights keep moving without a new search.

The first strict minimum of `1 - abs(dot)` wins after heading removal.
Do not clamp the error. A one-ulp difference can change the frame on which
the delay expires. A different best starts at zero seconds; switching
requires **more** than the interpolated delay and **at least** the minimum
pelvis speed. The raw weights can sum to less than one during an interruption.
`startPlayingEventId` stops searching; the first update still uses the
previous frozen clocks. Returning to matching seeks the selected candidate's
active clips to sync time zero in reverse record order and preserves elapsed
time. `AE912E` adds the
stored start. An exact end start folds to the first key on activation
(`AEB524`) but stays at the last key on this seek (`AE916A`).
`AE920C` sets `+105` without clearing completion at `+104`. On the next
positive-rate update, `AE8325` → `AEB5C0` clears completion at the crop
head but preserves it at an interior start. In the latter case `AE835A`
leaves local time there even when playback resumes. Elapsed still advances.

`MotionClip.WithCrop(head, tail)` keeps `Duration` in asset seconds.
`PlayDuration` is `Duration − (head + tail)` (`AE9710`). Regular triggers
and `startTime` are relative to that interval; sampling, control clocks and
the movement visitor use absolute asset seconds. `AE9F6E` subtracts the
head from both trigger endpoints. The 24 cropped schedules include nonzero
starts and tails, 1,248 snapshots, 184 seeks and 440 event deliveries.
Use unbound single-play clips without sync markers for the matcher path.
Embedded motion is supported on directed controls, not on matcher candidates.

For general playback `BF61F0` computes `(Duration − tail) − head`, which
can differ by one float step from `PlayDuration`. A loop draws the end
before wrapping. `AE9C37` and `AE9CE0` split the regular trigger pass into
`[old, PlayDuration]` and `[0, new)` **before** sorting each segment's
endpoints and subtracting the head. This can deliver a late event twice
across consecutive updates. Mode 2 maps fractions over `PlayDuration`
and adds the head. `AE9298` adds the full asset duration to a negative
re-entry offset; `AE94B1` shifts existing echoes by the trimmed length.
`C5149C` expresses the cycle end relative to the head for embedded motion.
The projected path transports the authored root across that seam separately.

The trimmed graph comparison covers 150 schedules, 4,512 exact steps,
6,828 clip updates, 1,875 effect updates and 196 seeks, including markers,
interrupted fades, fractional starts, live blenders and mode 2. On the stock
Falmer `MagicFFChargeLeftHold`, `startTime` is −5.9604645e−8 s. The CLI
and native control start at 0.49999994 s and agree on all 180 updates at
30 Hz.

Reverse activation (`AEB514`) maps a zero local start to the trimmed end.
On update, `AE82BD` enforces a minimum rate magnitude of .001; exactly
zero becomes **−.001**, after activation at the head. This matters for
the dragon's `CLIP_Furniture_Mound`. `BF629B` truncates a negative
relative time divided by the control period, then decrements even for
an exact integer. The third underflow hits the max-cycle branch at
`BF62BD`, returning the head and a **positive** wrap count of two.
`C5171A` applies the inverse embedded cycle for each negative wrap.
The elapsed counter is signed, but regular events are visited in sorted
order within each crossed segment. A completed single play resumes when
a change of direction points back into the interval.

On a direct synchronized fade, `AE8DED` publishes zero frequency
for an incoming zero-rate clip before its first update. `B1C26E` and
`B1C2CA` require both frequencies for the entry seek. Later rebuilds
use the written-back rate. `native_reverse.slow_fades` compares 480
schedules with rates 0, ±.0001 and ±.001, with and without markers,
including immediate transitions and interruptions. All 19,200 updates,
24,394 clip steps, 5,194 effect steps and 1,288 seeks match 1.7.104.

For synchronized blenders, `B021B7`/`B021BD` also skip a fresh child's
seek when either frequency is zero. `AE82CF` writes the signed minimum
into the live generator. In-place playback keeps this value on return.
With Skyrim's clone maps, `B2A24B` → `ACE5D0` removes the retired instance;
`AF1183` → `ACE3F0` → `AE8780` copies a fresh clip on reactivation.
Bindings then replace the input before activation. `MachinePlayer` uses
clone semantics by default; `cloneModifiers: false` selects in-place
playback, with writes scoped to the player.

`native_reverse.slow_trees` exercises 768 schedules, half using native
clip clones with a fixture-owned machine and blender. It checks signed
rates 0 and ±.0001, bound and unbound, with marker and duration clocks,
changing weights, interruptions and returns to a clip or group. In 72
of 192 otherwise identical pairs, cloning changes the result. All 30,720
updates, 53,404 clip deltas, 13,819 effect deltas and 4,371 seeks match.
The 50,044 visitor entries match in rate and time; maximum weight error
is below 1.8e-7.

[Signed playback](native_reverse.py) covers 118 graph schedules, 4,072
steps, 5,910 clip deltas, 1,562 effect deltas and 168 seeks, including
rate changes during fades. `--stock` covers all 22 negative and one
zero-speed actor controls: 4,140 exact clocks, queues and visitor entries,
166 deliveries. `AE8FB4` publishes both coincident `SyncRight` markers
on the Riekling's `MT WalkR`. Both fire on update 4 at 30 Hz (134 on
`MT WalkR slow`). Keep both on the leaf and in native synchronization.
The analytical `PhaseMap` still requires unique IDs.

`enforcedDuration` retimes the native control, not the underlying asset.
For a positive override `D`, `AEA5C0` multiplies speed by `PlayDuration / D`
and `AEA620` converts the start as `(startTime / D) × PlayDuration`.
`AE9F7B` scales regular event endpoints into the enforced interval, while
acyclic cues still use elapsed animation time. `AE8F8C` resolves sync
markers against the trimmed asset and `AE8F03` scales them by the reciprocal
of the published speed. The movement visitor likewise retains `playbackSpeed`.
These distinctions matter for `FrozenIdle` on the stock Falmer: the control
advances about 1.3 asset seconds per 30 Hz update while the visitor reports 1.

The enforced-duration fixtures exercise 108 graph schedules, 3,168 steps,
4,887 clip updates, 1,470 effect updates, 108 seeks and 2,641 visitor
entries. `--stock` also checks all ten actor generators with this override,
using the saved playback fields, asset durations, triggers, graph flags
and resolved annotations. A supplied fraction sweeps the two mode-2 howls.
All 1,800 clock, queue and visitor comparisons match, including 24 deliveries.
`WW Howl.hkx02` delivers `HowlEnd` on step 85 at 30 Hz.

`ClipTriggers.Resolve` takes annotation IDs already mapped into the graph.
Flag 16 skips slot annotations, retaining authored triggers. On a fresh
control, `AE7E59` subtracts the head before `AEB420` installs the trim.
Events before the head drop out; an annotation beyond the trimmed tail
can survive and fire at completion. `AEA660` sorts by resolved time,
preserving duplicates and putting authored triggers first at a tie.
Acyclic events use elapsed time in a separate pass. This models live
delivery, not the event list written to AnimationData.

`native_matching.py` runs the 1.7.104 code with a prepared candidate
utility and synthetic rigid bodies. The 96 stock cases reuse saved settings
and child counts, not the original child graphs. The 72 scheduler cases
use single-play synthetic clips. The remaining 14 controls include ties,
collinear points, missing drivers and coincident mode events. Across these
cases, 502 keys, 6,370 decisions and scores, 16,980 child weights and
membership bits, 3,426 clip updates, 216 seeks and 3,511 clocks agree
exactly. Reciprocal square root uses Unicorn's initial estimate; physical
CPU estimates can differ at a switch boundary.

`RagdollMapper.Candidate(clip)` obtains the dense activation pose of a direct
clip, in the destination skeleton's model space. Build the mapper
with the animation-to-ragdoll `hkaSkeletonMapperData`. `Map(local)` instead
takes an already generated local pose. `BF1250` accumulates rotations and
translations without scaling child offsets. `BECAA0` applies simple mappings
in file order, solves chains, rebuilds unmapped locals when requested, then `BF2340`
replaces locked translations using the mapped parent and reference offset.
`BF2560` follows the destination parent path. `BECF70` applies local
scales when calculating the reference endpoint direction. `BED11A`
aims the mapped start toward the source endpoint plus its rotated
offset, and `BED1AE` rebuilds the interior links without scaling their
translations. The endpoint keeps its prior mapping. Both directions
must have nonzero length and the destination end must descend from the start.

For a fixed candidate blender, pass `(MotionClip, weight)` pairs to
`Candidate`. `B045EC` generates one local pose for the entire candidate
before mapping. `B232CC` → `AA8547` multiplies by the rounded reciprocal
of total weight. The incoming matcher mask does not set the inner weights.
Use flags zero, no master, zero reference threshold and distinct, unbound
clips with no stored inner masks. This covers the single-arm layout in chaurus.

For the wolf layout, pass `Properties` to `BlenderPlayer.FromGenerator`
or a cloned `MachinePlayer`. A two-clip candidate can share its second
clip, with zero world weight and a fixed character `boneWeights` binding.
`AFF491` skips binding copies in the temporary graph (`graph+88` is null).
The search key therefore includes the **unmasked** overlay. Live playback
uses the character mask. `B1ED2D` remaps the local slot to a character
word; `B1EFAC` uses that word to index the variant array. The native
fixture uses the PE class initializers and member lookup, with fixture
class registries and index maps. Across 24 schedules, all 3,744 generated
bone translations match exactly. In 172 rows two active groups consume
the same overlay. It advances once, keeps elapsed across a selector cut
and contributes only its first visitor entry. Seek order follows the
reverse active records, which can differ from reverse descriptor order.
The corpus tests use both saved wolf matchers, the 50-bone rig, forward
mapper and mask with synthetic dense controls and original spline bindings.

Run [wolf-recovery.json](cases/wolf-recovery.json) from the directory
containing the extracted `meshes/` tree, passing `meshes/actors/canine/wolfproject.hkx`
as the project. `Wolf face offset` has **crop start** 0.1666667 s and
**start time** zero. Its 15 additive tracks affect bones 31–33 and 38–49.
The selector switches on rows 34 and 66. The face reaches its endpoint
on row 9, seeks back on row 23, keeps elapsed through the switch, then
advances again on row 49. Ragdoll anchors are external test inputs.

`native_mapper.py` compares all 96 mappers in `Skyrim - Animations.bsa`,
including both directions for dragon and vampire brute, and 98 synthetic
controls. The 4,434 source and 4,532 target transforms agree exactly.
It also executes `B04330` from
entry through return with no prebuilt utility, including temporary graph
creation, activation, real clip generation with reversed track bindings,
deactivation, disposal, mapping and candidate insertion. Across 90 activations
the 2,942 mapped transforms and 228 keys match exactly. The clips contain
two synthetic frames, using stock skeleton data for 48 of the activations.
The output pass `ACDD80` normalizes the rotations **again** after clip
sampling, even at time zero.

Another 48 temporary graph activations use partial bindings on 6, 33
and 46 bones, with and without flag 8. `ACDE51` fills missing bones from
the **source** skeleton after the final overlay pass. `CandidateLocals`
exposes these normalized locals before `B046A2` builds the source model.
All 5,440 source locals, 960 mapped transforms and 192 keys match exactly.

#### Manual selectors

`hkbManualSelectorGenerator` can be a root or a child, including under a
synchronized blender. Each of its 1–128 slots must name a supported clip
or tree. Multiple slots **on the same selector** may name the same arm.
Supply `ragdoll` if any arm requires a ragdoll pose, even an initially
inactive one. The selector accepts a stored `selectedGeneratorIndex`
or a single graph-local BOOL, INT8, INT16, INT32 or REAL binding. Supply
integer and BOOL words as signed 32-bit integers. REAL inputs are float32.

`blender.nodes[].selection` shows the copied signed byte (`selected`) and
the clamped slot (`current`). `children[current]` identifies the active
generator. The previous generator finishes its update and can fire cues.
When the pointer changes, the new generator activates before the old one
deactivates. A slot change alone keeps the clock running.

In the historical [ReviveFlank case](cases/revive-selector.json), slots
0 and 2 share `ReturnToLife`, and 1 and 3 share `ReturnToLifeR`. At row 4
the slot changes to 2 with no restart. Row 7 draws the other clip at zero.
Row 13 copies 128 as −128 and selects slot 0. Row 19 copies 16777217 as
1; passing the integer through float32 would incorrectly select slot 0.
This tests the isolated selector, not ragdoll recovery.

### Material measurements

`skin` specifies `path`, `contact` and a `groups` dictionary of bone name
arrays. The file has `bones` in rig order, `bind` (16 row-major floats per
inverse bind) and `vertices` (XYZ, four weights, four bone indices).
Any nonzero influence from a group includes the vertex; all influences
then contribute. Slip compares the **same vertex** below the contact plane
on consecutive draws. A missing measurement is not a zero. The flat floor
is Z=0. Body scale, contact thresholds and controller offsets need calibration.

`dotnet "$sim" --measure-skin case.json < capture.json` independently
measures recorded poses. Supply `{"bones":[...],"frames":[{"frame":756,
"world":[...]},...]}` with one 12-number matrix per bone and consecutive
frame numbers. Rebase XY to a common origin and Z to the measured floor
before conversion to float. This tests the measurement, not pose prediction.

## Native checks: Skyrim SE 1.7.104

```sh
python3 -B tools/hksim/native_check.py /path/to/SkyrimSE.exe.unpacked.exe "$sim"
python3 -B tools/hksim/reference_audit.py /path/to/Data
python3 -B tools/hksim/native_check.py /path/to/SkyrimSE.exe.unpacked.exe "$sim" \
  --stock "/path/to/Data/Skyrim - Animations.bsa" --bank /path/to/bank
```

Requires Python Unicorn and the local executable with SHA-256
`30af638e6b0fa0d310985eb71e97e77bd5a0c3b22a6bf47baffcd59ed1a12ac7`.
The script checks RTTI, virtual slots and relative calls, then runs the
selected x64 instructions in an emulator with synthetic inputs. It supplies
scratch storage, TLS, memory helpers and host math imports. Archive checks
also require Python `lz4`. No game code is shipped.

The verifier writes completed groups to a temporary stream and releases
them before running later probes. Streams are removed on close. They use
`$XDG_CACHE_HOME/hksim` (normally `~/.cache/hksim`); pass `--scratch
/path/on/disk` to choose another location. Use a disk-backed directory
when `/tmp` is a RAM filesystem. The managed verifier reads the same
JSON object as separate top-level groups. This avoids a single contiguous
input buffer for suites larger than 1 GiB. It retains the parsed groups
in memory for comparisons that use several groups together.

| AE ID / RVA | Evidence |
|---|---|
| 59952 `B1B9C0` → 60076 `B29C00` → 58448 `AD7280` | Pose fade: smooth `3t²−2t³`, linear `t`, linear-to-smooth `t+t²−t³`, smooth-to-linear `2t²−t³`. |
| `B29D68`, `C444EE` | [Transition flags](native_tracks.py): all eight bit combinations, four curves and four prediction offsets. 128 generated outputs with exact track 0 and 256 playing entries, using supplied sampled clocks. |
| `BB48A0`, `BB4B70`, `BB4C80`, `BB4940` | [Resident offsets](native_tracks.py): 36 schedules, 432 exact cache states, 864 root tracks and 1,728 valid locals. Includes implicit and nonidentity track maps, sparse output, clamping, same-key holds and one-epsilon ranges. `BB4A30` checks the child list for eight traversal settings. |
| `B05310`, `ADC030`, `C41730` | [Reference tracks](native_tracks.py): 509 exact locals on nine rigs of 1–127 bones, including word boundaries, dense masks, absolute character frames and identity deltas. [Reference states](native_machine.py): 84 direct, selector and blender schedules, including changing slots, synchronized descriptors in both orders, cuts and interrupted fades. 2,856 exact generated root translations, 130 frames with no control, 3,518 clocks and movement entries, 3,698 clip updates, 2,288 deliveries. Visitor weight error ≤1.2e−7. |
| `BB4900`, `BB4C12`, `BB4EDC`, `BB5146`, `BBD9D0`, `BB49A7` | [Stock offsets](native_offset.py): 72 schedules on three `weaponadjustment.hkx` bindings, 1,080 cache states, 86,400 exact locals including 1,031 changes. Checks 552 acquisition attempts, 468 lookups, 176 diagnostic branches and 96 releases. Supplied provider decisions, availability and 80-bone poses; skips diagnostic formatting. |
| `AF2940`, `B01210`, `B00F90`, `B00F6F` | [String and rejected guards](native_machine.py): 88 schedules, 440 snapshots of state, time, effects, notifications and sync word. Six strings with a null game callback and five rejected expressions, including the Troll stagger condition. Local and wildcard priority fallback, condition bypass, cuts and fades. |
| 59954 `B1BA30` → 59960 `B1BAB0`; 59530 `B01E50` | Effect and blender call 60046 `B26820`. The effect supplies linear progress for synchronization. |
| 60047 `B26DE0` → 60045 `B264A0`, 58545 `ADC6B0`, 58546 `ADC8D0` | Shared IDs, phase extraction and mapping. Unit-speed cyclic pairs including no common markers, extras and rotations up to eight markers. |
| 59962 `B1C160`, 59948 `B1B7C0` → 59961 `B1BFF0`, 59955 `B1BA40` | `END_MODE_NONE`, float remaining and elapsed time, completion predicate. Synthetic schedule: sync, update, inspect completion. |
| 59303 `AED200` → 59302 `AECF00` → 64112 `BF1D70` | Complete transform tracks: linear translation/scale, hemisphere-corrected normalized quaternion lerp. |
| 65508 `C4A170` → 65509 `C4A1B0` → 65517 `C4AC00` | Interleaved animation sampling, tested separately from blending. |
| 59534 `B027F0`, 59535 `B028E0`, 60040 `B236F0`, 59528 `B01DF0` | 1,221 activation and weight checks each, including descending deer keys. Generator output with masks, reference threshold, additive passes and subtraction. |
| `B018B0`, `B01990` → `B027F0`, `B01BB0`, `B01E50` | [657 live blender sequences](native_blender.py), including 400 synchronized. 15,465 exact snapshots including initialization: 7,702 activations, 6,425 deactivations, 30,518 update deltas, 4,056 seeks, 31,795 local/elapsed clocks, 9,343 events and 30,763 playing entries. The 132 overlay runs also check 8,976 validity decisions and 8,272 local transforms exactly. |
| 58522 `ADBA30` → 59467 `AFF450` → 60016 `B1ECB0` → 60021 `B1F540` | 128 sequences use REAL inputs, 18,344 native copies across 2,432 exact order and member snapshots. 64 vary clip speed: 3,648 rate fields including inactive slots. |
| 58510 → 59327 `AF10B0`; 58357 `ACDFE0` → `ADC520`, `ADC8D0`, `AE90A0` | [320 nested sequences](native_tree.py) with up to three blenders. 6,720 exact snapshots, 29,536 active records, 68,768 REAL copies, 27,712 update deltas, 5,696 seeks, 7,340 events and 15,232 playing entries. |
| `B02094`, `B0242C`–`B024A3`, `B22815` | 136 additional nested sequences with additive groups and live subtraction. 2,856 exact snapshots, 12,390 active records, 24,530 REAL copies, 11,754 update deltas, 686 seeks, 1,178 events and 7,248 playing entries. 2,286 hint/subtraction pairs, 11,424 validity decisions and 8,816 local transforms exact. |
| `B03820`, `B037F0` → `AECA70`, `B023E0` | [128 nested selector and difference schedules](native_tree.py): 2,688 exact snapshots, 15,042 active records, 1,818 selected hints, 1,680 group hint/subtraction pairs, 2,393 events, 7,734 visitor entries, 10,752 validity decisions and 8,900 local transforms. Includes repeated arm pointers, sparse and dense overlays and changes on synchronized parents. |
| `B01C79`, `B02371`, `ACE14A` | 240 nested master schedules: 3,600 exact snapshots, 17,128 active records, 37,048 REAL copies, 16,184 update deltas, 1,808 seeks, 3,242 events and 7,416 playing entries. |
| `B01E50`, `B01DF0`, `ACDD80` | [Stock blender subtrees](native_saved_blender.py): 91 snapshots each. Staff: 218 clip clocks, 12 deliveries and 9,009 published local transforms. Sabre cat stagger: 146 clocks, 15 deliveries and 5,824 transforms. Two-handed stagger: 164 clocks, 16 deliveries and 9,009 transforms. All exact. The native fixture uses the saved descriptors, masks, trigger tables and spline bindings with a resolved REAL input. Managed replay loads the original behavior. |
| 60016 `B1ECB0`, 59545 `B034E0`, 59546 `B03500`, 59555 `B03970` | [Selector bindings](native_selectors.py) with `--stock`: 20 synthetic and 582 stock layouts. 7,841 exact comparisons each for the copied byte, clamped index and rebuild bit. |
| 59548 `B03600`, 59551 `B037F0`, 59553 `B03820` | 190 selector trees, 3,780 exact snapshots including 9,516 active records, 22,520 copies, 498 seeks, 1,292 events and 4,380 playing entries. Six native dense output forwarding checks, in place and out of place, 1/4/46 bones. |
| 58510 `ADAE70` → 59546, 65237 `C436B0` | 144 selector machine schedules, 2,880 exact steps with 4,245 clip deltas, 1,200 effect deltas and 850 seeks. 3,957 playing entries, maximum weight error 1.20e−7. Includes 36 gated timer schedules. |
| `AF14B1`, `B01DF0`, `C436B0` | [Masked selector and blender paths](native_selectors.py): 144 schedules, 3,600 snapshots, 14,360 active records, 6,624 clip updates, 2,460 events, 6,896 visitor entries and 13,392 exact valid local transforms. Includes sparse clips, simultaneous parents and repeated descriptors within one blender. |
| `B021B0`, `B2686D`, `AD0EA0` | [Changes of timing parent](native_selectors.py): 144 schedules, 3,600 snapshots, 13,344 active records, 5,808 clip updates, 1,400 seeks, 3,268 events, 6,072 visitor entries and 12,384 exact valid local transforms. Includes automatic and explicit masters, nested selectors and independent parametric inputs. |
| `AF14B1`, `B021B0`, `AD0EA0` | [Shared synchronized groups](native_selectors.py): 128 schedules, 3,968 snapshots, 17,088 active records, 7,264 clip updates, 1,184 seeks, 2,284 events, 7,488 visitor entries and 14,496 exact valid local transforms. Includes ascending and descending keys, masked overlays and repeated selector slots. |
| `AF175D`, `AD0EA0`, `BB3C20`, `BB42E0` | [Direct and masked attacks](native_tree.py): 288 schedules, 7,968 snapshots, 48,376 active records, 19,376 clip updates, 5,632 seeks, 3,644 events, 20,208 visitor entries and 31,312 exact valid local transforms. Checked the delta parent on 4,960 two-path records. Includes 1,376 crossing snapshots and retirement during a crossing. |
| 59252 `AE7B20` → `AE9760`, `AEB420` → `AEA660` | [576 fresh activations](native_annotations.py), 3,564 merged triggers, 10,944 clock/completion and queue snapshots, 8,948 deliveries exact. Includes loops, trims, enforced durations, relative-to-end and acyclic events, duplicate IDs and flag 16. |
| 59253 `AE8210`, 59274 `AEA3C0`, 59257 `AE87D0` | 682 activation times and 12,216 exact clock, event and embedded-motion comparisons, including 2,196 nonpositive-rate single/loop steps and 1,296 single/loop/controlled steps with enforced duration. |
| 59490 `B00220`, `AE9230`, 59278 `AEAB00` | 3,456 re-entry steps starting with a pending effect; 1,088 echo records. |
| `AEA30D`, `AE843B`, `AE8E80`, `AE91CB` | [Mode 3](native_ping_pong.py): 108 controls, 2,376 exact direction bits and clocks, 32 re-entry schedules, 48 graph schedules, 3,072 steps, 4,152 clip updates, 1,008 effect updates and 72 seeks. |
| `AE91FA`, `AEA1FE`, `AE8539` | [Synchronized modes 2 and 3](native_noncyclic.py): 144 synthetic schedules, 5,760 steps, 9,013 exact local/elapsed clocks and completion/direction pairs, 9,265 clip deltas, 2,774 effect deltas and 731 seeks. Includes trims, zero to two markers, interruptions and changing blender membership. |
| `B1B7F0` → 59491 `B002F0`, 59398 `AF88C0` | 48 child event-mask checks and 98 retirement cases. |
| `AF2340`, `AF2940` → `AF7A40`, `AF2690` → `AF7C00` | Persistent machine activation, event gates, arbitration, interruptions and updates. 477 sequences including 256 seeded cases, 6,534 exact snapshots each of state, previous ID, state time, pending and playing targets, ordered notifications and sync word. |
| 59511 `B00F90` → 60024 `B1F920`, 59510 `B00F20` → 60025 `B206B0` | [Expression compiler and evaluator](native_expression.py): all 43 nonzero operator IDs, 3,650 synthetic values and decisions, including 300 RNG state checks. `--stock` adds 3,580 values and decisions plus one shared rejection. |
| 59688 `B084A0` → 59694 `B08C90`, 59687 `B083F0`, 59686 `B08130` → 59696 `B08F90` | [Expression modifiers](native_evaluate.py) under 58510 with `--stock`: 340 sequences, 3,020 steps, 8,876 statement evaluations, 6,510 ordered word writes and 1,035 event requests exact. |
| 65200 `C41864` → 58510 `ADAE70`, 58344 `ACD4B0` → 58377 `ACFC70`, 58329 `ACBC60` | Two FIFO passes around a real graph update. 26,614 steps across 1,081 sequences: both dispatch passes, pending queue, state/time, active effects, ages, clip order and clocks exact. |
| `AF41A3`, `AF2831`, `AF2940` | [Notification payloads](native_machine.py): 32 flat and 64 linked schedules, 2,688 steps, 7,088 ordered machine deliveries and 96 pending records exact. Includes 1,680 deliveries with a string (560 empty), repeated IDs with different payloads, cascading exits, partial child maps and regular and elapsed-time child cues. The probe reads the payload pointer at `+8` in the 24-byte FIFO and in the receiving machine's event. |
| `AD0EA0`, `ADBA30`, `AE8210`, `AE90A0` | 180 direct bound schedules, single and loop, cuts and overlapping effects. 4,320 exact steps, 5,508 clip deltas, 1,188 effect deltas and 84 seeks. 5,292 playing entries, peak weight error 1.79e−7. |
| `AF130D`, `B1B750`, `B1BA56`, `B1C160` | 180 independent and synchronized REAL duration schedules, 4,320 steps, 1,845 exact duration and remaining-time pairs (102 negative remainders), 6,585 clip updates, 2,265 effect updates, 210 seeks. 6,165 playing entries, peak weight error 1.79e−7. Clone binding offsets are pre-resolved. |
| `B1C160`, `B1C330` | Source end and capped duration: 144 schedules, 4,608 steps, 963 mode-1 and 454 mode-2 exact deadlines, 6,235 clip updates and 1,627 effect updates. Includes interrupted synchronized effects and inactive source clocks. |
| `58510` → `ACDD80` | [Saved 1HM release](native_attack.py), 30/60 Hz, early, in-window and automatic release with the `defaultmale` project event mask: 300 steps, 307 clocks, 29 event deliveries, 7 active deadlines and 29,700 published locals exact. |
| `AEB484`, `AE82FD`, `AEA1E8`, `AE9F35` | Mode 2: 24 controls, 288 exact clock, completion and queue results, including reverse sweeps with embedded reference motion. 48 graph schedules, 1,248 exact steps, 1,893 clip deltas, 396 effect deltas and 1,797 playing entries (peak weight error 1.20e−7). |
| 58366 `ACE720`, 58381 `AD03A0`, 59400 `AF8B90`, 59372 `AF4A30`, 59405 `AF8D30`, 59380 `AF56F0` | [Two-machine schedules](native_nested.py) including [nested drives](native_shared_drives.py): 1,333 sequences, 24,901 exact steps, 64,516 ordered deliveries, 16,291 child updates, 1,459 activations and 1,423 deactivations. 39,921 playing entries, peak weight error 2.39e−7. |
| `AF7339`, `AF9570`, `ACE0D4`, `AD0EA0` | 338 three-machine schedules: 6,074 exact steps, 19,479 ordered deliveries, 9,602 child updates, 11,473 clip deltas, 5,399 effect deltas and 870 seeks. Includes simultaneous transitions at all levels, suppressed branches, forced grandchild entry and 10,489 playing entries. |
| `AD022D`, `AD0277`, `AD0362`, `AF8D6A` | [Dormant grandchildren](native_nested.py): 128 schedules, 4,424 steps, 14,157 ordered deliveries, 5,902 clocks, 6,408 clip deltas, 1,984 effect deltas, 800 lifecycle calls and 464 consumed indices exact. Includes 120 two-level global entries, active intermediate ancestors, reversed state arrays, private event IDs and second-pass clip cues. |
| `AD0999`, `ACFF9D`, `ACFFB3` | [Conditional global entries](native_nested.py): 864 schedules, 22,464 exact steps and 50,366 ordered deliveries. The probe checks the context graph and reads the native condition result: 1,248 true and 864 false. Includes equal priorities, a lower-priority true condition, changing INT32 values, linked event IDs and two dormant levels. |
| `ACFFDC`, `AD022D`, `AF7339`, `AF8D6A` | [Competing siblings](native_nested.py): 720 schedules, 22,320 exact steps, 74,716 deliveries, 1,152 condition decisions, 864 global index stores and 1,280 consumed indices. Both owners entered the routing path together 288 times: 96 cuts bypassed the first activation, 96 retained one fade and 96 retained two. Includes synchronized effects, 1,008 seeks and 28,968 published clocks. |
| `AF4A70`, `ADBA30`, `B1C160` | [Bound global effects](native_nested.py): 120 schedules, 2,856 exact steps, 1,114 duration/remaining pairs, 452 start fractions, 312 seeks, 3,970 clocks and 9,602 deliveries. Includes two dormant levels, parent overrides, `0xf00` and 78 frames with simultaneous live timings. |
| `AF15BA`, `B1ECD2` | [Linked effect scope](native_nested.py): 96 schedules, 2,976 exact steps, 832 ancestor duration/remaining pairs, 416 fractions, 336 seeks, 4,000 clocks and 6,924 deliveries. Two variable permutations, swapped event IDs, parent overrides and a local return using the child table. Checks the graph pointer on all five effect activations per schedule. |
| `AF7258`, `AF7339`, `AF8D6A` | [Global nested targets](native_nested.py): 192 schedules, 6,336 exact steps, 7,552 clocks, 23,928 ordered deliveries and 960 consumed indices. Includes 384 dormant entries, 192 local returns, reversed state arrays, linked event IDs, conditional edges and synchronized effects. |
| `ACFFDC`, `AF133C`, `B2A240` | [Wrapped global siblings](native_nested.py): 432 schedules, 6,480 exact steps, 27,444 deliveries, 6,816 BOOL writes, 2,304 lifecycle calls and 7,560 clocks. Includes a third machine as source, shared and distinct latches, cloned and in-place modifiers, bound durations and all three explicit event masks. |
| `AF4AE8`, `AF4B2C`, `AF58D3` | [Parent effect selection](native_nested.py): 240 schedules, 8,640 exact steps and 23,268 deliveries. Of 720 entries, 296 cut, 260 synchronized and 164 used an independent fade. Includes differing local and wildcard guards, unrelated event IDs, trigger windows, disabled conditions and linked owners. |
| `AD0A70`, `AD0BA8`, `AD0020` | [Eventless globals](native_nested.py): 108 schedules, 3,348 steps, 5,508 deliveries and 3,780 clocks. The fixture checks registration order, including ties, and traps unexpected guard calls. No guard ran on the 1,224 active or 2,124 dormant snapshots, even with an always-true condition. |
| `AD0362`, `AF4A70`, `AD0EA0` | [Global interruptions](native_nested.py): 576 schedules, 8,640 exact steps, 37,820 deliveries, 13,408 clocks, 14,780 clip updates, 6,228 effect updates and 468 seeks. All 576 globals interrupted the incumbent. Of 432 new blends, 336 blocked a subsequent local return. The probe checks the returning clip's delta parent on 88 shared updates. |
| `AD0362`, `AF7C60`, `AF7CE0` | [Additional stock global flags](native_nested.py): synthetic graphs with `0x2500`, `0x2d04`, `0x2f00`, `0x504`, `0x700`, `0xc20`, `0xd02`, `0xd06` and `0xf06`. 432 schedules, 7,488 steps, 8,240 clocks, 17,554 deliveries and 648 consumed indices. Includes 2,880 child queue snapshots with 144 pending targets. |
| `AF7339` → `AF8D6A`, `AF10B0`, `B2A21E` | 168 machine-arm schedules: 3,192 exact steps, 7,848 ordered deliveries, 1,440 child updates, 6,004 clip deltas, 1,392 effect deltas and 88 seeks. Includes delayed consumption of a forced entry, reactivation, a sibling ladder and 5,464 playing entries. |
| `AD03A0`, `AD0EA0`, `ACBF23` | 144 gated machine arms under one or two independent blenders. 2,736 exact steps, 8,188 ordered deliveries, 1,824 child updates, 1,584 timer updates, 3,092 gate deliveries, 6,240 clip deltas, 1,224 effect deltas, 96 seeks and 5,760 playing entries. |
| `AF2950`, `AF7A0B`, `AF28E5`, `B2A21E` | Two machine-bearing trees across cuts and fades: 84 schedules, 1,596 exact steps, 7,076 ordered deliveries, 1,476 child updates, 3,932 clip deltas, 1,196 effect deltas, 118 seeks and 3,536 playing entries. |
| `ACE720`, `58510`, `65198` | [Two simultaneous machine arms](native_nested.py): 112 schedules, 2,800 steps, 6,278 clocks, 9,080 deliveries, 14,784 ordered output writes, 56 forced entries and 56 seeks exact. 2,800 masked translations within 4.77e−7. |
| `ACE720`, `58510`, `63118`, `65198` | [Bone switches with two machines](native_nested.py): 224 schedules, 5,600 steps, 10,742 clocks, 16,394 deliveries, 29,856 ordered machine writes, 56 forced entries and 1,528 shared turn angles exact. Zero and positive masks, cuts, fades, simultaneous transitions and retiring wrappers. Generated translations within 4.77e−7. |
| `ACE720`, `58510`, `65237` | [Common child](native_nested.py): 112 schedules, 2,800 steps, 3,944 clocks, 8,946 deliveries, 15,072 ordered writes, 672 lifecycle calls and 28 seeks exact. Both parent lookup tables resolve to descriptor 2; descriptor 2 points back to the first parent. Includes bone switches, independent and master-0 blenders with a zero-motion first path. |
| `AF175D`, `58510`, `65198` | [Default turn around the override machine](native_nested.py): 148 schedules, 3,700 steps, 5,824 clocks, 9,752 deliveries, 20,328 ordered writes, 2,804 turn angles and 3,700 world rotations exact. Includes 56 pose echoes during interrupted transitions. |
| `AF175D`, `58510`, `65198` | [Direct default sharing the override machine](native_nested.py): 148 schedules, 3,700 steps, 5,824 clocks and visitor entries, 6,180 clip updates, 2,576 effect updates, 9,752 deliveries, 592 lifecycle calls and 20,328 ordered writes. Generated translations within 4.77e−7. |
| `ACE720`, `58510`, `65198` | [Clip overlay on a machine](native_nested.py): 224 schedules, 5,936 steps, 11,976 clocks, 12,608 updates, 11,668 deliveries, 22,232 ordered writes and 112 forced entries exact. Fixed switches and selector paths that share the same default machine, including repeated slots and mask zero. Generated translation error at most 4.77e−7. |
| `AE843B`, `AE9230`, `65237` | [Returning direct clips](native_machine.py): 192 schedules, 4,992 steps, 10,300 updates, 10,032 controls and 2,196 pose echoes exact. Two- and three-state cycles, capacities two and three, all four re-entry modes and three event masks. Peak visitor weight error 1.20e−7. |
| `AD0EA0`, `AF175D`, `BE03D0` | [Interrupted returns through a child machine](native_nested.py): 144 schedules, 3,744 steps, 9,344 clocks, 9,968 clip updates, 7,280 effect updates and 216 seeks. The native probe checks the delta parent and event mask on 1,056 two-path updates. |
| `AF175D`, `58510`, `65198` | [One machine shared through a turn](native_nested.py): 112 schedules, 2,800 steps, 4,464 clocks, 7,352 deliveries, 15,072 output writes, 56 seeks, 1,528 turn angles and 2,800 generated world rotations exact. Checked both parent count and delta source on each turn. |
| `AF1732`, `AF175D`, `C41730` | [Shared second clip under sibling machines](native_nested.py): 168 schedules, 6,552 steps, 14,208 clocks and visitor entries, 14,712 clip updates, 14,278 deliveries. One native generation per live control. All 792 two-parent records name the destination blender as delta parent; the source suppresses 264. Peak pose X error 4.77e−7. |
| `AF7FEA`, `AF8154`, `AF175D` | [Transferred machine arms](native_nested.py): 448 schedules, 18,816 steps, 41,696 clocks and visitor entries, 43,456 clip updates, 39,376 deliveries, 9,344 latch writes. Checked the delta parent on 1,920 two-parent records. Peak pose X error 2.39e−7. |
| `B1B81D`, `ACE230`, `AF3790`, `AF7C22` | [Live machine re-entry](native_nested.py): 444 schedules, 11,040 steps, 15,408 clocks and visitor entries, 15,960 clip updates, 4,120 effect updates, 23,472 deliveries, 38,328 ordered output writes, 298 consumed indices and 1,697 echo records. Includes both queue passes, simultaneous changes at three levels, and one shared control under two blenders. |
| `B03500`, `58510`, `65198` | [Selected machines](native_nested.py): 112 schedules, 3,136 steps, 320 switches, 4,512 clocks, 7,952 deliveries, 12,960 output writes and 56 forced entries exact. Published translations within 4.77e−7. |
| `B0356D`, `58510`, `65198` | Mixed machine/clip selectors with repeated slots: 112 schedules, 3,136 steps, 4,320 clocks, 5,340 deliveries, 9,616 output writes and 56 forced entries exact. Published translations within 4.77e−7. |
| `ACE720`, `AF14B1`, `58510`, `C41730` | [Machine and hand selectors](native_nested.py): 672 schedules, 18,480 steps, 30,808 clocks and visitor entries, 32,500 clip updates, 8,556 effect updates, 30,960 deliveries, 26,960 machine updates, 2,356 lifecycle calls, 336 forced entries and 58,632 ordered writes. Includes masked overrides, shared base controls, two-hand transfers and retiring effects. Peak pose X error 4.77e−7. |
| `ACE720`, `AF14B1`, `C41730` | [Repeated machine descriptors](native_nested.py): 224 schedules, 6,272 steps, 12,216 clocks and visitor entries, 12,864 clip updates, 2,872 effect updates, 10,680 deliveries, 864 lifecycle calls, 112 forced indices and 19,232 ordered writes. Peak pose X error 4.77e−7. Includes a bound zero-to-one weight, one- and two-clip bases, and a shared selector alternative. |
| `65248` → `AF3BD0`/`AF3B90`, `59410/11` → `63560/61` | [State tags](native_tags.py): 96 schedules across four machine owners, 1,536 exact ordered listener lists and words, 810 exact writes. Includes all exit permutations, equal priorities and values, negative priorities and an intervening external word write. The native fixture supplies one interned `iState` bucket and preallocated character storage. |
| `BE534A`, `AF40F1`, `BB2D00`, `BB2D60`, `AD21E0` | [State managers](native_istate.py): 20 live schedules, 370 updates, 100 exact stores. Includes reversed, duplicate and unresolved rows, changing inputs, cuts, fades, interrupted entries, retirement and recloning. Binding offsets and machine identity maps supplied. |
| `ADBACC`, `B1EFAC`, `B1F0A3`, `B01DF0` | [Mixed descriptor bindings](native_blender.py): 24 schedules, 408 snapshots with exact copy order, membership, clocks, events and four-bone poses. Local property 0 maps to character slot 3, variant 1. The probe clears the destination pointer before every update and verifies restoration even at zero weight. Includes normal and additive children, synchronization, smoothing and keep-active. |
| `63130–40`, `58510`, `65237` | [Cyclic direction](native_tree.py): 64 schedules, 1,600 exact snapshots including 204 in the crossing mode, 8,824 active records, 1,600 markers, 1,328 seeks, 4,066 visitor entries and 6,400 exact local transforms. Includes direct clips, nested ladders, shared and disjoint directions, zero duration, repeated and reversed fades. |
| `B018D9`, `B021B0`, `63140` | [Jump compass](native_tree.py): 48 schedules, 1,584 snapshots, 384 crossings, 7,088 active records, 3,432 clip updates, 928 seeks, 2,636 visitor entries and 6,336 local transforms exact. Master 0 has zero pose weight in 976 snapshots. Reactivating the frozen compass clears its previous descriptor membership, including for clips still active on the other path. |
| `BBAEB0`, `BBAF10`, `BBB160` | [One-shot assignments](native_evaluate.py): 96 schedules, 2,496 steps, 128 initial and 1,472 subsequent ordered writes exact. Entry only, exit only, paired, direct and listed, in-place and cloned. Includes 88 steps with multiple private calls. |
| `675110`, `6D3890`, `675269`, `6752BA` | [Direct jump action](native_jump.py): 240 cases, 27 stores, 213 rejections. Native target resolution, player/NPC dispatch branches, graph setting, identity check, scale and swimming. Synthetic interaction lookups and action service results. |
| `10C7CC0`, `1064A70`, `11033F0`, `AA7180` | [In-air controller](native_jump.py): 140 boundary cases (70 supported, 8 recovered, 62 continuing) and 270 steering cases. Checks state, velocity, peak, elapsed time, recovery position, support hit flag and request consumption. Includes moving surfaces, degenerate forward vectors and the correction cap. |
| `10C82D0`, `1066020`, `10C8652` | [Ground controller](native_jump.py): 384 supported and 192 unsupported updates exact. Includes 128 accepted and 128 pending jumps, 10 immediate falls, cast endpoints, normal threshold, anchor expiry, carried velocity, slopes and moving platforms. World queries supply a hit or miss. |
| `1065827`, `10658DB`, `106592E` | [Controller substeps](native_jump.py): 1,728 fresh contact checks and state dispatches. Includes 288 blocked requests cleared after the integration callback, 288 accepted, 288 launches, 120 immediate falls and 168 support landings. |
| `1064D20`, `10653B7`, `106591C` | [Controller frames](native_jump.py): 1,424 calls, 216 skipped, 976 single and 232 double. All 1,440 integration inputs and 1,248 support refreshes match, including rotated commands, the fixed clock and reuse of cached ground support. |
| `C2CF30`–`C2E268` | [Proxy simplex](native_proxy.py): 2,592 solves, 8,004 exact interactions. Includes 287 partial advances, 159 cases reaching four active planes, moving surfaces, friction, priority and singular contacts. Positions, velocities, times, penalties and status match exactly. |
| `1098E90`, `B9D340`, `BA04D0`, `10976A0` | [Proxy support](native_proxy.py): 1,320 manifolds, 3,714 extracted contacts, 2,124 supplied step decisions and 6,241 final constraints. Exactly 772 supported, 186 sliding and 362 unsupported surfaces; 350 `CanJump` and 664 `TryStep` results. |
| `1067E90`, `10C9FB0`, `10CA420`, `B37200` | [Capsule vs box](native_proxy.py): 2,040 synthetic contacts with real quadruped/biped orientation and box cast slots. 993 early rejections, 1,047 exact local rays and fractions, 151 hits and 896 accepted steps. |
| `10976A0`, `1067D50`, `1068740`, `10542B0`, `3227B0` | [Stair material and quadruped support](native_proxy.py): 1,320 support checks, 3,714 supplied contacts, 2,124 step probes, 561 early material passes, 767 box rays and 27 accepted blocked rays. Exact 1,814 material lookups, 2,953 support visits, 2,269 orientation notifications and 5,280 height slots. |
| `1098C90`, `1065ED0`, `10CA084`, `1065947` | [Integrated quadruped tilt](native_proxy.py): 512 three-frame sequences, 3,919 phantom casts, 1,961 listener passes, 1,511 step probes, 1,098 box rays and 3,896 ground rays. Exact anchors, 1,609 notifications, materials, movement and 1,536 pitch/roll updates. In 13 frames the last pass discarded all earlier contact heights. |
| `106531F`, `10660B0`, `1066290`, `1098A80`, `B65E30` | [Yaw and rotation](native_proxy.py): 1,024 adjusted yaw calls, 512 direct quaternion inputs, 1,488 exact phantom stores and 48 skips. [Full controller frames](native_jump.py) with modifiers: 1,424 frames, 216 skipped, 784 cancellations, 424 active adjustments and 1,440 exact integration inputs. |
| `1064D20`, `1098E90`, `1098C90`, `1098E20`, `2F0EF0` | [Persistent quadruped](native_stride.py): 128 ten-frame sequences, 1,545 substeps, 1,290 fresh checks, 2,770 phantom casts, 1,313 step tests, 120 unsupported-ground probes, 1,280 tilt rays. Exact through 1,280 actor positions. 244 cached frames changed phantom orientation. |
| `10645E0`, `1064D20`, `10C8030`, `10C7CC0`, `6B21B0` | [Integrated jumps and falls](native_stride.py): 80 sequences × 36 frames, 3,061 substeps, 64 jumps (34 launched within the request frame), 16 drops including eight blocked requests. Exact through 692 in-air substeps, 80 impacts and 2,880 actor positions. |
| `1098AE4`, `B9E824`, `B9F101`, `B661D0`, `B9F66A` | [Attached stride](native_stride.py): 2,880 frames, 3,000 substeps, 11,030 bounds, 5,150 casts (2,107 recasts, 408 empty), 35,418 ordered agent calls, 3,759 tilt rays, 22,905 box calls and 19,162 final cache slots. Exact through actor publication. |
| `1064D20`, `B669E4`, `CC3320`, `CC29A0`, `10DD570` | [Solid capsule stride](native_stride.py): 2,880 frames, 2,949 substeps, 10,884 bounds, 1,679 pair creations and 1,588 removals. All 5,055 casts, 3,825 agent visits, 3,963 feature caches, 2,105 initial and 186 swept contacts, 176 step tests, 3,855 tilt rays and actor publications exact. |
| `1064D20`, `C97D30`, `C9671B`, `10DD570` | [Overlapping ledge](native_stride.py): 2,304 frames, 2,393 substeps, 4,539 casts, 5,308 feature caches and 674 penetration axes in 315 frames. All 2,539 initial and 175 swept contacts, 829 step tests, 2,600 tilt rays and actor publications exact. |
| `CC1D30`, `C86A90`, `B3B650` | [Sphere-box casts](native_linear.py): 4,096 calls, 6,589 closest-point evaluations, 1,578 start contacts and 2,272 swept hits. Both collectors fired in 1,002 cases, including 91 with different normals. All sample positions, distances, normals and fractions exact. |
| `1098C90`, `B661D0`, `CC1D30`, `10DD570` | [Solid corners](native_proxy.py): 512 worlds, 1,536 frames, 5,405 bounds, 3,869 casts, 8,701 agent calls, 2,954 start contacts and 2,002 swept hits. All 1,939 solver advances and final publications exact, including 372 new recast contacts. |
| `B9EB60`, `B9F220`, `BA0AE0` | [Grazing sphere](native_proxy.py): 128 worlds, 384 frames and 800 casts. All 96 negative predictive fractions and 32 negative recast fractions, contact distances, 400 solver advances and final publications exact. |
| `C82560`, `C84A40`, `CC1D30`, `1098C90` | [Capsule corners](native_proxy.py): 512 worlds, 1,536 frames, 4,073 casts including 2,019 recasts. Exact 4,594 sphere-capsule and 4,662 capsule-pair agent visits, 2,935 initial and 1,895 swept contacts, 2,054 solver advances and 5,609 bounds. |
| `10DD570`, `10DD880`, `10DD8A0`, `10DD460`, `CE0A20` | [Collector history](native_collector.py): 768 updates, 6,845 offers, 4,880 solver acceptances, 1,466 enters and 1,315 exits. Exact ordered points, original keys, capacity growth through 16 and 12,288 retained-body counts. Native allocation, copy, compaction and destruction use a supplied raw heap. Another 2,192 retained entries match through `1098DC1` in capsule corners. |
| `B444D0`, `B445A0`, `10941A0`, `10DDAD0` | [Triangle bounds, rays and point arrays](native_collector.py): 4,096 bounds and segments, 2,148 hits including 144 at zero. Exact 6,589 agreement scores and 8,192 ordered lists, with 1,495 rejected back faces and 1,213 removals. In 67 calls a rejected point still triggered removals. |
| `C93F60`, `C94B90`, `C84F40`, `C85210` | [Capsule-triangle](native_linear.py): cached and static queries agree on 4,096 cases, including 533 interior crossings and 235 equal-distance pairs with different points. Exact caches, planes, both slots, vertex IDs and 2,837 hits. Another 8,192 casts matched 13,882 evaluations, 2,834 start and 4,654 sweep deliveries. |
| `B4DFA0`, `C05380`, `B43D80`, `C85161`, `C85452` | [Triangle welding](native_linear.py): 186 exact table values, 2,837 callbacks including 576 modifications, 291 suppressed and 312 forced rejections. 8,192 casts matched 13,462 evaluations, 2,834 start and 4,463 sweep deliveries. Welding changed the emitted records in 1,328 casts. |
| `B663A2`, `10DD570`, `B9F0D1`, `1098C90` | [Triangle corners](native_proxy.py): 512 worlds, 1,536 frames, 3,716 casts including 1,850 recasts, 8,331 agent visits and 4,831 weld decisions. Exact 4,744 offers, 6,241 linked array entries, 2,369 history entries, 1,866 solver advances and 5,252 bounds. Fixed transforms, supplied velocities, edge codes and step decisions. |
| `10DD570`, `AA3780`, `B3A110`, `7E9810` | [Dense collectors](native_collector.py): 192 schedules, 576 frames, 1,166 casts, 16,233 start and 4,888 sweep offers. Exact array sizes, capacities, sweep permutations and 584 solver advances. A stable sort differed in 168 casts. |
| `B34430`, `C2E590`, `C7B460`, `B66850`, `CC2EF0`, `C95760` | [Agent registration and GSK seeds](native_linear.py): 2,048 capsule-box creations, all 16 initial vertex combinations and 18 box directions with negative zero. Relative frames, directions and IDs exact. Native creation (1,620 calls) and removal (917 calls) reproduced the supplied-factory solid-corner vectors byte for byte. |
| `CC29A0`, `C95A90`, `C977D0`, `C980D0` | [Capsule-box publication](native_linear.py): 8,192 persistent queries, 828 penetration branches, 1,799 edge pairs, 3,664 contacts, 4,409 cache writes including 1,623 on misses. Exact from geometry and the preceding cache. |
| `C95B84`, `C981E0`, `C983F0`, `C98D80` | [Capsule-box search](../../src/HKSK/Simulation/CapsuleBoxSearch.cs): 13,896 exact passes including 1,015 edge-triangle and 159 point-tetrahedron reductions, 410 triangle flips and 828 penetration decisions. All 4,409 writeback decisions exact. |
| `C95CDC`, `C98D80`, `C98FD0` | [Near-tied tetrahedra](native_linear.py): 576 warm starts, 384 near ties (128 per dropped slot), 192 direct rankings, 1,728 exact passes including the subsequent support, publication and cache. |
| `C97D30`, `CC5310`, `CC8BE0`, `CC8500`, `CC5F90`, `C979E0` | [Capsule-box penetration](../../src/HKSK/Simulation/CapsuleBoxPenetration.cs): 828 seeds, 4,807 supports, 830 tetrahedra, 1,052 projections and 828 selected faces exact, including two restarts and 97 five-vertex reductions. |
| `CC2EF0`, `CC1D30`, `CC29A0` | [Capsule-box casts](native_linear.py): 4,096 casts with separated cores, including 602 initial surface overlaps. All 7,872 closest queries, 1,302 intermediate cache changes, 917 initial and 2,697 swept contacts exact. |
| `CC1D30`, `C97D30` | [Penetrating casts](native_linear.py): 4,096 casts starting with the capsule midpoint inside the box. One closest query each, 3,277 initial contacts and 2,688 zero-fraction swept contacts exact. |
| `CC2120`, `C86DA0`, `C84590`, `C81FF0`, `CC2B00` | [Static casts](native_linear.py): 20,480 calls on the same inputs as the five instance groups. All 32,329 samples, 8,574 initial and 12,561 swept contacts exact. The emitted records differed from the instance route in 8,222 calls. |
| `B3B650`, `CC2089`, `CC2466` | [Cast boundaries](native_linear.py): 1,536 calls with distinct supplied geometric and reported normals, 384 zero budgets and 192 intermediate misses. All 2,064 sample requests, 864 initial and 960 swept deliveries exact. |
| `C84390`, `C948D0`, `C01870` | [Capsule pairs](native_linear.py): 4,096 casts, 6,773 segment pairs including 395 zero distances and all nine endpoint masks. 1,522 start and 2,010 swept contacts exact. |
| `C81C70`, `C01AC0` | [Sphere-capsule](native_linear.py): 4,096 casts, 6,996 projections including 2,998 clamped endpoints. 1,280 start and 1,901 swept contacts exact. |
| `689370`, `6BE2F0`, `11E3A50`, `11E2320`, `1098800` | [NPC controller dispatch](native_distant.py): 1,024 calls, 578 ordinary and 121 alternate controller inputs, 351 triangle lookups, 26 misses, 325 placements including 271 orientation updates and 26 stationary commands. All 16,415 comparisons exact. |
| `68A011` → `1A53D0` → `2B04B0`, `6770A0` → `1098800` | [Exterior height and correction](native_terrain.py): 2,048 cases, 1,781 queries, 1,071 exact triangles, 998 relocations including 203 from fallback heights. All 97 exact 30-unit boundaries skipped correction. [Continuous feedback](native_physical.py): 1,120 frames, 672 queries, 55 corrections, 981 substeps, 351 Fall and 24 Land calls, 1,434 graph updates. |
| `689971`, `689C78`, `689CC6`, `689D89`, `689DE0` | [Actor frames](native_actor.py): 324 isolated player/NPC decisions plus 2,880 NPC frames with 3,075 real controller substeps. Exact input records, tilt, positions, action order and `VelocityZ`. 329 Fall and 88 Land requests, including eight blocked jumps with no impact. |
| `1065F50`, `10652CB`, `1066020`, `1065A00` | [Timed velocity](native_stride.py): 640 offers, 436 replacements, 2,880 NPC frames, 3,186 substeps. Exact through 202 split frames with active timers, 396 expirations and 415 moving frames with zero commanded displacement. |
| `1063B00`, `10C9CA0`, `10C9E60`, `1065947`, `10CA460` | [Quadruped tilt](native_proxy.py): 768 updates with 3,072 anchors, 3,063 ordered contacts and 406 supplied ray results (87 misses). Geometry, heights, casts, gain and both angles exact. Trigonometric CRT imports use float-rounded host math. |
| `1098C90`, `B9E4E0`, `BA0AE0`, `B65EB0` | [Single-surface proxy integration](native_proxy.py): 1,488 steps, 3,264 casts, 1,653 solves and 123 new impacts on recasts. Exact constraints, proposals, accepted positions, remaining times, final velocities and predictions. 70 quick steps retained time. |
| `7E9810`, `B9F720`, `BA06A0`, `BA18F0` | [Persistent corners](native_proxy.py): 512 three-frame scenes, 3,735 casts (140 with tied fractions), 1,877 refreshes and 303 new recast impacts. Exact ordered contacts, 1,419 steep probes, constraints, solves and publications; 928 frames began with prior contacts. |
| `BA18F0`, `BA06A0`, `BA04D0` | [Angular surface motion](native_proxy.py): 1,536 frames, 3,963 casts, 1,983 refreshes and 361 new recast impacts. 1,027 surface queries returned both a start and a swept point. Exact accepted contact coordinates, velocities, constraints and proxy publications. |
| `1098E20`, `6C0470`, `6B21B0`, `7DD840`, `2F0EF0`, `6BD530` | [Move finish](native_proxy.py): 976 events, 784 pending impacts, 623 consumed. Exact event and actor positions, 169 perk calls, 133 damage requests and 50 player feedback selections. The CRT power import uses float-rounded host math. |
| `7CF1E0`, `6A9681`, `10645E0`, `10C8030`, `10C7CC0` | [Controller jump](native_jump.py): 742 request checks (10 rejected), 702 launches and 2,808 air updates exact. Includes blocked and open ground gates, a second request in air, zero and tilted gravity, measured peak and elapsed time. Synthetic scene accessors supply position, velocity and world gravity. Separate 48-way navmesh edge probe assumes successful geometry checks and allocation; only six linked type-2 cases construct a message. |
| `63118` → `AECA70`, `BBD520`; `58510`, `65237` | [Bone switches](native_switch.py): 168 exact track sets (3,255 local slots including sparse holes), 54 schedules, 1,350 snapshots, 5,400 active records, 4,050 visitor entries, 1,026 events and 4,900 exact valid local transforms. Includes overlapping, negative, short and absent masks, non-unit scales and the 32-bit validity boundary. |
| `AD21E0`, `AF14B1`, `BB35E0`, `C436B0` | [Shared switch paths](native_switch.py): 224 schedules, 6,048 snapshots, 23,824 active records, 10,784 clip updates, 3,280 events, 11,216 visitor entries and 21,176 exact valid local transforms. Includes ascending and descending independent ladders, shared switches, nested selectors, sparse inputs and reactivation with both initial skip bits. |
| `B03500`, `AF14B1`, `BB35E0` | [Shared selectors on both switch arms](native_switch.py): 128 schedules, 3,456 snapshots, 16,848 active records, 5,984 clip updates, 2,312 events, 6,208 visitor entries and 11,536 exact valid local transforms. Includes nested switches and independently changing selectors. |
| `63118`, `ACDD80` | [Stock left-hand equip](native_saved_blender.py): 91 snapshots, 182 clocks, 4 deliveries and 9,009 exact published local transforms. The native fixture supplies the resolved mask from the character file. Managed replay loads the original descriptor binding. |
| `ACE720`, `AF2940`, `AF10B0`, `AF2690` | 280 sibling-machine schedules: 7,640 exact steps, 17,587 ordered deliveries, 8,704 child updates, 14,708 clip deltas, 7,068 effect deltas, 520 seeks and 13,754 playing entries. Both branches can transition on one event. |
| `AF10B0`, `B2A21E`, `AE7B20` | Shared dormant descriptors between two state trees: 72 cases, 1,872 exact steps, 360 activations, 252 deactivations, 4,860 clip deltas, 792 effect deltas, 396 seeks and 4,680 playing entries. |
| `AF14A9`, `AF1732`, `AF175D`, `AD0FA4` | Shared live clips: 216 schedules with cuts, fades, changing rates, three event masks and one or two timer wrappers. 5,400 exact steps, 564 activations, 498 deactivations, 8,943 clip deltas, 2,160 effect deltas, 1,134 timer updates and 8,685 playing entries. |
| `C41730`, `B03D40` | 16 additional shared-clip schedules with private wrapper outputs, 304 generated translations exact and rotations within 5.97e−8. 576 damping evaluations, 696 feedback writes and 576 twist angles match. |
| `AF14A9`, `AF1732`, `AD0FA4` | One blender under two independent parents, with gated timers and optional synchronized children. 144 schedules, 3,744 steps, 7,548 clip deltas, 489 seeks, 3,852 timer updates and 4,522 gate deliveries exact; 7,428 playing entries. |
| `C41730` | Shared group generation: 16 additional schedules, 304 translations exact and rotations within 1.20e−7. 912 damping evaluations, 1,088 feedback writes and 912 twist angles match. |
| `B00296`, `ACE230`, `B02500` | Return to a still-live blender under independent effects: 192 schedules, 4,608 steps, 15,252 clip deltas, 876 seeks, 7,858 timer updates and 8,933 gate deliveries exact. Includes all four re-entry modes, changing membership and marker synchronization inside the tree. |
| `C41730` | 16 additional returning-tree jobs: 384 translations exact, rotations within 1.20e−7, 928 damping evaluations, 1,048 feedback writes and 928 twist angles. Together the two sets match 16,064 elapsed times and 1,548 echo records exactly; peak visitor weight error 1.20e−7. |
| `AD0EA0`, `ACBF23`, `B09B60`, `B18FA0` | 180 schedules with gated timers on individual blender arms, 36 with outer BOOL writers. 4,500 exact steps, 3,675 timers, 6,153 gate deliveries, 2,025 BOOL writes, 8,640 clip deltas, 1,980 effect deltas, 2,310 seeks and 8,100 playing entries. |
| `C41730`, `ACF9EF`, `B196F0` | 64 schedules with damping and twist inside blender arms. 1,024 steps including 64 skipped jobs, 960 generated translations exact and rotations within 5.97e−8. 1,600 damping evaluations, 2,472 feedback writes and 1,344 angle copies match. |
| `C41730`, `B196F0`, `B22815` | [64 additional schedules](native_twist.py) on additive clips and nested mixed, all-additive and difference outputs: 1,024 steps, 960 generated translations and rotations, 1,936 damping evaluations, 2,608 feedback writes and 1,552 angle copies exact. Includes lists, stacked wrappers, gates and skipped jobs. |
| `B0B670` | Replayed private inputs and synthetic ray responses from the seven historical movement runs above through the saved six `Scan*IK` and two `PadLevel` modifiers. 2,918 world tracks, 5,836 leg records, 9,896 rays and 134,228 local transforms exact. This checks the individual operations, not the scene or the whole graph. |
| Nested blenders and selectors | 352 of the schedules use two live trees inside the child. 5,680 exact steps, 11,631 clip deltas and 2,068 seeks. Parameters change on entry, interruption and retirement. |
| Nested modifiers in the same fixture | 408 parent-wrapper schedules (8,412 steps) and 144 child-list/chain schedules (3,024 steps). Combined: 7,832 timer updates, 9,249 BOOL writes and 3,935 gate deliveries. |
| 65198 nested outputs | 36 additional drive schedules within that total. 981 wrapper outputs, 20,115 exact final fields. Parent writes preserve the other tracks' partial on-fractions from the child effect. |
| 58357 `ACDFE0` → 59259 `AE90A0` | 870 of the two-machine schedules synchronize the child effect. 4,102 exact seeks, including simultaneous transitions, repeated rebuilds, one or two markers and duration-only clocks. |
| 58510 → 58383 | [168 wrapper chains](native_modifiers.py) around direct clips, depths 2–4. 3,192 exact steps, 9,492 timer updates, 5,574 BOOL writes, 8,600 gate deliveries and 270 seeks. |
| `ADAE70` → `AF2690`, `B29F40`; 65237 `C436B0` | 519 additional machine sequences with live blenders, 9,612 exact steps including 21,630 clip deltas, 4,410 effect deltas, 4,836 activations and 4,692 deactivations. 20,514 post-step playing entries at a 25 ms offset, times and rates exact, peak weight error 1.36e−7. |
| 59259 `AE90A0`, target in `XMM1` | 977 ordered seeks in direct machine graphs and 4,632 in machine trees, exact including repeated seeks in one step. |
| 59311 `AEF170`, 59899 `B18FA0`, 63314 `BBBD30` | [535 modifier sequences](native_modifiers.py), 8,919 exact graph steps, 10,632 timer updates, 914 leaf seeks. 3,858 post-step playing entries through wrapped states, peak weight error 1.27e−7. |
| `B0A030`, `B0A110`, `B0A390` | [216 range schedules](native_ranges.py), 6,912 direct graph steps, 8,172 history samples and 2,930 range deliveries, including 1,118 on zero steps. Clones and in-place nodes, overlapping/duplicate bounds, both modes, disabled events, string payloads, gates, enables, cuts and fades. |
| 59474 `AFFBEC`, 60022 `B1F750`, 63249 `BB8550`, 63251 `BB85A0` | 10,655 exact BOOL writes during the steps, all five output slots, inverted and ordinary values, both list orders. |
| 59711–59713 `B09AC0`, `B09AD0`, `B09B60` | 276 of those sequences use event gates. 11,346 exact dispatches with 1,794 changes of the active bit. |
| 60022 `B1F750`, 59310–59313 `AEF0F0`–`AEF420` | [Leaf enables](native_modifiers.py): 224 bound sequences plus 12 disabled controls, 4,248 exact steps. 11,810 BOOL input copies and 7,368 activation/deactivation calls, including the initial rebuild. |
| 58340 `ACCB40`, 58360 `ACE3F0`, `ACBF23` | [Cloned lists and gates](native_modifiers.py): 168 sequences, 3,024 exact steps, 1,156 copies, 1,734 lifecycle calls, 2,386 gate deliveries and 292 seeks. |
| `AD21E0`, `ACBF23`, `ACC1C2` → `B29F40` | Same schedules in place with `userData` 0 and 1: 6,048 exact steps, 3,932 copies, 4,442 lifecycle calls, 6,876 gate deliveries and 590 seeks. |
| 59467 `AFF450` → 60016 `B1ECB0` → 57195 `AA6960` | [Character BOOLs](native_properties.py) with `--stock`: 64 in-place controls and 99 cloned stock list bindings, 1,956 steps, 2,484 remapped copies and 2,106 lifecycle calls exact. |
| 63207 `BB7020`, 63209 `BB7090`, 63210 `BB70C0`, 63213 `BB72F0`, 63218 `BB75C0` | [Counter and exit events](native_signals.py) with `--stock`: 324 sequences, 4,968 exact steps, 1,128 initial thresholds, 5,042 matching events, 1,943 counter sends and 838 exit sends. |
| `B1F43E`, `B1F453`, `BB71B8`, `BB7673`, `AF2940` | 144 additional schedules, 4,608 exact steps, 1,104 INT32-to-BOOL copies, 28,793 ordered deliveries (5,123 counter strings, 666 exit strings) and 464 pending records. |
| `B1908D`, `BBBE11`, `BB7A6E`/`BB7B4A`/`BB7C35`, `BB2433`, `BBEF36` | [Modifier payloads](native_modifiers.py): 48 timer, 72 rising-edge, 36 contact and 64 look-at schedules. 4,180 exact steps, 8,353 deliveries (1,722 strings) and 960 pending records. Includes equal event IDs with different strings in different slots. All 400 look-at strings enter the FIFO during generation and wait for the next step. |
| 63224 `BB78F0`, 63226 `BB7970`, 63227 `BB7CD0` → 63229 `BB7D70` | [Rising edges](native_edges.py) with `--stock`: 311 sequences, 5,391 exact steps, 19,419 slot histories, 4,454 delivered and 970 suppressed requests. |
| 63306 `BBBA20` → 63823 `BDD870` → 63831 `BDDEC0` | [Speed sampler](native_speed.py): 233 synthetic queries; `--stock` adds 40,410 across 49 projects. Compared as raw float bits. |
| 58510 → 59311 → 63306, 65237 | 136 schedules, 2,640 steps, 2,942 sampler updates and 4,446 ordered graph writes including activation. 380 ladder playing entries, maximum weight error 5.97e−8. |
| 63243 `BB8310`, 63244 `BB8320` → 63349 `BBEA80` | [Value interpolation](native_interp.py) with `--stock`: 148 schedules, 2,896 steps, 4,512 exact results and deltas, 5,924 ordered writes plus 116 at initialization. 504 ladder entries, maximum weight error 1.20e−7. |
| 65198 `C41730` → 58343 `ACD1D0` → 58376 `ACF480` → 59566 `B03D40` | [Current-pose generation](native_damping.py) after 58510. With `--stock`: 219 schedules, 4,682 steps, 6,622 ordered writes plus 187 at initialization. |
| 59309 `AEEF80` → 59650 `B071B0` → 60055 `B277C0` | 4,638 bit-exact scalar results, sums and previous errors. 256 exact generated bone translations; 426 playing entries with maximum weight error 5.97e−8. |
| `B27820`–`B27885`, `B1F0BC` | 96 additional vector-only and mixed schedules, 1,920 steps. All 32,064 input, output and history components and 12,880 ordered publication components match bit for bit. |
| `B172B0`, `B17330` → 60073 `B29250` | [Character turn](native_turn.py): 960 exact pending angles, 600 worlds (peak position error 2.39e−7, rotation 5.97e−8). 64 graph schedules: 1,536 steps, 1,376 ordered calls and 1,152 generated worlds exact, including interrupted fades, skipped jobs, cloned and in-place enable changes. |
| 59914 `B194D0` → 64132 `BF2560`, 59918 `B196F0` → 60075 `B297B0` | [Twist](native_twist.py) with `--stock`: 273 exact chains and ancestor lists, 907 rotations, peak error 1.62e−7. Includes 49 cases using all 19 saved configurations and corresponding reference skeletons. |
| 63273/77/78 → 63350/51 | [BSLookAtModifier](native_look.py): 96 synthetic schedules and 128 saved configurations with `--stock`. Exact validity, 2,688 outside latches and event decisions, 11,808 local forward axes and 101,760 local transforms. Includes disabled links, camera override, two eyes, both continuation modes and rotated world input. Stock settings run on reference poses, including inactive species variants in shared quadruped graphs; one fails the rig size check. |
| 58510 → 65198 → 63278 | [Bound look-at](native_look.py): 64 schedules, 1,408 steps, 4,352 BOOL writes, 1,632 mapped deltas and VECTOR4 copies, 400 queued events exact. 1,280 generated rotations within 1.21e−7. Includes interruptions, skipped jobs, clone and in-place lifetimes, gates, BOOL/INT32 bone enables and REAL gains. |
| 65198 → 59309 → 59918 | 64 schedules, 1,024 pose comparisons (peak error 6.67e−8), 1,472 exact feedback writes, 896 exact angle copies. Damping and twist in either order in lists or separate wrappers, gate changes, prediction and interrupted fades. |
| 59309 → 59295 `AECA70` | 12 chains of two to five drive writers on distinct outputs. 39 intermediate track sets, 1,043 exact fields, including inherited sparse bone assignments and masks. |
| `B16640`, `B17090`, `B16DA0`, 65198 | [21 shared-writer schedules](native_shared_drives.py), 357 steps, 609 active writer records, 807 calls on 519 wrapper outputs and 11,314 exact final fields. |
| 59309 → 60069–71 | [Ragdoll control lists](native_ragdoll.py): 124 synthetic cases and all 239 saved writers with `--stock`. Exact track presence, 20,267 rigid and 13,740 powered fields, 83 durations, 532 mode fields, 3,026 mask entries, 363 sparse counts and 1,452 sparse target fields. Includes zero-capacity outputs, overlapping lists, disabled nodes and predicted passes. |
| 59952 → 59303 → 59286/93 | [Drive transitions](native_ragdoll.py): 363 three-effect chains, 1,089 replacement decisions, 6,534 fractions and 45,197 output fields exact. Includes holes in both palettes, unassigned tracks, zero weights, sparse counts and a separate three-frame character-pose capture check at each capacity. |
| 59528 → 59286/93/94 | [Control blenders](native_ragdoll.py): 363 four-level chains and 180 three-level chains with one live target track, 1,992 outputs. Exact agreement on 11,952 drive fractions, 9,960 presence decisions, 94,095 drive fields, 1,992 foot fractions and 21,744 gains. Includes zero weights, masked children, partial track 11, equal and differing palettes, and non-unit weight sums. |
| 58510 → 65198 | [Machine arm generation](native_shared_drives.py): 72 schedules, 1,512 steps, 3,672 ordered wrapper outputs, 2,484 foot writes, 1,512 final foot fractions and 14,256 final gains exact. Includes arm retirement and reactivation, nested fades, shared drive writers and an outer override. |
| `B22AC9`, `AEBD60`, `AEC01B`, `AEC669` | [294 additional five-level control chains](native_ragdoll.py): 1,470 outputs with mixed and all-additive passes, followed by ordinary parents. 8,820 drive fractions, 44,484 drive fields, 1,470 foot fractions and 14,148 gains exact, including unset lanes. |
| `65198`, `B0BA19` | [72 additive arm schedules](native_shared_drives.py): 1,512 steps, 3,960 wrapper outputs, 2,412 foot writes and 14,256 gains exact. Fractions exceeded one on 612 rows. [16 solver schedules](native_foot.py) with repeated and falling fractions above one: 256 generations, 640 rays, 640 legs and 2,176 local transforms exact. |
| `B228E5`, `AEC370`, `AEBBB1` | [294 control differences and their parents](native_ragdoll.py): 588 outputs, 17,320 drive fields and 5,508 foot gains exact. 138 differences published a negative drive fraction and 87 a negative foot fraction. [72 nested schedules](native_shared_drives.py) switched subtraction on and off: 1,512 steps, 3,780 wrapper outputs, 2,232 foot writes and 12,744 gains exact. |
| 59762/63/66 → 64167, 59321 | [Get-up](native_getup.py): 24 synthetic and 51 stock modifier/skeleton pairings. 1,650 exact timing snapshots and 136 exact initial transforms. Peak output quaternion error 6.83e−8. Includes chain mapping, driver loss, skipped calls, reactivation, invalid indices and different model and world up. |
| 63088–94 → 60844/45 | [Contact callbacks](native_contacts.py): 36 synthetic schedules and all 50 saved listeners. 862 exact graph steps, 934 registration lists and hit latches, 223 delivered and 15 suppressed requests. Includes gate re-entry, repeated contacts, pointer aliases, unmapped bones and transitions triggered in the second event pass. |
| 59713 → 59319 | [Sibling gates](native_modifiers.py): 112 schedules, 2,016 exact steps, 9,388 deliveries, 1,152 timer updates and 2,206 BOOL writes. Includes an outer gate, simultaneous switches, timer events, cuts, fades and synchronized entry. |
| 59252 `AE7B20` → 59279 `AEB420`, 59254 `AE85B0` | 2,934 clip activations after initialization and 2,934 deactivations. Actual layer additions and removals compared in order, including repeated cuts and capacity evictions within one step. |
| `B1B81D`, `B1BB97`, `B00220` | 336 shared-generator graph scenarios, 7,584 elapsed clocks and 2,142 echo records exact. All four re-entry modes, single/loop playback, both event passes, flags 0/2 and three event modes. |
| 59947 `B1B750`, 59950 `B1B7F0`, `B1BFA6` → 58357 `ACDFE0` → 59259 `AE90A0` | 93 graph cases with independent effects, up to three concurrent transitions, event masks, interruptions, retirement and positive destination start fractions. |
| `B1BF8D`, `B1C300` | 216 schedules with effect bindings, bound destinations or one/three wrappers. 5,184 exact steps, 1,506 copied fractions, 504 seeks and 8,808 clip updates. 168 tree schedules add 3,360 steps, 944 seeks and 7,573 clip updates across independent and synchronized blenders, nested groups and selectors. |
| `B1C26E`, `B1C2CA`, `B1BE90` | 192 nested-machine schedules with a nonzero fraction and all four independent/synchronized combinations. 2,784 exact steps, 9,134 deliveries, 5,974 clip updates, 3,190 effect updates and 608 seeks. |
| 58383 `AD0EA0` → 58544 `ADC520` → 58546 `ADC8D0` | 36,348 clip and 11,036 effect deltas exact at update entry. 136 single synchronized fades, 135 synchronized interruption schedules, 108 mixed schedules and 96 capacity cases, up to three concurrent effects. |
| 65237 `C436B0` → `BE1C00` | Playing entries from blenders, 180 distinct transition stacks of depth 1–3 and 16 shared effects. Peak pose/movement weight error 5.97e−8 over 556 stack entries. |
| 32585 `540780`, 32584 `540550`, 32703 `5487FD`–`548C92` | Cache remap, key packing and the animation-driven agent's sampling loop. |
| `7AAB80`, `7AAE50`, `7AAC20`, `15A8050`, `EDF900` | Animation-driven tweener: 96 activations, 576 frames, 5,184 exact rotation components. 42 frames retain motion without positive resolved weight; 195 retain after the process flag has cleared. |
| `67C65E`, `1213180`, `1231980`, `6B1580`, `689C78` | [NPC arbitration](native_arbiter.py): 576 frames, 20,736 persistent transform components, 2,304 rates, 4,032 command fields and 3,456 actor components exact. 120 positive process speeds with vetoed displacement and zero controller speed. |
| `1232870`, `1231B0B`, `1231E27`, `12327EF` | 192 frames each with zero, two and three registered tweeners. 960 ordered visits and 35,136 exact comparisons including independent transforms, handler bypass and tiny summed rotations. |
| `6B1AB0`, `67C58D`, `67C7F6`, `67CE22`, `67D142` | 252 synchronized NPC sequences, 1,764 deliveries and 2,016 movement updates. 52,920 exact components, 568 tilt requests consumed, 360 nonzero displacements without a fresh event, 244 nonzero displacements at zero process speed. |
| `6B1D94`, `6B7C40`, `555F30`, `BD3660`, `6B1E70`, `6B1F55` | [Ragdoll event placement](native_transform.py): 1,024 deliveries, 1,361 predicates, 443 actor writes (93 with blocked delta storage), 380 proxy placements, 4,713 ordered cache entries. 132 selected characters lacked the triggering pointer; 11 null selections used identity. |
| `BC0680` → `BCF480` → `BDA400` → `6B1E70` | [Live placement order](native_transform.py): 24 paired schedules, 960 frames, 1,320 graph updates, 1,728 subscribed events and 1,122 placements. Exact selected frames, process deltas, tilt, proxy and actor positions at each delivery. |
| `BCF13D`, `AC6F60`, `BCC98D`, `BCCCB7`, `BCCD11`, `BCF512` | [Attached ragdoll gates](native_manager.py): 1,920 wrapper passes, 846 updates, 960 suppressed outputs, 256 registrations, 713 scene writes, 860 subscribed deliveries. 226 absolute placements read a suppressed wrapper. All 4,596 buffered and 7,680 persistent locals exact. |
| `BCC98D`, `BCCC1F`, `BCCC5A`, `BCCCB7`, `BCCD0C` | [Ragdoll and quadruped IK](native_scene_foot.py): 960 frames, 1,222 updates, 970 solves, 164 ungrounded events. Of 960 suppressed outputs, 422 skipped both driver calls, 151 reset and 387 processed track 11. All 376 positive solves in that last group changed character locals without a scene write. Exact 17,822 buffered and 24,960 persistent locals. |
| `AC6F60`, `ACA000`, `BF3C40`, `BF3ED0`, `C02200` | [Ragdoll pose capture](native_capture.py): 512 driver calls, 454 captures, 5,732 bones at each of three stages, 1,798 reference fallbacks and 2,656 swept transforms including 1,124 extrapolations. All exact, including 92 mode-4 bases and 152 nonpositive character scales. |
| `BD9AD0`, `104FA60`, `BC9810`, `BC9920` | [Graph physics registration](native_registration.py): 2,252 offers, two worlds, 96 wrapper identities, 110,435 ordered slots and 228,288 reference counts exact. Of 1,631 pre-step and 1,676 post-step visits, 570 and 600 respectively repeated an inline graph through overflow. |
| `104AF64`, `B6E8A0`, `B6CE7C`, `10D5AC2` | [World clocks](native_registration.py): 128 serial schedules, 2,048 frames, 3,484 listener calls including 420 zero steps, 3,064 solver intervals and all clocks exact. Discrete and continuous simulations agreed with no islands or impacts. Lock services, broadphase maintenance and the solver are supplied. |
| `B80A30`, `B80A60`, `B80D60`, `B6CF8E` | [Rebased clocks](native_registration.py): 128 shifts across 2,048 frames, 3,484 listener calls and 3,062 solver and collision intervals. The endpoints differed in 32 intervals. All 44 subsequent listeners in the same frame received fraction zero. Three target/limit pairs, both simulation vtables, no pending impacts. |
| `B80E42`, `B6E286`, `B838A0` | [Rebased free worlds](native_islands.py): 24 worlds, 1,152 frames, 192 shifts, 8,772 pre-preparation sweep bases, 116 sleeps, 97 wakes and 3,440 solves. |
| `B6E295`, `B6E5F6`, `B6E5A5` | [Free worlds under pressure](native_islands.py): 2,019 budget scans, 557 refusals including 39 just after rebasing. 31 sleeps and 23 wakes on refused attempts. 3,440 solves and 6,912 exact final body states over 1,152 frames. Supplied allocator decisions and wake requests; no collision agents. |
| `B80E6C`, `C07140`, `B889C0` | [Rebased live rigs](native_registration.py): 480 frames, 96 shifts including five on split steps, 4,952 sweep bases, 1,206 agent visits, 720 solves and 6,865 point histories. Shortened epochs changed 339 poses, 70 world tracks, 58 transform event frames and 30 Actor frames compared with `groupedRigs`. |
| `BC9810`, `B6E295`, `B889C0`, `10D5280` | [Articulated solver pressure](native_registration.py): 480 frames, 937 graph callbacks, 176 refused attempts, 1,172 solves, 9,867 agent queries and 1,818 time changes. Refused attempts include eight activity changes and 110 contact histories. Forcing allocator success at `B6E299` preserved every frame clock but changed post-step locals in 341 frames and transform events in 84. Supplied availability, wake requests and solver storage. |
| `10D4CBF`, `10D5751`, `B57A30`, `B572E4`, `B5752C` | [Articulated collision recovery](native_registration.py): 485 reservations, 40 interruptions including 17 before the second active island, 320 refresh visits, 513 retained links, 2,605 unfiltered offers, 9,957 agent queries. Against `pressureRigs`, 40 extra callbacks changed 317 local-pose frames and 107 transform-event frames with identical frame clocks and 1,172 solves. |
| `B573A3`, `B5744A`, `B7EFF0` | [Changed filters during recovery](native_registration.py): 36 retries, 288 visits, 140 retained links, 130 filter removals and 26 zero-quality removals including 58 contact points overall. 2,518 offers and 5,183 queries. Against `retryRigs`, 385 local-pose frames and 89 transform-event frames changed with identical solver intervals and 1,172 solves. Supplied layer and quality changes at retry. |
| `10D5BE0`, `10D4610`, `10D6020`, `B7DBE0` | [Continuous event queues](native_toi.py): 192 schedules, 2,400 offers, 960 horizons, 14,945 listener calls and 1,018 accepted dispatches (523 simple). All 6,722 pending records exact. Stable sorting would change the visit order in 41 schedules. |
| `B7DCF0`, `B6F2F0`, `B8A870`, `C27CE0` | [Continuous impact response](native_toi.py): 2,048 events, 1,205 sliding, 900 breaches and 52 two-body selections. Both mixed speeds and final velocities exact, including 943 extrapolated sweeps and 1,025 restitution bytes at or below 38. |
| `C27D47`, `C27D56`, `B6F414` | [Nonnegative event speeds](native_toi.py): 2,048 additional responses, 256 zero speeds, 64 exact equalities, 524 early returns and 73 negative normal impulses. Impulses, velocities, mixed speeds and body selections exact. |
| `10D4310`, `10D6D90`, `B7DB50`, `10D63D0`, `10D6810` | [Simple TOI](native_toi.py): 128 worlds, 2,049 initial events, 625 freezes, 141 breaches, 3,753 invalidations and 4,863 removal callbacks. 418 immediate visits produced 232 supplied replacements. 598 retains/releases, 17 table growths, 2,424 deferred visits, 544 pending events and 1,152 final motions exact. |
| `B4DD41`, `B6E8F0`, `10D5F40`, `B6D6C0` | [Moved bodies](native_toi.py): 64 discrete and 64 continuous worlds, 381 resets (190 queued), 4,444 invalidations, 424 cancelled events, 1,272 removal callbacks and 602 survivors. Reversing the scan changed removal order in all continuous worlds and survivor order in 59. Supplied links, active boxes and a sweep accepting the encoded bounds without crossings. |
| `B4DDA5`, `B4DDC6`, `B80126`, `B80139` | [Nested placement flushes](native_toi.py): 128 worlds, 701 resets including 320 child requests, 224 dispatched at unlock and 96 after parent release. Depth up to five, 510 retain/release pairs, 8,192 invalidations and 1,404 removal callbacks. All 32 blocked schedules left a nonzero counter with an empty queue. Supplied flush requests and no crossings. |
| `B4DCDA`, `B6EA85`, `C039F0`, `B4DD78`, `B6C626` | [Fixed placements](native_toi.py): 426 resets, 5,112 invalidations and 340 inactive callbacks with listener removal, append and compaction. 86 detached calls including 42 after enqueue. Stable sorting would change visits in 85 of 128 worlds. Supplied membership changes, no entity teardown. |
| `10D70C0`, `11075D0`, `B894B0`, `10D7A70`, `B8A530`, `10D9820` | [Full TOI without constraints](native_full_toi.py): 1,024 horizon drains, 322 breaches, 648 single and 54 double selections. 756 reintegrations and primitive refits, 1,458 pending cancellations, 64 supplied bounds failures and 638 immediate empty queries. Workspace partitions, velocities, sweeps, queue and release order exact. Supplied TLS allocation. |
| `10D76F1`, `10D4790`, `C0B130`, `10D4CBF` | Same impacts through 702 broadphase batches. 677 reservation checks, 133 supplied refusals, 1,086 dispatched removals and 861 additions. 121 refusals still reached immediate recollision. Expanded keys, endpoints, pair lists, reservation sizes and dispatch order exact. |
| `10D7588`, `10D7694`, `10D76B3`, `10D7736` | [Membership at release](native_full_toi.py): 512 drains, 366 retained endpoints, 178 dropped before bounds. 183 surviving batches and 162 immediate queries. Reference counts and order exact. World membership changes injected at workspace release. |
| `10D5BE0`, `10D6346`, `B6DCB0`, `10D5600`, `10D5280` | [TOI limits and retry](native_toi.py): 96 schedules, 194 collision intervals, 3,283 supplied agent results/visits, 1,477 full-queue warnings, 529 responses, 65 interrupted drains and 98 refreshes. 15 bounds failures, 18 agent failures, 521 reverse removals and 1,362 pending records exact. Empty entity arrays with supplied tracks, response handlers and failure flags. |
| `104AF64`, `B6CD40`, `B6CEE0`, `B6DCB0`, `B6B7C0`, `10D4310` | [Live continuous frames](native_toi.py): 64 worlds, 1,024 frames, 2,843 listener calls, 1,434 integrations, 32 rebases, 568 status-2 and 633 status-3 retries, 4,302 post-collision callbacks, 6,026 responses, 2,856 removals and 2,295 pending records exact. Supplied solver, records, response results and failure flags. |
| `10D43C2`, `B6B4C0`, `104B047`, `104B08F`, `B5C350` | Same schedules with live listener growth, removal, nulling and compaction. 3,568 marker callbacks, 208 frames reaching the marker before the zero-delta listener. 7,935 pivot notifications from supplied entries, including 568 at status 2 and 1,173 at status 3; 2,323 callbacks with a residual count before reset. |
| `B7C220`, `B6E295`, `B6CE81`, `B7C320`, `B7C4A0`, `B7C510` | [Memory pressure](native_toi.py): 1,024 frames, 2,167 budget scans, 2,529 solver probes, 202 status-1 retries and 346 reductions. 757 general memory checks, 250 refusals, 1,293 collision retries, eight ten-retry cutoffs, 8,016 pivot callbacks. Supplied allocator results, single-body accounting, watchdog operations and collision output; no island splitting or body solve. |
| `B7C3AF`, `B7C3D1`, `B7B970`, `B7C47C` | [Watchdog splits](native_islands.py): 576 admissions, 3,481 scans, 4,084 probes, 1,239 split visits including 73 on new children, 1,196 connectivity tests, 795 threshold halvings and 1,090 reductions. Checked 27,776 union attempts and 5,987 action queries. Supplied topology, thresholds and pool availability; stopped before the body solve. |
| `B7C3B4`, `B6E2B8`, `B889C0`, `B6DF68` | [Watchdog rigs](native_registration.py): 480 frames, 4,305 probes, 149 split visits and two extra separations before solving, 721 solves and 6,796 point histories. Against `rebasedRigs`, 32 local-pose frames and four transform-event frames changed with identical clocks. Supplied availability and reduction callbacks. |
| `10D578B`, `10D5280`, `10D57FE` | [Continuous watchdog rigs](native_registration.py): same schedules with expanded bounds and discrete-quality sphere/capsule agents. 674 solves, 22 collision merges, 141 retained points, 7,088 queries, 6,566 solved point histories. Against the discrete fixture, 416 local-pose frames and 156 transform-event frames changed. No predictive TOIs. |
| `10D4790`, `10D49D2`, `C0B130`, `10D5280` | [Continuous links and supports](native_registration.py): two 480-frame runs, each with 619 positive steps and 1,238 island batches. 4,342 ordered visits with supplied empty agent outputs, then 10,319 real capsule support queries, 528 creations and 327 destructions. Expanded keys, endpoints, pair dispatch, history and publication exact. |
| `10D5280`, `C2F410`, `B7D840`, `B889C0` | [Articulated capsule/box support](native_registration.py): 480 frames, 619 positive steps, 9,556 discrete slot-10 queries, 610 creations and 432 destructions. 4,101 points including one four-point manifold. Caches, point IDs, dense slots, histories, constraints and publication exact. Fixed boxes changed 438 local-pose frames vs capsule obstacles. |
| `C05D80`, `C023C0`, `C2F850`, `C2F410` | [Timed capsule/box planes](native_toi.py): 256 links, 2,048 visits, 960 new plane queries, 64 stale discrete checks and 1,024 timestamp matches. All five simplex sizes, 1,297 separation exits, 36 keep exits, 335 manifold-only and 380 predictive dispatches exact. Search and manifold callbacks supplied empty results. |
| `C9B230`, `C02580`, `C9AE20`, `C987D0`, `C9C970`, `B7D9F0`, `10D5BE0` | [Predictive capsule/box casts](native_toi.py): 2,048 trajectories including 1,024 grazing cases. 1,986 searches, 4,109 advances, 433 angular limits, 2,315 refinements and 33 speed corrections. 1,390 queued impacts (284 simple), time, speed, XYZ, normal, distance, 60 material bytes and final agent cache exact. No add listeners; end manifold intercepted. |
| `10D5280`, `10D4310`, `10D6B4D`, `C9A890`, `C99EB0` | [Simple capsule/box pass](native_toi.py): 512 island-track queries with clear end frames, 494 impacts and discrete rechecks. Frozen motions, both caches, all five feature sizes, 422 accepted IDs and 72 rejections exact. Discrete add and process callbacks supplied. |
| `104AF64`, `B6E5A5`, `10D4790`, `10D5280`, `10D6D90`, `10D6810` | [Clocked casts](native_toi.py): 512 free capsules, one solver step and four frame markers each, 128 origin shifts. 494 impacts: 31, 112, 101 and 250 dispatched on markers 1–4 respectively. 1,064 pending snapshots, 422 accepted points and 72 rejections. Motion, expanded keys, TOIs, cache and clock exact. Supplied fixed-box link, manager callbacks and solver availability; one moving broadphase handle. |
| `10D8B10`, `10D95F0`, `10D7820`, `10D63D0`, `10D664C` | [Full-response casts](native_toi.py): 512 class 3–6 links over 2,048 frames. 494 first impacts, 497 class-7 visits and 497 predictive rechecks, including three natural second impacts. Sampled and reintegrated motions, refits, planes, simplexes, offers and clocks exact. Supplied link, scratch and discrete point rejection. |
| `B7D190`, `B7D3B0`, `B82800`, `B7D840`, `10D6810` | [Managed casts](native_toi.py): 512 class-2 links over 2,048 frames. 494 real contact attachments after freezing, 80 fast initializations and 414 callback requests. 912 attached snapshots. Geometry, properties, process delay, priority, master sizes and island usage exact. Supplied link and reserved constraint storage. |
| `B89EE3`, `B89F22`, `10D807C`, `10D8144`, `B8A470`, `C1AB60` | [Constrained casts](native_toi.py): 512 class-3/4 links, 494 first, 39 second and four third impacts. 537 contact solves, 548 point callbacks, 2,148 passes. 18 solves with paired normals, five friction blocks and 31 nonzero final normal impulse sets. Rows, callback speeds and flags, scratch impulses, core velocities, manager history, recasts and markers exact. Supplied link, storage and solver allocation. |
| `10D81E1`, `10D9310`, `1106E90`, `10D8A10`, `1107690` | [Critical casts](native_toi.py): 592 class-5/6 schedules including 80 variations of a failing pair. 720 solves, 3,019 passes, 890 checks and 1,154 projected speeds. 674 initial successes, 15 after one retry and 31 unresolved reports after four retries. Verified the selected point and property pointers, retained scratch, continued response and recollision. |
| `10D966D`, `10D8D9F`, `B8A6F0`, `10D812E`, `10D94D0` | [Budget casts](native_toi.py): 416 schedules, 535 responses, 36 filtered queries and 14 further filtered constraints. 306 solves, 1,192 passes. 89 storage and 90 count refusals. Supplied limits, stream weights and alternate decisions; native checks and both fallbacks. 81 held sweeps (75 capacity, six critical) and 454 refits. Exact motion, manager state and marker checks. |
| `10D8B10`, `10D95F0`, `10D9100`, `10D91B0`, `10D8690`, `10D9270` | [TOI frontier](native_toi_frontier.py): 256 eight-body topologies, 671 waves, 1,160 agent visits, 962 sampled neighbors, 2,448 constraints. 1,354 tests of supplied socket and normal rows, 1,611 projections, 631 selections, up to six waves. Agent and constraint order, flags, partitions, projected speeds and pending velocity reload exact. Narrowphase output and solver inputs supplied. |
| `B8A470`, `B8A4EF`, `C1AB60`, `10D9310` | [Mixed TOI streams](native_toi_frontier.py): 256 topologies, 669 waves, 1,117 incremental stream visits, 1,440 rewound visits and 615 critical retries. Checked 43,334 scratch values, 3,199 critical projections and 270 ordered reports (112 contact points and 158 sockets). Supplied schemas and wave schedules, native solver and report dispatch. |
| `10D4310`, `B65B50`, `B89F2F`, `C1F640`, `10D8459` | [Socket islands](native_full_toi.py): 512 three-body chains and triangles, 137 breaches, 442 initial selections, 687 waves, 864 compiled sockets and 900 reintegrations. Six schedules select more bodies after a full sweep. 580 critical retries and 189 unresolved reports. Exact rows, selection order, reports, motion, cancellation, refits and broadphase pairs. Supplied topology and allocation, no attached agents. |
| `B89EE3`, `B89F22`, `C1B999`, `C1BADC` | [Moving contacts and sockets](native_full_toi.py): 512 three-body schedules, 367 compiled endpoint manifolds, 485 fresh notifications, 31 immediate restitution responses and 67 friction blocks. Exact histories, 48,390 scratch values across 3,873 visits, 170 residual reports (six contact points), 879 reintegrations. Supplied attached contacts, no discovery. |
| `B8A6B0`, `B8A6F0`, `10D80A7`, `10D83AD`, `10D94D0` | [Island budgets](native_full_toi.py): 768 schedules, 824 waves, 47 accumulator and 52 schema refusals, 135 constraint, 66 body and 150 selection refusals. 58 schedules retry rejected waves. 62 critical decisions, 155 island holds, 534 reintegrations including 13 schedules with a nonempty selection and zero sweeps. Supplied resource limits, weights and decisions. |
| `C9C3D7`, `B7D9F0`, `B6C830`, `B68AB0`, `B7DB50` | [TOI discovery](native_toi.py): 512 casts, 483 candidates, 2,898 add callbacks and 1,218 removal callbacks. Sorted features, shared edits, 203 rejections and 280 queue copies exact, including 159 accepted offers with a rejection cleared. |
| `C99170`, `C99320`, `C99EB0`, `C9A310`, `C2F990` | [Persistent capsule/box manifolds](native_toi.py): 512 links, 8,192 discrete visits, 2,397 additions and removals each, 209 rejections, 82 keep-only checks and four retries. Stored features and process output exact through three points, with 550 differing orders. Manager add/remove supplied. |
| `C99EB0`, `C9A3A0`, `C9A740` | [Full manifold replacement](native_toi.py): 2,048 five-point inputs after verification, including coincident and collinear positions. 231 depth tests, 472 incoming discards, 1,054 replacements and 522 manager rejections. Feature IDs, callback order and process geometry exact with supplied manager decisions. |
| `B6E5A5`, `B838A0`, `C01F50` | [Free bodies](native_rigid.py): 96 islands × 24 steps, 8,064 body records, 1,009 fast and 335 slow checks, 2,304 island minima exact. Includes fixed and keyframed bodies, nonzero local centers, disabled checks, large velocities and zero time factors. |
| `B83D09`, `B840C3`, `B84185` | [Type-6 inertia](native_rigid.py): 8,064 saved momenta, restored angular velocities, final body states and both histories exact. The second angular limit changed 841 restored velocities. |
| `B6E384`, `B6E5A5`, `104B173` | [Serial free world](native_rigid.py): 1,152 frames, 1,472 integrations, 8,832 body steps, 6,912 final states and 1,854 ordered velocity clears exact, including 618 clears on zero-only frames. Supplied memory availability, broadphase maintenance and collision detection. |
| `B88CB3`, `B85200`, `B860F0` | [Solver boundaries](native_rigid.py): 384 batches, 1,728 body offsets and writebacks, 1,896 initialized accumulators including fixed slot zero, 216 untouched slots and 384 inactivity minima exact. Supplied distinct final and integration velocities. |
| `B891AD`, `C12E20`, `C16884` | [Solver loop](native_rigid.py): 384 batches with an empty constraint stream, 1,728 core orientations, 7,056 intermediate velocity/sum records and 1,728 writebacks exact. Final and integration velocities differed on 1,161 bodies. |
| `C15A50`, `C156A0`, `C155A0`, `C1587E` | [Prebuilt angular rows](native_rigid.py): 384 batches, 3,072 passes, 21,430 impulse records, 17,184 angular velocities and 1,728 body writebacks exact. Friction scaled 1,402 requests and motors limited 1,381. |
| `B6E3DB`, `B88D70`, `C1F070`, `C263A0` | [Angular atoms](native_rigid.py): 384 batches, 1,150 ordered constraints (492 deferred), 2,295 equality and 1,501 friction rows, 30,013 impulse records, 3,796 runtime exports and 801 preserved slots exact. Supplied body lists, atom streams, prior runtime and contiguous solver storage. No constraint callbacks. |
| `B64410`, `AABB90`, `C20491`, `C25BC0` | [Limited-hinge angular prefix](native_rigid.py): 1,150 constructed joints, 433 position, 144 velocity and 142 spring motors, 986 limits (559 outside ±π after unwrapping), 190 friction and 2,300 equality rows. All 33,191 impulses, 4,195 runtime exports and 1,150 saved states exact. Stops before the ball socket. |
| `C23041`, `C15B30`, `C15C60`, `C26681` | [Complete limited-hinge streams](native_rigid.py): 384 batches, 1,150 hinges, 3,450 socket rows, 27,300 socket and 33,191 angular impulse records, 435 ordered breach notifications and 1,728 body writebacks exact. Includes 127 batches with multiple notifications. Supplied bodies, joint lists and runtime; downstream breach handling and broadphase refit excluded. |
| `B64E80`, `C207CA`, `C20154`, `C1FF3B` | [Complete ragdoll joint streams](native_rigid.py): 384 batches, 768 joints, 1,419 motor, 360 friction, 2,208 limit and 2,304 socket rows. All 58,810 impulse records, 333 breach reports and 1,728 body writebacks exact. Includes 448 changes to the persistent cone offset and 96 skipped limits. Supplied atom lists and prior joint state. |
| `B88F88`, `B89125`, `C243C0`, `C26630` | [Independent contact normals](native_rigid.py): 576 batches including address controls, 1,720 supplied atoms, 4,000 normals (2,669 capped, 359 disabled), 30,495 impulses, 483 point-specific breach records and 2,592 body writebacks exact. Includes 78 leading-row breaches. No paired contacts, friction or automatic collision discovery in this fixture. |
| `C246F1`, `C139A4`, `C13DA2`, `C26559` | [Paired normals](native_rigid.py): 384 batches, 1,150 atoms, 1,723 coupled pairs and 574 independent tails, including 366 disabled points. All 26,978 paired and 4,598 independent impulse records, 4,020 exports and 1,728 body writebacks exact. |
| `C246A7`, `C246E9`, `C2475A` | [Paired limits](native_rigid.py): 1,292 of 1,723 pairs have at least one cap. 277 paired impulses exceed the corresponding cap; all 37 breach records belong to independent tails. Clearing just second-point caps changes no output. Clearing first-point caps changes 242 body writebacks. |
| `C24C97`, `C14377`, `C144BA`, `C269E7`, `C26AD7` | [Manifold friction](native_rigid.py): 384 batches, 960 supplied manifolds, 107 tangent blocks, 786 tangent-plus-spin blocks, 67 inactive. All 7,051 block solves (5,429 limited), 893 exports and 1,728 body writebacks exact. Includes 104 axis changes, 532 successful radius refreshes and 44 coincident-point retries. |
| `C24ACF`, `C141A3`, `C26D10` | [Rolling friction](native_rigid.py): 384 batches, 728 rolling blocks followed by 99 tangent and 629 tangent-plus-spin blocks. All 6,815 rolling solves (4,940 limited), compressed exports and 1,728 body writebacks exact. |
| `BCF187`, `BCA840`, `BCAB40`, `AC8B80`, `BCAD2E` | [Live undriven physics publication](native_registration.py): 960 frames, 1,104 updates, 240 captures, 504 registrations, 5,502 exact pre/post driver locals, 504 late events and 452 late scene writes (12 with a zero animation request). 456 late subscriber calls contributed to 1,316 deliveries and 1,124 placements. |
| `BDA2C0`, `AC6FB0`, `AC8590` | [Drive routing](native_drive.py): 1,833 pre-steps, 2,433 ordered scans, 1,389 interpolations, 18 release snapshots, 102 queued dynamic requests and 129 constraint changes exact. The older output selected full drive in 360 cases, including 36 cleared poses. |
| `AC8B80`, `ACA440`, `AC9DD0` | [Ragdoll insertion and release](native_capture.py): 478 captures, 414 insertions including 136 declining blends, 64 skips and 2,114 release calls. All 6,046 cache entries, 5,228 source and 8,960 mapped transforms, 7,175 output locals and 31,743 release locals exact, including 96 schedules with 19 physical and 46 animation bones. |
| `ACA618`, `ACA66E` | [Powered mode 2](native_capture.py): 384 passes, 198 alignments (95 short prefixes including 26 empty), 3,012 forward transforms and 6,921 final locals exact. |
| `BCA840`, `AC8590`, `BCAB40`, `AC8B80` | [Live powered writers](native_registration.py): 960 paired frames, 912 graph updates, 3,840 buffer checks, 293 passive and 211 zero-step full calls, 504 insertions, 429 scene writes, 1,109 written locals and 1,124 Actor placements exact. Of 75 empty late poses, 57 carried powered controls. |
| `AC90E0`, `AC9310`, `B64C60`, `B65880` | [Hinge and ragdoll motors](native_motors.py): 576 updates, 2,883 active joint visits, 5,515 motor visits, 1,387 enables and 1,377 disables. All 6,912 joint states and 11,040 motor records exact. |
| `AC6FB0`, `AC9350`, `BF07E0` | [Positive powered steps](native_registration.py): 429 full steps (218 interpolated, 67 empty prefixes), 75 passive steps, 1,716 physical locals, 3,840 joint bases and 11,520 motor records exact. Includes 42 still-enabled joints on the passive path. |
| `BCF187`, `AC6FB0`, `AC8055`, `AC8B80` | [Live rigid writers](native_registration.py): 960 paired frames, 504 positive full steps, 345 hierarchy calls, 189 cache blends, 48 resets, 2,016 body motions and histories, 5,760 joint snapshots, 429 late scene writes and 1,124 Actor placements exact. |
| `AC776A`, `AC9DD0`, `ACA320`, `BF45A0` | [Live release and re-entry](native_registration.py): 960 paired frames, 648 inactive steps, 318 fades, 72 placements (18 with the world cache retained), 288 ordered refresh requests and 1,920 late scene writes exact. The saved character persisted through 744 active steps. |
| `104AF64`, `BC9810`, `AC7061`, `AC8B80` | [Timed live graphs](native_registration.py): 960 frames, 1,241 positive steps, 283 zero callbacks, 3,048 driver visits, 1,184 hierarchy calls, 12,192 body motions and histories, 1,920 late writes and 1,488 Actor placements exact. Of 138 zero-step placements, 124 still published a release. Supplied bodies retain velocity writes between substeps, without constraint integration. |
| `BC9810`, `B6E530`, `B838A0`, `BC9920` | [Live free islands](native_registration.py): 960 paired frames, 2,482 island visits, 9,928 body advances, 7,680 incoming body records, 1,920 late writes and 1,488 Actor placements exact. Skipping integration with identical clocks and persistent bodies changed local poses in 921 frames and subscriber Actor transforms in 332. |
| `BC9810`, `B6E639`, `B889C0`, `BC9920` | [Live constrained islands](native_registration.py): 960 paired frames, 1,241 positive intervals, 283 zero callbacks, 2,482 island solves, 12,880 microsteps, 9,928 body advances and 198,560 runtime fields exact. Two four-body rigs, each with one hinge and two ragdoll joints. Supplied contiguous scratch, no contacts or broadphase refit. Zeroing only motor force inside `B889C0` changed local poses in 306 frames, world tracks in 218 and Actor transforms in 165 with identical clocks. |
| `B4AFF0`, `B4B03B`, `B6E63E`, `B5ED40` | [Live joint sleep](native_registration.py): 960 frames, 10,864 setter checks, 55 drive activation requests (17 on zero steps), 201 external offers, 37 sleeps, 30 wakes, 2,330 solves and 7,680 motion histories exact. Clearing only world `+155` reproduced `jointLive` and changed 269 local poses, 100 world tracks, 104 transform events and 39 Actor frames at identical times. |
| `B5EC27`, `C07140`, `C84B20` | [Sleeping supports](native_registration.py): 480 frames, 19 sleeps, 17 wakes, 1,172 solves, 8,692 capsule visits and 4,124 solved point histories. At wake 128 agents retained 63 points including 15 nonzero impulses. Clearing only world `+155` reproduced `capsuleSupport` and changed 184 poses and 14 Actor frames. |
| `B7F270`, `B889C0`, `B6DE30` | [Sleeping self-contacts](native_registration.py): 480 frames, 19 sleeps, 17 wakes, 6,487 mixed visits, 6,398 solved point histories and 81 impacts. At wake 97 agents retained 95 points including 60 nonzero impulses. Clearing only world `+155` reproduced `mixedContacts` and changed 187 poses and 14 Actor frames. |
| `B6DF68`, `B5EF92`, `B5F228` | [Collision wake](native_registration.py): 480 frames, 12 merges, four sleeps followed by collision-driven wakes in the same interval, 13 warped agents, 88 four-body and 573 eight-body solves. Supplied the second rig with a near-threshold counter and high speed-history peak. Clearing only world `+155` reproduced `warmIslands` and changed 147 poses and 44 Actor frames. |
| `B6E286`, `B4B03B`, `B6E63E` | [Combined sleep](native_registration.py): 480 frames, 566 eight-body solves, five sleeps and wakes, seven positive steps with no active islands and zero budget. The 58 waking agents retained 55 points including 38 nonzero impulses. Clearing only world `+155` reproduced `warmIslands` and changed 81 poses and three Actor frames. |
| `B6CE74`, `B6095B`, `B5EF92`, `B889C0` | [Separation with deactivation](native_registration.py): 480 frames, 24 splits, 32 joins, 11 same-step rejoins, 14 sleeps, nine preparation wakes and three collision wakes. Of 443 combined solves, 75 started with the second rig. One split propagated pending sleep to both components and both slept. Disabling only world `+155` reproduced `separateIslands` and changed 165 poses and seven Actor frames. |
| `C12900`, `B62160`, `B5EEF0` | [Grouped live rigs](native_registration.py): six minimum sizes, 480 frames, 28 remaps, 23 splits, 24 searches, four preparation merges (three cancellations and one wake), 30 collision merges, 487 combined solves and 6,871 solved point histories. Compared with zero minimum, 32 poses, four world tracks and one Actor frame changed at identical times. |
| `B892A1`, `B6C6B0`, `B5C350`, `B6AC60` | [Joint notifications](native_registration.py): 480 paired frames, 619 world steps, 4,404 impulse batch callbacks and 12,820 pivot callbacks exact. Includes partially filled queues supplied after `104B047`, 38 excess entries, repeated listeners and null slots. `B6CFBA` drained the queue before `104B056` in every positive step. |
| `B889C0`, `C243C0`, `C269E7`, `BC9920` | [Persistent contacts](native_registration.py): 480 paired frames, 522 graph updates, 619 positive steps, 142 zero callbacks, 1,238 island solves, 4,942 point histories, 2,476 manifold histories and 960 late publications exact. Omitting only the support entries at solver entry changed 450 frames of locals, 211 world tracks (frame comparisons) and 121 frames of Actor transforms. All clocks matched; the no-contact control reproduced `jointLive`. |
| `B88E08`, `B8D310`, `B53110`, `B8D671`, `B8D78C` | [Contact callbacks](native_registration.py): 480 paired frames, 925 new points, 2,692 retained notifications, 14,468 ordered observer calls and 4,942 pre-compilation point histories exact. Includes negative and positive separating speeds, null listener slots, initial tangent index 3 and 376 solves where the compiler reversed callback patch order. |
| `B7D190`, `B7D3B0`, `B7D730`, `B8D890`, `AA4190` | [Manifold lifetime](native_manifold.py): 64 managers, 2,754 operations, 1,473 additions including 192 rejected, 1,473 removals, 535 capacity changes and 11,835 retained point records exact. Includes 311 immediate initializations and 970 owner requests. All 256 compact values and 768 neighboring encodings exact. |
| `B7D6F0`, `B8D8DB`, `AA3780`, `B8CC40`, `B7DED0` | [External ID tables](native_manifold.py): four managers up to 255, 239, 203 and 185 simultaneous points. 1,877 operations, 28 reservation attempts, 21 capacity rejections, 12 observer rejections and 221,114 retained slots exact. Includes external table relocation, atom shrinkage and release of both allocations. |
| `B6C830`, `B68AB0`, `B6C9A0`, `B68C30` | [Discovery listeners](native_manifold.py): 18,312 ordered callbacks on 1,516 additions and 1,516 removals, including 287 rejections. Bodies reverse 16 world rejections and reject 102 other points. Exact material bytes, delay, listener counts, 110 immediate initializations and 10,988 retained slots. |
| `B8C8B0`, `B832E0`, `B889C0` | [Growing live support](native_registration.py): 1,500 insertions and 1,270 removals across 480 paired frames. 622 of 1,238 island solves exceed eight points, reaching 19. All 10,894 solved point histories exact; atom and ID capacities differ in 748 of 960 manager snapshots. |
| `B7D3B0`, `B7D730`, `B889C0`, `BC9920` | [Changing contacts](native_registration.py): 480 paired frames, 532 insertions and 468 removals before world markers, including 284 changes on zero-only frames. All 5,120 before/after point properties, 3,309 solved histories, 1,238 manifold records and 960 late publications exact. The supplied schedule varies between zero and five points on the root. Owner services attach the real atom to the island; collision discovery and migration are external. |
| `B8928B`, `B67210`, `B67BAC` | [Body refit](native_registration.py): 4,952 integrated refits across 480 paired frames, including 1,654 spheres, 1,654 boxes, 1,644 capsules and 312 clamped boxes. All 29,712 current keys, 29,712 expansion bytes and 4,952 shifts exact. Removing the extra observations reproduces `changingContacts` byte for byte. No child shape arrays. |
| `B6DE30`, `B6D390`, `C0B130`, `C03D90` | [Discrete island sweep](native_registration.py): 619 positive steps, 1,238 four-body batches, 29,712 endpoint keys, 817 removals and 941 additions in exact order. Both agent tracks empty; observed at dispatcher entry. Removing the sweep observations reproduces `refitContacts` byte for byte. |
| `BF44FD`, `BF494D`, `B4CF0E`, `B6D7F0` | [Live graph placement](native_registration.py): 344 transform writes across 73 frames, 1,434 invalidations, 213 reservations (75 zero), 566 removals, 503 additions, 133 agents created and 92 destroyed including 21 with a contact. 1,238 solves and 10,344 continuous queries. Against `continuousSupport` with movement requests intercepted, 113 local-pose frames and nine transform-event frames changed at identical clocks. |
| `B4DD84`, `B6C550`, `B6C5DF` | [Placement with deactivation](native_registration.py): 344 writes, nine inactive placements, 27 listener calls, three immediate activation requests and six deferred to the linear setter. 19 sleeps, 17 wakes, 1,172 solves and 9,745 agent queries. Listener order, counters, dirty counts, island membership and publication exact. |
| `10D43C2`, `B6B501`, `B6B56D`, `B6C590` | [Shared world listeners](native_registration.py): 480 frames, 1,245 marker callbacks (371 before the first graph drive), 16 inactive-body calls. All nine observers appended by an inactive visit ran at the next marker; three in the same frame and six in the next. Supplied mutations across a single persistent list. |
| `B4DD05`, `B7FEA5`, `B80126` | [Queued graph placements](native_registration.py): 73 FIFO drains including 56 on zero callbacks, 344 placements, 1,422 invalidations, 584 removals and 495 additions. Against immediate placement, 258 intermediate transform snapshots and 320 velocity snapshots changed. All 27 inactive notices disappeared; pair order, final poses and events stayed identical. |
| `B6D801`, `C1ECA0`, `B6F0D6`, `10D5751`, `B6CF94` | [Placement allocation failures](native_registration.py): 47 supplied refusals skipped 158 additions. Native flag writes shortened 57 invalidation scans by 138 calls. The flag survived 41 zero-only frames; 31 status-2 retries followed, six after a first batch without a reservation. 248 refresh visits, 530 retained links, 2,052 offers, 1,172 solves and 9,754 queries. Against `queuedMoves`, 207 local-pose frames and 38 event frames changed with identical final clocks. |
| `C04200`, `B7B480`, `B35320`, `C055D0`, `C056D0`, `C058E0`, `C06DE0` | [Linked islands](native_registration.py): 1,271 listener calls, 436 merge requests, 438 creations (237 ordinary, 186 support caches and 15 box manifolds), 373 destructions and 3,552 retained entries with both link indices exact. Includes 69 orientation flips and up to nine entries per track across two sectors. Without the additional observations the trace matches `sweptIslands` byte for byte. |
| `B5EEA0`, `B7F6B6`, `B7F9C0`, `B5EEF0`, `C05AA0` | [Active island merges](native_islands.py): 128 worlds, 256 drains, 2,533 offers including 75 duplicates, 498 merges including 98 size ties, 4,680 body slots and 8,496 agent snapshots exact. Late world or motion changes invalidate 300 offers. Stable descending slot order disagrees in 101 drains. |
| `B7F4E0`, `B7FB10`, `B80126`, `B80139` | [Mixed operations](native_islands.py): 512 drains, 5,087 pair visits, 998 merges and 5,596 ordinary visits including 768 nested requests down to depth four. Late detachment skipped 178 filter calls while 41 motion and 46 moved calls still reached the supplied services. |
| `B5F074`, `B61B50`, `B58080`, `B6E800` | [Dirty islands and actions](native_islands.py): 1,033 requests, 498 merges, 743 dirty slots including 275 holes, 440 action holes before cleanup, 3,806 ordered calls and 256 memory estimates exact. Includes 32 tied largest budgets and constraint counts around 80 and 160. |
| `B6E640`, `B61CBB`, `B869C0`, `C02DC0`, `B5EAE0` | [Island sleep](native_islands.py): 768 schedules, 36 cancellations, 1,285 speed checks, 140 vetoes, 275 sleeps and wakes with 984 frozen sweeps, 117 promotions. Ordered notifications, budgets and body records exact. |
| `104AF64`, `B6E1B0`, `B838A0` | [Free sleep worlds](native_islands.py): 24 worlds with three islands each, 1,152 frames, 1,462 positive intervals, 3,440 solves, 116 sleeps, 97 wakes and 6,912 exact final body states. Includes 53 intervals with no active islands and 125 zero-only frames with pending requests. Wake offers are supplied. |
| `B62160`, `B61D30`, `B5ECA0` | [Small free islands](native_islands.py): 122 searches across thresholds 3–10, 29 absorptions including eight double merges, 2,333 solves and 6,912 exact body records with current owners and slots. |
| `B7F9C0`, `B5EF92`, `B5F1A2` | [Sleeping merges](native_islands.py): 44 queued absorptions including 17 sleeping survivors, 17 sleeping sources and 10 sleeping pairs. Half occurred on zero-only frames. All 2,221 solves and 6,912 body records exact. |
| `B7F270`, `C07140`, `B3CA40` | [Agent wake](native_islands.py): 768 schedules, 2,375 ordered visits, 1,297 ordinary child calls, 353 box entries and 725 timed entries (172 exact matches and 553 invalidations). |
| `B80A80`, `B60870`, `B5F3D0`, `B7BE60` | [Island separation](native_islands.py): 256 worlds, 236 visits, 195 splits, 3,414 ordered unions, 1,122 action queries and 2,062 track copies. All 712 resulting slots, 3,298 body indices and 3,365 agent records exact. |
| `B6095B`, `B61CBB`, `B5EAE0` | [Split activity](native_islands.py): 256 worlds, 456 new children, 67 cancellations, 2,107 speed checks, 439 sleeps and wakes, 1,172 agent visits and 9,894 motion records. All children retained the native bit-4 lifecycle across three preparations. |
| `B5F630`, `B5F9C0`, `B5FDE0`, `C12900` | [Split grouping](native_islands.py): 1,152 worlds, 1,063 visits, 878 remaps of 4,596 components, 499 remaps combining components, 715 actual splits, 3,663 final slots and 14,955 bodies across nine thresholds and all four grouping flag combinations. |
| `B61D30`, `B5ECA0`, `B5F233` | [Consolidation after separation](native_islands.py): 256 worlds, 1,834 searches, 574 absorptions and 113 dirty holes. Verified 2,366 slot snapshots including 1,638 action entries, 6,681 master entries and 9,582 agent records. |
| `B6CE71`, `B5FF62`, `B6011A`, `B889C0` | [Live separation](native_registration.py): 166 checks, 26 splits, 33 joins including 13 in the same interval as a split. 364 four-body and 437 eight-body solves, 7,322 agent visits, 6,993 point histories and 93 impacts exact. |
| `B829BA`, `B8CE24`, `B82D0E`, `B7EF4D`, `B6E286` | [Live solver accounting](native_registration.py): 1,891 post-collision island records across the three joined scenarios, 1,857 subsequent or initial memory checks, peaks 3,728–12,976 bytes. The allocator receives the peak, not the total. In 314 snapshots the last support was gone but the historical maximum remained. |
| `B6DF68`, `C066E0`, `B889C0`, `B860F0` | [Live inter-rig collisions](native_registration.py): 79 requests, 12 merges, 24 four-body and 607 eight-body solves, 7,272 capsule visits, 5,867 solved point histories and 141 impacts exact. Clearing only the collision masks reproduces the joint-only control. Enabling collisions changes 447 of 480 poses, 150 world tracks, 157 transform events and 85 Actor transforms at identical times. |
| `B7EDA1`, `B7EE69`, `B6DF68` | [Mixed inter-rig collisions](native_registration.py): 545 creations including 163 sphere-first reversals (16 before the merge drain), 429 destructions, 6,187 visits, 3,568 material code pairs, 3,502 solved point histories and 109 impacts exact. |
| `B5F064`, `B5F16B`, `C066E0` | [Merging with active contacts](native_registration.py): 54 constraints and 58 point histories (50 nonzero impulses) exact before narrowphase refresh. Across 480 frames: 92 four-body and 573 eight-body solves, 7,322 visits, 6,993 solved point histories and 93 impacts. Enabling one cross-rig pair changes 294 poses, 69 world tracks, 75 transform events and 44 Actor transforms at identical times. |
| `B7DE60`, `C066E0`, `C813F0`, `C86710`, `C82B70`, `B7D840` | [Sphere discovery](native_registration.py): 480 frames, 619 positive steps, 800 agent visits, 309 misses and 491 contacts (140 sphere, 168 box, 183 capsule). 54 new points, 437 refreshes, 37 narrowphase removals, nine removals during agent destruction and 483 solved histories exact. Clearing only the obstacle masks reproduces the `jointLive` clocks, poses, worlds, events and deliveries. Enabling them changes 373 frames of locals, 56 world tracks, 62 transform events and 23 Actor transforms with identical clocks. |
| `B82800`, `B82A45`, `B83330`, `B82CC0` | [Simultaneous support](native_registration.py): 2,071 visits, 131 attachments, 118 detachments, 989 active entries and 976 solved histories. Of 1,238 island passes, 304 had multiple contacts, 53 had equal entity IDs and 167 differed from agent order. Setting only the obstacle IDs to 20 changes 70 frames of constraint order, 184 poses, 17 world tracks, 23 transform events and nine Actor transforms with identical clocks. |
| `B82A45`, `B82D80`, `B82DEF` | [Articulated support](native_registration.py): four moving spheres against three fixed obstacles per rig, 7,065 visits, 438 attachments, 389 detachments, 6,638 ordered joint/contact entries, 2,924 reverse links and 2,875 solved histories. 481 contacts tied their joint's priority, of which 210 preceded it. Disabling only child collision masks reproduces the root-only replay. Enabling them changes 402 of 480 poses, 113 world tracks, 120 transform events and 50 Actor transforms at identical times. |
| `C94190`, `C84CD0`, `C849B0` | [Capsule features](native_manifold.py): 4,096 pairs, 12,288 slots, 222 three-point outputs. [Articulated capsules](native_registration.py): 9,264 visits, 4,400 points, 4,338 solved histories, 123 holes before live end features and three cases where feature order differed from dense point order. Suppressing just the two additional slots after `C94190` changes 310 of 480 poses, 100 world tracks, 105 transform events and 43 Actor transforms at identical times. |
| `C84D09`, `B7D840`, `B6CB10`, `B68DB0`, `B7D9C8` | [Live listeners](native_registration.py): 8,922 visits, 721 offers, 156 final rejections, 661 removals, 2,034 process batches and 4,120 solved histories. All 10,248 listener calls exact. The pending and stored distances differ for 2,072 points at world notification. Disabling only the rejection policy changes 440 of 480 poses, 152 world tracks, 159 transform events and 69 Actor transforms at identical times. |
| `B8D4F4`, `B8D530`, `B8D7FF`, `B8D83B` | [Pre-solver edits](native_registration.py): 559 fresh and 2,246 retained notices, 8,415 ordered calls and 4,396 solved histories exact. Listeners edit separation, friction, restitution, disabled flags and speed. Omitting only speed writes raises the impact count from 68 to 148 and changes 450 of 480 poses, 153 world tracks, 160 transform events and 87 Actor transforms with identical clocks. |
| `B8D62F`, `B8AC70`, `C27690`, `C27CE0`, `C23041` | [Pre-solver impacts](native_registration.py): 143 responses (93 sliding), eight island solves with repeated impacts on one body. All contact impulses, world and core velocities, joint runtimes and publications exact. Raising only the threshold to `1e20` removes all impacts and changes 411 of 480 poses, 143 world tracks, 149 transform events and 69 Actor transforms at identical times. |
| `B8D5A0`, `C27DF3`, `C27E45`, `B8D663` | [Impact limits](native_manifold.py): 2,048 fresh points, 1,942 impacts (1,010 sliding), 1,191 breaches and 3,573 ordered listener calls. Exact history and velocity checks include restitution codes 38/39 and both float32 neighbors of the speed threshold. |
| `B8D564`, `B8CF20`, `B8D030`, `B704C0`–`B70946` | [Impact modifiers](native_manifold.py): 2,048 cases across 16 chain layouts, 1,713 impacts, 993 sliding, 1,061 breaches and 3,183 ordered listener calls. Exact world and accumulator velocities, including 117 nonzero fixed-accumulator residuals. |
| `B53110`, `C27690`, `C27AB0`, `C27BC0`, `B8AFE9` | [Moving impact partners](native_manifold.py): 2,048 fresh contacts, 1,619 impacts (357 without modifiers), 927 sliding, 867 breaches and 2,601 ordered listener calls. Both bodies' world velocities and both accumulators match exactly, with independent centers, body rotations and accumulator bases. |
| `B8D53D`, `B8D85A`, `B8D663`, `B892A1` | [Limited support](native_registration.py): 1,238 island solves, 227 impacts, 155 immediate reports, 540 point and 2,117 socket records after solving. 361 batches mix both kinds. All 4,032 listener calls exact, including their order relative to point notices. Clearing only contact caps changes 453 of 480 poses, 185 world tracks, 191 transform events and 104 Actor transforms at identical times. |
| `B8B03A`, `B88E08`, `C243C0`, `B89270` | [Moving contacts](native_registration.py): same supplied contact schedule as limited support, with moving partners in the same island. 1,238 solves, 14,468 ordered notices, 222 impacts, 444 body/accumulator velocity pairs and 4,942 point histories exact. Compared with fixed partners, 456 of 480 poses, 213 world tracks, 215 transform events and 121 Actor transforms change at identical times. |
| `B828AE`, `C84B20`, `B8D634`, `B89270` | [Automatic same-island contacts](native_registration.py): 6,965 capsule agent visits, 6,447 active constraints across snapshots, 10,474 solved point histories and 163 impacts exact. All six body pairs were simultaneously attached in 799 island passes. Clearing only the collision layer masks reproduces the joint-only poses, worlds, events and deliveries. Enabling contacts changes 447 of 480 poses, 151 world tracks, 159 transform events and 84 Actor transforms at identical times. |
| `B7EE69`, `B7EEA4`, `B7E370`, `C82B70` | [Mixed same-island contacts](native_registration.py): 203 agent creations including 90 flips. 6,862 visits, 6,936 friction/restitution code pairs, 6,796 solved point histories and 85 impacts exact with per-body materials and delays. |
| `B83390`, `C01FC0`, `B82AD0`, `B82C75`, `AA3780` | [Constraint storage](native_registration.py): 72 master and 95 slave relocations, 4,952 capacity pairs and 1,857 joint reverse pointers exact. Includes master growth from 3 to 6 and slave growth from 4 to 8. Removing storage diagnostics and joint prefixes reproduces every field of the 480-frame reserved mixed-contact control. |
| `BF0897`, `AA4D50`, `AA4A50` | [Limited hinges](native_motors.py): 4,096 exact relative rotations, swings and signed angles, including 538 parallel and 278 opposite cases. [Mixed live joints](native_registration.py): 1,920 hinge and 1,920 ragdoll snapshots exact; 122 disabled hinge snapshots retained nonzero angles. |
| `AC81F5`, `B9A9C0`, `B4F5D0`, `B4F5F0` | [Hard keyframes](native_motors.py): 4,096 isolated velocity pairs and 512 full steps. 827 explicit and 409 reconstructed targets, all 2,048 body velocity pairs and 42 fully keyframed flags exact. |
| `AC7942`, `B4D3F0`, `B56FD0`, `AC8140` | [Locked drive](native_motors.py): 512 steps, 645 queued motion changes, 239 filter refreshes, 269 constraint changes and 1,023 velocity writes exact. 752 writes used a different body and bone index; 125 steps wrote a body more than once. |
| `AC79CF`, `B7FB7D`, `B7FE2C` | [Queued drive](native_motors.py): same 512 inputs through the native queue. All 884 dispatch arguments, qualities, reference counts and velocity pairs exact at handler entry. 239 motion requests already saw quality 9 and two retained references. Handlers supplied. |
| `B4D436`, `B61450`, `B61891`, `B6140A` | [Motion conversions](native_motors.py): 1,152 requests, half queued. 336 box saves and 336 restores (126 restored quality 9), 80 missing saves, 953 refreshes and 553 empty broadphase queries. Checked live and saved motion, inverse properties, deactivation histories, references and notification order. Supplied heap and empty overlap results, no external listeners. |
| `B573D3`, `B57410`, `B5744A`, `B5752C`, `B5754A` | [Linked conversions](native_motors.py): 1,152 requests, 1,145 filter entries, 713 queries, 475 retained-child calls, 2,357 offers, 1,497 creations and 1,180 destructions. 232 nonzero replacements including 128 without a query. All four mode combinations, pair qualities 0–6, 2,143 final link snapshots. Published bounds and layer edits supplied. |
| `10D5280`, `B82A45`, `B82DEF`, `B6140A` | [Contact-bearing conversions](native_motors.py): 128 worlds, 1,280 track visits, 1,856 agent queries, 1,733 point snapshots and 384 retained-child calls. 960 removals at keyframing (901 points); 256 class-1 to class-3 replacements (231 points). Master order differed from discovery order in 417 visits. Checked delay, geometry, material, reverse links, storage, high-water mark and priority across conversions. |
| `B6E1B0`, `B889C0`, `B838A0`, `10D4790`, `10D5280` | [Solved conversions](native_motors.py): 128 worlds × 15 steps, 862 constrained and 1,058 free integrations. 3,343 solved point histories, 1,920 compressed refits, 464 broadphase removals and 464 recreations. Checked selection, saved and live motion, master order, normal and friction history, published bounds and subsequent contacts across keyframing and recovery. Supplied solver storage and successful reservations. |
| `104AF64`, `10D574C`, `10D57F9`, `104B173` | [Timed fixed supports](native_motors.py): 1,920 frames, 464 without integration and 786 with multiple steps. 2,862 intervals (2,234 rounded), 1,251 constrained solves, 5,082 solved point histories and 256 frame-end clears including 82 on zero-only frames. Per-step motion, refits, contacts, listener fractions, markers and final motion exact. |
| `10D5BE0`, `10D6D90`, `B7DB50`, `10D6810` | [Recurring simple impacts](native_motors.py): 1,299 class-2 intervals, 237 offers, 77 responses (27 in a later frame), 156 sibling cancellations, 308 deferred queries and 286 constrained integrations. 28 responses used recreated links. Changing only the B35320 maximum velocity from 150 to 30 eliminated all offers and changed 242 final motions and 243 contact snapshots at identical clocks. |
| `10D70C0`, `10D7820`, `10D93B5`, `10D76F1` | [Recurring full impacts](native_motors.py): 97 initial offers and six recasts produced 103 responses across classes 3–6, 27 in a later frame and 46 on recreated links. All 412 solver passes, 58 critical checks, shortened sweeps, published bounds and contact histories matched across 1,299 predictive intervals including 235 constrained integrations. |
| `10D962E`, `10D8C84`, `10D9310`, `10D6522` | [Four fixed boxes](native_motors.py): 309 initial offers and seven replacements, 101 impacts, 214 cancellations and one record left at the final marker. 404 sampled queries and 404 recasts. Master order differed from nonempty link order in 86 responses. Exact motion, 201 critical checks, 214 projected speeds and 625 point histories across 198 subsequent constrained integrations. |
| `10D5D44`, `B7F018`, `10D46D0` | [Filter after predictive casts](native_motors.py): 512 natural class-3 offers and 172 endpoint contacts after conversion. Added 512 duplicate records and 512 controls with identical bodies but a different manager. Two refreshes per world discarded 1,024 records across 512 teardowns, preserving all controls in exact slot order without removal notices. |
| `10D49C9`, `10D4CA7`, `B7B51C`, `10D4DD1` | [Predictive crossings](native_motors.py): 512 refits, 398 reservations, 512 removals and 512 recreations. Each generation produced 512 TOIs and 172 endpoint contacts; offer order changed in 96 of 128 worlds. The filter discarded only the 512 new offers, preserving all 1,536 earlier records including synthetic duplicates and controls. |
| `AC81F5`, `B7FB7D`, `B6E384`, `B838A0` | [Live conversions](native_motors.py): 16 schedules of 32 drives on four persistent, unlinked bodies. 1,024 hard writes, 254 conversions to keyframes, 208 restores, 583 filter calls and 2,048 integrated sweeps with both histories exact. 1,007 untargeted body steps carried nonzero velocities. Supplied positive steps, no constraints, overlaps, sleeping or outer frame clears. |
| `AC7061`, `AC6FB0`, `104B173`, `104B238`, `104B27A` | [Clocked hard drives](native_motors.py): 512 frames with one supplied pose per frame, 669 positive callbacks, 161 zero-only frames, 1,371 hard writes and 444 queued operations. 556 frame-end clears including 96 on zero-only frames. The all-keyframed latch remained set on 131 frames without a four-command pass. Skipping the native clear scan changed 464 body-transform frames at identical clocks. Four always-active free bodies, no contacts or joints. |
| `BF1210`, `BF0FE0`, `C45AF0`, `C452C0` | [Rigid hierarchy](native_rigid.py): 128 six-step schedules, 192 resets, 1,459 parent blends, 4,608 world targets and history records, 7,242 setters and 1,435 stress writes exact. |
| `BF0BB0`, `BF0ED0`, `BF103C` | [Controller construction](native_rigid.py): 256 lifetimes, 191 compressed hierarchies, 51 repeated mappings, 1,888 initial motion records and first default velocity pairs exact. Native teardown released the instance reference and cleared all four arrays. |
| `ACA320`, `AC96D0`, `BF4310`, `BF45A0`, `C03070` | [Reactivation](native_rigid.py): 384 calls, 240 zero-velocity placements, 96 restored-velocity placements, 1,344 refresh requests, 192 replacements and 1,536 exact body, sweep, velocity and controller-history records. |
| `AC790B`, `AC7F90`, `AC8055`, `AC80AD` | [Mixed rigid drive](native_rigid.py): 512 steps, 684 overlapping assignments, 384 hierarchy calls, 144 cache blends, 160 resets, 1,024 velocity pairs and 1,536 joint snapshots exact. |
| `B1B9C0`, `AC6FB0`, `AC81B9`, `AC81F5` | [Transition drive](native_rigid.py): 512 steps including 406 partial contributions, 148 cache blends, 1,984 queued requests and 1,324 hard writes. 310 overwrote hierarchy velocities. All 2,048 velocity pairs exact before and after the hard pass. |
| `BC0680` → `BDA400` → `6B1AB0`, then `67C380` | 28 paired-graph sequences, 1,120 actor updates, 1,652 graph updates and 1,120 sink deliveries. All 23,520 components exact. 108 nonzero actor displacements with only the reusing wrapper subscribed, six with no subscription. |
| `AE8881`, `ACDE1C`, `BC0999` | 16 paired schedules × 40 frames, repeated with job generation. 880 updates, 400 reuses, 25,600 buffered root components and 15,360 transform event components exact. |
| `AE8881` → `6B1AB0` → `6B61C0` → `67C380` | Embedded motion with a live attached `bIsSynced` slot, independently absent movement manager. 1,540 graph updates, 646 synchronized, 114 missing-manager decisions and 360 bypasses; all 23,520 actor components exact. |
| `687C20`, `6B61C0`, `6B6280`, `7217E0`, `BEC540`, `BEC3D0`, `67C380` | 168 ten-frame sequences: 776 graph queries, 291 mover calls, 60 synced updates, 65 missing managers and 1,264 bypasses. 69 temporary speed writes, 58 different from the final speed. All 25,491 components exact. |
| `BC0732`, `BC0743`, `6F3110`, `BCF570`, `BC07B1` | 480 manager frames, 708 updates, 5,760 channel samples, 570 queued actions and 24,960 graph words before/after the callback, all exact. |
| `BC0B20`, `BC22D0`, `BCFA30`, `BC0B7C` | 128 fresh registries, 676 of 1,380 channels retained, including 204 absent from the attached wrapper. Exact order and 512 exact history/scale components. |
| `553FC0` → `BC0680` → `6B1AB0`, then `67C380` | 1,120 feedback frames: 836 manager passes, 284 skips, 1,360 wrapper updates, 838 sink deliveries and 1,144 ordered actions. 13,440 graph words, 463 mover speed inputs and 23,520 actor components exact. |
| `BC0C90`, `BCF690`, `ACC300` | 360 named calls across 560 manager frames: 160 unconsumed, 117 consumed once and 83 twice. Exact states and queues after each call and frame, including 136 frames with pending events on wrapper 0. |
| `BC0C90`, `BC0680`, `C41730` | [Notifications during fades](native_notify.py): 84 paired schedules, 3,360 frames, 2,160 named calls (147 consumed once, 150 twice), 4,719 updates, 7,464 clip steps, 3,441 internal deliveries, 1,077 subscriber events. Exact ages, queues, states, roots and poses on both routes, including 261 publications with three effects and 255 reuses during fades. |
| `BC0C90`, `BC0680`, `C41730` | [Synchronized pairs under notification](native_notify.py): 84 paired schedules with changing speed and blend inputs, 3,360 frames, 4,644 updates and 10,242 clip steps. Exact queues, states, poses, 2,517 internal deliveries, 738 subscriber events and 6,720 world frames including 6,610 non-unit scales. Synchronous and job routes identical. |
| `BC0C90`, `AF2940`, `C41730` | [Child-machine notifications](native_notify.py): 84 paired schedules, 3,360 frames, 2,160 calls (102 consumed once, 165 twice), 4,710 updates, 7,188 clip steps, 1,620 child deliveries during the pump and 1,059 subscriber events. Both routes agree, including 549 simultaneous parent/child fades. |
| `6F31A0`, `78DB80`, `3B9040`, `3B78D0`, `6E2250` | 960 frames, 1,728 queued entries plus 144 appended during delivery, 384 direct air requests. 1,895 service calls, 1,512 condition visits, 438 successes, 199 delay insertions, 1,611 sync setters and 18,950 exact graph words. Includes 326 double completions. |
| `6B63F0`, `BC07B1` → `6B62E0`, `BC0805` | 1,120 continuous NPC frames with the real post-channel callback. 836 drains, 1,138 entries, 808 service calls, 284 successes, 1,448 graph updates and 388 exported events. Compared with the isolated sampler, 277 frames changed update timing and 147 changed displacement. Exclusions and default forms are supplied per frame. |
| `2FCB40` → `6B6300`, `6B13D0`, `5503F0` | [Actor update data](native_update.py): 1,536 calls, 894 ordered selected-wrapper reads, 1,100 forced frames, 416 prediction permissions, 600 job requests, 520 zero limits. All 10,752 flag and count comparisons exact; verified callback, actor, viewer and post-channel pointers. |
| `2FDEB0` → `553FC0` → `BC0680`, then `67C380` | [Prepared NPC feedback](native_feedback.py): 1,120 frames, 836 passes, 672 prediction reads, 830 action calls, 1,527 updates (731 jobs), 587 movement callbacks, 92 stores and 78 messages. 36 frames shortened at least one requested prefix. Exact published locals, world frames, tag samples, process data and displacement; includes 14 passes with tag writes and no generation. |
| `60EF30`, `EBC170`, `789320`/`789380` → `67BAC0`, then `7898E0` | [Movement before animation](native_jobs.py): 1,120 frames, 263 pending tilts, 836 graph passes, 901 action calls, 1,555 updates (752 jobs), 596 movement callbacks, 105 stores, 90 messages and 838 transform deliveries. Exact channel words, flags, process, poses and controller input. Compared to graph-first replay, channel words differed in 729 frames, update timing in 188 and displacement in 280. |
| `6E5100` → `77C950`, `6E5170` → `7836E0` → `78A2D0` | [Process lists](native_jobs.py): 96 outer serial runs including 127/128/129 handles, duplicates and missing actors. 1,624 movement jobs, 998 movement calls, 667 animation calls (179 zero delta), 379 extra cell calls. All 11,664 ordered comparisons exact, including 70 scaled target movements. |
| `789320` → `67BAC0` → `67BD2D`, then `7898E0` | [Ordinary NPC feedback](native_jobs.py): 1,120 frames, 966 controller commands, 154 movement skips including 115 graph passes, 1,552 graph updates, 748 action calls, 600 movement callbacks, 110 stores and 94 messages. Exact post-movement flags, channels, poses and subscriber feedback. |
| `789320` → `689370` → `1064D20` → `6B21B0`, then `7898E0` → `2FDEB0` | [Physical NPC feedback](native_physical.py): 1,120 frames, 966 integrations, 981 substeps, 1,487 sweeps, 1,361 tilt rays (531 via the phantom), 24 impacts, 200 Fall and 28 Land calls. 63 air calls precede a skipped manager pass. 1,428 graph updates including 698 jobs. Exact casts, anchors, controller flags, actor positions, actions, poses and feedback. |
| `7DD894`, `68A00C` → `54ABE0`, `6E5280` → `54ABA0`, `AD2300` → `54AF00` | [Physical foot feedback](native_physical.py): 1,120 frames, 1,932 height reads, 155 retained heights, 104 skipped unsupported terrain queries, 1,449 graph updates, 832 solves, 4,256 phantom and 2,876 world rays. Exact 14,964 published locals and 568 ungrounded FIFO events. |
| `689911`, `6BE94B` → `66CEA0` | [Controller filter transitions](native_distant.py): 1,024 calls in 64 sequences. 107 marks, 99 clears (24 before alternate dispatch), 68 unchanged writes on another layer and 93 calls without an attached wrapper. |
| `6BE83B`, `10988D0`, `B65F06`, `6BE94B`, `67711D` | [Attached placement](native_distant.py): 1,024 dispatches, 271 rotation stores, 325 navmesh placements, 341 actor relocations, 293 filter refreshes. Exact 937 bounds and ordered caches. Refresh changed membership in 204 calls; relocation changed the cache in 253. |
| `10CA760` → `1096BD0` / `10542D0`, `54AF00` | [Tilt rays](native_foot_cast.py): 480 phantom and 480 rigid queries, 3,509 box calls, 532 hits. [Shared box feedback](native_physical.py): 1,120 frames, 138 filter clears, 571 local tilt rays (1,486 box calls), 7,122 foot rays (21,968 box calls), 831 solves, 352 retained heights, 14,961 exact published locals. |
| `789320`, `B661D0`, `CC29A0`, `6770A0`, `7898E0`, `54AF00` | [Attached NPC feedback](native_physical.py): 1,120 frames, 966 integrations, 981 substeps, 3,753 bounds, 1,751 casts, 344 contacts and 55 terrain relocations. Exact 1,457 graph updates, 834 solves, 7,144 local foot rays, 108 preserved heights and 15,023 published locals. |
| `B66660`, `C97D30`, `10DD570`, `54ABE0` | [Ledge feedback](native_physical.py): 1,120 frames, 997 substeps, 2,028 agent visits, 183 core penetrations, 1,003 contacts, 442 step tests and 29 terrain relocations. Exact 1,433 graph updates, 827 solves, 7,104 local foot rays, 172 preserved heights and 14,934 published locals. |
| `BCF2A6` → `6B2320`, `6B5240`, `BD0560`, `7A7340` | [Movement types](native_movt.py): 960 manager frames, 1,068 callbacks, 645 selected lookups, 324 stores including 56 without a receiver. 268 messages; 20,944 exact profile components, including both message snapshots and the persistent process record. |
| `C44D00`/`C44D30` → `BD69E0` → `BCF2A6` | [Live tags](native_movt.py): another 960 frames with installed listeners, 228 ordered writes, 645 samples, 148 stores and 127 messages. Both callbacks saw different values in 14 frames; three frames sent two changes. Synchronous and job traces identical. |
| `BCC7E0`, `BCB640`, `BDA400` | 1,764 world publications with paired extracted-track controls, 2,016 synchronized updates. 95,256 exact components from supplied track 0 through the event source, subscribed actor, process and movement selection. |
| `BCC95C`, `BCCD60`, `AED200`, `BF1D70` | 480 buffered publications, 204 interpolations including 92 endpoint weights, 120 zero requests, 104 copies exceeding the requested prefix. 49,200 exact components including untouched slots, roots, character frames and events. |
| `BCB780`, `BCBD0B` | Repeated all 480 publications with changing uniform scales from 0.5 to 2, including the float immediately below 1. Character scales and all 5,760 event components exact. |
| `BE03D0`, `AE9710` | 2,400 single and 800 triple active clip sets, including 367 zero and 141 negative scheduling horizons. All 3,200 results exact. |
| `BE0460` → `ACE3B0`, `BE04BB` after graph rebuild | [Active deadlines](native_cadence.py): 120 schedules, 3,432 exact scans including 156 zero deadlines, 7,248 ordered controls with exact times and rates. Includes nested fades, interrupted synchronized blenders, changing REAL inputs and silent markers. |
| `BCEDB0`, `BCC2C0`, `BCF480` | 64 sequences of 24 frames, 685 updates (18 zero and 231 longer than frame time), 851 buffer reuses with nonzero transform events. 34,477 exact scalar checks plus 1,536 character frames and 10,752 persistent local transforms. |
| `BCF292` → `ACBC60`, `BCCF52` → `ACD4B0`, `BCB5AC` → `ACD1D0` | 36 live wrapper schedules, 1,440 frames, 1,131 graph updates (14 zero), 861 FIFO passes and 1,752 ordered deliveries. All states, clocks, discards and generated/interpolated poses exact. Nine notification cycles discarded 36 events at the five-pass limit. |
| `BCEDB0`, `AD0F64`, `AED200`, `BCF480` | [Fading wrappers](native_pump.py): 288 schedules, 11,520 frames, 8,828 updates (652 zero), 11,402 clip steps, 3,718 FIFO batches and 6,086 ordered deliveries. All deadlines, active controls, effect ages and buffered/published locals exact. Includes 204 reuses during fades and 5,760 publications with exact embedded tracks, character frames and transform events. |
| `BCEDB0`, `BE03D0`, `AD0EA0`, `BCF480` | [Synchronized pairs](native_pump.py): 72 schedules, 2,880 frames, 2,175 updates (168 zero), 4,416 clip steps, 732 batches and 1,374 deliveries. Exact pre/post deadlines, 5,703 post-publication controls, root tracks and local transforms. Includes 534 single-arm and 201 four-arm publications. |
| `BCEDB0`, `AF2690`, `AF2940`, `BCF480` | [Child-machine fades](native_pump.py): 144 schedules, 5,760 frames, 4,414 updates, 5,701 clip steps, 3,028 root and 1,857 child deliveries. Matched 4,038 live child states and clocks, including 217 forced zero updates and 72 simultaneous parent/child fades. |
| `BC0680`, `AF0470`, `AFDBA0`, `BCF360`, `2FA4B0`, `BCF480` | 30 paired schedules × 40 frames, repeated with job generation. Per route: 1,725 updates, 720 batches, 1,218 internal deliveries, 337 subscriber events (166 across wrappers), 2,400 poses and 28,800 exact transform components. |
| `BCB612`, `BCF541` → `BDFA20` | [Scene slots](native_scene.py): 512 isolated calls and 1,536 scheduled publications, 9,943 writes. All 106,496 components exact, including untouched slots, scales, alias order and 209 shortened prefixes. |
| `5492F0` → `BD02F0`, `EF9250`, `BD3000` | [Scene import](native_scene.py): 512 visitor calls, 465 present wrappers, 1,380 local reads, 399 root imports, 140 zero traces. All 3,584 final locals, 512 character frames and 512 exported NiTransforms exact. |
| `BCC3DA`, `BCC855`, `BCF480` | Zero limits: 1,536 scheduled publications with direct, flattened, forwarded and absent first slots. 642 zero requests, 294 one-bone rescues, 1,099 empty published prefixes. Two live graphs: 1,280 publications, 1,016 empty prefixes including 776 nonzero translation events. Synchronous and job routes identical. |
| `BCF207`, `BCF20F`, `BCC9D1` | [Partial manager LOD](native_manager.py): two four-bone machines, 1,280 publications, 656 updates, 500 buffered counts different from the request and 436 shortened publications. All 3,120 buffered transforms and 5,120 persistent local slots exact, including 2,344 published transforms. Both generation routes identical. |
| `BCF2FF`, `BCCAB6`, `BCCC1F`, `BCCD0C` | [Scene foot dispatch](native_scene_foot.py): 1,280 publications, 1,096 timing writes, 184 driver calls, 1,096 resets and 265 solver releases. 80 driver frames differed from the published world. Synchronous and job routes identical. |
| `AFEE20` → `AD2300`, `AD42B0`, `A9DDF0`, `AD6C00` | [Scene foot solve](native_scene_foot.py): 96 schedules, 1,536 frames including 48 missing tracks and 96 zero fractions. Direct and batched calls identical. All 5,600 rays, 3,584 leg records, 1,536 weighted errors and 12,288 local transforms exact. |
| `AD4A90` → `AD4DA0`, `AD5030`, `AD5AC0`, `AD6220` | [Driver alignment](native_scene_foot.py): 448 schedules, 7,168 frames, 40,000 rays including 1,792 lateral misses (896 occupied slots), 23,552 support points and normals, 77,824 exact locals. Direct and batched calls identical. |
| `AD262A`, `AD42B0`, `AD8720`, `AD84B0`, `AD3FDD` | [Driver scaling and prefixes](native_scene_foot.py): 80 schedules, 1,280 frames including 960 shortened poses and 800 sparse inputs (200 missing roots). Direct and batched calls identical; 6,400 rays, 3,840 leg records, 6,496 locals and validity bits exact. |
| `BC0680` → `B0A8D0`, `BCCD60` / `AECA70` → `AD2300` → `B27910` | [Live scene IK](native_manager.py): 24 paired schedules, 1,920 publications, 1,295 updates, 1,112 writer calls, 1,194 driver inputs, 1,005 solves (234 on reuse), 2,010 rays and 70 ungrounded events. Synchronous and job routes identical; 6,219 buffered and 5,711 published locals exact. |
| `BC0680` → `AD2300` → `54AC90` → `54AF00` | [Live quadruped IK](native_scene_foot.py): 1,920 publications, 1,028 solves (462 shortened), 4,918 phantom traversals, 14,266 local shape queries, 3,758 world queries and 610 ungrounded events. All support points, normals, writer feedback, 17,685 buffered and 15,865 published locals exact. Synchronous and job routes identical. |
| `54AC90`, `54B1E0` → `54AF00` → `54B280`, `107CB70`, `1096BD0` → `107C870` | [NPC foot ray provider](native_foot_cast.py): 720 probes, 399 phantom traversals, 1,148 local casts, 292 world calls, 29 absent targets, 346 accepted hits. All 47 candidate layers sampled. |
| `109B270`, `109AAD0`, `109AA00`, `10542D0` → `C03870`, `C03A10`, `107C870` | [Rigid foot casts](native_foot_cast.py): 720 probes, 432 rigid traversals (144 each for motion types 1, 4 and 5), 1,722 local casts, 262 world calls and 403 accepted hits. Exact traversal and normals, including 14 empty contact lists and 107 multi-hit equal-fraction cases. |
| `B37200`, `1096DF3`, `1054529`, `C038BA` → `AA36F0` | [Box intersections](native_foot_cast.py): 4,096 local segments, 2,085 hits including 255 at zero. [Live box scenes](native_manager.py): 1,920 publications, 1,028 solves, 4,248 phantom and 4,742 rigid traversals, 34,980 shape calls. Includes 492 rigid casts exceeding the 20-entry inline buffer (21, 40 or 41 contacts). Both generation routes agree; all 15,865 published locals exact. |
| `B3A9F0`, `B3AF00`, `B3B8F0`, `C01B60` | [Round shapes](native_foot_cast.py): 8,192 segments per shape. Exact fractions, normals and features for 5,675 sphere hits, 1,963 shaft hits and 664/822 cap hits, including 276 zero fractions. |
| `1096BD0`, `10542D0`, `54AF00`, `10CA760` | [Mixed candidates](native_foot_cast.py): spheres, capsules and boxes on both controller paths. Exact traversal and results for 1,440 foot queries (5,397 local calls, 1,368 hits) and 960 tilt queries (3,509 local calls). |
| `107CBD0`, `107CAE0`, `107CB70`, `107C570` / `107C6F0` → `107C870` | [Collision filter](native_foot_cast.py): 106 snapshots, 4,982 exact 64-bit rows, 42,145 pair decisions (15,066 accepted). Includes all 47 × 47 initial layer pairs, all 9,216 biped part combinations with the respective layer pairs enabled, and 24 missing-handle foot casts. Reversing the inputs changed 567 decisions in the mutation sweep. |
| `B66850`, `B66BD0`, `B66A50`, `1096BD0` → `B66660` → `B66D70` | [Caching phantom](native_foot_cast.py): 3,200 operations, 59,790 ordered slots, 402 foot and 337 tilt casts, 12,916 local shape calls. Of 690 removals, 508 found a contact and 99 left another instance present. Supplied listeners, fixed capacity and a null collision-agent factory. |
| `C07770`, `C10200`, `C08250`, `C09300`, `C0A2F0`, `C0CE00` | [Three-axis sweep](native_sweep.py): 24 worlds, 1,052 insertions and removals each, 384 queries and 1,104 moves in 384 batches. Exact 12,936 endpoint keys, 79,260 slot identities and 30,291 ordered pairs. 2,176 directed pairs appeared in both lists of the same batch. |
| `66CEA0` → `104FB60` → `B57710`, `B5D5A0`, `B66C20` | [Attached filter refresh](native_sweep.py): 768 writes in 32 worlds, 16,488 pair decisions, 3,107 insert attempts (335 vetoes), 2,329 removals, 8,810 ordered agent updates. 96 out-of-range removals compacted sweep slots. 1,536 subsequent rays, 16,404 box calls, 666 foot hits. Supplied world access, listener and agent services. |
| `C03D90`, `B65E30` / `B9DDA0` → `B65EB0`, `B6F9F0`, `C042B0`, `C04200` | [Moving phantom](native_sweep.py): 192 isolated cancellation lists (80 counted), then 256 transform and 384 position stores over 25 or 50 boxes. 7,283 raw additions and 7,308 removals became 4,692 and 4,717. 300 moves cancelled pairs, 10 used the counted path. Exact 3,840 cached keys, 1,536 rays and 5,631 shape calls. |
| `54B280` → `675310`, `722110`, `1052030` | [Reference fallback](native_foot_cast.py): 720 probes, including 120 missing handles, 120 non-Actors and 360 missing process, middle or controller pointers. Matched 273 fallback world calls, filter groups, target selection and hit history. Handle resolution and scene object accessors supplied. |
| `54A6E0`, `54A2A0`–`54AC90`, `54BF10`, `54C6F0` | [Foot registry](native_foot_cast.py): 599 operations on 72 character keys and two handles, 261 graph reads, 144 refreshes and 56,550 exact slot records. In 95 snapshots a later matching hit did not preserve Z. Heap, handles, graph getters and manager access supplied. |
| `AD2426`, `AD7F70`, `AD2B44`, `AD4260`, `AD5637` | [Driver routing](native_scene_foot.py): 768 frames, 372 registered solves, 48 character and 144 world fallback solves, 96 missing casters, 48 disabled passes and 150 track-12 suppressions. 1,028 phantom traversals, 2,912 shape queries, 808 world queries and 6,144 locals exact. Direct and batched calls identical. |
| `B03D40` → `AEEF80` → `B137C0`, `B0A8D0` | Modifier-list order, foot-control gains and feedback, not scene IK. |
| `hkbFootIkModifier` `B0B670` → 56977 `A9DDF0` → 56978 `A9EC70` | [External scene queries](native_foot.py): 800 cases, 1,456 exact segments and filter selections, 672 exact support points and normals. |
| `B0B620` → `B0AAF0`, `ADBA30`, `B0B670`, `ACDD80` | [Bound modifiers](native_foot.py): 16 cloned two- and four-leg schedules, 256 generations, 1,536 exact rays, 768 leg reports, 2,560 published locals and 528 output snapshots. Includes aliased quads in both copy orders. Supplied resolved member paths, dense poses and ray responses. |
| `B0AEE0`, `B0B0A0`, `B0B670` → `B0D360`, `B0D600`, `AF0820`, `AA4EE0` | 384 modifier schedules, 6,144 world and aggregate feedback samples, 15,360 leg results, 23,040 rays and 52,224 local transforms exact. Includes one through four legs, hip compensation, tilted world tracks, both up-vector modes, changing offsets and ankle limits, locks and rising, steady, falling and absent control tracks. |
| `B0B150`–`B0B235` | 6,144 exact base update queues, including 2,476 ungrounded requests from the previous generation. Across the synthetic schedules `B0B21A` emitted 4,066 exact ID/payload pairs; 550 queues repeated an ID. `FootIk.UngroundedSignals()` preserves the individual leg strings in array order. |
| `B0DB30` → `B0EC40`, `BF73A0` | 5,376 exact support points, 6,144 feedback translations and alignment rotations, including 1,177 non-identity plane corrections. Includes collinear controls and zero-delta steps. |
| `B0DE50` → `B0F310`, `B0E604` | 160 additional narrow schedules: 2,560 generations, 8,960 stored points, 16,128 rays (2,688 lateral), 29,440 local transforms exact. Includes both model-axis conventions, 89 singular line fits, partial angles, one or both probes missing, and fresh vs reused scratch. |
| `B0A6A0`, `B0A710`, `B0A750`, `B0A8D0` → `B27890`, `B27910` | Six bound and unbound schedules: 60 update queues, 20 ID/payload pairs, 60 feedback arrays and 720 gains exact. Includes simultaneous misses, driver loss, zero rows, changed graph words and a remapped REAL character property. |
| `AFFBEC`, `B0A580`, `ADBA30`, `AEF0C8` | 16 bound foot writers with distinct allocation, saved and destination values. 832 exact VECTOR4 components after activation, update and generation with and without a driver. |
| `B1B9C0` → `B03D40` | Track 11 through 112 three-effect chains, each followed by separate wrapper outputs. 336 fractions and 3,852 gain values exact, including partial, absent and full tracks. |
| `--stock` dragon `FootIKModifier` and `FootIKModifier_TakeOff` | 32 additional generations, 96 rays and leg results, 2,688 exact local transforms. Uses the 84-bone saved rig, reference poses and changed joint rotations and scales. Exercises the intermediate arm bones with stored modifier settings, without resolving the dragon's graph bindings. |
| 56976 `A9DD40` → 56977 → 57005 `AA0A10`, 25781 `3FA250` | 216 leg schedules, 4,320 exact lock, gain, height, normal and ankle rotation samples; 6,120 exact segment queries and 2,376 exact model targets at solver entry. 12,960 exact hip, knee and ankle transforms. |

Observed: 1,028 curve values exact, 390 phase pairs, 845 parent knots,
726 composed clock readings (peak cyclic error 1.48 μs), 896 completion
checks exact, 102 transform cases per sampling/blending path (quaternion
error below 1.3e−7). Cyclic comparisons identify 0 with the end of a loop.

`--stock` independently parses the merged cache, supplies synthetic runtime
tables and preallocated packer buffers, and checks 10,597 remapped entries
and two requests per movement block (13,450 total, XYZ and angles exact).
The [dragon experiment](../../docs/animation-data.md#44-differential-check-on-17104)
uses real embedded curves, crop settings and cache records with a synthetic
one-key lookup. On all 1,344 updates of 15 generators, the managed control
time, embedded XYZ and quaternion deltas, and AnimationData XYZ and angle
requests agree exactly. `AA46D0` uses the harness's CRT sine/cosine imports
(double trig rounded to float). The inventory reads HKX fixups; six Fishing
tagfiles are listed separately, not counted as nulls.

`MotionClip.WithExtraction` controls only the embedded track. After
single-play completion, flag 1 (`AEA340`) reuses the last **dt** seconds
of motion, independent of playback speed. Flag 32 (`AEA490`) overrides
flag 1. The 36 synthetic schedules cover 576 steps with both flags alone
and together. For a stock example, use [dragon-takeoff.json](cases/dragon-takeoff.json)
with `meshes/actors/dragon/dragonproject.hkx` from the directory containing
`meshes/`. `CLIP_TakeOff_Default` starts at 0.6666667 s. On row 132 its
clock stays at 5 s, the extracted Y delta is 68.26709, and the available
AnimationData request is zero. The CLI uses pre-update visitor prediction;
the native cache fixture compares the post-update entry with zero offset.

The separate spline fixture generates all 13 embedded-motion dragon clips,
including DLC01's `special_waterdiveexit.hkx`, on their original rig.
With flag 8 clear, `MotionClip.Generate` leaves bone
83 absent. `MotionPlayer.Snapshot` shows the reference transform for
inspection but `PoseFrame.Has(83)` remains false until `Publish` normalizes
the graph output.
All 9,828 local transforms agree with `AE87D0` followed by `ACDD80`.

The [sparse pose comparison](native_sparse.py) checks two different rules:

* `B29D5A` → `AED8B3` → `AECF00`: an effect copies a bone supplied by only
  one child, even at zero weight. Shared bones use hemisphere-corrected
  normalized interpolation. The union feeds the next interrupted effect.
* `B22B54` → `B23790`: the normal blender accumulates children with weight
  greater than float epsilon (`2^-23`). A bone mask changes the weighted
  value, not the validity union. The single active child shortcut at zero
  reference threshold instead intersects validity with the positive mask.

The synthetic checks cover 384 blends and 1,152 effect layers on 4, 33
and 46 bones. Six runs combine the original Riekling `lip_dst`, `lip_th`
(bone 75 only) and `mt_bleedout_end` splines with flag 8 clear. All 6,708
validity decisions and published local transforms match Skyrim exactly.
Use native clocks for sparse fades. During powered-to-rigid handoff,
`B29D02` copies 48 bytes per bone from character memory, leaving the
source validity bits intact. A source-only bone takes the scene value,
a destination-only bone takes the clip value, and an unclaimed bone
gets the skeleton reference at publication. The 49 nonempty mask pairs
on three animation bones, at three ragdoll capacities, matched all 1,323
published transforms across initial replacement, capture and reuse.

On sparse normal and additive inputs, a nonempty twist chain (`B2982F`), a valid
Bethesda look-at with body bones (`BBF4E6`) and foot placement (`B0D2EA`)
write a dense private output. Even zero twist makes previously missing
bones contribute to the parent. `GeneratorPose.FillMissing` uses the
rig reference without normalizing rotations. Get-up (`B101DF` → `AD85E9`)
reads a completed copy for alignment and preserves track 2, including
the mask. Empty twist chains and invalid look-at rigs also preserve it.
Native sparse controls cover 96 twist cases (2,880 locals, maximum
rotation error 6.06e−8), 72 look-at schedules (24,768 exact locals),
32 foot schedules (4,352 exact locals), and 48 get-up schedules
(72 exact initial alignments). The fixtures check mask writes and
preservation of the input hint. Solver completion uses the rig reference
even for a delta, unlike clip flag 8.

Interleaved clips use `TrackCount` as their frame stride, independently
of rig size. With an empty binding, track *i* drives bone *i*. `B1D7FF`
applies mirror pairs after the binding. Flag 8 fills absent normals with
the unscaled reference and absent additive deltas with identity. The
interleaved comparison covers 480 partial bindings on 4, 33 and 46 bones:
8,600 exact local transforms including explicit permutations, implicit
prefixes, reflection, scaling and the last key.

`B22E99` copies the raw reference for an absent normal bone. A valid
bone masked to zero instead accumulates the reference with the threshold
(one if the threshold is zero), then normalizes. `B229C0` skips additive
weights at or below `2^-23`. The sparse loop at `B24CEA` adds validity
bits to the normal result; the dense path at `B244C2` changes values
without extending that result. The overlay comparison covers 900 mixed
and additive-only generator outputs with 13,236 exact local transforms.
An additive-only result still needs a normal parent before measurement.

`GeneratorBlend.Generate(..., subtractLast: true)` consumes an active
normal final child. `B24F70` composes the inverse of the weighted target
on the right. Like sparse overlays, a sparse subtraction can set every
individual bone bit without setting the dense flag. `GeneratorPose.Valid`
preserves this distinction: null means dense. It affects which bones the
next parent can add. The comparison checks 378 differences and their
parents (8,382 and 7,338 exact local transforms). `GeneratorBlend.Transition`
uses the same local interpolation for normal and additive inputs. At
`AED8CA`–`AED8E0` only two additive inputs propagate the hint, independent
of fade weight. 756 interrupted effect stages match all 18,012 valid
transforms. These tests supply generator outputs directly.

[Temporal effects](native_sparse.py) additionally run 72 native graph
schedules with real clip bindings, synchronized or independent effects,
and up to three interruptions in one step. The 2,016 snapshots match
3,540 clocks, 444 cue deliveries, 6,774 valid effect locals and 8,064
parent locals exactly. Direct and inherited visitor weights differ by
at most 1.20e−7. After a normal source retires, an all-additive surviving
stack immediately behaves as an overlay. A single surviving clip still
receives the machine's phase round trip: at 0.5 s one 0.0625 s update
lands at 0.5625000596046448 s.

`--stock` also runs a separate [spline comparison](native_spline.py).
`SplineSampler.Sample` returns transform and optional float tracks in file
order. It evaluates the compressed curves at the requested time, before
binding or normalizing rotations. `C4CA00` → `C4CA40` selects overlapping
blocks, `C4DF90` finds spans by integer frame, and `C4E440`/`C4E5B0` evaluate
linear/cubic bases in seconds. All 504,241 transform descriptors in the
archive use `0x45` (16-bit vector channels and `C537E0` 40-bit rotations).
Other encodings and spline degrees are rejected. The native fixture uses
the original HKX blocks, relocated array pointers and the initialized
Win64 TLS scale. Both endpoints, one interior time per block and three
times around each seam give 19,894 samples across 6,126 files: 1,550,171
transforms and 34,787 float samples agree component by component. This
includes matching NaN positions in 311 transforms across 59 character
and shared-killmove files. Physical playback rejects all 296 affected samples.

`MotionClip.FromSpline` samples the original curves even after `WithPlayback`
edits. `Animation` lazily materializes an inspection grid only. `AE87D0`
→ `B1D750` scatters raw track samples by binding without normalizing
rotations. `GeneratorPose.Has` distinguishes absent bones from identity
deltas. Supply a contributing normal base before the sparse additive overlay
in a fixed two-child matcher blender. `PoseFrame.Publish(rig)` normalizes
the final world and local rotations (`ACDE1C`, `ACDEC2`) and rebuilds model
transforms. `MachinePlayer` already publishes its result. Keep intermediate
generator poses private until the last modifier and effect have run.

`MotionClip.WithMirror(new BoneMirror(rig, info))` implements clip flag 4
for Skyrim's X axis. `AFFEB0` initializes self pairs before copying the
character's `hkbMirroredSkeletonInfo` map. An empty map retains self pairs
(wolf); it does not infer a left/right exchange from bone names. `BFC410`
derives the reflection frames from model-space reference rotations.
`BFCF6F` accepts the **first** of 24 canonical quaternions whose absolute
dot reaches .9, keeping the computed rotation if none qualifies.
`B1D7FF` exchanges bone indices after binding. `BFBF80` reflects in the
destination parent's frame, using the destination bone's frame on the
other side for normal poses and the parent's on both sides for deltas.

[Native comparison](native_mirror.py): 50 character files, 3,020 exact
frames including the parent of each root. The 200 mirrored actor generators
give 207 rig/clip combinations counting both character rigs, with 53,550
exact local transforms. Applying the flag to all 21 additive assets as a
controlled input gave another 2,875 exact transforms on 33 combinations.
Dense controls cover 459 reflected locals, including reversed track bindings.
`AEA55F` reflects embedded motion after scaling (576 exact synthetic steps);
the `65237` visitor carries `mirrored` separately to the AnimationData agent.
The projected path reflects its own delta once. Neither path edits the cache.

At saved scalar values, 36,000 actor clock, queue and visitor comparisons
match, including 1,287 event deliveries. The project adapter reproduced
184 controls. The other 16 live in unlisted files: the cow LOD behavior
and the boar's `bearbehavior.hkx` and `quadrupedbehavior.hkx`. Those were
tested as isolated generators, not as reachable project states.
Run [sabrecat-mirror.json](cases/sabrecat-mirror.json) with
`meshes/actors/sabrecat/sabrecatproject.hkx`. `TurnLoopingRight[Mirrored]`
publishes `SyncRight` at .8 s, not zero; row 24 delivers `FootBack` then
`SyncRight`. The first AnimationData request has yaw .065076865 radians.

`MotionClip.FromSpline(..., fillMissing: true)` implements clip flag 8.
`AE8BFC` → `AECE40` → `AECD20` fills absent normal bones from the rig and
absent additive deltas with identity **after** scaling the sampled tracks.
For example, `2GS_Idle` on the 84-bone draugr supplies 83 tracks. Its last
bone retains the reference translation even at character scale 0.75.
Three draugr idles, two single-track Riekling mouth shapes and the wolf
overlay yielded 4,266 exact transforms over nine phases at three scales.
The Riekling and wolf comparisons toggle the flag as a controlled input.

The stock differential runs both wolf get-ups and the shared face clip:
9,750 bound transforms exact, 7,500 masked/unmasked blender results with
peak quaternion distance 1.25e−7, and 3,200 single/loop re-entry transforms
exact with one or two pose echoes. The 100-row selector replay uses a
fixture graph with the stock settings, trigger arrays, annotations, compressed bindings,
mask and skeleton mapper against the saved managed subtree. All 132 mapped
candidate transforms, 204 clocks, eight event deliveries, matcher decisions
and 5,000 local translations and scales agree exactly. Peak final quaternion
distance is 9.43e−8. On row 15 `FootFront` follows the two authored
events `AddCharacterControllerToWorld` and `Reanimated` at the same time.

`--bank` checks all keys and one interior sample per interval. On PineCat
`fe6d4b07…`: 125 clips, 641,194 local transforms (zero XYZ, scale and
quaternion error), 6,907 candidate movement steps (XYZ and angles exact).
The bank fixture uses `strtof` to match direct JSON-to-binary32 rounding.
Parsing through binary64 changed four X deltas in the two 90° arcs.
`C4AD4E`–`C4AE11` selects the quaternion hemisphere and normalizes even
at the first key. At the endpoint `C4A20D` copies the last key verbatim.
These results use Unicorn's reciprocal-square-root estimate; physical
CPUs may seed the Newton refinement differently.

Add `--legs /path/to/legs.json` to `--bank` to compare the leg solver
on the bank's original local keys. Supply an array with one record per
ankle, for example:

```json
[{ "ankle": "foot.L", "end": [0, 1, -4], "axis": [-1, 0, 0], "planted": 6, "limit": 45 }]
```

`end` is an ankle-local probe offset, `axis` the local knee hinge,
`planted` the model-space height threshold and `limit` the knee change
limit in degrees per call. The ankle and its two parents must form a
direct leg chain with at most 24 bones from root to ankle inclusive.
The fixture uses 56999 to compose the input pose, then compares 56977
and 57005 across a repeating series of supplied hits, misses, changing
normals and solver fades. With four PineCat legs this gave 500 schedules,
28,128 steps, 47,736 queries, 27,628 solves and 84,384 exact model
transforms. This checks solver arithmetic, not terrain or paw slip.

The [machine fixture](native_machine.py) supplies graph-local IDs and a
bounded allocator. Skyrim compiles the guards and calls their actual
condition method. The original 461 traces match the previous fixed
boolean controls. Another 16 sequences use guards that read the sync word
between successive events, including `FLAG_DISABLE_CONDITION` controls.
The fixture executes native selection,
cloning and retirement. It refreshes independent effect timers before child
updates and calls the parent last. This tests that schedule, not how the
graph chooses it. See [temporal queries](../../docs/behavior-engine.md#43-events-transitions-and-the-two-blend-kinds).

For [expression checks](../../docs/behavior-engine.md#skyrim-expression-semantics),
`59511` builds the name maps and `60024` emits the postfix stream. The
fixture supplies CRT string and math imports and graph-local input words.
It checks float bits (all NaNs treated alike), the condition result and
the final RNG word. `--stock` follows HKX fixups throughout the animation
BSA, yielding 93 distinct conditions and 266 distinct modifier statements.
This first check tests the expression part with synthetic REAL inputs.
The troll condition
containing `staggerMagnitude > .3 , < .7` produces zero tokens and a false
native condition. HKSK rejects that syntax. The 261-statement census in
the engine guide is limited to the 49 speed projects.

The second check compiles the **whole statement** through `59688` with
both assignment indices initially −1. It replays 268 distinct pairs of
statement and saved event mode from those 266 strings, one at a time
with synthetic REAL inputs. Another 48 scenarios exercise word conversion,
limits, chained writes, all four event modes, repeated activation, cuts,
fades and event-driven transitions. Another 24 bind `enable`, including
arrays that turn themselves off. The hook at `B082C0` observes requests
before suppression: 194 of 1,035 were not delivered. The fixture compares
both FIFO passes as well as the raw results, ordered writes and final words.
These are isolated graph tests, not playback of the original owning graphs.

An unresolved modifier destination does not discard the expression.
`B0869D` calls `B08C90` but `B086BE` compiles the right-hand side even
on lookup failure. `B081FA` evaluates it before the `−1` tests at
`B08213` and `B0823B`. In `falmerbehavior.hkx`, array 23632, the last
statement names `State`, not the declared `iState`. Both destination
indices stay at −1. The preceding `runStart` and `walkStart` requests
still run. `unresolvedTargets` also exercises absent events and random
operands followed by a resolved assignment. All 32 schedules compare
the RNG word after each update, 6,720 raw results, 1,920 ordered writes
and 624 requests. Missing operands and unresolved preassigned indices
are outside this case.

`MachinePlayer.Step` follows the single-character path in 58510. Each pass takes
the queue length once. Events generated during the first pass wait until the
second, ahead of the clip triggers and machine notifications from update.
Events produced during the second wait until the next step. The graph fixture
uses either one shared clip or four distinct generators with separate
animation bindings. It executes native control construction, triggering, cuts,
active-list rebuild (`B29F40` → `AEF940` → `AF10B0`), binding passes with
empty sets, update and sync. It selects the initialized rebuild branch,
uses an identity event map and has no world listeners. The separate
game-side drain at `BCCF26` has its own [wrapper fixture](native_pump.py).

`BSAnimationGraphManager` iterates its `+40` graph list at `BC0680`.
Each `BShkbAnimationGraph` has a character at `+C0`, behavior at `+208`,
actor at `+210` and two output buffers at `+220`. A behavior reference
can change the event namespace within the same instance. Neither that
reference nor an HKX modifier generator adds another manager entry.
`GraphCadence` schedules the update. `BCF27F` loads `+208`, `BCF292`
calls slot 5 (`ACBC60`) and `BCF2B3` calls the event pump.

`MachinePlayer.StepWrapper` follows the synchronous `BCEDB0` branch. It
updates the active graph **before** dispatching any queued notifications.
`BCCEA0` then runs up to five nonempty FIFO passes. Each pass sees the
membership left by the preceding one. `WrapperPasses` retains batch
boundaries, `After` flattens them in order, `WrapperExports` holds the
filtered aggregate before the project name lookup and `DiscardedEvents` contains
the tail cleared by `BCCF69`. Generation sees the final active state.
The change notification emitted on the next update is distinct from the
entry and exit events consumed in the current pump.
Use the observer overload to read clocks and state IDs between update
and pump. `Notify` sends an immediate numeric event through slot 6
(`ACC300`); `GraphManager.Notify` resolves the name first. Neither
operation drains the queue. Activation reads the original `playbackSpeed`
binding; `AE82BD` enforces its signed minimum only on update. A graph
step of zero also bypasses the two phase conversions at a file reference.
Absolute track reconstruction still requires supported child tracks and
rejects character-relative modifier writes that it cannot replay.

Use `MachinePlayer.Deadline()` before `GraphCadence.Step`, and call
`StepWrapper` only inside the generation callback, including on a forced
zero-second update. `AD0F64` tests the original graph step on every
record. A zero graph step bypasses phase conversion, unlike a positive
step that maps to zero on a child. `GraphManager` scans all active
controls before the next binding copy, including outgoing sources.

The [wrapper fixture](native_pump.py) covers unbound clip cuts and
direct looping clips with fixed duration effects, independent or marker
synchronized, including interrupted fades and REAL `playbackSpeed`
bindings. The flags-17 blender fixture uses two direct looping clips,
no explicit master, zero reference threshold and fixed descriptors.
Vary `blendParameter` and the clip speeds with graph-local REAL words.
The single-arm shortcut copies its world frame for a nonzero movement
weight. With both arms active, normalize their weighted absolute frames.
The fixture runs one bone with either an identity frame or a moving
character. The foot writer described above uses cuts.

In `A → child → B → A → child → B`, a looping direct clip can return
while its first occurrence is still fading. The new destination owns the
single update, trigger mask and visitor entry. The old path still consumes
the pose. `AD0EA0` reads the parent at `+78`: in the tested three-effect
stacks this was the oldest effect on 876 shared updates and the newest
on 180. The latter is a synchronized return to B through a parent with
zero frequency; it connects without seeking. These cases use default
re-entry, unbound clips, zero start fractions and one common event mode.

`native_nested.linked_vectors` installs two prelinked graphs with separate
event maps. Half also use permuted variable maps and changing playback
rates. Across 192 schedules, 3,984 steps, 10,396 ordered deliveries,
6,276 active clocks, 7,068 clip deltas, 3,084 effect deltas and 608 seeks
match exactly. The fixture tests both shared and unrelated marker names.

`native_nested.linked_arms` puts the reference in a blender descriptor.
The fixed layout mirrors the Wolf's independent machine and facial clip
with world weights 1 and 0; a parametric layout also retires and restores
the machine. The fixture uses synthetic clips, permuted rate slots and
event IDs, forced entries, cuts and fades. Across 48 schedules it checks
1,536 updates, 3,072 active clocks, 3,072 playing entries and 4,040
deliveries. The largest numerical difference is 2.98e−8.

The nested fixture runs `ACE720` → `AD03A0` to build the machine table
at `graph+0xB0` from the saved topology. The external class registry is
stubbed to identify `hkbStateMachine` by vtable. The traversal requests
generator children with flag 2: `B03BB0` returns the wrapped generator
without its modifier, and `AD0C52` preserves the parent state index through
that edge. The test checks the resulting two or three descriptors and
the child indices at both parent levels. Replacing the hand-built table with this traversal produced
identical traces in all 213 direct cases.

Native code looks up the child at `AF72B0`,
resolves the target ID, stores the index at `AF7339` and consumes it at
`AF8D6A`. IDs 22 and 32 map to indices 0 and 1. `AF58AC` compares the
child's current **ID** to the source guard. Fades call `AF9570` at
`AF7FEA` between parent exit and entry. Cuts defer the child exit until
deactivation. The low bit at `+0x102` prevents duplicate exit notifications.
If both states reach the same live machine, `ACE720` can store the same
descriptor index for both while retaining the first parent state on the
descriptor itself. `AF8107` looks up the destination chain; `AF8154`
calls `AF9520` on each still-active machine. After the parent's entry
notifications this reissues the child's current entry and sets bit 0
at `AF954D`. Neither the child's clock nor its active effects reset.
The cut path skips both traversals.
In 9,950 updates the child's mapped step differed from the parent's step.

When an independent effect has the **same direct machine** on both
sides, the effect mode and the machine's own self mode are distinct:

* `B00296` resolves Default from the published cyclic bit. Continue
  leaves a forced index at `+0xFC` for a later Blend or replacement.
  Reset (`B1B81D`) deactivates and reactivates during enumeration, with
  no intervening inactive output copy. The fresh clock supplies the step.
* Blend walks active records once (`ACE230`). `AE9230` restarts each
  clip with pose echoes; `AF3790` marks each machine at `+0x101`.
  The first update still maps the previously published clock.
* `AF7C22` resolves the start after the generators advance. Mode 0
  consumes the index without switching. For a different target, modes
  1 and 2 search by destination (`AF4600`), ignoring the event ID. Only
  mode 2 forces a cut if there is no edge (`AF473C`). A new effect starts
  at age zero and its destination gets no update until the next step.

The verified paths require a stable parent, zero fraction, independent
effects and no reference boundary. Reset and update-time state changes
require direct clips; destination search covers at most one unconditional
local edge. Retiring a continuing machine with a pending index, competing
routes and synchronized outer effects are rejected.

`ACE0D4` and `ACE10A` resolve machine and child to the same clock during
a seek. The phase round trip at `ACE12F` → `ACE143` overwrites that clock.
Two events before update can therefore cause four clip seeks: enter the
child, change its state, then seek both the source and destination again
from the still age-zero parent effect. A single event selecting both edges
causes one rebuild, with the child's effect synchronized before the parent's.

The modifier fixture runs the direction check at `AFFBEC`–`AFFC1F` with
Skyrim's actual `hkClassMember` records. `AB1130` looks up
`hkb.RoleAttribute`; bit 0x10 selects output. The fixture supplies the
resolved path and member type. `AF133C`, `AEF35A` and `B2A240` copy the
outputs on activation, update and deactivation. A memory hook observes
individual graph word stores, not just the last value.

`AFF640` identifies the enable binding by index. `B1F7A3` copies the BOOL,
and `B1F7C3` marks a change for rebuild. `AF131E` calls activation even
when the copied flag is false (928 calls in the bound controls); `AF1330`
then skips the output. `AEF0FF` dispatches using the cached member without
copying bindings. `AEF1EE` reads it again at update. A falling edge with a
live record publishes the deactivated output once. Retirement at `B2A1E0`
skips inactive records; a live record copies inputs again before deactivation.

The character fixture supplies separate symbol maps with synthetic global
IDs. `AA6A60` fills the reverse map. `B1ED2D` maps a graph property index
to a global ID, then `AA6960` looks up ID + 1 in the character map. The
hook checks the resulting character index in `R9D` as well as the BOOL.
`--stock` adds the nine saved list bindings from each of eleven copies
of `quadrupedbehavior.hkx`, with the corresponding character property
tables. Of 99 bindings, 48 change index. Ten sets select one list each;
the DLC02 boar selects none. These isolated controls replace the list
contents with an observable timer and latch, not the original creature AI.

`B13630`/`B13650` omit a disabled list's children. The game calls
`ACCB40` at `BDEDEF` to create a graph instance with clone maps at
+E0/+E8. `AF1183` → `ACE3F0` looks up or creates a runtime node.
`ADBD88` clears `userData` in the copy; `B13445` (bound list) and
`B09A9E` (gate) set bit 0. `ACBF23` checks the **runtime** node at +30
and skips its own update and input copy from the very first step.
Activation and live retirement can still copy the bindings. The children
of an enabled list keep updating.

During generation `B137C0` instead visits each saved child through
`AEEF80`. For a nested bound list, `AEF019` reads enable again.
Disabling suppresses the call immediately; enabling cannot resolve a
missing twist record at `AEEFC3` until the next active-list rebuild.
`native_twist.inner_lists` exercises both list orders, cloned and
in-place nodes with update skipped, cuts and fades. All 576 generated
poses, 192 twist samples and 672 damping samples match. This covers the
BOOL-bound twist sublist used by the stock first-person switch.

The fixture takes both maps from `ACCB40` and lets the scheduler clone
the bound containers. Other nodes use fixture-owned identity entries;
binding paths are pre-resolved. All 168 cloned traces matched in-place
controls with bit 0 set, even for source words 0, 2 and 3. All differed
from the zero-word controls: timer updates differed on 1,376 steps and
seeks on six. With no maps and bit 0 clear, `AD21E0` sets it only on the
first enabled default update. It then persists across re-entry.

The same default update is installed on `hkbEventDrivenModifier`. Its
`enable` member controls whether `B09B60` receives events; the separate
active bit controls child membership. `B09AC0` restores `activeByDefault`
on activation. `bound_branches` places a bound gate next to a fixed
one, reversing their timer and latch children. The 96 cloned and in-place
schedules match 1,728 steps, 12,044 gate deliveries, 1,202 timer updates,
3,106 output writes and 1,752 enable operations after initialization.
An in-place change at update rebuilds the surviving branches at
`ACC1C2`: a newly selected timer starts at zero and first advances on
the following step. A change during dispatch rebuilds between events.

`native_evaluate.shared_lists` compares two gates targeting the same
assignment and multiple wrappers pointing to the same list, as in
`bAttachedModifierList`. In 312 cloned and in-place schedules with cuts,
fades and interruptions, 6,552 steps matched 16,848 gate deliveries and
12,087 ordered assignments, including 2,636 with suppression set. The
fixture reads the suppression byte from the active record at evaluation.

The signal fixture calls both finish-loaded constructors and lets the
graph clone the two modifiers. `BB7065` copies the configured count to
the runtime threshold, even though its serialized placeholder is zero.
`BB72F0` consumes the same RNG as expressions, once on randomized
activation and once after each send. It uses `(state >> 13) % range`
with inclusive bounds, even if the range has only one value. The fixture
checks the graph word after every step and observes FIFO stores at
`BB71B8` and `BB7673`. A retiring fade runs `AF2690` before the rebuild
at `ACC1C2`: the state-change notification precedes the outgoing
modifier's exit event. Reversing these changed the second FIFO pass.

The 240 synthetic schedules include repeated events, gate changes,
interrupted fades, suppressed branches and counter-driven transitions.
`--stock` adds the periods and randomization settings of all 84 unbound,
payload-free counters in `Skyrim - Animations.bsa`, remapping their events
to fixture IDs. The separate bound fixture reads the sabre cat's saved
7–22 range and string from `forwardlocomotion.hkx`, checks the binding
and event names, and remaps them to fixture IDs. `B1F43E` tests the full
word (`256` is true). A disabled clone still draws its initial threshold
at `BB7090`. While live it skips update copies; reopening a gate samples
the current stance again.

The rising-edge fixture checks all six input roles, observes the three
queue stores at `BB7A6E`, `BB7B4A` and `BB7C35`, and reads the latches
before and after each update. `BB7E8D` clears them on clone construction.
Reopening a gate can therefore send again on a held input. The in-place
control keeps the same object. The two runs differ on 309 of 2,592 paired
steps. Disabling the leaf's own `enable` binding leaves the clone intact.

`--stock` adds all 23 such objects in `Skyrim - Animations.bsa`, retaining
their local event IDs and binding the BOOLs to fixture words in slot order.
The 29 active slots pair `bWantCastVoice` with `BeginCastVoice` (9),
`bWantCastLeft` with `BeginCastLeft` (8), `bWantCastRight` with
`BeginCastRight` (7), and `NotCasting` with `CastStop` (5). The test
drives each input through two rising edges in an isolated machine. It
does not test the AI decision or spell release.

The speed fixture supplies one project bucket and arrays built from
file-order points. Skyrim performs the pointer lookup, reference counting,
signed state search, heading selection and inverse interpolation. Controls
remove the singleton, miss the project or clear the runtime switch at
`20C5CA8`. The fixture does not run the file loader or intern project names.

In the wrapped ladder control, both clips start active with the graph
parameter at 0.25. Modifier activation then publishes its stored `speedOut`.
The first update reads that stored value in the blender before the sampler
converts a goal of 0.75 to 0.375. The **next** update draws weights
0.625/0.375 while the sampler publishes 0.125. During a fade a newer
branch can write the same word before the older blender reads it.
Do not impose a global one-frame delay or precompute all speed samples.

All 36 stock `BSInterpValueModifier` instances bind `source` and
`result` to the same word. The fixture retains that alias and the
stored values; 32 use a gain binding. The other four use stored gains:
0.1 for both `SpeedDamped` nodes, 0.3 for the vampire lord's
`CastBlendDamped` and 1 for the dragon's flight-kill entry direction.
The isolated inputs exercise negative, zero, fractional and saturating
gains. The hook at `BB8360` reads the result and `timeStep` from the
runtime node. In 648 updates this delta differed from the frame step.

The damping fixture calls the generation job after the second FIFO pass.
It substitutes constant one-bone outputs at clip generation, keeping the
native graph traversal, input copies, blender weights, transition effects
and modifier callbacks. The two arms have X translations 0 and 1 so the
generated pose reveals the actual blend. `ACF984` recopies generator
inputs before `ACF9EF` calls generate. During a fade a newer filter can
therefore change the older blender's copied parameter. The tested
parametric blenders still draw with the weights selected at update.

`B03E24` skips modify for nonzero local prediction offsets. The 288
positive-offset controls and 144 update-only controls ran no filter
iterations. The comparison checks their graph writes and subsequent
history, not predicted bone poses. `B137FE` visits list members in order:
a second filter can immediately read the first one's new output. The
stock cases reuse gains and binding layouts from all 43 saved instances
in 38 graphs, with synthetic inputs on isolated wrappers. The schedule
is explicit; game-side job frequency and controller response are outside
the test.

The twist fixture uses opposite Z axes on successive states, so moving
the operation after the transition would change the observed pose.
It checks the order and float bits of `twistAngle` at `B196F0`, including
16 frames with three simultaneous calls. The multi-bone fixture checks
that all bytes outside the selected rotations remain intact on a fully
populated output. It tests linear and ramped allocation, model and local
axes, and additive and replacement rotations.

`B03F00` copies the child sync record to the wrapper. `AD0EA0` maps the
step through that extra generator edge but passes the wrapper delta to
its modifier. In the ungated direct-clip fixtures, 1,128 timer deltas differed
from their clip deltas. `ACDFE0` also maps a synchronized seek recursively.
Keep every wrapper's sync time before applying clip rate and start:
inverting that arithmetic from the local time loses precision on the
first update. In the separate chain fixture 1,144 timer deltas differed
from their clip deltas. The innermost modifier runs first. An outer
gate controls its modifier, not the inner wrappers.

`ACFC70` dispatches to the previous active list, skipping suppressed
records. The gate sets the rebuild flag at `B09BAB`; `ACFE4A` rebuilds
**before the next event**, even when the machine stays in the same state.
The fixture observes the gate on entry and return, and samples each timer
at its elapsed-time store, before a second-pass reactivation can clear it.
In 90 gated steps a leaf was sought more than once. One step with events
`[1,8,7]` entered a synchronized two-clip blender, closed and reopened the
gate. The leaves received eight seeks in total: two on blender entry and
two per rebuild through the age-zero transition.

The selector fixture retains slot counts, repeated child identities and
graph word types from `Skyrim - Animations.bsa`, substituting opaque
pointers for those children. Of the 582 objects, 357 repeat a pointer.
`B0356D` compares identities before setting the rebuild bit. Separate
scheduler fixtures use actual clip, blender and selector nodes.
`B03820` aliases the selected child's sync record. During updates the
child inherits the selector delta directly (`AD0FF6`); during seeks
`ACE0D4` and `ACE10A` resolve the same storage. A phase round trip on the
child can overwrite the parent's target: in the one-marker 30 Hz control,
0.122857213 becomes 0.122857094 s. The next update uses the latter value.

The machine-tree fixture alternates between direct clips, sibling blenders
and nested groups. It changes parameters and rates during fades and at
retirement. Three disjoint groups can keep six leaves playing through two
effects. The fixture checks independent, synchronized and mixed chains.
All old leaves run before `AF2690`, including those under a retiring branch.
Only surviving branches rebuild their new membership. A departing leaf
can fire one last event, but its replacement in a retired group never
activates. The fixture compares both event passes, active records, leaf
lifetimes and update order. It also calls `65237` on the machine **after**
each step, separately from the pre-update collection used by `agent`.

**Changing membership can move a clip by nearly a cycle.** In the
six-leaf control in `tree_machine_vectors`, two synchronized transitions
start at frame 2. Each leaf has a single marker at 0.125 s. With alternating
marker IDs the common set changes as children enter and leave. At frame
8→9, the 30 Hz update maps to the following deltas for leaf 2 (period 2 s
at unit speed). Each column changes only the marker IDs:

| Rates | Alternating IDs | One common ID |
|---|---:|---:|
| Changing | 1.92760515 s | 0.05260518 s |
| Unit | 1.93089175 s | 0.05589181 s |

These are inputs to the animation control, not displacements. The fixture
checks the four native values as well as the managed replay. Match markers
to physical contact phases before interpreting any reduction as better support.

The blender fixture runs the same scheduler with two to four clips and
externally supplied parameters or ordinary weights. The bound cases
provide resolved offsets and a prebuilt bindable cache. Initial copy
is explicit. During `58510`, `ACBFBC` copies the root inputs, then the
cached child descriptors (even inactive ones), after clip updates and
before `B01990`. This checks runtime copy order, not path resolution,
output bindings or the producers of the variable values. `B027F0` sets the
first child-state byte for membership and the second for a new ordinary
activation. `B021B0` checks the latter before mapping and seeking. Master
and keep-active slots bypass this entry seek. `60046` blends intervals
over the active children in file order. The previous parent supplies phase
when the common marker count is unchanged. The fixture checks frequency
and time on every row and calls `65237` with a 25 ms prediction offset.
It compares scheduling and playing entries; the pose kernel is checked
separately by the generator-output fixture.

`B266C0` preserves the first child's multiplicity, even when another
child contains the same ID only once. `B26A01` walks forward through
each child's records to the next requested ID. Equal times add a full
period; a different order can cross the seam more than once. `ADCA46`
uses the last occurrences of two distinct IDs, but a head, tail or
same-ID interval resolves the first occurrence. This can map a positive
frame step to zero. [Marker-order controls](native_marker_order.py)
cover 112 blender schedules (4,592 snapshots, 11,016 parent markers,
7,616 updates, 336 seeks) and 56 interrupted machine schedules (2,240
steps, 3,659 clip updates, 1,419 effect updates, 260 seeks), all exact.

For nested blenders `AF10B0` activates on descent and synchronizes on
return. When an entering group is itself sought, `ACDFE0` propagates
the target through the subtree in reverse active-record order. One leaf
can therefore be sought two or three times before its first draw. In
448 snapshots the maximum was two seeks per leaf and in 80 it was three.
Old records update child first, even if a parent subsequently retires
their entire branch. `65237` multiplies each movement contribution by
the local weight and world weight at each level, preserving file order.

`B0242C` enables subtraction only if the final descriptor is active,
normal, and joined by another active normal child. A zero-weight child
kept active still counts. `B02094` excludes the final descriptor from
automatic timing even if subtraction cannot run. A zero-frequency child
does not contribute to the duration sum (`B26D21`) or receive an entry
seek (`B021B7`). With no timing weight and at least two cyclic markers
or one non-cyclic marker, `B26B4F` produces a nonfinite clock. Replay
rejects this case.
No saved blender in the 1,922-node stock actor sample sets subtraction;
these cases use synthetic graphs run through the executable.

An independent group with a master copies that child's clock (`B02371`)
and maps only its step (`B01C79`). Without a master it publishes zero
frequency. Entry seeks skip zero-frequency children, but a seek already
descending through a subtree copies the parent's sync seconds unchanged
when either frequency is zero (`ACE14A`).

`AD0EA0` maps the step with the **previous** clocks. Each active clip
then copies its own speed just before update (`ACBFBC`). The default
control advances by this mapped step times the **new** rate. Newly
activated clips copy inputs at `AF130D` before `AE7B20`; outgoing clips
copy inputs again at `B2A21E` before `AE85B0`. A rate change can therefore
produce a large jump, even for an effectively weightless child.

`AE7CF3` passes `maxCycles=2` to `BF5CA0` (`BF5D09`). If local time plus
the scaled delta reaches two periods, `BF6257`–`BF6279` returns one wrap
and the far endpoint. `elapsed` still receives the full delta. The next
update can wrap again. The isolated control fixture sets the same limit
as native activation; leaving that field zero permits extra wraps.

For independent fades the graph fixture uses the engine's active list and
effect timers. A stub class registry identifies the children as ordinary
generators; the active-node lookup in `ACAF10` runs natively. The newest
destination advances first, even on a retirement step. With both events
enabled, a destination cue therefore reaches the machine before a simultaneous
source cue. The surviving direct clip resumes the aliased clock on the next step.

On fresh positive-rate activation the exact end folds to zero (`AEB524`).
This differs from reaching the endpoint during playback. `AEA660` sorts
resolved trigger times stably. Even when the machine aliases its only
child's clock (`AF3740`), the rebuild sets the child's sync bit (`AF1765`).
`GraphClock` reproduces the float phase round trip before the clip advances;
the machine itself still receives the original frame delta. A direct
`MotionPlayer` receives an already resolved step.

The synchronized graph cases execute real clip updates. On entry, `60046`
uses the source phase and `60047` seeks the destination. On later steps the
advanced **previous parent** supplies the phase for the new weighted intervals.
`58383` maps the frame step to the effect, then to each child. The effect's
age can therefore diverge from state time by enough to change retirement
by one frame. In the HBT timing control with a 1.1 s lead-in, the two events
cross at frame 17; using a stored 1.1 s start instead yields 17 and 89.
Both controls also run as synthetic Skyrim graphs.

`machine.clipUpdates` records each clip and its input delta before the playback
rate is applied. `machine.effectSteps` lists effect deltas oldest first. Both
include nodes retired during the step; `active` and `ages` are post-dispatch.
In an interruption the outer effect maps its step to its destination and the
entire previous effect. The previous effect then maps its own delta to its
children. An independent source effect has zero frequency (`B1BEAF`), so
the new synchronized effect skips its initial seek (`B1C200`, `B1BE90`).
After the source retires, a change in shared marker count restores the source
as phase donor (`B2686D`–`B268A4`). One 30 Hz control advances the destination
by 0.31798673 s on that step. With no markers the zero-frequency parent stays
inactive and passes the frame delta through.

At capacity `AF7408` → `AF7730` evicts the oldest effect before the new
one reads its source. `B1C300` tests zero age on **each** rebuild. This can
seek a surviving destination again before its first update. In the repeated
event control, changing capacity from three to two drops the independent
source and halves the middle clip's first delta from 1/30 s to 1/60 s.

When both states use the **same generator object**, the effect enumerates
one child, ignores its destination start fraction, copies the child's sync
record and retires on its first positive update. Explicit `Reset` reactivates
the clip before computing that record. `Blend` rewinds the control after
the child computed its sync time, so the first delta still uses the old
phase. Inspect `machine.destinationElapsed` and `destinationEchoes` for the
post-dispatch control. The pose echoes do not add movement entries.

When an independent fade returns to a **direct clip still fading out**,
the newest destination owns the one live control. Earlier effects consume
the same sampled pose. The movement visitor keeps only the first entry,
so its weights need not sum to one. `Reset` deactivates and reactivates
the control; `Blend` rewinds it with pose echoes. This covers unbound
direct clips, fixed independent effects and a zero return fraction.

An independent return to the same **wrapped looping clip** through a
selector or blender retains both its timer and control. Only the newest
occurrence updates the wrapper; both effects consume its output. The
durations can change independently. `wrappedReturns` compares 160 native
schedules, including 16 returns triggered by a clip cue in the second
pass. The checks cover 5,120 generated poses, 8,044 clocks and movement
entries, 7,489 timer updates, 3,225 gate deliveries and 144 seeks.
This path requires default re-entry, zero start fractions, an unbound
clip and a wrapper without generation callbacks or a shared modifier list.

After a global interruption through two distinct machine states, an
independent default return to the original looping clip can overlap
two fixed, possibly synchronized fades with both event streams enabled.
The clip is visited first, but the original effect remains its delta
parent (`+0x78`) until it retires.
`AE843B` toggles `+106` on an odd wrap even for ordinary loops. Inspect
`WrapParity` for the raw bit and `Returning` for mode 3 reversal.

Returning to a blender that is still fading out also uses one control
per clip. Under independent effects, `Default` tests the **root's**
cyclic bit. An independent blender without a master can restart cyclic
leaves with echoes, while a synchronized cyclic root keeps playing.
`Blend` preserves the wrapper timer and gate state. `Reset` reactivates
the subtree with current inputs and seeks the new synchronized membership.
Inspect `machine.controls`, including for nested machines.

With synchronized effects between looping blenders, a return from B to
the still active A seeks A through the newest edge. The earlier occurrence
uses the same generated pose. `syncReturns` exercises A → B → A and
A → B → A → B, including two events in the same pass, varying membership,
nested ladders and all three event masks. `ADAE70` and `C41730` supply
288 schedules, 6,336 generated frames, 17,910 clocks and movement entries,
18,558 clip deltas, 4,467 effect deltas and 3,705 seeks. This case uses
default re-entry, fixed durations and no state wrappers or machine arms.

Full graph scheduling, general global event routing, interrupting a shared effect
before its first update, synchronized returns to an active clip,
sparse tracks, controller response, scene IK and collision still
require separate verification.
