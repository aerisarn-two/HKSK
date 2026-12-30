# speeddatasinglefile.txt — the speed sampler database

What the file is for, what the engine does with it, how every part of it is
recovered from the other assets, and how to author the movement-type records the
engine pairs it with. The measurements behind each statement, and the dead ends,
are in `docs/speed-data-research.md`. The 1.7.104 loader and gameplay checks
in §4.2 supersede the earlier inference that the loader swapped the two floats.

Section numbers are stable: code comments and the other documents cite them.

## 0. Purpose

A creature's speed is written down twice.

The **movement type** (`MOVT`, in the masters) says how fast the game may ask the
creature to move: a walk and a run speed for each of forward, back, left and right.
The AI and the player's controller request speeds on that scale, and the character
controller moves the actor's capsule at the request.

The **animations** say how fast the creature actually moves. A locomotion clip
carries root motion, a travel over a duration, and the behaviour graph blends such
clips on a *speed ladder*: a parametric blend whose arms sit at the movement type's
speeds and whose parameter selects the blend between them.

When the two agree, the feet and the capsule travel together. They drift: an
animator retimes a clip and nobody revisits the record; a blend between two clips
of different duration is not linear in speed. The chicken's run is recorded as
251.94 and the clip delivers 403.

**The file records the forward relationship; the game looks it up in reverse.**
For each state and heading the authoring tool sweeps a ladder input `x` and
records the animation speed `y` it produces. Given a desired speed `y`,
`BSSpeedSamplerModifier` looks up the `x` to feed the ladder. This compensates
for differences between the movement record and the clips, including the
nonlinear speed of a blend between clips of different durations (§6).

## 1. On-disk format

Little-endian. The dirlist is CRLF text; everything after it is 32-bit words.

    file    := dirlist block[count]                  /* blocks in dirlist order */
    dirlist := "<count>\r\n"  count x "<Project>Data\<Project>.spd\r\n"

    struct block  { u32 version /* 1 */; u32 n_entries; entry entries[n_entries]; }
    struct entry  { u32 key; u32 n_records /* 19, or 0 if malformed */; record records[n_records]; }
    struct record { f32 direction; u32 n_points; struct { f32 x; f32 y; } points[n_points]; }

No padding. Blocks follow the dirlist in its order with no index or length prefix,
so a reader walks them in sequence. The shipped file: 49 blocks, 88 entries, 1,634
records, 18,302 points, 162,527 bytes. `HKSK.Cache.SpeedDataFile` reads and writes
it byte-exact.

## 2. Invariants

    I1  version == 1
    I3  n_records == 19 on every well-formed entry
    I4  direction[i] is the float ACCUMULATION of +0.05f, i = 0..18  (bit-exact;
        0.05f * i differs from it from i = 7 and can change a ceiling lookup)
    I5  the last direction is 0.90; 0.95 never appears
    I6  x is a multiple of 0.5
    I7  x is non-decreasing within a record
    I8  the 19 records of an entry share one max(x)

Not invariant: `y` need not be monotonic and may exceed `x`; the records of an entry
need not share a minimum `x`; a record's last point is often written twice and that
is not a plateau marker. A reader must tolerate `n_records == 0` (§10).

## 3. Fields

### 3.1 key — the locomotion state

The graph variable `iState`. The graph declares the values it can take as
`iState_<name>` integer variables in the project's **root** behaviour graph, one per
movement type, each initialised to the state id:

    iState_DeerDefault = 20      iState_DeerDefaultRun = 21      iState_NPCBowDrawn = 3

Read them from `hkbBehaviorGraphData.m_stringData.m_variableNames` paired by index
with `m_variableInitialValues.m_wordVariableValues`, and from the root graph only:
shared templates such as `quadrupedbehavior.hkx` carry the union for every creature
that references them and disagree with two of them.

The `<name>` is the movement type's **`MNAM` name field**, not its editor id. That is
what the engine matches (§4.5); 101 of the 103 names the root graphs declare are an
`MNAM` exactly, and the two that are not resolve to nothing in the game as well.

**The graph writes `iState`; the engine reads it.** Four things write it, and a key
is live in the engine exactly when one of them can reach it (`StateKeys.Writable`):

| writer | what it says |
| --- | --- |
| the variable's initial value | the state the creature rests in |
| `BSiStateTaggingGenerator.m_iStateToSetAs` | the subtree it guards carries this key |
| a `BSIStateManagerModifier` row | (machine, state) → key |
| an expression, `iState = <constant>`, `cond(...)`, or `<constant> + <var>` | a computed key |

A constant that is declared and never written is dead: the dog declares 30 and 31
and writes only 30. Two shipped blocks are dead that way, the spriggan's and the
lurker's key 1.

### 3.2 direction — the heading

The graph's `Direction` variable, a fraction of a turn: 0 ahead, 0.25 right, 0.5
behind, 0.75 left. The 19 records sample every 0.05; the graph's compass blends sit
every 0.125, so 15 of 19 records are a blend of two adjacent arms.

### 3.3 x and y — two uses of the same speed scale

| Stored float | Authoring sweep | Runtime query |
| --- | --- | --- |
| `x` at `+0` | Ladder input | Result: `speedOut`, the blend parameter |
| `y` at `+4` | Speed from animation root motion | Search key: desired speed `goalSpeed` |

Both use the movement type's scale in game units per second. The returned `x`
is not a measurement of the actor's world velocity.

## 4. The engine side

Unless marked **1.7.104**, the addresses below are from `SkyrimSE.exe`
1.6.1170 (§11). Virtual addresses assume image base `0x140000000`; RVAs are
relative to the module base. The runtime lookup described here was verified
on Steam x64 1.7.104.0.

### 4.1 The gate

Setting records are 32-byte structures: a vtable, the value at `+8`, the name
pointer at `+16`. `bUseSpeedSampler:Animation` shares vtable `0x141775178` with
the other 21 `b*:Animation` settings, and its value byte is **1**; the same offset
reads 0 for the debug settings (`bDrawAnimPoseInVDB`, `bUseSPUGenerate`) and 1 for
the functional ones (`bFootIK`, `bAnimInterpEnable`), which is the check that the
offset is right. No shipped INI names it, so the compiled default applies.

**1.7.104:** the query checks this byte (AE ID 385983, RVA `0x20c5ca8`)
after looking up the project. A disabled sampler passes `goalSpeed` through
even when the merged file has loaded.

### 4.2 The query

`BSSpeedSamplerModifier` is a Havok modifier with the 25 virtuals every Bethesda
modifier has (vftable `0x141985188`; `BSIsActiveModifier` and
`BSModifyOnceModifier` have the same count, so nothing is added). Its `Update` is
RVA `0xb9f000`; the read at `0x140b9f047` is the whole contract:

    140b9f047  mov   0x1431bd160,%rcx    ; the database singleton
    140b9f04e  movss 0x58(%rbx),%xmm0    ; goalSpeed
    140b9f056  je    0x140b9f070         ; no database: xmm0 unchanged
    140b9f05e  movss 0x54(%rbx),%xmm3    ; direction
    140b9f063  mov   0x50(%rbx),%r8d     ; state, an int
    140b9f06d  call  *0x8(%rax)          ; slot 1: Query(context, state, direction, goalSpeed)
    140b9f070  movss %xmm0,0x5c(%rbx)    ; speedOut

The singleton `0x1431bd160` is written at start-up and shutdown and read here and
nowhere else. Its class, `BSSpeedSamplerDBManager` (vftable `0x141988548`), has two
slots -- a destructor `0x140bc1420` and the query `0x140bc0e30` (RVA `0xbc0e30`) --
over the interface `BSISpeedSamplerDB` (vftable `0x141988530`, slot 1 pure). The
query searches the second float of a point and interpolates the first.
Those offsets alone do not establish which float was first on disk.

**1.7.104:** `Update` (AE ID 63306, RVA `0xbbba20`) calls manager slot 1
(ID 63823, RVA `0xbdd870`). The project reader (§4.3) loads `{x, y}` in
file order. The query therefore maps **desired speed Y → blend input X**:

1. Find the project and the exact `iState` key. A miss or empty table
   returns `goalSpeed`.
2. Select one heading: exact match or the next higher direction, wrapping
   to record 0 past the last. There is no blending between records.
3. Binary-search the points by `y` in their original order. Start with
   inclusive bounds `0` and `count - 1`, round the midpoint down and stop
   on equality. Otherwise use the insertion index. Do not sort by `y` or
   select the first equal value: some records have reversals or plateaus.
4. An index past the end returns `goalSpeed` unchanged. Otherwise `hi` is
   the selected point and `lo` its predecessor, or `(0, 0)` at index zero.

       width = y_hi - y_lo
       t = abs(width) > FLT_EPSILON ? (y_hi - goalSpeed) / width : 1
       speedOut = (1 - t) * x_hi + t * x_lo

The arithmetic is single precision. `FLT_EPSILON` is `2^-23`, not .NET's
`float.Epsilon`. A degenerate segment returns `x_lo`. No sweep offset is
applied at runtime.

The [native sampler comparison](../tools/hksim/native_speed.py) runs the
modifier's virtual update and the manager query, including the project
lookup, with reconstructed array descriptors. `--stock` exercises all
49 blocks, querying each stored Y and the midpoint from its predecessor
(origin for the first), plus heading, range and missing-key controls.
The synthetic block includes signed and adjacent large INT32 keys and
three copies of key 7. The search stops at the matching midpoint, even
for repeated state keys. `SpeedProjectBlock.Sample` implements this
runtime rule; `Entry` is still a first-match lookup for editing.

**Keep the exact input words when comparing runs.** On `DefaultFemale`,
state 16, heading `0.05f`, adjacent goal values `140.0443878173828`
and `140.04440307617188` return `156.5` and `999.5` respectively in
1.7.104. Sending a decimal approximation of the double-precision
midpoint can change which float reaches the query. The differential
test transfers the actual input and output words from the native node.

**Gameplay check.** For `DefaultFemale`, state 0, direction `0.99648553`
wraps to forward. A goal of `47.662605` produced `76.343407` at modifier
`+0x5C`. Changing point 3's `x` from `76` to `70` with `y` unchanged
produced `70.80129` for the same goal. The inverse lookup reproduced all
2,440 original results in the preview trace and 2,186 results after loading
the edited file in a fresh session. These checks cover the modifier output;
whether the active ladder consumes it is a separate question (§5.1).

### 4.3 The load path

The three path fragments are `BSFixedString` globals filled by static initialisers:

    0x1431c67e0   "MESHES/SPEEDDATA/"
    0x1431c67f0   ".SPD"
    0x1431c67f8   "Meshes/SpeedDataSingleFile.txt"

The merged file is read **ungated** inside the manager's constructor, at RVA
`0xbc08af`, which opens the global and parses the first line with radix 10 into a
`u16`, the dirlist count. The per-project loader, RVA `0xbc0c20`, is the gated one:

    140bc0c4b  cmp   %dil,0x1461a86(%rip)   ; bUseSpeedSampler
    140bc0c52  je    0x140bc0e09            ; off: return false
    140bc0c71  call  0x140bc1480            ; an entry already loaded?
    140bc0cc0  call  0x14018a900            ; else "%s%s%s/%s%s" -> MESHES/SPEEDDATA/<...>.SPD

This shows a gate on the lazy `.SPD` load; the game ships no `.SPD`. The manager's
storage `0x14315c9d0` is created in the same start-up routine as the animation text
data managers (`0x140541b80`) and referenced from exactly nine places: four start-up
and shutdown, five its own constructor and destructors, and `0x140bb0e2b`, the one
caller of the gated loader.

**1.7.104:** the manager constructor (AE ID 63820, RVA `0xbdd260`)
calls the project reader (ID 65209, RVA `0xc42590`) at RVA `0xbdd525`.
The first four-byte read targets the start of the point and the next
targets `+4`. There is **no swap** between disk and memory.

### 4.4 Nothing writes a table

Over the unwrapped `.text` (7,232,505 instructions, every RIP-relative reference
resolved), the references to the three globals, the storage, the singleton and both
vftables are: the initialisers and exit destructors of the strings, the two loaders,
construction, destruction, and the read in `Update`. The vftable has no method that
adds a sample or writes a file; no format string sits beside the path strings. The
sampler that recorded the shipped file was a tool outside the executable, so its
habits -- the 0.0404 lag and the 324.5 sweep (§6.1) -- are not the engine's.

### 4.5 The graph names the movement type, and the game reads the answer back

**The name table.** The engine keeps a lazily-built table of `BSFixedString`s
at `0x1420f6370`, filled by `0x14021f300` in a fixed order, and reaches each by
slot. The slots this document needs, read off the filler's `lea 0x<slot>(%rbx)` /
`lea <string>(%rip)` pairs:

    +0x500  VelocityZ      +0x508  Speed        +0x510  TurnDelta
    +0x518  Direction      +0x520  SpeedSampled +0x528  HorseSpeedSampled
    +0x568  bAnimationDriven               +0x570  bAllowRotation

A common access is `call <accessor>` followed by `lea 0x<slot>(%rax)`.
Other names can have independent globals; see [animation variables](animation-variables.md).
`Speed`,
`TurnDelta` and `Direction` are taken at `0x140669b4b`, `0x14069db8a`/`0x14069df48`/
`0x14069e011` and `0x1407b2000`/`0x1407b21f0`/`0x1407b2400` -- actor-to-graph
channels. `SpeedSampled` and `HorseSpeedSampled` are taken at one site each,
`0x1402188d6` and `0x140218974`, inside `0x1402187a0`.

**The copy channel.** `0x1402187a0` (called from the graph manager's set-up,
`0x140213580`, `0x140214900`, `0x140214bd0`) allocates two 0x28-byte objects, gives
each the name from the slot, and stores them into the holder's channel array. Their
class is `BSTAnimationGraphDataChannel<Actor, float, ActorCopyGraphVariableChannel>`
(vftable `0x141789bf0`, over `BSAnimationGraphChannel` at `0x141789af0`). The
channel's poll, `0x14021a3c0`, calls `0x1407b25c0`, which is the holder's virtual
`+0x80` -- the float getter beside the bool getter `+0x90` that `bAnimationDriven`
uses -- with the channel's name and a pointer to a local, and stores the result at
the channel's `+0x18`. So each frame the actor holds a copy of what the sampler
answered. A second site, `0x14072ad0f`, registers `HorseSpeedSampled` the same way
on another owner. What reads the copy was not traced.

**`iState_` at load.** The strings `"iState_"` and `"iState"` are `BSFixedString`
globals `0x1431c6810` and `0x1431c67a0` (static initialisers `0x1400dd130` and
`0x1400dc7e0`), beside the speed table's own globals. `"iState_"` has one user,
`0x140bc5890`, called from `0x140bc2970`, called from `0x140bb0800` -- graph load. It
walks the graph's name-to-index map (24-byte entries: name, index, next), and for
each name longer than `"iState_"` whose prefix matches (`strncmp` through the import
at `0x141750198`, length `7`) it builds a new string from the rest of the name
(`0x140cec5d0` on `name + 7`), reads the variable's initial value
(`0x40(%rbp) -> +0x10 -> [index*4]`, negatives clamped to 0), keeps the running
maximum at `+0x48`, and appends a 0x208-byte node holding the suffix and the value
to a list on the graph object. That list is the engine's `state id -> MNAM` table.

**`iState` at run time.** `"iState"` has three readers. `0x140bada60` and
`0x140badbf0` (called from `0x140c2a580`/`0x140c2a5b0`, Havok-side, beside the
sampler) are the tagging generator's and the state manager's own lookups of the
variable they write. The engine's is `0x140bb3b20`: it takes the graph's variable
table (`0x140bc2920`), hashes `"iState"` (`0x140cc8460`), finds its index in the
graph's map (`0x98`, bucket count `0x7c`), reads the current value from the values
array (`0x10(%rdi)[index]`), bounds it against a count at `+0xf8`, and copies the
string at that index of an array at `+0xe8` into the caller's out parameter
(`0x140cec820`). Its only caller is `0x1405415c0`, a 48-byte wrapper, whose callers
are `0x140694130` -- a holder virtual, called through a vtable -- and
`0x14069ba40`.

**Applying the movement type.** `0x14069ba40` asks the holder for its graph manager
(vtable `+0x10` at `this+0x38`), locks it (`0x1401949b0`), picks the active graph
(index at `+0xb0`), calls `0x1405415c0` for the name, unlocks, and if a name came
back looks it up in a hash map by `0x14038c710` (a `0x140cc8460` hash and a probe)
and, on a hit, calls `0x14069b860(actor, movementType, arg)`, which reaches the
movement controller (`0x1406ab320`, `0x140661970`). Its callers are the actor's
update `0x140687a80` (4,128 bytes, from `0x140727d70`), `0x14069b6b0` (six
callers, the state changes) and `0x1406a2690` (four). None of them writes
`iState`; the direction is graph to engine.

**`MTState`.** The event name has a handler class, `MTStateHandler` (vftable
`0x1418ba118`, registered through `AutoRegisterCreator<MTStateHandler,
BSTCreateFactoryManager<BSFixedStringCI, IHandlerFunctor<Actor, BSFixedStringCI>>>`
at `0x1418bc380`). Its functor, `0x1407ba940`, is 48 bytes: take the actor's
process at `+0xf8` and, if there is one, call `0x140713080(process, 1)`, a 32-byte
setter. It marks the process; the next update above does the reading. Seven graphs
raise the event: the two humanoid masters, both `horsebehavior.hkx`, the dragon,
the vampire lord and the werewolf.

**The join is `MNAM`.** The suffix kept at load is matched against the movement
type's name field, and the masters bear it out: 101 of the 103 `iState_` suffixes
the root graphs declare are an `MNAM` exactly, case-insensitive, and the two that
are not (`CombatSpider_MT`, `CowSiwmDefault`) name no record. Editor ids are never
read.

## 5. The graph side

### 5.1 The sampler

    BSSpeedSamplerModifier
        state      <- iState
        direction  <- Direction
        goalSpeed  <- Speed
        speedOut   -> SpeedSampled | SampledSpeed | HorseSpeedSampled

The output variable is what the ladders read: 1,037 parametric blends over 38
projects bind `blendParameter` to it. Match the name off the sampler, not by regex,
and resolve variable indices **per file**: each packfile has its own table.

41 of the 49 actor projects carry the modifier. The 8 that do not — the flame and
storm atronachs, the chaurus flyer, the dragon, the dragon priest, the ice wraith,
the wisp, the witchlight — cannot consult a table however it is filled, and the
game ships one for each anyway. Two more (netch, slaughterfish) run their ladders
on `SpeedDamped` and raw `Speed`; their sampler still writes, and the actor's copy
still reads.

### 5.2 Ladders and compasses

A locomotion state is a **compass** — a blend over the eight headings, children at
0.125 apart, each arm a **ladder** — a synchronised parametric blend whose children
sit at the movement type's speeds (the bottom rung is the walk clip stretched to a
near-standstill, a rigging convention). `SpeedSampler.FromProject` walks a project
to its ladders; `SpeedLadder.FromBlender` reads a ladder's rungs and resolves each
child's clip through the animation cache for its travel and duration.

### 5.3 Which compass serves a key

Where a tag or a manager row writes the key, the compass is the one under it.
Where an expression writes it, the compass is under the subtree the expression sits
in (`StateExpressions.GovernedBy`). Where the key is the initial value, it is the
compass the graph plays at rest. Where none of that decides — the perk stances, the
attack states, the layered cases — the graph is **driven into the state** (§8) and
whichever sampler-fed ladder is live beside it is the key's.

## 6. The curve

The blend is time-synchronised: Havok interpolates the children's root-motion
translation and their duration as two independent linear ramps. For rungs
`(w_i, V_i, d_i)` and `x` between rungs `a` and `b`:

    u = (x - w_a) / (w_b - w_a)
    y = |V_a + u (V_b - V_a)| / (d_a + u (d_b - d_a))

clamped to the first rung's speed below `w_0` and the last's above `w_n`. Travel is a
vector: a heading between two arms mixes two directions, and collapsing to a
magnitude first overestimates by up to 8%. A quotient of two linear ramps is a
hyperbolic arc, which is why the shipped curves look like acceleration ramps and
why every chord model came in short. Between clips of equal duration a segment is
exactly straight; the curvature is the duration mismatch and nothing else. A pose
that carries only part of its root motion in the ladder — a blend with a standing
idle — delivers that share of it (the daedra's half).

`SpeedLadder.Evaluate(x)` models this **forward** response. Reconstructing the
shipped points from root motion loses precision because the animation cache
stores six significant digits. Replaying a query from the stored speed points
does not have that limitation.

### 6.1 Two things the shipped file has that the engine does not

**A 0.0404 offset in x** (§6.2). Solving the shipped points back through the law,
the sampler recorded the response at `x - 0.0404` while storing `x` — a lag of the
tool that wrote it, constant within a block and slightly different between blocks.
The query applies none. `SpeedLadder.Tabulate` keeps it for reading the shipped
file; the generator does not use it.

**A sweep that stops at x = 324.5** on 74 of 86 entries, below the run speed of
47 of them. This is a limit on the authored blend input. For a monotone curve,
the runtime passes requests through above the last **y**, which can differ
substantially from 324.5.

### 6.3 A cache numbered against another character

A clip's root motion is found through the number the cache gives the clip, which is a
slot in the character's animation list -- when the cache was written against the
character it ships with. `HorseProject`'s was not: its clips are numbered up to 88
and its character lists 51 animations. Reading a clip's motion at the slot the
character lists its animation at then reads another animation's: the horse's
`WalkForward` came out as `TrotForward`'s 182.344 units, its `RunForward` as zero,
its `SprintForward` as nothing, and the horse looked damaged. Read at the cache's own
numbers the walk travels 137.62, the run 212.32 and the sprint 334.60, the rungs
deliver their weights exactly, and the rebuilt table holds all 289 of the horse's
shipped points.

`WerewolfBeastProject` is the same case inside the list: 25 clips are numbered past
its character's 99 animations, and not one of the 175 numbered inside it plays the
animation listed there -- its `StandingIdle` sits at `WW_JumpLand`'s slot. Read
through the character it held 26 of its 230 points, with arms recording no travel;
read at its cache's numbers it holds 217.

`ActorProject.MotionOf` reads a clip's motion at the cache's number whenever the
character's animation at that number is not the one the clip plays, and the clip's
name belongs to one generator. The second condition matters: the cache holds one
entry per name, and the humans have two generators called `Bow_RunStrafeRight`, one
playing the strafe and one the forward run -- read for the other, the entry took their
bow ladder from 135 points to 19. Those shared names are the humans' only three
disagreements in 2,520 clips. With both caches read at their own numbers no creature's
shipped table is described better by its rung weights than by its cache
(`CacheDamageTests`): the cache is the input, and a block built from it is the engine's
honest reading of it.

## 7. Authoring a creature: the movement type

The engine pairs the table with the movement type through one string, and the two
records must be authored together.

### 7.1 The record

A `MOVT` record carries an editor id, an **`MNAM` name**, and the speeds:

    ForwardWalk  ForwardRun     the speed along each heading
    BackWalk     BackRun        walking and running
    LeftWalk     LeftRun
    RightWalk    RightRun
    RotateInPlaceWalk / RotateInPlaceRun / RotateWhileMovingRun   yaw rates   (SPED)
    Directional / MovementSpeed / RotationSpeed                   anim-change thresholds (INAM, §7.5)

**`MNAM` is the join.** The root behaviour graph declares `iState_<MNAM>` with the
state id as its initial value, and the engine matches the suffix against `MNAM`
(§4.5). An editor id is never read. The two shipped mismatches — a misspelt
`CowSiwmDefault`, a `CombatSpider_MT` no record backs — make those states resolve
to no movement type in the game.

### 7.2 Where the numbers come from

`MOVT` is authored *from* the animations, and the ladder's arms are placed at its
values. So for each heading:

- **walk** = the delivered speed of the walk clip on that heading's arm,
  `|travel| / (duration / playbackSpeed)`, from the cache's root motion;
- **run** = the delivered speed of the run clip on the same arm.

For a creature with one compass, that is eight numbers read off eight clips, and
`SpeedLadder.FromBlender` produces them (`SpeedRung.Delivered`). A creature whose
graph has no lateral clips (the chicken) records 0 for the sides.

**The three rotation rates are not measured from anything.** `RotateInPlaceWalk`,
`RotateInPlaceRun` and `RotateWhileMovingRun` are degrees per second, and over the
107 shipped records they take 17 values, almost all of them 45, 90, 120, 135, 180,
270 and 360, with a few fractions of those (22.5, 33.75, 84.375). Set against the
turn clips' own root yaw over duration -- the cache records it, `ClipMovement.Turn`
reads it, 43 projects have such clips -- they do not agree: the bear's looping turn
yaws at 79°/s against a record of 120 and 180, the chicken's at 216 against 84, the
sabre cat's at 150 against 240, and the wisp has no turning clip at all against
360. Where they coincide (the troll, the netch, 180 for 180) it is the round number
that coincides. Turning is driven by the controller -- the graph blends its turn
clips on `TurnDelta`, and the humanoids' turn clips carry no root yaw -- so the
rate is a gameplay constant capping how fast the controller may yaw the actor. Pick
it by feel from the family the creature belongs to: a walk value at or below the
run value, a moving value at or above it, 90/180/180 for a humanoid, 180/270/360
for a bounding quadruped, 0 for the moving rate where the creature does not turn
while running (the bow drawn, the blocking stance, the flame atronach).

Authored this way, the table is the identity along every rung and departs from it
only between gaits (§6), which is the smallest table a creature can have.

### 7.3 Wiring the record

- one `MOVT` per locomotion state the graph can write `iState` at (§3.1); the
  `MNAM` must equal the `iState_` suffix, case-insensitive;
- the race's six base movement defaults name the types the actor has when the
  graph names none — the walk default at least; a graph that writes its own sprint
  and swim keys needs no race link for them;
- a new state needs its `iState_` constant in the **root** graph, with the id
  unique within it; the humanoids reserve 0–17 and 60–63, the shared quadrupeds
  ten per species alphabetically (bear 0, cow 10, deer 20, ... wolf 100).

The library takes the records as `HKSK.Records.IGameRecords` and does not open plugins;
SKAssets reads them from a load order through Mutagen (`GameRecordReader`), and writing
one is the same API in the other direction.

### 7.4 `iState` and `iState_<MNAM>`: the protocol between a graph and the engine

Two variables with similar names do two different jobs, and authoring a creature
means writing both correctly.

**`iState_<MNAM>` is a declaration.** It is an integer variable in the project's
**root** behaviour graph whose name is the `iState_` prefix followed by a movement
type's `MNAM`, and whose **initial value** is the state id the graph will use for
that movement type. It is never read by the graph and never bound to anything: it
exists so that the engine, at graph load, can build a table of `state id → MNAM`
from the variable names (§4.5). One per movement type the creature can be in.

**`iState` is the current state.** It is the integer the graph *holds* at one of
those ids, and it is the graph's responsibility to hold it there. The engine reads
it, never writes it, and does two things with the value: it looks the id up in the
table above and applies the movement type of that name to the actor, and it hands
the same id to `BSSpeedSamplerModifier` as the key of the speed table. Nothing in
any shipped graph selects a generator on `iState` — it is an output, not a switch —
and reading it as a switch is the mistake that made the block set look arbitrary.

The graph holds `iState` by one of four means, and a new creature should use the
first that fits (`StateKeys` reads all four):

1. **the variable's initial value** — a creature with one movement type sets
   `iState`'s initial value to that id and is done: the chicken, the hare, the
   troll. 22 of the 41 sampled projects need nothing more;
2. **`BSiStateTaggingGenerator`** — a generator that wraps a subtree and sets
   `iState` to `m_iStateToSetAs` while the subtree is active, with `m_iPriority`
   settling which tag wins when several are active at once (the humanoid stacks
   sneak over weapon over locomotion this way). This is the right tool for a
   *stance*: sneaking, a drawn bow, blocking, a mounted state, an attack. Put the
   tag directly above the state's locomotion, and any ladder under it is that
   key's ladder by declaration (§5.3);
3. **`BSIStateManagerModifier`** — a modifier carrying rows of (state machine,
   state id) → `iState`, for a graph that wants one table rather than tags in
   many files (the spriggan, the vampire lord, the werewolf);
4. **an expression** — `hkbEvaluateExpressionModifier` writing
   `iState = iState_<MNAM>`, or choosing with `cond`, or offsetting
   (`iState = iState_DeerDefault + iMovementSpeed`, where the graph computes
   `iMovementSpeed` from `Speed`). This is how a graph changes movement type by
   *speed* rather than by stance: the deer walks in one type and runs in another.

Rules the engine imposes, each learned from a shipped creature that breaks it:

- **declare in the root graph.** A referenced file's declaration is not scanned; a
  shared template that declares a species' constants for the whole family
  (`quadrupedbehavior.hkx`) is ignored in favour of the root's, and where the two
  disagree the root wins;
- **the id is unique within the root**, and any value works; the shipped
  conventions (§7.3) are for readability;
- **the name must equal `MNAM`**, case-insensitive, or the state resolves to no
  movement type and the actor keeps whatever it had. A declared id that nothing
  writes is harmless and dead — the sampler will never be asked for it, and the
  generator writes no block for it;
- **an id written but not declared** still keys the sampler: the rider's mounted
  states are declared in the horse's file, not the player's root, so the player's
  `iState` reaches 60–63 with no movement type of its own, and the table is asked
  for those keys all the same. Declare what you write;
- **the sampler's answer goes where the ladders read it**: bind every locomotion
  ladder's `blendParameter` to the sampler's output variable (`SpeedSampled` by
  convention), not to `Speed`, or the table is consulted and ignored — the netch
  and the slaughterfish ship that way.

The minimal correct creature, then: one `MOVT` with an `MNAM`, one
`iState_<MNAM>` in the root graph initialised to some id, `iState` initialised to
the same id, one `BSSpeedSamplerModifier` bound to `iState`, `Direction`, `Speed`
and `SpeedSampled`, and a locomotion compass whose ladders read `SpeedSampled` with
their rungs at the `MOVT`'s speeds. Add a movement type by adding a `MOVT`, its
declaration, and one of the four writers above; `speedgen` then writes its block.

### 7.5 The anim-change thresholds

The `INAM` subrecord holds three floats -- a **directional** threshold in radians, a
**movement-speed** threshold in units per second, a **rotation-speed** threshold --
named in the record type for the change in the request that is large enough to be
worth changing the animation for. Measured over the 106 shipped records:

    absent                                          12   the stances and the flyers:
                                                         NPCBowDrawn, NPCBlocking, NPCMagic,
                                                         NPCMagicCasting, NPCBleedout, the
                                                         atronachs, the dragon's four
    all three FLT_MAX                               88   never
    Directional = pi/4, MovementSpeed = 100          4   WolfDefault, WolfRun, ScribDefault,
                                                         NPCHorse (the rider)
    MovementSpeed = 100 only                         2   HorseSprint, HorseSwim

`FLT_MAX` is "never": the mechanism is switched off on every creature but the
wolf, the scrib and the horse with its rider, where a heading change of 45° or a
speed change of 100 u/s crosses it, and the rotation threshold is never set at all.
So for authoring the answer is the shipped default -- write `FLT_MAX` three times,
or omit the subrecord as the stances do -- and the six exceptions are the only
place the field does anything. What it does there is not traced in the executable
here (the movement controller's use of the record was not read); the names and the
values say a re-selection of the locomotion animation on a large enough change of
request, and the three creatures that set it are the ones whose direction blends
are coarsest. Treat it as a tuning knob with a known safe value, not as data to
derive.

## 8. Generating the table

`HKSK.Speed.SpeedDataGenerator` writes it, SKAssets' `tools/speedgen` runs it. It is written
for the engine that reads it, not to reproduce the shipped file:

    for each project with a BSSpeedSamplerModifier:                 /* §5.1 */
        for each value s the graph can put iState at:                /* §3.1 */
            arms = the compass the graph plays at s                  /* §5.3 */
            for d in the 19 headings:
                for (x = 0; x <= max(324.5, top rung, 2 x fastest MOVT speed); x += 0.5):
                    y = §6 at x, times the pose's root-motion share
                thin at 0.5 units                                    /* the game's own greedy pass */
            emit { key = s, 19 records }

- **the keys** are the values the graph writes, not the constants it declares:
  128 blocks over the 41 projects; 76 of vanilla's 86, the other ten being the 8
  unread tables and the 2 keys no graph writes; 52 vanilla never swept
  (`FirstPerson`'s stances, the draugr skeleton's weapons, the attack states, the
  netch's sprint, the sphere's ranged stance, the horker's swim, the horse's
  sprint, fall and swim);
- **the curve** is §6 at the ladder input `x`, no offset;
- **the sweep starts at x = 0** on every heading. It covers the whole ladder,
  at least twice the fastest speed the type names and at least 324.5. Extending
  the sweep past the top rung adds a flat tail; it does not extend the range
  of reachable `y` values. Check the resulting `y` range and any reversals
  when evaluating runtime coverage;
- **thinning** is the shipped file's own greedy pass, at 0.5 units rather than its 2.

**Driving the graph into a state** (`WayInto`, `TaggedAt`) is how a key with no
ladder of its own gets its curve: from the writing node up through its states, one
entry event per level — the one that also enters the most other states on the way,
then the shortest, since raising every transition's event at once sends the player's
root through `CartExit` — each chooser on the way pinned to its state (a sync
variable, a bound `startStateId` where it can name the state, a manual selector's
index), what the chosen transition's condition asks pinned too (`iRightHandType ==
7` into the bow attack), and the clips' end triggers **held**, because the evaluator
otherwise reads the graph at rest and an attack's own clip has raised `attackStop`
by then. The reading counts only when the writer comes out active. Then the
sampler-fed ladder live beside the state is the key's — the attacks take the
weapon locomotion under them, the perk stances the bow and block locomotion — and
where none is live the pose is read flat. One rule of the choice matters: a return
event such as `pairedStop` or `PairEnd` enters the resting state of many machines
and so is shared by many levels, and is taken only when nothing else enters the
state, or it beats `HorseEnterInstant` and `MountedSwimStart` and the rider's fall
and the horse's swim never land. Driven that way, all 24 blocks the graph declares
show their own ladder, and every other placed key, 27, lands too.

Six writable keys get no block: the rider's mounted states and the first-person
camera carry no root motion, and the horse's swim clip records no travel. An
absent block is the game's own answer there, the request unchanged.

Evaluated **forward** at the shipped `x` values, the result holds 14,215 of the
16,930 shipped points on the shared blocks (84.0%). This measures reconstruction
of the authored sweep, not agreement with the runtime query. Before the horse
correction (§6.3), omitting the offset cost 171 matches and starting at zero
cost 99. The generator produces 62,526 points, 523 KB, in about five seconds.

## 9. Open

- **Bit-exact floats**: unreachable from six-digit root motion.
- **The per-block offset** (§6.1): the tool's, not explained, not needed.
- **The riekling's lateral records**: the shipped file's own anomalies
  (`docs/speed-data-research.md`).
- **Rotation rates** for `MOVT` authoring are settled as constants (§7.2); nothing
  in the assets derives them.
- **The chaurus flyer's zero table**: nothing reads it, so nothing depends on it.

## 10. Known corruption

`FalmerProjectData` declares 4 entries, 2 malformed: key `0x80000000` and key
`0x626E7572` — the ASCII `runb`, the head of a clip name written into a `u32` —
both with `n_records == 0`. A reader must tolerate them; a writer must not
reproduce them.

## 11. Method

The original 1.6.1170 analysis followed `docs/reverse-engineering.md`: from a path literal to
its loader, from a class name to its virtual table, from a variable name to its slot
in the engine's string table and the code that takes it. The unwrapped binary is not
redistributable and is not in this repository; `tools/exe-re` holds the helpers.

On 1.7.104, the reader and query were checked against disassembly and Ghidra.
WineDbg verified the call sites, the inputs at modifier offsets `+0x50`,
`+0x54`, `+0x58` and the stored result at `+0x5C`. A separate SKSE probe
recorded the original and effective results during preview, undo and cold
load. `SpeedDataTests` includes a replay of the example in §4.2 against the
shipped cache.

## 12. Tooling

- `HKSK.Cache.SpeedDataFile.Sample(project, state, direction, goalSpeed)` —
  runtime lookup **Y → X** (§4.2), assuming the sampler is enabled. Missing
  projects, states and curves pass the goal through.
- `SampleForward(project, state, direction, blendInput)` — the previous
  `Sample` calculation **X → Y** for comparing authored curves. Both methods
  are also available on `SpeedEntry` and `SpeedRecord`. File order and
  serialization are unchanged.
- `HKSK.Behavior.StateKeys` — the values a graph can put `iState` at, and by what.
- `HKSK.Speed.SpeedSampler`, `SpeedLadder`, `Compass` — a project's ladders and the
  curve law.
- `HKSK.Speed.SpeedDataGenerator` — the table (§8); SKAssets' `tools/speedgen` runs it. `Amend`
  rebuilds one project's block in place and leaves the others byte for byte, which is
  how a new creature joins a table without the rest being re-swept.
- `tools/hkmeasure` — runs a graph inside Havok's own runtime, for measured answers.
