# KhaozEngine.Game.Render3D

The 3D integration for `KhaozEngine.Game`, split out so a 2D game pulls **no 3D renderer**. Three pieces:

- **`GameApp3D : GameApp`** - a `GameApp` that builds a `Render3DSurface` and drives the 3D pass across the frame's
  two phases, before the 2D HUD. Subclass it and override `OnDraw3D(Scene3D)`. The scene draws with the
  [native renderer by default](../KhaozEngine.Render3D/README.md#renderer-selection), and
  `GameAppOptions.Renderer = RendererKind.Managed` is the way back.
  - In `OnPrepareWorld` (the pre-record phase, before the frame's command list opens): `Scene.BeginFrame(frame.Submission)` ->
    `OnDraw3D(Scene)` -> `Scene.PrepareFrame(frame.Width, frame.Height)`, the viewport-aware form that also
    prepares bound optical water. The existing window owner commits coverage history only after its successful
    submission and abandons it on failure. No additional command list, submission owner or submit is created.
    A frame with no size is not drawn in 3D. It still runs `OnDraw3D`, then prepares with `Scene.PrepareFrame()`,
    or not at all while bound water is queued, which needs a size. So `OnDraw3D` runs
    after `OnUpdate` on the same frame, as it always did, but now at a point where a producer may still submit
    GPU work on a command list of its own. That is what the FFT ocean's priming pass needs, and nesting it inside
    the frame's recording is refused by the seam on every backend
    ([#423](https://github.com/APKiwiOrg/KhaozEngine/issues/423),
    [#429](https://github.com/APKiwiOrg/KhaozEngine/issues/429), kept rather than retired with the Veldrid leg in
    [#690](https://github.com/APKiwiOrg/KhaozEngine/issues/690)).
  - In `OnRenderWorld` (the record phase), for a frame with a size: `Surface3D.Render(frame)`, plus feeding the
    per-pass timings to the diagnostics HUD. `Render3DSurface.Render` calls the no-argument `Scene.PrepareFrame()` too, and on this path it
    finds the frame already prepared and no-ops - the phase's call is the effective one.
  - No game code changes for this: `OnDraw3D` sees the same scene at the same point in the frame's logic.
- **`IGameScene3D`** - a `GameScene` implements this (in addition to deriving `GameScene`) to submit a 3D world
  pass. Keeps 3D out of the base `GameScene`.
- **`SceneManager.Draw3D(scene)`** extension - draws the visible scenes that implement `IGameScene3D`, the same
  visible set as `Draw2D`.

```csharp
sealed class MatchScene : GameScene, IGameScene3D
{
    public void OnDraw3D(Scene3D scene) { /* submit the board + entities */ }
    public override void OnDraw2D(SpriteBatch batch) { /* HUD */ }
}

// in the frame loop, between scene.Begin() and the 2D pass:
scenes.Draw3D(scene);
```

## CharacterAvatar - the turnkey third-person character (Obsolete)

**Obsolete.** `CharacterAvatar`'s `RenderPosition` ease (`RenderHeightSmoothRate`) is a plain toward-physics-height
smoother with no idea WHY the height jumped, so it either lags a paced stair climb or crawls a discrete riser. Every
consumer (`RoomNet`, `RoomDungeon`, and now `Room3D` - see `KhaozEngine.Showcase`) has moved onto
`ReplicatedCharacterAnimators` ("the character bridge", below) fed `CharacterController3D.ClimbRate` / `.StepDeltaY`
directly for a local, non-networked character - no netcode required. `CharacterAvatar` is left in place (existing
pins still exercise it) but is not recommended for new code - prefer `ReplicatedCharacterAnimators` throughout.

`CharacterAvatar` was the one object a game built to get a moving, climbing, facing, animated, drawn character with
no per-game glue. It composes the three pieces that already exist - `CharacterController3D` (the body: walking,
slopes, smooth stair climbing, collision), `AnimatedCharacter` (the brain: idle/walk/run/jump/fall/swim clip
selection), and `CharacterFacing` (which way to face) - and wires them the way every game was re-wiring them by hand.

```csharp
// Build once (TryLoadGltf does the rig load: skinned-ingest, map clip names to states, scale to the capsule):
var controller = new CharacterController3D { CapsuleHalfHeight = 0.9f, CapsuleRadius = 0.4f };
controller.SetXZ(spawnX, spawnZ);
CharacterAvatar? avatar = CharacterAvatar.TryLoadGltf(scene, "assets/character/Player.glb", controller,
    onFailure: reason => Console.WriteLine($"rig load failed ({reason}); using a capsule"));

// Per frame - one call replaces the whole hand-rolled glue:
avatar?.Update(input, dt, cameraYaw, terrain.GroundHeight, terrain.GroundNormal, physics);
// ...then in the 3D pass:
avatar?.Draw(scene);
```

`Update` mirrors `CharacterController3D.Update` exactly, then internally: faces the INTENDED move direction (input +
camera, never the collision-slid velocity, so a scraped wall cannot spin the model), advances the animation off the
REAL collision-clamped horizontal speed plus the controller's grounded/vertical/swim state, and eases the facing at
`MaxTurnRate`. `Draw` renders the skinned mesh at the capsule's feet with that facing and the capsule-match scale.
`TryLoadGltf` returns `null` on a missing/unreadable/skeleton-less/clip-less asset, so a game keeps a greybox
fallback. A missing or incompatible native library is not content, so it throws `ImageDecodeException` with status
`BackendUnavailable`. Every rig of the installation would fail the same way. A load that returns null
leaves no GPU resource behind whichever step failed: the skinned mesh is uploaded partway through, so a failure after
that point releases the upload before returning. Only a returned avatar owns a handle, and the game frees that one
through `avatar.Mesh` on teardown. The composed pieces stay usable on their own - a movement-only game uses `CharacterController3D`
directly, a networked OR local-only game that wants the canonical signal-driven stair glide instead uses
`ReplicatedCharacterAnimators` (below), the facing math is the static `CharacterFacing` - the bundle is the convenient
default, never a requirement. Client-cosmetic: pose and facing never feed sim or netcode.

Discrete stair geometry snaps the physics height a whole riser per tick (most visible descending). The avatar eases
its DRAW height toward the physics height at a bounded rate (`RenderHeightSmoothRate`, default 6 m/s) so the model
glides instead of jolting, and exposes that as **`RenderPosition`** (physics X/Z + the smoothed height) - point the
follow camera at `RenderPosition` (not `Position`) so the camera glides on stairs too. Only grounded height eases; a
jump/fall snaps (crisp arc), horizontal is never smoothed (no input lag), and a teleport-sized jump snaps
(`RenderHeightSnapDistance`). Use `Position` (crisp physics) for gameplay/streaming/queries.

### CharacterFacing

The canonical facing math, so games stop re-deriving it (and stop hitting the wall-spin bug that velocity-steered
facing produces in tight spaces): `MoveAxis(input)` (the WASD axis, the single source `CharacterController3D` also
reads so move and facing never diverge), `IntendedMoveDirection(input, cameraYaw)` (that axis rotated into the camera
basis), `YawOf(direction)`, `TurnTowards(currentYaw, intendedDirection, maxTurnRate, dt)` (a bounded-rate,
shortest-path turn that holds facing when no key is held), and `WrapAngle` (a pure forward to
`MathUtil.WrapAngle` in `KhaozEngine.Primitives`, normalizing to the half-open interval `(-pi, pi]`).

`CharacterController3D` runs the same turn inside the shared movement step, and surfaces it: `FacingYaw` (radians,
canonical `[-pi, pi)`, 0 faces world -Z, the convention `cameraYaw` is already in) is the heading `FacingTurnSpeed`
rate-limits, and `FaceCamera` (bool, default false, set it each frame from a strafe-lock button) pins the body to
the camera instead of to the direction of travel, which is also what makes `StrafeSpeedScale` /
`BackpedalSpeedScale` / `BackpedalAllowsRun` live. `LandingImpactSpeed` (m/s, one tick only) is the local read of
the landing a networked game gets server-side, for a single-player fall-damage curve. A game that wants the turn
OUTSIDE the movement step, on something that is not a `CharacterController3D`, still uses `TurnTowards`.

For ordinary contact movement, set `Controller = MovementControllerKind.Contact`, `FootRadiusFraction` and a
non-Legacy `Water` policy, then call the full `Update` overload with absolute ground delegates, physics, medium,
`IMovementWaterField`, a resident `OrdinaryMovementRegistration` and `MovementBoundary`. Physics, registration,
boundary and certified query capabilities are required. A medium delegate requires a field. The released Update
overload keeps its defaults and forwards null for the three environment arguments.

The controller validates before changing its carried state and caches one effective binding by tuning equality and
the reference identities of physics, field, registration, boundary, medium and analytic delegates. Contact Update
uses the physics-local frame, steps under a certified lease and publishes the absolute position before releasing
the read. Field generation and frame currentness are authenticated by the pin. The controller implements
`IDisposable` and releases its engine-created view on reconfiguration or disposal. The supplied physics world stays
caller-owned. Input still comes only from `InputState` through `CharacterFacing.MoveAxis`. No Movement package or
new renderer dependency is needed.
Ordinary contact rests at support height with zero placement offset. Public explicit movement retains
0.001 m. Validation follows [the shared selector contract](../KhaozEngine.Locomotion/README.md#movement-selector),
including the 0.01 m minimum foot radius and positive kernel controls. Phase 5a is released in 20.37.0.

Ordinary contact configuration refusals use the shared
[Locomotion reason and identifier contract](../KhaozEngine.Locomotion/README.md#configuration-and-capability-refusals).
`MovementConfigurationException` preserves `ArgumentException` catches and `MovementCapabilityException`
preserves `NotSupportedException` catches. Head admission and movement arithmetic are unchanged.

## ReplicatedCharacterAnimators

A render-free bridge ("the character bridge") that drives one skinned-character brain per entity from a per-frame
list of `CharacterSample` - built for a networked game's replicated players, but equally usable single-player: feed it
one sample (id 0, `isLocal: true`) built off `CharacterController3D`'s own state (`controller.ClimbRate` /
`controller.StepDeltaY` - see `CharacterController3D` above - stand in for `EntityRenderState`'s netcode-sourced
fields) and it drives the same signal-driven glide with no netcode in the picture - see `KhaozEngine.Showcase`'s
`RoomDungeon` and `Room3D` for worked examples. By default it derives planar speed / facing / air state from the position stream (windowed, so a
plateauing position does not strobe the state). Richer constructors let the local player (or any entity whose
replicated `MovementState` is available) pass exact signals it already knows: `(id, position, isLocal, grounded,
verticalVelocity)` for the exact grounded flag + vertical velocity, and `(id, position, isLocal, grounded,
verticalVelocity, planarSpeed)` to ALSO drive the idle/walk/run state and clip-speed sync off the exact planar speed
(`WorldClient.LocalHorizontalSpeed`) instead of the finite-differenced render position - so the local avatar's
animation does not flicker walk&lt;-&gt;idle when it decelerates to a stop. A trailing `swimming` argument on the
exact-movement constructors (from the replicated `MovementState.Swimming` bit, surfaced on `EntityRenderState.Swimming`)
plays the forward `Swim` / tread `SwimIdle` clips; swim is exact-only, never derived (a swimmer glides horizontally
like a walker, so position cannot tell them apart). Facing still takes its DIRECTION from the derived heading but
gates on the exact speed too (when supplied), so the model holds its yaw through the post-stop render settle instead
of spinning to chase it. For a server-authoritative facing (a server-owned NPC tracking a target at melee range, a
turret, a mount, a player standing still and turning) a sample can carry an EXPLICIT facing yaw via
`new CharacterSample(id, position, facingYaw, isLocal)` or `sample.WithFacingYaw(yaw)`: it turns the character in place
even while stationary and wins over the derived heading while moving. `FacingYawOffset` still composes.
Since 17.26.0 the engine replicates such a yaw itself: `EntityRenderState.FacingYaw` (NetWorld) is the
authoritative heading for every entity, predicted for the local player and replicated for remotes, and it is
exactly what this seam wants. Nothing wires the two automatically, and their bases sit HALF A TURN apart (this
bridge reads yaw 0 as +Z, the sim reads 0 as -Z), so pass it through `WithFacingYaw` and add that half turn once
on `FacingYawOffset`, alongside whatever your asset's rest pose needs. See `docs/USING-KHAOZENGINE.md`.

`Live` holds exactly ONE `CharacterPose` per entity id, so a draw loop over it cannot draw a character twice. The
sample list is expected to carry at most one entry per `CharacterSample.Id` (the netcode's snapshot does, its samples
coming out of a dictionary keyed by id), and a list assembled another way that repeats one has the repeat DROPPED:
the first entry for an id is the one advanced and posed. Deduplicate upstream if which of two entries wins matters,
since the bridge cannot know which is the newer.

`CharacterPose.ComposeSocket(boneIndex, pieceLocal)` composes an attachment from one joint in this pose's
transient palette through `CharacterPose.World`. `ComposeRigidSocket` first removes joint scale and shear,
which keeps a held rigid prop from deforming. Resolve a named joint to its skin bone index once through the
asset's `Skeleton`, then use that index on each frame's pose:

```csharp
int handBone = skeleton.BoneIndexOfNode(skeleton.IndexOf("RightHand"));
foreach (CharacterPose pose in animators.Live)
{
    Matrix4x4 weaponWorld = pose.ComposeRigidSocket(handBone, gripLocal);
    // Draw the equipped mesh with weaponWorld in the same frame.
}
```

The returned matrix is a value. The pose and palette still expire on the next animator update.

### Reverse locomotion (a backpedal that does not moonwalk)

A character holding a facing while it travels backwards is genuinely moving in reverse relative to that facing, so
playing its walk clip FORWARDS reads as a moonwalk: the body slides back while the feet stride forward. Opt in and it
plays the clip BACKWARDS instead, at the same speed-matched rate.

Three pieces, all defaulting off. A sample carries `Sector` (`KhaozEngine.Locomotion.MoveSector`), set orthogonally on
any sample shape via `WithSector(...)` (mirrors `WithFacingYaw` / `WithDowned`) and defaulting to `Forward` on every
constructor. `CharacterAnimatorTuning.ReverseLocomotionOnReverseSector` (or, on a hand-built brain,
`LocomotionSpeedSync.ReverseOnReverseSector` / the `reverseOnReverseSector` argument of `Enable`) turns it on. It rides
the speed sync, so `SyncLocomotionToSpeed` is required too. Then `RateFor` NEGATES its rate for a `Reverse` sample.

The sign reaches the PLAYHEAD only. `LocomotionStateMachine.Evaluate` still sees the speed magnitude, so a reverse walk
is the walk state and a reverse run is the run state, never Idle. The clamp bounds the MAGNITUDE and the sign is
applied after, so `MinLocomotionRate` still floors a crawling backpedal at -0.25x rather than freezing it. Idle, the
tread, and the air states have no direction to reverse and stay at +1x. A looping clip wraps cleanly through zero onto
its tail (`AnimationSampler.Wrap`'s negative branch), so nothing special is needed of the clip.

Deriving the sector is the game's job, because only the game knows what the character is facing. A game on the engine's
own movement already has it: `CharacterMovement.Sector` answers it from the camera-relative move command, the same
predicate the sim charges `MoveTuning.BackpedalSpeedScale` with (which is why this is the engine's sector type and not
a second bool that would drift from it). A REPLICATED remote's command axis never crosses the wire, so classify its
render-position delta against `EntityRenderState.FacingYaw` instead - the same 135 degree wedge, measured against the
replicated facing. A character that turns to face wherever it walks is `Forward` by construction and never needs any
of this.

The bridge also SMOOTHS the drawn feet height on stairs. The paced stair-climb sim deliberately produces a per-riser
vertical sawtooth (a ~120-140 mm render-Y bob at 4-9 Hz on a 0.30/0.40 staircase; the sim is unchanged), which reads as
a bumpy jolt on the model and any follow camera. The glide is SIGNAL-DRIVEN: rather than ESTIMATE climb state from
render-position deltas, it engages iff the sample carries a non-zero `CharacterSample.ClimbRate` - the signed
step-climb rate the SIMULATION exports (`MoveState.ClimbRate`, surfaced on `EntityRenderState.ClimbRate`). When climbing
it feeds that exact rate forward (`SmoothedY += ClimbRate * dt`, lag-free) and critically damps toward the true feet-Y
at `CharacterAnimatorTuning.SlopeGlideRate` (rad/s, default 5) to correct drift and settle onto real treads. The
exported rate is the sim's SMOOTHED ACHIEVED rise (not the commanded rate), so the drawn feet track the true feet with
~0 sustained hover and a crest eases the last sub-perceptual residual onto the top tread with no one-frame snap. The
smoothed feet height is baked into `CharacterPose.World` (the DRAW transform) and surfaced as
**`CharacterPose.RenderPosition`** (`== World.Translation`, the drawn FEET). Point a follow camera at
**`CharacterPose.CameraTarget(capsuleHalfHeight)`**, NOT `RenderPosition`: the sample is feet-anchored, so
`RenderPosition` sits a full half-height too low (it parks the camera at floor level). `CameraTarget` lifts the glide to
the capsule CENTRE (the anchor a raw-physics camera targets, e.g. `WorldClient.LocalRenderState.Position`) so the camera
glides up stairs at head-height. It is byte-identity on FLAT
ground (`ClimbRate == 0`, so render-Y equals the sample Y byte-for-byte), and renders raw on a jump / fall / swim / a
LARGE gap beyond `SlopeGlideSnapDistance` (never stamped with a climb rate, so those stay crisp BY CONSTRUCTION). A
SHORT teleport under that gap is height-identical to a stair riser, so cut it with **`SnapRenderHeight(id)`** wired to
the netcode teleport epoch (`WorldClient.LocalTeleportEpoch` / `LocalTeleported` for the local player,
`WorldClient.RemoteTeleports` for remotes). On by default; set `SlopeGlideRate <= 0` to disable. Feed the sim's
`ClimbRate` through your sample loop; a position-only sample reads 0 (no glide).

A separate UE-style step-event MESH smoother eases an ISOLATED step (a doorstep, a curb, the first riser of a run, an
isolated step-down) that the continuous glide renders raw (`ClimbRate == 0`) and so pops. The sim exports each committed
step impulse (`MoveState.StepDeltaY`); the local client accumulates it EXACTLY ONCE per predicted tick into
`ClientPrediction.StepCumulativeY` (never re-counted on a reconcile replay), surfaced on `CharacterSample.StepCumulativeY`;
the bridge diffs it to detect a step, FREEZES the mesh at its previous drawn height, and decays that freeze offset
(subtracted from the drawn feet) exponentially at **`CharacterAnimatorTuning.StepSmoothingRate`** (1/s, default 30 -
~120 ms to sub-perceptual). The mesh starts at the pre-step height and eases to the true feet. This offset is a
MESH-only smoothing: it rides `CharacterPose.RenderPosition` / `World` (baked into the drawn feet) but NOT
`CharacterPose.CameraTarget`, which uses the continuous glide height alone - so the model eases over a curb while the
follow camera stays locked to the character's true centre (a step never dips the look-at). The freeze (not a raw-impulse
add) absorbs the inter-tick-interpolation phase mismatch so the mesh never overshoots past the pre-step. Composes with the
glide by construction (the sim stamps EITHER `ClimbRate` OR `StepDeltaY` per tick, never both). Local-only (0 on remotes,
whose singles ride position interpolation); a teleport / `SnapRenderHeight` / a gap over `SlopeGlideSnapDistance` zeroes it;
`StepSmoothingRate <= 0` disables it.

### Locomotion states + clips

`LocomotionState` = `Idle`/`Walk`/`Run` (ground, by speed), `Jump`/`Fall` (air, by vertical sign), and
`SwimIdle`/`Swim` (water: tread below `LocomotionThresholds.SwimForwardThreshold`, forward stroke above). Swim wins over both
ground and air when the swim flag is set. The enum names match the clip names a consumer bakes (name-based mapping),
so the two water clips are named `Swim` and `SwimIdle`; a rig without them degrades to `Idle` while swimming rather
than crashing. The forward `Swim` clip speed-syncs (pass its authored move speed as `LocomotionSpeedSync` `swimClipSpeed`
/ `CharacterAnimatorTuning.SwimClipSpeed`); the tread always plays at 1x. Swim/tread transitions commit immediately
(exempt from the ground-state debounce, like air states) because the enter/exit is hysteresis-debounced in the
movement sim. `LocomotionState.Downed` is a pose-OVERRIDE clip (below), not a locomotion state - the state machine
never returns it.

### Downed / death pose

Setting `CharacterSample.Downed` (a game derives it client-side from its own replicated state, e.g. `hp <= 0` - the
engine knows nothing about HP or death rules) SUPPRESSES locomotion for that entity (idle/walk/run, air, swim, and
stacked action one-shots) and shows a downed pose instead. With a baked `Downed` clip (name-based convention, like the
other states) the brain plays it ONCE and HOLDS its final frame (via `AnimationPlayer.PlayOnce`, which clamps the
playhead at the clip duration instead of looping); with no `Downed` clip the bridge collapses the body PROCEDURALLY -
it tips the model to prone about its facing-lateral axis over `CharacterAnimatorTuning.DownedCollapseSeconds` (default
0.5 s, a smoothstep ramp), pivoting at the feet so the body settles flat on the ground rather than floating at capsule
centre, then holds. Clearing the flag (respawn) returns to locomotion; pair it with `SnapRenderHeight(id)` (a respawn
teleports) so the return is crisp - no glide from the corpse position, no facing spin, no prone residual. `Downed`
defaults false on every constructor, set it orthogonally on any sample via `WithDowned` (mirrors `WithFacingYaw`), and
an entity never marked downed renders byte-identically to before. The override is modelled as an internal
`PoseOverride` seam so a future stunned / sitting / emote pose extends it without reworking the branch.

A downed pose is not the only death/despawn treatment: the same `Scene3D.DrawSkinned` dissolve overload
`CharDissolve` rides for teleports (`dissolve`/`edgeWidth`/`edgeColor`) works here too, driven by any game-side 0..1
timer instead of `CharDissolve.Cover` - an opaque per-fragment discard, so it raises no transparency-ordering
concern between overlapping dying/despawning characters. See docs/USING-KHAOZENGINE.md.

## DirectionalLocomotionBlend - eight-way gait weights with feet in step

`DirectionalLocomotionBlend` turns a body-frame velocity into weighted clips from four direction families, so a
diagonal plays forward walk and strafe together instead of one clip skating sideways. It is keyed by the consumer's
own clip ids, GPU-free and allocation-free per call.

- **`GaitClip(ClipId, FullWeightSpeed, StrideMetres, SyncPhase)`** - one clip. `FullWeightSpeed` is the m/s at which
  it carries its family, `StrideMetres` the distance one loop covers, `SyncPhase` its right-foot contact time in
  `[0, 1)`.
- **`DirectionalGaitSet(forward, backward, left, right)`** - each family has at least one member, ordered by strictly
  increasing `FullWeightSpeed`. `ClipCount` is the sample span length `Advance` needs.
- **`DirectionalLocomotionBlend(gaits, blendSeconds = 0.15f, movingSpeed = 0.05f)`** - `Advance(bodyVelocity, dt,
  samples)` writes one `GaitSample(ClipId, Phase, Weight)` per weighted clip and returns the count. Weights sum to one.

The sign of each body-frame component picks a family (forward or backward, right or left), and each family's share is
its travel component over its stride, `|c| / s`, normalised over the two. That locks the blended planted foot to the
body on both axes, so a 45 degree diagonal leans toward the family with the shorter stride. A family's stride is its
members' mix at the current speed: the speed splits between the two members that bracket it, clamped to the slowest
and fastest, and that split also divides the family's share, so a steady target has at most four clips. A cardinal is
one family. Each weight eases toward its target over `blendSeconds`, so a forward to backward reversal crossfades
through both. One shared `Phase` advances by `(|x| + |y|) x dt` over the weighted stride, which settles at
`sum(|c| / s)` loops per second, and each clip samples at `Phase + SyncPhase`, which keeps every blended foot plant
together. Below `movingSpeed` the targets hold, the phase holds with zero travel, and `TravelWeight` eases to zero, so
a stop fades out of the last gait.
`BodyFrame(worldVelocity, facingYaw)` converts a world velocity with the `MoveCommand.CameraYaw` convention.

The consumer keeps idle, turn-in-place, jump and action layers. It samples the clips through
`AnimationSampler.SampleBlendInto` and uses `TravelWeight` as the locomotion layer weight. The loop is in
docs/USING-KHAOZENGINE.md under "Animated characters".

## One-shot and held actions over locomotion

`AnimatedCharacter.PlayAction(clip, mask, fadeIn, fadeOut, speed, mode, hold)` -> `ActionHandle` plays a masked
action (an attack, a cast) over the locomotion base. Default (`hold: false`) is a one-shot: fade in, play through,
fade out overlapping the clip tail, then auto-retire. `hold: true` holds it indefinitely at full weight, looping the
clip as a persistent masked pose (e.g. a drawn-weapon arm idle held over locomotion) until `CancelAction(handle)`
fades it out with no pose pop. A held action played first sits below later one-shot actions, which composite over it
during a swing and fall back to it as they retire. The locomotion state machine keeps driving
the base layer exactly as before; while no action is live the pose is byte-identical to plain `AnimatedCharacter`,
so this is opt-in with zero effect on existing rendering. Slots are pooled, so firing action after action allocates
nothing in steady state. To play an action on a REPLICATED remote: reach its brain via
`ReplicatedCharacterAnimators.BrainFor(id)` and call `PlayAction` on it (the animator holds no ownership state).
Replicating the action TRIGGER is a game-message concern, out of scope here. Client-cosmetic: never feed the pose
back into simulation or netcode. See `docs/USING-KHAOZENGINE.md`.
