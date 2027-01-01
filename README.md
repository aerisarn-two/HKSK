# HKSK

Reads and edits Skyrim's Havok animation projects as one thing.

A project's definition is scattered across files that restate each other — some
Havok packfiles, some plain text, none of them self-describing — and nothing in
them says how they line up. HKSK gathers them, exposes them as a single model,
and keeps them consistent across an edit. It uses
[HKX2](https://github.com/aerisarn-two/HKX2Library) for the Havok side.

```csharp
var cache = SkyrimCache.Load(@"Data\meshes");
var chicken = cache.OpenActor("ChickenProject");

foreach (var clip in chicken.Clips)
    Console.WriteLine($"{clip.Name} plays {clip.Slot?.StoredName}, travels {clip.Slot?.Motion?.Travel}");

var slot = chicken.AddAnimation(@"Animations\NewIdle.hkx");
chicken.AddClip("NewIdle", slot);
chicken.SetRootMotion(slot, motion);

cache.Save();
```

## What a project is made of

The **Havok side** is authored in the Creation Kit:

| File | Holds |
| --- | --- |
| `<name>project.hkx` | the character files — and in Skyrim, nothing else |
| `characters/<name>.hkx` | the skeleton, the behaviour graph, and the animation list |
| `behaviors/*.hkx` | clip generators: name, animation, speed, crop, triggers |

The **cache side** is generated, and is what the game actually reads:

| File | Holds |
| --- | --- |
| `animationdatasinglefile.txt` | every project's clips, and its root motion |
| `animationsetdatasinglefile.txt` | each creature's attack and idle sets — **`docs/animation-set-data.md`** |
| `speeddatasinglefile.txt` | what speed each actor really moves at, per state — **`docs/speed-data.md`** |
| `animationdata/`, `animationsetdata/` | a pre-DLC snapshot of the same, split per project: 39 projects, and 204 of its 813 sets differ from the single file |

The cache exists so the game can answer "how far does this animation travel?"
and "what events does this clip fire?" without loading the animation. That
duplication is the whole difficulty: the two sides can disagree, and the game
believes the cache.

## Two kinds of project

A project carries a clip cache **if and only if** it has animation set data —
the same 49 on both sides of the shipped game, in both directions. The other 380
are doors, windmills and puzzle pillars, and they carry a file list and nothing
else: no clips, no root motion, no sets, in any of them. Their packfiles are not
even under `actors/` — a door lives beside its door.

So there are two types, not one with everything nullable:

```csharp
CacheProject           // what both have: a name and a file list
├── ActorProject       // animations, clips, root motion, sets, editing, FBX
└── PropProject        // the file list, and that is all
```

`cache.Open(name)` returns whichever it is; `cache.OpenActor(name)` returns null
for a prop, which is usually what a caller wanting animations means.
`cache.Actors()` and `cache.Props()` enumerate each kind. Because the hierarchy
is closed, `AnimationExchange` takes an `ActorProject` and cannot be handed
something it has no way to serve — what used to be a runtime failure is now a
compile error.

A prop can become an actor, but only by saying so:

```csharp
var actor = cache.PromoteToActor(prop, character);
```

which also creates the set-data entry, because a cached project without one is
half-made. That used to happen silently as a side effect of adding a clip.

## The rule everything rests on

> **A clip's cache index is the position of its animation in the character
> file's animation list.**

Nothing states this in either file. It is what ties a clip to its root motion,
and it is why editing by hand goes wrong.

Two consequences:

- **Root motion belongs to an animation, not a clip.** The chicken's
  `Forward_Walk` and `Forward_WalkSlow` share one `WalkForward.HKX` and one
  motion block.
- **Inserting an animation renumbers the cache.** Every clip and every motion
  block above the insertion point silently repoints one animation off.
  `AddAnimation` therefore appends, and `RemoveAnimation` renumbers clips and
  motion blocks in the same step.

The numbering is positional, not a dense sequence: the chaurus lists 42
animations and uses 40 indices, leaving 27 and 29 unused because no clip plays
its two sleep animations.

This was derived from the shipped game rather than from documentation, and is
checked against it. Of the 49 projects that carry a cache, 44 agree on every one
of their clips; across all of them the rule holds for 10,318 of 10,556 clips.
The five that disagree are Bethesda's own drift — the horse and the werewolf are
numbered against animation lists longer than the ones their character files now
carry, at a constant offset — which is why `ConsistencyReport` separates
`Drift` from `Error`, and why the numbering is preserved rather than
recomputed. Recomputing it would "fix" those five into disagreeing with the game.

## Checked against the behaviour graphs too

The character file and the behaviour files are independent witnesses, so the
cache is checked against both. Against the behaviours, across all 10,556 clips
that have a generator:

| What the cache restates | Agreement |
| --- | --- |
| playback speed | 10,556 / 10,556 |
| crop start and end | 10,556 / 10,556 |
| every generator is cached | 10,550 / 10,550 |
| event list | ~92% reproduce exactly |

Speed and crop are copied verbatim, so `ConsistencyReport` treats any difference
as drift worth reporting. Nothing goes missing in the direction that would
matter — every generator the behaviours define is in the cache. The 41 cached
clips with no generator are clips from graphs shared with other projects.

### Editing one

`GraphEditor` is the writing side of the same reading: one behaviour file's events
and variables, and the states, transitions, clips, blends and modifiers under its
state machines.

```csharp
var editor = new GraphEditor(HavokFile.Load(@"behaviors\quadrupedbehavior.hkx"));

var machine = editor.StateMachine("CatIdles", randomStartEvent: "catNextIdle");
var lick = editor.State(machine, "Lick",
    editor.Clip("Lick", @"Animations\Lick.hkx", triggers: ("catNextIdle", 0f, true)));

editor.Transition(lick, "catNextIdle", scratch, editor.Effect("CatBlend", 0.2f));
editor.Wildcard(machine, "idleStop", lick, condition: "Speed < 1");
```

What it writes is what a Bethesda graph holds, field for field, and those are not
Havok's defaults: a transition with no condition carries the flag that disables its
condition, a wildcard the local-wildcard flag, a clip a binding index of -1, a
parametric blend the sync and parametric flags, a variable a role of nothing. A state
added this way is indistinguishable from one the exporter wrote. Nothing is saved
here; the caller saves the file, and `AnimationDataGenerator` brings the cache's clips
up to date with what the graph now reaches.

`m_animationBindingIndex` is `-1` on every generator in the game, which rules out
the obvious alternative explanation for where the cache index comes from.

### The event list is derived, not copied

A clip's events come from two places at once — the animation's annotation track
and the generator's triggers — merged in time order:

- annotation times are kept as-is but **clamped to the clip's playing length**,
  `(duration - crops) / playbackSpeed`. The bear's walk has a `FootBack`
  annotation at 1.4 in an animation that, at speed 1.5, finishes at 1.1111 — and
  the cache says 1.1111.
- a trigger marked relative to the end of the clip lands at that same playing
  length plus its local time (the chicken's `clipEnd` at `-0.009` becomes
  6.65767).
- an annotation's text is stored as **the longest prefix that names a behaviour
  event**. The chicken keeps `SoundPlay.NPCChickenScratch` in full because that
  is an event of its graph; the atronach's `SoundPlay.NPCAtronachFrostAttack` is
  not, so it is stored as `SoundPlay`.

Those rules reproduce 92% of the game's clips exactly. The remainder needs finer
rules still, and some of it is drift. So event lists, like cache indices, are
**preserved rather than regenerated** — the library will not overwrite generated
data it cannot reproduce.

## The split files shipped with the game are stale

`animationdatasinglefile.txt` is the source of truth. The per-project files under
`animationdata/` are a pre-DLC snapshot and **must not be merged as they stand**:

- the listing names 328 projects where the merged file carries 429 — the 96
  Dawnguard and Dragonborn creatures are missing outright
- nine more, including the dragon, draugr, falmer, horse and both player
  characters, carry fewer clips and indices numbered against older animation lists
- `ShoutImod.txt` is listed with no file behind it

318 of the 329 that are present are byte-identical to their merged counterpart,
so the staleness is confined — but merging the shipped copy would roll the game
back.

`SplitCache` still handles the split form as a first-class representation, so it
can be written out, edited or authored fresh, and merged back:

```csharp
cache.Split(@"out");                                  // merged -> split
var rebuilt = SkyrimCache.FromSplit(@"out", out var issues);
```

Order follows the two `dirlist.txt` files, which is the only record of it, and
`issues` reports anything unaccounted for rather than dropping it quietly.
Splitting the shipped cache and rebuilding it reproduces both merged files
byte-for-byte.

## FBX, with events and root motion

[HKFBX](https://github.com/aerisarn-two/HKFBX) converts a single animation
between hkx and FBX. It deliberately does not know where root motion comes from —
Havok keeps it apart from the skeleton, and `SampledAnimation.RootMotion` is
supplied by the caller. In Skyrim it comes from the cache, which is what this
library knows, so the two halves fit:

```csharp
var exchange = new AnimationExchange();

// Out, carrying the cache's root motion and the animation's events.
exchange.ExportAll(chicken, @"out\chicken");

// ...and back, as new animations with clips over them.
var results = exchange.ImportAll(chicken, Directory.GetFiles(@"out\chicken", "*.fbx"),
    path => new ImportOptions
    {
        StoredName = $@"Animations\{Path.GetFileNameWithoutExtension(path)}.hkx",
        ClipName   = Path.GetFileNameWithoutExtension(path),
    });

chicken.SaveCharacter();   // the animation list lives in the character .hkx
cache.Save();              // the clips and root motion live in the cache
```

Both saves are needed, and they are separate files. `AddAnimation` changes the
character packfile's animation list; the clips and motion blocks are in the
cache. Saving one without the other leaves the cache pointing at slots the
character file does not have, so `ConsistencyReport` reports an
`unsaved-animation-list` error while that is true.

Importing **replaces** when the stored name matches an existing animation, which
keeps the slot and therefore every clip and motion block already pointing at it.
Otherwise it **appends**, for the same reason `AddAnimation` does.

An animation is written over a template file, which is where everything a converter
does not model comes from -- the binding, the reference frame, the annotations. The
annotations are the animation's **events**, so which template it is matters: its own
file, when a clip is being replaced, and its events are moved to the same fraction of
the new clip's length, in the packfile and in the cache. A sabre cat's 1.83 second
attack replaced by a 1.46 second one would otherwise keep an `attackStop` at 1.8,
past the end, where it never fires and the actor never leaves its attack state. A
template that is some *other* animation's file -- what an animation new to the
project borrows -- brings that animation's events, a `HitFrame` on a walk, and they
are dropped.

The shape is the template's too, unless the template was bound to another creature's
rig: a creature made from another keeps its animations as the files new ones are
written over, and a 46-bone rig's clip written to a 64-track shape has the wrong bones
under 46 of them. Where the scene holds exactly the project's rig, the rig is the
shape.

Batches report per file rather than throwing, so eighty imports with three bad
files still import seventy-seven and name the three. `StoredName` and `ClipName`
describe one animation, so passing them to a batch is refused rather than applied
to an arbitrary member of it — use the overload that takes a function.

### Where root motion lives

**Animation-driven actor travel comes from AnimationData.** The agent samples
the movement block selected by the clip name and the cache's own index. The
skeletal root and Havok's extracted-motion track are separate. Of 6,126
animations in `Skyrim - Animations.bsa`, 13 dragon animations have an embedded
reference frame. Removing it in the native differential check left all 1,344
movement requests identical. See [the experiment](docs/animation-data.md#44-differential-check-on-17104).

FBX has nowhere to put that, so exporting drives the root bone with the cache's
motion — an animator has to see the travel. Importing therefore finds it twice,
once as the root's animation and once as root motion, so the exchange takes it
back off the root before compressing. The imported animation looks like a
Skyrim one: root at the origin, travel in the cache, counted once.

`ImportRootMotion` controls whether the **cache** is updated. It does not decide
whether the animation is left carrying motion it should not have — that is
always removed. A reference frame inherited from the template animation is
dropped for the same reason.

Two more things worth knowing:

- **Events default to the animation's own annotation track**, which is what
  round trips. `EventSource.CachedClip` exports what the game actually fires —
  annotations *merged with the behaviour's triggers* — which is useful to look
  at but must not be imported back, or the triggers become annotations and fire
  twice.
- **Re-importing densifies root motion.** FBX stores per-frame curves, so a
  motion block that went out as one endpoint key comes back with one key per
  frame. The displacement is unchanged — a chicken turn of exactly π/2 comes back
  as π/2 — but the file grows.

**An import is written uncompressed** by default, as `hkaInterleavedUncompressedAnimation`:
the imported samples exactly, written and read back with nothing but the packfile
serialiser (`HKSK.Havok.UncompressedAnimation`). `ImportOptions.Compression =
AnimationCompression.Spline` compresses as the game's own animations are, smaller and
lossy. Everything that reads an animation -- the export, the event derivation, a
template's track layout -- reads either.

Exporting a game animation still needs `mopper.exe`, and so does a spline import,
because Havok's spline codec is proprietary and this is the only credible
implementation of it. It is a Win32 binary and runs under Wine off Windows.

## The third cache file

The cache is three files, not two. Beside the animation data and the animation set
data the game ships **`meshes/speeddatasinglefile.txt`** — binary after a text
dirlist, 49 projects, a `(state, direction, goal speed) → speed` table for
`BSSpeedSamplerModifier`. It is gated on `bUseSpeedSampler`, which the executable
defaults to **1**, so the data is live and not, as it first appeared, dormant.
In [machine replay](tools/hksim/README.md#state-local-modifiers), `speedCache`
selects the merged file and `machine.speedWrites` shows when the sampler
publishes each result relative to the child animation updates.

A creature's speed is written down twice — in its RACE `MOVT` record and in its
animations' root motion — and those are meant to agree, because `MOVT` is authored
from the clips and the locomotion blender's rungs are placed at the `MOVT` values.
They drift, because `PlaybackSpeed` sits between them and gets changed without the
record being revisited. **This file is the measured difference.** For a correctly
authored creature it is the identity; the chicken's run says 251.94 and delivers
403.10, because the clip plays at 1.6.

`SpeedDataFile` reads it, writes it back byte for byte, and answers the engine's
query. `SkyrimCache` picks it up from the meshes folder and saves it with the
other two.

```csharp
var cache = SkyrimCache.Load(meshes);
float actual = cache.SpeedData!.Sample("DeerProject", state: 20, direction: 0f, goalSpeed: 300f);
```

`SpeedLadder` computes the same curve from the animations instead of reading it, which
is what a generator needs and what tells you whether a creature is authored correctly:

```csharp
var actor  = cache.OpenActor("SphereCenturion")!;
var blend  = actor.Behaviors.SelectMany(b => b.File.All<hkbBlenderGenerator>())
                            .First(b => b.m_name == "MT_Forward_Blend");
var ladder = SpeedLadder.FromBlender(blend, actor);

ladder.Evaluate(324.5f);        // what the creature does when asked for 324.5
ladder.Rungs[1].Delivered;      // what that rung delivers, against its own weight
```

A rung's `Weight` is what the movement type claims and `Delivered` is what the clip
does. Equal means correctly authored; the gap between them is what the table records.

A whole table can be generated from the game's other assets — the behaviour graphs,
the animation cache and the masters' movement types — without reading a shipped one:

```csharp
SpeedDataFile file = SpeedDataGenerator.Generate(cache, records);
file.Save("speeddatasinglefile.txt");
```

`records` is the game's plugin data (see *The game's records* below). SKAssets' `tools/speedgen`
does it from the command line. `SpeedDataGenerator.Amend(cache, "MyCreatureProject", records)`
rebuilds one project's block in place instead, and leaves every other one as it was;
`SetDataGenerator.Amend` does the same for the set data. Against the shipped file it writes 76
of the 86 blocks the game ships -- the other ten are ones the engine never asks for -- and 52
it does not, and read the way the game reads it holds 84.0% of the shipped points within 2%. **`docs/speed-data.md`** is the specification —
the layout, the nine invariants, the closed form for the curve, how to choose `MOVT`
for an animated creature, and the open questions with what has been ruled out.

The animation set data can be generated the same way, from the behaviour graphs, the
animation cache and the masters' idle records and races:

```csharp
AnimationSetDataFile file = SetDataGenerator.Generate(cache, records);
file.Save("animationsetdatasinglefile.txt");
```

SKAssets' `tools/setgen` does it from the command line. It builds what the executable reads the
file for rather than a copy of the shipped one: every file the shipped data lists is in a
set, bar 71 killmoves the characters do not list, and the idle keys the game sends load
80% of the files the shipped idle sets hold -- most of the rest belong to keys no
transition in the behaviour takes any more. **`docs/animation-set-data.md`** §5
is the method.

## The game's records

Three inputs to the caches are plugin records rather than Havok files: the movement
types, the races, and the idle tree. This library does not open plugins. It states what
it needs as `HKSK.Records.IGameRecords` -- plain records with opaque ids, already
resolved to the load order's winners -- and a caller fills it. `SKAssets` does that with
Mutagen; `GameRecords` is a list of each for a caller that builds them by hand.

With the records in hand, one call brings all three merged files up to date for a
creature -- adding it where they do not list it yet, as an actor when a race wears it --
and leaves every other project's entries as they were:

```csharp
SkyrimCache cache = SkyrimCache.Load(meshesFolder);
CacheAmendment done = CacheGeneration.Amend(cache, "MyCreatureProject", records);
cache.Save();
```

`CacheGeneration.Regenerate(cache, records)` does every project: the animation data is
amended entry by entry, since its root motion and event lists are in no Havok file
(`docs/animation-data.md` §3), and the set data and speed table are generated whole.
Amending the shipped game's animation data changes none of its 429 entries.

What the records *mean* is decided here, because those are the engine's rules rather
than the plugin format's: `GameRecordRules.MovementTypes` names a movement type the way
`iState_<MOVT>` does, `MovementRoles` says what the races use each one for, and `Events`
reads the idle tree for the events the set data is keyed on -- which idles equip, and
which attacks the tree only chooses on the move.

## Paired animations

Killmoves, mounts and executions drive **two skeletons from one file**: a skeleton
called `PairedRoot` holding the driver's bones under `NPC` and the partner's under
`2_`, every one of the partner's prefixed. Nothing ships that skeleton — the name
appears in the paired animations and in none of the game's other 7,699 Havok files
— so it is rebuilt from the animation's own track names and the two projects'
rigs.

```csharp
var bear = cache.OpenActor("BearProject")!;
var human = cache.OpenActor("DefaultMale")!;

// Out: both skeletons in one FBX, the partner's rest pose where it is known.
exchange.Export(bear, slot, "killmove.fbx", new ExportOptions { Partner = human });

// Back: one packfile, and a slot in every project that plays it.
exchange.ImportPaired(cache, "killmove.fbx", path, [bear, human]);
```

Exporting one used to succeed and write a lie — the bear's killmove came out as 76
bear bones with no `2_` bone anywhere and 177 tracks laid onto them by position,
which is a bear playing a human's motion with three quarters of the animation
gone. Now every track gets a bone, and the round trip puts the motion back on the
bone it came from: worst case 0.0013 units, against two different bones of that
animation sitting 30 units apart.

Two things are less obvious than they look, and both are measured in
`docs/paired-animations.md`:

- **The track order is the animation's**, not either skeleton's and not the tree's.
  An FBX read back is depth first, and for the bear killmove the two orders part
  company at bone 13, so import reorders before it compresses.
- **An unshared pairing is normal.** 139 of the game's 294 are listed by a single
  project — the first-person killmoves, whose partner half is applied to an actor
  that never names the file — so nothing treats that as broken. What *is* checked,
  by `PairingReport`, is that a project listing one can play it: 294 of 294.

## Offline motion simulation

Use the [actor root probe](tools/hksim/README.md#measuring-general-runtime-coverage)
to measure managed startup across a whole extracted corpus and identify
the first unsupported operation in each project.

[`HKSK.Simulation` and `hksim`](tools/hksim/README.md) play directed clip
changes, compare synchronization choices and measure whole-skeleton motion
and skinned support points. They can start with an animation bank before a
behavior graph exists. [Live blenders](tools/hksim/README.md#live-blender-replay)
replay nested saved trees with changing weights, parameters, clip rates
and starts, including synchronized entry and reactivation. [Manual selectors](tools/hksim/README.md#manual-selectors)
retain playback when two slots refer to the same generator. Saved
[pose matchers](tools/hksim/README.md#pose-matching) map the first poses of
recovery clips to the ragdoll skeleton and select among them from external
body positions and pelvis velocity, including under selectors.
[Ragdoll control traces](docs/behavior-engine.md#ragdoll-control-tracks)
show per-bone drives, keyframe masks and track fractions both before and
after transition blending. For a saved
machine with direct clips, blender trees or a [child machine](tools/hksim/README.md#nested-machines)
with its own live trees and modifier chains,
[`events` replay](tools/hksim/README.md#machine-event-replay) selects
transitions from external events, clip cues, state notifications, timer
alarms, event counters, BOOL rising edges, [ragdoll contacts](docs/behavior-engine.md#ragdoll-contact-listeners)
and modifier exit events. Recovery can place and tilt the world track
from external ragdoll positions. Randomized counters and
[expressions](docs/behavior-engine.md#skyrim-expression-semantics) share
an explicit RNG state. Expression conditions
follow Skyrim's operator precedence and typed word reads. State-local
`BSIsActiveModifier` outputs and expression assignments are visible to later
statements in the same step. Expression events support all four send modes.
Timers, expression arrays and active flags can bind `enable` to a graph
or character BOOL. Cloned outer lists and event gates sample `enable`
[on entry](tools/hksim/README.md#state-local-modifiers).
`BSInterpValueModifier` interpolates at update using the local time step. Scalar
`hkbDampingModifier` runs once per current pose after event dispatch;
its trace includes both error terms and ordered output writes.
`hkbTwistModifier` rotates dense bone chains before transition blending. The
[engine](docs/behavior-engine.md) also supports steady-state queries.

## Fidelity

Reading and writing are byte-exact: loading and saving with no edits reproduces
Bethesda's own bytes, which the test suite checks against the shipped files. That
matters because a save rewrites the whole merged file, and anything less would
churn thousands of unrelated lines.

Getting there needs three details the format never states:

- **Floats carry six significant digits**, with three-digit lowercase exponents —
  MSVC's `printf`, so `2.39327e-006` rather than .NET's `2.39327E-06`. Checked
  against all 11,517 distinct numeric tokens in the shipped merged file.
- **Lines end CRLF**, including the last.
- **Block line counts** are recomputed from the content actually written, not
  from a formula that could drift from it.

The animation set data names animation files by a CRC-32 that is *not* the common
one — polynomial `0x04C11DB7`, reflected in and out, but with no initial value
and no final xor, over the lowercased text. Each animation contributes its folder
checksum, its name checksum, and the constant `7891816`, which is `0x786B68`:
the bytes of `hkx` reversed.

## Tests

The suite runs without game data; the tests that need it skip.

```bash
dotnet test
HKSK_CORPUS=~/path/to/extracted/meshes dotnet test   # includes the corpus tests
```

## Installing

For versions with all dependencies on NuGet.org use `dotnet add package HKSK`.
For GitHub Packages add the feed and a PAT with `read:packages`:

```xml
<packageSources>
  <add key="github" value="https://nuget.pkg.github.com/aerisarn-two/index.json" />
</packageSources>
```

```bash
dotnet add package HKSK
```

## Releasing

To publish the tested GitHub package to NuGet.org on tag pushes, register
a Trusted Publishing policy for `aerisarn-two/HKSK`, workflow `release.yml`,
environment `nuget`, allowing new packages and versions of `HKSK`.
The default NuGet profile is `aerisarn`. Set the Actions repository variable
`NUGET_USER` to override it or to enable a fork with its own policy.

## Licence

GPL-3.0. The cache format was worked out with reference to
[ck-cmd](https://github.com/aerisarn/ck-cmd), which is GPL-3.0.
