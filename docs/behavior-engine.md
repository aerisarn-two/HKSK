# The behaviour engine — what Skyrim's graphs are made of, and what we evaluate

    Status:   census CONFIRMED (taken from the 49 projects, not from a list)
              engine IN PROGRESS -- see §4 for what is implemented
    Source:   the 49 actor projects under meshes/actors, via HKSK.Behavior.ProjectWalk
    Oracle:   Havok Behavior 6.6 under Wine -- tools/gameview, reverse-hbt-6.6.md
    Census:   HKSK.Tests.NodeCensusTests

Reading a behaviour graph is solved: `ProjectWalk` crosses files and reaches every
object of all 49 projects. **Running** one is not, and everything the speed-data
work still cannot derive comes back to the same question — *given the variables,
which generator is actually active?* That is what this engine is for.

## 1. Steady-state selection and timed replay

`HKSK.Engine` answers a **selection** question. `ActiveGenerators.Evaluate`
creates variable tables and runs up to four passes to find a stable selection.
`Transitions.Settle` follows local and wildcard transitions using a set of raised
event names. By default, start and end triggers can be considered already raised
to get past an intro. This is useful for `SpeedDataGenerator`, but repeating this
query would restart the machines and lose event order and multiplicity.

[`HKSK.Simulation`](../tools/hksim/README.md) advances clocks and poses across
frames for directed changes, isolated saved machines and live blenders.
Both paths use the same blender weight functions.
Joining the two requires persistent machine state, an ordered event queue, timed
eligibility, interruption and activation rules. In particular `Transitions.Next`
uses inferred precedence, skips self-transitions and treats unknown conditions as
true. It is not a verified per-frame dispatcher.

So the engine is scoped in tiers, and the tiers are a scope decision rather than a
schedule:

| tier | what | why |
| --- | --- | --- |
| 1 | selection — variables, bindings, expressions, events, state machines, blends, selectors | answers the question |
| 2 | pose — clip sampling, blend maths, root motion | needed to *measure* speed rather than name a clip |
| 3 | ragdoll, foot IK, look-at, twist | scene feedback outside steady-state selection |

Tier 3 nodes still have to be **recognised and traversed** — a modifier list
containing a foot-IK modifier must not stop the walk — but their effects are not
modelled.

## 2. The census

86 classes appear across the 49 projects. By what they derive from:

    14  generator     32  modifier      1  transition effect
     2  condition      5  bindable     32  data

### Generators

| instances | projects | class |
| ---: | ---: | --- |
| 12258 | 49 | `hkbClipGenerator` |
| 4378 | 49 | `hkbStateMachine` |
| 2550 | 49 | `hkbBlenderGenerator` |
| 2311 | 49 | `hkbModifierGenerator` |
| 791 | 48 | `hkbManualSelectorGenerator` |
| 769 | 26 | `BSSynchronizedClipGenerator` |
| 249 | 8 | `BSiStateTaggingGenerator` |
| 203 | 30 | `BSCyclicBlendTransitionGenerator` |
| 201 | 6 | `BSBoneSwitchGenerator` |
| 125 | 49 | `hkbBehaviorGraph` |
| 123 | 13 | `hkbBehaviorReferenceGenerator` |
| 97 | 47 | `hkbPoseMatchingGenerator` |
| 3 | 3 | `BSOffsetAnimationGenerator` |
| 1 | 1 | `hkbReferencePoseGenerator` |

### Modifiers

| instances | projects | class | tier |
| ---: | ---: | --- | :-: |
| 745 | 49 | `BSIsActiveModifier` | 1 |
| 738 | 49 | `hkbModifierList` | 1 |
| 491 | 47 | `hkbEvaluateExpressionModifier` | 1 |
| 168 | 48 | `hkbEventDrivenModifier` | 1 |
| 132 | 19 | `BSEventEveryNEventsModifier` | 1 |
| 123 | 35 | `BSLookAtModifier` | 3 |
| 93 | 47 | `hkbPoweredRagdollControlsModifier` | 3 |
| 91 | 48 | `hkbKeyframeBonesModifier` | 3 |
| 71 | 10 | `BSEventOnDeactivateModifier` | 1 |
| 65 | 47 | `hkbTimerModifier` | 1 |
| 55 | 48 | `hkbRigidBodyRagdollControlsModifier` | 3 |
| 52 | 39 | `BSRagdollContactListenerModifier` | 3 |
| 46 | 46 | `hkbGetUpModifier` | 3 |
| 44 | 41 | `BSSpeedSamplerModifier` | 1 |
| 38 | 7 | `BSInterpValueModifier` | 1 |
| 37 | 18 | `hkbDampingModifier` | 1 |
| 33 | 5 | `BSDirectAtModifier` | 3 |
| 29 | 8 | `BSEventOnFalseToTrueModifier` | 1 |
| 28 | 19 | `BSModifyOnceModifier` | 1 |
| 26 | 23 | `hkbFootIkControlsModifier` | 3 |
| 24 | 9 | `hkbTwistModifier` | 3 |
| 9 | 3 | `hkbRotateCharacterModifier` | 3 |
| 5 | 3 | `hkbEventsFromRangeModifier` | 1 |
| 5 | 1 | `BSTweenerModifier` | 1 |
| 3 | 3 | `BSIStateManagerModifier` | 1 |
| 2 | 1 | `hkbFootIkModifier` | 3 |
| 1 | 1 | `BSGetTimeStepModifier` | 1 |
| 1 | 1 | `BSPassByTargetTriggerModifier` | 3 |
| 1 | 1 | `BSDecomposeVectorModifier` | 1 |
| 1 | 1 | `BSTimerModifier` | 1 |
| 1 | 1 | `BSLimbIKModifier` | 3 |
| 1 | 1 | `hkbTransformVectorModifier` | 1 |

### The rest

One transition effect, `hkbBlendingTransitionEffect` (1258 / 49). Two conditions,
`hkbExpressionCondition` (370 / 42) and `hkbStringCondition` (9 / 5). The
remaining 37 are data carried by the above — event properties, clip triggers,
state infos, transition infos, binding sets, bone weights, expression data.

**Half the Bethesda nodes are rare.** Eight `BS*` classes appear in a single
project, and the whole long tail below 40 instances is 17 classes. The five
classes above 2000 instances are 41,000 of the 74,000 executable nodes.

## 3. Where the semantics come from

Three sources, in descending order of trust, and each claim in §4 says which:

1. **Measured** against the 6.6 runtime through `tools/gameview` — the strongest,
   but only covers stock `hkb*` nodes, since 6.6 has no `BS*` classes at all.
2. **Read** from Havok's own headers. `ck-cmd/vendor/havok_2010_2_0/Source`
   carries Common, Animation and Physics — but **no Behavior module**, so it
   documents `hkArray`, the visual debugger and the animation containers, not the
   graph. The 6.6 binary's own reflection (`tools/gameview/hkreflect.py`) is the
   substitute, and it gives members, offsets, enums and defaults exactly.
3. **Inferred** from the shipped graphs — what a field can be, given every value
   the 49 projects put in it. Weakest, and always marked.

## 4. Implemented

`HKSK.Engine`. Tier 1, selection only: given a project and its variables, which
generators the graph is evaluating at rest.

| class | how it selects | source |
| --- | --- | --- |
| `hkbBehaviorGraph` | its `rootGenerator` | reflection |
| `hkbStateMachine` | the state whose id is named — §4.1 | **measured** |
| `hkbBlenderGenerator` | every child whose weight, bound or stored, is above zero | reflection |
| `hkbPoseMatchingGenerator` | steady-state blender approximation; [temporal matching](../tools/hksim/README.md#pose-matching) with simple and chain skeleton mapping and explicit ragdoll inputs | 59575–77, 59582–83, 64072, 64087, 64104, 64123, 64132, 64164–69 |
| `hkbModifierGenerator` | passes through to its generator | reflection |
| `hkbManualSelectorGenerator` | signed byte `selectedGeneratorIndex`, then clamp to the slot range | **measured** |
| `BSiStateTaggingGenerator` | its default generator | reflection |
| `BSCyclicBlendTransitionGenerator` | its blender | reflection |
| `BSBoneSwitchGenerator` | its default plus every bone-data child | reflection |
| `hkbBehaviorReferenceGenerator` | the named file's graph, resolved as `ProjectVisitor` resolves it | measured |
| `hkbClipGenerator`, `BSSynchronizedClipGenerator`, `BSOffsetAnimationGenerator`, `hkbReferencePoseGenerator` | leaves: they sample, they do not select | census |

Supporting: `hkbVariableBindingSet` for the members that select,
`hkbBehaviorGraphData` / `StringData` / `VariableValueSet` / `VariableInfo` for the
variable table.

`ManualSelection.Read` returns both the copied member and the current slot.
The BOOL conversion tests the entire graph word; integers use the low byte;
REAL truncates to a signed integer before narrowing. AE 59555 clamps the
signed result. For example, 127 picks the last arm of a four-slot selector,
but 128 picks the first. The [live player](../tools/hksim/README.md#manual-selectors)
also retains arm identity: AE 59546 requests a rebuild only if the new
slot points to a different generator. Slots are not separate clip clocks.

Held by `ActiveGeneratorTests`: all 49 projects resolve, **no state machine
anywhere fails to pick a state**, and every project selects down to at least one
clip.

### 4.1 Modifiers, expressions and character properties

`hkbEvaluateExpressionModifier` and the expression language are implemented, with
`hkbModifierList` and `BSIStateManagerModifier`. The grammar is taken from the
**261 distinct expressions the game ships** (`ExpressionCensus`): two forms,
`variable = expression` and `Event if condition` -- the condition's parentheses
are optional -- seven functions (`cond`, `fabs`, `clamp`, `max`, `min`, `sind`,
`cos`) and the usual operators. All 261 parse (`TheWholeCorpusParses`).

**Measured against Havok 6.6.** Every operator and function in that sample which 6.6 compiles has
been swept through `hkmeasure states` and compared with the engine, ten
expressions over six values each. Two results are worth carrying:

| | |
| --- | --- |
| `clamp(Speed, 50, 150)` | the value first, then its bounds |
| `sind(40)` = 0.64, `cos(40)` = −0.67 | **`sind` is degrees and `cos` is radians** |

The trigonometric pair disagreeing with each other is Havok's, not a mistake in
the reading: `sind(200)` is −0.34, which is sine of 200 degrees, while `cos(120)`
is 0.81, which is cosine of 120 radians. The engine had them that way round from
the names, and now it is measured.

Three things about it:

- **`m_assignmentVariableIndex` is -1 on all 691 expressions.** The runtime
  resolves the name at activation and the file carries nothing, so the evaluator
  resolves names itself.
- **A variable name may begin with digits.** `1stPRot` is real; a leading run of
  digits is a name when a letter follows and a number when it does not.
- **`cond` is Bethesda's, and 6.6 compiles nothing for it.** That is measured
  rather than inferred: `hkmeasure states` with
  `sel = cond((Speed < 100), 0, 1)` and `iState = iState_Base + sel` compiles
  **three tokens in total**, and reading the RPN back gives only `iState_Base`,
  `sel`, `OP_ADD`. The first expression contributes none, never assigns `sel`, and
  the sweep reads 20 at every speed. Skyrim instead emits six tokens for the
  first right-hand side, ending in opcode 43. **Both arms are evaluated**
  before selection. This matters for variable resolution and random draws.

#### Skyrim expression semantics

The [native fixture](../tools/hksim/native_expression.py) runs Skyrim's
condition initializer, compiler and stack evaluator. It exercises all 43
nonzero operator IDs. There are several differences from C#:

- **Parenthesize comparisons.** `a > b && c` means `a > (b && c)`.
  `&&` and `||` share one level and associate left to right, as do
  `== != < <= > >=` on the next lower level. Neither logical operator
  short-circuits. Arithmetic has the usual higher precedence.
- `%` truncates both operands to signed 32-bit integers before taking the
  remainder. `TryEvaluate` rejects an integer divide fault. `/` is float
  division, including infinities and NaNs. `Expression.IsTrue` follows
  `hkbExpressionCondition`: nonzero, ordered values are true. Unordered
  comparisons return true for `==` and false for `!=` (`UCOMISS`).
- A BOOL read normalizes the entire word. INT8 and INT16 sign-extend the
  low byte or halfword. INT32 converts to float and REAL keeps its bits.
- `atan2` and `atan2d` use Skyrim's cubic approximation, not the CRT.
  `lerp` extrapolates; `clerp` takes a cyclic interval as its last two
  arguments. `rand01()` and `randRange(lo,hi)` advance the same word.
  Set `variables.Space.RandomState` explicitly for these calls. A missing
  seed makes evaluation fail; the simulator cannot infer the game's seed.

#### Expression modifiers during playback

`MachinePlayer` runs a state-local `hkbEvaluateExpressionModifier` in graph
update order, after the child clip. `59688` resolves variable and event
targets from text. `59686` evaluates each statement against the preceding
writes. `59696` converts to the destination type: BOOL uses ordered nonzero,
signed integers truncate and narrow **before** applying the graph's optional
limits, and REAL uses float bounds. A stored INT8 thus gets 2 from 258,
even with bounds −3 and 5. This conversion is specific to assignments.

Event statements test `value > 0`. For example, −0.25 is a true transition
guard and writes true to a BOOL, but `Mark if value` does not send `Mark`.
The [trace and native comparison](../tools/hksim/README.md#state-local-modifiers)
cover all four event modes. Each activation gets fresh `raisedEvent` and
`wasTrueInPreviousFrame` bits. An outgoing branch can still write variables
when its event delivery is suppressed.

In the steady-state query, modifiers run on the way down, before the generator they sit above, and the walk
iterates to a fixed point because what a modifier writes decides what the machines
below it select.

**Which id is named** depends on `m_startStateMode`: the machine takes
`m_startStateId` unless the mode is `START_STATE_MODE_SYNC`, and only then is
`m_syncVariableIndex` consulted. That guard decides where two creatures rest --
the riekling's combat machine is in sync mode on a variable that starts at its
equip state, and the benthic lurker's locomotion machines are in it on `iState`,
which is what lets their keys be read off their state ids.

**Measured** (`tools/gameview/syncmodetest.py`): one machine, two states,
`startStateId` naming the first and the sync variable naming the second.

| `startStateMode` | runtime rests in |
| --- | --- |
| `START_STATE_MODE_DEFAULT` | state 0 — the variable ignored |
| `START_STATE_MODE_SYNC` | state 1 — the variable wins |

The variable has to be declared `VARIABLE_TYPE_INT32`, since a state id read out
of a float's bits lands nowhere.

### 4.2 How one file serves ten creatures

Ten quadrupeds load `quadrupedbehavior.hkx`, whose root modifier list holds a
modifier list per creature -- Bear, Canine, Cow, Deer, Goat, Horker, Mammoth,
SabreCat, Skeever -- **every one of them stored as enabled**. What picks one is a
binding on `enable` of type `BINDING_TYPE_CHARACTER_PROPERTY`, and the properties
are named `IsBear`, `IsDeer`, `IsSkeever` and so on.

**Character properties are not in the behaviour graph.** They live in the
character file's `hkbCharacterData`, which visiting the graph never reaches, so
the engine loads it separately. Read the field instead of the binding and all
nine creatures' modifiers run: the deer came out with the skeever's `iState`.

Values are shared by name across a character's files while indices stay per file,
and the same holds for property indices. `iState_DeerDefault` is 20 in the deer's
own file and 10 in the shared one, and it is the deer's that the speed tables are
numbered by.

For temporal playback, pass `properties: Properties.Of(characterData)`
to `MachinePlayer`. The Skyrim adapter does this when it opens a machine.
`enable` accepts a character BOOL on a modifier list or a supported leaf.
Foot control gains also accept REAL properties.
The graph supplies the property **name and type**, the character supplies
the value. For example, `IsDeer` moves from graph slot 5 to character
slot 6; `IsCow` moves from 3 to 16. An unresolved property is an error.
See the [isolated native checks](../tools/hksim/native_properties.py).

Held by `TheDeersStateFollowsItsSpeed`: the deer's `iState` is **20 at rest and 21
at speed 300**, through `iMovementSpeed = cond((Speed < 100), 0, 1)` and
`iState = iState_DeerDefault + iMovementSpeed`.

### 4.3 Events, transitions and the two blend kinds

Events are raised by name and the graph is read where it settles. Ids are per
file like everything else, so what is shared between files is the name.

For **steady-state queries** `Transitions.Settle` follows transitions from
the start state while a raised event keeps
taking it somewhere new: its own state's transitions first, then the machine's
wildcards, higher `m_priority` first within each. Two flags from the runtime's
own `TransitionFlags` matter and are honoured -- `FLAG_DISABLED` (32) and
`FLAG_DISABLE_CONDITION` (256). `hkbExpressionCondition` is read as a boolean;
`hkbStringCondition` is a separate dispatch. On 1.7.104 `B01210` checks
the callback pointer at `+3260B50`. The image initializes it to null and
the only direct code reference found is this read. With no callback,
`B0121C` returns the byte at `+20C25AE` (true), even for `"0"`, without
reading the text. An installed callback would instead receive the string
with its pointer tag removed; that extension is not simulated.

An invalid `hkbExpressionCondition` can have a different result. `B00F90`
produces an empty token array for a comma outside function arguments,
including the Troll's malformed stagger comparison. `B00F20` returns
false for the whole guard. The temporal player distinguishes this verified
rejection from unfamiliar syntax, which still raises an unsupported error.
See [condition_vectors](../tools/hksim/native_machine.py) for priority
fallback, disabled conditions and local wildcards.

For **temporal queries** use `MachineRuntime(machine, variables)`. Keep the
instance and the graph-local `Variables` table. `Dispatch(id)` consumes one
event, including repeats. `Update(dt)` advances the independent effects and
the machine. Both return the transition **started** by that call or null.
Drain `TryDequeue(out id)` after construction and after each call. The caller
chooses when to deliver those notifications to the graph.

For a machine with `hkbBehaviorReferenceGenerator` states, construct
`BehaviorLinks(rootGraph, resolveFile)` and pass `links.Words`, `links.EventId`
and `links: links` to `MachinePlayer`. Use event **names** for `MotionClip`
cues and sync points. Resolve annotations and flags in `links.Owner(clip)`.
The replay keeps root IDs and appends names from referenced graphs. These
are replay IDs, not an assertion about the game's symbol allocation order.

`AE7110` enumerates the linked graph, `ACC490` its root. Both nodes map
the incoming step through the published clock, even when the reference
is a blender child. Keep both float32 conversions: the linked arm test
observes a step of 0.06250000745 from an input of 0.0625. The enclosing
descriptor still binds in the parent's namespace. `AF11EA` changes
the owning graph, stored at active record `+60` by `AF15BA`. `ACFD34` reads
its event map (`+B8`), looking up `globalId + 1` at `ACFD55`. A miss skips
only that record. A cascading exit during a fade and retirement on a cut
both use the exiting machine's map (`AF41C9`). The `ACE720` fixture must
identify `hkbBehaviorGraph` as well as `hkbStateMachine`: otherwise the
child descriptor incorrectly inherits the parent's graph. For
REAL input copies `AFF525` reads both variable maps (`+C8`): `B1ECD2`
maps local to shared, then `B1ED14` maps the symbol to the root word.
Reference and graph nodes each add an aliased clock traversal before
the child machine. They can change the low bits of mapped seconds.

On activation, `AE7EA5` translates character annotation IDs into the
owning file's table. Authored triggers are already local. The activation
uses local event flags, and publishing a cue maps back into the common
namespace. A saved goat call exercises this round trip through two
different tables (`SoundPlay.NPCGoatbleat`: 211 → 41 → 211).

`BE54F0` looks up the complete annotation first. On a hit `BE5762`
stores a null payload. On a miss `BE5835` calls `B2B5E0`, which uses
`AAD7A0` to find the **first** period. A missing or trailing separator
fails. The prefix must resolve; `BE58F9` then installs a fresh
`hkbStringEventPayload` with the remaining text. Running `B2B5E0` on
1.7.104 confirms `A.B.C` → `A` + `B.C` and `A.` → no split. In the
stock bear's Attack2, the missing full name `SoundPlay.NPCBearAttackA`
falls back to `SoundPlay` (child ID 29, root 26), while the exact
`SoundPlay.NPCBearAttackB` reaches only the child (ID 304). The event
stream verifies those deliveries, not the payload text or audio playback.

The distinction matters on Skyrim SE 1.7.104:

* Event gates change **before** selection, even while interruption is
  blocked. Exit wins over simultaneous entry. A trigger gate controls
  eligibility; a closed initiate gate can leave an eligible edge pending.
  Opening it allows the next update to start the first ready pending edge.
  Re-sending the same edge does not move it ahead of that update.
* Within each list signed priority wins, then readiness, then file order.
  Equal-priority waiting candidates survive together. Between the two lists
  readiness wins **before** priority; otherwise the local list wins ties.
  A local self-edge can restart a state. A wildcard requires flag 2048 and
  needs flag 512 for self-entry.
* A lower priority cannot interrupt the current winner. Flags 4 and 8
  separately lock playing and waiting transitions. The sync variable is
  written at initiation, even when flag 16 defers state entry until retirement.
  Exit and entry notifications retain array order. The change event is
  coalesced per update and also fires on retirement.
* A forced nested entry precedes random start mode 2 (`AF8D30`). Otherwise
  draw among enabled states in file order. A random transition event uses
  `AF5610` instead of ordinary priority ranking: append eligible local edges,
  then local wildcards, retaining duplicate targets. Flag 128 excludes an
  implicit match, not an explicit event match. The selected edge still has
  to interrupt the incumbent and can wait for an initiate gate.
* `AF9070` weights each candidate by its destination's `m_probability`.
  Sum in float32, multiply each weight by the rounded reciprocal, and take
  the first cumulative value **at least** the draw, falling back to the last.
  Zero total selects the first. One candidate still advances the shared
  `VariableSpace.RandomState`; an empty transition list consumes no draw.
  [The differential](../tools/hksim/native_random.py) isolates 200 saved
  random start tables and 32 random event tables (201 machines in all).
  It substitutes child generators and cuts, testing selection separately
  from playback, including machines with other self-transition policies.

`AFFBEC` resolves the machine's `startStateId` as an input and `isActive`
(BOOL) and `currentStateId` (INT32) as outputs. `AF133C`, `ACC04E` and
`B2A240` publish after activation, update and deactivation respectively.
An event can change the current state without publishing the output yet.
The [nested probe](../tools/hksim/native_nested.py) checks 13,140 ordered
writes over 4,410 steps in 210 schedules, including repeated values,
reversed binding order, fades, cuts and second-pass clip events. Machine
self modes 0–2 agree on these ordinary paths. `AF7C0F` checks the re-entry
request set by `AF3790` before consulting the mode; reuse of a still-active
machine generator remains outside replay.

The [native fixture](../tools/hksim/native_machine.py) runs a flat machine
with explicit child-first steps. Fixed-time gates are rejected: activation
at `AF24E4` diagnoses them as unsupported by Bethesda. Global routing
(dual local/global flags still allow local dispatch), nested state IDs,
abut, listeners, payloads, live machine re-entry and next/previous-number
events, synchronized effects and effect bindings other than REAL `duration` are outside this
path. It requires resolvable expression conditions without assignments or
event statements. The native machine tests call `hkbExpressionCondition`
on streams compiled by the game, including reads of the current sync word.

For synchronized cyclic clip transitions use
[`MachinePlayer`](../tools/hksim/README.md#machine-event-replay).
It passes the graph's resolved effect delta to the machine separately from
the frame delta. Inspect `ActiveAges` in the same order as `ActiveTargets`.
`ActiveDurations` reports the latest copied duration for each live effect.
`AF130D` copies the bound value before `B1B750` initializes the countdown.
On update, `B1C0DA` subtracts the mapped delta from the **previous** remaining
time. `B1BA56` checks for completion before `B1C1E9` republishes the new
duration minus age. Shortening an effect below its current age can leave
both controls active for one extra update. During that interval a positive
shortened duration gives full destination weight, while a zero total gives
zero destination weight (`B29D21`). Extending an already expired countdown
does not revive it. The saved template is never edited.

`ActiveRemaining` is the published countdown. For end mode 1, `B1C1AD`
uses the clock tail `1 / frequency − local`; mode 2 (`B1C172`) takes
the smaller of this and `duration − age`. Both use zero for an inactive
clock. Independent effects use the source's record (`B1BFAB` → `B1C330`).
Synchronized effects use their **own newly blended clock**, so measuring
the outgoing animation's remaining seconds gives a different result.
These modes require `MachinePlayer` and distinct direct controls for
clip-to-clip fades. The saved 1HM attack release uses mode 2.

`MachinePlayer` also accepts a graph REAL `toGeneratorStartTimeFraction`
in [0,1], alone or alongside `duration` in either order. The copied value
can change on every update (`ActiveStartFractions`); the independent seek
only runs at age zero (`B1C300`). Two events before the first update can
seek the same destination twice. `B1BF8D` multiplies its **published period**
by the fraction and calls `ACDFE0`; a zero fraction or inactive destination
clock skips the seek. Flag 2 takes the synchronization path instead. The
stock `weapChangeTransition` uses both bindings, but its destination crosses
an `hkbBehaviorReferenceGenerator`. The fraction tests use native synthetic
graphs with local destinations.

`B1C26E` and `B1C2CA` test **both** published frequencies every time a
synchronized effect rebuilds. If a nested destination now aliases an
independent effect, its clock goes inactive and `B1BE90` clears the
parent clock as well. The next update passes raw seconds through both
levels. This differs from a blender omitting one inactive timing input.

States can also own disjoint blender trees with independent or synchronized
transitions. In the latter case the effect maps its seek to the destination
tree clock, then through the active descendants. `MachineFrame.Seeks`
retains the order, including repeated seeks through an age-zero effect.
`MachinePlayer.ActiveClocks` follows the active-record order (destination
first, file order within each tree). `PoseFrame.Clocks` instead follows
pose composition from source to destination.

For a cut without a live effect, `AF10B0` can retain the entire tree
when two wrappers reference the same saved root. The prior dispatch
has already switched the live matcher's mode. Replacing it with a new
matcher would lose that event. A first-pass cut refreshes synchronization
before the clip update. A timer-triggered second-pass cut changes generation
immediately but the clip advances on the next step. See the [two-state
recovery control](../tools/hksim/README.md#pose-matching).

`MachinePlayer` also schedules [nested machines](../tools/hksim/README.md#nested-machines)
with direct clips, blender/selector trees and independent or synchronized
transitions. `Nested` shows the live
child, including a fading source. The child receives an event before
the parent checks flag 4096 against the child's **new** state ID.
Flag 8192 on entry selects `m_toNestedStateId` for that activation only.
This also works through a behavior reference, including a modifier
generator around the reference. `ACE720` finds the referenced root,
`AF7339` stores the index in its state array, and `AF8D6A` consumes it
once. The parent wrapper's alarm is in the caller's event namespace.
`linked_entries` verifies 160 forced entries and 5,218 ordered deliveries
in 2,240 steps, including source guards, fractional seeks and sync.

**Global wildcards.** `ACE720` builds the descriptor table and `ACE8E0`
assigns node IDs and builds its machine lookup at +50h. `AD08ED` maps
the owner's event ID. `AD0999` replaces a winner for the same machine
and event only at strictly higher priority. `ACFE04` tests whether a
local transition consumed the event before running `ACFE90`. `ACFF43`
skips active owners; their local dispatch requires flag 0800h.
`AD022D` stores the dormant target's state index, and `AD0362` asks the
live parent to enter the state containing it. `AF4A70` can substitute a
parent effect by destination regardless of the parent edge's event, but
only at strictly higher priority. The forced entry survives substitution.

`global_vectors` and `global_links` compare 160 schedules, 5,024 steps,
10,331 ordered deliveries and 160 consumed indices. Coverage includes
reordered and child-only event symbols, wrapped references, duplicate
priorities, cuts, fades, synchronized clocks and local consumption. The
player registers direct child machines of the replay root. Deeper dormant
chains, competing owners, conditions and bound global effects remain open.
Follow `Nested.Child` to inspect a grandchild and `Nested.Sibling` for
an older branch of the same parent. `ACE720` builds a separate child
descriptor for each parent state. During a fade both machines may
transition on the same event, destination first. The parent tests only
its current child's ID. All branches share one FIFO and one
rebuild per event. Entry runs outside in. On a cut the removed machines
exit inside out during deactivation; on a fade the current descendants
exit outside in before the destination's entry. A fading descendant
can enter another state and owe a new exit at retirement.
In an independent parametric blender, a machine in the first slot can
have a pending entry index without an active record. `AF7339` stores the
index when the parent selects the state. `AF8D6A` consumes it on the
first activation of the arm, even if the blender has already run for
several updates. `NestedLifetime.EntryIndex` reports this consumption.
`AD03A0` still resolves that target through two independent first-arm
descriptors and a modifier wrapper. Both blenders pass through the
incoming delta. The timer keeps this delta, but the wrapper maps the
machine's step using the previously published child clock.
During a fade, both state trees may own machine arms. If a child
effect completes as its entire arm loses weight, retirement follows the
old active list, destination before source. If instead the arm vanishes
mid-effect, `AF2974` calls `AF7730` and `AF7A0B` sets `machine+100h`.
An in-place machine retains this byte across reactivation: `AF27E5`
checks it on the next update and `AF28E5` clears it. The clone path
`AF3220` → `AF1B10` zeroes it at `AF1C20`.

Two fixed, simultaneous machine children have separate descriptors
and active records. `ACE720` builds a **single** lookup slot per parent
state: with descriptors 1 and 2 below the same state it contains 2.
This determines nested entry and the early exit during a fade. Machine
1 remains entered until retirement. `58510` still updates and dispatches
to both machines in descriptor order. The synchronization master and
world weights are independent of this lookup. `parallel_arms` exercises
master 0 with world weights 0 and 1, including simultaneous transitions,
suppression during parent effects and `65198` generation with bone masks.

`Weap_UnequipBlend` also illustrates a shared machine. Its second
machine can reach the first through `Default_RotateModifier`. In the
equivalent `parallel_arms(shared=True)` fixture the upper machine has
one record, two parents (`+0x6C`) and one delta source (`+0x78`).
With flags 1 and master 0 this source is the blender; with flags 0
and no master it is the second path's modifier generator. The wrapper
still updates its own angle in both cases. `65198` rotates the private
world track, and the two masks consume the same underlying pose.
Cutting the lower machine to a separate clip retires only that path.

With two machines under a manual selector, `ACE720` still records the
second descriptor for the parent state. `AF7339` can set its entry index
while the first is playing. `AF8D6A` consumes that index when the second
machine first enters. `B03500` runs after the old machine updates. On
a switch, `58510` publishes the new machine's activation words before
the old machine's deactivation words. Its new pose is visible immediately,
but its first update belongs to the next step.
Several `hkbModifierGenerator` nodes can wrap the child machine and each
of its state clips. Their output remains live until the branch retires.
A timer on a clip inside that child runs
on the inner wrapper's delta and can trigger a transition at either level.
Parent event suppression also applies to the child's cues and alarms.
The child composes its drive tracks before the parent's modifier runs.
The parent resets the on-fractions of the tracks it writes to one while
retaining any partial fractions on the other tracks.
When the parent seeks a child effect, both input clocks can change on
the way back up: a selector aliases its active arm's clock. Use the
published result even if the request and actual seek differ by only one
float step. Refresh surviving trees on a parent rebuild before computing
the next mapped delta.

`BSOffsetAnimationGenerator` has two saved inputs but just one active
child. `BB4A30` marks the default edge synchronized and `BB4D60` copies
its clock. `BB5530` omits the offset clip during active traversal.
`BB48A0` and `BB4B70` call `BB4E00` to sample an already resident additive
binding. Divide the raw input by `(end - start)` and clamp to [0,1];
do **not** subtract `start`. With `n` keys, the sampling range starts at
`duration * (1 / (n - 1))`. A changed fraction updates the stored
percentage, but `BB5004` keeps the whole previous sample until the lower
key index changes. `BB5200` drops near-identity offsets using the
componentwise 0.001 test at `AA8470`, including quaternion sign.
`BBD9D0` precomposes offsets only onto valid local bones. Both root
tracks, validity and the underlying machine's control remain independent
of this adjustment. Streaming requests and retries for unloaded assets
are outside this resident-binding path.

Direct state clips and blender leaves use the same REAL binding reader.
`AD0EA0` maps the incoming step using the last published clock before
`ADBA30` copies `playbackSpeed` and `startTime`. The new speed affects
this update; the new start affects subsequent synchronization, not the
live local time. Each layer owns its copied values.

Mode 2 uses a different time source. `AEB484` initializes local time from
`userControlledTimeFraction` without folding the last key back to zero.
`AE82FD` clamps subsequent inputs. `AEA1E8` multiplies the previous and
current fractions by the trimmed duration and adds the crop head to each.
`AE91FA` seeks the local pose at +F0 but preserves the previous fraction
at +F8, elapsed time at +F4 and completion at +104. A synchronized entry
therefore cannot by itself create a scrub event. `AE9F35`
orders the two endpoints before testing regular triggers; `AE8441` skips
the acyclic clock and `AE8539` saves the new fraction. Reverse scrubbing
therefore traverses the same cues in the same order as forward scrubbing,
but the extracted reference delta remains directional.

Mode 3 uses the same synchronized entry path. `AE914E` clears the
return bit; `AE91CB` sets it when a round-trip seek reflects into the
second leg. The published period is doubled at `AE8E80` unless flag 2
is set. These synchronized mode fixtures are synthetic: the actor scan
found 54 controlled clips (50 direct blender slots, none synchronized
or under an explicit master) and no ping-pong clips.

### Repeated synchronization markers

`B264A0` counts each shared ID once per child but writes every occurrence
from the first child at `B266DB`. `B269B3` starts each child's cursor at
the first occurrence of the last shared ID. For multiple shared records,
`B26A01` advances before testing each requested ID, wrapping as needed.
`B26A35` treats equal timestamps as a whole period. This also handles
different cyclic orders. `ADC8D0` decodes distinct left/right IDs using
their last occurrences, and uses the first match for a single endpoint
or identical IDs. Preserve zero mapped deltas through `AE8210`.

The stock Riekling `Blend_MT_Right` publishes `SyncLeft`, `SyncRight`,
`SyncRight` from its walking clips. Deduplicating those markers changes
the parent period, every downstream seek and eventually event delivery.
See [the reproducible schedule](../tools/hksim/cases/riekling-right.json).

`hkbModifierGenerator` can also wrap a leaf or group below a blender
descriptor. During `AD0EA0`, map the blender step to the outermost
wrapper, then through each intervening clock. During `ACBF23`, run the
child and its wrappers before the next arm. Buffering every cue until
the end of the blender update puts timer alarms in the wrong FIFO slots.
Defer the membership rebuild until both sides of the effect have read
their parameters. A new arm's activation can publish a zero damping
output; allowing that write to reach a sibling's update too early
changes its active set. At generation, traverse surviving arms child
first. Apply pose and world modifiers before each parent consumes
its input, including a completely masked arm. Only the resulting
output is cached; a second snapshot never runs the job again.

Generator identity applies to the **active** graph. A dormant descriptor
in a fading tree may name a subtree also referenced by the destination.
Validate the new leaves when membership changes, including those still
owned by the previous update's active list. A newly active shared leaf
after a gap gets a fresh control. Independent paths in sibling state
trees can also share a live clip. `AF14A9` looks up the generator and
`AF151C` increments its parent count. The first path determines update
order and movement visitor weights. Both parents consume the pose.
`AF1732` writes suppression on each visit; `AF177E` sets the first
delta parent, but a synchronized edge from a wrapper replaces it at
`AF175D`. `AD0FA4` reads that index, not the last parent at `+0x7C`.
Consequently all paths must map their steps before the first update.
The control survives cuts, changes of contributing parent and same-step
handoffs. `ActiveClocks` enumerates records; `Pose.Clocks` reports
contributions and can show the same clock through two weighted paths.

If the repeated pointer identifies a whole blender under independent
parents, `AF14B1` skips the second descent. The children may synchronize
inside that blender. Preserve their published clocks, gate state and timer
history when the first contributing parent changes. Each active modifier
updates and generates once. Both parents apply their own weights and
bone masks to the result. Retire a wrapper only after resolving the
surviving branches, even if its previous parent disappears first.

When an independent effect returns to a still-live blender, the old
and new layers also share its state wrapper. `AF1732` stores the edge
flags after descending, so the outermost effect wins at that root.
The first path still owns the movement visitor entry. For `Default`,
`B00296` reads the destination sync record's cyclic byte, not the
individual clip modes. A zero-frequency independent root selects
`Blend`; a cyclic synchronized root selects `Continue`. `ACE230`
walks the reachable records backwards and calls generator slot 27.
`AE9230` rewinds ordinary controls with an echo and skips mode 2.
`B02500` sets the blender's `+0x9C` flag. The published phase maps
one last update before `B02103` consumes the flag and `B26820` uses
the first contributing child as phase donor. `Reset` takes the earlier
`B1B81D` enumeration path, including new bindings, activation and seeks.

For a state with one or more modifier generators around its clip or blender,
`MachineFrame.Timers` reports the wrapper delta, elapsed seconds, reset
input, alarm ID and event suppression. A timer receives the wrapper step
before the child generator's additional phase mapping. Its alarm joins the
queue after that child's cues, before the next branch updates.
`MachinePlayer.InitialWrites` and `MachineFrame.Writes` report ordered
`BSIsActiveModifier` BOOL outputs. An outgoing branch writes again on
deactivation, even when the new branch writes to the same word. The
[native comparison](../tools/hksim/README.md#state-local-modifiers)
includes this one-step conflict and a same-step consumer.
Identity matters: two direct wrappers pointing at the **same** fixed-enabled
`BSIsActiveModifier` share a record. The first parent activates it, the first
update visit publishes once, and only the last departure publishes the
inverse. `BB86A3` sets bit 2 on a clone, leaving update enabled. The native
fixture checks both in-place and cloned graphs, including interrupted fades.
An `hkbEventDrivenModifier` can gate a modifier or a list. A fixed list
can include sibling gates with BOOL inputs. `B09AC0` restores the default bit
on entry; `B09B60` changes it on receipt of the matching event.
`B09AEA` and `B09AF0` require both the active bit and `enable` for
active enumeration. An unbound disabled gate receives no events and
never exposes its child, even if `activeByDefault` is set.
Each gate sees its active children's handlers first. The rebuild adds
new active records before retiring outgoing records, so two gates can
exchange control on a single event. Generation follows list order.
`MachineFrame.ModifierEvents` shows which branches received each event
and whether it changed membership. Gate changes trigger an active-list
rebuild between events, including repeated events in the same pass.

For an unbound list `B13760` marks the original as type 3 and retains
it. The bound gates clone separately. `B08A90` clones each expression
modifier: `B0808D` copies the compiled program pointer and `B080CC` copies
the statement array. `AF14A9` looks up each saved child; `AF151C`
increments its existing record's parent count. Two open gates pointing
at one assignment therefore execute it **once**. A replacement wrapper
pointing at the same list keeps its live gates. In a fade the first
visit determines update order, while `AF1732` leaves the suppression
bit from the last path. Suppression blocks delivery but not assignment.
This replay handles fixed assignment lists on direct state wrappers in
one effect stack. It excludes shared expressions that raise events.

For an idle cycle, `BSEventEveryNEventsModifier` counts matching events,
not frames. `MachinePlayer.InitialSignals` gives the initial period;
`MachineFrame.Signals` records matching inputs, counts and emitted IDs.
For example, with `variables.Space.RandomState = 0` and a randomized
period of 1–3, the first period is 3 and the next is 1. Three matching
events in one FIFO pass trigger a send in that pass. The new event waits
for the next drain, just like a state notification. Randomized counters
and expression calls share one RNG word.

`BSEventOnDeactivateModifier` sends when the modifier actually leaves,
which can be later than the state change during a fade. On the retirement
step the machine's transition-change notification comes first. Closing
an outer event gate can also deactivate the modifier without leaving the
state. These two event modifiers currently require fixed enable, no
bindings and payload-free events.

`BSEventOnFalseToTrueModifier` sends in slot order on a rising edge of
`bEnableEventN && bVariableToTestN`. Each slot keeps its own history,
even if two slots send the same ID. `MachineFrame.Edges` records both
the requested event and whether the branch suppressed it. Disabling a
slot updates its history to false. Disabling the whole leaf skips its
update and preserves history. Closing and reopening a surrounding gate
replaces the runtime clone, so a held casting input can fire again.

For a leaf with `enable` bound to a graph BOOL, distinguish the graph
word, the modifier's last input copy and the active record's lifecycle
bit. `MachinePlayer.InitialEnables` and `MachineFrame.Enables` show
the copies and actual calls. A FIFO event uses the cached flag. The
next update reads the word again immediately before that leaf. An
expression can therefore disable a later leaf in the same update;
writing its own flag does not interrupt the current statement array.
Reactivation resets the timer or expression history without a clip seek.

For a bound `hkbModifierList` or `hkbEventDrivenModifier`, the runtime
clone already has its update-skip bit set. Enter a state with `enable`
false, then change the word to true: the list stays disabled. Re-enter
with the word true and its children run immediately. A gate still handles
events using its cached enable flag. To poll a BOOL each step, bind it
to a timer or expression modifier instead.

`MachinePlayer` defaults to this clone path. `cloneModifiers: false` is
for an in-place graph without clone maps. There, `userData` bit 0 can
start clear. The first enabled default update sets it, and the player
retains it across re-entry without modifying the saved nodes.

**Damping runs during pose generation.** The `hkbDampingModifier`
clone also skips update, but `AEEF80` copies inputs again at generation.
`B07130` clears the output and both error terms on activation. Each
current-pose call then applies AE 60055 in float32:

```text
error = rawValue - dampedValue
sum = error + sum
dampedValue = sum*kI + error*kP + (error - previous)*kD + dampedValue
previous = error
```

There is no time multiplier or clamp. With gains `(0.2, 0.015, −0.1)`
and constant input 45, calls 1 and 10 return 5.175 and 51.434925.
Doubling the generation rate halves the time to the same overshoot.
`MachinePlayer.Step` runs one current-pose pass after the second event
drain unless `generateModifiers: false` is specified. `Snapshot()` and
the movement visitor never advance the filter. During a fade the
destination writes first, then the still-active source. `DampingWrites`
preserves both results even when the bindings target the same word.

The vector channel has its own output, sum and previous error. It can run
alongside the scalar channel with the same gains. `B27820`–`B27885` operate
on all four lanes, including W. The grouping differs from scalar damping:

```text
error = rawVector - dampedVector
sum = sum + error
dampedVector = sum*kI + (error*kP + dampedVector) + (error - previous)*kD
previous = error
```

`B1F0B8`–`B1F0BC` write the quad addressed by the variable word.
`VectorDampingWritesBeforeGenerate` marks the actual job boundary. A
falling `enable` can emit a `Deactivate` write **inside** that job, with
no filter evaluation. Counting only `Generate` writes misses that case.

**Character turns act on the world track.** `B172A0` clears the angle at
`+70`. `B172B0` accumulates degrees per second converted to radians,
multiplied by the current speed multiplier and the mapped update step.
`B17330` passes the character frame and model up to `B29250`. If all three
axis components have absolute value at most `.001`, the latter selects
model up. Otherwise `AA46D0` uses the saved axis directly. The turn rotates
the child's relative offset about the character frame and normalizes the
resulting rotation. `B29699` clears the angle only after generation. A
skipped job therefore leaves pending rotation for the next job.

**Twist is local to the generated branch.** `Twist` resolves the chain
from the skeleton's parent indices, not a contiguous range. AE 64132
walks from the end towards the start, stopping at bone zero even if the
start is on another branch, and prepends the requested start. A negative
index disables the operation. For a model-space axis, accumulate the
ancestors above the start, rotate the axis into the parent frame, then
include each modified rotation before processing the next bone. In
additive mode the new quaternion multiplies the old one on the left.

Linear mode divides the total radians evenly. In ramped mode start with
`angle * (1/n) * (2/n)` and **divide the running value** by `i + 0.5`
before each bone (`B29992`, zero-based `i`). Four bones at 45 degrees
receive 11.25, 7.5, 3 and about 0.857 degrees. `MachinePlayer` captures
each angle in modifier order and applies it to the child pose before
transition blending. Repeated snapshots neither advance the filter nor
accumulate extra rotation. Only complete skeletal poses are supported.

#### Bethesda look-at

`LookAt` holds one `BSLookAtModifier` activation. `BB9D90` checks **all**
bone and eye indices against the skeleton and initializes the local
forward axes. An out-of-range upper index disables the entire solve.
`BBA0B0` stores the latest update delta. `BBA0C0` modifies a private
dense pose using that delta and the incoming world track.

`BBEAB0` measures the angle from the **last** listed body bone to the
world target transformed into model space. The camera coordinates can
replace that target. The outside latch sets above limit plus threshold,
holds in between, and clears at or below limit or when tracking stops.
The event fires only on entry. With continuation enabled the body aims
at a horizontal point on the limit, at the original target distance.
The eyes still use the real target.

`BBF377` visits the body in file order. Each enabled bone except the
last gets at most the remaining angle divided by the remaining enabled
count. `BBF392` subtracts the requested turn before filtering. The last
enabled bone and each eye use their own limits. `BBF5C0` blends the
previous and desired model forward directions, normalizes, and saves
the result back in local coordinates. Gains use `clamp(gain × dt × 30,
0, 1)` even for a gain of one. Disabled bones still filter toward their
authored axes. Turns below .001 radians do not rotate the pose.

`Variables.Vector` and `SetVector` follow `B1F0A8`: the word contains
the index into the graph's quad array. `B1F0C2` copies all four floats
into `targetLocation` even though aiming only uses XYZ. The replay
uses the root value set for linked VECTOR4 names. Local symbol IDs and
quad indices can both differ across files. A vector declared only by a
child needs a linked root allocation and is rejected without one.
`B1F120` resolves array offsets for `bones:N/enabled`
(BOOL or INT32, nonzero is true) and per-bone REAL gains. The generated
outside event is queued at `BBEF36` after both dispatch passes. It can
come from an outgoing branch even when that branch suppresses clip cues.
`targetOutsideLimits` writes immediately on the modifier's output pass.
The next update sees the previous generation's latch. Skipping generation
advances neither the filter nor the latch.

#### Control tracks through blenders

`ModifierTracks.Blend` accepts children in active order, including children
with no writers. Pass their pose hints in `additive` (default: all normal).
A machine arm finishes its inner effects first.
Its wrapper inherits those results and may replace individual tracks.
Each blender consumes the resulting outputs, and a selector passes its
chosen output through. A single child at reference threshold zero takes
the copy path at `B21E2D`. Otherwise `B22D26` calls `AEBA90` with the
ordinary child weight, independent of the bone mask and world weight.

`B233CF` → `AEC530` normalizes numeric data by the sum of participating
weights for each track or palette slot. `B233DB` → `AECA40` scales the
on-fractions by the reciprocal of the total normal pose weight. `B22B18`
counts weights above 2⁻²³ even on arms with no writers. Smaller weights
still enter track accumulation. A zero total skips scaling. For example, an
arm of weight .75 carrying fraction .25 and gain 1, mixed with weight
.25 carrying fraction 1 and gain .5, yields fraction .4375 and gain .875.
The same second arm with no writer gives fraction .1875 and gain 1.
The reference threshold adds no control contribution. Only a transition
can initiate powered-to-rigid pose replacement; the parent blender uses
the already replaced pose. One child may supply live sparse target rows
alongside other masks, drives and foot gains. Two live target tracks are
rejected: in the 19-bone fixture the merge at `AEE9D6` also changed the
first four gains in track 11. The saved mask path has no live rows after
activation.

`B22AC9` then adds additive tracks at their raw weights above 2⁻²³, with
no second normalization. A full normal track with gain .5 plus a full
additive track with gain .75 at weight .25 yields fraction 1.25 and gain
.6875. The foot solver tests exactly one or a rising fraction (`B0BA19`);
holding at 1.25 does not keep probes enabled.

For scalar data, including individual mask entries and foot gains, an
additive zero leaves an unset lane at the native sentinel `3.40282e38f`.
`AEC01B` gives the first actual value the cumulative track weight.
`AEC669` skips unset lanes during normalization. Preserve those values
through nested outputs. Live targets are unsupported on additive passes.

For an effective `subtractLast`, pass `subtractLast: true` and include
the final normal child in the array. `B228E5` subtracts its control data
and fractions at weight −1. `B228F0` then scales only the numeric data
of tracks whose resulting fraction is positive by the descriptor weight.
A negative fraction remains observable on the private output, but the
next accumulating parent ignores it at `AEBBB1`. The single-child copy
path does not perform this filtering.

#### Foot control tracks

`hkbFootIkControlsModifier` writes twelve gains to track 11 at `B27890`
and sets the fraction to one. Each wrapper inherits its child's track;
writers replace it in list order. A solver sees only the writers that
precede it on its own output. `FootControls.Transition` combines the two
fractions using the curved pose weights. It normalizes the gains by the
sum of the weights with tracks present, **without** multiplying those
weights by the fractions again. This distinction matters after an
interruption. `MachineFrame.FootWriters` retains intermediate writes and
`FinalFootTrack` reports the composed output.

The scene driver supplies leg feedback separately. `B0A710` and `B0A750`
refresh the leg rows at activation and update if the driver exists.
Update requests the configured ungrounded events for planted misses in
leg order. `B0A8D0` refreshes the rows again during generation, clearing
them if no driver is present. `B27910` zeroes missing rows for a short
driver. `MachinePlayer.Step(footDriver: ...)` accepts one sample per
update, stable through generation. The ray callback used for placement
does not supply these rows.

An unbound control retains its original pointer at `B0A6B0`. A control
with a binding set instead takes `B0A580`: the constructor copies all
twelve gains but initializes an empty leg array. The clone can write
track 11 even though it has no leg rows to raise events from. Replay
accepts graph and character REAL inputs below `controlData/gains/`.
Vector output bindings and shared active control nodes are unsupported.

#### Foot support queries

`FootPlacement.Cast` takes two world points, a unit up vector, distances
above and below each point, an optional collision filter and a scene
callback. Return `null` for a miss or a segment fraction and world normal.
Filter zero still selects the filtered callback. The solver skips the
second ray when each XYZ difference is at most 0.001.

AE 56978 accepts the primary hit directly. For a secondary hit facing
upwards it intersects the hit's tangent plane with the primary line.
The smaller fraction wins, with ties going to the primary. The projected
point can lie outside the original segment. This standalone query does
not move bones or provide a collision scene.

`FootPlant` owns one leg's state across generations. Pass a rigid
world transform, the animated ankle and the current ankle in model
space. The first selects plant height and the base rotation; the
second positions the probes. A locked foot keeps its world anchor
while the character moves. At the planted threshold the lock releases
and the lateral correction decays by the unlock gain per call.

An actual miss drops the lock. A hit below the allowed minimum also
reports no support, but can keep the lock. Either can still yield a
joint target while the old correction fades out. Below weight 0.01
the solver skips the joint call and ankle override. `FootTarget.Hit`,
`Locked` and `Position.HasValue` therefore answer different questions.
`Rotation` is the model-space ankle override, after the joint solve.

`FootLeg.Solve` takes the current model transforms and original local
ankle translation of a direct unit-scale chain. The knee bends about
its local axis within the supplied cosine limits. An optional positive
degree cap applies before weighting. The hip aims the bent leg at the
target using 57009's weighted dot product. The routine reconstructs the
knee through the new hip and applies the ankle override last. A capped
or partially weighted solve can leave the ankle short of the target.

`FootIk` owns the plants and previous local ankle rotations for one
activation of `hkbFootIkModifier`. `Generate` modifies a private, dense
local pose and returns the private world track and leg feedback. Supply
the last mapped update delta, the bound vertical offset, one ankle limit
in degrees per leg and a world-space ray callback. The offset moves the
root before sampling the ankles. The world feedback uses the **previous**
generation's leg errors, mixing maximum and minimum by `errorUpDownBias`.
The returned leg errors, hits and planted bits are current.

At `B0B842` track 11 overrides the gains only if requested and its
fraction is positive. Full weight enables the probes; a partial weight
enables them only while increasing. A missing required track gives zero
weight. `AF0820` clamps `gain * delta * 30` to [0,1], except that the
caller preserves exact unit gains even at zero delta. Unlike direct
57005 calls, `B0C063`–`B0C101` leave the knee change cap at the solver
input default. The ankle limit is relative to the reference local pose,
after interpolation from the previous result.

`B0D600` saves the authored ankle transforms before compensating the
hips for a difference between the rotated character up and the requested
up. It converts the correction axis to each hip's local space and scales
the angle by the time-adjusted hip gain. The probes follow the corrected
ankles, but planted state and ankle tilt still use the authored pose.
The path requires independent leg chains, positive local bone scales,
a rigid world transform, Z-up character and scene axes and no original
ankle override. Unlike `FootLeg.Solve`,
the modifier handles helper bones between the three joints. After the
knee bends, it rebuilds the lower chain to obtain the hip's aim point.
After the hip turns it rebuilds both segments before localizing the
ankle override. AE 56999 multiplies scales but rotates local translations
without scaling them. The toe probe uses the accumulated ankle scale.

At `B0BEC1` the modifier writes `errorOutTranslation` and adds it to the
world position only for positive mapped feedback gain. A zero gain
retains the field without applying it again. `alignWithGroundRotation`
instead starts at identity on every generation. With positive alignment
gain, `B0C2E1` stores each solved ankle's lateral position and the world
origin's height plus the current vertical error, even on a miss. With
more than two legs `B0DB30` uses the **previous** valid set before hip
compensation. The next probes use the corrected character up when selected.

Plane mode (`B0EC40`) centers these points, solves a three-column
least-squares fit via `BF73A0`, and takes the upward-facing normal.
The pivot selection at `BF7779` compares a magnitude with a lane index.
Singular fits fall back to the rotated model up. `B0DCAB` leaves the
world orientation alone if each component differs by at most 0.1.
Otherwise the time-adjusted angle drives a world-space premultiplication.

Narrow mode (`alignMode == 1`) projects the supports off the rotated
model right axis. `B0F310` fits height along the projected forward axis
and falls back to the rotated model forward for a zero determinant.
The forward and sideways fractions scale angles independently. Nonzero
sample width adds two filtered probes, right then left, along **scene**
up, before the leg probes. A single valid side uses the world origin
for its counterpart. With neither valid, the modifier uses model right
in world space. A nearly parallel pair falls back to rotated model up.

`B0E60B` skips the position and validity stores on misses. The temporary
slots are not initialized by the routine, and can contain earlier hits
when the thread allocator reuses memory. Default replay uses empty
slots. Supply `FootProbeScratch` to reproduce specific initial contents
or reuse the same storage across calls. This is allocator state, not
leg history. The native fixtures test fresh flags and reuse separately.

#### Ragdoll control tracks

`RagdollControls.Generate` runs an ordered list on fresh tracks. In machine
replay `MachineFrame.Drives` keeps one result per generating wrapper.
The innermost wrapper runs first. At `B03DE6` a separate output inherits
the child's tracks before the next modifier runs. Overriding one bone
does not change the trace of the earlier wrapper.

The clone slots for keyframe, rigid and powered writers return the original
pointer with node type 3 at `B16660`, `B170B3` and `B16DD3` when neither
the node nor its auxiliary arrays have bindings. A single active record can
therefore serve several lists. The generation job still calls the writer
on each list's output during an interrupted fade. Replay allows sharing
these fixed enabled drive writers in cloned graphs; keyframe target rows
remain exclusive because activation clears their validity.
`AD8310` → `AECA80` sizes tracks 4, 6, 8 and 9 by **ragdoll** bone count.
Tracks 5 and 7 each have one slot even when that count is zero.

* `B289D0` writes rigid controls (4) and blend duration (5).
  `B283F0` writes powered controls (6) and world-from-model mode (7).
  An empty bone list selects all bones. For both drives, a second list
  overwrites just its assigned indices (`AEC1B0` → `AEDB80`). Mode 3
  leaves the previous mode untouched. Nonempty powered weights replace
  index selection, scale only max force and default to one beyond the list.
* `B28C00` clears mask 8 before setting valid indices to one, so two
  masks do **not** form a union. All 91 stock keyframe writers use the
  index list only. The mask is independent of sparse transform track 9.
* `B16150` resets all `keyframeInfo.isValid` bits on activation. For
  resolved live members, `B28C4A` first truncates to capacity, then
  filters valid rows and sorts by bone. Duplicate indices survive but
  each uses the **last valid** transform for that bone. Rotation is
  copied verbatim and scale is one. `RagdollControls.Generate` accepts
  these live inputs by default; `activate: true` models the reset.
  A null `Targets` means no writer. In contrast, a second populated
  writer against a nonempty track leaves fraction one but **count zero**
  (`AEE88C`, `B28F04`); a third can populate it again (`AEE6B0`).
  This describes the published track header, not unused buffer contents.

`RagdollControls.Transition(from, to, weight)` uses the curved destination
weight. `MachineFrame.FinalDrives` folds the live effects in source-to-target
order. Wrapper traces retain their private values. `AED200` accumulates
the source first and then the destination. `AEBBC0` scales each on-fraction
by the child weight; `AEBBE3` adds the weight itself for a populated track.
Consequently, a lone contributor's drive value does not fade to zero with
its fraction. `AEC0CF` copies opaque mode data even for a zero-weight
destination. Two populated sparse inputs with positive weights publish
an empty target list; one populated input normalizes its weighted rotation.

`AEDC4C` compares equal-sized palette index maps. Matching maps keep
their slots, even across a second blend. For differing maps `AEDB80`
expands to one slot per bone. A later input with the same expanded map
adds its weight to every slot, including unused ones (`AEE102`).
`AEC8AA` skips the data-pointer increment when the denominator is zero.
This matters with gaps. With source force 2 on bones 0/4, destination
force 4 on bone 2 and destination weight .25, the native expanded
forces are `[2, null, 1.3333334, null, 1.5]`. The denominators .75,
.25 and .75 apply to the first three slots. The last retains its
unnormalized value.

At `B29C99` a powered source **without** a rigid track meeting a rigid
destination loses track 6, keeps track 7 and replaces its local pose.
`AD7D00` supplies character memory, initially the skeleton reference
(`AD80C5`). `B29D07` sets a flag. On the next update `B1C136` saves
the then-current character pose in the effect. Subsequent replacements
use that saved copy. With character X = 8, 12, 16, destination X = 0 and
linear weights .25, .5, .75, the generated X values are 6, 6, 3.
Pass external local poses explicitly for scene-driven inputs; the
optional graph writeback at `ACDF42` is not inferred.

In the historical 81aw graph, the five writers were each isolated on
`JumpPhysics` and round-tripped through saved HKX. All 15 generated rows
matched the native tracks. `KeyframeLowerBody` sets 15 of 19 bits,
`KeyframeFullRagdoll` all 19. Matching and nonmatching powered controls
publish force/mode 200/2 and 0/4 respectively. In the separate isolated
root control described in [pose matching](../tools/hksim/README.md#pose-matching),
both .2 s `PhysicalHandoff` mixes matched the native track values and
fractions at 30 Hz (6 choices × 2 fades × 6 rows). The second destination
was a plain idle. The physics driver's response remains external.

#### Ragdoll contact listeners

`BSRagdollContactListenerModifier` registers the secondary listener at
`this+0x50` on the bodies resolved from `m_bones`. `BB2500` first removes
old registrations, then uses the ragdoll's bone-to-body map, skipping
negative slots and missing or invalid bodies. `BB26C0` removes the
callbacks and releases the references. The native graph fixture uses
the synchronous branch at `BB1C70`. Skyrim installs an interface at
`7D9A51`; its queue consumer calls the same two routines at `7DCB6D`
and `7DCB80`. The delay between a graph change and servicing that queue
has not been measured.

`BB2470` checks the signed distance at `contactPoint+0x1C`. Only a
strictly negative distance can set `m_throwEvent`. Both body pointers
in the listener's list means no hit. A monitored body contacting an
**unmonitored bone of the same ragdoll** can therefore send the event.
Several callbacks set one bit; `BB2370` consumes it once per update,
even with event ID −1 or a suppressed queue. A new clone behind a
reopened gate does not inherit the previous clone's pending contact.

The archive contains 50 fixed listeners. The fixture uses the saved
bone maps for 48; the first-person graph has no local ragdoll, and the
Dwarven Ballista names bone 13 on a 13-bone ragdoll. Those two use
synthetic maps to test the settings in isolation. Replay rejects an
out-of-range registration rather than guessing which body was intended.
In the isolated 81aw `Falling` wrapper, bones 1, 2, 3, 7, 11, 12, 13
and 16 register. Contact 1/16 was ignored. Two penetrating points
3/external and 12/9 in one step sent one `Ragdoll` event, as did 0/2
in a later step.

#### Get-up alignment

`hkbGetUpModifier` updates two float clocks (`B0FE70`). `Elapsed` measures
time since activation; `Pending` measures time since the last successful
generation. `B10090` returns early without a ragdoll driver. On the first
successful call it maps the current child pose and aligns the same three
ragdoll bones used for matching. `BF55D0` computes two transforms:
`B10367` takes the full relative orientation and the translation that
places the mapped root at the live root. It does **not** remove heading.
Invalid or repeated indices skip that placement but still consume
initialization and run the tilt correction. This occurs with the stock
frost atronach settings `(0,11,10)` against nine ragdoll bones.

Through `alignWithGroundDuration` inclusive, a nonzero ground normal is
the target. Otherwise the target is world up and the deadline is `duration`.
`AEFC50` turns the rotated model up towards that target by a fraction
`min(1, pending / (deadline - elapsed))`, or one at and after the deadline.
Within 0.25 degrees of alignment it keeps the input; within 0.25 degrees
of opposition it returns identity. Only the world track changes.

In the historical 81aw control, the intact `Recover` wrapper (get-up,
mask, rigid drive and latch around `RecoveryType`) was isolated on
`JumpPhysics` with exits removed. The six cases used native first-key
samples and the original mapper, with a fresh identity world input per
step. All 516 world outputs matched. This checks the modifier and event
timing in isolation, not world integration or controller insertion.

#### Scalar interpolation

**`BSInterpValueModifier` runs at update.** `BB8320` stores the mapped
modifier step and calls `BBEA80`. The order of float32 operations matters:

```text
t = clamp((gain * delta) * 30, 0, 1)
result = t * (target - source) + source
```

Activation clears `timeStep`, leaving the cloned `result` available
for publication. Feedback comes from a binding, not private history.
With `source` and `result` sharing a word, target 1 and gain 0.25 at
30 Hz, publishing 0 on entry yields 0.25 then 0.4375. During a fade
two active modifiers can produce both updates in one step. With a
separate source held at 0, each produces 0.25 instead. Inspect
`InitialInterpolationWrites` and `MachineFrame.InterpolationWrites`
for the publication order.

**A blend is one of two quite different things**, and the flag says which.
`FLAG_PARAMETRIC_BLEND` (16) means each child's stored weight is a position
on an axis. `blendParameter` selects and interpolates adjacent keys. An
ordinary blend uses the individual weights directly before normalization.
Treating a parametric blend as an ordinary one gives weights in the thousands
and every arm live at once.

For time-varying input use
[`BlenderPlayer.FromGenerator`](../tools/hksim/README.md#live-blender-replay)
with a `Variables` table and a clip resolver. Each active clip copies
its own bound speed and start after step mapping. Each blender copies its
parameter and child descriptors after the old children run, then resolves
membership. `Current.Order` includes input copies on activation and
deactivation, and recursive seeks from the enclosing blenders.

### 4.4 Where the speed file joins the graph

The deer, driven with `moveStart`:

| | |
| --- | --- |
| at rest | `CLIP_Idle_Default` |
| moving, `Speed` 0 | `iState` 20, `WalkSlowForward` |
| moving, `Speed` 300 | `iState` 21, `SlowRunForward` |

Two mechanisms, one above the other. **`iState` picks the block**:
`iMovementSpeed = cond((Speed < 100), 0, 1)` moves the deer from the walk block
to the run block at 100. **A parametric blend picks the rung within it** -- and
its parameter is not `Speed` but **`SpeedSampled`**, which is the value
`BSSpeedSamplerModifier` writes by looking the creature up in
`speeddatasinglefile.txt`. Below that sits a second parametric blend on
`TurnDeltaDamped`. The walk, trot and run direction keys are stored in descending
order: ±90, ±135 and ±270 respectively, with zero in the middle. AE 59535 sorts
the indices, so at zero the straight clip wins, regardless of file order.

### 4.5 The sampler, and the whole join

`BSSpeedSamplerModifier` is implemented, so nothing has to be told which rung to
stand on. It takes `state`, `direction` and `goalSpeed` in through bindings --
`iState`, `Direction`, `Speed` -- and writes its answer **out** through the
binding on `speedOut`, which is `SpeedSampled`. Output bindings are not marked in
the file, since the flags that would say so are computed at activation, so which
members are outputs is known per node.

The query itself was already read out of the game binary and lives in
`SpeedDataFile` (`docs/speed-data.md` §4.2): exact key or nothing, the heading as
a ceiling that wraps, and past the last point the goal passes through unchanged.
The engine only supplies the inputs and takes the answer.

For temporal replay, pass `speeds:` to `MachinePlayer`. Use a project block
from `SpeedDataFile` or an empty block for explicit pass-through.
`InitialSpeedWrites` and `MachineFrame.SpeedWrites` preserve publication
order. The sampler copies `speedOut` into a clone and publishes it on
activation, computes a new answer on update and can republish the last
answer on retirement. A blender inside the same wrapper updates first.
It can read the previous result, while a later sibling sees the new one.
The examples below use the steady-state evaluator.

The deer, driven with `moveStart`, `Direction` 0, and the shipped table:

| `Speed` | `SpeedSampled` | live clips |
| ---: | ---: | --- |
| 50 | 157.455 | `WalkSlowForward`, `WalkForward` |
| 450 | 476.280 | `SlowRunForward`, `RunForward` |
| 900 | 900 | `RunForward` |

Three separate mechanisms are visible in that table. **`iState` changes the block
at 100** -- a different ladder, not a different rung. **The table maps the goal**,
50 to 157.455 and 450 to 476.280. **The ladder's knots bracket the answer**:
476.280 lies between 416.5 and 833, so two rungs blend; at 900 the query passes the goal
through untouched and the top rung carries it alone.

That is the join, end to end, from a raw speed to which animation plays, computed
from the shipped files and nothing else.

**It reaches 47 of the 49 projects** at a goal of 200. The two it does not are one
whose graph computes an `iState` its block has no entry for, and one with no
sampler. At a goal of 600 only 20 are driven, because most creatures' curves end
below that and the query then passes the goal through -- the documented behaviour,
not a gap. Held by `SpeedSamplerEngineTests`.

`SpeedSampledPicksTheRung` isolates the ladder by leaving the table out: with no
block the sampler passes the goal through, so `SpeedSampled` *is* `Speed` and the
ladder can be driven directly. Worth knowing when writing such a test -- the
sampler overwrites whatever `SpeedSampled` was set to, so setting it by hand does
nothing once the modifier runs.

### 4.5 Two things the files do not say

**Variable indices are per file.** Each behaviour packfile carries its own
`hkbBehaviorGraphData`, so a binding's `variableIndex` means nothing except
against the table of the file the bound node lives in. Resolving a referenced
file's bindings against the root's table reads a different variable entirely: on
the humanoids it turned `DrunkBehavior`'s `startStateId` into `fSpeedMin`, and the
whole graph below it went unreached — 15 active nodes and no clip, against 31 and
a clip once fixed.

**`syncVariableIndex` is only consulted in `START_STATE_MODE_SYNC`.** The field is
set on machines that do not use it, so reading it unconditionally picks an
arbitrary state. And when the synced value names no state — which is what the
vampire brute's initial values give — the machine falls back to its own
`startStateId` rather than to nothing.

Both were found by running the engine over the corpus and asking which machines
resolved to nothing, which is what the census and the corpus test are for.

## 4.6 Two traps in the ladder finder

**An `Evaluation` carries the visit its nodes came from.** A project read twice
gives two sets of objects, so asking a *different* `ProjectWalk` where one of
these nodes lives returns nothing -- silently -- and anything filtering on that
finds no ladders at all. `ActiveGenerators.Of` builds its own walk, so a caller
that also has one must not mix them.

**Not every ladder reads the sampler.** The netch's forward blend runs on
`SpeedDamped` and the slaughterfish's on raw `Speed`, and both creatures ship a
speed table regardless. Accepting only the sampler's output finds no ladder for
them, so the search falls back through `SpeedDamped` and `Speed`.

## 4.7 Where the remaining curve error is

Sorting the 16,592 points by the compass they came through says where the error
lives, and it is not where it looks:

| compass | on an arm | between arms |
| --- | --- | --- |
| 1 arm | 90% | 91% |
| 4 arms | 82% | 76% |
| 8 arms | 73% | 69% |
| 24 arms | 100% | 49% |

A heading that lands between two arms fares only about five points worse than
one that lands on an arm, so **interpolation is not the problem** -- identifying
the ladder is.

The 24-arm row was the exception and it is now fixed. A state can hold more than
one compass: the player's `DefaultBlockLocomotion` holds three -- one-handed,
two-handed and bow, eight arms each and near enough identical -- because which
one runs is a weapon type the graph is told rather than something it decides.
Reading the state's blends as one compass put three arms on every heading, so a
heading between two interpolated between *different weapons*: exact on an arm,
half wrong between them. Keeping the compasses apart and taking the widest takes
key 4 from 146 of its 247 points to all 247.

Nothing delivers zero any more, and the median ratio against the shipped file is
within a percent of 1 on almost every key, so where a block is wrong it is wrong
in shape rather than in scale. The two exceptions are worth naming: `HorseProject`
sits at a near-constant 0.41 -- its ladder delivers about 2.4x what its rung
weights say, while its shipped table is very nearly the identity -- and
`HorkerProject` at 0.62. Neither is a cache artefact: the cache's duration agrees
with the animation's own on both, checked against all 6,674 motion blocks (103
disagree corpus-wide and none of them are these).

### The ladder's floor

A ladder's lowest rung is a floor and below it the blend clamps, so on its own
the model says a creature runs at 214 units per second when asked for 50. The
benthic lurker does not: its key-1 table is the walk ladder's numbers exactly
below about 215 and the run ladder's exactly above, meeting in a step rather
than a blend. The deer, in the same shape -- two gait states in one machine with
transitions each way -- clamps instead. `docs/speed-data.md` §6.2b has both
measurements and why falling back is not in the tree.

### Not every locomotion is a ladder

Two of the player's keys held none of their 83 points and both were paired to an
attack state, because neither has a blend the sampler drives and so neither
became a locomotion state at all. `MT_Drunk_iStateGen` guards a machine whose
moving state is one clip, `IdleDrunk_Walk`; `Sprint_iStateGen` guards a blend of
two manual selectors. A creature playing one clip travels at that clip's speed
whatever it is asked for, which is a ladder of one rung and therefore flat, and
the shipped file agrees to five figures: key 15 reads 29.47 at every point
against the clip's 29.469, key 1 reads 370.37 against 370.365.

**Which clip is not guessed.** The subtree is evaluated, so the machine settles
into its moving state and the selectors resolve their own bindings. That matters:
the sprint's selector is driven by `iRightHandEquipped` and has thirteen arms,
one per weapon, and it picks the unarmed one because that is what the variable
starts at -- which is the case the shipped block records. Across the corpus the
selectors are driven by `iRightHandType` (250), `iLeftHandType` (191),
`i1stPerson` (140) and `iRightHandEquipped` (50), so reading the stored index
would have been wrong far more often than right.

Only a subtree with exactly one travelling clip and no sampler-driven blend is
answered. The second half of that is not optional: the falmer's `Bow_iStateGen`
guards eight ladders, and taking one clip out of them is a moment rather than a
curve -- it cost 150 of its points until the condition was added.

### An expression that undoes itself

`BSModifyOnceModifier` carries two modifiers, one run on entering its subtree and
one on leaving, and Bethesda uses the pair to set a variable and put it back. The
horker's swim state holds both, on one node in one list:
`HorkerSwimmingStart_EEM` writing `iState = iState_HorkerSwimDefault` and
`HorkerSwimmingStop_EEM` writing `iState = iState_HorkerDefault`.

Reading where an expression sits is how an undeclared key finds its state, and
both of these sit in the swim branch -- so `iState_HorkerDefault` was read as
naming the swim locomotion, and `HorkerProject` rebuilt its walking curve from
`ForwardSwimState`, holding 19 of its 119 points. An expression reached through
`m_pOnDeactivateModifier` describes leaving a subtree and so governs nothing;
with it ignored the key falls through to the movement-type route, which matches
`ForwardState_Horker`'s rungs to its own 32.77 and 83.41 exactly, and the block
holds all 119.

### An intro animation has finished

A graph read at rest is not a graph on its first frame, and the difference is one
rule: **a clip that has been playing has reached its end, so a trigger the author
placed there has fired.** Only those -- `m_relativeToEndOfClip` marks the event as
belonging to the clip finishing rather than to a moment inside it, which is what a
footstep or a hit frame is.

**Measured against the runtime** (`tools/gameview/triggertest.py`), which is the
strongest of the three sources in §3 and the only rule added recently that has
it. Two graphs differing in exactly this: a two-state machine whose first state
plays a clip carrying one trigger at `relativeToEndOfClip` raising the only event,
with the only transition firing on that event. Havok 6.6 rests in state 1 with the
trigger and in state 0 without it, so nothing but the trigger moved it.

Without it an intro animation holds the graph forever. The player's
`BleedOut_iStateGen` guards a machine that starts in `BleedOut_Transition_State`,
and the only way out is event 128, `bleedOut_TransInEnd`, which `BleedOut_TransIn`
raises at its own end -- so the bleedout rested in its transition-in clip and
never reached the four-way blend its table describes. The riekling was stuck the
same way in `MT_Equip`, which is why its two compasses could not be told apart by
running the graph.

**And a clip that is active was entered, so a trigger at its first frame has fired
too.** The end-of-clip argument runs from the other side and reaches the same
place. The ice wraith's `IceWraithRootBehavior` starts in `Initialize` and its only
exit is event 32, `InitializeStop`, which the `Initialize` clip raises with
`m_relativeToEndOfClip` **false** at `m_localTime` **0** -- so the end-of-clip rule
alone left it in its intro forever. Raising triggers at local time 0 as well frees
it into `CombatLocomotionBlend`, four arms of `RunF`/`RunR`/`RunB`/`RunL` recorded
at 319.667 u/s, and its shipped table goes from unbuilt to **42 of 42** with no
other block moving. `StartTriggerTests` holds it.

Its own compass then follows: `BleedOut_Moving_Blend` is a cyclic parametric blend
of four clips at 0.25, 0.5, 0.75 and 1 with no ladder under it, because a creature
bleeding out has one animation per direction and no gait to choose. So the curve
is flat in the goal speed and varies only with the heading, and the file agrees --
20.5 forward against `BleedOut_Forward`'s 20.500, 17.96 sideways against
`BleedOut_Right`'s 17.957, and 13.51 between them, below both, which is the same
vector blend as anywhere else. A blend is read as a compass rather than a ladder
when every child weight is at most 1, which is `SpeedSampler`'s own test.

### A perk is not a stance

Two of the player's movement types change what the game *allows* rather than what
it plays. `NPCBowDrawnQuickShot` carries `NPCBowDrawn`'s four walk speeds exactly
-- 120, 65.11, 74.89, 76.81 -- and replaces only the runs, with `NPCDefault`'s 370
and 205.25; `NPCBlockingShieldCharge` does the same to `NPCBlocking`. The shipped
tables agree: key 16's records are key 3's and key 17's are key 4's, point for
point.

Neither is declared, and the speed pairing cannot help. It scores a state by how
many of a movement type's eight speeds are rungs, so for key 16 the bow ladder
matches the four walks and the default ladder matches the four runs -- it ties and
says nothing -- and for key 17 nothing matches at all.

**The masters settle it without the shipped file.** Where an undeclared key's
movement type walks at exactly the same four speeds as a declared key's, and only
one declared key does, it is that key's locomotion. Key 16 goes from 16 of its 187
points to 181 and key 17 from 38 of 247 to all 247, which takes both players to
97.3%. It is tried after the pairing rather than before, because a state whose
rungs match the movement type's own speeds is more direct evidence than two
movement types resembling each other -- the falmer has a key where the pairing is
right and this is not.

### The stance

**Resolved.** Running the graph with Bethesda's movement selectors lands in default
locomotion, which is correct for someone walking about with nothing drawn, and the
speed table also records them sneaking, blocking, holding a bow and casting -- so
17 of the 24 keys the graph declares were reached by declaration and not by
running it. What reaches them is not a variable search but the way in: from the
node that writes the key, up through its states, one entry event per level, each
chooser on the way pinned to its state, what the chosen transition's condition
asks pinned too, and the clips' end triggers held so a passing state is read as it
passes (`SpeedDataGenerator.WayInto`, `TaggedAt`; `docs/speed-data.md` §8). Driven
that way, all 24 declared blocks show their own ladder live, and the two keys the
graph rests at are read at rest. The paragraphs below record the search that came
before.

Searching all 301 of the player's variables against those declarations -- the
only ground truth available, since the graph says which state each key belongs
to -- finds exactly one: **`iIsInSneak = 1` reaches `Sneak_Locomotion_State`.**
No other stance falls to a single variable, which is expected: a drawn bow is a
weapon type and a draw flag together. Nothing in the tree sets any of them yet.

**508 clip generators across 26 projects bind `playbackSpeed`** -- to
`weaponSpeedMult`, `turnSpeedMult` and their kin -- and the ladder builder reads
the stored field. Only 19 of those clips are ever a ladder rung, all on the
player's keys 1 and 15, and those two keys are misidentified for other reasons,
so modelling it would change no number here. It is recorded because it is a real
gap and the next thing to trip over.

## 4.8 Which clips move the character

Selection says which animation is sampled, and that is not the same question as
how fast the creature travels. A blend mixes root motion over `weight *
worldFromModelWeight`, and the second field is a flag in practice: across the 49
projects it is 1 on 7,584 children and 0 on 668, never anything else. A child at
0 decides how the character *looks* and contributes nothing to where it goes --
the player's `MT_ForwardCameraBobBlend` is one, a whole parametric ladder that
moves nobody.

**Measured against the runtime** (`tools/hkmeasure`, `WFM=`). Two clips of equal
duration, one travelling at 100 units a second and one standing still, blended
from all of the first to all of the second:

| blend parameter | both at `worldFromModelWeight` 1 | the still one at 0 |
| --- | --- | --- |
| 0.00 | 100.0 | 100.0 |
| 0.25 | 75.0 | **100.0** |
| 0.50 | **50.0** | **100.0** |
| 0.75 | 25.0 | **100.0** |
| 1.00 | 0.0 | 0.0 |

The first column is the daedra's halving, and the second is what a child excluded
from the motion does: the character keeps its full speed however much of the pose
that child takes. At 1.00 nothing is left in the motion blend at all and the
answer is zero, which is the guard in `Moving`.

So `ActiveNode` carries `Motion` beside `Weight`: its share of the movement,
normalised over the children that are in the world-from-model blend. Two
creatures in the corpus end up below 1, and both at exactly 0.5, and they are
not the same case:

| | mixed with | share | table |
| --- | --- | --- | --- |
| `HMDaedra` | `MT Idle`, a clip that stands still | 0.5 | halved |
| `NetchProject` | a lower-body state machine that selects nothing | 1 | not halved |

**There is no such thing as a child that samples nothing**, and the engine no
longer pretends otherwise. A blend child whose generator is a state machine with
no states, or with a state whose generator is null, faults the 6.6 runtime as soon
as the child takes weight -- measured with `tools/hkmeasure`, `DEAD=`. So a rule
about branches that generate nothing had nothing to describe.

The netch looked like one. Its lower body is *the same subtree as its upper body*
-- `MoveForwardRootBehavior`, `ForwardBlend`, `NetchRunForward` at 400 units a
second, the same node objects reached twice -- so both halves of its body blend
travel at 400 and nothing is halved. What made the second half look empty was the
visit's own cycle guard, which is now scoped to the path rather than the visit,
because that is what a cycle guard is: a node may be live under two parents, and
only a path may not repeat one.

Two things depended on the old guard and both were wrong for the same reason.
A ladder live under two parents carries its share in each, so `Share` adds them
up; and a subtree that plays one clip twice is still playing one clip, so the flat
route asks whether the travelling clips **agree on a speed** rather than whether
there is only one of them -- which is also what the sprint needs, since it blends
a right-side and a left-side variant of the same stride.

With those, the corrected traversal reproduces the previous numbers exactly:
15,305 points, 1,215 records, 47 blocks. And the rule it replaces is then dead --
disabling it changes nothing at all -- so it is gone, and the daedra is still
halved for the reason it always was: `MT Idle` is a distinct clip that travels
zero.

So `ActiveNode` carries `Motion` beside `Weight`: its share of the movement,
normalised over the children that are in the world-from-model blend. Two
creatures in the corpus end up below 1, and both at exactly 0.5, and they are
not the same case:

| | mixed with | share | table |
| --- | --- | --- | --- |
| `HMDaedra` | `MT Idle`, a clip that stands still | 0.5 | halved |
| `NetchProject` | a lower-body state machine that selects nothing | 1 | not halved |

**A child that samples nothing gives its share back**, which is what the engine
does and what separates the two creatures in practice. **The mechanism is not
what it looks like**, and the difference is worth stating because it is the kind
of thing that reads as understood when it is not.

The daedra is straightforward: its sibling is `MT Idle`, a real clip that travels
zero, so it keeps its half and the creature moves at half its ladder's speed.

The netch is not. Its lower body is *the same subtree as its upper body* --
`MoveForwardRootBehavior`, `ForwardBlend`, `NetchRunForward` at 400 units a
second, the same node objects reached twice -- so both halves of the body blend
travel at 400 and nothing is halved. The reason the engine sees the second half as
empty is its own visit-wide `seen` set, which stops a node being entered twice
even under different parents. The right answer for the wrong reason.

**Havok will not run the state the rule describes.** A blend child whose generator
is a state machine with no states, or with a state whose generator is null, faults
the 6.6 runtime as soon as the child takes weight -- measured with
`tools/hkmeasure`, `DEAD=`. So "a branch that generates nothing" is not something
a shipped graph can contain, and no creature is really in that case.

Correcting the traversal was implemented and measured. Scoping the cycle guard to
the path rather than the visit -- which is what a cycle guard should be -- and
summing a ladder's motion over the instances that then appear gives **15,227
points and 1,177 records against 15,305 and 1,215**. So the corrected traversal is
not yet an improvement: something else is relying on the visit-wide set, and it
has not been found. Both changes are out of the tree and this paragraph is the
record.

Authored weight alone cannot tell the two apart. Only running the graph and
looking at what each branch actually sampled can, which is
`ActiveGenerators.Settle`. Applying it takes `HMDaedra` from 0 of 77 points to 65
and leaves `NetchProject` at 45 of 45.

## 4.9 What each rule is currently worth

Every rule the rebuild rests on was switched off in turn and the corpus
re-measured, because a rule can stop earning its place when something beneath it
is fixed -- which is exactly how `Settle` came to be deleted. This is the second
pass; the first was taken at 15,305 points and 77 blocks, before the flyers
(`docs/speed-data.md` §6.2f) added four rules of their own.

| turned off | points held | of | records | blocks whole | built |
| --- | ---: | ---: | ---: | ---: | ---: |
| nothing | 15835 | 18195 | 1312 | 52 | 84 |
| the tag below a state (§4.2) | 14540 | 18195 | 1206 | 48 | 84 |
| borrowing from a key that walks alike | 15071 | 18195 | 1242 | 50 | 84 |
| keeping a state's compasses apart | 15415 | 18195 | 1268 | 48 | 84 |
| the flat-clip route | 15591 | 18195 | 1206 | 48 | 84 |
| standing the graph at its root | 15628 | 17988 | 1217 | 47 | 79 |
| end-of-clip triggers | 15619 | 17158 | 1280 | 52 | 83 |
| the compass of flat clips | 15739 | 18195 | 1273 | 51 | 84 |
| the motion share | 15770 | 18195 | 1299 | 52 | 84 |
| its four-arm floor | 15787 | 18195 | 1294 | 51 | 84 |
| the path-scoped cycle guard | 15790 | 18195 | 1293 | 51 | 84 |
| start-of-clip triggers | 15793 | 18153 | 1293 | 51 | 83 |
| reading a reversed clip | 15796 | 18195 | 1312 | 52 | 84 |
| the zero curve | 15797 | 18157 | 1293 | 51 | 83 |
| a machine that chooses on `iState` | 15831 | 18195 | 1312 | 52 | 84 |
| holding a reading to the pose's motion *(since replaced by scaling)* | 15835 | 18302 | 1312 | 52 | 86 |

**No rule is now wrong**, and every one of them but the last costs points when
removed. Four things are worth a note.

**The scorer was lying about one row, and was changed rather than the rule.**
Taken first, the motion guard's row read *better* with the guard off -- 15,853
points and all 86 blocks against 15,835 and 84 -- which says delete it. The two
blocks it refuses are `ChaurusFlyer` and `DwarvenSpiderCenturionProject`, and they
hold **0 of 28 and 0 of 61** either way. The 18 points came from the scorer
counting every shipped zero as held without asking what was built there, and the
chaurus has 18 exact zeros. Judging a zero by building zero there, within one
unit, changes the baseline by nothing -- all 114 shipped zeros in the rebuild are
ones it builds -- and makes the row read true: the guard costs no point and
refuses 107 that would all be wrong. It stayed then, on the same terms as any rule
that declines to build what it cannot build right.

It has since been replaced rather than kept. Havok measures what a reading carrying
part of the pose's motion delivers -- its share, by weight times
`worldFromModelWeight`, with bone weights playing no part -- so the rebuild scales by
the share instead of refusing. That builds both blocks. The spider centurion's is
then exact once its arms are read as the rate ladders an expression makes them
(`docs/speed-data.md` §6.2f), 61 of 61; the chaurus flyer's is built and, like the
guard found, wrong against a shipped table of zero.

**The path-scoped cycle guard always earned its place; the first pass did not
switch it off.** That pass reported it worth nothing and explained why the rules
around it covered for it. Both were wrong. It is worth 45 points, 19 records and a
whole block, and the block is `NetchProject`, **45 of 45 with it and 0 of 45
without** -- the creature whose lower body is one subtree reached by two parents,
which is what the guard was written for. Checking out the first pass's own commit
and deleting `seen.Remove(node)` gives 15,260 against its 15,305: the same 45, so
nothing changed between the passes. The first pass had switched the guard with a
flag that only kept blend children on the visited set, while the unconditional
removal at the end of `Visit` still ran -- so the row measured a guard that was
still on. This pass switches rules by editing the line that implements them.

**Keeping compasses apart is worth 420 points; picking the widest of them is
worth none.** Grouping arms by the compass that owns them is what stops the
player's block state interpolating between one-handed, two-handed and bow on the
same heading. Which group then wins is decided by width, and taking the graph's
first instead changes no number: in every shipped state that has several, the
first is also the widest. It stays because first-in-order is an accident of
authoring and width is the reason.

The `iState`-selected key is still worth four points, the benthic lurker and
nothing else. It stays because it is a declaration the graph makes rather than a
guess, and a route the next creature may use.

## 5. Open

- The engine has no clock, and **nothing implemented needs one**. Transition
  durations only matter while a transition is running, and the speed tables
  describe a steady state. `hkbTimerModifier` cannot reach a selection either: not
  one of the 65 in the corpus carries a binding, so a timer writes no variable --
  it raises `m_alarmEvent` after `m_alarmTimeSeconds`, and between them the 65
  raise six events, `GetUpStart` 46 times, `BowRelease` and `BowReleaseFast` six
  each, `IdleOffsetStop` and `blockStopInstant` three each and `HeadIdle` once.
  **None of the six is a transition event of any locomotion machine**
  (`NoTimerReachesALocomotionMachine`). A clock would be needed to go beyond tier
  1, not to finish it.
- **The expression evaluator agrees with the runtime on everything 6.6 compiles.**
  `hkmeasure states` runs now, and every operator and function has been swept
  through it and compared: `%`, `max`, `min`, `clamp`, `fabs`, `!`, precedence,
  `sind`, `cos` and the comparisons, ten expressions over six values each
  (`ItGivesTheAnswersTheRuntimeGives`). What is still unmeasured is only what
  Bethesda added on top, `cond` above all, which 6.6 compiles to nothing by
  definition.
