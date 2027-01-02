# KhaozEngine.Movement

Opt-in composition of Locomotion, Navigation and Physics, with shared exact arithmetic from Primitives.
Add this package explicitly to a client or
server that needs body-aware movement geometry, absolute-coordinate ground movement, a physics-backed
ground navigation profile, a baked profile set loaded without physics, or a route-free approach. It stays
outside every umbrella and carries no backend, input or rendering dependency.

Ordinary contact configuration refusals use the shared
[Locomotion reason and identifier contract](../KhaozEngine.Locomotion/README.md#configuration-and-capability-refusals).
`MovementConfigurationException` preserves `ArgumentException` catches and `MovementCapabilityException`
preserves `NotSupportedException` catches. Head admission and movement arithmetic are unchanged.

## The native ground search

`GroundNavigation` answers through the native search of `KhaozEngine.Native`: `Planner`, `AllowsSegment`,
planning workspaces, `MoveToRange` and `GroundPursuit`. It needs the `khaoz_native` library on the running
RID (see the Native package).

- A profile copies its grids, columns and links into one native map, shared by its views. The map is made at
  the first question, and `GroundNavigationBake.Load` makes it before it returns, so no tick pays for it.
  A profile that nobody asks makes none. The map is freed when the profile and its views are collected.
- `ExcludingAreas` builds the view's refusals in the call. That takes tens of milliseconds for a new area and
  as much once for the rule without an area, so call it at load.
- A reach goal from a mover or pursuit goes to the search as numbers. A `NavGoalRegion` with your own
  function is asked once for each open cell of its square, before the search starts.
- Concurrent questions on one profile each use their own native search. A predicate can ask the planner
  again.

Plain grids go to the same search through `GridPathPlanner`. The bake's proofs and drops run in managed code.

## Fixed-quota region planning

`MoveToRange` plans across calls when `PathFollowConfig.Planning` is set. Check the profile's
`SupportsPlanningRequests` and create one `GroundNavigation.CreatePlanningWorkspaces` pool per
profile or view. It serves that profile's planner and every mover of it, including the movers that
straighten with `RouteApproachOptions.StraightenRoutes`. One workspace per sharing mover
prevents queueing. A smaller pool lends workspaces to the oldest waiter first, so the other owners'
tick order affects when a route is adopted.

The optional factory budget defaults to `PathQueryBudget.Default` and must cover the expansion and
snap limits used by the movers. The per-call work quota is separate. Choose it using the
[consumer guide](../docs/USING-KHAOZENGINE.md#planning-routes-across-calls) and supply at least
`PathPlanningConfig.MinimumQuotaUnits`. For one straightening mover:

```csharp
using var pool = profile.CreatePlanningWorkspaces(count: 1);
var follow = new PathFollowConfig
{
    Planning = new PathPlanningConfig(new PathWorkBudget(quotaUnits), pool),
};
var mover = new MoveToRange(profile, follow, new RouteApproachOptions { StraightenRoutes = true });
try
{
    // Call once per simulation tick with the current body and target.
    RangeSteering step = mover.Tick(body, tuning, target, range, run, dt, context);
}
finally
{
    mover.Reset();
}
```

Keep the pool alive while its movers use it. Serialize pool reads, ticks, resets and disposal.
Reset each mover before dropping it or changing target identity, placement or profile, then dispose
the pool. Disposal cancels leased or queued work. Completed routes awaiting adoption remain
available. A later tick that needs to begin a request on a disposed pool throws `ObjectDisposedException`.

One lease covers start admission, search and optional straightening. The result matches synchronous
planning on the same inputs. While `PlanningPending` is true, a planning wait returns
`WaitingForPath` at zero motion, drops the old route and leaves the stall window untouched, including
in supported Drop preparation. An exhausted Partial route still counts its cooldown wait toward stall.
Suspension pauses work: the mover returns `Suspended` at zero motion and leaves an outstanding
request in place with `PlanningPending` still true. A route that completes on a later slice waits for
the next tick that processes it. Feet inside range arrive and drop it. Otherwise the mover adopts it
if the feet are bit-identical to the query start or still resolve to the same admitted start node,
and plans again from the current feet if not. Feet that go [back from an edge](#back-from-an-edge) resolve to the
stand that they go to. A tick that processes a target shape or range change
cancels the old request, and returning `InRange` also drops it. If the capsule no longer matches the
navigation profile, the tick refuses it before any cancellation, so reset the old mover and use a
compatible profile.

A workspace holds one native search. It grows with what its questions need and keeps that storage, and
nothing in it has the size of the map. The declared budget sizes nothing, but a query above it is refused.
A request whose goal is your own function judges the goal's cells in one go on its first advance, outside
the quota. `GroundPursuit` plans synchronously, because its caller decides on the answer.

## Ground pursuit for committed travel

`GroundPursuit` plans and steers one active pursuit without stepping physics or writing actor state. Construct it
with `GroundNavigation` and optional `PathFollowConfig`. It checks the actual capsule and resolved
`GroundMoveContext` binding against the baked profile.

`Admit(in MoveState, in MoveTuning, in ReachTarget, in GroundPursuitSettings, GroundMoveContext)` checks current
exact 3D reach first, then the shape-distance `TriggerRange`. It requires a Complete, nonempty route whose endpoint
belongs to current reach, whose waypoints are all Walk and whose horizontal length fits `MaximumPathLength`.
Hop, Drop and unknown transitions refuse. Pursuit sets `PathQueryBudget.WalkOnly` on admission and every replan,
so a drop-enabled profile can choose a longer walking detour. It also checks every returned waypoint kind.
Straightening drops only guarded walking shortcuts. Actual-to-route entry and every kept segment use the
profile's supported-walk guard.

For an ability that refuses an area the actor may otherwise enter, pass
`navigation.ExcludingAreas(wetSurfaceBit)` to `GroundPursuit`. The mask uses the game's captured `uint` area
bits. This immutable view shares the baked graph and captured columns, including those loaded from a bake,
without another capture or profile bake. Reuse a view across pursuits. Zero returns the same instance and
chained calls accumulate exclusions. The baked required and excluded masks remain in force, so excluding a
required bit refuses every affected surface rather than replacing the original filter.
Views also share the source's current terrain routes and certificate cache, including later evidence rebinding.
`MoveToRange` keeps the stored terrain policy and refuses excluded terrain links before following them.

The full capsule footprint checks the exclusion at search nodes and along directed edges, including Stair
links with dry endpoints. Admission, every replan, straightening, actual-to-route entry and waypoint advancement
use the narrowed supported-walk guard. If a filtered route fails, pursuit tries one diagnostic walking query
against the original baked profile with the same budget. A complete, valid original route produces NoPath with
`GroundPursuitDetail.ExcludedArea`. Otherwise the filtered query's existing detail is retained. This diagnostic
can consume one extra query budget and never supplies steering or authorizes travel. Default construction
without a narrowed view retains its existing behavior.
The diagnostic needs the source profile of a view.

`GroundPursuitSettings(triggerRange, maximumPathLength, stopDistance)` requires finite positive trigger and path
limits, and finite nonnegative stop distance. Trigger range applies only at admission. The path cap applies to the
remaining route at admission and every replan, not total distance travelled. Route length and
`GroundPursuitResult.RemainingPathLength` are horizontal XZ metres. Slope rise does not consume budget, so these
values are not surface arc length. Endpoint membership and arrival always use exact 3D capsule-to-target reach.
The commitment timeout bounds total pursuit duration.

Ready always supplies a finite nonzero unit `Direction` and positive finite remaining length for
`MovementCommitmentRequest.ForGroundTravel`. AlreadyInRange and OutOfRange are separate admission outcomes.
NoPath, TooLong and UnsupportedState refuse or terminate. `GroundPursuitDetail` distinguishes partial,
unreachable, excluded-area, non-walk, empty, invalid endpoint, invalid entry and unusable direction routes, a map that is
not loaded where the route needs it, plus unsupported state and profile diagnostics. Malformed parameters remain BCL exceptions.
Nobody begins a charge from a place near an edge where a body can only go back. Admission refuses it with `NoPath` and
`InvalidEntry`.

Call `Tick(in MoveState, in MoveTuning, ReachTarget? target, float dt, GroundMoveContext)` from the authoritative
game tick. It checks the current target's exact reach before route following. It replans on target drift, corridor
exit, route consumption or invalid endpoint membership, including target motion below the normal drift threshold.
Budget, drift, corridor and cooldown defaults come from `PathFollowConfig`. A previously nonterminal corridor
reaching its stale terminal refreshes once immediately under waypoint radius and layer checks. A fresh query
already terminal at its start keeps the cooldown. A due replan cooling down returns Travelling with the last valid
direction and zero remaining length to hold the commitment. Route consumption, a cached endpoint or a spent
commitment budget never proves arrival. A valid final approach keeps steering with positive remaining length
inside `AcceptRadius` while outside exact reach. Terminal proximity only changes the timing of an otherwise due
replan. No usable horizontal direction outside exact reach also makes a replan due, preserving cooldown holds
until refresh can supply a route. An unusable fresh route still returns NoPath with NoDirection.

Crossing an intermediate waypoint counts as progress along the actor's active steering leg, including at corners.
The leg begins at the query start, then at the actor's current feet whenever advancement selects another waypoint.
Proximity skipping a waypoint does not visit it and cannot witness crossing its successor without actor movement.
Advancement requires supported-walk admission from the current feet to the next waypoint. If a crossed entry is
refused, replanning becomes due instead of steering back across the old waypoint. Corridor distance still uses
the route's original segments.

The game owns target identity, speed, preparation, timeout, recovery and cancellation. After a Ready admission,
queue begin with the returned direction and length. On each `OnBeforeTick`, forward Travelling to
`SteerMovementCommitment(actor, sequence, result.Direction, result.RemainingPathLength)`. Map Arrived, TargetLost,
NoPath, TooLong and UnsupportedState to the corresponding `EndMovementCommitment` reason. Stop ticking on a
terminal result. Use the authoritative arrival event for validated effects and the ended event for cleanup.
Pass null for a missing target. Call `Reset()` for target replacement, teleport or manual cancellation, then admit
afresh. Tick after reset reports UnsupportedState with NotAdmitted. Clients replay carried controls without a
navigation query. Load a server-side profile matching the actor capsule and resolved movement binding before
admission. The actor must be grounded, neither swimming nor airborne from water, without buffered jump or an
active commitment. Game root and stun policy is caller-owned. See the
[consumer contract](../docs/USING-KHAOZENGINE.md) for the complete `OnBeforeTick` example, immediate strike on
arrival and cleanup on end, and the [rationale](../docs/design/FORCED-MOVEMENT.md) for the package and prediction tradeoffs.

## Exact 3D reach

`MovementBody` is an upright capsule in absolute metres. `Centre` is the capsule centre, `Radius` is
positive, and `HalfHeight` includes the rounded ends and must be at least the radius. All values must be
finite. The capsule's vertical axis extends `HalfHeight - Radius` above and below its centre.

`ReachTarget.Capsule(in MovementBody)` preserves the target's own dimensions.
`ReachTarget.Box(Vector3 centre, Vector3 halfExtents, float yawRadians = 0f)` uses exact box faces and
corners. Its X/Z half-extents must be positive, its Y half-extent may be zero, and all inputs must be
finite. Positive yaw rotates local +X toward world -Z, matching
`Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRadians)` on a physics pose.
`ReachTarget.Point(Vector3 position)` accepts any finite position, including zero. Default bodies and
targets are invalid and operations refuse them with `ArgumentException`.

```csharp
using System.Numerics;
using KhaozEngine.Movement;

var actor = new MovementBody(new Vector3(0f, 0.75f, 0f), 0.25f, 0.75f);
var other = new MovementBody(new Vector3(1.5f, 0.75f, 0f), 0.25f, 0.75f);
var target = ReachTarget.Capsule(other);
float distance = ReachGeometry.Distance(actor, target); // 1 metre between edges
bool reached = ReachGeometry.Within(actor, target, 0.75f, tolerance: 0.25f);
```

`Distance(in MovementBody, in ReachTarget)` returns the shortest 3D edge distance, clamped to zero for
overlap. It retains compensated relative components and squared-product residuals until the signed
distance numerator has cancelled. This preserves local gaps beside large coordinates, dimensions and
radii, including tiny positive distances near a huge sphere's tangent. It refuses results above `float.MaxValue` with
`ArgumentOutOfRangeException` before returning a float. `Within(in MovementBody, in ReachTarget,
float range, float tolerance = 0f)` compares the signed squared-distance residual against the expanded
radii plus range and tolerance. The float-limit check uses the same metric before narrowing the result.
`Distance` rationalizes the retained numerator and rounds only its final float result. Use `Within` for
boundary decisions rather than comparing the rounded `Distance` result to a range.
Both threshold inputs must be finite and nonnegative. Addition is checked against the larger operand's
remaining headroom, including a tiny positive operand added to `float.MaxValue`. Their sum must fit the finite float range or
`Within` throws `ArgumentOutOfRangeException`. There is no gameplay epsilon. A distance above the
finite float range simply fails a valid `Within` query.

## Absolute ground movement context

`GroundMoveContext` adapts the shared `CharacterMovement.StepTowards` core to absolute world providers and a
caller-owned physics world. Its public constructor is:

```csharp
public GroundMoveContext(
    Func<float, float, float> groundHeight,
    Func<float, float, Vector3>? groundNormal = null,
    IPhysicsWorld? physics = null,
    Func<float, float, Vector2>? clampXz = null,
    Func<float, float, float, MovementMedium>? medium = null);
```

The original five-parameter constructor and its optional defaults remain available. The selected movement
overload takes explicit arguments:

```csharp
public GroundMoveContext(
    Func<float, float, float> groundHeight,
    Func<float, float, Vector3>? groundNormal,
    IPhysicsWorld? physics,
    Func<float, float, Vector2>? clampXz,
    Func<float, float, float, MovementMedium>? medium,
    IPhysicsWorldQueryView? movementQueries);
```

The read-only `GroundHeight`, `GroundNormal`, `Physics`, `ClampXz`, `Medium` and `MovementQueries` properties
retain those providers. `Physics` remains the complete caller-owned world. When `MovementQueries` is present,
only movement uses that selected view. Its `SourceWorld` must be the exact same reference as `Physics`, so a
missing or different source is rejected even when two worlds have equal origins. Ground height, normal, clamp
bounds and medium coordinates are absolute. Physics poses and queries are local to `IPhysicsWorld.Origin`. A
step changes only `MoveState.Position` into that local frame and back.
Legacy tunings read `ClampXz`. Contact does not read it and enforces the world edge through `MovementBoundary`.
Velocity, facing, effect scale, commitment and timers keep their carried values. A water surface returned by
`Medium` is converted from absolute Y to the local frame for the core.

The context reads and freezes the current origin for one sequential step, checks it at every provider boundary,
and rejects a rebase or recursive step during that step. Rebase only between steps. The context does not step,
dispose or rebase the physics world. The caller owns the world, statics and sequential lifetime. Delegate wrappers
are cached once when the context is constructed. The internal adapter validates the actual ground and medium
controls, including a positive finite radius, a half-height of at least `max(0.1, radius + 0.005)`, a finite
capsule length, a slope below `pi / 2`, ordered medium thresholds and finite nonnegative controls. The permitted
default `FacingTurnSpeed = float.PositiveInfinity` remains valid.

Dry traversal contexts retain `MovementQueries` while omitting the medium provider, so navigation edge proofs
use the same selected movement queries. A view reads the source `Origin` live between steps, but a full or selected
origin change or a source identity change during a step is rejected at the existing provider boundaries.

The context does not expose a public `Step` method. Its internal adapter is the shared frame seam used while a
profile is being built.

Ordinary contact movement uses this overload. The original overloads retain legacy movement:

```csharp
public GroundMoveContext(
    Func<float, float, float> groundHeight,
    Func<float, float, Vector3>? groundNormal,
    IPhysicsWorld? physics,
    Func<float, float, Vector2>? clampXz,
    Func<float, float, float, MovementMedium>? medium,
    IPhysicsWorldQueryView? movementQueries,
    IMovementWaterField? movementWaterField,
    OrdinaryMovementRegistration? movementRegistration,
    MovementBoundary? movementBoundary,
    string? legacyOnlyContactRefusal = null);
```

Select `MoveTuning.Controller = MovementControllerKind.Contact` and a non-Legacy `Water` policy. The registration,
boundary and certified query capabilities are required. `SupportsContactController` records the construction's
capabilities. Tuning is validated on first use and cached by value. A medium delegate requires a field. For contact
movement, `Medium` is one absolute-coordinate point delegate derived from that field and the last admitted tuning.
Contact approach pacing samples the ordinary leased query with the carried centre and actual physics frame. It uses
the controller's swimmer classification, including the converted interval, free-surface flag and support decision.
The public `Medium` delegate retains its absolute feet contract for legacy consumers. Actual movement proves every
water boundary under a lease, through the certified water trace or the producer's capture certificate.
The dry traversal helper remains legacy-only and cannot bypass contact water proof.
Legacy traversal reuses its resource-free binding when source and unit-speed probe tuning alternate. Each
changed tuning still validates and drives the actual movement call, without allocating another binding.
The ordinary composition rests at the support height with zero placement offset. Public explicit motion below
keeps its 0.001 m offset. Ordinary contact requires query leases, capsule contacts, complete support footprints
and certified capsule sweeps, valid shell/foot geometry and positive gravity, maximum fall speed and swim-enter
depth fraction. The selected foot radius must be at least 0.01 m. No missing capability falls back to Legacy.

The context implements `IDisposable`. A supplied `MovementQueries` view remains borrowed. Without one, a contact
construction creates one selected view and releases it on disposal. It never disposes the physics source.
`legacyOnlyContactRefusal` lets a producer record a restriction when constructing the context, before tuning is
known. Every later contact use throws `GroundContactCapabilityException` with `ContactProducerRestricted` and
that producer-supplied text in `Restriction`. The existing constructor keeps its signature. An additional overload
accepts `GroundContactProducerKind? producerKind` and `GroundContactCapability? requiredCapability` after the
restriction string. These identifiers are optional metadata and do not change admission. Resolver-1 MapDoc contexts
carry `ProducerKind = MapDocResolverOne` and `RequiredCapability = NativeMapDocContact`, the native G1b adapter.
The string-only overload leaves both identifiers null. No production friend access is required. Movement depends on
Locomotion, Navigation and Physics, with no renderer dependency. The input-driven `CharacterController3D` lives in
`KhaozEngine.Game.Render3D` and selects the same binding through its own Update overload. Dispose the context
or controller to release its engine-created view. Caller-supplied views and physics sources remain borrowed.

### Ground context contact refusals

`GroundContactCapabilityException` derives from `NotSupportedException`, preserving existing catches, and carries
a non-nullable `GroundContactCapabilityRefusal Reason`. Messages remain developer prose. `Restriction` is open,
producer-supplied text. Known engine producer and capability values use `GroundContactProducerKind` and
`GroundContactCapability` enums. Identifiers are null when the reason does not use them or the producer omitted them.

| `GroundContactCapabilityRefusal` | Refused rule | Identifiers |
| --- | --- | --- |
| `ContactProducerRestricted` | The producer restricted this context to legacy movement | `Restriction`, optional `ProducerKind` and `RequiredCapability` |
| `OrdinaryContextRequired` | Contact movement requires an ordinary-constructed context | `RequiredKind = OrdinaryContact` |
| `OrdinaryPredictionRequired` | Contact prediction requires an ordinary contact binding | `RequiredKind = OrdinaryContact` |

## Bounded static physics capture

`PhysicsNavBakeOptions` is an immutable record with this exact parameter list and defaults:

```csharp
public sealed record PhysicsNavBakeOptions(
    float MinX, float MinZ, float MaxX, float MaxZ, float CellSize,
    float ProbeHeight, float ProbeRange, float MaxSlopeRadians,
    int MaxCells, int MaxLayerCells, int MaxSurfacesPerColumn = 4,
    float EdgeProbeSeconds = 1f / 30f, int MaxEdgeProbeSteps = 64)
{
    public bool SampleWater { get; init; } // default false
}
```

Bounds are absolute, half-open XZ bounds. `ProbeHeight` is absolute Y. Cell, layer, sample and edge controls
are finite, positive and checked before arrays are allocated. `MaxCells` bounds captured columns and
`MaxLayerCells` bounds the later grounded layer extraction. These storage and movement-slice budgets do not
promise a column query time bound.

Area policy is supplied by the immutable `NavAreaFilter(uint Required, uint Excluded)`. Every required bit must
be present, every excluded bit must be absent, and overlapping masks are refused. A
`NavAreaClassifier(Vector3 absoluteFeetPosition)` assigns caller-defined `uint` tags at absolute captured feet
positions.

```csharp
public sealed partial class PhysicsNavBake : IDisposable
{
    public static PhysicsNavBake Capture(
        GroundMoveContext context,
        PhysicsNavBakeOptions options,
        NavAreaClassifier classify);

    public void Dispose();
}
```

Capture requires a populated `GroundMoveContext.Physics` world and samples static physics through
`PhysicsColumnProbe`. It always uses the complete `Physics` world, not `MovementQueries`, so authored ground
columns remain available for navigation capture. It freezes the physics origin, queries local coordinates,
converts hit heights back to absolute Y, and samples in canonical Z then X order. Every captured surface stores
its absolute height, headroom and area tags. The probe uses a `MaxSurfacesPerColumn + 1` buffer so an over-cap
column is refused. Missing columns, padded centers, and exact outer-edge misses remain empty and therefore
blocked. Capture never fills a miss from the analytic ground provider. The classifier is not retained by the
captured data.

`SampleWater` opts capture into recording water for aquatic profiles. It is off by default, and then capture never
calls the context's medium and its output is unchanged. With it on, capture refuses a context without a medium with
`ArgumentException` naming `context`. It samples the medium once per in-bounds column after the physics probe, with
the feet at the column's lowest captured surface, or at `ProbeHeight - ProbeRange` for an empty column. An in-water
sample whose finite water surface lies above those feet records one water entry for the column: its absolute
surface height and the area tags the classifier returns at the water surface point. A column holds at most one
entry, found from its lowest surface, so a pool on a deck above dry ground is not seen. The medium must be the same
provider runtime movement uses, and the context's ground height must lie at or below the captured bed in every water
column, because the swim step floors a swimmer at the ground height. A flat analytic ground at the water surface lifts
swimmers off their float line.

Keep statics and the origin unchanged while constructing profiles. `Dispose` releases the retained context
reference only. It never disposes statics, providers or the physics world. A built profile owns immutable
captured columns and remains usable after the builder and its world are disposed.

Bake from an authored-only installation, or finish capture and every profile before admitting runtime statics.
`Capture` and profile preflight refuse a context whose movement registration has live runtime entries with
`InvalidOperationException`. The bake never removes blockers or hides them with a handle filter. Contact basis
checks refuse any geometry change between reads, including an add followed by removal. A bare Legacy context
without registration still requires the caller to supply authored-only physics.

## Capsule checked ground profiles

Build one immutable profile for a capsule geometry and an area policy:

```csharp
public sealed partial class PhysicsNavBake
{
    public GroundNavigation BuildProfile(
        in MoveTuning tuning,
        NavAreaFilter areas);
    public GroundNavigation BuildProfile(
        in MoveTuning tuning,
        NavAreaFilter areas,
        GroundProfileOptions options);
    public GroundNavigation BuildProfile(
        in MoveTuning tuning,
        NavAreaFilter areas,
        GroundProfileOptions? options,
        NavBakeExecution? execution);
}

public sealed record GroundProfileOptions
{
    public static GroundProfileOptions Default { get; }
    public bool Aquatic { get; init; } // default false
    public float MaxDropMetres { get; init; } // default zero
}
```

The resulting `GroundNavigation` exposes exactly this public surface:

```csharp
public sealed class GroundNavigation
{
    public NavSpace? WholeSpace { get; }
    public IRegionPathPlanner Planner { get; }
    public float AgentRadius { get; }
    public float AgentHeight { get; }
    public bool Aquatic { get; }
    public float MaxDropMetres { get; }
    public bool AllowTerrainDescents { get; }
    public bool SupportsPlanningRequests { get; }
    public PathPlanWorkspaces CreatePlanningWorkspaces(int count, PathQueryBudget? largestBudget = null);
    public GroundNavigation ExcludingAreas(uint excludedAreas);
    public bool AllowsSegment(Vector3 fromFeet, Vector3 toFeet);
    public GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet);
    public void Validate(EffectiveMovementBinding binding);
    public void Validate(in MoveTuning tuning);
    public void PrepareTerrainDescents();
}
```

The two-argument `BuildProfile` builds a ground profile and equals the overload with `GroundProfileOptions.Default`.
Both overloads, `GroundNavigationBake.Create` and every `GroundNavigationBake.Load` expectation normalize the
controller and water selection before other profile work or stream reads. Malformed Contact selections throw
`ArgumentException`. Contact aquatic profiles throw `NavigationProfileCapabilityException` with `ContactAquaticUnsupported` and `IssueUrl` naming #1389. Contact ground profiles
require an ordinary-constructed context and an unchanged leased capture basis. Phase 5b ground navigation is
released in 20.39.0. Contact aquatic navigation, footprint-only seeds and public explicit bake profiles
are deferred to [#1389](https://github.com/APKiwiOrg/KhaozEngine/issues/1389). Legacy v1 bytes remain unchanged.

Capture records a lease's geometry generation and origin when physics supports `IPhysicsQueryLeaseSource`, then
checks that basis after classification and sampling. The leases do not span sampling or caller delegates.
With `SampleWater`, a contact water field requires a supplied medium delegate and capture samples that delegate.

`AgentRadius` and `AgentHeight` are the baked radius and full capsule height. Before directly using `Planner` or
`AllowsSegment`, call `Validate(binding)` with the runtime `EffectiveMovementBinding`. `MoveToRange` calls it
against the context's resolved binding before planning and prediction. `Validate(tuning)` is a convenience door
that resolves Legacy or OrdinaryContact from tuning, but cannot detect a public explicit binding. PublicExplicit
throws `NavigationProfileCapabilityException` with `PublicExplicitProfileUnsupported` and `IssueUrl` naming #1389. A different binding kind or retained input throws `NavigationProfileException`.
Legacy graphs compare radius, half-height, slope and step, plus swim fractions for aquatic graphs. Contact graphs
compare every retained tuning field, controller, foot fraction, placement offset and effective water policy.
`WalkSpeed`, `RunSpeed` and `AirMomentum` may differ only for zero-allowance profiles, whose supported proofs normalize them. Positive `MaxDropMetres` validates their actual values. Numeric runtime comparisons
use value equality, so +0 and -0 are compatible. File identity and load comparisons remain bitwise.

Legacy directed proofs use unit walk and run pace, dry medium, grounded state, no jump, no airborne momentum and
no movement commitment. Contact proofs use a separate unit-pace binding over the ordinary source environment,
including its water policy, while preserving the context's runtime binding.
Every Contact proof, Drop proof and terrain Drop proof answers its water boundary questions with the full coverage
solve, never with the producer's capture certificate (`IMovementWaterBoundaryReachProof`), because a refusal there
rejects a link or a Drop or refuses the whole bake. The serial build source and every parallel worker source take
that scope, and each proof constructor refuses a source without it, so no bake path can reach the certificate.
Bakes keep their links, refusals and exceptions bit for bit, while runtime movement and runtime Drop following may
continue past a proof the bake refused.
The initial hold is slice one of the bounded probe. The default is `1 / 30` seconds and at most 64 core calls.
Arrival uses a 1 mm proof tolerance.

On a smooth physics slope, a Legacy capsule's bottom sphere touches the surface away from the column's down ray.
The feet rest above that ray's height by `r (1 / cos slope - 1)`. A dry Legacy proof can use this resting height when
the endpoint ray and the actual capsule support identify the same walkable static surface and plane. Arrival still
requires horizontal position within 1 mm of the endpoint, grounded state and an eligible footprint. The shared
Legacy movement core clears verified planes vertically so both bake steps and runtime `MoveToRange` can approach
their endpoints without a downhill shove cancelling short commands. Rebake saved Legacy profiles to pick up the
corrected edges. [#1265](https://github.com/APKiwiOrg/KhaozEngine/issues/1265)

Contact profiles keep raw axis surfaces as layer, area and candidate-link identity. Each surface gets a certified
resting anchor within its own band, from raw feet minus `GroundedEpsilon` through raw feet plus `StepHeight`,
below the next raw surface and inside captured headroom. Both raw and resting footprints must pass the area policy.
Contact footprint checks keep captured surface reach and area restrictions, while placement and swept-shell proofs
decide physical clearance. Headroom above a neighbouring captured floor beneath a low tread does not describe the
body's clearance on that tread. The candidate's own captured headroom and raw surface ownership band still apply.
Legacy footprints retain their captured headroom checks.
The placement admission predicate requires an `Advanced`, grounded result with footing within the shared 3D 1 mm
sphere. Its displacement guards are pinned by pure predicate tests. A Hold must stay within that sphere, and every
directed edge and Stair proof must return grounded `Advanced` outcomes through the same wet binding. DryOnly omits
wet nodes. WadeOnly and SurfaceSwimmer omit swim-deep ground nodes. Unknown water refuses placement, while a
non-Known anchor query or changed lease basis throws before a graph is published.

Admitted anchor feet Y is stored in `NavGrid.RestingHeightAt`. Raw `SurfaceHeightAt` still determines layers,
headroom, area membership and candidate Stair topology. Planners, region goals, layer lookup, movement endpoints
and route straightening use resting heights, with surface fallback for legacy grids.

The profile filters the whole circular footprint against captured columns and their area tags. A centre point
or bounding square is not enough. It uses raw radius-zero grid checks because the capsule was already checked
by the physical hold and directed core proof, so the radius is not eroded twice. The grounded bake allocates
within `MaxLayerCells` and produces Stair seams. Contact profiles with positive `MaxDropMetres` additionally prove one-way Drop links. It never generates Hop links. Candidate links in
`WholeSpace.Links` are separate from the accepted links retained by the guarded planner. `Planner` and
`AllowsSegment` use the accepted graph and exact profile radius, and routes keep unsmoothed cell-centre
waypoints. `MoveToRange` straightens them under `RouteApproachOptions.StraightenRoutes`.

`FindStands` lists every place where the body may stand in the square around a point and in the point's own cell. A
half extent of zero asks for the levels of that cell alone. The places are feet positions, sorted by row, column and
height, and a view from `ExcludingAreas` leaves out the ones its areas close. The list is cleared first, and a list
that is kept allocates nothing once it is large enough. `GroundMapCoverage` says whether the whole map in that
square is loaded. Every profile that a game can make answers `Whole` today, and a game treats `Partial` as "ask again later".

`WholeSpace` is the baked topology for tools and tests. Every profile returns it today. The type allows null for a
profile that does not hold a whole map, so a game asks `FindStands` instead. `NavWaypoint.Layer` names a level of the
route's own map. Compare it with other waypoints of that route and do not index `WholeSpace` with it.

#### A profile over loaded blocks

Inside the engine a `GroundNavigation` can also stand on a [path world](../native/README.md#path-worlds), whose blocks
a loader adds, replaces and removes from its own thread while movers walk. No public type makes one yet, and any profile
can stand on one. While every block that a mover asks about is loaded, `MoveToRange` and `GroundPursuit` walk as on the
whole map, bit for bit, with two exceptions. A sliced plan can be
ready on another call, because its work units differ. And where a deck lies so near above the floor that nothing
beside the middle of a column tells the level, a mover with `CarryThroughStraightRuns` steps onto each middle, and a
pursuit lets `AllowsSegment` decide. Under a deck 0.42 m over the floor the walks of a 0.4 m body took at most a tenth
longer with feet up to 25 mm off the height at rest and half as long again at 50 mm. Its pursuits came one tick later.
From about half the body's height on nothing may tell the level on a waypoint either, and the mover gives up there as
described below.

- `Space` and `WholeSpace` are null, and no copy of the map is kept in C#. `NavWaypoint.Layer` counts the changes of
  level along the route. Callers that already require a whole bake read its graph's space.
- A mover holds the blocks under its route and asks before each step whether they are still the ones it planned on. If
  not, it plans again in the same tick, without its cooldown and without counting a stall. A square is one file, so an
  edit in a square that the route never touches leaves the route alone. The mover keeps its route on arrival. A change
  that finds too many old blocks held asks every held route whether it is still current, so an idle, arrived or
  discarded mover holds no change up.
- An answer about a route only counts on a map that still has the blocks of the route. The path world counts its changes
  before and after each one, so a mover reads the count around its question. If a change ran or came in between, it asks
  once more and then takes the answer as unknown: it steers on, keeps its waypoint and decides on the next tick. A body
  that already stands on that waypoint has no direction until the change ends, and such a tick does not count for a
  stall. A mover that something else holds counts as always. Nobody waits for the loader. The changes themselves run one
  after the other.
- A mover that needs a block which is not loaded waits for it with `WaitingForPath`, which is no stall, and the loader
  gets a list of the blocks that movers wait for, each once. While it waits it still follows its target and its own
  body. Changes to a waiting goal can start a new request after the normal replan cooldown. Ground beside a goal is not
  waited for, only a column whose centre lies in the square of the goal. A mover made to go on without missing blocks
  takes them for closed ground and walks as far as the loaded map allows.
- The list can name a block that is loaded. Its file then does not fit that of a loaded neighbour, and the loader has to
  bring the current file of its square again. A loader that skips loaded blocks lets the body wait for good. An edit in
  one block can change the files of the squares around it as well, and all of them have to be replaced.
- A walk that comes no nearer to anything ends within its time. Over pieces that holds with every option.
- A mover that stands before its waypoint for three seconds drops its route and plans once more from where it stands.
  When it stands for three more seconds at the same place, it latches `Blocked` with the ends that `Stall` has, without
  any option. Time passes only while the body does not come nearer, from one tick to the next and in the plane, or by
  less than a hundredth of its own step, as while it slides along a wall. So one that was pushed back loses none on its
  way, and one that paces back and forth ends later than one that stands. A very slow body that slides along a wall which
  the map does not know can end there, although it would have come around it. The time starts again when the body is a
  centimetre nearer than the best distance that counted last, and when it passes a waypoint at least a centimetre from
  where the time began. A change elsewhere on the map does not do that. A new plan only measures the distance anew.
  When it begins with another waypoint, as it can each time while the target circles, the time goes on, unless the body
  is more than three quarters of a cell from where the time began.
- The second time only ends the walk within three quarters of a cell of the place of the new plan, or where the map said
  no or unsure to the level at both times. Anywhere else it is a first time again. The first time only counts if the
  body is still that near to where its time began, give or take its own step, or if the map refused the level. So a walk
  only ends for a body that stood at one place for six seconds in all, not counting the time in which it came nearer. Time
  in which something slowly carried it off counts as well, once it is back near that place. A body that is pushed back and
  forth over more than that distance, or over a waypoint, can go on for ever, at the cost of a new plan now and then.
- The mover also forgets the first time once it passes a waypoint, or when it comes a centimetre nearer than it ever was
  to this waypoint three seconds after the new plan. That distance a new plan does not start anew, only another waypoint
  does. So one that something lets a little farther now and then, always to the same place, ends too. A body that
  something moved more than three quarters of a cell away from its own step begins anew with everything.
- This time passes only while the body could move, refused steps included. `Suspended`, `WaitingForPath`, a drop, a
  zero travel bound, a missing block and a change that keeps back the answer about the level cost none. Neither does a
  step that the map refuses while it changes, but one that the live ground refuses always does. A stricter `Stall`
  still ends the walk earlier. On a whole map nothing but `Stall` ends a stuck walk, and a way [back from an
  edge](#back-from-an-edge) has its own limit on both kinds of map.
- The path world counts the waypoints that movers do not get past, in a shipped build too: where the map did not say yes
  to the level for 30 ticks without such a gain, and where a mover gave up. A stricter `Stall` that ends the
  walk on that very tick does not keep it from being counted. Each mover reports a waypoint once, and a later yes takes
  nothing back. The world keeps the last one with its stand and the last answer.
- A goal that is a function of the caller is asked again when a block of its square is replaced before the route is
  found, also when the search has not come there yet. An answer that found no way stays, although a block that was
  missing in the square came in the meantime, or one under the start was replaced before the search read it. The mover
  plans again after its cooldown.
- `GroundPursuit` plans within its call. It ends with `NoPath` and `GroundPursuitDetail.MapNotLoaded` where a block is
  missing, and with `GroundPursuitDetail.MapChanged` when the map changed around each of its tries. After `MapChanged`
  a game asks again on the next tick.
- A waiting request of a planning pool keeps its workspace only while nobody else needs one. Then it gives it up and
  rejoins at the tail when the world changes. Pool disposal cancels these requests too. Ticking a mover that needs the
  disposed map fails the same way as a native whole-map query after its map has been released.
- A question that needs more blocks than its limit ends without a route, and the mover tries again after its cooldown.
- A body that drops over an edge takes a hold of its own on the blocks of both ends right before its run, in one step
  with a last look at its route. Until then a change makes the mover plan again or wait with `WaitingForPath`, and one
  that only stands at the edge holds nothing. From then on the map may change as it likes: the run and the fall go as
  the preview proved them or are given up, and the held blocks tell the landing. The hold begins with the run and not
  when the body leaves the ground, because from the first step of the run on the body could only go back. It ends on
  the landing, with `Reset`, with another route, with the path world and when the body swims. When the path world ends
  while the drop decides about a step, the body does not leave the ground, and one in the air falls without steering.
  On the ground it also ends with every tick that does not go on in the run: the body stalls, jumps or commits to
  another movement, the water gives no answer, or the tick throws. When that leaves the body as it was, the run takes a
  new hold and goes on while the route is still current. Otherwise it is given up, and the mover plans from where the
  body stands, near the edge with the way [back from it](#back-from-an-edge) first. A goal that moves during the run
  brings a new route. When that one leads over the same edge first, the run goes on with a hold on the blocks of the
  new route. Until the answer is there the body stands and holds nothing. The loader waits for what falling bodies hold
  once their old blocks fill the budget. So a host that stops ticking a mover on its way down calls `Reset` or lets go
  of the mover.
- A drop down a slope goes the same way. The [record](../native/README.md#path-world-pieces) of it in the file of its
  source has the faces under its way. The mover reads it once, when it stands before the drop, in one step with a look
  at its route, and keeps its own copy until it has landed or plans anew. From then on it compares the live shapes with
  that copy. When the shapes changed and the map did not hear of it, the mover says `Blocked` with
  `ContactDropRuntimeRefusal.ShapesChanged`, as on a whole map, even where every column stayed as it was.
- `AllowsSegment` answers false where a block is missing. `FindStands` lists the places on the loaded blocks and
  answers `Partial` when the square reaches a missing one, or when the map changed while it read the blocks one by one.

`AllowsSegment` is a pure endpoint and segment guard. It rejects unknown, padded, off-grid and incompatible
height endpoints, checks every footprint cell and directed crossed edge, and only admits an accepted cross-layer
Stair link. It checks a complete segment Y interval conservatively, so a direct sloped shortcut can be refused
even when a sequence of baked edges is eligible. Live collision, support and the final movement result still
come from the shared movement core.

Legacy profile building allocates no garbage per proof. Penetration queries reuse the reader interval's overlap
scratch, the footprint predicate and the dry probe context are built once per profile, and the movement core reuses
its step and slide capsules per thread. Engine tests in the allocation-sensitive collections gate these targets:

| Measured unit | Before | Measured | Target |
| --- | ---: | ---: | ---: |
| Warmed `ComputePenetration`, world and query view | 72 B per call | 0 B | 0 B |
| Warmed medium-bearing `TryEdge` with a footprint predicate | 6,848 B per call | 0 B | 0 B |
| `BuildProfile`, 16 m by 16 m flat world at 0.25 m, 4,096 columns | 58,774 B per column | 80 B per column | at most 1 KiB per column |

The remaining profile bytes are the result grids. A 48 m by 48 m flat world at 0.25 m (36,864 columns) allocated
98.6 B per column in one dev Mac observation. These are allocation measurements.

#### Movers that take turns to plan

The movers of a server can share one pool of 16 searches over every profile of its path worlds. One edit ends the routes
of every mover beside it, and without turns all of them would search in the same tick. No public type makes such a pool
yet.

- **Who starts.** At most 16 searches start in a tick, each on one of 16 places. Every fourth start goes to the far
  mover that waits longest, the others to the near one that waits longest. An empty row leaves its start to the other
  row. The host says before the tick which movers are far, all others are near.
- **How long it takes** until the last one starts, when all ask at once:

  | Movers | Way | The other row is empty | The other row never gets empty |
  | --- | --- | ---: | ---: |
  | 200 near | 5 m | 12 ticks | 17 ticks |
  | 200 far | 5 m | 12 ticks | 50 ticks |
  | 200 near | 30 m | 61 ticks | 81 ticks |
  | 5,000 near | 5 m | 312 ticks | 417 ticks |
  | 5,000 far | 5 m | 312 ticks | 1,250 ticks |

  These are counted for straight ways in cells of a quarter metre, and the other row asks for ways of the same length.
- **When the last one has its route** after an edit, over 30 m. The first one has it in the first tick. The way round a
  wall costs twice the work and was counted with `MaxExpandedNodes` at 65,536. At the default of 4,096 every search ends
  before it finds the way round, with a `Partial` route.

  | Movers | Straight | Round a wall, 65,536 cells | Round a wall, 4,096 cells, all partial |
  | --- | ---: | ---: | ---: |
  | 20 | tick 8 | tick 13 | tick 6 |
  | 50 | tick 16 | tick 30 | tick 13 |
  | 200 | tick 64 | tick 112 | tick 51 |

- **The routes are the same** as without the pool, and so is their status. The pool takes the `PathQueryBudget` of
  each mover as it is, and refuses one beyond its own. A search that ends at the default limit of 4,096 cells before the
  way round a wall is found gives the same `Partial` route with turns.
- **The limit counts work, not time.** All searches of a tick together spend at most 2,400,000 units. A unit is a step
  of the search and never a moment of the clock. So every server finds the same routes on the same ticks, and a slower
  one takes longer over the same units. This is a whole tick of 200 movers on hosted machines, in milliseconds as the
  ticks came, when all of them ask at once over 30 m with at most 65,536 cells each. Less than 0.5 ms of each median is
  not planning.

  | Machine | Straight, median | Straight, longest | Round a wall, median | Round a wall, longest |
  | --- | ---: | ---: | ---: | ---: |
  | Linux, Xeon 6975P-C | 4.1 | 7.2 | 5.6 | 7.3 |
  | Linux, EPYC 9V45 | 3.9 | 5.1 | 5.4 | 8.3 |
  | Linux, EPYC 9V74 | 4.8 | 6.5 | 6.4 | 14.6 |
  | Windows, EPYC 7763, the worst of three | 7.4 | 15.1 | 10.3 | 41.1 |

  Each machine did 30 rounds after one that warms up, on ground that is a function without shapes. With the contact
  controller on shapes the walking of 200 bodies alone takes 34 to 65 ms there. The limit is provisional until it is
  measured on a [real server](https://github.com/APKiwiOrg/KhaozEngine/issues/2644).
- **A mover that plans alone** has the whole limit. In cells of a quarter metre a straight way of up to 58 m is there in
  the tick in which the mover asks. A longer one goes on in the next tick.
- **What comes on top.** The limit holds for the movers that share the pool and for nothing else.
  - A mover without that pool plans at once and in full. That is how a player's order is planned, so it never waits. On
    a client this is the client's own tick.
  - A server that plans for its players pays for each order beside the limit. Over 30 m one order takes 1 ms straight
    and 3 ms round a wall on the Linux machines above, and 2 and 6 ms on the older Windows one. With 20 orders round a
    wall in every tick the whole tick of 200 movers took 53 to 109 ms in the median. The engine holds no order back, so
    such a host has to bound how many it plans in a tick.
  - `GroundPursuit` plans within its call, on admission and when it plans anew on its way.
    `GroundPursuitSettings.MaximumPathLength` refuses a route that is too long only after it was found, so it does not
    bound the search. `PathQueryBudget.MaxExpandedNodes` and the distance to the target do. The host bounds how many
    pursuits it admits in one tick.
  - A follower of a point has no requests. It searches within its tick.
- **While a mover waits** it does what it does during its cooldown. It walks on along its old route, and each step is
  checked as ever. It stands with `WaitingForPath` when it has no current route, at the end of its route and before a
  drop. After an answer that nothing leads to the goal it goes on to say `Unreachable`, and so does one whose way [back
  from an edge](#back-from-an-edge) leads nowhere. `PlanningPending` is true in all of these cases. Once its own search
  runs it stands until the route is there, as in any pool.
- **After an edit** every mover whose route crosses a replaced block stands until its turn, also when the edit changed
  nothing under its way.
- **Waiting is no stall.** Neither the three seconds of a walk over loaded blocks nor the `Stall` window of the caller
  count while a mover waits for its turn. So one that is really stuck hears `Blocked` later.
  - With a goal that stands still it waits once, for as long as the tables above say. Among 200 near movers over 5 m
    that is at most 12 ticks while the far row is empty and 17 otherwise. Among 5,000 far ones beside a near row that
    never gets empty it is 1,250.
  - With a goal that moves it can wait several times, about once for each cooldown that fits into the window. It always
    ends while the host calls `BeginTick`.
  - On a host that never calls `BeginTick` nobody gets a turn, and the wait has no end. Only `AskedAgain`, the count of
    movers that asked twice in one tick, shows it.
- **The question is put when the search begins**, from where the body is then to where the goal is then.
- **Who waits longest** goes by a number that the mover draws when it first asks. It keeps it when its goal moves, when
  its rank changes, and when it plans anew by itself, as after a push to an edge or a refused straight step. `Reset`,
  another shape or range of the target, arrival and a goal that its route leads to after all give it up. A search uses
  it up. One that an edit broke starts again with the same number, for three tries in all.
- **The host ticks every mover that wants a route on every tick.** One that does not ask in a tick loses its number or
  its search. So nobody has to sign off a mover that sleeps or was thrown away, and one that is `Suspended` asks anew.
- **The order of the calls decides** who asked first, so the host keeps to one order. It gives the pool the number of
  its tick before the movers. One that steps its movers on several threads lets them plan in one pass before or after
  that, because calls that overlap are refused with `InvalidOperationException`. A tick number that comes twice changes
  nothing. The pool counts those, and the movers that asked twice in one tick. Both counts stay at zero on a healthy
  server.
- **A mover that lacks a block** gives its place back and starts again when that block is there, or after a change that
  replaced loaded blocks, because such an edit can have opened another way. It hears of every edit in the world, tries
  once, and waits again with a new number if it still lacks the block. A load of another block, a removal and a refused
  change wake nobody.
- **The loader says with every change what it does.** `NavBlockChange.Replaces` means that at least one of the blocks
  was loaded before, and `LoadsOrRemoves` that none was. An edit has to replace its blocks in one change. A block that
  is taken away first and loaded anew afterwards counts as a load, and a mover that lacks another block does not hear of
  the way that it opened.
- **A disposed pool** ends the searches that run. A mover that waits for its turn hears of it on its next tick, which
  throws `ObjectDisposedException`.

### Unpowered Contact Drop routes

Set finite nonnegative `GroundProfileOptions.MaxDropMetres` or `NavBakeProfile.MaxDropMetres` per body profile.
Zero preserves existing topology and identity. Positive allowance requires an OrdinaryContact ground profile,
independently of manual falls and fall damage. The sharp candidate horizon is `1 + ceil(2 * radius / cellSize)`. Opted-in terrain routes use their authenticated
geometry-derived band and bounded fringe instead.
Only the nearest eligible lower admitted surface is considered in a direction without a supported ordinary exit.
Both usable walk/run modes must prove an unpowered fall, supported target arrival and post-landing Hold within
the existing total edge duration. Full tuning includes actual pace and momentum. First landing, unwalkable contact
and any selected swimming mode are retained even when a tick ends dry and grounded. Supported wading is allowed.

Each fall certifies known eligible columns across the projected capsule corridor and composes that certificate with
the original play-area boundary. Air feet can stand above lower support only during the named transition. Ordinary
`AllowsSegment` remains supported-only. A forbidden surface, insufficient clearance, missing column or unsupported
landing cannot borrow permission from a lower allowed surface. Unknown evidence refuses the bake, not one edge.
Unavailable Drop pacing or step evidence throws `ContactDropProofException`, an `InvalidOperationException`
with a stable `Reason` and the corresponding `Availability` or `Outcome`. Exception wording is developer prose.

`MoveToRange` aligns on real support at the physical source, then previews the actual body, momentum, SpeedScale,
run mode, timestep and current Contact environment before departure. The slice bound is the floor of baked duration
divided by dt and includes both Holds. Preview never publishes movement or arrival. Changed actual motion, controls
or read identity cannot reuse that preview. Flight suspends on a mismatch and replans once supported. A known obstruction is Blocked.
Unavailable evidence suspends or follows the existing environment error contract. The active fall requests Dropping
input through both built-in host adapters and is excluded from airborne ground-stall accounting. Completion requires
the supplied body's actual supported non-swimming target cell/layer and shared 3D arrival sphere, then a supported
Hold. Unexpected actual support replans there. Reset cancels route ownership while gravity and collision continue.
Commitments, buffered jumps and unrelated airborne bodies stay Suspended. No jump or direct fallback is introduced.
Player hosts pass the tick's `PlayerPathInput` to `Tick` and use its `Command` for actual movement. The preview and
continuation check execute that exact camera-relative command, including its fractional axis and rounding. The
overload without this input retains NPC world-space execution. Body, run mode, timestep and environment checks
remain exact. Camera yaw may change between ticks when the same input value is used for preview and submission.
The follower cooldown advances once per active Drop tick, including suspended flight and supported completion.
After acknowledgement the latest goal can replan in that landing tick before the old route's next transition.
A target that moves past retarget tolerance refreshes at the Drop source and throughout supported alignment, rooted
holds and the supported launch prefix, even inside the cooldown. With fixed-quota planning the question would stop the
body, so there it waits until the route does not lead to the goal any more, by the three conditions below. Current range
membership cancels preparation without acknowledging an untraversed Drop. Refresh uses the follower's single query site
and retains the fresh result's ordinary cooldown. A replacement without that Drop releases its preparation. A body that
already runs for an edge goes on with its run when the same Drop comes first on the new route. Otherwise a goal that
moves all the time would call it back from every run. While the question about the new goal is open the body stands
still, and when the answer leads over the same edge the run is proved anew from where it stands.

Directly before the command from which nobody can turn back, off an edge or onto a slope that a body only comes down, the
mover checks in every planning mode that the route leads to the goal as it is now. One of these is enough:

- The goal lies within the retarget tolerances of the one that the route was found for.
- The route is complete and its end lies in the region of the goal.
- One straight walk on the map leads from the end of the route as far as the goal has moved. The route is then as good an
  answer as it was for the old goal, also where it ends short of it. A block that is missing there counts as no.

Otherwise the body stands still and asks for a new plan. So nobody leaves for a goal that is no longer its own, also
when the goal moved while the answer was on its way, and a target that walks on below the edge costs no plan. A target
that goes back up is asked about at once, where the body can still turn round. A body whose route ends short of its goal
at a wall can wait at the edge while the target walks towards that wall, until the target stops or turns.

The first command that enters certified descent commits the transition, including steep sliding. Its source and landing
remain fixed through the supported lower fringe until terminal Hold. Refresh still requires ordinary raw admission at
the actual supported pose or a way [back from an edge](#back-from-an-edge). A prefix with neither can return Unreachable
and cancel preparation. It never borrows the old source node as a substitute query origin.
See [Contact Drop links](../docs/design/CONTACT-DROP-LINKS.md) for costs, follower acknowledgement and storage reasons.

### Parallel contact bake

```csharp
public sealed record NavBakeExecution(int MaxDegreeOfParallelism)
{
    public bool UseStableLegacyReadScope { get; init; } // default false
    public bool UseStableContactHoldReuse { get; init; } // default false
}
```

`NavBakeExecution` scheduling shipped in 20.40.0. `UseStableLegacyReadScope` shipped in 21.1.0.
A null execution or a degree of 1 runs the serial build, and the existing `BuildProfile` and `Create` forms forward
a null execution. Execution options are not part of `PhysicsNavBakeOptions` or the bake identity. Every degree
produces the same graphs, resting heights and file bytes.

Above degree 1 an ordinary contact profile proves admissions, edges, Stair links and enabled Drop links on up to
`MaxDegreeOfParallelism` worker threads. Each phase splits its rows into `min(rows, workers * 4)` contiguous bands,
workers claim bands in ascending order, and the build never starts more workers than bands. Layering stays serial.
Legacy profiles always build serially, including in an all-legacy bake above degree 1.

### Contact source proof reuse

Contact bakes discover `IPhysicsSupportFootprintReuseSource` on their exact selected query receiver.
One accepted raw source's same-layer outgoing direction loop opens a session lazily through its
first already-required movement lease. No extra lease or producer pin opens it. The immutable domain
retains capture column, original surface ordinal and raw height bits separately from the derived layer,
so equal resting anchors never merge raw identities. No mutable session crosses sources, profiles,
worker bands or phase threads. Admission and Stair proofs retain their original paths.

Only exact completed physics geometry is reused. Every Find still performs its analytic sampling,
selection, binding, medium, footprint and shell checks with fresh interval evidence. The optional
backend session is bounded to 512 keys and 2 MiB and declines safely when unsupported or saturated.
A source's initial Hold can be shared separately under the stable-provider assertion below.

```csharp
var execution = new NavBakeExecution(1) { UseStableContactHoldReuse = true };
GroundNavigationBake bake = GroundNavigationBake.Create(capture, sources, profiles, execution);
```

`UseStableContactHoldReuse` defaults false. True asserts that analytic ground/normal, medium, water,
registration, boundary and area providers answer deterministically from inputs, independent of call
order, and stay fixed through capture and build. They need not be constant fields. Degree greater
than one already has this obligation plus concurrent-read safety, so it already permits Hold reuse.
Null execution and degree 1 without the assertion preserve every historical Hold callback, including
stateful callbacks. Exact footprint reuse still runs those callbacks. Legacy profiles ignore the flag.

The first eligible direction executes a real successful initial Hold. Later eligible directions can
copy only its complete numeric state, outcome, frame and feet, after current-basis authentication and
all per-edge prechecks. Logical slice zero stays consumed. No selection, lease, binding, support or
continuity handle escapes. Travel, arrival and directional verdicts are recomputed. Rejected Holds,
admission and Stair Holds are never shared. Reference evaluation bypasses both reuse layers without
seeding them. The execution choices do not enter bake identity or change KENB bytes. See the
[verification record](../docs/verification/2026-10-19-bake-proof-reuse.md) for counter reductions,
full-file comparisons and provider/failure controls.

### Stable legacy read scope

`UseStableLegacyReadScope = true` opts each synchronous legacy profile into one thread-affine physics read lease
covering its holds, directed edges and Stair proofs. `BuildProfile` and `GroundNavigationBake.Create` accept it
through their existing execution argument. It leaves every proof, budget, origin check, graph ordering and bake byte
unchanged, and is excluded from bake identity. Ordinary contact profiles ignore this property and keep their existing
scheduling and lease behavior. The default false preserves the existing legacy path, including mutable callbacks
and builds inside a caller's explicit lease.

Opting in asserts that all providers used by the build are deterministic, stable and read-only for its duration.
This includes ground height and normal, bounds, medium, water and area data. Callbacks must neither mutate physics
nor acquire an incompatible explicit nested lease, nor synchronously wait for another thread to mutate the owner.
An opted-in build under an existing explicit lease is refused by the backend's non-nesting contract. That refusal
leaves the caller's lease live. Mutating a leased owner from a callback is refused, and the build releases its own
scope on success and on any failure.

After existing degree and profile argument checks, the complete physics source and any selected movement query view
must themselves declare `IPhysicsQueryLeaseSource`. A wrapper does not inherit its backend's capability. Otherwise
the opted-in legacy profile throws `NavigationReadCapabilityException` with `LegacyQueryLeaseRequired` before providers or proofs execute. The selected view
must still name that exact owner and origin, and its live lease must match the captured geometry generation and
origin. A live identity or captured-basis change throws `NavigationBuildException`. Disposed and wrong-thread lease
refusals propagate. No second lease is acquired to validate the basis within the scope.

```csharp
var execution = new NavBakeExecution(1) { UseStableLegacyReadScope = true };
GroundNavigationBake bake = GroundNavigationBake.Create(capture, sources, profiles, execution);
```

### Navigation profile refusals

`NavigationProfileException` derives from `ArgumentException`, retaining `ParamName`.
`NavigationProfileCapabilityException` derives from `NotSupportedException`. Both carry
`NavigationProfileRefusal` as non-nullable `Reason`. Identifiers are nullable when the selected reason does
not use them. `ProfileName` is null for an unnamed `BuildProfile` and names a supplied profile where known.

| `NavigationProfileRefusal` | Refused rule | Identifiers |
| --- | --- | --- |
| `ContactAquaticUnsupported` | Contact aquatic navigation is deferred | `IssueUrl` (the #1389 URL), `ProfileName` |
| `DropProfileUnsupported` | Drop requires non-aquatic OrdinaryContact | `ProfileName`, `ActualKind`, `Aquatic` |
| `PublicExplicitProfileUnsupported` | Public explicit navigation is deferred | `IssueUrl` (the #1389 URL), `ActualKind` |
| `BindingKindMismatch` | Runtime binding kind differs from the baked kind | `ExpectedKind`, `ActualKind` |
| `CaptureSlopeMismatch` | Profile slope differs from the capture | `ProfileName`, `ExpectedSlope`, `ActualSlope` |
| `CaptureWaterNotSampled` | Aquatic profile lacks captured water | `ProfileName` |
| `GeometryMismatch` | Legacy capsule or step geometry differs | `FieldName`, `ExpectedNumber`, `ActualNumber` |
| `SwimFractionsMismatch` | Legacy aquatic fractions differ | `FieldName`, `ExpectedNumber`, `ActualNumber` |
| `SwimFractionsUnordered` | Aquatic fractions are not ordered exit, submersion, enter | `ExitFraction`, `SubmersionFraction`, `EnterFraction` |
| `TerrainDropPermissionRequired` | Terrain descents have no positive Drop permission | `AllowTerrainDescents`, `MaxDropMetres` |
| `TuningFieldMismatch` | A retained Contact field differs | `FieldName`, `ExpectedBits`, `ActualBits` |

Geometry and swim mismatch identifiers select the first differing field in the documented comparison order.
Contact tuning identifiers come directly from the identity producer. `ExpectedBits` denotes the baked value
and `ActualBits` the runtime value, represented as float bits or the enum or Boolean integer value.
The existing identity difference text remains its prose projection, and runtime signed zeros remain compatible.

### Navigation capture and read refusals

`NavigationBuildException` derives from `InvalidOperationException`. `NavigationReadCapabilityException`
derives from `NotSupportedException`. Each carries a non-nullable `Reason`. Messages remain developer prose.
The capture and read identifiers are nullable when the selected reason does not use them.

| `NavigationBuildRefusal` | Refused rule | Identifiers |
| --- | --- | --- |
| `CaptureGeometryChanged` | Geometry changed since capture | `ExpectedGeneration`, `ActualGeneration` |
| `CaptureLeaseRequired` | Contact capture lacks query leases | `RequiredCapability` |
| `CaptureOriginChanged` | Origin changed since capture | `ExpectedOrigin`, `ActualOrigin` |
| `ColumnSurfaceCapExceeded` | Column exceeds its configured inclusive cap | `AbsoluteX`, `AbsoluteZ`, `MaximumCount`, `ActualCount` |
| `EnvelopeOutsideServedScope` | Required contact envelope exceeds the ordinary scope | `Minimum`, `Maximum` in the physics frame |
| `MovementLeaseFrameMismatch` | Lease frame differs from the proof | `CellX`, `CellZ`, `ExpectedFrame`, `ActualFrame` |
| `MovementLeaseGenerationMismatch` | Lease geometry differs from the capture | `CellX`, `CellZ`, `ExpectedGeneration`, `ActualGeneration` |
| `MovementLeaseIdentityChanged` | Lease identity differs from the first proof lease | `CellX`, `CellZ`, `ExpectedLease`, `ActualLease` |
| `MovementLeaseOriginMismatch` | Lease origin differs from the capture | `CellX`, `CellZ`, `ExpectedOrigin`, `ActualOrigin` |
| `MovementLeaseSourceMismatch` | Lease belongs to another capture source | `CellX`, `CellZ` |
| `MovementLeaseUnavailable` | Acquisition cannot supply known evidence | `CellX`, `CellZ`, `Availability` |
| `ProofFrameChanged` | Context frame differs from the proof | `CellX`, `CellZ`, `ExpectedFrame`, `ActualFrame` |
| `RegistrationGenerationChanged` | Registration changed since snapshot | `ExpectedGeneration`, `ActualGeneration` |
| `RestingAnchorUnavailable` | Anchor query cannot supply known evidence | `CellX`, `CellZ`, `Availability` |
| `SnapshotBasisOriginChanged` | Snapshot frame origin differs bitwise from the capture | `ExpectedOrigin`, `ActualOrigin` |
| `SnapshotContextFrameChanged` | Context frame differs bitwise from the snapshot | `ExpectedFrame`, `ActualFrame` |
| `SnapshotLeaseFrameChanged` | Worker lease frame differs bitwise from the snapshot | `ExpectedFrame`, `ActualFrame` |
| `SnapshotLeaseGenerationChanged` | Worker lease geometry differs from the snapshot | `ExpectedGeneration`, `ActualGeneration` |
| `SnapshotLeaseSourceChanged` | Worker lease belongs to another snapshot source | `SourceRole` (`ReadLease`) |
| `SnapshotViewOriginChanged` | Query view origin differs bitwise from the snapshot | `ExpectedOrigin`, `ActualOrigin` |
| `SnapshotViewSourceChanged` | Query view belongs to another snapshot source | `SourceRole` (`MovementQueryView`) |
| `SupportEnvelopeUnbounded` | Support footprint has no finite outward bounds | `FootRadius` and `SupportReach` in metres, `SupportSlope` in radians |
| `WaterExtentChanged` | Water extent differs bitwise from the snapshot | `ExpectedExtent`, `ActualExtent` |
| `WaterGenerationChanged` | Water generation changed since snapshot | `ExpectedGeneration`, `ActualGeneration` |
| `WaterIdentityChanged` | Water semantic identity changed since snapshot | `ExpectedIdentity`, `ActualIdentity` |
| `LegacyLeaseGenerationChanged` | Stable lease generation changed | `ExpectedGeneration`, `ActualGeneration` |
| `LegacyLeaseOriginChanged` | Stable lease origin changed | `ExpectedOrigin`, `ActualOrigin` |
| `LegacyLeaseSourceChanged` | Stable lease belongs to another owner | `SourceRole` (`ReadLease`) |
| `LegacyViewOriginChanged` | Selected view origin changed | `ExpectedOrigin`, `ActualOrigin` |
| `LegacyViewSourceChanged` | Selected view belongs to another owner | `SourceRole` (`MovementQueryView`) |
| `LegacyWorldOriginChanged` | Complete physics origin changed during a stable read | `ExpectedOrigin`, `ActualOrigin` |
| `PhysicsOriginNonfinite` | Physics origin has a nonfinite coordinate | `ActualOrigin` |
| `RuntimeStaticsPresent` | Authored navigation has live runtime statics | `SourceRole` (`MovementRegistration`) |
| `SurfaceHeadroomNaN` | Surface headroom is NaN | `ColumnX`, `ColumnZ`, `SurfaceIndex`, `ActualHeadroom` |
| `SurfaceHeadroomNegative` | Surface headroom is below zero | `ColumnX`, `ColumnZ`, `SurfaceIndex`, `ActualHeadroom` |
| `SurfaceHeightNonfinite` | Absolute surface height is nonfinite | `ColumnX`, `ColumnZ`, `SurfaceIndex`, `ActualHeight` |
| `SurfaceHeightNotAscending` | Absolute surface height does not exceed its predecessor | `ColumnX`, `ColumnZ`, `SurfaceIndex`, `ActualHeight`, `PreviousHeight` |

| `NavigationReadRefusal` | Refused rule | Identifiers |
| --- | --- | --- |
| `ConcurrentReadsRequired` | Parallel contact build lacks `IPhysicsConcurrentReadSource` | `RequiredCapability`, `SourceRole` |
| `LegacyQueryLeaseRequired` | Stable legacy build lacks `IPhysicsQueryLeaseSource` | `RequiredCapability`, `SourceRole` |

For read capability refusals, `SourceRole` is a `NavigationSourceRole` and names `PhysicsSource` or `MovementQueryView`, in that order.
Surface validation selects height nonfiniteness, nonascending height, NaN headroom, then negative headroom,
in the same order as the capture guard. Positive infinity headroom remains valid. Column indices and surface
indices are zero-based. A stable read compares each producer value once, so identifiers retain the value
that actually failed even if a faulty provider would return something different on its next read.
Proof cell indices are zero-based. Lease checks select source, geometry generation, origin, frame, then first-lease
identity in that order. Snapshot checks select lease source, geometry generation and bitwise frame during worker
authentication. Publication checks select view source, view origin, basis origin and context frame, followed by
registration generation, runtime statics, water generation, ordinal semantic identity and bitwise extent. Only the
first failing input is reported. A lower live read can refuse before those checks with `MovementReadException`
and its `MovementReadRefusal`, preserved without a navigation wrapper.


### Parallel contact provider contract

Checks run in a fixed order. A degree below 1 throws `ArgumentOutOfRangeException` first. Every existing argument
and profile check follows in its usual order. Only then does a contact profile above degree 1 require
`IPhysicsConcurrentReadSource` on both the capture's physics source and the context's selected query view, and throw
`NavigationReadCapabilityException` with `ConcurrentReadsRequired` when either lacks it. `JoltPhysicsWorld` and its restricted views declare it. A borrowed
wrapper without it refuses above degree 1 and still builds at degree 1. A mixed `Create` above degree 1 checks every
profile before it builds any.

**Provider contract.** Above degree 1 every provider the caller supplied (ground height and normal delegates, medium
delegate, water field, registration and area classifier) must answer as a deterministic function of its inputs over
one fixed build snapshot, independent of call order and thread, and be safe for concurrent reads. Keep every
underlying datum fixed through capture and build, as the serial bake already requires. The build captures the
physics basis and the environment producer identity (physics source, registration and its live revision, boundary,
water field and its generation, extent) once, authenticates each worker's first lease against it and checks it again
after every worker joins. Any difference refuses the whole build with `InvalidOperationException`, and so does a
worker lease that meets a changed basis.

These TileWorld providers were audited against the contract and are endorsed:

- `TileWorldColliders.MovementGroundHeight` and `MovementGroundNormal`, which read a private captured copy of the
  terrain.
- `TileGroundSampler.HeightAt`, `NormalAt`, `HeightDelegate` and `NormalDelegate`, which read the live document and
  so need it unedited for the whole build.
- `TileMediumSampler` as an `IMovementWaterField` (`SampleCentreWater`, `TraceWater`, `SemanticIdentity`,
  `Generation`, `Extent`) and through `MediumAt` and `MediumDelegate`.
- The `OrdinaryMovementRegistration` from `TileColliderRegistration.CreateMovementRegistration` or
  `CreateMovementRegistrationBuilder`. Its authored provenance stays fixed. Every runtime publication is immutable,
  but its root and live `Generation` can advance between movement reads. Runtime edits are forbidden during baking.

MapDoc providers are not endorsed. MapDoc has no ordinary contact factory, and `MapWaterDomain` triangulation and
`MapScopedSurfaces.Patch` hold unaudited state.

Failures match the serial build. Every work item carries its position in the serial order, and the build rethrows the
failure with the lowest position, with its original type and stack, which is the exception the serial build throws
first. Nothing is published, every worker is joined and its leases released, and the caller's physics and borrowed
views stay usable. When cleanup also fails, those failures ride on the primary exception as an `AggregateException`
under `Exception.Data["CleanupFailures"]`. Workers copy immutable diagnostic enablement and the active capture
label, record locally and merge after the join. Each worker restores its own prior thread-local state.

On a 576-column fixture, degree 12 builds identical graph bits and spends 0.85 to 0.93 of the serial CPU time per proof,
which projects to about 8 to 10 times faster on a 12-core machine the bake has to itself. Wall-clock speedups on a
shared machine follow the CPU share each worker gets, so the 1.7 and 4.6 times first measured under heavy load are not
the bake's limit. The
[parallel contact bake cost record](../docs/verification/2026-10-14-parallel-contact-bake-cost.md) has the
metrics and the [parallel proof slowdown record](../docs/verification/2026-10-14-parallel-proof-slowdown.md)
the CPU-time analysis and the updated Hollowmere extrapolation. Both are local samples, not the hosted cost gate.

### Labelled support-query capture

The public `KhaozEngine.Physics.SupportQueryCapture.Begin(label)` enables structural measurement for
synchronous movement and Contact builds. Wrap `GroundNavigationBake.Create` or `BuildProfile` and the complete source/reuse
lifetime in the scope. `Snapshot()` returns immutable cumulative `SupportQueryMeasurement` evidence, and
`Combine` reduces disjoint results. The [Physics example and scope contract](../KhaozEngine.Physics/README.md#support-query-measurement)
show two body labels, exception restoration, exclusive nesting and thread/async restrictions.

`NpcLegacyHolds`, `NpcContactHolds`, `NpcLegacySteps` and `NpcContactSteps` count the named
`NpcGroundMovement` entry point, using its requested tuning's controller. A host can retain a destination
while calling Hold, and Step counts even when steering requests no travel. Direct context steps do not
add these outer invocations. Authoritative player-system Steps have separate counters. The
[Physics contract](../KhaozEngine.Physics/README.md#support-query-measurement) defines all six populations.

Parallel phases retain the build's captured label, including when caller labels later nest. Every started
worker joins and contributes once in worker-index order before return or failure propagation. Unstarted workers
contribute nothing. Failure records retain completed partial work. Counts, route totals, bindings, leases and
pins report actual evaluation and setup, including worker overhead. Equivalent warmed serial/degree-three
fixtures pin equal bake bytes and logical Find/EdgeSteps work, and check each execution against its own worker
oracle. They do not pin schedule-dependent absolute counts or require equal retention peaks across degrees.
The non-friend TileWorld consumer proof captures real player/cow movement using only public APIs.

Ordinary counts and routes add. `MaximumMediumRetries`, `ProofReuse.PeakKeys` and `PeakBytes` take maxima,
and `HasCompleteLifetimes` combines with logical AND. Retention bytes describe the largest observed single
proof-reuse session's owned capacity and payload, not summed workers, allocation totals or process RSS.
For complete bake peak evidence, enter before the first store and close all joined source groups before the
final snapshot. Entry or sampled live storage makes that contributor incomplete. Scope changes preserve actual
live balances. Enabled capture/result allocations are diagnostic overhead, outside those retained bytes.
Degree one keeps the serial path. Disabled workers materialize no diagnostic records. Measurement changes no
schedule, graph bytes or reuse choice and supplies no timer. Existing approved hosted cost and bake gates remain.

### Aquatic profiles

An aquatic profile lets a swimming body route across water. Build it with `new GroundProfileOptions { Aquatic = true }`
from a capture with `SampleWater`. `BuildProfile` throws `ArgumentException` naming `options` when the capture did not
sample water, and naming `tuning` unless `SwimExitDepthFraction <= SwimSurfaceSubmersionFraction <=
SwimEnterDepthFraction`. `GroundNavigation.Aquatic` reports the flag. An aquatic profile's `ValidateTuning` also
requires the three swim fractions to equal the baked values, because they place the float nodes.

The profile reads a derived column view. In a column with water at `W`, with body height `H = 2 x CapsuleHalfHeight`,
let `s` be the highest captured surface below `W`. The column is swim-deep when there is no `s` or its depth
`(W - s) / H` reaches `SwimEnterDepthFraction`, and the float height `f = W - SwimSurfaceSubmersionFraction x H` lies
above `s` and below `W`. A swim-deep column replaces every captured surface below `W` with one float surface at `f`,
where a swimming body rests, carrying the water entry's areas. Its headroom is the headroom of `s` less the rise to
`f`, clamped at zero, so a submerged overhang between the bed and the float line refuses the node. Surfaces at or
above `W` are kept, and every other column is unchanged, so a wading body stands on the bed. The arithmetic is single
precision in a fixed order, so a load derives the same bits as a fresh build.

Float holds, and every edge or Stair link with a float endpoint, are proved by swim steps through the live context and
its medium, at unit walk pace. A float start swims at its float height and any other start stands grounded. Every
slice must stay finite and inside the footprint, and either stand grounded and not swimming, or swim and pass a static
clearance check. Each slice is capped at the capsule radius, so consecutive clearance samples overlap, and a slice
with a zero pace fails, so a zero swim speed refuses every float edge. A swimming slice arrives within 1 mm
horizontally and within `max(StepHeight, 1 mm)` vertically, because buoyancy rather than geometry sets its height.
Edges between two non-float nodes keep the dry proof, so an aquatic profile's dry graph equals the ground profile's.

The core does not collide a swimmer, so the clearance check asks the movement physics for the profile capsule's
penetration at each swimming pose. It passes with no overlap, or when the separating translation points up within the
walkable slope and is no longer than `StepHeight`, a float capsule grazing the bed near a shore. A deck above, a post
beside and a steep bank wall refuse it. The penetration query reports only the deepest contact, so a shallow side
contact under a deeper bed contact passes. Deep water has no bed contact, so this applies only within about one step
of the bed, where a route may clip a bank. The limit is open as
[#1266](https://github.com/APKiwiOrg/KhaozEngine/issues/1266).

Every proof shares `MaxEdgeProbeSteps`, and an edge that runs past it is refused, never partly accepted. A bank edge
between a wading node and a float node wades at unit pace slowed by the wade ramp and the medium's zone scale, then
swims. It needs about `wading length / (EdgeProbeSeconds x 1 m/s x WadeMinSpeedScale x zone scale)` steps while it
wades, plus `swimming length / min(CapsuleRadius, EdgeProbeSeconds x SwimSpeed x zone scale)` steps once it swims,
plus a few steps of final approach. The default 64 steps of 1/30 s cover banks between 0.25 m cells at a zone scale
of 1. Larger cells or slow zones must raise `MaxEdgeProbeSteps`, or the float layer is cut off from the land. The
budget applies to each directed edge, so in a slow zone a shoreward swim can fit while the wade out does not.

## Baked profile sets

`GroundNavigationBake` persists one capture's columns and one or more named profiles in a versioned binary file,
so a client loads physics-checked profiles at startup without a physics world, a ground provider or any proof:

```csharp
public sealed class NavBakeSources
{
    public NavBakeSources Add(string label, ReadOnlySpan<byte> sha256);
    public NavBakeSources AddHashOf(string label, ReadOnlySpan<byte> content);
    public NavBakeSources AddHashOf(string label, Stream content);
    public IReadOnlyList<string> Labels { get; }
}

public sealed record NavBakeProfile(string Name, MoveTuning Tuning, NavAreaFilter Areas)
{
    public bool Aquatic { get; init; } // default false
    public float MaxDropMetres { get; init; } // default zero
}

public sealed record NavBakeExpectation(PhysicsNavBakeOptions Options, NavBakeSources Sources,
    IReadOnlyList<NavBakeProfile> Profiles);

public enum NavBakeLoadStatus
{
    Loaded, NotABake, UnsupportedFormat, Corrupt,
    EngineChanged, OptionsChanged, SourcesChanged, ProfilesChanged,
}

public sealed record NavBakeLoadResult(NavBakeLoadStatus Status, string Detail, GroundNavigationBake? Bake);

public sealed class GroundNavigationBake
{
    public static GroundNavigationBake Create(PhysicsNavBake capture, NavBakeSources sources,
        IReadOnlyList<NavBakeProfile> profiles);
    public static GroundNavigationBake Create(PhysicsNavBake capture, NavBakeSources sources,
        IReadOnlyList<NavBakeProfile> profiles, NavBakeExecution? execution);
    public static NavBakeLoadResult Load(Stream source, NavBakeExpectation expected);
    public void WriteTo(Stream destination);
    public ReadOnlySpan<byte> Fingerprint { get; }
    public IReadOnlyList<string> ProfileNames { get; }
    public GroundNavigation GetProfile(string name);
}
```

`Create` builds every profile through `capture.BuildProfile` with its `Aquatic`, `MaxDropMetres` and `AllowTerrainDescents` options while the capture is live, so each
profile is exactly the fresh build. The `execution` overload builds profiles one after another and passes the setting to
each contact profile, as [Parallel contact bake](#parallel-contact-bake) describes. An aquatic profile from a capture
without `SampleWater` is refused there.
`WriteTo` writes a little-endian `KENB` file. Format selection is explicit and old layouts stay frozen.

| Format | Selection | Profile identity and candidate recipe |
| --- | --- | --- |
| 1 | All profiles are Legacy with zero Drop allowance | Original supported tuning and Stair recipe |
| 2 | Contact exists and every Drop allowance is zero | Format 1 plus effective kind, foot fraction, water policy and zero placement offset |
| 3 | Evidence capture is off and any profile has positive `MaxDropMetres` | Format 2 plus f32 allowance, f32 walk speed, f32 run speed and u8 air momentum per profile. Ordered Stair candidates precede Drop candidates |
| 4 | `CaptureTerrainDescentEvidence` is true | Format 3 identity plus explicit capture/profile terrain flags, canonical physical evidence and authenticated per-profile ordered workloads. Header flag 1 marks drifted evidence in versioned encoding 6 |

`PhysicsNavBakeOptions.CaptureTerrainDescentEvidence` and per-profile `AllowTerrainDescents` are non-positional,
explicit opt-ins, both false by default. An enabled terrain profile requires non-aquatic OrdinaryContact, positive
finite `MaxDropMetres`, and captured evidence. Capture alone never enables a profile, and zero permission is invalid
with the profile flag. Consumers must opt in and rebake after adopting the released capability.

Terrain opt-in is additive. Every candidate with sharp topology attempts the unchanged sharp proof first.
Only a sharp refusal with applicable terrain can attempt the terrain proof. New terrain topology uses the terrain
proof alone. Every accepted Drop retains its proving route. Policy selection reads that route, never geometry.

An analytic face contributes a strip when its authored XZ triangle and the column overlap by at most that
face's recorded drift on a column axis or an authored edge normal. The comparison uses exact projections
against the fixed column. A strip cannot veto a direction during the candidate scan. The steep-band lookup
still treats the source column as ambiguous when its body-radius neighbourhood reaches two steep components.
If the represented steep seeds form separate chains, the certificate rebuilds its topology using faces that
extend beyond their drift in at least one touched column. The source and landing must still take part in that topology. The represented column
rows and every face on the way remain available for coverage, live comparison and path world records.

Format 4 stores the ordered candidate list as canonical unsigned LEB128 counts and ZigZag LEB128 deltas of flattened
integer layer/cell endpoints, followed by link-kind bytes. Each profile retains its original layer data and acceptance
bits, then a facts block with the bake-time f32 slope cosine, f64 footprint surface reach, length-prefixed endpoints
and a terrain-route bitset. Disabled profiles store a zero cosine and no terrain routes. A terrain bit must name an
accepted Drop on an enabled profile. The workload digest binds the full identity, canonical container evidence,
profile name, frozen profile bytes and exact facts bytes. Loading validates counts against remaining bytes and
storage capacity, canonical integers, bounds, duplicate endpoints, endpoint admission, routes and the digest.
Disabled profiles must match their frozen candidate recipe and order, using scalar arithmetic without terrain
regeneration.

The evidence block has two layouts under format 4. Evidence from a capture whose analytic triangles are exact
keeps the unversioned layout and header flags 0, so its bytes are unchanged. A capture with any drifted analytic
triangle sets header flag 1. Its block starts with an encoding version byte, currently 6. Encoding 6 uses the drifted
evidence layout. Each face adds its installed owner, leaf and feature address and its audited drift as
f32, and an analytic face adds
the three vertex-table indices of its authored triangle in represented vertex order. Each bound raw row adds
one byte and, when the canonical authored face is another face, that face's key. The name and vertex tables
include the added owners, key sources and authored points under the same sorted and first-use rules. The decoder
requires every authored vertex to be a single-precision triple within the stored drift of its represented vertex,
bounds references by the represented reference budget below, and rejects unused table rows and unconsumed bytes
as before. The workload digest also binds the flag, so a versioned block cannot be read as the unversioned
layout. An engine identity mismatch returns `EngineChanged` before reading the evidence. With the same engine
identity, a flagged file with encoding 5 returns `UnsupportedFormat`. Encoding 6 preserves that layout and
requires a rebake of drifted files so they use the current terrain descent verdicts.
Navigation squares that were cut from an older bake use their own format and can still be read, but they lack the
slopes that come back. Cut them again from the new bake. Enabled profiles require legal Stair/Drop shapes and
positive non-aquatic OrdinaryContact Drop permission. Loading uses stored candidates and verdicts.

Evidence is pooled across enabled profiles and retains only accepted terrain proofs' reads and certificate inputs,
including whole queried columns, original raw identities and required complete solid groups. Neither sharp proof
reads, refused attempts, recipe closure nor the global steep inventory is retained. Certificate reconstruction and
terrain policy reads are local. Certificates reconstruct lazily on first use with the persisted threshold bits.
Finite water-coverage uncertainty above the existing 1 mm budget refuses a Drop as `PrecisionExceeded`.
The Contact step reports `PrecisionRefused`, so sharp and terrain following return `Blocked`, including during
alignment. Actual unresolved, invalid or mismatched environment evidence retains its prior error/suspension path.
A navigation bake always runs this full coverage solve. At runtime, a water boundary proof that the producer's
capture certificate answers (`IMovementWaterBoundaryReachProof`) computes no coverage, so following can continue
past a proof the bake refused, and the later checks decide the tick.
No precision threshold or physical gate is widened.

Call `GroundNavigation.PrepareTerrainDescents()` during loading, outside a frame or simulation tick. It builds the
synchronized certificate cache without physics and is safe for concurrent callers. First use can exceed a frame
or tick budget. During preparation, links reuse clipped column geometry and exact floor heights.
The column proof compares binary64 coordinates against axis-aligned borders, computes crossings with exact
fractions and uses one exact height plane per clipped floor face. Each link checks its own height band and
body clearance. The cache keeps up to 32 obstacle records per column and 1,024 per preparation to bound
memory on dense geometry. Columns that exceed either limit are checked afresh on each visit.
Links with the same steep faces also share an immutable fringe index. The temporary lookup tables are
released after the call. The persistent certificate cache holds immutable topology. The live preview and
actual Hold still run.
An `ExcludingAreas` view prepares that same source cache. Terrain ownership is read through the source rather
than copied, so later attachment or evidence rebinding remains visible. Internal attach and rebind calls on a
view forward to the source, preserving its single owner and original profile footprint.
Terrain exclusions check retained analytic face areas across the complete doubled-radius certificate projection
before planning or launch preview. Ordinary captured columns omit steep faces, so their supported-walk footprint
cannot decide terrain-link eligibility. Shared certificates never authorize an excluded interior or shell fringe.
Loading and reconstruction use no platform trigonometric functions. Excluded evidence always throws
`DependencyMissing`, including steep-presence queries. It cannot select a fallback policy. No trajectories or
per-mode physics verdicts are stored. Formats 1, 2 and 3 keep their exact bytes and candidate meanings.

Terrain preview and following use the same `ContactTerrainDropPolicy` as the bake. The stored route selects the
policy before evidence access. Sharp routes retain their existing preview and follower. Each terrain preview and
follower owns its corridor, support witness and descent state. Cached certificates hold immutable topology only.
The terrain follower returns a zero-input `Dropping` command for terminal Hold and retains ownership until the
next supplied body authenticates that command. A later Walk cannot replace the Hold before submission.
A missing retained dependency returns `Blocked` with `RangeSteering.DropRefusal` set to
`ContactDropRuntimeRefusal.DependencyMissing`, ending that attempt without sharp fallback or a host exception.
`ContactDropRuntimeRefusal.ShapesChanged` beside `Blocked` means that the live shapes are not the ones that the map was
baked from. Bake the map again with the engine that runs it.

In format 3, disabled profiles encode those four appended values as 0, 1, 1 and false. Enabled profiles
retain their actual flight inputs. The 13 added identity bytes per profile change neither the layer layout
nor the meaning of format 1/2 acceptance bits. Drop candidates regenerate from admitted nodes, physical
resting heights and directed ordinary exits without physics. Stored acceptance remains an ordered bitset,
with no endpoint or trajectory samples. A loader counts candidates before allocating their endpoint array.
Only OrdinaryContact layers append one resting float per open cell after that layer's exits, in clear-bit order. Legacy
layers keep the format 1 layout, store no resting section and get their resting height from the raw surface at runtime.
Load restores resting heights only for contact layers. Two writes of one bake
are byte-identical. A loaded profile is a `GroundNavigation` like any other, and its `WholeSpace`, graph, columns, `AllowsSegment` and `Planner`
answers equal the fresh build as bits. `GetProfile` throws `KeyNotFoundException` for
an unknown name. `Fingerprint` is the SHA-256 of the identity block, for logs and build manifests.

Profile names and source labels are 1 to 64 characters from `a` to `z`, `0` to `9`, `.`, `_`, `-` and `/`, and are
unique. A bake needs at least one source and 1 to 256 profiles, and `MaxSurfacesPerColumn` at most 255.
`NavBakeSources` is a mutable builder. `Create` and `Load` snapshot it, so later edits never change a stored identity.
`Add` takes an exact 32-byte digest, and `AddHashOf` digests content with SHA-256.

The identity covers the engine version, every capture option including `SampleWater`, the caller's labelled source
digests, and each profile's name, area filter, `Aquatic` flag and retained `MoveTuning` fields. Supported
proofs normalize `WalkSpeed`, `RunSpeed` and `AirMomentum`. Positive `MaxDropMetres` additionally retains
those real flight inputs and checks them during runtime compatibility validation. So a bake sampled differently, or a profile baked aquatic
against a ground expectation, is refused as stale and never loads as the other kind. The identity is canonical, so
equal inputs give equal bytes in any insertion order and on any architecture. A bake is valid only for the engine
version that wrote it.

`Load` validates the expectation as `Create` would and throws `ArgumentException` naming `expected` for an invalid
one, including an aquatic profile without `SampleWater` or with its swim fractions out of order. It then
reads the header and identity block and compares them with the identity encoded from the expectation. A stale bake
is refused there, before any payload byte is read. Only a match reads and checks the payload. The first failing
check decides the status, in container, identity and payload order, and identity differences are reported in
engine, options, sources and profiles order. `Detail` names the first difference, such as the engine versions,
the option field, the missing, extra or changed source label, or the profile and its first differing field.
`Detail` is developer text and is never shown to players. `Loaded` carries the bake and an empty detail. Every
other status carries a null bake. Truncated, trailing, non-canonical or damaged bytes return `Corrupt` and never
throw. Stream errors such as `IOException` propagate. Short reads from decompressing streams are handled. `Load`
reads the stream to its end, so pass a stream that ends after the bake. A file, a memory stream, or a network stream
wrapped to the payload length all work. The payload checksum detects accidental damage. It is not tamper
protection, so ship the bake with the same trust as the client binary.

Bake from the game's own content pipeline with the same physics composition as runtime movement, including the
movement query view:

```csharp
using var capture = PhysicsNavBake.Capture(context, options, classify);
NavBakeSources sources = gameNavigation.BakeSources(); // the game's labelled input digests
NavBakeProfile[] profiles =
[
    new("player", gameTuning.Player, gameAreas.PlayerFilter),
    new("npc-wide", gameTuning.WideNpc, gameAreas.NpcFilter),
];
GroundNavigationBake bake = GroundNavigationBake.Create(capture, sources, profiles);
using (FileStream file = File.Create(outputPath))
    bake.WriteTo(file);
```

Load once at startup from the same options, tuning and digests the game would bake with, and branch on the status:

```csharp
var expected = new NavBakeExpectation(options, gameNavigation.BakeSources(), profiles);
NavBakeLoadResult result;
using (FileStream file = File.OpenRead(bakePath))
    result = GroundNavigationBake.Load(file, expected);
if (result.Status == NavBakeLoadStatus.Loaded)
    playerProfile = result.Bake!.GetProfile("player");
else
    gameDiagnostics.Developer($"navigation bake refused: {result.Status} {result.Detail}");
```

Consumer guidance:

- The engine names no paths, profiles, area bits or extension. Write the file as a generated artifact beside the
  world it was baked from, with an extension such as `.kenav`.
- Source digests must cover every input a proof reads, not only the colliders: the world documents in a canonical
  order, collider options, the catalog rows that drive colliders, heights and medium, the ground height and normal
  providers, the clamp bounds, and a value naming the classifier policy and its tables.
- Normalise text line endings to LF before digesting, so a Windows checkout with CRLF files digests equal to the
  machine that baked.
- A filtered tile installation requires an explicit `policy/colliders` source in both bake creation and the
  runtime `NavBakeExpectation`. Use `sources.AddHashOf("policy/colliders", policyBytes)` with canonical policy
  version/input bytes, and change its digest when either changes. The full collider hash, Contact registration,
  live environment identity, format 2 and runtime profile validation never insert or replace this persisted
  source. See the [installation policy example](../KhaozEngine.TileWorld.Physics/README.md#persist-the-installation-policy).
- Rebake whenever a source input, the capture options, a probed tuning field or the engine pin changes. Keep a game
  test that loads the shipped bake with the shipped inputs and expects `Loaded`, so CI catches a stale artifact.
- Any status other than `Loaded` means the bake does not describe this build. The engine never substitutes a fresh
  build or an analytic route. Disabling routed walk-up and reporting the reason in developer diagnostics is game
  policy.

The payload stores the captured water entries after the surfaces: a count, then each entry's cell, surface height and
area tags in ascending cell order. A count with `SampleWater` off, a cell out of order or outside the bounds, or a
surface that is not finite and above its column's lowest surface (or the probe floor for an empty column) is
`Corrupt`. An aquatic profile's layers, exits and links are stored like a ground profile's. Load rebuilds its derived
float view from the captured columns, the water entries and the expected tuning before building its footprint.

The payload carries the baking machine's float decisions. A client on another architecture uses them even where its
own build would differ in the last bits. Those differences sit inside the bounded proof tolerance, and the live
movement core still resolves every actual step. The ground profiles of a loaded set share one immutable column
instance, as a fresh build does. Each aquatic profile owns its derived view.

Measured on the dev Mac: a two-layer 20 by 3 cell deck fixture wrote 2,455 bytes and loaded in 0.070 ms. A 48 m by
48 m flat world at 0.25 m (36,864 columns, one profile) wrote 664,689 bytes and loaded in about 20 to 23 ms,
allocating 1,958,264 bytes against about 0.85 to 0.96 MB retained. Load allocates the payload buffer, the final
arrays, per-profile scratch of 7 bytes per cell shared by every profile, and per-layer clearance scratch of 5 bytes
per cell, about 2 to 2.3 times what it retains. These are single observations, not startup guarantees.

## Bridge evidence and limits

The original TileWorld bridge covered 11 focused cases through static colliders, `PhysicsNavBake` and the public
`GroundNavigation` surface. One normal 4 by 4 metre flat fixture produced this single observation:

```text
BuildProfile: 33.806 ms
Bounds: X=[0,4), Z=[-4,0), cellSize=1, probeHeight=5, probeRange=10
Options: maxSlopeRadians=0.8, maxCells=128, maxLayerCells=512,
         maxSurfacesPerColumn=4, edgeProbeSeconds=1/30, maxEdgeProbeSteps=64
Tuning: radius=0.2, halfHeight=0.75, stepHeight=0.4, slope=0.8
Stored: one layer, 16 node slots, 16 accepted nodes, 84 directed exits,
        0 accepted links, 0 candidate links
```

The timing covers `BuildProfile` only and is one observation, not a startup or wall-clock guarantee. The
bridge uses small authored surfaces.

Three bake facts run the same bridge. A rebased world with a deck over water, a one metre door and a no-draw hole
loads `player` and `wide` profiles equal to a fresh build. A 30 cm collider edit returns `SourcesChanged` naming
`colliders`. A column centred on a drawn outer tile edge loads exactly as captured, and a miss stays empty after load.
The bake proof makes no claim about Stair links beyond comparing whatever lists the bridge produces. Issue [#1233](https://github.com/APKiwiOrg/KhaozEngine/issues/1233) remains
an open adoption prerequisite for steep meshes and filtered ground. Issue [#1238](https://github.com/APKiwiOrg/KhaozEngine/issues/1238)
is resolved by the reconciled `PhysicsColumnProbe` representable-progress fix. A filtered P3 world without
populated ground statics cannot supply capture ground, and small local physics coordinates or rebasing are
required for large absolute positions. There is no ground-sampler fallback and no claim of full Hollowmere or
steep-bank coverage from this profile.

Filtered-installation integration adds bounded proof that capture sees exactly the installed statics, omitted
ground leaves analytic coverage intact but supplies no physical capture floor, and an ordinary wading route
crosses an omitted water box while a retained dry barrier stays disconnected. Matching policy sources load,
and a policy-only digest change returns `SourcesChanged` naming `policy/colliders`. Default and all-true paths
remain raw-byte equal, and historical navigation comparisons normalize only engine-version identity and its
lengths. The seven existing contact baseline hashes and production engine-version mismatch refusals remain.

The #1352 regression now pins a 0.5 m analytic rise through direct and ordinary Contact with `StepHeight = 0.6 m`
at 30 and 60 Hz. Both cross grounded with paced ascent and settle at the landing. The inclusive 0.6 m boundary
crosses, 0.61 m blocks and a continuous 60 degree slope stays unwalkable under the 20 degree gate. This is a
regression pin, with no controller fix or claim about every terrain sampler. #1352 remains open for its owner.

## Range steering and movement drivers

`MoveToRange` is the shared ground follower for an NPC or a client automation request. It uses the current
body's capsule and the target's observed shape to decide whether the body is in range. The mover's
`MoveState.Position` is its capsule centre. Navigation and route waypoints use the mover's own feet, and a
capsule target supplies its own feet from its own half-height. Reach has zero tolerance in this API. The tick
validates and evaluates current reach, then an unrelated airborne body or a committed body reports `Suspended` in
preference to `InRange`, with zero requested input. An active proved Contact Drop owns its airborne traversal.
A swimming body is not grounded, so it is suspended too unless the driver opts into swim steering.
`InRange` means the supplied current body already passes
`ReachGeometry.Within`, never that a waypoint or predicted endpoint would. Each `NavGoalRegion` the driver gives
its planner keeps the target, range and capsule it was made for, so a planner that holds a region past its query
still tests that reach after a retarget or a `Reset`.

The public driver surface is:

```csharp
public enum RangeMoveStatus
{
    Following, InRange, WaitingForPath, Unreachable, UnsupportedTransition, Suspended, Blocked, Dropping,
}

public readonly record struct RangeSteering(Vector2 WorldDirection, RangeMoveStatus Status);

public sealed class MoveToRange
{
    public MoveToRange(GroundNavigation navigation, PathFollowConfig? follow = null);
    public MoveToRange(GroundNavigation navigation, PathFollowConfig? follow, RouteApproachOptions options);
    public bool PlanningPending { get; }
    public RangeSteering Tick(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context);
    public RangeSteering Tick(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, PlayerPathInput input);
    public void Reset();
}

public sealed record RouteApproachOptions
{
    public static RouteApproachOptions Default { get; }
    public bool CarryThroughStraightRuns { get; init; } // default false
    public bool SteerWhileSwimming { get; init; }       // default false
    public bool StraightenRoutes { get; init; }         // default false
    public RouteStallOptions? Stall { get; init; }      // default null
}

public sealed record RouteStallOptions
{
    public RouteStallOptions(int windowTicks, float travelMetres);
    public int WindowTicks { get; }
    public float TravelMetres { get; }
}

public static class NpcGroundMovement
{
    public static MoveState Step(in MoveState body, in RangeSteering steering,
        bool run, float dt, in MoveTuning tuning, GroundMoveContext context);
    public static MoveState Hold(in MoveState body, float dt,
        in MoveTuning tuning, GroundMoveContext context);
}

public static class PlayerPathMovement
{
    public static MoveCommand Command(in RangeSteering steering, bool run, float cameraYaw);
}

public readonly record struct PlayerPathInput
{
    public PlayerPathInput(float cameraYaw); // finite yaw, default is zero
    public float CameraYaw { get; }
    public MoveCommand Command(in RangeSteering steering, bool run);
}
```

`MoveToRange` returns `Blocked` under `RouteApproachOptions.Stall` or a known live Drop launch obstruction.
The route-free `DirectMoveToRange` always runs its own stall window. Both adapters transmit Following and Dropping
input, and treat the other statuses as idle.

`MoveToRange` copies the supplied `PathFollowConfig` and clamps `AcceptRadius` to at most `0.00001f`,
including when the supplied value is zero. Its near-ring preflight keeps the same bounded float interval
search of up to 32 candidates plus endpoint and final checks. A certified flat, unchanged analytic support
region with no water producer evaluates the command-dependent state algebra directly under one authenticated
read interval, with zero full movement previews inside the search. Supplied water fields retain the live segment
boundary proofs even on flat ground, so each trial takes the live step's decision: the shared kernel's trace with
its independent precision and refusal results, or at runtime the capture certificate's answer where
`IMovementWaterBoundaryReachProof` holds.
Supported slopes run the shared contact kernel
against a bounded immutable triangle capture, preserving the actual rounded support, seat and capsule mapping
at each trial. Both paths acquire one clearance and medium certificate. The certificate requires exact field provenance, complete
selected-static absence across support and shell paths, strictly dry whole-body coverage and the existing
scope and convex `MovementBoundary` bounds. Supplying `clampXz` does not disable this Contact certificate,
because neither Contact steps nor their exact arrival trials read that Legacy-only clamp. A swept region
that reaches the boundary still uses the exact solver. A supplied water field must also opt into `IMovementDryTracePointProof`
and certify successful dry point classification throughout this particular enclosure. Without that separate
operation-level guarantee, both drivers retain full previews and ground-only steps check the water at the landing.
The point guarantee never replaces trace operations. This also corrects the certified flat path released in
23.4.0, which could previously skip a refused contained trace. Only grounded bodies without swimming, commitments, buffered jumps or
carried climb signals use certified trials. Steep or missing support and queries outside the captured slope
region retain the live solver. A conservative roundoff enclosure must fit the unchanged coverage skin,
otherwise the live solver retains each trial's precision refusal. Both ground-only drivers can use that certificate
for the landing water check. If a producer revokes the
read, the proof closes and the remaining candidates use the exact solver from the current float bracket.
The search never restarts its earlier decisions. Every other
case resolves each copied state through the exact live solver. Both drivers retain identical command bits,
state and admission decisions, including custom segment guards. No reach tolerance, iteration limit, world
step, position snap or entity publication changes. The command cap includes the requested walk or run pace, the body's
`SpeedScale`, and medium boosts above one. A slowing medium only shortens the core's resulting travel. The
follower uses `GroundNavigation` or an equivalent guarded planner, so an area or graph refusal, an exhausted
partial route waiting on cooldown, an unreachable or refused route, or a `Hop` waypoint returns zero requested
input and never becomes an unrestricted press. A valid partial corridor still requests bounded travel until it is
exhausted. A blocked near-field shortcut keeps the detour. Target translation follows the follower's configured
drift and replan cooldown while the route remains valid. A previously nonterminal Complete route refreshes
when the follower reaches its old terminal outside current range, using the configured arrival radius and
layer checks. Physics rebasing need not produce the waypoint's exact coordinates.
A fresh Complete result already terminal when queried keeps the ordinary cooldown, including after
replacing a stale route, so an unchanged no-progress start-cell result cannot query again every tick.

#### Back from an edge

The live controller holds a body whose middle is nearer to an edge than its radius, or a little beyond it. Nobody may
stand there, because the footprint reaches over the hole. The same holds a little behind that, up to the first cell on
whose middle a body can stand. A route from such a place begins with the nearest stand to
which the body can go back in a straight line, and goes on like the route of a body on that stand. This is so after a
push, a `Reset`, a root and a goal that moves during the run for an edge.

The first search decides whether the goal admits a route before the body moves. A body pushed to an edge during a
walk can use the route it already has. Seven rules decide how it comes back.

1. **When.** A body looks for a way back wherever the map does not let it stand near an edge, whatever it stands on. On
   something that the map does not know, as on a crate, it goes towards the nearest stand as far as it gets.
2. **Where to.** To the nearest stand in a straight line on the ground that carries it. Stands less than a step higher
   or lower than that ground come first, so a body beside a ramp goes back along it. Only without one a step of the same
   ledge counts, up or down, and none that lies more than one step above the feet.
3. **Which step.** It ends no farther from the stand, and no more than a quarter of the radius beside the straight line
   there. At its end that stand is still the nearest, or another one is that lies at least a centimetre nearer than the
   first one did. Where the body may stand at its end, it also has to be able to walk on from there to the stand. A
   missing block on the way is waited for like any other.
4. **How far down.** No step back ends more than a step of height below its start.
5. **Direction.** Starting with the route's waypoint, the mover keeps its last successful aim while the step is
   allowed and gains ground towards this tick's stand, otherwise it turns straight towards that stand.
6. **Next plan.** Once the map lets the body stand, a failed step to join the route gets one new plan from there
   before the body must pass a waypoint. A straightened route gets this plan without straightening.
7. **End.** The mover says `Unreachable` when neither stepping nor holding can move the body on, or after six seconds
   spent only settling or going up and down without making ground.

The mover stops steering towards that aim when the route ends or the body may stand. Turning needs no new plan.
At rest after a refusal it tries the last aim first, then the stand, alternating one direction per retry. An opening
that needs the second direction can take one more cooldown to notice.

A gain is more than a hundredth of the commanded step in the plane. A step that only changes height can also help.
The legacy controller can lift the body before it starts to walk. Holding can move the feet sideways at a crease or
sink them onto a lower step. The body is at rest when the feet move at most one micrometre in any direction during
a hold, the resolution of the controller's sweep. A retry must also gain from the refused place or lift the body above
both heights. Settling back onto the same support after a push cannot count as a lift.

The return takes the place of the [time of a stuck walk](#a-profile-over-loaded-blocks) on both maps. A change of
stand during a step gains a centimetre, but settling can undo the gain. Neither a new plan nor coming back to a
previous distance gives time back. A root, suspension and waiting for the map, a plan or a planning turn pause the
clock. Waiting for a turn still lets a refused body retry at the usual pace. If something undoes a useful step on
every tick, a whole map keeps trying and over pieces the mover latches `Blocked` when time runs out. Removing the
obstacle alone cannot restart a blocked walk. Call `Reset` to resume it. A caller's `Stall` can end the walk sooner.

`Unreachable` describes the live obstacle on that tick. To spread retries by bodies stopped together, the feet
determine a first wait of one to two replan cooldowns, then the mover tries every `ReplanCooldownSeconds`. The same
feet give the same wait on every machine. Opening the way lets the body come back without a new order. The follower
keeps tracking the goal during the wait. A new route ends the wait and the body tries at once. A change under the
route makes the mover seek a new one. A change far away ends neither the aim nor the wait. A body pushed during
the wait tries again when the wait ends, or at once if the push gives it a new route.

With the legacy controller a first `Unreachable` can still be followed by a way back. A caller should give up only
when the answer stays for some ticks.

Not every body comes back. With the legacy controller some stay at a corner between two ledges in cells of 0.5 m and
more, and some that walk at about 0.2 m a second or slower slip off the edge with their first small step and stay.

What the map takes for ground, for a hole and for an obstacle:

- The ground that carries the body is the nearest floor within its radius that is not below its feet, or else the
  nearest one in height. The stand is the centre of an accepted cell on that ground, so never one on a floor below the
  edge, also where that lies little more than a step below. Only where steps lead around a corner down to that floor
  are the two one ground, and the nearest stand can lie on the floor. No step back goes down by more than a step there
  either, so a body whose straight way ends in such a drop has no way back. Along each axis the stand is at most two
  radii and one and a half columns away. At an inner corner it is on the nearer side, and at an outer corner diagonally
  inside.
- The captured columns check the way. Each column that the footprint touches holds ground for the body or is a hole. An
  empty column is a hole, because the steep side of a cliff leaves its columns empty. A column with ground farther
  below is one when the space over that ground is free up to over the head of the body, or when what covers it ends below
  the feet, as an overhang does, and nothing above has a top to stand on.
- A wall that reaches above the scan leaves its columns empty too, or with no more than the floor of a room below. A body
  that it refuses therefore goes back as from an edge, always on its own side. A wall or a roof whose top the scan shows
  is no hole.
- What already blocks a part of the footprint, such as the column of a wall beside the edge, may not come nearer. There
  is no way through a wall, a closed area or a block that is closed for not being loaded, none up more than one step,
  and none over a gap that the footprint does not reach across.
- A column counts as ground when its middle is, so the real edge can lie up to half a column beyond the last one, and at
  a corner along both axes at once. The way back therefore begins up to the radius beyond the ground that the columns show
  and half a column more along each axis.
- Where the columns of a cell on the way have room for the body and the bake accepted no stand, something hides that no
  column shows, such as a wall thinner than a column. No way leads through that cell. A cell beside a step or an edge
  is no such cell, because these take stands too and the columns show them. A thin wall right beside the edge can leave
  no such cell. The live shapes then stop the body, and the mover says `Unreachable`.
- Over pieces such a route also relies on the blocks around its start, within three radii and four columns along each
  axis. When one of them goes, the mover plans anew or waits.
- The mover steers only to where the body keeps its feet on the ground. One step at a run can reach past an edge where
  one at a walk does not, so beside a crease of the edge a body that runs can hear `Unreachable` where a walking one
  comes back.
- Without such a stand the answer stays `Unreachable`, as on a ledge that is narrower than the body, also when the floor
  below has one. It also stays when no route leads from the stand to the goal. The body then keeps its place.
- Some places beside a wall have no way back, because the wall takes the stands in reach, and from a few the way ends
  before the stand with `Unreachable`. With cells of 0.5 m and more that can be so at any edge, with smaller ones where
  a ramp ends beside a wall. With cells of 0.5 m and more the straight way can also cross the hole at an inner corner
  and end so. Near the rim of a ramp that is almost too steep to stand on the bake accepts few stands, whatever the
  cells. With cells of 1 m and a slope above 40 degrees a body beside a wall can go back although no edge is near.
- The legacy controller lets a body sink at an edge. Up to about 0.1 m above the height of a step `AllowsSegment` then
  takes such a body for one that stands on the floor below, so it has no way back.
- A start that is refused for another reason, close to a wall or in a narrow gap, stays refused, also on a steep slope.
  Only within one column more than the radius of an edge it goes back too, because the way from the edge leads through
  such places.
- `AllowsSegment` and `FindStands` answer as before, so nobody stands, meets or begins a charge there.

The constructors without options use `RouteApproachOptions.Default`, which keeps every behaviour above.

`CarryThroughStraightRuns` keeps full pace along a straight route run. A cell route puts a waypoint on every cell
centre, and the strict accept radius makes the body land on each one, so a plain walk loses pace at every centre.
When the active waypoint is a collinear pass-through closer than one tick of travel, the driver aims at the end of the
run instead, and the follower consumes the waypoints it passed, through
`PathFollowConfig.ConsumePassedCollinearWaypoints`, which the option turns on. A corner, a reversal, a layer change, a
hop, waypoint 0 and the final waypoint are never carried past, so every mandatory turn is still landed on. A carried
step the guard refuses falls back to the active waypoint. A caller can also turn on
`ConsumePassedCollinearWaypoints` in its own `PathFollowConfig` without the option.

Ground-only steering checks the water at the predicted landing, including the near-field shortcut and final
stop. The depth check uses the same physics origin as the movement step, so a wading body holds on shore
even when the swim-entry threshold falls between two representable world heights.
`SteerWhileSwimming` steers a swimming body along an aquatic profile, from `PhysicsNavBake.BuildProfile` with
`GroundProfileOptions.Aquatic` or a baked `NavBakeProfile` with `Aquatic`. The `GroundNavigation` constructor throws
`ArgumentException` naming `options` when the profile is not aquatic. The planner constructor trusts its caller.
With the option:

- An unrelated airborne body that is not swimming, and a committed body, stay `Suspended` before `InRange`.
  An active proved Contact Drop owns its airborne traversal.
- A swimming body is also `Suspended` before `InRange` while it settles: when the context has no medium, the medium at
  its feet is not water, or its feet lie farther than `max(StepHeight, 1 mm)` from its float line
  `WaterSurfaceY - SwimSurfaceSubmersionFraction x 2 x CapsuleHalfHeight`. A body that fell into deep water holds
  until buoyancy brings it back into the band, as an airborne body holds until it lands.
- A settled swimmer follows the route with its real feet. When `CharacterMovement.ResolveSwimming` says the tick
  swims, the travel bound is `SwimSpeed x max(0, zone scale) x SpeedScale x dt`, so a swim tick lands on a waypoint
  rather than overshooting it. Otherwise the bound is the walk or run bound above.
- A step is admitted when its prediction stands grounded and not swimming, or swims, and the segment guard allows it.
  A prediction that is airborne and not swimming, such as a shallow exit that would fall, is refused with zero input.
- The option combines with `CarryThroughStraightRuns`, so a swimmer also holds full swim pace on straight runs.

`StraightenRoutes` walks a body straight across open ground instead of along the grid's 45 and 90 degree staircase.
Both constructors wrap the planner, so each `Complete` or `Partial` route is straightened once when it is planned, and
an `Unreachable` route passes through unchanged:

- From the body's feet, the scan keeps the farthest `Walk` waypoint on the anchor's layer whose centre line and both
  side lines pass the segment guard, drops the waypoints before it, and repeats from the kept waypoint. The side lines
  sit just under half a cell either side of the centre line, so the cells beside a shortcut are proven too.
- Waypoints are only dropped, never created or moved. Every kept bend is a cell centre the body still lands on
  exactly, and the route keeps its status.
- The final waypoint, both ends of a hop and both ends of a layer change are always kept.
- Feet heights come from `NavGrid.RestingHeightAt`, with raw surface fallback when no resting field is set. A route
  over heightless cells, as on a `NavGrid.FromWalkable` grid, stays raw.
- The side lines cost shortcuts beside walls and fences, where the staircase remains.
- One plan costs at most one three-line guard check per raw and kept waypoint. The ground guard walks the directed
  grid edges and tests the swept footprint against captured columns. Each footprint row skips columns outside a
  conservative band when the numeric bounds allow it. The full rectangle is available as a fallback, and every
  remaining candidate uses the same exact footprint and column checks in row order.
- When the guard refuses a step on a straightened segment, the body holds `Following` with zero input for that tick
  and the route is replanned once on the raw cell route. The plan after it straightens again. A refused step on a raw
  route holds as without the option.

The option combines with `CarryThroughStraightRuns` and `SteerWhileSwimming`. Player routed walk-up gets it through the
same driver and `PlayerPathMovement`.

`Stall` latches `Blocked` when a routed body stops making ground. `RouteStallOptions(windowTicks, travelMetres)` takes
a window of 1 to 65,535 ticks and a finite positive travel, validated with the same messages as
`DirectApproachOptions`, and has no engine default. With the option:

- Every tick that returns `Following` or `WaitingForPath` is counted, except the hold for a zero travel bound and the
  wait for a [turn to plan](#movers-that-take-turns-to-plan). A refused step, a refused straightened step, a zero offset
  waypoint and an exhausted partial route waiting on its cooldown all count. `Suspended`, `InRange`, `Unreachable` and
  `UnsupportedTransition` count toward nothing, and the last two return as without the option.
- A window of `N` ticks spans `N` intervals between `N + 1` counted samples. When accumulated horizontal feet travel
  across the last window is under `TravelMetres`, that tick returns `Blocked` with zero input, so a window of 15
  latches on the 16th counted tick.
- A latched `Blocked` holds until `InRange`, `Reset` or a change of target shape, range or capsule, which unlatches on
  the tick it happens. `InRange` also clears the window. A replan, a straightening fallback or a target translation
  does not.
- A body rooted for good, with a zero travel bound, never latches, so ending that hold stays the game's rule, as with
  `DirectMoveToRange`.
- A body whose travel bound per tick is under `TravelMetres / WindowTicks` latches while it walks, so pick the travel
  against the slowest pace the body walks at.
- With `StraightenRoutes`, a refused straightened step is one counted tick of zero travel and the raw replan moves, so
  the fallback alone never latches. A raw step the guard keeps refusing latches within the window instead of holding
  `Following`.
- The ring holds `WindowTicks + 1` samples and keeps a rolling sum of interval lengths in constant time.
  A route reversal cannot cancel its own motion. Storage is allocated once and a warmed tick allocates nothing.

Both adapters treat `Blocked` as idle, so a caller maps it to its own give-up rule.

`OrdinaryMovementRegistration.ApplyRuntimeStatics` changes live collision and support without changing the
authored graph, planner, routes, profile compatibility, `NavBakeSources`, `NavBakeIdentity` or KENB bytes. A route
can still lead through a runtime wall while the body travels toward it and collision stops it. `Stall` measures
that actual travel and latches `Blocked`. After sanctioned removal, call `MoveToRange.Reset` to resume a
latched follower. Dropping a route, replanning or returning home remains the caller's policy. No runtime navigation
overlay or automatic detour is supplied.

A body crossing between wading and swimming can hold `Suspended` for a tick while the core lands it. The aquatic
profile's own limits, including the deepest-contact clearance limit and the bank edge budget, are described under
Aquatic profiles above.

`NpcGroundMovement.Step` and `Hold` call the shared `GroundMoveContext` once. A consumer publishes the returned
state once per simulation tick and rechecks current shape reach after the step. The adapters contain no NPC
brains, archetype values, target-facing rules, action queue, combat rules or server-side player following. The game
chooses nominal ranges, target validity, cancellation and any server tolerance, and applies that tolerance once
at its authoritative boundary. Shape kind, dimensions, box yaw and range changes reset internally. A changed
immutable profile requires a new `MoveToRange` instance. Call `Reset` for a target identity change, teleport,
manual input, target death or invalidity, or cancellation. The strict `AcceptRadius` cap can hold at float
resolution, including when the caller supplies zero. The profile must match radius, half-height, slope and step
for the tuning it serves. A Legacy graph lets walk and run pace and climb pace differ. A Contact graph compares every
retained tuning field, including climb pace, and its walk pace, run pace and air momentum can differ only with zero
`MaxDropMetres`. Effect scale is a per-tick input and can differ on either.

An NPC keeps the physics world, providers, tuning, body and target snapshots. The area mask is caller-owned
`uint` policy:

```csharp
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

// These are the game's existing world providers and caller-owned physics lifetime.
IPhysicsWorld physicsWorld = gamePhysics.World;
Func<float, float, float> groundHeight = gameGround.Height;
Func<float, float, Vector3> groundNormal = gameGround.Normal;
Func<float, float, Vector2> clampXz = gameBounds.Clamp;
Func<float, float, float, MovementMedium> medium = gameMedium.Sample;
Func<Vector3, uint> classifyAreas = gameAreas.ClassifyAbsoluteFeet;

var context = new GroundMoveContext(
    groundHeight, groundNormal, physicsWorld, clampXz, medium);
var options = gameNavigation.ProfileOptions;
uint requiredAreas = gameAreas.NpcRequiredMask;
uint excludedAreas = gameAreas.NpcExcludedMask;
MoveTuning npcTuning = gameTuning.Npc;
GroundNavigation profile;
using (PhysicsNavBake capture = PhysicsNavBake.Capture(
    context, options, feet => classifyAreas(feet)))
{
    profile = capture.BuildProfile(
        npcTuning, new NavAreaFilter(requiredAreas, excludedAreas));
}

var follower = new MoveToRange(profile);
MoveState npcState = gameNpc.InitialMoveState;
const float dt = 1f / 30f;

// Run this once for each simulation tick. The consumer owns the current snapshots.
MovementBody npcBody = new(npcState.Position,
    npcTuning.CapsuleRadius, npcTuning.CapsuleHalfHeight);
Vector3 npcFeet = npcBody.Centre
    - new Vector3(0f, npcTuning.CapsuleHalfHeight, 0f);
MovementBody targetBody = gameTarget.BodySnapshot;
ReachTarget target = ReachTarget.Capsule(in targetBody);
RangeSteering steering = follower.Tick(
    in npcState, in npcTuning, in target, gameNpc.NominalRange, gameNpc.Run, dt, context);
MoveState next = steering.Status is RangeMoveStatus.Following or RangeMoveStatus.Dropping
    ? NpcGroundMovement.Step(in npcState, in steering, gameNpc.Run, dt, in npcTuning, context)
    : NpcGroundMovement.Hold(in npcState, dt, in npcTuning, context);
npcState = next;
gameNpc.PublishMoveState(npcState); // one publication for this tick
MovementBody acceptedBody = new(npcState.Position,
    npcTuning.CapsuleRadius, npcTuning.CapsuleHalfHeight);
bool acceptedReach = ReachGeometry.Within(
    in acceptedBody, in target, gameNpc.NominalRange); // game applies tolerance once on authority

// When target identity, teleport, manual input, target death or invalidity, or cancellation changes:
follower.Reset();
```

The capture can be disposed after `BuildProfile`. The profile owns its immutable navigation data. The game
still owns `context`, `physicsWorld`, static providers and their sequential lifetime for each live step.

For a client path, use the predicted simulation state for geometry and the render state only for presentation.
`PlayerPathMovement.Command` uses the engine camera basis where yaw zero faces world negative Z. It sets
`ScaleSpeedByAxis` true, `Jump` false and `FaceCamera` false. `CharacterMovement.CameraRelativeDir` reports the
unit world heading represented by the axes. The actual step consumes the preserved axis fraction through the
ordinary command path. `run` remains caller-owned. Every stopped, unknown, unsupported or nonfinite request is a
finite idle command. A nonfinite camera yaw is encoded as zero, and a finite direction longer than one is clamped
to unit length before its fraction is projected into the camera basis.

```csharp
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.NetWorld;

WorldClient client = gameClient; // connected normal WorldClient
MoveTuning playerTuning = gameTuning.Player;
GroundNavigation playerNavigationProfile = gameNavigation.PlayerProfile;
GroundMoveContext gamePlayerGroundContext = gameWorld.PlayerGroundContext;
MoveToRange follower = new MoveToRange(playerNavigationProfile);
const float dt = 1f / 30f;

// These flags and the manual command are caller-supplied game state.
bool manualInputWins = gameInput.ManualMoveActive;
MoveCommand manualCommand = gameInput.ManualCommand;
bool automationCancelled = gameTarget.Cancelled || gameTarget.Dead || !gameTarget.IsValid;
MoveCommand command;
if (manualInputWins)
{
    follower.Reset();
    command = manualCommand;
}
else if (automationCancelled)
{
    follower.Reset();
    command = PlayerPathMovement.Command(
        new RangeSteering(Vector2.Zero, RangeMoveStatus.InRange), false, gameCamera.Yaw);
}
else
{
    // Automated branch. It is mutually exclusive with manual input and cancellation.
    PlayerMoveState predicted = client.LocalPredictedState;
    MoveState body = predicted.Move; // absolute capsule centre for this tick
    MovementBody bodyShape = new(body.Position,
        playerTuning.CapsuleRadius, playerTuning.CapsuleHalfHeight);
    Vector3 bodyFeet = body.Position
        - new Vector3(0f, playerTuning.CapsuleHalfHeight, 0f);
    ReachTarget target = gameTarget.CurrentShapeSnapshot;
    bool observedReach = ReachGeometry.Within(
        in bodyShape, in target, gameTarget.NominalRange);
    var input = new PlayerPathInput(gameCamera.Yaw);
    RangeSteering steering = follower.Tick(
        in body, in playerTuning, in target, gameTarget.NominalRange,
        gameTarget.Run, dt, gamePlayerGroundContext, input);
    command = input.Command(in steering, gameTarget.Run);
}

client.SendInput(in command); // exactly one normal submission per simulation tick

PlayerMoveState presentation = client.LocalRenderState;
gameAvatar.DrawAt(presentation.Move.Position); // presentation only
```

The game owns target identity and validity, nominal range, run choice, cancellation and the authoritative
server reach check. Player automation emits ordinary client commands, and the authority simulates those commands.
There is no server-side player following or action queue. A server consumer reads the authoritative body, applies
its game tolerance once, and decides whether an action is still legal. Missing capture columns and exact outer-edge
misses stay blocked. Issue [#1233](https://github.com/APKiwiOrg/KhaozEngine/issues/1233) remains an open adoption
prerequisite for steep meshes and filtered ground. Issue [#1238](https://github.com/APKiwiOrg/KhaozEngine/issues/1238)
is resolved by the reconciled `PhysicsColumnProbe` representable-progress fix. This package has no full Hollowmere
proof or fix and makes no consumer adoption or release-tag claim.

## Route-free approach

`DirectMoveToRange` steers a body toward exact shape range without a planner. It shares `MoveToRange`'s exact reach,
travel bound, closest point and stop ring code, and returns the same `RangeSteering` for `PlayerPathMovement` and
`NpcGroundMovement`. It never steers a swimmer: a swimming body is not grounded, so it stays `Suspended`. The driver
has no graph guard and the core does not collide a swimmer, so a direct swim approach could pass through props at the
waterline. Steer swimmers with `MoveToRange` and `RouteApproachOptions.SteerWhileSwimming` on an aquatic profile.

```csharp
public sealed record DirectApproachOptions
{
    public DirectApproachOptions(int stallWindowTicks, float stallTravelMetres,
        int approachWindowTicks, float approachGainMetres);
    public int StallWindowTicks { get; }
    public float StallTravelMetres { get; }
    public int ApproachWindowTicks { get; }
    public float ApproachGainMetres { get; }
    public float MaxDropMetres { get; init; }
}

public sealed class DirectMoveToRange
{
    public DirectMoveToRange(DirectApproachOptions options);
    public RangeSteering Tick(in MoveState body, in MoveTuning tuning, in ReachTarget target, float range,
        bool run, bool targetMoves, float dt, GroundMoveContext context);
    public void Reset();
}
```

`DirectApproachOptions` takes a stall window in ticks with a travel distance and an approach window in ticks with a
reach gain. There are no defaults. Windows are 1 to 65,535 ticks and distances are finite and positive, otherwise
the constructor throws `ArgumentOutOfRangeException`. A window of N ticks spans N intervals between N + 1 counted
samples and is first eligible on the (N + 1)th counted tick. When either window shows too little progress the driver
latches `RangeMoveStatus.Blocked`, which both adapters treat as idle. The sample ring is allocated in the
constructor, so steady ticks allocate nothing.

`MaxDropMetres` is an opt-in drop allowance, finite and not negative, default zero. Zero keeps the strict rule: a
step whose preflight leaves the ground is refused. A positive allowance admits such a step when the predicted fall,
settled on a copy through the live context with zero input as the following `Suspended` ticks will, lands grounded
and not swimming with its feet no more than the allowance below the current feet. Props, slopes and water answer
through the same core as the walk. A landing at wade depth is admitted. A step decides swimming from its starting
feet, so the landing is also refused when one more zero-input step from it would start swimming. A fall that starts
swimming, sinks past the allowance, or has not landed within 256 settle steps is refused as before. The step-off
tick is `Following` with the admitted command. The airborne ticks after it are `Suspended` and count toward neither
window. After landing the approach resumes, and the drop's travel counts as progress from the first grounded tick.

Each tick validates like `MoveToRange`, then returns `Suspended` for an airborne or committed body, `InRange` when
the current body already passes `ReachGeometry.Within`, and `Blocked` while a block is latched. Otherwise it requests
bounded travel toward the closest horizontal point of the target, preflights the step on a copy through the live
context, and shrinks it with the same certified-or-live stop ring interval search. Keep range and target shape constant for a walk, and call
Reset to start a new one.

```csharp
var approach = new DirectMoveToRange(new DirectApproachOptions(
    stallWindowTicks: gameApproach.StallTicks, stallTravelMetres: gameApproach.StallMetres,
    approachWindowTicks: gameApproach.ApproachTicks, approachGainMetres: gameApproach.ApproachMetres)
{
    MaxDropMetres = gameApproach.DropMetres, // opt-in, zero refuses every drop
});

// Once per simulation tick while the walk is active.
RangeSteering steering = approach.Tick(
    in body, in playerTuning, in target, gameTarget.NominalRange,
    gameTarget.Run, targetMoves: gameTarget.IsBody, dt, gamePlayerGroundContext);
if (steering.Status == RangeMoveStatus.Blocked)
    gameTarget.EndWalk(); // game policy, the latch holds until InRange or Reset
command = PlayerPathMovement.Command(in steering, gameTarget.Run, gameCamera.Yaw);
```

Differences from a typical game-side walk-up rule:

- Direction uses the closest horizontal point of a box rather than its centre. For capsules and points they are the
  same. A box approach reaches its near face sooner.
- The final fraction comes from the shared float interval search against exact reach, not from a minimum fraction, so a short last step
  cannot stall or overshoot.
- A step that would leave the ground or start swimming is refused and counts toward the stall window, so a walk off a
  ledge or into deep water ends `Blocked` instead of falling or swimming. A step decides swimming from its starting
  feet, so a grounded step is also refused when its landed feet are past the swim-enter line, and a walk down a
  sloped shore into deep water ends `Blocked` too. Set `MaxDropMetres` to drop off a ledge, prop top or deck edge
  within that depth and land without swimming instead.
- A zero travel bound, such as a rooted body, counts toward neither window, so a rooted body holds without ending its
  walk. Airborne and committed ticks return `Suspended` and also count toward neither window.
- `InRange` clears both windows, so a followed body that moves away starts fresh windows.
- Stall travel sums horizontal feet travel across counted intervals, so a reversal cannot cancel its own motion.
  Direct approach still separately checks reach-distance gain for a static target.
- `Blocked` stays latched until `InRange`, `Reset`, or a change of target shape, range or capsule geometry. End the
  walk on the first `Blocked`.
- A change of target kind, shape, yaw, range or capsule geometry resets the windows. A change of `targetMoves` clears
  only the approach window. The driver holds no target identity, so replacing the target with another of the same
  shape needs `Reset`.
- Pass `targetMoves` true for any body target, such as a creature or player, and false for static objects and points.
  A moving target disables the approach window.
- Call `Tick` exactly once per simulation tick, since the windows count ticks.

The driver has no wall following or local avoidance. It walks straight and reports a stall.

## Explicit framed motion and profile identity

`ExplicitMovementProfile` identifies `contact-shell-footprint-swim-v1`. The
[phase 4b handoff](../docs/design/CONTACT-CONTROLLER-PHASE-4B-SWIMMING-HANDOFF-2026-10-11.md)
uses #438 shell solids and certified footprint support for explicit land motion, with swimming's
full-body medium and route proofs. The fingerprint includes `MoveTuning.FootRadiusFraction` (default 0.5),
vertical placement offset 0.001 m, handoff recipe version 1 and route-proof recipe version 2.
Grounded arrival at Hold and destination uses the shared 3D 1 mm sphere. Swimming retains its
horizontal 1 mm and surface-contact vertical tolerances.
Earlier `f3-full-capsule-v1` proofs cannot certify this behavior. It also includes all
positional MoveTuning inputs, water capability and launch tuning, area masks, captured boundary identity,
probe cadence and budget, finite resolver limits and versions, engine version, and ordinal-sorted
semantic source digests. Supply every query/clearance, shore-policy and actual route-cost dependency
through NavBakeSources. No new route-cost control is added. Profile construction snapshots those
inputs. Local leases, physics handles and frame epochs never enter the fingerprint.

The profile's supplied water policy governs. `MoveTuning.Water` must be default or identical to that policy.
Both defined `Controller` values produce the same explicit fingerprint. Undefined selectors refuse.
Construction validates the selected foot geometry and every explicit kernel requirement, including positive
gravity, maximum fall speed and swim-enter depth fraction. Default foot and water inputs retain their fingerprints.
Ordinary runtime selection is implemented in phase 5a, released in 20.37.0. Navigation doors validate Contact
configuration, refuse aquatic selection for #1389 and require a leased capture basis for ground construction.
Ordinary contact ground profiles prove each captured surface at its certified resting anchor. The anchor must keep
its raw surface's ownership band, fit captured headroom and pass both raw and resting area footprints. Placement and
Hold require grounded `Advanced` outcomes within the shared 3D 1 mm sphere. Directed edges and Stair links use the
same wet unit-pace proof binding and read every movement outcome. WadeOnly and SurfaceSwimmer omit swim-deep ground
nodes, DryOnly omits wet nodes, and Unknown water refuses the candidate. Fresh grids expose admitted anchor feet Y
through `NavGrid.RestingHeightAt` while raw heights still define layers, areas and candidate links.
The bake owns separate source and proof bindings for each profile, preserving the context's cached runtime binding
and borrowed view. Its full outward query envelope must fit the ordinary served scope. Every anchor, placement and
step takes a fresh lease, and a non-Known anchor query or changed physics, environment or frame basis throws without
publishing a partial graph. Phase 5b ground navigation, KENB format 2 and public runtime `Validate` are released
in 20.39.0. Contact aquatic navigation, footprint-only seeds and public explicit bake profiles remain deferred
to [#1389](https://github.com/APKiwiOrg/KhaozEngine/issues/1389). The frozen v1 fingerprint and legacy bake bytes
are unchanged. Native G1b and the remaining adoption gates stay open. Local timing in the
[5a proof](../docs/verification/2026-10-13-contact-controller-phase5a-cost.md) and the
[5b cost record](../docs/verification/2026-10-14-contact-controller-phase5b-cost.md) does not establish the
hosted cost gate.

`GroundMoveContext.StepExplicit` uses that profile's actual cadence and tuning with the existing
explicit locomotion kernel. The context must name the exact captured movement query view. A second
view of the same source does not qualify. The caller owns the MovementQueryLease and retains it
through pure state publication. Legacy terrain and medium delegates are not consulted.

`ProbeExplicitMotion` consumes the same step and reports a local directed-motion proof. Only Proven
has an End state. Blocked is a local edge result, not globally unreachable. Query refusal, a changed
frame and budget exhaustion retain their own outcomes and expose no state prefix. Area permission,
complete search scope and native bake/seam certification remain the navigation producer's work.
This API adds no native sampler, tiled bake or legacy bake-format change. Adoption still waits on
[#1334](https://github.com/APKiwiOrg/KhaozEngine/issues/1334) support cost,
[#1347](https://github.com/APKiwiOrg/KhaozEngine/issues/1347) hidden support and
[#1344](https://github.com/APKiwiOrg/KhaozEngine/issues/1344) small bodies. Generic tests cover dry and
surface motion, a live wall, exact-view matching, refusal after earlier steps, all tuning inputs,
semantic-source order and synthetic adjacent-frame equivalence. Real native adoption remains G1b.

## Certified movement and publication

Every sharp and terrain Drop proof, launch preview and continuation executes the same
`PlayerMovementPublication` policy from Locomotion. Publication is part of each step, including the next
slice's input. The follower still matches the actual supplied body exactly. Rounding only its saved expectation
would certify a trajectory the authority never ran. Position error alone cannot establish agreement because
publication can change carried velocity while leaving position identical.

Player hosts execute `EffectiveMovementBinding.StepPlayer`, or NetWorld's `PlayerMoveSimulator`, with the same
`PlayerPathInput` command used for preview. World-space Drop hosts use `StepPlayerTowards`.
`NpcGroundMovement.Step` applies this policy during certified Contact `Dropping`. Ordinary creature and NPC
steering keeps the raw full-precision contract. No arrival, footprint, roof, raw-layer or proof-budget rule changes.

Every Contact bake identity contains the engine-owned `engine/player-publication` source digest. Consumers must
rebake, including Contact profiles with Drops disabled. An older policy returns `SourcesChanged` even at the same
engine version. Callers supply their own source digests and must not supply that reserved label. Frozen KENB
formats still decode with their original layouts. Legacy-only identities keep their ordinary engine, source and
profile checks, with no player-publication source row.

## Internal terrain descent evidence

With `CaptureTerrainDescentEvidence` enabled, `PhysicsNavBake.Capture` retains immutable physical evidence beside
ordinary `PhysicsNavColumns`, including exact installed face geometry, source adjacency, classified column
references, complete coverage or known emptiness, and original raw surface addresses. It observes the column
probe's real rays to bind the original ordinal and raw height bits.
The optional `IPhysicsStaticEvidenceRaycast` capability retains the actual selected installed leaf from that same
ray. Jolt supplies the selected mesh triangle's feature within that leaf. Curved raw surfaces bind to their represented
primitive identity without a fabricated plane or a slope-normal filter. Curved geometry inside a descent corridor
still refuses certification conservatively, while an unrelated curved prop does not abort capture.
Analytic faces retain both the installed mesh owner and the canonical field owner. Selected support must match
the latter and the captured canonical feature geometry, while physical installation provenance remains intact.
The evidence retains represented coordinates and can include faces whose authored bounds touch the capture
aperture within the audited drift. Candidate bounds, containment and canonical selection use the returned ray
point reconstructed in absolute coordinates, since a float rebase round trip can shift it from the requested
anchor. Every predicate below uses exact rational arithmetic over captured coordinates.

With exact analytic terrain, the source selects each analytic triangle at its float centroid and every
represented vertex must be an exact member of that triangle. At a raw ray point shared by analytic triangles,
capture collects every upward containing face at the exact selected height. Those faces must form one incident
component through source-certified positive shared edges, with no duplicate identities or positive-area
overlaps between any pair. Point-only neighbours can join through other members of the fan, but a shared point
alone never certifies an edge. Capture then binds the field's canonical `Describe` member within that
component. Missing canonical identity, disconnected owners and gaps separating the incident component refuse.

A capture is mixed when any analytic triangle in the bake aperture reports positive authored drift. A mixed
capture keeps two frames apart, and each gate reads one of them.

- Physical gates read represented geometry only. They are cell clipping, classification and coverage, the
  observed ray with its primitive or triangle witness, the raw fan of upward represented triangles at the
  returned ray axis and the witness's exact represented height, and the published face ordinals.
- Authored gates read authenticated authored features only. They are the field's canonical selection at the
  ray axis, the endpoint fan, the path intervals and every path event.

Independently packed leaves are the reason. Each leaf displaces a shared edge or vertex by its own amount, so
represented neighbours can overlap or part by up to their audits where the authored surface is continuous, and
a represented triangle can turn vertical or reverse while its authored face still supports. An authored
property decided from represented or rounded coordinates refuses valid captures. A physical property decided
from authored coordinates accepts a hit that never happened.

Two steps cross the boundary, and both go through the authenticated vertex correspondence.

- Identity is one step for every analytic triangle of a mixed capture, whether retained or acquired for a
  path. The installed owner and feature address select candidate keys through `IMovementAnalyticCaptureSource`.
  Every candidate must resolve to a valid feature, and exactly one key must match the represented vertices
  through one vertex correspondence within that leaf's audit. A zero audit therefore requires exact vertices,
  in any installed order. The field selector is never asked for identity here, because a float centroid can
  round onto an edge shared with a neighbour.
- The barycentric map carries the represented ray point onto its witness's authored triangle. The mapped
  point lies within the witness audit of the ray axis in XZ.

In a mixed capture, triangle ray evidence binds by static handle, leaf and feature before capture collects the
raw fan. A rounded hit distance can be identical for triangles at different exact heights. With leaf-only
evidence, capture requires a unique upward triangle in the selected leaf intersected by the cast. A second
candidate refuses with `RawAssociationAmbiguous`. A triangle identified by its feature stays in the fan
when rounding puts the returned point just outside its exact projection. Other members must contain the
ray axis at the exact height of the witness plane there.

The mixed raw fan must hold analytic triangles of one canonical owner with distinct keys. It need
not be edge connected or free of overlap, because those are authored properties. Every member at the
witness height must have an authored face that can support and must
reach the canonical face on its own. Coincident represented leaves therefore bind only when each belongs to
the same continuous authored surface. An authored face can support when it has an upward source-certified
normal and nonzero exact XZ area. A member whose authored face cannot support refuses the capture with
`RawAssociationAmbiguous`, even when another member at the same point could bind. The published ordinal moves
from the observed triangle to the canonical member only when that member is in the raw fan and every member
has reached it. A represented vertical face can still connect an authored path, because path faces are
authored and never observed by the ray.

The field's `Describe` result decides nothing until it is confirmed. The inventory must resolve its key to a
valid feature with the same key, owner, certified normal and vertices, in any vertex order. Any difference, or
a key the inventory cannot resolve, refuses with `IdentityUnavailable`. Only the confirmed feature then
decides whether the endpoint can support, whether it contains the ray axis, and the endpoint height. The
endpoint fan holds every supporting authored face that contains the ray axis at that height. An installed row
that carries the confirmed key is compared with the confirmed feature before any of those tests can drop it,
and a different owner, normal or triangle refuses with `IdentityUnavailable` whatever the row's audit. The fan
must certify as one incident component under the exact-capture rules and contain that row.

A member reaches the canonical face directly when the endpoint lies inside the bake aperture and its authored
triangle contains the ray axis at the endpoint height. Otherwise capture follows the straight authored segment
from the member's mapped point to the ray axis. A second static query on the same lease covers the member's
audit in XZ and all finite heights, and each candidate's own audit governs admission. The member's triangle
must return exactly once, with the same represented coordinates and winding from any starting vertex and the
same authenticated feature. Each crossing along the segment requires a certified authored fan of the member's
canonical owner, and the last fan must contain the canonical face.

These additional faces participate only in the path proof. Across a bake, the path queries can visit
at most `MaxLayerCells` features before capture refuses with `CapacityExceeded`.
Every callback consumes one path visit, including triangles outside the registration's fixed analytic
selection. Only selected triangles bind to installed feature addresses in this query. Rows on other handles
and rows that are not triangles cannot be authored faces of the field, so they never enter an authored fan.
The raw binding retains the bound represented witness with a separate canonical key, or the proved canonical
member itself when it is in the witness's exact-height raw fan. Both evidence layouts store the represented face
ordinal, and encoding 6 also stores the separate canonical key. The dependency subset keeps that canonical face
when the capture retained it.
`ContactTerrainProfileEvidence` associates admitted original layer/cell addresses with those raw sources, without
looking up a layer by resting-height proximity. Missing capability, source identity, ambiguous raw support or
capacity has a structured `PhysicsNavDescentEvidenceException` reason and status. A refusal within column
capture also reports zero-based `ColumnX` and `ColumnZ`. An inventory or other capture-wide refusal leaves
both coordinates absent. No partial evidence is published.

Capture uses inclusive projected bounds to narrow cell candidates and processes them in original face ordinal
order. Boundary-only touches, vertical faces and zero-area projections remain candidates. The original exact
clip, overlap and source adjacency predicates decide retention. A source may provide a complete adjacency-key
candidate visitation, otherwise capture keeps the all-pairs path. For inputs the original capture already accepted,
the test-only all-face/all-pairs oracle uses the same installation authentication rule and scans independently
for the represented witness and canonical key.
Index arrays and conservative bookkeeping share a checked aggregate byte budget bounded
by `Array.MaxLength`. `IndexStorageExceeded` reports requested and maximum bytes before unsupported storage is
allocated. Existing feature, sweep and proof budgets are unchanged, and so is the reference budget of exact
evidence, where references count against `MaxLayerCells`.

Drifted evidence budgets its represented references apart from `MaxLayerCells`. A packed neighbouring triangle
can clip into a cell as a sliver of positive represented area although its authored triangle has none there.
Every such reference is kept explicitly, with its area classification, because coverage, overlap, height and
obstruction proofs read it. The aggregate limit is `DescentReferenceBudget.ReferencesPerLayerCell` (8) times
`MaxLayerCells`, and one column holds at most `MaxLayerCells` references, so a column's candidate enumeration
and pairwise overlap work stay inside the bound exact evidence already allows. Capture, the subset, the union
and the decoder all enforce both limits and reserve 16 bytes per reference in the checked index byte budget.
Capture and decoding reserve reference storage before growing their buffers. Exceeding either count limit
reports `CapacityExceeded` during capture. Loading a file that exceeds either count limit or the byte budget
reports `Corrupt`. `MaxLayerCells` still bounds captured features and grounded layer extraction.
The factor comes from the 198 drifted captures made by the whole `KhaozEngine.TileWorld.Physics.Tests`,
`KhaozEngine.Movement.Tests` and `KhaozEngine.Server.Tests` suites, run with Jolt as the default backend on macOS
ARM64 at commit `291d23637` plus this encoding. That run includes the 15 Jolt terrain-drop water bakes and a
whole 8,192-triangle region mesh. The worst capture, a 20 by 12 grid of quarter-metre tiles with 480 faces, held
1,515 represented references against 480 with authored overlap, a ratio of 3.16. The region mesh held 12,107
against 8,192, a ratio of 1.48, with the widest column of the run at 70 references. A factor of 8 leaves 2.5
times headroom over the worst measured ratio and equals the geometric worst case of the two-triangle tile
topology, 16 references in a cell with 2 authored ones.
Frozen evidence builds exact raw-address and full-solid interval lookups once. Raw lookup preserves height bits
and the original duplicate ambiguity result. Solid ranges retain every matching Source/Address part, including
roofs outside the aperture. Their queries record only contributing group dependencies. Receipts share privately
immutable face membership, so constructing a worker or candidate receipt never scans the world. These derived
lookups share the checked index reserve and add no persisted geometry bytes.

`ContactTerrainDropCandidates` is pure and deterministic. It retains the fixed source and neighbor order,
ordinary exit suppression, nearest eligible lower column, highest eligible layer, step-band stop and exact
allowance subtraction. Connected steep geometry and the unchanged capsule/cell intersection helper derive its
rasterized fringes and finite reach. Per-body directional band endpoints and a next-admitted-column index remove
repeated band walks. Each ray stops at the first gap in its contiguous dilated band, with only the first downstream
cell included. A later arm of the same connected component cannot bridge an unadmitted apron.
Band endpoints occupy sparse component/cell records, with a checked aggregate limit of `MaxLayerCells` before
endpoint-array allocation. Overlapping components remain ambiguous. Source lookup reads one indexed cell rather
than scanning every component. Numeric index payload is at most 36 bytes per counted record, excluding managed
collection overhead and bounded construction scratch. Exceeding the record limit reports `CapacityExceeded`.
There is no radius-only terrain horizon or universal height-over-slope reach formula.
Gentle slopes receive no terrain extension. Each source still contributes at most eight candidates.

`ContactTerrainDropCorridor` checks exact column coverage over the doubled-radius projection, first physical
obstructions and solid occupancy. The height band tests only ground inside the exact projected capsule, including
its circular caps. `ContactTerrainHeightBand` intersects each violating height half-plane with that capsule
using rational clips and squared-distance predicates. Ground outside that projection cannot refuse solely
through height. The height limits and doubled radius stay fixed. Coverage, single-source identity, overlapping-layer checks, exact ground area, minimum bed
and all obstruction checks retain their whole-cell scope. Foreign geometry below complete ground cannot replace
that ground, and a roof cannot be skipped to reach an allowed floor. Mesh faces are clipped exactly against the ground and vertical body
envelope, including intersections whose original vertices all lie outside that envelope.
The original narrow center corridor, play boundary and highest-launch
descent bound remain composed through `NavDropFootprint`. Geometry supplies evidence, not collision permission.
The internal fresh-bake proof opts in through `ContactNavigationProof.EnableTerrainDescents`. One
`ContactTerrainDropPolicy` authenticates launch, descending support, the bounded lower fringe and terminal Hold.
It keeps the full actual walk/run tuning, original raw target layer, ordinary terminal footprint, 1 mm sphere,
original boundary and 64-slice duration. Selected support binds canonical feature geometry and owner separately
from the ordinary adapter's selector owner, which must remain unchanged after the real source Hold.
A certificate over exact evidence compares the selected support's live authored vertices with the retained
represented vertices, which are the authored ones. A certificate over drifted evidence compares them with the
retained authored triangle instead and requires all three to correspond one to one. Before a tick observes any
support, the policy also requires the live representation of every frozen dependency to equal the retained
represented evidence in absolute coordinates. The dependencies are every face in the columns the transition
projects onto, which includes the selected support and its neighbours, and the complete solid groups those
columns touch. `ContactTerrainRepresentation` reads the installed geometry under its own world lease, because a
movement lease cannot read the analytic statics its view excludes. The read box is the XZ rectangle of the
projected columns over the dependencies' height range, widened only by solid group members outside those
columns. Every projected face touches a projected column, so a face that reaches far beyond them cannot pull
unrelated statics into the read and exhaust its `MaxLayerCells` feature limit. A drifted face must be
found at its retained installed owner, leaf and feature with the same drift and coordinates. An exact face,
which stores no installed address, is matched on kind and coordinates. One read is trusted for the world,
mutation generation, origin and authenticated registration it ran under. Each observed support must carry that
same state. A mutation, rebase or replacement registration triggers a new read on the next tick. A capture is
its own read for the state it captured. A mismatch refuses the attempt, and the route needs a fresh bake.
Live reads refuse a changed installed owner, leaf or feature for drifted evidence. Jolt packs relative to
mesh-wide bounds, so a reinstall can move the represented support after an edit elsewhere in the mesh.
A reinstall or rebase keeps the certificate only while the absolute representation and the required
installed addresses and drift still match. For a custom implementation whose
`IPhysicsStaticEvidence.MayDriftFromAuthored` is false, exact evidence skips the representation read.
The live motion, obstruction, water and landing checks stay mandatory in every case.

Explicit capture/profile flags publish these certified links and retain their evidence in KENB 4. Runtime preview
and following use this same policy, selected by the stored route. Supported alignment and launch preparation stay
reversible. The first accepted command entering descent commits the transition through the supported lower fringe
until the actual body supplies terminal support and a real Hold. Ordinary `AllowsSegment` remains unchanged.

Calling-thread dependency receipts retain only accepted terrain proof reads and their certificate inputs.
The subset includes observed coverage and columns, original raw rows, local faces and complete solid groups needed
by occupancy checks. Other cells are explicitly `Excluded` and a later query throws `DependencyMissing`.
Raw bindings use original captured column ordinals and raw grid heights, never resting-height proximity.
The stored candidates and route facts remove any need for recipe closure or a global steep inventory.
Another tuning or workload needs a new bake. Accepted terrain certificates reconstruct on first use.
