# Tile-world netcode: click-to-walk on a 250 ms tick, server-authoritative, sharded by region (2026-08-22)

Status: R1 SHIPPED in engine 17.40.0, R2 next. **Section 5's step model was REVERSED in 18.1.0 by a playtest
ruling: a step commits its tile when it STARTS. Read section 5.1 before section 5.** The package is
`KhaozEngine.TileWorld.Netcode`. Where this
document and the shipped code disagree, the code's own type docs win: the tick that carries a command is a FULL
step tick, the run mode rides every command and applies at the next step start, a cross-plane command is dropped
whole, `TileReach` tests the step OUTWARD from the footprint, and the arrival turn happens in the simulator so both
heads predict it. Program issue: [#670](https://github.com/APKiwiOrg/KhaozEngine/issues/670). Sub-project 2
of the Grimhollow program, following sub-project 1 ([TILE-WORLD-DESIGN-2026-08-15.md](TILE-WORLD-DESIGN-2026-08-15.md),
[#629](https://github.com/APKiwiOrg/KhaozEngine/issues/629)), whose tile world, collision map, pathfinder and
renderer this design moves players across. Game-side issue:
[Grimhollow #6](https://github.com/APKiwiOrg/Grimhollow/issues/6). Written against engine 17.39.0 and the reference consumer main.

Two rounds, each with its own plan: R1 is the engine package `KhaozEngine.TileWorld.Netcode` with headless loopback
tests, R2 is the Grimhollow heads on it (server, auth, client player and camera).

## 1. Problem

The engine has one MMO movement stack and it is continuous: `KhaozEngine.NetWorld` replicates a float
`ReplicatedPosition` plus a `MovementState` of capsule physics (vertical velocity, grounded, swimming, climb rate),
predicts through `PlayerMoveSimulator` over `Locomotion.MoveState`, and persists a float `PlayerRecord`. The tile
world needs the opposite shape: a player IS a tile, a plane and a facing, movement is a discrete step every N ticks
along a deterministic route, the server resolves one step per tick and the client is allowed to show the walk
before the server confirms it. OSRS is the reference: click, walk at once, the server is right when they disagree.

What can and cannot be reused was verified against the code before any of this was decided (section 3). The short
version: the tick engine, prediction, replication, sharding, persistence store and identity are all generic and
reusable verbatim. The one thing that is not is `NetWorld`'s server and client, which construct the float
integrator internally and take terrain in their constructors.

## 2. Decisions taken in the brainstorm, with rationale

1. **A true tick, 250 ms (4 Hz).** OSRS runs 600 ms. The feel comes from tick-aligned actions, not from smooth
   motion, and 250 ms keeps that feel while making the game read as faster. Movement rates are tick counts: **run is
   one tile per 2 ticks (500 ms per tile), walk is one tile per 4 ticks (1 s per tile)**, diagonal steps cost the
   same as cardinal ones. The alternative, a 30 Hz sim with a 250 ms action cadence layered on it, was declined as
   two clocks to reason about for a smoother remote glide the presenter already provides.
2. **Client-predicted walking, server authoritative.** On click the client runs the same `FindPath` over the same
   baked collision map and starts walking on the next tick. The server runs the identical path. Every snapshot
   carries the tile at the acked tick and the client snaps only on mismatch. Declined: a server-authoritative display
   (one RTT plus a tick of nothing after every click, the thing OSRS visibly does not do).
3. **Sharded from day one, on `ShardHost` and `CellSim`.** A single-process server with a per-region sim as the
   unit was offered as the cheaper seam. The user chose the existing sharding stack, and the adaptation that makes it
   fit without fighting its float grid is to feed it tile coordinates as the plane (section 7).
4. **Discord identity end to end in SP2.** A guest-first client with the token gate in place was offered. The user
   chose the full path: the exchange service, the client OAuth flow through the engine's `IdentitySession`, and a
   whitelist store. All of it is engine plumbing already exercised by the reference consumer, the game-specific part is two files.
5. **Walk plus the interaction seam, no real actions.** Clicking an `Interactive` archetype routes to a reach tile,
   faces the target, and sends one `Interact`. The server validates reach on its tick and runs a one-deep action
   queue whose only action here is a logged no-op with an `OnInteract` event. Declined: walk only (the reach rules
   are where tile MMOs get subtle and they sit on the movement code), and a first real action (stairs as a plane
   change adds multi-plane presentation to a sub-project whose deliverable is walking).

Persistence and the wire protocol were not questions: `SqliteWorldStore` locally, `SqlServerWorldStore` hosted,
one env var picks, the tile record is additive, and the tile protocol is its own framing inside `Netcode`'s
transport.

## 3. What the engine already has, verified

Tick rate is a per-config float, never a constant: `WorldServerConfig.TickSeconds = 1f/30f` (`WorldServer.cs:16`),
`ShardedWorldServerConfig` (`:14`), `WorldClientConfig` (`:10`). `FixedTickHost(float tickSeconds)`
(`Simulation/FixedTickHost.cs:21`) accepts any positive value and sheds backlog past `maxTicksPerFrame = 8`
(`:55`, `:70`). At 250 ms the tick-relative knobs are already close: `InterpolationDelayTicks = 2f`
(`WorldClientConfig.cs:31`) is 500 ms, `DisconnectTimeoutSeconds = 3f` (`:35`) is twelve snapshots, and only
`MaxInputBacklog = 8` ticks (`WorldServer.cs:56`) wants lowering to 2. Snapshot cadence is welded to the sim tick
(`WorldServer.Tick`, `:470-500`), which at 4 Hz is exactly the cadence wanted.

Prediction is pluggable at `Netcode`: `ITickSimulator<TState,TCommand>.Step(in state, in command, float dt)`
(`ITickSimulator.cs:8`), `IPredictedState<TSelf>` (`IPredictedState.cs:10`, a `Vector2 Position`, a defaulted
`Vector2 PredictionTarget`, `float Vertical`, `uint TeleportEpoch`, `Vector2 FrameAnchor`, `WithPosition`,
`WithRenderState`), `ClientPrediction<TState,TCommand>`
(`ClientPrediction.cs:24`, `Predict` `:259`, `Reconcile` `:292` replaying the unacked window through the same
simulator `:331`). `RenderedState` (`:132-144`) already lerps the previous tick to the current one over
`TickSeconds`, which is the tile glide. `RemoteCommandQueue<T>` (`RemoteCommandQueue.cs:18`) is generic and drains
one command per player per tick. **It is baked at `NetWorld`:** `PlayerMoveSimulator` is constructed inside
`WorldServer` (`:191`), `WorldClient` (`:134`) and `ShardedWorldServer.Frame.cs` (`:126`), and all three take
`Func<float,float,float> groundHeight` and `MoveTuning` as required constructor parameters. `PendingMove` and the
server's queue are `MoveCommand`-typed. The client-to-server demux keys the move frame on LENGTH 18
(`MoveProtocol.cs:243-248`), so any new protocol on that transport must not emit 18-byte data frames.

Replication is movement-agnostic: `ReplicationRegistry.Register<T>(typeId, write, read, lerp, channels,
discreteSample)` (`ReplicationRegistry.cs:51`), extension ids from 16 are length-prefixed and skippable (`:24`),
`discreteSample: true` gives nearest-sample with no blending, the right thing for integer tiles. The only float
touchpoint is `InterestGrid.Insert(netId, x, y)` (`InterestGrid.cs:28`), a plain spatial hash.

Sharding: a shard is a square cell `CellCoord(int X, int Y)` from `CellCoord.FromWorld(x, y, cellSize)`
(`CellCoord.cs:12`, `:34`). `ShardHost(cellSize, tickSeconds, registry, interestCellSize, ...)` (`ShardHost.cs:99`)
creates cells on demand. `CellSim` (`CellSim.cs:26`) owns an ECS world, a replicator, an interest grid, its own tick,
border ghosting (`ApplyGhostSnapshot` `:222`) and exactly-once handoff (`AdoptFromMigrate` `:479`,
`ReleaseMigrating` `:502`). `ShardedWorldServer` enforces `InterestRadius <= OverlapMargin` (`:81-84`).

Persistence: `IWorldStore` (`IWorldStore.cs:16`) is a keyed blob store. `PlayerRecord` (`PlayerRecord.cs:15`) is a
version, `float X, Y, Z` and an opaque `byte[]? Game`, tolerant JSON. `WorldPersistence` (`WorldPersistence.cs:200`)
owns the save interval, dirty pass, quarantine, guest policy and resume hints, and is driven through
`IWorldPersistenceHost`. Both store backends share one `world_store(key, data, updated_at)` table
(`SqliteWorldStore.cs:33`, `SqlServerWorldStore.cs:45`). The reference consumer picks by `CONSUMER_GAME_SQL_CONNECTION` and has never
used the Sqlite backend (`Consumer.Server/Program.cs:161-165`).

Identity: `IIdentityValidator`, `VerifiedIdentity`, `IdentitySession`, `SessionToken.Mint/TryVerify` and the Discord
provider are engine. The connect gate is `IConnectionAuthenticator` (`Netcode/IConnectionAuthenticator.cs:12`) with
`HmacTokenAuthenticator` (`SignedToken.cs:229`) and `AllowAllAuthenticator`. The reference consumer's `ConnectionGate.Wrap(inner,
protocolVersion, worldHash, log)` (`Consumer.Server/Auth/ConnectionGate.cs`) and its two-file `Consumer.Auth`
exchange (`AuthExchange.cs:28-51`) are the only game-side pieces.

Interaction: nothing. `Simulation` is a tick host and two job schedulers, `Ecs` is a pure archetype ECS, and the
only proximity code is `WorldPickups`' float-radius auto-collect. `TileArchetype.Interactive`
(`TileWorldCatalogs.cs:72`) is an authored flag nothing consumes.

Tile world: `TileCollision.CanStep(map, x, z, plane, dir, agentSize)` (`TileCollision.cs:19`) and
`TilePathfinder.FindPath(map, plane, start, goal, agentSize, maxRadius)` (`TilePathfinder.cs:54`) are deterministic
and were written for server-authoritative replay (`:35-36`). The collision map is derived by
`TileCollisionBaker.Bake(doc, catalogs)` (`TileCollisionBaker.cs:14`) from a GPU-free `TileWorldFile.Load(directory)`
(`TileWorldFile.cs:125`), so both heads bake their own from the same files. `TileWorldHash` identifies a world
build. These file and line references are from the original design. The current bake, step, path and reach
queries use native worlddata. Server cells reuse `TilePathfinderScratch` across searches. See the
[Netcode README](../../KhaozEngine.TileWorld.Netcode/README.md) for the public contract.

## 4. Package plan

One new package, `KhaozEngine.TileWorld.Netcode`, GPU-free, referencing `TileWorld`, `Netcode`, `Replication`,
`Sharding`, `Simulation` and `WorldStore`. It does NOT reference `NetWorld`: the two movement stacks are siblings
over the same generic layers, and pulling `NetWorld` in would drag `Locomotion` into every tile server. It joins the
`Server` umbrella alone. `Game3D` carries no networking, so a client head picks this package up by referencing it
directly rather than through an umbrella.

Two engine changes outside the package:

- `ConnectionGate` moves from the reference consumer into `Netcode` as `ConnectionGate(inner, protocolVersion, worldHash, log)`
  (engine-first rule: two games need the identical gate). The reference consumer's copy becomes a one-line alias until its next
  repin.
- `WorldPersistence`'s core becomes record-agnostic (section 8). `NetWorld.WorldPersistence` keeps its name, its
  public surface and its tests, as the float binding over that core.

## 5. State, commands and the simulator

> **Superseded in part by section 5.1.** Everything below is the model as designed and as shipped in 17.40.0. The
> commit MOMENT was reversed in 18.1.0: a step commits its tile when it STARTS, `TileMoveState` gained `StepFrom`,
> and the splice this section describes was deleted rather than adapted. The rest of the section still holds.

`TileMoveState : IPredictedState<TileMoveState>`: `TileCoord Tile` (x, z, plane), `TileDirection Facing`,
`TileMoveMode Mode` (Walk, Run), `byte StepTicks` (ticks spent in the current step), `TileRoute Route` (an immutable
tile array plus the index of the next tile, `TileRoute.None` when idle), `uint TeleportEpoch`, and the pending
interaction target. The contract members derive from those: `Position` is the tile position plus the step fraction
toward the next route tile (`StepTicks / TicksPerStep` along the step's delta), `Vertical` is the plane height,
`FrameAnchor` is zero (no frame anchoring on a tile world, the coordinates are small integers). The route is a
reference to an immutable array and is recomputed deterministically on replay, so carrying it in the state keeps the
state a value and the simulator pure.

`TileCommand`, sent once per tick exactly like today's move command, a dozen bytes at 4 Hz: `Kind` (None, WalkTo,
Interact), `TileCoord Goal`, `TileMoveMode Mode`, `long Target` (net id or object handle for Interact). `None` means
"keep doing what you are doing", which is the command the client sends while a route plays out, and what makes
`ClientPrediction`'s one-command-per-tick sequence model fit without a "walking" flag on the wire.

`TileMoveSimulator : ITickSimulator<TileMoveState, TileCommand>` owns the shared inputs (the collision map, the
document for footprints, the tick counts) and is the ONE stepper both heads run:

- `WalkTo`: `FindPath(map, plane, from, goal)` into a new `Route`, mode taken from the command, and the tick
  that carries the command COUNTS as the first tick of the first step, so a click never costs a tick of standing
  still. An unreachable goal walks to the nearest reachable tile, the OSRS rule `FindPath` already implements. A
  goal on another plane is dropped whole rather than pathed on the player's own plane. **`from` is not always
  `state.Tile`.** The step in progress is never abandoned, which is OSRS's own rule: a click arriving with
  `StepTicks` above zero keeps that progress, its total and the tile the step is entering, paths from THAT tile,
  and splices the result behind it, so the in-flight step commits exactly as it would have and the new walk
  continues from where the foot lands. Pathing from `state.Tile`, the tile being LEFT, drags the drawn position
  back toward it first, which is a visible stutter on every direction change while moving and is predicted on both
  heads, so no correction ever cleans it up. A click on a step BOUNDARY (progress at zero, standing included) has
  nothing in flight and starts from the tile stood on. The route cap counts the spliced step, so a re-click every
  step cannot ratchet a route past `MaxRouteSteps`.
- `Interact`: `TileReach.TryNearest(map, footprint, plane, from, ...)` picks the reach tile, routes to it, and
  records the target so arrival faces it and raises the action. `from` is the same tile `WalkTo` paths from, so a
  booth clicked while already walking splices the same way and the unreachable answer still finishes the step in
  flight before it stands. A target on ANOTHER plane is dropped whole, the same
  answer `WalkTo` gives a cross-plane goal, and the target is resolved BEFORE anything is written so the tick reads
  exactly as if no command had arrived. A target on the player's OWN plane with no reachable reach tile is the other
  answer: the route is dropped and the pending target cleared, which is the state a `CannotReach` accompanies. The
  arrival TURN is the simulator's too: on the tick the route empties with a target still pending, the player faces
  `TileReach.FacingToward` for the tile they landed on, guarded by `TileReach.Contains` because a re-path can leave a
  route that stops short of one, so a walk arriving from the side ends facing the booth rather than keeping the
  diagonal its last step left, and the whole outcome of a click is predicted instead of one attribute of it landing a
  snapshot late.
- `None`: take the mode from the command (it rides on every kind, and a change lands at the START of the next step
  rather than re-cutting the one under way), then advance `StepTicks`, which EVERY tick does, a tick carrying a
  command included. When it reaches `TicksPerStep(Mode)` (2 run, 4 walk), re-check `CanStep` from the
  current tile into the next route tile. Legal: move, face the step direction, reset `StepTicks`, advance the
  index. Blocked (a dynamic blocker appeared): re-path once from the current tile to the route's end, and if that
  also fails, drop the route and stand. Both heads run this identically, so a blocker only causes a mismatch when
  the two heads saw different blockers, which is exactly the case the reconcile snap is for.

Remote players replicate `TileMoveState` as an extension component with `discreteSample: true`, and the presenter
(section 9) glides them across a step over its tick count from the previous sample, so a remote at run speed is
seen stepping every second snapshot with motion in between.

## 5.1 The reversal: a step commits its tile when it STARTS (18.1.0)

Section 5 above is the model as designed and as shipped in 17.40.0, and it is kept because the reasoning behind
every other decision in it still holds. One thing in it was WRONG, and Grimhollow's playtests are what found it:
the tile committed at the END of a step, so `TileMoveState.Tile` named the tile being LEFT for the whole of that
step and the authoritative tile TRAILED the drawn body. It leads now.

**The ruling.** Fast, snappy gameplay under a slow tick comes from answering a click against where the player is
GOING, not where they are half off. That is OSRS's own rationale: a 250 ms tick is long enough that a step spans
several frames, so which end of the step the simulation is allowed to act on decides whether a click feels
immediate or feels like a wait. Trailing, a player who clicks a booth as they take the last step toward it waits
that whole step before anything happens, and everything the rules ask about them in the meantime is answered about
a square they have visibly left.

**What changed.** On the tick a step starts, `CanStep` is checked from the tile stood on, then `Tile` flips to the
step's target, `StepFrom` records the tile being left, `Facing` takes the step's direction and the route pops. The
remaining ticks of the step glide the DRAWN body from `StepFrom` into `Tile`. `Position` and `TilePresenter.Pose`
are that glide, and neither reads the route any more.

**The trade, stated plainly.** The simulation is AHEAD of the picture, by strictly less than one step: the commit
and the glide start on the same tick, so the lead is at most (StepTotal - 1) / StepTotal of a tile and it is zero
at the moment the body lands. That is a bounded, always-forward disagreement between the rules and the picture,
and it buys a step of responsiveness on every click. The alternative shapes were both worse. Committing at the end
(the old model) trails by the same amount in the direction that costs latency. Committing at the start but drawing
the body on the committed tile would teleport the avatar a tile per step, which is the thing the glide exists to
avoid.

**Why `StepFrom` is a field rather than a derivation.** The obvious saving is to read the glide's origin back off
`Facing`, since a step sets the facing to its own direction. It breaks exactly where it matters: `FaceTarget`
overwrites `Facing` toward an interaction target on the tick the LAST step starts, and under the lead commit that
tick is the START of a glide with its whole run still ahead of it. A derived origin would send the body off in the
direction of the booth instead of along the step. So the origin rides the state, and it rides the wire with it
(`WriteMove`, 33 bytes now), which turns out to be the bigger win: an observer's snapshot says where a remote's
body is outright, so the client stopped reconstructing a glide from the tile a remote was last seen on and stopped
paying a step of latency for it.

**Consequences that are the point.** An interaction resolves as the last step STARTS, so `OnInteract` fires a step
sooner and a same-plane target that cannot be reached at all is refused on the tick of the click. A cell handoff
follows the committed tile, so authority crosses at the start of the step over the boundary. A persisted record
names the committed tile. The re-click rule from earlier in 18.1.0 stopped being a special case: a route is always
pathed from `Tile`, which is the tile the step in flight is entering, so the splice and its second route builder
were deleted rather than adapted, and the route cap now counts the steps still to take from the committed tile.

**Consequence that is a trade, not a bug.** A blocker landing on a tile a step has ALREADY committed to does not
rewind that step. The map was asked before the tile flipped and it said yes. Rewinding would mean a tile the
simulation owns can be taken back from it, which is the whole property the reversal exists to establish.

**Determinism is untouched.** Both heads run the same stepper over the same map, the commit is a pure function of
state plus command, and the reconcile replay lands byte-identically from a basis taken a tick either side of the
commit (`A_replay_from_a_basis_taken_one_tick_either_side_lands_on_the_same_state`).

## 5.2 The invariant, and the four rounds it took to settle the drawn body (18.1.0)

The reversal above left the picture behind the rules, and the question of what the picture should do about it went
FOUR rounds inside this one unreleased version. All four are recorded, because the answer is round one and a
reader who only sees round one will re-invent rounds two and three from the same reasoning that produced them the
first time. Rounds two and three are not bad ideas that were dismissed. They were built, shipped inside 18.1.0,
measured, and rejected at the owner's hand.

**Round one, the full-step linear glide.** The body crosses the step at a constant speed over the step's whole
duration, arriving exactly as the next step commits. Playtest verdict: it reads as runescape, a body permanently
sliding half a tile behind the truth.

**Round two, the glide window.** Cross the whole step in a fixed number of SECONDS and then hold the body on its
tile for the rest of the step, with the seconds as the knob, so a game could dial the lag down as far as it liked.
Playtest verdict: correct as designed, and a stutter when moving around. The flaw is STRUCTURAL rather than a
tuning miss. Any window shorter than the step finishes early and leaves a REST GAP before the next commit, and any
window at or above the step is round one again. There is no value of the knob between the two failures. Measured
through the real client wiring at a 1/6 s tick, `TileStepTicks(4, 2)` and 60 fps, the shipped 0.1 s window spent
**157 of a twelve tile run's 220 frames drawing the body at a bit-identical position, in runs of 14 frames, once
per commit**: six moving frames then fourteen dead ones per step, eleven full dead runs plus a tail the route's
end truncates, 71 per cent of the route standing still.

**Round three, the damped chase.** The body PURSUES its committed tile rather than crossing to it on a schedule:
every frame it closes the remaining gap by `2^(-dt / halfLife)`. That answers the stutter completely and by
construction rather than by tuning, because a chase has no schedule to finish, so the body is still closing when
the next tile commits and no frame rests. It is frame-rate independent (the exponent is additive), cannot
overshoot (the gap is scaled by a factor in (0, 1], so the target is the expression's fixed point), has a crisp
attack at each commit and settles onto the last tile of a route without ringing. Its steady-state lag is
`speed * halfLife / ln 2`, which at the shipped 0.07 s and a 1/6 s tick is 0.15 tiles walking and 0.30 running,
both TIGHTER than round one's half tile. Playtest verdict: bad. Ruled at the owner's hand, on the feel, against
numbers that were better than round one's on every axis anybody had thought to measure.

**Round four, the ruling: round one was right, and it is the deliberate final answer.** The full-step linear glide
returns, the window and the chase are both deleted outright (18.1.0 is unreleased, so there is nothing to shim and
the chase deleted the window on exactly that argument), and there is no knob left. The glide's duration is the
step's own tick count and nothing configures it.

**Why VISIBILITY beats TIGHTNESS, which is the thing worth writing down.** Rounds two and three attacked the same
axis: the drawn body lags the committed tile, so make the lag smaller. That axis does not converge, and the two
rounds are the evidence. Round three took the lag from half a tile to 0.15, kept continuous motion, and still felt
wrong, because the problem was never the SIZE of the lag. It is that the lag is INVISIBLE. A player reading the
avatar cannot see which tile the next click will be answered from, so at any lag they are guessing, and every
tightening buys that guess a little accuracy at the cost of distorting the one thing the player CAN see, the
motion. Round one's motion is the honest one: a constant speed between two lattice points, which is the motion the
step actually is.

So the lag is made LEGIBLE instead of small. The game draws a TRUE-TILE MARKER on the committed tile and a
HIGHLIGHT over the remaining route, and the player reads the lead rather than learning it. That costs the motion
nothing, it scales (a marker is as readable at one step of lag as at a tenth of one), and it is the same answer
OSRS reached for the same reason. It is a CONSUMER-side overlay, deliberately: an engine-drawn marker would need
a mesh, a material and an art direction none of which are the engine's to choose. What the engine owes is clean
reads, and section 9 lists them.

Against the committed tile on the same delayed timeline, a remote body lags by at most one grid step.
With no active reconciliation offset, local inter-tick easing adds up to one command tick of travel. The
local base bound is `1 + 1 / StepTicks` grid steps, or 1.25 walking and 1.5 running at the default cadences.
Grid step is Chebyshev distance. A diagonal step spans `sqrt(2) * TileSize` in Euclidean world distance.

Active reconciliation adds a local term. `ClientPrediction.RenderedState` adds its planar `renderOffset`
after inter-tick easing. An ordinary correction below `HardSnapDistance` re-anchors it to preserve the old
drawn position. A conservative instantaneous bound adds the current offset magnitude to the base motion
bound. Repeated corrections have no separate fixed offset cap. A hard snap or teleport clears it. Rules
read `PredictedState.Tile` and never this presentation offset.

`TryGetRemotePose` and `TryGetRemoteTile` share the delayed timeline, so their mutual bound is one grid step.
Compared with current server truth they both add `InterpolationDelayTicks`. `TryGetLatestRemoteTile` omits
that presentation delay and is the rule-facing read, still subject to transport and snapshot age.

**Where the state lives: nowhere, which is the point.** Round three's chase was STATEFUL, so it needed a per-body
instance on the client, a construction path for the local player and another for each remote, a discontinuity rule
of its own to keep in step with the prediction layer's, and a knob threaded through the config. The glide is a
function of the state, so all of that is gone. `TilePresenter` is a pure map again: `Pose(state, extraTicks)` is
the BODY, `PoseAt(tile)` is the RULES, and `LocalPose(prediction)` is the body for a caller holding its own
prediction. The local player's glide IS `ClientPrediction.RenderedState`, so the reconciliation offset, the
inter-tick easing and the teleport and hard-snap cuts are all decided in ONE layer instead of two agreeing. That
also means the composition problem round three had to solve does not exist here: the offset is anchored to
`TileMoveState.Position`, which is exactly what this draws, so a rebase keeps the drawn position continuous and
the offset decays off it, which is the whole reason a misprediction does not pop.

**Discontinuities CUT.** A teleport (an authoritative epoch advance) and a hard snap both zero
`ClientPrediction`'s correction offsets, so the local body is on the corrected position on the frame the snapshot
lands, with nothing here to reset. A remote first seen, or seen more than one Chebyshev step from where it was, is
stamped afresh and drawn on its new tile. Nothing slides across the tiles in between.

**A remote's clicked first step starts at zero, and only a remote needs the door recorded.** The simulator spends a
click's own tick on the step it starts, so a step begun from a STANDING body reads `StepTicks = 1` on the tick it
commits, where a step begun on landing reads zero. Drawn at `StepTicks / StepTotal`, a remote's first step jumped
`1 / StepTotal` of a tile in the frame it committed: a quarter tile walking and half a tile running at the default
cadences, and a whole tile at a one-tick cadence (#732). One state cannot tell the two doors apart, because the
second tick of a landing-door step reads one as well. The sample before it can. `TileWorldClient` reads the door
as a remote's sample changes (`TileStepDoor`: the first step seen after the body stood on the tile it leaves,
carried while that step is in flight) and keeps the answer on its own per-remote sample. A landing, a re-path
while moving, an epoch advance and a remote first seen already stepping all read as not the click door.
`TryGetRemotePose` and the step progress reads hand the answer to the presenter, which re-bases a flagged step to
`clamp((StepTicks - 1 + extraTicks) / max(1, StepTotal - 1))`. The body starts on the tile it leaves, plays that
one step over the ticks it actually has, N/(N-1) of the ordinary pace and the ordinary pace at one tick, and lands
on the committed tile at the committed tick. Every other step, `Pose(state, extraTicks)` and `StepFraction` read
bit for bit as before, the simulation, the wire and the server are untouched, and the presenter still holds
nothing because the door is an argument. The LOCAL body does not record the door. `ClientPrediction.RenderedState`
eases from the previous prediction target, which on the click tick is the standing tile, so the local body starts
that step at zero. At a one-tick cadence the next landing-door state has zero progress and its deterministic
`Position` repeats the previous target. `TileMoveState.PredictionTarget` names the newly committed tile for that
cadence, so the next inter-tick segment and every route continuation cross one tile instead of holding or jumping.
Longer cadences target `Position` bit for bit as before. Reconciliation error and predicted speed still read
`Position`, and the local bound above is unchanged.

**`StepFrom` is what the body is drawn between.** It rides the state and the wire because the simulator and the
reconcile need it, and because it is what makes a remote's snapshot say where that body is going rather than where
it has been. Round three left it on the wire and stopped drawing between the two tiles. This draws between them
again, which is what it was added for.

**Determinism is untouched, structurally rather than by care.** Presentation reads state and writes none, and no
part of the simulation path reads a drawn position, so two heads replay byte-identically. With the knob gone there
is no longer even a movement number outside the client-server determinism contract: `InterpolationDelayTicks` is
the only presentation setting left, and it moves nothing but which sample a remote is read from.

## 6. Reach and the action seam

`TileReach` is a pure function over the collision map and a footprint. The reach set of an N x M footprint on a
plane is every tile cardinally adjacent to a footprint tile for which `CanStep` FROM the footprint tile OUT onto
that tile is legal, which asks three things: no wall on the footprint tile's edge, the candidate is not blocked,
and no mirrored wall on the candidate's own edge facing back. That one rule encodes OSRS's behaviour: a wall
between you and the booth denies reach, a diagonal never counts, a candidate nobody could stand on is not offered,
and a 2x2 object has up to eight reach tiles minus the denied ones. `TryNearest` scores them by the LENGTH of the
path that actually reaches each one, one `FindPath` per candidate because the pathfinder does not expose its
distance field, and breaks a tie by the same scan order, so both heads choose the same tile.
Shipped in 19.0.0 as ONE `TilePathfinder.FindPathToAny` over the whole candidate list, same tile and same tie.

This was written INWARD in an earlier draft (`CanStep` from the candidate into the footprint tile) and inward is
wrong twice over, because a step never inspects the BLOCKED flag of the tile it leaves. Starting on the candidate
puts the blocked test on the TARGET, and every real target is blocked, being a booth or a rock, so the reach set of
anything worth clicking comes out empty. It also never tests the candidate for being blocked at all, so a solid
tile beside an unblocked target (a doorway, a ladder) is offered as somewhere to stand. Outward asks the same two
wall questions, the same pair either way round, and puts the blocked test on the candidate where reach needs it,
which is the form that stays correct when the target itself is solid. `TileReach`'s class doc carries the same
reasoning, so the direction is not flipped back later.

Server side, `TileActionQueue` holds at most one pending action per player: `(target, kind, issuedTick)`. On each
tick after movement, a pending action whose player is COMMITTED to a reach tile of the target, on its plane, is
validated and raised through `TileWorldServer.OnInteract(playerNetId, target)`, then cleared. Under 5.1's lead
commit that is the tick the walk's LAST step starts, so the handler runs while the avatar is still drawn walking
that tile in. The facing is already correct by then, written by the simulator on the same tick the step commits, so
the server never owns the turn. Reissuing a command
(another click) replaces the pending action, OSRS style, and an applied `WalkTo` CLEARS it, because the simulator
clears the state's own pending target on a walk and the queue and the state are two records of one intent. In SP2 the only consumer of `OnInteract` is a log line,
and the Grimhollow client shows a localized "nothing interesting happens". When `TileReach` returns no reachable
tile, the server sends a `CannotReach` game message, and the client, which has the same map, pre-checks on click
and shows it immediately without waiting.

## 7. Server

`TileWorldServer` is built on `ShardHost` and `CellSim` with **tile coordinates as the plane**: the host is
constructed with `cellSize = TileRegion.Size` (64) and every insert, query and `CellCoord.FromWorld` call takes
`(tileX, tileZ)` as the floats. A cell is then exactly a `RegionCoord`, floor division on integers with no negated-z
off-by-one at boundaries (`TileWorldSpace` negates z for rendering only and is never consulted here). Interest radius
is 15 tiles (OSRS's view distance) and the default overlap margin is 25, covering the inflated query for every
legal footprint at that radius. Server construction enforces `InterestRadius <= OverlapMargin`, and definition
and spawn admission enforce the footprint's inflated query radius. The
[interest refusal table](../../KhaozEngine.TileWorld.Netcode/README.md#interest-refusals) names the reasons and
typed radii. Planes do not shard: a cell holds every plane of its region and interest is filtered by plane in the
snapshot.

Per cell: the ECS world with `TileMoveState` (replicated, extension id assigned in `TileProtocol`), `TileIdentity`
(display name, replicated), a `RemoteCommandQueue<TileCommand>` per resident player, and the cell's own replicator
and interest grid serving AoI snapshots. The tick order inside a cell is: drain one command per player, step every
player through `TileMoveSimulator`, resolve the action queue, capture and replicate. Ghosting and exactly-once
handoff across a region boundary are `Sharding`'s as they stand, triggered when a step lands on a tile in another
region. `OnBeforeTick`, `OnGameMessage` and `OnInteract` are the game seams, drain (`BeginDrain(notice, grace)`) and
the ban store are the operational ones, copied in shape from `ShardedWorldServer`.

Known and accepted cost: `ShardedWorldServer`'s connection lifecycle, residency and rate-limiting plumbing is
re-implemented here for tiles rather than extracted into a generic core. Extracting it from the reference consumer's live server
is a refactor of a shipping MMO stack and is not this sub-project. It is filed as a follow-up the moment the two
servers are seen to converge.

## 8. Persistence

`WorldPersistence`'s behaviour is what a tile server needs and is too subtle to duplicate: save every N seconds,
save dirty records on a pass, quarantine a record that fails validation instead of overwriting it, do not persist
guests, resume hints for a player who reconnects mid-save. The core becomes generic over the state and record types
and lives beside `IWorldStore` (the plan decides the exact package, `WorldStore` is the natural home since it is the
seam both bindings share), and `NetWorld.WorldPersistence` keeps its name, its public surface, its config type and
its tests as the float binding. `TilePlayerRecord` is `Version`, `TileX`, `TileZ`, `Plane`, `Facing` and the opaque
`Game` blob, tolerant JSON through a source-generated context like `PlayerRecord`. The key stays
`player:{accountId}` where the account id is the verified token subject. `SqliteWorldStore` locally and in tests,
`SqlServerWorldStore` hosted, one env var picks, fail-closed when the hosted store is set without the token secret,
The reference consumer rule.

## 9. Client

`TileWorldClient`: connects with the signed token through the gate, owns `ClientPrediction<TileMoveState,
TileCommand>` over the same `TileMoveSimulator` built from the same world files, sends one `TileCommand` per tick
from its own `FixedTickHost` phase-offset from the server's, applies snapshots through `ClientReplicationView` for
remotes and `Reconcile` for the local player, and raises `CannotReach`, `RefusedAtDoor(reason)` and `Disconnected`.
`TilePresenter` is the bridge to the view: from a `TileMoveState` plus the rendered step fraction it produces a world
position and yaw through `TileWorldSpace`, for the local player from `ClientPrediction.RenderedState` and for remotes
from the view's samples, gliding a remote across a step over that step's tick count. Nothing in the client touches
the GPU, so the whole of it is headless-testable, and the Grimhollow head only feeds it clicks and draws what the
presenter says.

**The overlay reads, which section 5.2 delegates here.** The ruling makes the visual-truth lag legible rather than
small, and the marker and the route highlight that do it are a consumer overlay, so what this package owes is
reads that need no forking around. There were four when this document shipped and there are five now, all of them
on the shipped surface (the fifth is R0 of `TILE-COMBAT-ACTORS-DESIGN-2026-08-27.md`, which found that the remote
row below answers only the DRAWING half of the question):

| the overlay wants | the read | notes |
|---|---|---|
| the local player's committed tile | `client.Prediction.PredictedState.Tile` | the client's OWN prediction, so it moves a tick before the server could report it. Never a snapshot stale. |
| the remaining route | `PredictedState.Route`, indexed from `Route.Index` to `Tiles.Count` | `Tiles` is an `IReadOnlyList`, so INDEX it: a `foreach` boxes an enumerator every frame. The walk starts at `state.Tile`, not at `Route.Next`, because a step pops the route as it commits. |
| a remote's tile, to draw ON its body | `client.TryGetRemoteTile(netId, out tile)` | on that remote's own delayed timeline, so it agrees with the body `TryGetRemotePose` draws and both sit `InterpolationDelayTicks` behind the server. Its ROUTE is owner-only on the wire, so a path highlight is local-player only, deliberately. |
| a remote's tile, to ASK A RULE about | `client.TryGetLatestRemoteTile(netId, out tile, out ticksOld)` | on the newest APPLIED snapshot, so it trails by the transport plus at most one snapshot interval and not by the delay. `ticksOld` is the answer's age, for an overlay that fades a stale marker. Added by R0 of the combat design. |
| any of them as a world position | `client.Presenter.PoseAt(tile)` | the tile's own plane, on the same centre a standing body draws on. `Pose(state)` is the BODY and would put the marker back on the avatar. |

`PredictedState` returns the struct by value and `TileRoute` holds the pathfinder's list by reference, so the
whole overlay costs no allocation per frame. `TryGetRemoteTile` and the `TileCoord` overload of `PoseAt` were
added by the ruling: everything else was already there and was simply never written down as load-bearing.

## 10. Protocol and the connect gate

`TileProtocol` defines the wire: the connect payload (token bytes, protocol version, world hash), `TileCommand`
framing with the sequence number, the snapshot frame (`[localNetId][ackSeq][replication snapshot]`, the shape
`MoveProtocol.EncodeSnapshotFrame` uses), the game-message envelope (`kind` plus payload, length-capped), and the
extension component ids. It shares no bytes with `MoveProtocol` and is never demuxed on length. `ConnectionGate` in
`Netcode` refuses at the door with a reason token the client localizes: wrong protocol version, wrong world hash,
bad or expired token, banned.

## 11. Grimhollow heads (R2)

`Grimhollow.Shared`: port, protocol version, `TickSeconds = 0.25f`, `RunStepTicks = 2`, `WalkStepTicks = 4`.
`Grimhollow.Server`: the reference consumer host shape, in order: session log, load the world headless, bake collision, shard
config, store by env var, token auth and gate, `TileWorldServer`, persistence, tick loop, drain on SIGINT and
SIGTERM, heartbeat, into the existing Dockerfile. `Grimhollow.Auth`: the reference consumer's two-file Discord exchange over
`IIdentityValidator`, plus a minimal accounts store (subject, display name, whitelisted, banned) on the same Sqlite
or SqlServer choice. Client: a login screen (Discord sign-in through `IdentitySession`, every string through the
catalog), the fly rig replaced by a player with an OSRS-style orbit camera, left click on the ground through
`TileRaycast.Pick` sends `WalkTo`, on an `Interactive` archetype sends `Interact`, a run toggle, remote players as a
placeholder kit piece with name plates, and the cannot-reach line. Presence ("in Hollowmere") is the existing `KhaozEngine.Social`
`SocialPresenceController` over `Social.Discord`'s `DiscordSocialProvider`, wired in R2 with no new engine code. Dev
loop: the fly camera stays reachable behind a dev toggle so world authoring does not lose its viewer.

## 12. Failure handling

- Unreachable goal: walk to the nearest reachable tile (the pathfinder's rule), never refuse a click.
- Click off the loaded regions or off the map: dropped client-side with a log line, never sent.
- Dynamic blocker mid-route: re-path once, then stand. A head that saw a different blocker snaps on reconcile.
- Malformed command (plane out of range, non-finite, unknown kind, goal outside the search radius): dropped and
  counted, the existing `RateLimiter` bounds the rate, repeated abuse is the ban store's business.
- Region handoff mid-step: the step completes in the new cell, the route survives (tile coordinates are global).
- Persistence: a record that fails validation is quarantined under the quarantine prefix, the player spawns at the
  world's spawn marker, and `OnRecordQuarantined` fires for the operator.
- Refused at the door: the client shows the localized reason and does not retry on its own.
- Server overload: `FixedTickHost` sheds backlog past eight ticks, and the tick is 250 ms, so shedding is visible
  in the heartbeat long before players feel it.

## 13. Test plan

Headless, in `KhaozEngine.TileWorld.Netcode.Tests` (a new per-area test project referencing only what it uses):

- Simulator: same inputs, same route, byte-identical state after N ticks on two instances. Run steps every 2 ticks
  and walk every 4, diagonals cost the same, a corner is never cut (the `CanStep` rule observed through movement).
- Reach: the reach sets of 1x1, 2x1 and 2x2 footprints with and without walls, `Nearest` tie-breaking matches scan
  order, a fully walled object has no reach tile.
- Prediction: a client and a server over an in-process transport walking a route, with the client's predict phase
  offset from the server tick (the loopback lesson from the reference consumer harness). Zero corrections on a clean map.
  Then a server map with one extra blocker: exactly one snap, then agreement.
- Action queue: arrival on a reach tile raises `OnInteract` once, a second click replaces the pending action, a
  walled target yields `CannotReach`.
- Sharding: two cells, a player walking across the region boundary, the net id survives, the route survives, a
  watcher in the other cell sees the ghost before and the resident after.
- Persistence: round trip through a temp `SqliteWorldStore`, a corrupt record is quarantined and the player spawns
  at the marker, guests are not written.
- Protocol and gate: encode and decode every message, fuzz the decoders with truncated frames, and the four refusal
  reasons each refuse with the right token.
- The generic persistence core: `NetWorld`'s existing `WorldPersistence` tests pass unchanged against the binding.

Grimhollow: a capture of the player standing in Hollowmere through `TileWorldSnapshot`, and a windowed walk for the
user (click, run toggle, cannot-reach on a walled booth).

## 14. Release split

R1, engine: `TileWorld.Netcode` complete with its tests, `ConnectionGate` promoted, the persistence core made
generic, one minor version. R2, Grimhollow: the three projects and the client player, one game version. R1 has no
consumer until R2 and that is accepted: the package's consumer-visible value is proven by the loopback tests, which
exercise both heads end to end in one process.

## 15. Deferred, with the reason

- Real actions (bank, stairs as a plane change), NPCs, chat, combat: sub-project 3 onward. SP2 leaves `OnInteract`,
  the reach rules and the action queue as the seam they plug into.
- A generic server core extracted from `ShardedWorldServer` and `TileWorldServer`: after both exist and the
  duplication is visible rather than predicted.
- Multi-process shard deployment: the cell is the unit already, one process runs all of them until a world needs
  more.
- Character models: the placeholder kit piece until a character pipeline exists.
