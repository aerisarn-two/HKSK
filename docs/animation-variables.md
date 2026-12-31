# The animation variables the engine reads and writes

What `SkyrimSE.exe` puts into a behaviour graph and takes out of it, by name, and
what that means for authoring a creature's or the player's behaviour. Read out of
the unwrapped executable (`docs/reverse-engineering.md` §3.10); addresses are
image-base virtual addresses from 1.6.1170 unless marked otherwise.
The **1.7.104** checks below use RVAs on Steam x64 1.7.104.0, executable
SHA-256 `30af638e6b0fa0d310985eb71e97e77bd5a0c3b22a6bf47baffcd59ed1a12ac7`.
See also [event routing](animation-events.md#1-how-a-handler-runs).

## 1. Where the names live

One source is the fixed-string table at `0x1420f6370`, filled by `0x14021f300`.
The 104 slots from `GraphDeleting` at `+0x2b0` to `PathTweenerEnd` at `+0x5e8`
mix variables, events, response-file names, payloads and languages. Earlier
slots include bones and nodes **and** `SpecialIdle_Cast` and
`SpecialIdle_AreaEffect` (`+0x58`, `+0x60` on 1.7.104). A table offset is
neither an HKX variable index nor proof that a graph needs that name.

**1.7.104: the table is not exhaustive.** AE 15908 initialises the table,
11437 returns it and 400281 is its base. Also follow independent globals,
temporary strings, channels and constructed names. The engine can use more
than one route to the same spelling. A missing variable can disable a
feature or cause a fallback. Check scripts, records, plugins, expressions,
bindings and referenced graphs before classifying a name as private.

For table-based lookups, follow the code that takes the slot (`call <accessor>`
then `lea 0x<slot>(%rax)`), and the call that follows classifies it:

| the call after the slot | what it is |
| --- | --- |
| holder vtable `+0x80` / `+0x88` / `+0x90` | the engine **reads** a float / int / bool out of the graph |
| `0x140bb66c0` / `0x140bb6790` / `0x140bb6600` | the engine **writes** a float / int / bool into the graph, at set-up |
| `0x14054b7d0`, `0x14054b7b0`, `0x14054b7f0`, `0x14054b800`, `0x14054b790`, `0x14054b660` | setters for float / int / vector / quaternion / bool / offset; follow the caller to determine frequency |
| `0x14014eeb0` | integer-related site in the original trace; do not infer a setup write from the slot alone |
| `0x140cec680` inside `0x1402187a0` | a **copy channel**: the graph's value is polled into the actor |
| `0x140cec8c0`, `0x1405381f0` | an **event name** the engine compares incoming animation events against |

## 2. Engine → graph: what the game tells the animation

Keep engine inputs distinct from graph outputs and shared state. Check which
side owns the value at the time of the operation.

**Actor identity and equipment.** On 1.7.104 the actor setup path (37982)
initialises the first six rows including `IsBeastRace`, plus the hand types.
Equipment can change later.

| variable | type | meaning |
| --- | --- | --- |
| `IsPlayer`, `iIsPlayer` | bool, int | this actor is the player. The humanoid graphs branch attacks and camera on it |
| `IsNPC` | bool | the opposite, kept separately |
| `IsBeastRace` | bool | race flag, 1.7.104 wrapper write at `+6b03ff` |
| `IsFirstPerson`, `i1stPerson`, `fIsFirstPerson` | bool, int, float | the graph is the first-person one. `i1stPerson` also chooses branches by bound start state (the bleedout) |
| `fScale` | float | the actor's scale |
| `FemaleOffset` | float | the female body's offset |
| `bHumanoidFootIKEnable` | bool | the INI setting of that name, handed to the foot-IK modifiers |
| `bLeftHand`, `bRightHand` | bool | a hand holds something |
| `iLeftHandType`, `iRightHandType` | int | the weapon type in each hand (0 hand-to-hand, 1 sword, 2 dagger, 3 axe, 4 mace, 5 two-handed, 6 two-handed axe, 7 bow, 8 staff, 9 magic, 10 shield, 11 torch, 12 crossbow) -- also the hand variables of the set data |
| `iLeftHandEquipped`, `iRightHandEquipped` | int | equipped state per hand |

For `iSync*` see §2.1. For `bIsSynced`, `bSpeedSynced` and `bDisableInterp`
see §3. They are not three setup inputs.

#### 2.0 `iLeftHandType` and `iRightHandType`: where the value comes from

The values the graphs switch on -- 0 hand-to-hand, 1 sword, 2 dagger, 3 axe, 4
mace, 5 two-handed sword, 6 two-handed axe, 7 bow, 8 staff, 9 magic, 10 shield,
11 torch, 12 crossbow -- are, for a weapon, **the `WEAP` record's animation type**:
the `DNAM` field's enum is `HandToHandMelee` 0, `OneHandSword` 1, `OneHandDagger`
2, `OneHandAxe` 3, `OneHandMace` 4, `TwoHandSword` 5, `TwoHandAxe` 6, `Bow` 7,
`Staff` 8, `Crossbow` 9, and the first nine coincide with the graph's constants
by value. That is why the weapon-selection machines bind their start state to the
variable and the set data's hand ranges use the same numbers. The other four are
not in any record: a spell, a shield and a torch have no animation type, and the
`WEAP` crossbow is 9 in the record and 12 in the graph, so the engine assigns 9 to
12 from the kind of object in the hand and remaps the crossbow so that 9 can mean
magic.

What the executable shows about the write, traced from the three sites that take
the two slots (`+0x388`, `+0x390`):

- **`0x1403e1b20`** (from `0x1403de860`) registers the two names with an initial
  value of **0** among a table of variables when a graph is set up -- the actor
  starts unarmed;
- **`0x1405b31c0`** is a propagation, not the source. It is a per-hand channel
  object (`+0xac` says which hand) that writes `bLeftHand` or `bRightHand` from
  the hand index, then asks the actor's graph holder for the variable's **current
  value** with the int getter (vtable `+0x88` into a local) and, when the read
  succeeds, hands that value to `0x140bb6790` with the global at `0x143169770`
  under a lock -- which pushes the same value to the actor's other graphs (first
  and third person share one actor). So the int "writer" seen on this name is the
  engine keeping the graphs in step;
- **`0x14066b8a0`** (from `0x1407364b0`, with the string `WarHorseMode`) rewrites
  both when mounted state changes.

The function that computes the value from the equipped object -- the one that
reads `DNAM` and yields 9 to 12 for the non-weapons -- sits above these on the
equip path and was not reached in this pass; the record-to-value correspondence
above is established by the enum identity and by the set data's hand ranges,
which name the same numbers against the same weapons. One reader of the record was found on the way, and it says how the engine
buckets the type: `0x14043a380` reads the animation type as a signed byte at
**`+0x19d` of the `WEAP` form** and folds it to a class -- 0 hand-to-hand; 1 for
1–4, the one-handers; 2 for 5–6, the two-handers; 4 for 7 and 9, bow and crossbow;
staff (8) and **any value above 9 to 12, "none"** -- to index a twelve-entry table
of settings at `0x14200d8a0`. A `DNAM` value the enum does not name is not a new
kind: it falls into the "none" bucket everywhere the engine folds the type. For
authoring, the
consequence is fixed either way: **a graph must use the record's animation-type
numbers for 0 to 8 and the engine's 9 to 12 for the rest**, and a new weapon kind
cannot introduce a new number, because the engine, not the graph, decides it.

#### 2.1 The `iSync*` variables: start-state synchronisation

These deserve more than a row, because they are the one place the engine and the
graph share *state ids* rather than facts, and because the mechanism is Havok's,
not Bethesda's.

**The mechanism.** An `hkbStateMachine` has a `startStateMode`. In the default mode
it starts in `startStateId` when it activates. In `START_STATE_MODE_SYNC` it reads
its `syncVariableIndex` variable on activation and starts in the state whose id the
variable holds; when no state has that id it falls back to `startStateId` (measured
on the vampire brute, whose initial values name no state). And a synced machine
**writes the variable back** whenever it changes state, so the variable always
holds the id of the state the machine is in. That is the "sync": several machines
bound to one variable start in matching states, a machine re-entered after an
interruption resumes where its siblings are, and anyone who reads the variable --
another graph file, or the engine -- learns the graph's current state without
knowing the machine. The field is set on machines that do not use it too, so
reading `syncVariableIndex` without checking the mode picks an arbitrary state.

**1.7.104.** Movement branches at `+6e27dc`…`+6e291b` select
`iSyncIdleLocomotion`, `iSyncTurnState`, `iSyncForwardState` or
`iSyncStrafeState` for the integer setter (32886). There are int getters
for idle, turn and sprint. `iSyncSprintState` has a bool setter at
`+6a61c0` and an int getter at `+6aec7a`, yet its HKX type is INT32.
These sites do not establish setup-only or per-frame ownership. None
of these five names is in the twelve actor channels below.

**Stock census, 1.7.104.** Follow each character's entry graph and references,
counting distinct virtual paths, not folders or unique byte hashes. C = 75
files across 46 creature projects; H = 32 files across DefaultMale,
DefaultFemale and FirstPerson. The first pair counts files declaring the
variable; the second counts machines with `startStateMode == 1` and that
`syncVariableIndex`. An ordinary binding to `startStateId` is not counted.

| Variable | Files C/H | SYNC machines C/H | Example or constraint |
|---|---:|---:|---|
| `iSyncIdleLocomotion` | 55/17 | 2/2 | Falmer and Riekling: 0 standing, 1 moving. Horse binds `DefaultBehavior.startStateId`. |
| `iSyncSprintState` | 14/20 | 4/40 | Horse: forward, jump, fall and land each use 0 default, 1 sprint. |
| `iSyncTurnState` | 49/16 | 0/2 | Engine name. The humanoid shield selectors use SYNC. |
| `iSyncTurnDirection` | 3/4 | 0/0 | Horse binds `StandingBehavior.startStateId`; no exact PE literal found. Not an alias for `iSyncTurnState`. |
| `iSyncForwardState` | 23/2 | 0/0 | Binding consumers, e.g. `mt_behavior.hkx`. |
| `iSyncStrafeState` | 0/0 | 0/0 | Engine setter exists despite no declaration in this sample. |
| `iSyncIdleState` | 0/7 | 0/4 | Dialogue idle selectors. |
| `iSyncDefaultState` | 14/0 | 14/0 | Common base-machine convention: 0 non-combat, 1 combat. |
| `iSyncWard` | 1/0 | 2/0 | Two ward machines in the creature corpus. |

**HKSK evaluator inputs.** `iSyncIdleLocomotion = 1`, `iSyncForwardState = 0`,
`iSyncTurnState = 1` mean moving, forward, not turning in the model. These
are not universal observations of a resting actor. HKSK sets them
to put a graph into locomotion (`ActiveGenerators`, `SpeedDataGenerator.StateAt`),
and they are the ones that land the speed table's declared states. `iSyncSprintState
= 1` is what the way into a sprint state pins, since the machine chooses by it
rather than by an event.

**Authoring.** Match the meaning of each state ID across all users of a
shared variable. Inspect the machine mode, bindings and actual runtime
writer before adding another writer. Do not add every `iSync*` name to a
new graph or infer engine ownership from the prefix.

#### 2.2 Channels and other movement inputs

**1.7.104 actor channels.** 37984 constructs `Speed`, `TargetSpeed`, `Pitch`,
`Roll`, `Direction`, `TurnDelta`, `PitchDelta`, `weaponSpeedMult`,
`leftWeaponSpeedMult`, `iWantBlock`, `bHeadTracking` and `TimeDelta`.
63360/63386 bind and filter them per wrapper. Horse bound only `Speed`,
`Direction`, `TurnDelta` and `bHeadTracking` in the live test. The broader
list below includes other setters and historical candidates. It is not a
list of values proven to be written every frame.

| variable | type | meaning |
| --- | --- | --- |
| `Speed` | float | the requested movement speed, in movement-type units; the speed sampler's `goalSpeed` |
| `Direction` | float | heading as a fraction of a turn: 0 ahead, 0.25 right, 0.5 behind, 0.75 left; the direction blends' parameter |
| `TurnDelta` | float | the yaw rate the controller wants, for the turn blends |
| `VelocityZ` | float | vertical velocity, for jumps and falls |
| `MovementDirection`, `TargetLocation` | vector | where the actor is going and what it is going to |
| `DistToGoal` | float | distance to the movement goal, for stopping animations |
| `TweenEntryDirection`, `TweenPosition`, `TweenRotation`, `TweenSpeed`, `HasTweenSpeed` | float, vector, quaternion, float, bool | the path tweener that drives an actor onto a mark, as for furniture and paired animations |
| `staggerMagnitude`, `staggerDirection` | float | the stagger the actor took, for the stagger blends |
| `weapAdj`, `weaponSpeedMult`, `leftWeaponSpeedMult` | float | weapon adjustment and the attack-speed multipliers; clips bind `playbackSpeed` to the last two |
| `BowZoom`, `bBowZoomed` | float, bool | the bow zoom |
| `fCastStrength` | float | the spell charge |
| `iGetUpType`, `Injured` | int, bool | ragdoll recovery and injury; `Land` occurs as an event in the creature sample. `bCrashLand` and `LandTypeIndex` are table names, not confirmed inputs on 1.7.104. |
| `TailPitchCurrent`, `TailPitchMax`, `TailYawCurrent`, `TailYawMax` | float | the dragon's tail |
| `AimHeadingMax`, `AimPitchMax`, `AimHeadingCurrent`, `AimPitchCurrent`, `LookAtHeadingMaxAngle` | float | aim and look-at limits; read back by the engine as well (§3) |

## 3. Graph → engine: what the animation tells the game

These include graph outputs and values the engine also writes. A getter
identifies a consumer, not necessarily the only producer.

| variable | type | what the engine does with it |
| --- | --- | --- |
| `bAnimationDriven` | bool | polled with `bAllowRotation` at `0x140669760`; on a change the engine sends `StartAnimationDriven` (1: `MovementTweenerAgentAnimationDriven` moves the actor by the animation cache's movement block, sampled at the clip's time each frame -- `docs/animation-data.md` §4.3), `StartAllowRotation` (0 and rotation allowed) or `StartMotionDriven` (both 0: the controller's velocity moves the actor and the block is ignored). Raise it on a branch whose clip owns the movement -- a power attack, a get-up -- with a `BSIsActiveModifier` |
| `bAllowRotation` | bool | the actor may be turned by the controller while animation-driven |
| `iState` | int | the movement type: the engine turns the value into the `iState_<MNAM>` suffix declared in the root graph and applies that record (`docs/speed-data.md` §4.5, §7.4); the speed sampler keys its table on it |
| `SpeedSampled`, `HorseSpeedSampled` | float | the speed sampler's answer, copied to the actor each frame (`docs/speed-data.md` §4.5) |
| `IsBlocking`, `IsAttackReady`, `IsSprinting`, `IsBusy`, `IsShouting` | bool | the actor's animation state, read by combat and the controller: blocking is up, an attack may start, the sprint state is live, the graph is busy with something uninterruptible, a shout is playing |
| `bVoiceReady`, `bMLh_Ready`, `bMRh_Ready`, `bEquipOk` | bool | the shout, the left and right spell, and an equip may proceed -- gates the magic and equip systems wait on |
| `bAimActive`, `bForceIdleStop`, `LookAtOutOfRange` | bool | aim is engaged; the idle must stop now; the look-at target is out of the allowed angle |
| `iSyncIdleLocomotion`, `iSyncTurnState`, `iSyncSprintState`, `iGetUpType`, `iLeftHandType`, `iRightHandType` | int | read back where the engine needs the graph's current choice |
| `Speed`, `AimHeadingMax`, `AimPitchMax`, `AimHeadingCurrent`, `AimPitchCurrent`, `LookAtHeadingMaxAngle` | float | read back for the aim and look-at solvers |
| `Injured`, `bTweenUpdate` | bool | 1.7.104 reads injury and tween status. `HasTweenSpeed` has bool setters. |
| `ConstraintOffset` | VECTOR4 | 1.7.104 reads xyz via 32884 at `+7cf900`. |
| `bIsSynced`, `bSpeedSynced`, `bDisableInterp` | bool | 1.7.104 wrapper reads at `+6b149c`, `+6b14bc`, `+6b14dc`, proceeding to the next name while false. |

**1.7.104 live example.** The horse graph's `MountSynced_IsActiveMod` and
`DismountSynced_IsActiveMod` bind `bIsActive0` to `bIsSynced`. During
mounting, WineDbg stopped at `+67c58d` on horse FF000815, generation 19,
draw 342. The holder received `FixedStrings +0x578` → `bIsSynced`; at
`+67c594` both success and the output byte were 1. The BOOL is local #36
on Horse, #39 on Bear, with 16 different indices in 40 creature files.
Static reads also exist at `+6e1da8` and, via a separate global, `+54b6c0`.
Neither the name nor the result implies a universal index or timing.

On the true branch, `67C7F6` reads the high-process delta last written by
the `BSTransformDeltaEvent` sink `6B1AB0`, bypassing ordinary NPC tweener
arbitration. See [synchronized movement](../tools/hksim/README.md#synchronized-actor-movement)
for the independent process gate, tilt bit and event lifetime.

**Additional sites outside the fixed-string block (1.7.104, static).**
These are examples of why a scan of 11437 alone misses dependencies.

| Direction relative to the engine | Name and representative RVA |
|---|---|
| Reads | `FootIKEnable` `+54b6e0`, `bLegCastResults` `+54b700`, `bAnimationDrivenDialogue` `+673e0f`, `bInJumpState` `+6ac331`, `bHumanoidFootIKDisable` `+7ddabe`, `IsAttacking` `+7ddb5a` |
| Reads pose values | `m_errorOutTranslation` `+7ddc7c`, `m_alignWithGroundRotation` `+7ddc92` |
| Writes | `iHandType` `+5c1de3`, `bWantCastLeft`/`Right`/`Voice` branches converging at `+6aed40`, `iMagicEquipped` `+6d9b2d`, `bWantMountedWeaponAnims` `+73ce81`, `iWantMountedWeaponAnims` `+73ceac` |
| Writes floats | `attackPowerStartTime` `+7612b4`, `attackIntroLength` `+7612cb`, `attackComboStartFraction` `+7612e2`, `m_worldFromModelFeedbackGain` `+7ddba7` |
| Reads and writes | `iIsInSneak` `+6e26b3`/`+69534c`, `PitchOffset` `+8f599c`/`+8f4b31`, `LookAtOnGain` `+96b9a5`/`+967bb7` |

Check the declared type in each owning HKX. `iGetUpType` and `iRightHandType`
occur as both INT8 and INT32; `bInJumpState` can be BOOL despite an int getter.

## 4. Events the engine listens for

Timing lookups, response handlers and separate consumers such as audio
can all use animation names. They do not prove one another ran.

**Names in the string table** (§1) are compared against incoming events by the
code that needs a time or a moment: `HitFrame`, `preHitFrame`, `weaponSwing`,
`weaponLeftSwing`, `AttackWinStart`, `AttackWinEnd` (combat: the hit lands, the
swing, the window in which the next attack may be queued; the combat context of
`docs/animation-set-data.md` §4.6 reads the `HitFrame` time out of the animation
data); `MLh_SpellFire_Event`, `MRh_SpellFire_Event`, `Voice_SpellFire_Event`,
`arrowRelease` (the projectile leaves); `EndAnim`, `StopEffect`; `PickUp`,
`PathTweenerStart`, `PathTweenerEnd`; `SpecialIdle_Cast`, `SpecialIdle_AreaEffect`.
Not every slot is an event. `English`, `Russian` and `Polish` are language
names; `Left` is a payload tested by `HitFrame` (`+7ccced`, 1.7.104).
`GraphDeleting` is a player response tag, not established here as a bool.
`ObjectActivated`, `PairedKillTarget`, `TurnDynamic`, `fFlameProjectileLength`,
`Imod`, `Rimod` and `fIdleTimer` require separate consumer checks.

**Handlers, and the response files that name them.** The stock actor/player
response route uses classes implementing `IHandlerFunctor<Actor,
BSFixedStringCI>`, registered through `AutoRegisterCreator` into a
`BSTCreateFactoryManager` under factory keys (two differ from the RTTI names).
The stock files use **93 classes**. A clip fires a tag: the engine reads
`meshes/responses/actorresponse.txt` (88 lines of `name : Handler`) and, for the
player, `playercharacterresponse.txt` first (13 lines, chained to the actor file by
`BackupResponse : ActorResponse`), and routes each name on the left to the handler
on the right, case-insensitively. `ActorResponse` and `PlayerCharacterResponse` in
the table above are those two files. So `weaponSwing` reaches
`WeaponRightSwingHandler`, `preHitFrame` reaches `AnticipateAttackHandler`, and the
string-table names of the previous paragraph are the same names seen from the
other side. `docs/animation-events.md` has the full name-to-handler table and what
each handler does. Grouped by what they do, by class name:

| group | class names abbreviated by dropping `Handler`, **not** clip tags |
| --- | --- |
| motion mode | `AnimationDriven`, `MotionDriven`, `AllowRotation` -- the three the engine sends itself on a change of `bAnimationDriven`/`bAllowRotation`, and a graph may send directly; `ZeroPitch`, `EnableCharacterPitch`, `DisableCharacterPitch`, `PitchOverrideStart`/`End`, `EnableCharacterBumper`, `DisableCharacterBumper`, `HeadTrackingOn`/`Off` |
| movement type | `MTState` -- marks the actor's process so the next update re-reads `iState` (`docs/speed-data.md` §4.5) |
| combat, melee | `HitFrame`, `AnticipateAttack`, `AttackWinStart`, `AttackWinEnd`, `AttackStop`, `WeaponRightSwing`, `WeaponLeftSwing`, `RecoilStop`, `StaggeredStop`, `Decapitate`, `KillActor`, `KillMoveStart`, `KillMoveEnd`, `PairedStop`, `DeathEmote`, `DeathStop` |
| weapons | `WeaponBeginDrawRight`, `RightHandWeaponDraw`, `WeaponBeginSheatheRight`, `RightHandWeaponSheathe`, `BowDrawn`, `BowRelease`, `BowZoomStart`/`Stop`, `ArrowAttach`, `ArrowDetach`, `ArrowRelease` |
| magic | `LeftHandSpellCast`, `LeftHandSpellFire`, `RightHandSpellCast`, `RightHandSpellFire`, `VoiceSpellCast`, `VoiceSpellFire`, `InterruptCast`, `EndSummonAnimation`, `VampireFeedEnd` |
| ragdoll and recovery | `AddRagdoll`, `RemoveRagdoll`, `RagdollStart`, `GetUpStart`, `GetUpEnd`, `JumpAnimEvent` |
| furniture and idles | `ChairEnter`, `BedEnter`, `PlayerChairEnter`, `PlayerBedEnter`, `ChairFurnitureExit`, `BedFurnitureExit`, `PlayerFurnitureExit`, `PickNewIdle`, `IdleDialogueEnter`/`Exit`, `ActionActivateDone`, `NPCAttach`, `NPCDetach`, `AnimationObjectLoad`, `AnimationObjectDraw` |
| mounts and carts | `MountDismountEnd`, `StopMountCamera`, `ExitCartBegin`, `ExitCartEnd` |
| flight (dragons) | `FlightTakeOff`, `FlightCruising`, `FlightHovering`, `FlightPerching`, `FlightLanding`, `FlightLand`, `FlightLandEnd`, `FlightCrashLandStart`, `FlightAction`, `FlightActionEntryEnd`, `FlightActionEnd`, `FlightActionGrab`, `FlightActionRelease` |
| camera | `AnimatedCameraStart`, `AnimatedCameraDeltaStart`, `AnimatedCameraEnd`, `CameraOverrideStart`/`Stop`, `CameraShake` |

For example `SoundPlay.X` goes through a separate audio path. An event
absent from both response files may still be observed by a graph, another
engine system, a script or a plugin. Check those before reusing a name.

## 5. Authoring a creature's behaviour

**Declare the inputs the chosen locomotion actually consumes.** In the 46
creature projects, `Direction` and `iSyncIdleLocomotion` occur in all 46;
`Speed` and `TurnDelta` each occur in 44. Check the machines and the
selected controller before choosing the other sync variables. Names match in
spelling but not in case -- the engine resolves a name through the string pool,
which interns case-insensitively, and then compares pointers
(`docs/animation-events.md` §1); an undeclared name is silently not written.

**Report what the engine reads.** Set `iState` by one of the four writers
(`docs/speed-data.md` §7.4); raise `bAnimationDriven` on the branches that carry
their own root motion and nowhere else, since combat measures a moving attack by
the actor's speed only where it is clear (`docs/animation-set-data.md` §4.6); keep
`IsAttackReady`, `IsBlocking`, `bEquipOk` and the spell-ready flags true where the
game may act and false where it must wait, because the AI waits on them.

**Fire the events the game counts on.** An attack clip without `HitFrame` never
lands; a spell clip without its `SpellFire` event never casts; a bow without
`arrowRelease` never shoots. `weaponSwing` and the attack window bound what the
player can queue.

**For the player**, the same graph carries `IsPlayer` / `iIsPlayer` branches -- the
`_Player` variants of the power attacks are tagged differently for `iState` -- and
a first-person graph is told so by `IsFirstPerson`; the horse rider additionally
reads `HorseSpeedSampled`, the mount's sampled speed pushed into the rider.

### 5.1 A new weapon type, and a sub-type the engine does not know

The engine writes `iRightHandType` from the record's animation type and folds any
value the enum does not name into "none" (§2.0), so a new type cannot be
introduced through `DNAM`. It can be introduced one level below, on a variable the
engine does not own:

1. give the record the closest existing animation type, so equip, sheathing, the
   attack data, the set data's hand ranges and every engine reader behave;
2. declare `iRightHandSubType` (and the left) in the root graph, initial value 0,
   and set it on equip from a keyword -- from Papyrus with
   `SetAnimationVariableInt`, reapplied on load and on equip since the engine
   does not restore it, or by an animation event with a payload the graph
   latches with an expression modifier;
3. under the borrowed type's state in the weapon-selection machines, add a machine
   in sync mode on the sub-type variable, state 0 the stock branch and state 1
   yours, so the stock animations remain the default;
4. tag your branch with `BSiStateTaggingGenerator` carrying the borrowed type's
   `iState` id -- or, for different movement speeds, a new `MOVT` with its own
   `MNAM`, its `iState_<MNAM>` declared in the root graph and the tag on that id,
   which `speedgen` then writes a block for (`docs/speed-data.md` §7.4): the one
   place a new type gets first-class treatment, because the engine reads `iState`
   from the graph;
5. fire the events of §4 from the new clips -- `HitFrame`, the swings, the attack
   window, `ArrowRelease` for a launcher -- so combat measures your animation;
6. regenerate the animation data and the set data; the new attacks fall into the
   borrowed type's hand ranges, which is what the engine's readers see.

Do not put the sub-type on a reserved name and do not expect a new number in
`iRightHandType` to be seen: the propagation that keeps first and third person in
step copies whatever the graph holds, and every reader folds the record's byte.

**Do not infer ownership by exclusion.** On 1.7.104 `iWantBlock` is an actor
channel and `bWantCastLeft` reaches a bool setter. The engine recognises
`iState_` (`+be236e`) as a prefix for root declarations, with a suffix
supplied by MOVT data. In contrast the horse's `blendFast` is bound to
transition durations with no exact executable literal found. To rename
such a candidate, first check other graphs, expressions, records, scripts
and plugins. Preserve the local index or remap every indexed reference.
