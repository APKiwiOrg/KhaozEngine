# Physics pipeline: how a move becomes a collision-resolved position

A high-level (container / "Level 2") map of the path from a character move command to a position that has
been resolved against the static world. The physics counterpart to [RENDER-PIPELINE.md](RENDER-PIPELINE.md):
the boxes name real types so you can jump into the code, but detail stops at the layer boundaries. For the
shared "seam + opt-in backend" rule this is one instance of, see [DEPENDENCY-SEAMS.md](DEPENDENCY-SEAMS.md).

Movement, streaming and netcode use the dependency-free `KhaozEngine.Physics` seam, which provides
`IPhysicsWorld` and value types for shapes, poses and queries. Hosts explicitly reference
`KhaozEngine.Physics.Jolt` and create one world per installation. The adapter requires the matching
native physics library and reports a typed refusal if it cannot load it.
[Consumer setup and refusal reasons](USING-KHAOZENGINE.md#set-up-jolt)

Jolt runs behind the physics C ABI, so the native core owns rigid-body simulation and scene queries. Movement
policy stays managed. `KhaozEngine.Locomotion` decides stairs, slopes, ledges, support and water exits from seam
queries. The adapter does not use Jolt's `CharacterVirtual`, because its own stair and floor adhesion rules would
change movement feel, prediction, replay and navigation evidence all at once.
[Jolt CharacterVirtual](https://github.com/jrouwe/JoltPhysics/blob/v5.7.0/Jolt/Physics/Character/CharacterVirtual.h)

## The flow

```mermaid
flowchart TD
    subgraph game["Game / server code"]
        CC["CharacterController3D (local, Game.Render3D)<br/>jumps on Space, camera-relative move"]
        SRV["WorldServer / ShardedWorldServer<br/>PlayerMoveSimulator (authoritative)"]
        CLI["WorldClient<br/>ClientPrediction (predicted + reconciled)"]
    end

    subgraph loco["KhaozEngine.Locomotion - the consumer of the seam"]
        STEP["CharacterMovement.Step(in MoveState, cmd, dt,<br/>groundDelegate, tuning, groundNormal?, IPhysicsWorld?, clampXz?)<br/>horizontal core + vertical physics; resolves vs complete world or selected query view"]
    end

    subgraph seam["KhaozEngine.Physics - the backend seam"]
        IPW["IPhysicsWorld and IPhysicsWorldQueryView<br/>AddStatic / RemoveStatic / Step<br/>Raycast / SweepCapsule / ComputePenetration<br/>AddDynamic / RemoveDynamic / GetDynamicPose /<br/>GetDynamicVelocity / IsAwake<br/>AddConstraint / RemoveConstraint / SetConstraintTarget"]
        SHAPE["PhysicsShape (value types)<br/>Sphere / Capsule / Box / Cylinder /<br/>ConvexHull / TriangleMesh / Compound"]
        AUX["Pose / PhysicsMaterial / QueryFilter<br/>StaticHandle / RayHit / SweepHit<br/>DynamicBodyHandle / DynamicBodyDescription<br/>ConstraintHandle / ConstraintDescription"]
        GEOMETRY["KhaozEngine.Physics.Geometry<br/>internal capsule, support and static evidence proofs"]
    end

    JOLT["KhaozEngine.Physics.Jolt - JoltPhysicsWorld : IPhysicsWorld"]

    NATIVE["KhaozEngine.Native<br/>native physics domain with statically linked Jolt"]

    CC --> STEP
    SRV --> STEP
    CLI --> STEP
    STEP -->|"sweep + support probe + depenetrate"| IPW
    IPW --- SHAPE
    IPW --- AUX
    IPW --> JOLT
    JOLT -->|"authenticated represented geometry"| GEOMETRY
    JOLT --> NATIVE
```

Ledge detection, jump targeting, line of sight, ground probes and move-and-slide use the seam's
`Raycast`, `SweepCapsule` and `ComputePenetration` operations. A zero-distance capsule sweep hit means
start contact. Its `Normal` is backend-defined and may be zero. Resolve start contact with
`ComputePenetration` before treating a sweep normal as a wall or floor direction. For an upright Jolt
cast against an aligned mesh, a separating zero-distance candidate is discarded when a triangle
support plane proves clearance throughout the cast. The legacy mover also checks floor support from
a clear pose before moving along a kinematic box top, so start contact can preserve support without
blocking horizontal travel.

Jolt maintains its broadphase incrementally during body installation. Individually installed bodies
otherwise accumulate at the root until the first simulation step. Bounded navigation capture can
query the world before it steps, so the native world periodically lets Jolt reorganize its spatial
index without advancing simulation time or changing the published geometry.

When a ray enters a box, stock hull or cylinder at positive distance, Jolt reports the entry normal.
When several faces contain the hit within the ray's rounding, it chooses the outward normal that
most opposes the ray. Static evidence rays use the same native result.

For a packed mesh, Jolt checks the winning hit against the leaf's authored drift bound in the plane
perpendicular to the ray. Near a shared edge, it uses the incident triangle whose outward normal
most opposes the ray. It retains the solver's hit point and distance and reports the chosen
triangle's authored identity.

Whole-map evidence capture uses a bounded geometry allowance tied to the requested feature limit.
Descent capture reports its refusal reason and backend status, with grid coordinates for failures
within an individual column.

### Jolt box faces

For an upright capsule at the interior of a Jolt box face, the raw query answers from the ideal face
plane instead of the solver contact, so walls and floors report exact axis normals. The path applies
only inside a declared numeric domain of 4,096 m. Each query checks it from live values:

- The request's swept capsule envelope, rounded outward in binary64 from its start, end, radius and
  half-length, lies within 4,096 m of the origin on every axis.
- The body's current centre of mass lies within 4,096 m of the origin on every axis.
- The body's stored quaternion and the leaf's stored quaternion each have one, two or four nonzero
  components of identical magnitude, which names an exact signed-axis rotation. Jolt stores compound
  child rotations as XYZ and reconstructs W. An authored quarter turn whose stored magnitudes differ
  is not eligible.
- The envelope of the body's eligible box leaves, measured from its centre of mass, lies within
  4,096 m on every axis.
- Jolt's cached world bound for the body lies within the discovery pad of that envelope at the live
  pose.

Both envelopes round outward by one binary64 step, so an envelope that reaches exactly 4,096 m is
outside the domain. A body or request outside the domain keeps Jolt's result for every leaf, both
from the solver contact and from face discovery, so each leaf has exactly one route.

Inside the domain the query composes the two ideal rotations exactly and forms the leaf centre
relative to the capsule in binary64. A classified face supplies the sole hit or clearance for that
leaf through the closed sweep endpoint. A positive-range sweep skips an initial face touch for tangent
or separating motion and keeps genuine initial penetration.

For penetration with the capsule centre strictly inside the box expanded by the capsule's axial
half-length, the nearest exit is the face with the least clearance. The capsule radius adds equally
to each exit distance. A provably unique nearest face supplies the axis normal and depth. Tied or
uncertain exits retain the solver result.

Face candidates come from one broadphase query over the capsule envelope widened by a fixed pad of
15.625 mm (2^-6 m). The pad depends on no world state, so a distant body cannot widen a local query.
Jolt builds a body's cached bound in binary32 and can round it inward, both in the compound-local
bound and in the world bound. Inside the domain that takes at most 12 operations on magnitudes below
16,384 m, each within 0.49 mm, and the composed child rotation adds at most 1.22 mm, for 7.08 mm in
all. The pad's remaining 8.5 mm covers the 1 mm primitive placement allowance and a stored rotation
whose float matrix is within 2^-22 of the exact axes in every entry, which is worth at most 3.9 mm.
Both binary32 neighbours of a quarter turn's 0.70710678 meet that. A body whose cached bound still
falls further inside its ideal envelope fails the last domain check, so the pad always reaches every
body the face path answers for.

Every face decision carries a bound on its binary64 rounding. Each sum recovers its own rounding
exactly, and a product or quotient whose fused residual is zero adds none. A decision built from
exact operations is therefore settled even on its boundary, such as a start that exactly touches a
face or a contact that lands at the closed sweep endpoint. Inherited operand error always
propagates. A decision inside its bound leaves the leaf unclassified.

Three comparisons run along the face normal: whether an axis separates the capsule, whether the gap
closes within the sweep and whether a start touches. Inside the domain their bounds stay below
6.4e-12 m. The interior test has no such fixed bound. It projects the contact onto the face, which
divides the gap bound by the closing component of the direction and multiplies it by the tangential
component, so a shallow approach amplifies the bound in that ratio. A start rounding of 2^-44 m on a
sweep whose closing component is 2^-20 becomes about 6e-8 m along the face. That bound matters only
this close to a face edge, where the leaf goes to Jolt. Unclassified leaves, edge and corner
contacts use Jolt's represented geometry.

## Evidence and certification

Represented support capture is single-flight per leaf. Readers of the same cold leaf wait for the
first capture and share the published representation. Capture computes only that leaf and takes no
other lock.

Proofs certify the geometry represented by the installed shape, including sweeps, incident faces,
support witnesses and joins. Jolt audits installation against authored geometry, including placement
drift in compound leaves and cylinder recentering. For primitives the reference uses the exact normalized
authored rotations. The bound encloses the displacement to both the published pose and Jolt's float
collision transform, including residue against ideal box face planes for every authored quarter turn.
It refuses a shape above the 1 mm installation error cap. Compare an authored surface
value against the represented proof interval with an allowance derived from the audited spatial bound
and the surface geometry. An exact grade comparison uses the represented slope.

Jolt mesh cooking omits exact zero-area triangles and same-winding duplicates with identical vertices.
Each retained triangle keeps its original authored triangle index, including across gaps left by omission.
Installation reports `MeshCookingTriangleLoss` if no faces remain or any remaining triangle fails Jolt's
face-area rule before or after packing. The codec must preserve its corners and the decoded mesh audit
must preserve its winding before publication.

For closest mesh features, Jolt excludes strictly more distant candidates using their squared-distance
bounds. A shared edge is decided against the represented coordinates. If the closest witness or its
complete incidence cannot be proved, the query returns `Unresolved` without publishing an owner.
See the [finite mesh proof](design/CAPSULE-FEATURE-MESH-PROOF-2026-10-07.md).

Jolt's admitted evidence snapshot records three certified-sweep classes. They cover leaves that
always refuse, leaves that require the general query domain, and leaves outside the stored
coordinate limit. The query evaluates the general query domain once and applies its mobility and
static exclusions to those classes. A selected unproved leaf can refuse a sweep even when the leaf
is outside the query aperture. Each evidence publication rebuilds the summary before it is readable.

For Jolt capsule contacts, endpoints strictly in front of a mesh face rule out an interior plane
crossing. On a coplanar seam, a closest pair strictly inside both segments can provide a floor
contact when the capsule axis lies parallel to the face. The represented axis and triangle placement
settle tangency exactly when the interval sign is uncertain. The bounded witness supplies the contact.

A convex witness is eligible when the represented solid lies on or behind its contact plane.
Jolt attempts an exact supporting-side check at a face, edge or vertex when the interval sign cannot
decide. The bounded closest pair supplies any published contact. If the exact check stays undecided,
Jolt refuses the whole receipt.

Static evidence publishes the authored-to-represented drift in the current frame as
`PhysicsEvidenceFace.AuthoredDriftMetres`. Jolt adds the displacement caused by rebasing to the
installation audit. It compares the current and original represented translations in absolute space,
so repeated shifts account for accumulated rounding and an exact shift keeps the installation bound.
The drift travels with the staged placement and its generation. Static evidence widens each
finite leaf bound outward by its authored drift and unions the results through the static tree. Each capture
traverses those bounds, including drift above 1 mm. Ordinary queries traverse the represented
bounds. The triangle search and final boundary test use the individual leaf's bound. A selected
static with a bound beyond the evidence field's finite range makes the capture unresolved. Selection
checks these statics under a separate admission limit. Excluded leaves preserve the spatial traversal
budget. The published coordinates still describe the actual collider, and the represented-to-collider error keeps its
independent meaning.
Jolt's static ray evidence carries the selected mesh feature with the static handle and leaf. Mixed descent
capture binds that address before forming the fan at the witness's exact represented height, since distinct
triangles can share a rounded hit distance. Leaf-only evidence requires a unique eligible triangle in the cast.
Descent capture uses a separate same-lease query when it needs intermediate authored faces between a
represented ray witness and the canonical surface. The witness audit bounds the horizontal search.
Only the original bake aperture supplies represented coverage. A path query charges all returned
features to its budget and authenticates triangles on the registered analytic handles. An intermediate
face can have upward authored support even when its represented plane is vertical. A capture with any drifted
analytic triangle resolves every analytic triangle by installed address through `IMovementAnalyticCaptureSource`.
Its physical gates read represented geometry and its authored gates read authenticated features.
[Terrain descent evidence](../KhaozEngine.Movement/README.md#internal-terrain-descent-evidence)

`IPhysicsStaticEvidence.MayDriftFromAuthored` states whether a backend can install geometry away from its
authored coordinates. It is false by default and true for Jolt worlds and views. A stored terrain certificate
uses it to decide whether exact evidence needs a live representation read, and drifted evidence always takes
one. A read is reusable for its world, geometry generation, origin and authenticated movement registration.
It compares installed coordinates in absolute world space. A rebase preserves the read's evidence when the
published coordinates plus the origin still match and drifted faces keep their recorded addresses and bounds.

Only the owning `JoltPhysicsWorld` can create its evidence publisher or read its live rows. Inside an
authenticated operation, the world checks the lease and selected view, then attaches the receiver, source,
lease, origin and generation to the output. The shared snapshot proofs have no lease or receiver and
return unstamped data. Trusted geometry and result constructors that take a receiver and lease are called
from authenticated backend operations. Geometry helpers can run on caller-built input without minting
current evidence. This boundary prevents an
independently assembled snapshot from producing a result that passes a live view's currency check.

Jolt's footprint proposal proof accepts exact closed contact with an identity-oriented box at the
proposal endpoint when the geometric witness proves it. Earlier box contact or overlap blocks the
proposal. An upright probe starting at exact radial tangency to a vertical-axis cylinder with zero
geometry error keeps its closed proposal even when the reconstructed rim contact precedes the start.
The descending probe cannot enter the cylinder side. The raw cap proof still requires closed-disc
membership and supplies the normal bound for the slope test.

Jolt's stationary proposal check can select triangle candidates through the represented mesh's
local bounds index when the installed mesh is aligned. Spatially disjoint triangles spend their
original descendant budget without running the closest-feature solver. Candidate order and the
closed sweep proof for each remaining triangle follow source order. Meshes outside the indexed
admission domain use the exhaustive proof. The stationary start of a downward support proposal can
exclude a triangle when the whole upright axis is certified strictly behind its face. A crossing
or uncertain axis still needs the stationary sweep proof. Raw mesh rays retain their one-sided rule.

When a Jolt mesh exceeds the footprint's source cache capacity, the proposal and member passes query
its represented bounds index before constructing polygons. Each phase bounds the work spent on visited
nodes and candidate triangles. The member phase shares its allowance across both column passes and
still refuses at the footprint's member limit. The uncached equivalence evaluator uses the same indexed
admission and work allowances for these meshes before evaluating the retained faces without shortcuts.

## Rigid bodies and constraints

Beyond static bodies, the seam also carries dynamic rigid bodies and joints. `AddDynamic` takes a
`PhysicsShape` (the same box/sphere/capsule/cylinder/hull/compound descriptors as statics) plus a
`DynamicBodyDescription` (mass, initial linear/angular velocity, a sleep threshold, where mass <= 0 is an
infinite-mass kinematic body), and returns a `DynamicBodyHandle` for `GetDynamicPose`/`GetDynamicVelocity`/
`SetDynamicVelocity`/`IsAwake` queries and `RemoveDynamic`. Joints connect two dynamic bodies, or one dynamic
body to a fixed world-space anchor (`ConstraintAttachment.OnBody`/`AtWorld`), via `AddConstraint(in
ConstraintDescription)`: the discriminated `ConstraintKind` selects ball-socket, hinge, slider, distance, or
weld, and a factory method (`BallSocketJoint`/`HingeJoint`/`SliderJoint`/`DistanceJoint`/`WeldJoint`) fills
only the fields that kind reads. A world-space anchor end is pinned by the backend as an infinite-mass point
that is not itself a collidable, so a character walks through a world-anchored pivot cleanly. Motors and
servos layer onto a joint (`WithHingeMotor`/`WithHingeServo`/`WithSliderMotor`/`WithSliderServo`/`WithWinch`):
a motor chases a target velocity, a servo chases a target angle/offset/length and holds it there, and
`SetConstraintTarget` retargets a live drive every frame, allocation-free. `Step` advances dynamics,
contacts, and constraints together under gravity, deterministic under a fixed `dt`.

## Two side-flows that feed it

**Static bodies (CPU collision shapes -> the physics world), baked offline, loaded as chunks stream:**

```mermaid
flowchart LR
    KIT["Prop kit glTF + manifest"] --> BAKE["ke-propbake (PropSurface.Tool)<br/>one CollisionShape per walkable-solid prop"]
    BAKE --> COLL[".coll per prop<br/>tree -> trunk Cylinder<br/>rock/solid -> base-aligned ConvexHull<br/>building -> full TriangleMesh<br/>building w/ collisionProxy -> Compound of convex boxes"]
    COLL --> LOAD["client: PropCollisionLoader.LoadAll(manifest) (Render3D)<br/>headless server: PropCollisionFormat.LoadDirectory (Physics, no Render3D)<br/>-> id -> PhysicsShape map"]
    LOAD --> SINK["Scene3DChunkSink.Load / Unload"]
    SINK --> STAT["ChunkStatics.AddAll / RemoveAll<br/>-> IPhysicsWorld.AddStatic / RemoveStatic"]
```

Per-prop scale is applied to the shape geometry at add time (the public `PhysicsShapeScale.Uniform` helper, which
covers every shape kind incl. Box and Compound); each static's Y is the placement's baked terrain height. By
default terrain height stays **analytic** (the `TerrainField`, not a physics body): the seam resolves
props and buildings, and the field resolves ground. Jolt audits the installed placement of base-aligned
hulls and cylinders so their authored bases stay at the intended height.

A game may instead **opt in** to terrain-as-physics-geometry (`Scene3DChunkSink(collideTerrain: true)`):
`TerrainChunkCollision` extracts each streamed chunk's SURFACE (skirts dropped, winding flipped so the top face
is collidable). `ChunkTerrainCollision` registers it at the chunk's region origin minus the physics
origin and removes it on unload. The character uses `PhysicsGroundProbe` to resolve terrain, props
and buildings through the same world. Games can continue to use the analytic terrain delegates.

A building may instead bake a simplified **collision proxy** (`PropCollisionBake.BakeProxy`, opt-in via a
`collisionProxy` manifest field): an authored `<id>_collision.glb` of separate convex blocks (solid body, stairs,
standable props, thin overhangs dropped) becomes a `CompoundShape` of convex hulls, one per object. Every collision
solid is convex (unique shortest exit), which structurally removes the wedge/pin class that a building's full
one-sided render mesh creates. The Jolt adapter flattens compound children to installed leaves
so collision and support proofs can identify the exact child. See
`tools/proxy-authoring/` for the authoring workflow.

**The same move resolved twice (authoritative + predicted), against the same seam:**

```mermaid
flowchart LR
    INPUT["MoveCommand (axes + yaw + jump bit)"] --> SSTEP["server: PlayerMoveSimulator -> effective movement binding"]
    INPUT --> CSTEP["client: ClientPrediction -> same movement binding configuration"]
    SSTEP --> WIRE["replicated position + movement and owner state"]
    WIRE --> RECON["client reconcile: replay unacked cmds"]
    CSTEP --> RECON
    RECON --> NOOP["match -> no-op (no rubber-band)"]
```

Client prediction uses matching movement configuration and its own resident physics. Legacy uses
`CharacterMovement.Step` with optional `WorldBounds`. Contact uses the registered ordinary environment,
water field and absolute boundary through one leased binding. Both predict around solid props and clamp
at the playable wall. A client with missing resident data holds and defers an unclassified correction.
See [ordinary network configuration](../KhaozEngine.NetWorld/README.md#ordinary-contact-configuration).

**Analytic terrain keeps one complete owner.** A TileWorld registration puts its ground meshes, props, walls,
decks and blocked shapes in one complete `IPhysicsWorld`. When point-height terrain also supplies the character
ground, the movement caller creates a non-owning `IPhysicsWorldQueryView` that excludes only the registration's
ground handles and passes that view to `CharacterMovement.Step` or `StepTowards`. The complete owner remains the
source for simulation contacts, dynamic observations, general queries and `PhysicsNavBake.Capture`, whose real
ground columns have no analytic missing-column fallback. `GroundMoveContext` keeps the complete world in
`Physics` and accepts the selected view through `MovementQueries`, with exact `SourceWorld` identity and origin
checks at step boundaries. The view does not change collision math, geometry or query layers. Physical-only
unified terrain through `PhysicsGroundProbe` remains a separate valid path.

**Runtime statics use the movement registration.** Apply `RuntimeStaticChange.Set` or `Remove` batches between
movement reads. The complete owner must expose certified reads and `IPhysicsStaticMutationSource`. Geometry and
canonical provenance publish inside its exclusive writer interval, so existing Contact and Legacy selected views
observe the same real statics. Shell sweeps, overlap recovery, placement, footprint support, ground signals and
swimming solid clearance retain their ordinary static queries. Runtime tops supply support under baked-static rules.
Reserve their whole absolute volume in the registration's fixed extent at setup. For example:

```csharp
var owner = new MovementSupportKey(registration.WorldId, "gate");
registration.ApplyRuntimeStatics([
    RuntimeStaticChange.Set(owner, new BoxShape(new Vector3(0.2f, 1f, 3f)), Pose.At(absoluteCentre))
]);
// At a later tick, after the previous movement read has ended.
registration.ApplyRuntimeStatics([RuntimeStaticChange.Remove(owner)]);
```

`Generation` is the live registration revision. `GeometryGeneration`, authored digest, extent and exclusions keep
their installation values. Raw static writes still make Contact reads Unresolved and cannot be accepted by a later
batch. A failure after a possible source edit poisons the installation until the host rebuilds it. Hosts reproduce
the same baseline and tick history during prediction and replay. Existing authored navigation remains unaware of
these blockers, so a routed body can hit a wall and stall. Bake before runtime edits or use a separate authored-only
installation. See [runtime static batches](../KhaozEngine.Locomotion/README.md#runtime-statics).

**A dynamic body replicated to clients (server-authoritative, no client-side prediction of the body):**

```mermaid
flowchart LR
    STEP2["server: IPhysicsWorld.Step(dt)<br/>(dynamics + contacts + constraints)"] --> SAMPLE["DynamicBodyReplication.Sample<br/>(NetWorld)<br/>GetDynamicPose / GetDynamicVelocity,<br/>gated on IsAwake"]
    SAMPLE --> COMP["ReplicatedPosition (position)<br/>+ DynamicBodyState (orientation + velocity)"]
    COMP --> WIRE2["AoI snapshot / delta"]
    WIRE2 --> CLI2["client: fixed-delay interpolation buffer<br/>(same path as a remote player)"]
```

`DynamicBodyReplication.Sample` runs once per server tick AFTER `Step`, so the fresh pose lands in that
tick's snapshot: it writes each tracked body's position into `ReplicatedPosition` (driving area-of-interest,
same as a player) and its orientation + linear/angular velocity into `DynamicBodyState`. A sleeping body
(`IsAwake` false) is skipped, so a resting crate stops generating snapshot churn. The client
never simulates a dynamic body: it interpolates the replicated pose on the same fixed-delay buffer a remote
player uses, orientation slerped between snapshots.

## The same path in words

1. A `MoveCommand` (move axes, yaw, jump bit, face-camera flag) reaches `CharacterMovement.Step` from the local
   `CharacterController3D`, the server's `PlayerMoveSimulator`, or the client's `ClientPrediction`.
2. `Step` runs the horizontal core (camera-relative move, plus the steep-terrain wall slide via the
   `groundNormal` delegate and the `groundHeight` one: a destination both past `MaxSlopeRadians` and above what
   this tick can REACH keeps only its along-face component, while a descent falls through. The reach is a
   `StepHeight` while the character is GROUNDED, since a step is what footing buys, and the tick's own resolved
   upward motion when it is not - zero while it falls - so the ground clamp can never seat a body higher than its
   own velocity carried it, 17.29.0/#468) and the
   vertical physics (gravity terminal-clamp, jump with coyote/buffer, air control). A tick that starts in contact
   with too-steep ground takes the SLIDE instead: no traction means `Grounded` false, and gravity decomposed
   against the surface accelerates it down the fall line (the contact deletes only the into-surface component, so
   contour momentum and a signed up-slope fall line both survive it, and a body the world is holding up is
   supported, a concave crease being the case that motivates it). The slide's GEOMETRY - the fall line, the
   contour, the face of a wall contact - is read from the ground-HEIGHT field by a central difference at capsule
   scale, not from the ground-normal delegate, which only classifies steepness and folds (17.29.0/#468): the plane
   the slide resolves against has to be the surface the ground clamp seats to, or the two pump energy every tick.
   A wall contact reads that plane at TWO points (17.32.0/#502): the destination's, which says which component the
   wall eats, and the walker's own column's, which the survivor is then made level on so a face that bends in plan
   stops selling altitude to a character already resting on its traction ceiling. That levelling only ever REMOVES
   rise: on a face bending the other way (a cove, a bowl) the same arithmetic would add it, so it is gated on its
   own sign and the concave case keeps the behaviour it had before the rule existed, bit for bit.
   Then it resolves against the
   world: a capsule **sweep** along the move, a downward **support probe** so the character stands on prop
   tops, and a **depenetration** push-out (`ComputePenetration`, iterated) to collide-and-slide. A `null`
   world means terrain-only (the analytic field still clamps Y).
3. Everything in step 2 is expressed in `KhaozEngine.Physics` seam types (`IPhysicsWorld`, `CapsuleShape`,
   `Pose`, `RayHit`/`SweepHit`). Movement and netcode depend only on the seam.
4. `JoltPhysicsWorld` answers those queries through the shared native physics domain.
5. Static bodies got into that simulation from the bake side-flow: `ke-propbake` wrote a `.coll` shape per
   prop, `PropCollisionLoader` read them into an id -> `PhysicsShape` map, and `Scene3DChunkSink` (via
   `ChunkStatics`) called `AddStatic`/`RemoveStatic` as chunks streamed in and out. The `.coll` decode itself is
   the render-free `PropCollisionFormat` in `KhaozEngine.Physics`, so a headless authoritative server (no
   Render3D/Gpu/Windowing) loads the same shapes via `PropCollisionFormat.LoadDirectory`/`Load`. The client
   decodes through the same code with `PropCollisionLoader.LoadAll(manifest)`. Use the same physics build
   and settings on both heads when the client predicts against the server's geometry.

## Hosted physics rebase diagnostic

The separate `physics-rebase-perf.yml` CPU lane runs on `main` every Monday at 04:37 UTC and on
`workflow_dispatch` against the ref it is started on. It checks out its event's own commit, so the summary
always describes the commit the run names. It uses only GitHub-hosted `ubuntu-24.04`, follows the isolated
hosted bench pattern, and is outside the solution, push/PR workflows and merge/release gates. It needs no
GPU or paid runner. Dispatch it with `gh workflow run physics-rebase-perf.yml --ref <branch>`.

`tools/Physics.Rebase.Perf.Tests` shares the warmed resident fixture with the deterministic Game.Tests guards:
25 terrain meshes, 2,000 prop statics and 200 dynamics. It retains five interleaved samples, each one step
followed by a rebase out and back. A scheduler burst lands near the step its rebase is compared with.
The verdict is the median of the five per-sample rebase/step ratios, so one preempted sample cannot decide it.
Each rebase duration is half the pair's duration. The fact writes every paired sample and the median ratio
to the job summary before asserting. A median above 3x fails that job and retains its TRX artifact.
Exactly 3x passes. A missing, skipped or unmatched measurement also fails. The report includes a separate
Jolt rebase profile with native preview, inventory match, managed evidence staging, native commit,
managed publication, allocation and GC counts.

The 3x bound leaves headroom for hosted runner noise and still fails an unbounded broadphase refit.
The deterministic rebase checks cover the published state, but extra work inside the native tree can
produce the same state. This timing diagnostic covers that cost without gating merges.
[#1512](https://github.com/APKiwiOrg/KhaozEngine/issues/1512)
The perf project refuses accidental execution outside its dedicated GitHub workflow. Local verification
builds it and tests only the pure summary/verdict logic, never the timing workload.

## Where to look in the code

| Box | Type / file |
|---|---|
| The backend seam | [`KhaozEngine.Physics/IPhysicsWorld.cs`](../KhaozEngine.Physics/IPhysicsWorld.cs), `PhysicsShape.cs`, `Pose.cs`, `Queries.cs`, `Handles.cs` |
| Dynamic bodies | [`KhaozEngine.Physics/DynamicBodyDescription.cs`](../KhaozEngine.Physics/DynamicBodyDescription.cs) |
| Joints / motors / servos | [`KhaozEngine.Physics/ConstraintDescription.cs`](../KhaozEngine.Physics/ConstraintDescription.cs) (`ConstraintKind`, `ConstraintMotor`, `ConstraintAttachment`, the joint factory methods), `ConstraintHandle.cs` |
| Jolt binding | [`KhaozEngine.Physics.Jolt/JoltPhysicsWorld.cs`](../KhaozEngine.Physics.Jolt/JoltPhysicsWorld.cs), [native physics domain](../native/README.md#physics-domain) |
| Movement that resolves vs the seam | [`KhaozEngine.Locomotion/CharacterMovement.cs`](../KhaozEngine.Locomotion/CharacterMovement.cs) (`Step`) |
| Local controller / server sim / client prediction | `KhaozEngine.Game.Render3D/CharacterController3D.cs`, `KhaozEngine.NetWorld/PlayerMoveSimulator.cs`, `WorldClient.cs` |
| Shape bake (offline) | [`KhaozEngine.PropSurface.Tool/Program.cs`](../KhaozEngine.PropSurface.Tool/Program.cs) (`ke-propbake`), `KhaozEngine.Render3D/Models/PropCollisionBake.cs` |
| Shape load + chunk statics | `KhaozEngine.Render3D/Models/PropCollisionLoader.cs` (client/manifest), [`KhaozEngine.Physics/PropCollisionFormat.cs`](../KhaozEngine.Physics/PropCollisionFormat.cs) (render-free format + headless loaders), [`KhaozEngine.Terrain.Render3D/ChunkStatics.cs`](../KhaozEngine.Terrain.Render3D/ChunkStatics.cs) |
| Terrain-as-physics (opt-in) | [`KhaozEngine.Terrain.Render3D/TerrainChunkCollision.cs`](../KhaozEngine.Terrain.Render3D/TerrainChunkCollision.cs) (surface extraction), `ChunkTerrainCollision.cs` (chunk lifecycle), [`KhaozEngine.Physics/PhysicsGroundProbe.cs`](../KhaozEngine.Physics/PhysicsGroundProbe.cs) (raycast ground delegates) |
| Dynamic-body replication | [`KhaozEngine.NetWorld/DynamicBodyReplication.cs`](../KhaozEngine.NetWorld/DynamicBodyReplication.cs) (server-side sampler), `DynamicBodyState.cs` (the replicated component) |
