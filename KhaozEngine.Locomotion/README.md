# KhaozEngine.Locomotion

Render-free character locomotion core. `CharacterMovement.Step` is the single movement function shared by the
local controller, the authoritative server sim, and client-side prediction - so local and networked movement
run identical code.

## Movement selector

`MoveTuning` keeps its 30-parameter positional constructor and deconstruction. Three init-only properties
participate in equality, hashing and `with`: `Controller` (default `MovementControllerKind.Legacy`),
`FootRadiusFraction` (default 0.5) and `Water` (default `WaterTraversalPolicy`).

Direct stateful `CharacterMovement.Step` and both `StepTowards` overloads dispatch
`MovementControllerKind.Contact` after resolving the existing camera or world direction. Camera-facing yaw,
run, jump and precise small magnitudes retain their existing meanings. Contact geometry requires a finite
foot fraction in (0, 1], a foot radius of at least 0.01 m and a valid knee-height shell.
A physics world must offer `IPhysicsQueryLeaseSource` and `IPhysicsSupportFootprint`. Null physics supports
analytic-only dry movement. Clamp and dry medium delegates are allowed. A wet point sample refuses with
`MovementCapabilityException` with `PointSampledWaterUnsupported` and
`RequiredCapability == typeof(IMovementWaterField)`.

The position-only `Step(Vector3, ...)` refuses Contact with `StatefulOverloadRequired`,
`RequiredOverload == "CharacterMovement.Step(in MoveState, ...)"` and `RequiredStateType == typeof(MoveState)`. Legacy requires
the default foot fraction and the complete default water policy, including zero surface jump speed.
Undefined selectors throw `ArgumentOutOfRangeException`. Released legacy movement arithmetic is unchanged.
Phase 5a is released in 20.37.0. Network and local heads select the same contact kernel.

Ordinary heads additionally require positive gravity, maximum fall speed and swim-enter depth fraction,
a non-Legacy water policy, registration, boundary and a view implementing `IPhysicsQueryLeaseSource`,
`IPhysicsCapsuleContacts`, `IPhysicsSupportFootprint` and `IPhysicsCapsuleSweep`. A point medium delegate
requires a field. The dry direct path requires only its shell/foot rules and the two physics capabilities
listed above. Legacy rejects contact-only foot and water settings rather than ignoring them.
Public explicit configuration selects contact independently of the selector, uses its supplied water policy,
and accepts tuning water only when default or equal to that policy. Heads reject Contact plus public explicit
configuration as two selections.

## Configuration and capability refusals

The shared selector and binding validators throw `MovementConfigurationException : ArgumentException` for
configuration rules and `MovementCapabilityException : NotSupportedException` for missing capabilities.
Both require `MovementConfigurationRefusal Reason`. Ordinary local, rendering and network heads use the same
reasons for missing physics, registration and boundary. Contact cell factory refusals preserve `ParamName = config`. The network explicit-movement constructor
preserves `ParamName = water` for its Legacy mode refusal, while tuning validation names `tuning`. Configuration refusals preserve `ParamName` when the
original guard named an argument. Existing base catches still work. Messages remain developer prose.
The kernel predicate and shell admission run in their existing order. The first failed kernel predicate
supplies the reason, with nonfinite numbers checked before their domain. Direct dry contact does not acquire
ordinary kernel requirements. The immutable water policy validates itself at construction, so its validity
check inside explicit admission is an internal invariant.

| Reason | Refused rule | Identifiers |
| --- | --- | --- |
| `CapsuleContactsRequired` | Complete shell contacts are unavailable | `RequiredCapability = typeof(IPhysicsCapsuleContacts)` |
| `CapsuleSweepRequired` | Ordinary contact has no certified capsule sweep | `RequiredCapability = typeof(IPhysicsCapsuleSweep)` |
| `PointSampledWaterUnsupported` | A point medium reports water on the dry contact path | `RequiredCapability = typeof(IMovementWaterField)` |
| `QueryLeaseSourceRequired` | Contact physics has no read leases | `RequiredCapability = typeof(IPhysicsQueryLeaseSource)` |
| `StatefulOverloadRequired` | Contact was selected on the position-only overload | `RequiredOverload`, `RequiredStateType` as above |
| `SupportFootprintRequired` | Physics has no complete footprint queries | `RequiredCapability = typeof(IPhysicsSupportFootprint)` |
| `BoundaryRequired` | Ordinary validation has no certified boundary | `RequiredCapability = typeof(MovementBoundary)` |
| `PhysicsRequired` | An ordinary movement head has no physics world | `RequiredCapability = typeof(IPhysicsWorld)` |
| `RegistrationRequired` | Ordinary validation has no registration | `RequiredCapability = typeof(OrdinaryMovementRegistration)` |
| `WaterFieldRequired` | An ordinary medium delegate has no field | `RequiredCapability = typeof(IMovementWaterField)` |
| `ExplicitWaterModeRequired` | Explicit admission receives Legacy water | `ActualMode` |
| `KernelNumberNonfinite` | The first failing kernel number is not finite | `FieldName`, `ActualNumber` |
| `KernelPositiveValueRequired` | A finite kernel field is zero or negative | `FieldName`, `ActualNumber`, `MinimumExclusive = 0` |
| `KernelNonnegativeValueRequired` | A finite kernel field is negative | `FieldName`, `ActualNumber`, `MinimumNumber = 0` |
| `KernelFractionExceeded` | A finite kernel fraction exceeds one | `FieldName`, `ActualNumber`, `MaximumNumber = 1` |
| `KernelHalfHeightBelowRadius` | Capsule half height is below radius | `CapsuleHalfHeight`, `CapsuleRadius` |
| `KernelWadeFractionsUnordered` | Wade end is at or below start | `StartFraction`, `EndFraction` |
| `KernelSwimFractionsUnordered` | Swim exit exceeds enter | `ExitFraction`, `EnterFraction` |
| `KernelSlopeAtOrAboveHalfPi` | Maximum slope reaches or exceeds half pi | `ActualSlope`, `MaximumExclusive` (half pi radians) |
| `LegacyFootRadiusNondefault` | Legacy receives a nondefault foot fraction | `FieldName`, `ActualNumber`, `ExpectedNumber = 0.5` |
| `LegacyWaterNondefault` | Legacy receives a nondefault water policy | `FieldName`, `ActualWater`, `ExpectedWater` (complete default policy) |
| `WaterPoliciesConflict` | Nondefault tuning water differs from the supplied policy | `ActualWater` (tuning), `ExpectedWater` (supplied) |
| `LegacyControllerRequired` | A Legacy binding receives another controller | `ActualController`, `ExpectedController = Legacy` |
| `ContactControllerRequired` | An ordinary binding receives another controller | `ActualController`, `ExpectedController = Contact` |
| `ConflictingMovementSelections` | Public explicit binding receives Contact as a second selection | `ActualController`, `RequestedKind = PublicExplicit` |
| `PhysicsFactoryRequired` | Contact cells have no physics factory | `MemberName = PhysicsWorldFactory` |
| `RegistrationFactoryRequired` | Contact cells have no registration factory | `MemberName = MovementRegistrationFactory` |
| `BoundaryFactoryRequired` | Contact cells have no boundary factory or certified bounds | `MemberName = MovementBoundaryFactory` |
| `WaterFieldFactoryRequired` | A contact cell medium delegate has no field factory | `MemberName = MovementWaterFieldFactory` |

Kernel number domains apply in predicate order: positive radius and half height, half height at least radius,
positive gravity and fall speed, nonnegative movement speeds, jump speed, ground epsilon and step height,
wade fractions in [0, 1] with end greater than start, wade minimum speed scale in [0, 1], swim enter in (0, 1],
swim exit in [0, enter], surface submersion in [0, 1], nonnegative buoyancy, coyote time and jump buffer,
air control in [0, 1], nonnegative air brake acceleration, and maximum slope in [0, half pi).

## Ordinary contact environment

`EffectiveMovementBinding.Ordinary` composes the leased contact controller at zero placement offset.
At certified support placement and publication, Contact converts geometric feet to a capsule centre with
directed rounding whenever the exact centre minus half height would fall below support. Settling and tick
publication share this producer, including
the dry Contact path. World-to-frame analytic support conversion also rounds upward when its exact translated
height would fall below the original world bed. The public explicit composition retains its checked placement offset and the same
non-penetration guarantee. Water membership continues to compare exact feet with the represented bed.
Every supported conversion checks its final numerical displacement against the existing coverage precision
budget, including the exact world-to-frame residual and any final upward increment. The explicit composition's
fixed placement offset remains separate from that numerical error. An unrepresentable pose is unresolved
and holds the input pose and velocity through the normal refusal path. It is never clamped into admission.
Finite geometric coverage error above the existing precision budget reports `MovementAvailability.PrecisionExceeded`.
Contact holds that proposal as `MovementStepOutcome.PrecisionRefused`. Unresolved evidence, stale queries and
frame failures retain their environment-refusal outcomes.
Unsupported integration and speculative body queries retain their nearest centre mapping. A falling body
does not receive a support lift when a tiny vertical integration cannot change its represented feet.
The static installer publishes fixed authored provenance in `OrdinaryMovementRegistration` under its source read lease,
with a finite `OrdinaryMovementExtent`, inclusive feature ranges and authored `MovementSupportKey` owners.
Several pieces may alias one owner. Ambiguous, missing, excluded and stale features refuse binding.
Register excluded statics before publication so their provenance participates in portable identity.
The optional `IPhysicsStaticGeometrySource` marker keeps a registration valid across steps and pure rebases.
Without it, a fresh physics geometry generation requires a fresh registration.

### Analytic support provenance

`OrdinaryMovementRegistration.Builder.WithAnalyticSupport` optionally attaches an immutable
`IMovementAnalyticSupportSource`. It must recognize the exact height and normal delegates through `Matches`,
including their coordinate convention. Ordinary support selection keeps its existing owner, coarse flags
and result. Existing delegates remain valid without provenance.

`Describe` identifies the same authored face the field selects. `MovementSurfaceFeatureKey` contains a source
provenance string, an opaque source address and a part number. `GetFeature` resolves that exact address to copied
triangle geometry and its canonical owner. `AreAdjacent` authenticates both keys and uses source topology,
never height similarity. An unknown address or a field without provenance returns unavailable evidence.
`IMovementAnalyticSupportPin` provides the same facts within an authenticated movement read.

An analytic support source can implement `IMovementAnalyticCaptureSource.VisitCaptureCandidates` to supply
the authoritative key or visit the complete candidate set for an installed owner and feature address. Return
`Known` only for a complete visitation, and return `CapacityExceeded` if the visitor stops early. A terrain
capture with any drifted analytic triangle resolves every analytic triangle against exactly one of those keys.
That includes triangles with a zero audit, which need exact vertices, and intermediate faces acquired to
certify a displaced ray's path. The fixed analytic exclusion set selects handles for these supplemental
lookups. An authored face's certified normal determines its support direction, independent of how an installed
triangle orders its vertices. A capture with exact analytic terrain uses
the original analytic field selector and exact vertex membership. A drifted capture keeps each resolved authored
triangle and its installed owner and feature address beside the represented face. A terrain certificate
compares the live authored vertices with that triangle and verifies that selected support came from the same
world, geometry generation, origin and authenticated registration as its representation read.

`IMovementAnalyticSupportCandidates` optionally accelerates source-topology lookup. A Known visitation must include
every key that `AreAdjacent` could accept. It supplies candidates, never adjacency permission. Consumers still call
the unchanged exact predicate and fall back to all pairs when no complete candidate capability is available.

`IMovementFlatAnalyticSupportSource` optionally certifies a closed absolute XZ rectangle with one exact float
height, `Vector3.UnitY` normal and unchanged analytic ownership. Known promises the matching delegates return
those facts at every represented axis in the rectangle. Sampled endpoints or matching triangle heights alone
are insufficient evidence. Ordinary range approaches use this under a current pin, together with complete
selected-static absence, strictly dry whole-body coverage, successful dry point-operation closure and convex
boundary/scope containment. The proof lives only for the borrowed read interval. Unsupported, wet, obstructed
or refused regions retain the exact movement solver. The tile producer checks every captured triangle in every covered cell, including
cell seams, within the existing dependency-visit bound. It declines missing ground and negative-zero heights.

`IMovementSupportedAnalyticSupportSource` additionally captures an immutable `IMovementSupportedGroundRegion`.
The region retains the producer's exact triangle selection, boundary ties and float evaluation order, with
height and normal bounds over its complete rectangle. Ordinary arrivals require walkable normals throughout
and a height span inside the existing legs band. They reuse the same selected-static and dry-medium certificate
as flat arrivals, with one evidence capture, then run the shared contact kernel against the captured ground.
Each trial keeps the ordinary rounded substeps, support selection, climb payments, signals and upward capsule
mapping. Actual support footprints and body/shell paths must remain inside the proved enclosure. An unenclosed
query, precision refusal or revoked lease retires the preview before continuing through the live solver.
This includes optional ground-signal look-ahead, even when the kernel consumes its query refusal.
The certificate does not remove the selected physics receiver's own evidence-capture cost.

`IMovementDryTracePointProof` authorizes point sampling only. With a supplied water field, both flat and
sloped trials keep their live segment boundary proofs through `MovementSegmentProof.Medium`, including placement
and descent checks, so each trial takes the decision the live step takes: the shared kernel's trace with its
precision and refusal outcome, or at runtime the capture certificate's answer where
`IMovementWaterBoundaryReachProof` holds. A successful enlarged stationary trace cannot authorize a shorter trace's
success or suppress its precision/refusal outcome. Flat trials use the same constant support and original
height translation in that kernel. Only intrinsic water-field absence retains the flat algebra. No stronger
promise is imposed on existing point-proof implementers, including level water and the tile sampler.
The unchanged initial placement trace is executed once under the captured generation, using the original
stored centre before the kernel feet conversion. Its success is reused only within that immutable interval.

The internal Contact descent witness records selected steep support and first walkable support from Air, Slide
and water handoffs, including support left again inside one tick and recertification after horizontal rounding.
It copies analytic feature identity while the
lease is current. Physics addresses are visible only to an in-lease validator, and no continuity arena escapes.
Its fixed 256-event storage is opt-in and reusable. Overflow, unavailable support and missing analytic identity
have distinct structured statuses and never alter movement. Selected-pose wetness and selected swimming and
water-excursion history accumulate across subsegments. They do not replace a swept water certificate.
This evidence does not enable terrain Drop transitions. Their separate capture and physical certificate remain
required by the [Drop contract](../docs/design/CONTACT-DROP-LINKS.md).

### Runtime statics

Use `registration.ApplyRuntimeStatics` between movement reads to add, replace or remove ordinary stationary
geometry. The complete source must support `IPhysicsQueryLeaseSource` and `IPhysicsStaticMutationSource`.
Existing bindings, contexts and selected views see the change without reconstruction. Every runtime static
blocks and supplies support under the same shape and slope rules as authored geometry, including placement,
overlap recovery, footprint support, ground signals and the solid part of water movement. Legacy sees the same
real statics through its existing selection.

```csharp
var owner = new MovementSupportKey(registration.WorldId, "gate/west");
registration.ApplyRuntimeStatics([
    RuntimeStaticChange.Set(owner, new BoxShape(new(0.2f, 1f, 3f)), Pose.At(gateCentre))
]);
// At a later tick boundary, while no movement read is held.
registration.ApplyRuntimeStatics([RuntimeStaticChange.Remove(owner)]);
```

`Set` takes an absolute world pose, including after a rebase. Do not subtract `world.Origin`.
It validates and deep-copies all descriptor arrays and compound descendants when the request is created.
Cylinders retain base-aligned physics placement. Unsupported shape classes and mesh children inside compounds
refuse. Rigid orientations retain their supplied bits. Cycles and nesting beyond 32 descriptor levels refuse.
The batch checks conservative installed absolute bounds against the fixed `Extent`, including rounded local
placement, compound composition, unscaled native sphere/capsule radii, hull recentring and both raw and rounded
recentred mesh triangles. A raw vertex envelope alone can miss a native triangle by one float ULP. A bound that
cannot be proved refuses before editing.
Reserve enough volume in the builder before constructing bindings. Tuning-expanded query margins do not
enlarge this admission extent.

One canonical owner names one root static. `Set` is an upsert and an identical Set is still a replacement.
`Remove` requires a live runtime owner. Baked owners and `analytic-ground` cannot be targeted. Duplicate owners
in one batch refuse. Requests execute in ordinal `Owner.LocalId` order, with all removals before all additions.
An empty batch does nothing. A successful nonempty batch advances live `Generation` once.
`GeometryGeneration`, authored provenance, exclusions, `Extent`, semantic digest and environment `Identity`
retain their installation values. Pins track the live registration revision alongside physics and water.

The writer publishes geometry and immutable runtime provenance before admitting another reader. Raw static
edits still invalidate authentication. A raw add before a sanctioned Set cannot be adopted by it, and another
registration on the same source does not adopt the update. Validation failures and backend failures with no
physical write preserve the old state. A partial edit, unexpected revision increment or changed writer origin
poisons the installation. Contact then refuses acquisition and later batches cannot repair it. Rebuild the
installation after such a failure. This API supplies no rollback or character evacuation.

The host collects one complete batch for each effective tick, resolves duplicate events, and applies it before
any movement read for that tick. Matching heads use the same initial construction order, origin, backend,
shape bits, tuning, commands and tick-indexed change history. Batch enumeration may differ. Owner names must
be stable rather than derived from handles or time. Replay must restore historical blocker state before each
replayed tick. Inverse edits alone do not restore the backend's insertion history. No event transport or
rollback timeline is implied. Explicit Remove releases runtime geometry. Disposing the complete world releases
remaining entries, while disposing a baked installer removes only its baked handles.

### Ground and read intervals

Supply ground delegates and a `MovementBoundary.Rectangle` or `MovementBoundary.Circle`. Each physics
frame captures that boundary once in local coordinates with double arithmetic and its configured identity, as
the explicit heads capture `WorldBounds`. Analytic ground samples the same framed delegate as the dry adapters,
`groundHeight(x + origin.X, z + origin.Z) - origin.Y` by default. With `groundSpace: OrdinaryGroundSpace.Frame`,
the delegates receive the original physics-local axes and return local heights and normals directly.
No frame-local operand rounds through absolute float coordinates. The registration's analytic height range
remains absolute in both spaces. Ordinary dry movement equals the corresponding direct framed dry path.
The served query domain includes exterior footprint, signal look-ahead and vertical reach margins,
independently of commands or replay length.
`CreateOrdinaryScope(frame)` returns the same cold scope for that frame. Capture the ordinary boundary
before acquisition, acquire with `TryAcquire`, then use the binding's tick, placement or continuation doors.
Fresh per-tick acquisition is supported. Pass the previous accepted `FramedMovementState` unchanged to
`Step` or `StepTowards` on the new lease. Tick entry validates its frame and carried selection, then
reconstructs canonical selection if the null-hint lease is unready and uses that returned selection.
Carried selections from another world return `EnvironmentInvalid` before reconstruction or producer queries.
Real reconstruction failures still refuse the tick. Already-ready held leases and known-hint leases
keep their selected-state path without another reconstruction.
Direct selected-space queries still require a successful `RebuildSelection` on each fresh null-hint lease,
or the automatic reconstruction performed by a successful tick. Explicit reconstruction and null-selection
tick input remain supported. Holding a lease across ticks excludes physical writes until disposal.
Ground residency holes return Unresolved when a query needs them. Support enumeration always refuses.

`IMovementWaterField` supplies point and complete capsule-path water evidence for a body in physics-local
coordinates and the frame's physics origin. Producers compare `(double)local + (double)origin` with their
absolute geometry exactly, so a point's membership has no rounding band across any surface, bed or lateral face.
`MovementWaterField.Level(worldId, surfaceY, floorY)` supplies an immutable finite bed and strict free
surface over all XZ. The installer's extent supplies its finite resident horizontal bounds.
Finite fields must fit that declared extent. Producers report absolute intervals and contact columns. Pins
convert intervals outward and contact columns to the nearest local value through the captured physics origin,
so a wet point's local interval contains its local feet. Traces add only that contact conversion to the
producer's certified error under the 0.001 m budget. Mutable producers advance `Generation` before changing
answers.

`IMovementDryTracePointProof` is a separate opt-in guarantee for skipping point operations after a known,
completely dry trace. `CanClassifyDryTracePoints` must prove that every valid enclosed feet point has a successful
Known dry classification with speed scale one and no domain or interval, under the same space, origin and
generation. A dry geometric result alone says nothing about point-operation refusals. Fields without this
capability, or whose proof declines the particular region, keep the exact per-trial solver and pacing reads.
Ordinary absence has an intrinsic successful dry point operation. The level field opts in because its valid
point queries use exact dyadic signs and have no precision refusal path. Its trace's independent precision and
capacity checks must still succeed first. Wrappers that alter point availability cannot inherit this guarantee
by forwarding only the inner field's trace or proof.

`IMovementWaterBoundaryReachProof` is a separate opt-in capture certificate for the water boundary question.
`CertifyBoundaryReach` answers `Empty` when no water column lies within the path's directed lateral reach,
`OneFreeSurface` with the shared absolute surface when every column within reach has identical surface bits, and
`Declined` otherwise. The default `MovementWaterReach` declines. An implementer makes four guarantees for every
answer other than `Declined`: every contact its trace can report for the query is free surface, carries its own
column's top as `NominalSurfaceY` and belongs to a column the certificate counted, and every domain of the capture
has one level. It answers only when the capture has at most 256 domains, the lease's distinct-domain bound. A
producer that cannot guarantee all four must not implement the interface, because the certificate would then answer
where the trace must constrain. The ordinary pin finds it by a type test on the supplied field, as it finds
`IMovementDryTracePointProof`, and converts the surface to the frame with the outward rounding its trace applies to
every contact level, so a Known trace's levels equal the certified one bit for bit. Absence keeps its intrinsic dry
trace and is not a certificate producer. `MovementQueryLease` runs the trace's own pre-checks in the same order and
under the same catches before it asks the pin: a usable lease, a ready selection, a valid query in this world and the
skinned path inside the witness. Every failure, a stale pin and a producer exception included, declines, so the full
trace that follows reproduces the trace's own refusal for it. A disposed lease or a foreign thread throws as the trace
does.
A wrapper that forwards only the inner field's trace hides the certificate, and its leases keep the full trace.

Runtime movement consults the certificate at the start of every water boundary proof, after the policy check and
before any coverage buffer is borrowed. An empty reach answers every policy. One free level answers a SurfaceSwimmer,
because every contact is then free surface and skipped and every span carries that one level, so neither closed
water nor the level rule can constrain it. A WadeOnly body is answered when the lowest centre of its path, its start
plus the downward part of its delta, lies strictly above the skip threshold at that level with the 0.001 m error a
Known trace admits at most. The proof and the certificate compute that threshold with one shared helper, so they
cannot drift, and every rounding and flush mode keeps both bounds monotone. The certificate takes the single counted
level, never a maximum over different levels, so it needs no monotonicity across levels. DryOnly uses only the empty
reach. An answer is Known with no normals and a default hit, which every Known full solve gives in these cases, so no
output bit changes wherever the full solve would not refuse. A clean grounded step that moves makes seven boundary proofs:
the placement proof and three that repeat it, then the lift, the traverse and the seat. A SurfaceSwimmer, or a
WadeOnly body whose path stays above its enter line, therefore traces no coverage on a bank or shelf over one level,
and any body traces none on dry ground with no column in reach. Where the full solve would refuse with precision,
numerical, capacity or validation evidence, the step continues past that proof and its later checks decide the
outcome. Point samples, support, shell sweeps, solid contacts, route boundary proofs, frame checks and all
authentication still run. Navigation bake proofs always take the full solve. The bake sets this where it creates its
movement binding, and every proof and fall binding derived from it inherits it, because a refusal there rejects a
Drop link, refuses a terrain Drop or refuses the whole profile bake. Every navigation proof constructor refuses a
binding without it, so a bake cannot forget it. Bakes therefore keep their links, refusals and
exceptions bit for bit, while runtime movement, runtime Drop following included, may continue where a bake refused.

`EffectiveMovementBinding.SampleWaterForPacing(state, queries, out swimming)` reads frame-local point water and
shares the controller's tick-start swimmer classification, including supported footing and the free-surface flag.
Use the returned local interval and the carried local feet for approach settling. This point query authorizes no
motion or placement. A refused point returns its availability with `swimming` false. Movement still requires the
whole-path water boundary proof, answered by the certified coverage trace or by the capture certificate.

Live reads throw `MovementReadException`, derived from `InvalidOperationException`, with a non-nullable
`MovementReadRefusal Reason`. Existing invalid-operation catches keep working. Messages remain developer prose.
Identifiers are nullable when the selected reason does not use them.

| `MovementReadRefusal` | Refused rule | Identifiers |
| --- | --- | --- |
| `EnvironmentPinStale` | Ordinary producer state no longer matches the retained pin | `Frame` |
| `LeaseThreadMismatch` | A lease is used outside its acquiring thread | `OwnerThreadId`, `CallerThreadId` |
| `QueryBindingStale` | A query binding no longer matches its retained identity and frame | `LeaseId`, `Frame` |

An ordinary binding owns a view created from the source when none is supplied. A supplied view is
borrowed after source validation and must represent the registration's selected exclusions.
Dispose the binding after its reads. Owned-view disposal refuses an active read and remains retryable.
`Legacy` creates no view. `PublicExplicit` borrows the supplied context and retains the 0.001 m offset.
`EffectiveMovementBinding.Preflight(tuning, kind)` validates tuning and selection before cell allocation.
Complete factories still validate real views, registration, boundaries and each explicit factory's water policy.
Every binding execution door requires a lease acquired from its environment context and physical view.
Sharing a borrowed view does not make leases from different contexts interchangeable.

The [phase 5a allocation proof](../docs/verification/2026-10-13-contact-controller-phase5a-cost.md)
records the production physics lease, ordinary pin, movement lease plus context release binding and player
read scope independently. Its three bounded rectangular rows allocate only those tokens when warm.
The read-release callback is cached per simulator. Timing is recorded evidence, with no SG-12 verdict.
Ordinary contact ground navigation is released in 20.39.0 through
[KhaozEngine.Movement](../KhaozEngine.Movement/README.md#capsule-checked-ground-profiles), with certified resting
anchors, wet unit-pace proofs, KENB format 2 and runtime binding validation. Contact aquatic navigation,
footprint-only seeds and public explicit bake profiles remain deferred to
[#1389](https://github.com/APKiwiOrg/KhaozEngine/issues/1389).
This navigation composition preserves legacy v1 bake bytes. Current movement transport is generation 15.

## API

Two overloads share one horizontal core (camera-relative WASD axis, normalised diagonals, walk/run speed,
optional steep-terrain wall slide via a ground-normal delegate):

`MoveCommand` keeps its five-argument constructor and its legacy defaults. That constructor and `default(MoveCommand)`
leave `ScaleSpeedByAxis` false. A nonzero player axis made with that constructor, or with `scaleSpeedByAxis: false`,
is normalized to full speed and still uses the legacy dead zone. The
six-argument constructor opts into `ScaleSpeedByAxis`: the nonzero axis length becomes a speed fraction clamped to 1,
including fractions below that dead zone. Nonfinite precise axes or yaw request idle. Both choices feed the same
movement core, and the old default remains unchanged.

- **`Step(Vector3, in MoveCommand, float, groundHeight, in MoveTuning, groundNormal?, medium?) -> Vector3`**
  Horizontal-only step. Y is clamped to `groundHeight(x, z) + halfHeight` every tick. No air, no vertical
  physics. Use for top-down or no-jump scenarios.

- **`Step(in MoveState, in MoveCommand, float, groundHeight, in MoveTuning, groundNormal?, IPhysicsWorld?, clampXz?, medium?) -> MoveState`**
  Vertical-physics step. Gravity, jump (coyote-time + jump-buffer), air control, land/clamp, and 3D collision
  resolution against an `IPhysicsWorld` (8.0.0+). The collision path uses a **substepped swept
  collide-and-slide** over `IPhysicsWorld.SweepCapsule` (8.4.0): a fast move can no longer tunnel through a
  thin one-sided wall, and the capsule never gets trapped inside a closed mesh. Walkable contacts (slope at or
  below the gate) are followed; steep contacts block and redirect tangentially. A **step-up probe** wires
  `MoveTuning.StepHeight`: stair treads and curbs below `StepHeight` are mounted without a jump. Step-up climbing
  rises at a **bounded vertical rate** (`MoveTuning.MaxStepClimbSpeed`, default 3.5 m/s), so a stair run ascends at
  a steady walking pace instead of snapping up a whole riser per tick. The probe climbs **perpendicular to the riser
  edge** (straight up the stairs, not along the raw angled move), so an off-axis approach ascends square to the treads
  and merely shaves the lateral against a shaft wall like a normal flat-ground slide instead of leaking sideways and
  wedging; and the step-up's forward advance is **capped to the walk step** (no fore-aft lurch) and then validated
  against the underfoot support fan (10.66.0): a stair run's capped pose stays supported on the treads it spans, so
  the cap holds and the climb stays smooth, while a deep single riser's capped pose has no genuine floor below the
  feet, so the mount instead commits the step-up probe's already-proven landed seat, letting depenetration lift the
  capsule up onto the step rather than push it back off. The fan counts only a support that sits genuinely below the
  feet (a hit closer than the skin depth is the feet embedded in a solid riser box, not resting on it, and is
  rejected), so a solid building or doorway riser reads unsupported and mounts too, not just a one-sided tread gap
  (10.67.0). At a staircase **base**, where the terrain sits within a step of the tread, a footprint that straddles a
  tread shallower than the capsule diameter can make the downward support sweep miss the tread entirely (it grazes the
  vertical riser front); when that happens the same radius-less ray fan finds the tread the sweep cannot and seats the
  support on it, so the bottom step mounts cleanly at any approach speed and arrival phase instead of collapsing a
  whole riser back to the ground below and bobbing there. Monotone either way, so it starts cleanly from the flat floor at any
  angle/speed instead of vibrating on the first riser - a stair climbs like a ramp. A per-riser backward shove during
  a paced climb is also caught by a monotone-forward hold (grounded climb ticks only, a jump takeoff is never held).
  A low curb whose rise fits one tick's budget
  still mounts in one tick, and `MaxStepClimbSpeed <= 0` restores the instant snap. Depenetration
  via `ComputePenetration` is retained as a residual settle pass. Pass `world: null` for terrain-only
  (byte-identical to pre-8.4.0).

  **Smooth physics slopes.** A grounded Legacy capsule clears a confirmed inclined plane vertically while moving.
  Downward rays at the capsule axis and its implied point of tangency must agree with the clearance contact's plane
  and the same walkable static. The vertical lift preserves the clearance along that plane's normal, so the slope's
  clearance push no longer cancels short horizontal commands. Stair and ledge contacts keep their normal clearance
  handling when the plane evidence fails. [#1265](https://github.com/APKiwiOrg/KhaozEngine/issues/1265)

  **Low prop support (20.20.0, players and NPCs, no opt-in).** A grounded body at terrain height now stands on a
  low prop top that the ground height callback does not report, such as a 2.5 cm deck edge, a curb or a doorstep,
  instead of sinking into it and seating at the terrain inside the prop. A surface counts only when its normal is at
  least 0.9 and within the tuning's walkable slope limit, and its resting centre is at most 0.1 m above the tick's
  start. The measured guarantee: a flank steeper than the
  walking slope limit is never raised, and a near-flat top within 0.1 m is support. A walkable flank between those
  is entered as the swept move allows and seated once the footprint reaches a near-flat part, or sunk into as
  before ([#1260](https://github.com/APKiwiOrg/KhaozEngine/issues/1260)). Wider capsules and steep uphill ticks
  are open as [#1259](https://github.com/APKiwiOrg/KhaozEngine/issues/1259). Once the body stands more than
  0.05 m above the terrain, the ordinary prop sweep follows the surface as before.

### Analytic terrain query ownership

For analytic TileWorld terrain, the point-height seating and physical terrain must not both own character
grounding. Keep the existing `groundHeight`, `groundNormal` and `medium` semantics, and pass the non-owning
`IPhysicsWorldQueryView` that excludes the registration's analytic ground to `Step` or `StepTowards` as the
optional physics world. That view retains props, walls, decks, blocked shapes and other non-ground statics.
Keep the complete owner for simulation contacts, general queries and navigation capture. This composition does
not change collision math, geometry, layers or slope classification. A physical-only unified terrain remains a
separate valid composition through `PhysicsGroundProbe`.

- **`StepTowards(in MoveState, Vector2 worldDir, bool run, float, groundHeight, in MoveTuning, groundNormal?, IPhysicsWorld?, clampXz?, medium?) -> MoveState`** (10.64.0)
  The world-space kinematic step for **server-authoritative, non-player agents (enemy NPCs)**. It drives the SAME
  collision resolution the player gets - swept collide-and-slide + `StepHeight` step-up against the `IPhysicsWorld`,
  the analytic terrain support floor, the `groundNormal` wall slide, and the `clampXz` bounds - but from a
  **world-space steering direction** instead of a camera yaw. `worldDir` is an XZ direction. The retained signature
  normalizes finite input above the legacy dead zone and uses `min(length, 1)` as its speed fraction, so a shorter
  direction is a slower step and a longer direction is capped at full speed. Per-agent
  capsule radius / half-height / walk-run speed come from `MoveTuning`, so different creatures get different sizes and
  speeds with no extra plumbing. **No jump bit** (NPCs do not jump in v1) and **no client prediction** (AI is
  server-only). Both the camera-relative player `Step` and this world-space `StepTowards` resolve their input to one
  shape (a unit direction + a speed fraction) and share a single collision core, so player and AI can never drift
  apart - the player path stays byte-for-byte identical to before. Since 17.26.0 it also turns
  `MoveState.FacingYaw` toward the steering direction, so an NPC's heading is authoritative with no camera and no
  extra plumbing (the AI path never has a `FaceCamera` target: there is no camera on it).

  The additive overload inserts required `bool preserveSmallMagnitude` immediately after `in MoveTuning` and before
  the optional providers. Set it to `true` to preserve finite nonzero direction magnitude, including values below the
  legacy dead zone, through the same terrain, physics, medium and bounds core. Set it to `false` to retain the legacy
  resolver. Precise direction is normalized safely and its speed fraction is capped at 1.

- **`CameraRelativeDir(in MoveCommand) -> Vector2`** (14.9.0)
  The **commanded** camera-relative travel direction as a unit XZ vector. Legacy commands return `Vector2.Zero` inside
  the 1e-6 length-squared dead-zone. Precise commands with `ScaleSpeedByAxis` set return their unit direction for any
  finite nonzero axis, including one below that legacy dead zone. Nonfinite precise input remains idle. This is the
  exact direction the authoritative/prediction `Step` resolves the command to before it moves. For a consumer driving
  **explicit model facing** (facing the model toward where it is COMMANDED
  to travel, distinct from the direction the measured render position drifts): a commanded-facing yaw is just
  `MathF.Atan2(dir.X, dir.Y)` (world radians about +Y, 0 = +Z), gated on the vector being non-zero. Shares the ONE
  camera basis the step uses (`forward = (-sinYaw, -cosYaw)`, `right = (cosYaw, -sinYaw)`), so the public facing and
  the resolved movement can never drift apart.

- **`WrapYaw(float) -> float`** and **`FacingYawOf(Vector2 dirXz) -> float`** (17.26.0)
  The two public conversions for `MoveState.FacingYaw`. `WrapYaw` reduces any angle to the canonical
  `[-pi, pi)` (low end inclusive), returning an already-canonical angle **bit-identically**, which is what makes
  the "the heading converges to `CameraYaw` exactly" contract true rather than approximate. `FacingYawOf` is the
  heading of a world-space XZ direction (`X` = world +X, `Y` = world +Z, matching `CameraRelativeDir`'s output),
  and it is the exact inverse of the camera basis the step resolves a command in. A non-finite angle and a zero
  vector both yield 0, which is a legal heading (facing -Z) rather than a sentinel.

- **`Sector(in MoveCommand) -> MoveSector`** (17.30.0)
  Which directional sector the command's camera-relative axis falls in relative to the character's facing:
  `Forward` (within 45 degrees, inclusive), `Strafe`, or `Reverse` (135 degrees or more). The rule the directional
  speed scales are charged by while `MoveCommand.FaceCamera` is held, exposed so a consumer choosing a locomotion
  animation reads the same answer the movement did. It reports the SECTOR alone and does not look at `FaceCamera`,
  since presentation wants it whether or not the sim is charging for it. See "Directional speed under `FaceCamera`"
  below for the predicates and the boundary rule.

### Steep terrain: wall slide and no traction (17.28.0)

Supply a `groundNormal` delegate and ground steeper than the tick's TRACTION GATE stops being walkable. That gate
is `MoveTuning.MaxSlopeRadians`, widened by a hysteresis band while the character already has footing (17.30.0,
see the next section). Until
17.26.1 that was a GATE which REFUSED a move outright, and refusal produced a bug at each setting of its own
tightness: loose enough and a repeated jump ratcheted up a sheer face
([#440](https://github.com/APKiwiOrg/KhaozEngine/issues/440)), tight enough to stop that and sideways movement
into a face while jumping read as an invisible wall eating lateral air control. Terrain does not refuse, so
[#442](https://github.com/APKiwiOrg/KhaozEngine/issues/442) replaced the gate with two rules. Both are
unconditional, and `MaxSlopeRadians` keeps its exact meaning as the traction threshold (17.30.0 gave that
threshold a memory and the slide a friction ramp, both with their own knob, without changing what it means).

**1. Wall slide.** A horizontal move whose destination is BOTH steeper than the tick's traction gate AND above what this
tick can REACH is a wall contact:

    the into-face component of the move dies, the along-face component survives

The REACH is the tick's OWN RESOLVED UPWARD MOTION and nothing else - `max(0, vVel * dt)`, so zero while it falls
and zero while it walks on the flat (17.29.0, [#468](https://github.com/APKiwiOrg/KhaozEngine/issues/468), then
17.31.0, [#486](https://github.com/APKiwiOrg/KhaozEngine/issues/486)). A step is what footing buys, and no tick has bought a
step onto ground past its own traction ceiling: a tick may be seated at or below the height it began at, and a
rising one exactly as far up as its own velocity carries it. **Altitude on steep ground comes only from real
velocity, never from the ground clamp.** Read as a `StepHeight` this admission was a climb and a bounce, both times
because the clamp seats the capsule on whatever column the admission reaches. It let walking at a 74 degree cliff
gain 2.3 to 2.7 m/s while `VerticalVelocity` reported falling at 5 to 7 (and pay MORE at a higher tick rate, the
ceiling being a `StepHeight` per tick against gravity's `g*dt` takeback), and while it was still granted to GROUNDED
ticks it seated a walking character onto a cliff toe that the same tick's support decision then refused, flickering
the falling pose at every steep-face base (112 footing flips in 600 ticks at 30 Hz on a 60 degree face). A SLIDING
tick takes the same allowance read off the slide's own resolved vertical, plus a 1 mm float slack it alone needs,
because its advance lies in the surface plane and its rise therefore EQUALS its resolved vertical to the last float.

**Walkable ground and band ground never read the reach at all**, because the steepness test returns first, so every
real step-up, step-down and stair glide is exactly what it was. The reach decides one thing only: what a tick may do
about a destination it has already been told it cannot stand on. A DESCENDING destination is admitted at any reach
(it rises by a negative amount), which is how cresting onto a steep face from above still enters a slide.

The face's horizontal direction is the XZ projection of the HEIGHT-DERIVED plane at the destination (see "Which
delegate answers what" below), with the movement direction standing in when that projection is degenerate, which
meets the face head-on and kills the whole move - the conservative direction. Both conditions are load-bearing.

**What survives is then made LEVEL on the column the walker is standing on** (17.32.0,
[#502](https://github.com/APKiwiOrg/KhaozEngine/issues/502)). The face above says which component the wall eats. It
does not say what altitude the survivor takes, and on a face that BENDS in plan it quietly buys some: the contour it
hands back is level on the plane at the DESTINATION, so a step along that line taken from the walker's own position
cuts inside the contour by the sagitta of a chord and climbs by `G * L^2 / (2R)` whatever its length. A walker
leaning on a bank is resting exactly ON its traction ceiling, so the only endpoints that climb at all are past it,
and the ride became a slow oscillation across that ceiling: the step is committed, the support decision at the end
of the same tick takes the footing, the character slides back down and walks in again. That is what a playtest
reports as getting stuck sprinting alongside a bank and as the falling pose flickering on and off while walking one.
So the surviving travel has its component along the WALKER's own column's outward removed, which makes it level on
the surface the character is actually standing on and, on a bend, descending by that same sagitta instead of
climbing it. Measured over the fixture bank sweep: 543 footing flips to 2, 5102 airborne ticks to 57, a peak
along-face speed of 158 percent of commanded to 105, a climb creep of 2.9e-4 m per tick to 1.4e-5, and the one ride
past the shortening ladder's coverage ceiling from a dead park to full travel.

Three gates, and the third is a SIGN. It is taken only when the walker's own column stands at most two degrees
short of the tick's traction gate (so it is resting on the face rather than on a walkable floor with a wall ahead
of it), only when it costs under 1.2 percent of the travel (so the two reads describe one surface rather than
two), and only when it LOWERS what the step asks the surface for. That last one is what makes the rule right on
both kinds of bend rather than one: on a CONCAVE face - a cove, a bowl, the inside of a curve - the destination
anchor is the one that already descends by the sagitta and the walker's own column is the one that climbs, so the
same arithmetic would add exactly the rise it removes on a convex face. Measured on the exact mirror of the bank
sweep, without the sign gate that costs 471 footing flips and 13225 airborne ticks of 12600 against a pre-#502
engine that spends 6 and 171, with one row sliding a walker 2.04 times as far as the stick asked. With it, all
sixty mirror rides reproduce the pre-#502 ride to every digit while the convex sixty keep every number above.
Neither the ladder below nor the wide-face read changes: this decides where along the surface the character is
pointed and never what altitude it may take.
The steepness test is what leaves walkable ground untouched, since a fast run up a legal ramp can rise more than a
`StepHeight` in one tick. The height test is what keeps this a CONTACT rather than the old gate for the ticks that
have no footing: ground at or below the feet is admitted, so a fall, a graze and a slide all still meet the surface
and ride it, and rule 2 is what makes doing so worthless. The projected move is re-tested and refused outright only
if it still lands in a wall, which happens in
a concave corner and is what keeps an XZ from ever being committed under terrain. There is no outward-move
exemption: a move that the heights say rises past the reach is a wall contact whichever way it points.

**2. No traction.** A surface steeper than the tick's TRACTION GATE grants no support. `Grounded` stays false, so there
is no jump, no coyote refresh and no landing latch on the face. The character is still SEATED on it (the ground
clamp forbids penetration) but it slides: gravity is decomposed against the surface normal and the tangential
component integrates into the carried `MoveState.VerticalVelocity` and `MoveState.HorizontalVelocity`,
accelerating it down the fall line until it reaches walkable ground (that landing is where `LandingImpactSpeed`
fires, from the fall the slide accumulated), open air, or water.

The surface frame is two unit vectors from the normal's Y and its horizontal direction: a down-slope tangent
`T = (ny*hx, -h, ny*hz)` and a level contour `C = (-hz, 0, hx)`. Gravity along `T` is exactly `Gravity * h`, and
along `C` exactly zero. **A contact deletes the into-surface component and nothing else**: the resolve
projects the carried velocity onto `T` and `C` and rebuilds from those two, so the normal component is gone by
construction and both survivors are kept in full.

- The **contour** speed is what a fast run ACROSS a face carries, and following it costs no drop at all. Carrying
  the fall line alone (the first cut of this model did) stopped a 14 m/s fall running parallel to a wall dead on the tick it merely
  brushed the wall.
- The **fall-line** speed is SIGNED. A jump grazing a face arrives with up-slope motion, and clamping it to zero
  deleted the launch outright. Gravity accumulates downward along it whatever the sign, so a rising slide
  decelerates, reverses, and comes back down. What carries the no-ascent property is having no FOOTING, not a
  clamp: there is nothing to re-launch from up there, so a cycle hands the whole rise back.
  **The payout is large, and intended.** The contact keeps the run INTO the face too, so the reach up a face is
  the launch's whole kinetic energy, `v^2 / (2 * Gravity)`, whatever the angle. A running jump at the shipped
  tuning launches at `sqrt(JumpSpeed^2 + RunSpeed^2)` = 15.5 m/s and is worth 4.8 m of reach against a bare
  continuous vertical apex of 1.92 m, so 2.4x (measured 4.91 m on a near-gate 46 degree face, the best converter there is).
  Players can briefly ride a face upward on jump energy. They cannot keep any of it.

Because the rebuilt velocity lies entirely in the surface plane, the committed drop is precisely the drop the
committed horizontal travel needs, so the character stays glued to the face instead of bouncing off it. Terminal
is `MaxFallSpeed`, read through the surface so the vertical component lands exactly on it, and the horizontal
carry is clamped to the wire's own per-axis ceiling so the sim can never commit a velocity `MovementState` would
replicate as a different number (only reachable on a gate below about 21 degrees).

Input while sliding steers along the CONTOUR at the usual `AirControl`-scaled speed and has no authority along the
fall line in either direction - no new knob. Up-slope authority would be traction by another name, and down-slope
authority buys a hop off the surface on every tick it is held, which is a visible bounce on any moderate slope.
The steer is a per-tick term on the commanded velocity and is **not** folded into the carry, so contour speed
evolves only by contact and never by held input: a player steers across a slide at a fixed rate on top of whatever
contour momentum the fall gave them, and cannot pump the two into each other. That rule is symmetric, and the
collision clip is what makes it so. The advance is driven by the COMMANDED velocity, so the clip reads its denial
verdict from that same vector and sheds only the carry's own share of the committed displacement. Measuring the
carry alone against a displacement the steer helped produce reads the steer's travel as a collision denial and
rescales the whole carry, fall line included. **Input adds nothing to the carry and takes nothing from it. Only
geometry may shed it.**

**A BODY THE WORLD IS HOLDING UP is supported**, the one exception to rule 2, and there are two ways to read that
off a tick. Either the plane the HEIGHT FIELD describes across the capsule's own footprint is standable (the
body-scale reading, 17.29.0), or the tick carried a real fall (a downward speed past `Gravity * max(CoyoteTime,
dt)`) and committed measurably less descent than that fall demanded (the dynamic reading). Support means `Grounded`
true, jump enabled, coyote refreshed, and the swallowed fall latched as a landing. The test is stateless and
tick-local, and the dynamic half cannot arm at a jump apex, where the vertical speed is near zero by definition,
which is what keeps the #440 ratchet dead.

**Either reading also requires the ground to FOLD BACK ON ITSELF** (17.29.0). The normal is sampled over the
capsule's footprint ring and some pair of horizontal fall lines must oppose by more than 120 degrees, where two
unit fall lines sum to a vector no longer than either alone. Below that the ring still agrees on a direction to
leave by, which is a face however folded. Past it there is no downhill left to take, which is the wedge. Without
it, a shortfall alone could not tell a gully from a face - and on a face whose normal is smoothed over a wider
stencil than its height field's detail (what a real terrain sampler hands back) the shortfall is structural rather
than occasional, so an open cliff granted support steadily: five grants inside one measured climb, each a full
launch for a player holding jump, with the ring reading 0 of 8 samples walkable and its fall lines spread over 1
to 3 degrees. The fold test is equally what keeps footing off the TOE of a cliff, where a capsule a centimetre
past the knee spans mostly flat ground (so the body-scale reading alone would grant) while every fall line there
still points the same way.

The motivating case is a **concave crease** (a V-gully, the inside of a cleft), which is where the rule's
`SlideWedged` name comes from: a capsule there can neither be granted support by its own steep column nor slide
out, because the fall line of either wall points into the other and the wall contact removes the whole horizontal,
so the first cut of this model soft-locked, with a held jump that could never fire.

Support is per-tick, so a character parked in a crease reports a grounded PULSE rather than steady footing: about
one tick in two, since a grant ends the tick grounded, a grounded tick is not a slide contact, and the tick after
it is refused again by the point-sampled normal. Measured at the shipped tuning: 194 grounded ticks in 400 and
1994 in 4000. **Consumer note:** the pulse does not rattle `LandingImpactSpeed`, because one tick of gravity
between grants is not a fall worth latching - measured, 8 latches over 400 ticks and the same 8 over 4000, all of
them during the arrival, the first at 7.4 m/s and the loudest after it at 1.3. Gate a landing sound on the impact
SPEED anyway, which is what makes it robust to the tuning as well.

**Which delegate answers what (17.29.0).** You supply two descriptions of the same surface and they do not have to
agree, because a smoothed or lower-resolution normal field over a heightmap disagrees with its own heights
everywhere. So each has one job:

| Question | Answered by |
| --- | --- |
| Is this ground too steep to stand on? | the `groundNormal` delegate |
| Does the ground under the footprint fold back on itself? | the `groundNormal` delegate |
| Which way is the fall line, the contour, the face of this wall? | the `groundHeight` field |
| How far above my feet is the ground I am moving onto? | the `groundHeight` field |

The geometry answers come from a plane sampled off the heights by a central difference at `CapsuleRadius` either
side of the point, in a fixed order, so a reconcile replay derives the same plane bit for bit. **The invariant that
buys: the plane the slide resolves against IS the surface the ground clamp seats to**, so the clamp can never hand
back altitude the resolve did not account for. Before it, the two disagreeing pumped energy every tick and 44 of
360 headings still climbed a creased 74 degree face at 120 Hz, the worst by 389 m in 20 seconds with no jump and
no footing grant. Nothing to configure: an analytic surface whose normal IS its own gradient behaves exactly as
before, and where the two differ the heights now win. A slide also re-seats DOWN onto the surface within the
contact skin (never up), so the sampled plane's float noise cannot drift the capsule off the face over a long
fast slide.

Consequences worth knowing. **Climbing self-defeats** rather than being fenced, so the #440 jump ratchet is dead:
landing on a face lands in a slide. **Prop support always wins** - only the analytic terrain is traction-less, so
a plank over a ravine or a stair against a mountain still carries a character exactly as before. Descent, walk-offs
and jump-offs are unchanged. And it needs no new wiring, no carried state and no wire change: the slide rides
`HorizontalVelocity` and `VerticalVelocity`, both of which already replicate, so it replays bit-identically
through `ClientPrediction.Reconcile`.

Everything applies identically to the grounded path, the airborne-momentum path, `StepTowards` (the NPC path) and
the horizontal-only overload. **A game that used the gate as a cliff guardrail now gets real falls, and a steep
face now slides** - that is the fix, and it is a behaviour change rather than an opt-in.

### Traction hysteresis and slide friction (17.30.0)

`MaxSlopeRadians` was a bare per-tick binary and the slide had no friction, so ground sitting ON the threshold
behaved like a cliff edge in the model where it is a hillside in the world. Measured on a consumer bank running
40.0 to 41.8 degrees against a 40 degree gate: 43 footing flips in 330 ticks, stalled 2.73 m up a 7.6 m climb. Two
composable mechanisms fix it ([#475](https://github.com/APKiwiOrg/KhaozEngine/issues/475)), both **default-on**.

**Traction hysteresis (`MoveTuning.TractionHysteresisRadians`, default 3 degrees).** The decision is
state-dependent:

    footing is GRANTED at MaxSlopeRadians, and KEPT to MaxSlopeRadians + TractionHysteresisRadians

So a walk across a bank that straddles the gate holds ONE continuous footing decision instead of flipping every
tick, while a body arriving WITHOUT footing (a landing, a slide, an apex graze) is judged at the bare gate and
slides. The band is a ceiling on what footing may keep and never a route to footing, so **the steepest ground a
character can stand on is exactly gate plus band, by any route**. The memory is `MoveState.Grounded`, which the sim
already carries and the wire already replicates, so there is no new state and a reconcile replay reaches the same
answer. The consequence that IS the mechanism: a uniform face at gate plus two is walkable, indefinitely, by a
character that walked onto it, and refuses one that fell onto it.

**Slide friction (`MoveTuning.SlideFrictionRampRadians`, default 8 degrees).** The fall-line acceleration ramps in
over a band past the gate instead of arriving at full strength:

    accel scale = clamp((surface slope - MaxSlopeRadians) / SlideFrictionRampRadians, 0, 1)

At the shipped 45 degree gate, a 46 degree face accelerates at 2.25 m/s^2 along the fall line against 17.99
unscaled, a 49 degree one at 9.43 against 18.87, and 53 degrees and steeper is untouched. One second of sliding from
rest on a 46 degree face drops 0.836 m rather than 6.684 m. The slope is read off the same HEIGHT-derived plane the
resolve is built from, not the classification normal. It scales the ACCELERATION and not the speed, so it is not a
terminal: a long enough marginal face still reaches `MaxFallSpeed`, over a much greater distance.

**Friction NEVER applies to a rising slide.** Scaling gravity's deceleration would multiply the reach of a launch up
a face by `1 / scale` (unbounded as the scale approaches zero at the gate), which is the #440 ratchet by another
route. A rising slide decelerates at full gravity, always, so the reach of a running jump onto a marginal face is
exactly what it was before friction existed and every "no higher than" bound above is untouched.

**One traction truth per tick.** The gate is resolved ONCE from the footing the tick started with and handed to the
slide contact, the wall contact on all three horizontal paths, the slide resolve, the support decision, the wedge
and the step-down hold. The wall contact reading the same widened gate is load-bearing: otherwise a run up a bank
the band is holding footing on would meet a fence built from the ground under its own feet.

**The step-down hold runs the traction test too, from 17.30.0.** A drop within `StepHeight` normally seats a
character grounded in one tick so a doorstep reads as a step rather than a fall. That hold used to skip the traction
test across its whole band, because the test it read is only computed for the smaller drops the `GroundedEpsilon`
ground stick reaches, so a step-down onto a face far past the gate seated grounded and handed out a jump. It now
asks the same question against the same tick-resolved gate: past the gate the seat is refused and the character goes
over the edge as any walk-off does. Walkable treads are under the gate, so stair descent is untouched.

**Compatibility.** Both knobs at 0 (which is what a bare `default(MoveTuning)` reads, and what a negative or NaN
value reads too) restore the 17.29.0 model bit for bit. Ground well under the gate is untouched either way. The
horizontal-only `Step(Vector3, ...)` overload always uses the bare gate, because it takes no support decision and so
has no footing to remember.

### Movement medium (wading)

Both overloads take an **optional medium provider** `medium: (x, z, feetY) -> MovementMedium`. It is a **pure,
deterministic read of the game's world** (a lake plane, a river, a swamp) that the game supplies **on BOTH heads**
(the authoritative server tick and the client's prediction replay), exactly like the `groundHeight` delegate: the
engine never computes water itself. When a sample reports `InWater`, horizontal speed is scaled by a **depth wade
ramp** - full speed at ankle depth (`MoveTuning.WadeStartDepthFraction`) down to a floor
(`MoveTuning.WadeMinSpeedScale`) at chest depth (`MoveTuning.WadeEndDepthFraction`), where depth is
`WaterSurfaceY - feetY` as a fraction of body height (`2 * CapsuleHalfHeight`). The medium's own `WadeSpeedScale`
composes as a further per-sample multiplier (a swamp zone dial). **A null provider (or a dry sample) is
bit-identical to the pre-medium behaviour.** `CharacterMovement.WadeSpeedScale(x, z, feetY, tuning, medium)`
exposes the same scale for callers that predict or echo the wade factor (floored at 0, **uncapped above** so a
zone scale > 1 lifts the result past 1).

### Surface swim v1

Past the wade band the same seam drives **surface swim** (vertical-physics `Step` only). Submersion reaching
`MoveTuning.SwimEnterDepthFraction` (default 0.65, chest, where the wade ramp bottoms out) flips the character into
swimming; it exits below the LOWER `MoveTuning.SwimExitDepthFraction` (default 0.55) or on leaving the water - the
enter/exit gap is a **hysteresis band** (no flicker at the boundary), carried on `MoveState.Swimming`. While
swimming, gravity and ground-snap are suspended, the capsule **settles to a buoyancy waterline**
(`MoveTuning.SwimSurfaceSubmersionFraction`, default 0.6) via an exact analytic **critically-damped** approach
(`MoveTuning.SwimBuoyancyStiffness`, default 8 - unconditionally stable, no oscillation), horizontal travel is
`MoveTuning.SwimSpeed` (default 2.5, the zone `WadeSpeedScale` still composing), and jump is a **hop-out in
near-shore shallows only** (fires the ordinary jump + drops swim when submersion is within the exit band; ignored
in deep water). `CharacterMovement.ResolveSwimming(wasSwimming, medium, feetY, tuning)` exposes the pure enter/exit
decision. **A null provider never engages swim.** The swim flag replicates via NetWorld's `MovementState.Swimming`
(a breaking wire change: `MoveProtocol.WireProtocolVersion` -> 3).

### Explicit environment value contracts

`MovementDomainKey`, `MovementSpaceKey` and `MovementSupportKey` are ordinal, world-qualified
semantic identities. Default keys cannot describe known membership or support. `MovementQueryIdentity`
binds a portable closure, nonzero policy version and scope digest. `MovementFrameDescriptor` retains
the host WorldFrame, exact physics origin and local epoch, separate from portable identity.

`MovementBodyQuery` validates an upright capsule and its selected space/support. `MovementWaterPoint`
defaults to Unresolved. A Known wet point requires a domain and valid containing `MovementWaterInterval`,
while a Known dry point cannot carry either. The interval keeps LowerY/UpperY separate from
NominalSurfaceY. A flooded cave ceiling may bound the interval below that nominal surface, and only
UpperIsFreeSurface identifies a surface belonging to this interval. These values do not change the
legacy medium-provider overloads or supply a native water sampler.

`MovementQueryScope` bounds the query in the physics frame and carries its support rise/drop
envelope, identity, required WorldId and optional current-space hint. The producer binds WorldId to
its actual served world. `MovementScopeWitness.TryCreate` requires a matching identity
and complete known-empty classification, including the vacuously complete all-nonempty case.
It validates the 256-ID, 1024-byte-per-ID and 65536-byte aggregate UTF-8 limits before copying and
sorting, rejects malformed UTF-16 and duplicate IDs, and returns no witness on refusal. The producer
limits a combined prepare/pin attempt to 4096 dependency visits. Local backing IDs may differ after
repacking without changing portable identity. The witness does not validate a native resource directory.

`MovementEnvironmentContext.TryAcquire` composes provider preparation, a physics read lease and
an already-prepared environment pin, in that order. Enter outside any existing physics read lease.
It refuses missing backend capabilities, mismatched source/view references, identity/frame/generation
mismatches and incomplete scope. A successful `MovementQueryLease` retains one immutable witness
and is thread-affine. Dispose it before physical writes. Pin disposal precedes physical lease disposal,
with finally-based release even if producer cleanup throws. Local `MovementQueryLeaseId` equality and
hashing use source reference identity, never a backend's overridden value equality or portable hashing.

Each context provisions bounded private consistency storage and reuses it across fresh leases.
Serial explicit ticks clear analytic room/axis facts and borrowed context/mode references at tick end.
Finite owner bindings and water-level facts retain consistency until interval disposal, including when
producer cleanup throws. Capsule shapes are immutable and cached by exact radius/length bits in separate
role slots. Certified sweeps and contact collection prefer `IPhysicsCapsuleGeometryQueries`, which takes
exact `CapsuleQueryDimensions` values. Bepu and its selected views implement this path, so continuously
varying endpoint-rounding enclosures do not construct shapes or churn the cache. Other backends retain
the immutable shape route and must implement the value capability to meet the varying-dimension allocation
gate. First-use stable shell shapes and backend scratch are cold work. A prepared warm Bepu route allocates
only its fresh composed lease with release binding, physics read lease and producer pin. Producers prepare
immutable witnesses once and capture them in each fresh one-use pin. Disposed public tokens remain expired
across reacquisition, even when world generations have not changed.

The allocation fixture uses the default runtime configuration. It brackets one cold operation and one
warm operation in a checked 4 MiB no-GC region. This keeps
runtime allocation-context reconciliation out of the counter window. Acquisition, controller execution
and disposal remain measured. Region setup and exit are outside the window. The reserve is not a byte
allowance, and an unavailable, exhausted or interrupted region fails without retry. Exact named-token
and zero borrowed-allocation assertions remain, with a positive fresh-shape allocation control. Cost
sampling does not use this region unless explicitly selected for allocation assertions.

`MovementQueryLease.SampleCentreWater` validates the body, certified scope and current pin before
and after the producer call. Unknown remains unknown, and known data from another world is refused.
It queries centre-feet membership, not full capsule coverage. `MovementSupportRequest` and
`MovementSupportCandidate` retain legal-transition context and canonical owner provenance.
An acquired pin may also implement `IMovementContactSupportPin`. `SampleAnalyticGround` supplies a
`MovementAnalyticGround` at the exact body axis, with canonical owner/space, legal-link evidence and
query identity. Known with null certifies analytic absence in that room. This is a scoped fact,
not a global terrain callback. `BindContactSupport` accepts a `MovementContactSupportRequest` carrying
the full body, transition origin, exact axis, certified height/error/normal/witness and installed
static/feature provenance. It returns `MovementContactSupportBinding` from the producer's captured
registration and generation. Local handles never become canonical owner IDs.

Internal lease wrappers guard the support envelope, proposal probe margins and transition origin
before producer access, check currentness around the call, and validate world, identity and legal
transition evidence before publication. Missing capabilities or registrations refuse explicitly.
Repeated facts cannot change analytic height/normal within a tick or map one finite feature to a
different owner within the borrowed interval. Analytic bindings must agree with the certified analytic
fact. Each contact tick remembers at most `MaxSupportCandidates` distinct analytic room/axis facts.
Each interval remembers at most that many finite feature bindings. Either cap returns CapacityExceeded.
A replay batch resets its analytic facts at each tick while borrowing the same pinned interval.
These capabilities do not change movement or the compatibility support resolver.

`MovementMediumSweepQuery`, `MovementCoverageSpan`, `MovementDomainContact` and
`MovementCoverageResult` describe bounded complete-path coverage, including simultaneous wet and dry
portions. Their constructors reject invalid geometry/counts and cannot make a refusal expose a prefix.
Each domain contact requires `IntervalColumnXZ` in the acquired physics frame. Its interval is the
actual local column fact there at `Fraction` for the lower bound, ceiling upper bound and boundary IDs.
Under [SM1](../docs/design/SWIM-MEDIUM-FACTS-SM1-2026-10-08.md), nominal surface and free-top kind
certify the entire covered subregion. Producers split free/closed transitions and classify each
contact as Tangent or Overlapping. The lease rejects an incoherent Tangent and conflicting nominal
levels for one domain, with a 256-distinct-domain bound per lease. It never publishes partial buffers
or level registrations from a failed trace. Under
[SM2](../docs/design/SWIM-MEDIUM-FACTS-SM2-2026-10-09.md), each contact additionally requires
`SpanOverlap` over its single owning span. Only this whole-span Tangent certificate can approve a
finite non-swimmer tangent/away path. The lease checks ownership, point fraction and tag coherence.
Trace validation checks certified XZ and overlap with the upright capsule's rounded vertical slice,
using the existing skin and result error budget. It does not require an entire deep column inside
the narrow query's Y bounds. Canonical space/domain membership and complete clipping remain the
producer's responsibility. Requery under a new pin after frame changes, transforming XZ and interval
Y coherently and discarding old pin-local handles.
`FramedMovementState` preserves its recorded physics origin and optional canonical selection. It does
not convert or relabel positions during construction.

`MovementFrameRebinding.TryRebind` performs that coordinate-only conversion using the recorded
physics origins, including Y exactly once. It subtracts origins in double before adding local floats,
validates the existing 512 m planar-magnitude and 640 m vertical local envelopes, and preserves the
entire original framed state on refusal. A changed frame or epoch clears the carried selection for
later canonical reconstruction. An unchanged valid frame preserves it. No membership is established
by this pure helper.

Cold restore, correction and handoff acquire a null-hint certificate, then call
`MovementQueryLease.RebuildSelection`. A known-hint certificate cannot bootstrap this path, even
when the input selection is null. Reconstruction ignores discarded selection and resets local
readiness before its semantic preconditions or producer call. Only validated Known/current results
enable selected-space sampling, support or coverage queries. Every refusal or exception leaves
readiness cleared and the out selection empty. The same null-hint witness stays unchanged after
success, while subsequent requests carry the returned canonical key. This guard does not cache
membership or replace producer validation.

Water coverage validation and the boundary resolver borrow separate bounded buffers from the interval workspace.
They retain storage across serial queries and ticks, with the lease's thread and lifetime checks. Reentrant producer
queries use isolated pooled fallback storage without retaining additional buffers. An internal complete-writer fact
admits the sealed ordinary pin to runtime bulk clearing of the full producer-exposed contact slice. That pin isolates
water-field callbacks in separate zeroed scratch, validates and reconstructs every published contact, then copies
complete records or nothing. Boundary output is also a validated atomic copy, so its written prefix uses bulk clearing.
Direct consumer pins retain the original nondefault-run cleanup over the entire exposed slice, because refusing or
throwing callbacks may leave partial writes anywhere. Default-equal numeric writes, including negative zero, keep
that original behavior. Before a retained lane changes from an arbitrary writer to a complete writer, it is fully
zeroed to restore the complete writer's precondition. Consumers cannot opt into the internal fact. When enabled,
`ClearedReferences` still counts exactly the nondefault contact entries cleared, with counting before the bulk clear.
Value-only span storage is reset before producer callbacks, so missing writes cannot reuse an earlier certificate.
These two retained lanes are scratch, not query-result caches. They allocate their bounded arrays lazily and retain
no published result on return. Reentrant pooled loans return their arrays instead of expanding retained storage.

The ordinary adapter may receive exact numeric water replays from an immutable `TileMediumSampler`, while Bepu
may reuse the canonical proposal rotation's Boolean. Their owners, keys and storage limits are documented in
[TileWorld water reuse](../KhaozEngine.TileWorld.Physics/README.md#exact-water-query-reuse) and
[Bepu support footprints](../KhaozEngine.Physics.Bepu/README.md). Neither skips fresh lease/pin authentication,
producer-output validation, water-level consistency, selection reconstruction or cold placement. Query-result
reuse and buffer cleanup preserve movement publication bits, including commitment state. Executed-work counters
may decrease on hits. Replay compares joined-triangle boundary IDs by value and excludes sticky FP status.
FP controls remain exact numeric inputs and lookups never change the caller's environment.

`MovementQueryLease.EnumerateSupport` and `TraceWater` use cleared private scratch and validate the
complete producer result before publishing caller buffers. Refusal or a provider exception leaves
both caller buffers untouched. Initial operational limits are 256 support candidates, 64 spans and
256 domain contacts, independent of a larger caller capacity. A Known trace must cover the full
fraction range from 0 to 1 in order, without gaps or overlap, and certify at most 0.001 m error.
The water scope guard compares the skinned affine path using double intermediates so inward float
rounding cannot authorize a query beyond the witness. These guards do not implement native geometry
or choose a standing support.

`MovementSupportResolver.Select(request, queries, out placement)` composes the producer's canonical
candidates with the shared contact footprint, canonical source binding and shell clearance under the
same lease. It filters legal-link provenance, exact candidate XZ, rise/drop, slope and clearance before
choosing the highest eligible support. Independent owners at
the same height are ambiguous, even when one was current. Canonical seam aliases share an owner.
`MovementSupportPlacement.Candidate` retains the original surface point and provenance while
`Centre` is the verified contact-shell pose at geometric support height plus the full half-height and
the fixed 0.001 m vertical placement skin. Its compatibility profile specializes `MoveTuning.Default`
with the request's body dimensions and slope gate. Call
`Select(request, tuning, queries, out placement)` for a custom shell profile, including a small body's
step height and traction band. The tuning's body dimensions and slope must match the request.
Known with null placement means no candidate is
eligible. Missing physical support, contradictory binding and unsupported backend coverage refuse
instead of returning a usable pose. Solid-contact scratch is bounded at 16384 contacts. These limits
and tolerances belong in profile/query policy identity. Selection proves a placement only, not the
swept movement or water transitions required to reach it.

### Explicit movement development status

The [2026-10-09 owner amendment](../docs/design/SWIM-STEP-SUPPORT-DEPENDENCY-2026-10-09.md)
assigns all ground movement to #438, including this explicit path. Explicit land ticks now use the
shared contact controller's ground, slide and air passes, knee-height shell and certified footprint
support. Every Find requires `IPhysicsSupportFootprint` and requests both retained proposals
inside one complete-volume query under the tick's selected lease. An explicitly opened exact
[completed-footprint session](../docs/USING-KHAOZENGINE.md#exact-completed-footprint-reuse) may
copy certified geometry into a fresh result. Tick memo and continuity evidence stay interval-owned.
Missing capability, incomplete certification or a required witness outside the admitted scope refuses. The foot radius must be at
least 0.01 m, including analytic-only paths. Swimming retains medium proofs, water motion/policies and leased admission/transport.
The unchanged bank-step regression passes. The
[phase 4b handoff](../docs/design/CONTACT-CONTROLLER-PHASE-4B-SWIMMING-HANDOFF-2026-10-11.md)
also shares remaining time, climb budget, facing and signals across land/water ownership changes.
Placement and continuation use the same contact shell and footprint. Both server heads and
correction replay agree from the same generation-14 wire basis. Local step impulses are counted
once on prediction, never again on replay. Legacy movement remains on its existing path.
The complete query preserves planar `min(p, m, j...)`, inclusive reach, released ties, slope hysteresis
and above-band/invalid-start refusals. Curved witness slope equality uses the certified upward component.
Ring-only members supply cap/guard context, and expired tokens cannot revive on reacquisition.
On the recorded .NET 10 arm64 route, acquired explicit ticks allocate 312 bytes of one-use tokens
(movement/release binding 192, physics ReadLease 64, producer pin 56), borrowed support reads allocate
zero bytes and acquired dry ticks use 64 bytes. Continuously varying certified capsule dimensions use
the optional value-input physics capability. Other backends need their own allocation inventory.
Lane C resolves #1494 exact-edge support. Native adoption still waits on #1334 support cost and
#1344 small bodies.
#1347 is closable only after all geometric rows pass and the orchestrator pushes the verified commit.
The cost gate retains 96 local time rejections and an owner-approved normalized hosted repeat proof
at the phase 6 stop. Phase 5 navigation and phase 6 aggregate actor CPU remain separate obligations.

`ExplicitCharacterMovement.Step` and `StepTowards` use a caller-owned `MovementQueryLease` and
return `MovementStepResult`. Publish its pure framed state before disposing the lease. Camera and
world commands share the existing direction and facing rules and one internal leased entry.
`Advanced` and `Blocked` are distinct from unresolved/invalid environment, placement refusal and
frame mismatch. A refusal holds the recorded pose/frame, clears per-tick effects and consumes the
jump buffer. Tick entry reconstructs missing selection, or a valid carried selection on an unready
null-hint lease, through the same immutable witness before querying movement.

Land support stays geometric. The published body uses one vertical 0.001 m placement offset,
proved before shell and full-body medium queries. The tuning's selected `FootRadiusFraction` follows
ticks, exact validation, settling and continuation under that same placement composition.
Accepted contact routes prove every lift, side segment, seat and correction under the same lease.
Ground signals come from accepted walking
segments only. A final air landing, slide landing or wedge has no walking remainder and clears all
three ground signals. A land jump stamps its speed after the move and rises next tick, retaining the
pre-jump support grant and any landing impact. No local query state enters the wire.

SurfaceSwimmer admits overlapping free-water regions at one exact nominal level per coverage span.
Distinct equal-level domain keys are allowed. Sequential separated levels are not simultaneous ambiguity.
Known closed water blocks entry, and positive starting overlap refuses placement. Simultaneous unequal
free levels remain Unresolved until a transition policy is defined. SM2-certified skin-only contact
with a closed region does not invent positive wet overlap. A local bed/ceiling column is never extrapolated into a whole-region permission.
Buoyancy, independent surface jumps, ceiling/wall collision, descent back into water and a proved
wading-bank transition all use the same combined resolver. Bed contact alone does not override the
swim-exit policy or grant footing. DryOnly and WadeOnly use the contact controller for thin channels,
shore sliding, simultaneous solid/water constraints and body-relative depth thresholds. Positive
forbidden starting overlap refuses placement. Every corrected segment is fully re-proved.
When a walkable descent reaches WadeOnly's enter-depth line or DryOnly's water boundary, its forbidden
seat constrains the horizontal proposal and keeps the feasible along-shore component. Flat steps
sample the crossed tread along the actual proposal and use bounded axis cuts to locate its boundary.
The retry runs the same shell,
support and placement passes under the original pin and climb budget. Coverage uses the full body.
Scripted movement commitments share preparation, timeout and recovery. Ballistic travel seeds a launch,
while ground travel retains the ordinary vertical integrator and spends a horizontal distance budget.
They suppress player steering and buffered jumps. Ballistic travel retains its collision-clipped velocity.
Both use the same leased contact tick on land. Surface entry releases control, preserving accepted ground arrival
as the terminal outcome during recovery. An environment refusal
preserves its original lifecycle and pose while consuming the player press. Sharded integration,
generic nav proof and native acceptance remain in development.
Dry explicit motion uses carried coyote/buffer timers and the existing pure air-momentum law.
Collision denial clips the carried horizontal velocity while keeping the unconstrained command for
anomaly measurement. Unsupported SurfaceSwimmer wet presses cannot borrow the dry coyote/buffer path.
WadeOnly airborne shallows use the land coyote/buffer rules and discard stale swimming history. Nonfinite
carried motion is refused before placement or movement. An unsupported, non-rising cold pose in the
certified surface-contact band derives swimming without first sinking below the entry threshold.
`ValidatePlacement`, `SettlePlacement` and `ReclassifyContinuation` share contact footprint and shell
placement, with full-body medium proofs under the captured lease. Exact correction keeps its carried
state and pose. Cold settlement may approach a nearby eligible seat without running a tick, then
rebinds support at the published axis. It publishes the seat and clears vertical velocity only when
the seated pose grants footing. A body denied footing keeps its supplied pose and vertical velocity,
with water classified at that pose. Spawn and teleport clear swimming history, so a cold body in the
swim hysteresis band keeps the existing fresh classification and stands on the bed with footing.
Live continuation rebuilds destination footing/water facts
without seating, advancing timers or consuming an accepted land jump buffer. Water reclassification
still clears an ineligible land buffer. Below-knee solid overlap belongs to the footprint, while a
shell overlap refuses exact admission. Late proof failure holds the complete input pose.
Legacy entry points and unconfigured callers retain their existing behavior.

### Explicit surface motion development status

`WaterExcursionState` is the pure None/Surface/AirborneFromWater value carried by
`MoveState.WaterExcursion`. Its zero default preserves legacy callers.
The internal `SurfaceWaterMotion` proposes vertical buoyancy or a water-origin jump arc. A launch
requires the actual local interval's free top and the inclusive 0.03 m band around its resting
waterline. The independent launch speed uses the existing gravity-first `JumpSpeedForApex` tuning.
Bed depth does not gate a launch. An airborne arc uses gravity without buoyancy recapture or a
second launch. Rejected submerged presses do not affect the candidate and never create a buffer.

This helper does not publish state or certify movement. Explicit ticks run through the shared contact
controller. Accepted timed substeps hand the remaining time, climb budget, carry and canonical support
binding between land, swimming and water-origin flight. Swimming supplies vertical dynamics, while
shared shell motion and footprint placement prove travel and landings. Commitments, facing, ground
signals and land jumps resolve once for the whole tick. An exhausted eight-segment guard holds the
whole input. Submerged walkable bed contacts clip descent and banks rising above the feet without granting
land footing. A fluid floor seats on its surface without spending the land climb budget. Certified walkable
or steep support at the axis remains a floor for later water segments that start at or below it,
including an unraised rejected seat. Those segments clip downward velocity without sinking farther.
A buoyant floor's published feet must clear the whole certified bed interval at the final axis after
clearance and centre mapping. A clearance push or refused seat that cannot satisfy this condition
blocks and holds the original pose for the tick. Land placement keeps its intentional paced leg lag.
A swimming segment seeks footing whatever the sign of its buoyant vertical speed, because a waterline
settle can approach rest from below forever. It resolves bank support and clearance before an unsupported
handoff, including when exact drawn-bed membership rejects the proposed feet. A refused buoyant footprint holds
the original tick, rising or descending, while proved absence retains unsupported motion. Rising, it contacts only walkable
support above its highest feet, so a bed it rises off seats nothing. A bank deeper than the seated swim exit line keeps the body
Swimming/Surface on the bed. Once that same depth test allows footing, the body lands Grounded/None.
The existing legacy swimming path is unchanged. The generic fixtures do not establish native
producer acceptance or a playable consumer feature.

## Types

- **`MoveCommand`** - movement intent: camera-relative XZ axis, run flag, camera yaw, jump bit, and (17.26.0) the
  `FaceCamera` flag, which asks the character to face `CameraYaw` instead of its travel direction. `FaceCamera`
  changes `MoveState.FacingYaw`, so a strafing character keeps its body pointed at the
  camera and - the case that is impossible without it - a character with NO movement input can turn on the spot.
  `false` (the default, and what every pre-facing construction site produces) is the pre-facing behaviour exactly.
  Its retained constructor also keeps nonzero axes at legacy full speed. The six-argument overload's final
  `scaleSpeedByAxis` choice opts into preserving the axis length as a speed fraction, including a fraction below the
  legacy dead zone. Nonfinite precise axes or yaw are idle.
  Since 17.30.0 the flag can also change the SPEED, since a character with a fixed front can be charged for moving
  sideways or backwards relative to it (see "Directional speed under `FaceCamera`"), which is opt-in and neutral by
  default.
- **`MoveState`** - carried kinematic state: position, `VerticalVelocity`, `Grounded`, coyote/buffer timers,
  `Swimming` (surface-swim flag, carried tick-to-tick for the enter/exit hysteresis), and `SpeedScale` (see below).
  Also the stair-glide
  step-climb signals: `ClimbRate` (signed step-climb rate in m/s, replicated quantized as
  `MovementState.ClimbRateQ`, positive on a paced stair-climb run and negative on a stepped-down descent, 0
  when not on a step climb) and `StepDeltaY` (sim-local, not replicated: the signed vertical delta a single
  discrete step commits, read once by the local owner at the client-prediction boundary). Both are what a
  presentation layer consumes to glide/ease the drawn feet on stairs, see the "Animated characters" section
  of `docs/USING-KHAOZENGINE.md` for the full `CharacterController3D.ClimbRate` / `.StepDeltaY` consumer
  contract. `ClimbRateEwma` is a sim-local (not replicated) smoothing average `ClimbRate` is stamped from on
  a run tick, with no consumer of its own.
  A rejected non-finite tick holds the last good pose and clears `StepDeltaY`, so its previous step impulse
  is not replayed while the input remains invalid.
- **`MoveState.Commitment`** - optional carried `MovementCommitment` state for server-authored ballistic or ground travel.
  `Preparing`, `Airborne`, `Travelling` and `Recovering` suppress command movement, jump and facing. Entering surface-swimming
  depth aborts with `MovementCommitmentEndReason.EnteredWater` and hands control to the ordinary swim state.
  The airborne phase uses its latched XZ direction, horizontal speed, vertical speed, and gravity through the normal
  swept collision, support, and bounds path. `Completed` and `Aborted` are terminal states that clear on the next
  step. The zero default is ordinary command-driven locomotion. NetWorld carries ballistic and ground state over
  wire generation 15. Both float heads provide queued ground admission, steering, end and arrival events, described
  in the [NetWorld committed movement contract](../KhaozEngine.NetWorld/README.md#server-authored-committed-movement).
  `MovementCommitment.ForGroundTravel(sequence, direction, speed, distance)` creates positive-budget ground state,
  with optional preparation, recovery and timeout durations. The factory validates values. Its caller admits only
  supported, non-swimming actors. Ground travel faces its committed direction, ignores `SpeedScale`, suppresses any
  buffered jump and uses ordinary gravity, traction, step handling, bounds and collide-and-slide on both controllers.
  `DistanceRemaining` subtracts achieved XZ displacement length. Exhaustion holds active with zero horizontal carry
  until steering or an explicit end, because an old endpoint does not establish arrival at a moving target.
  Three consecutive nonzero steps with less than 10 percent progress abort as `Blocked`. Adequate progress resets
  `ConsecutiveBlockedTicks`, while steering and zero-budget holds retain it. Final budgets below the controller's
  resolvable travel are exhausted, using binary32 spacing on the travel axes and Legacy's sweep remainder limit.
  `GroundTravelCommitment.Steer` re-aims or replaces the budget in preparation or travel, allowing zero distance.
  `GroundTravelCommitment.End` accepts `Arrived` into optional recovery or completion, preserving that reason through
  recovery. At accepted arrival the travel timeout stops applying, and `RecoveryRemaining` alone bounds recovery.
  Other terminal reasons abort before arrival. Both controls require the matching sequence, ignore inapplicable
  state and never restart recovery. Invalid supplied values throw even for stale sequences. Water entry aborts
  with `EnteredWater`, and lost grounded support aborts with `UnsupportedState` during preparation or travel.
  During recovery those conditions still release control immediately, retaining `Arrived` as the terminal reason.
  `GroundTravelCommitment.ResolveEndReason` preserves that accepted outcome for every external release, including
  teleport, supersession, disconnect and abort. The float heads apply it when constructing end results, so each
  release path reports the same outcome. Ballistic recovery remains subject to its original timeout.
  See the [forced movement rationale](../docs/design/FORCED-MOVEMENT.md) for authority, lifecycle and prediction tradeoffs.
- **`MoveState.SpeedScale`** (14.26.0) - per-entity HORIZONTAL speed multiplier: haste (`> 1`), slow (`< 1`),
  root (`0`), unmodified (`1`, the default). A movement INPUT the step reads and carries through unchanged, and nothing
  in the sim derives or decays it. It multiplies INTO the existing speed product rather than replacing any of it, so
  it composes with the grounded/`AirControl` term and the medium's `WadeSpeedScale`, applies while swimming, and
  scales a jump's horizontal reach (jump HEIGHT is untouched). Under `MoveTuning.AirMomentum` the airborne
  composition drops the `AirControl` term (air control becomes a steering authority there, not a speed scale) and
  the multiplier scales the commanded speed the arc steers toward. Assignment clamps to `>= 0`: a negative
  multiplier would reverse travel against the command, which is never what a modifier means.
  It is a **property, not a field like the rest of this struct**, deliberately: a struct field cannot have a
  non-zero default, so a raw field would make `default(MoveState)` (and every pre-existing initializer) a character
  frozen at 0 m/s. The backing store is the offset from 1, which makes the zero default mean "unmodified", exactly.
  On a networked player the server is the sole author (`WorldServer.SetSpeedScale` / `ShardedWorldServer.SetSpeedScale`,
  replicated as `MovementState.SpeedScaleQ`). A server-only NPC or a single-player controller just sets it.
- **`MoveState.CommandedVelocity`** (16.0.0, was the `float CommandedSpeed` field in 14.27.0) - sim-local step
  OUTPUT (not replicated): the unconstrained horizontal VELOCITY in m/s the step actually commanded this tick,
  before the wall slide, collision, or the play-area clamp denied any of it. Its magnitude is the whole speed
  product (walk/run or `SwimSpeed`, times air control, the wade ramp, the zone scale, and `SpeedScale`), so with
  nothing denying the move the step travels exactly `CommandedVelocity * dt`. `(0,0)` on an idle tick.
  `CommandedSpeed` survives as a computed readonly property (`CommandedVelocity.Length()`), so reads still compile
  and writes do not. It exists so the server-side movement-anomaly check can measure ONLY the denial: rebuilding
  that product downstream is what made a swimming or wading player read as a speed hacker. It is a vector and not
  a scalar because the check needs the direction of travel too, and under `MoveTuning.AirMomentum` that is the
  conserved `HorizontalVelocity` rather than the input. Same "the sim exports what it knows" pattern as
  `ClimbRate`.
- **`MoveState.HorizontalVelocity`** (16.0.0) - `Vector2` (XZ, m/s), the CARRIED airborne inertia and new
  replicated state (`MovementState.HorizontalVelocityXQ` / `HorizontalVelocityZQ`). Maintained on EVERY tick
  regardless of `MoveTuning.AirMomentum` and consumed only when it is on, so with momentum off the field is
  written and never read. What is stored is the step's intended velocity CLIPPED to what the collision resolve
  delivered, projected along its own direction and clamped into `[0, |intended|]`. The resolve carries its achieved
  horizontal delta directly, so a slow free flight at overworld coordinates never loses speed by subtracting two
  large positions. Free flight leaves it exactly
  untouched, a head-on wall clips it to ~0, a glancing wall sheds magnitude and keeps direction, and no
  depenetration nudge or play-area clamp can ever inject speed into it. `SwimStep` replaces it with the swim's own
  commanded velocity, so a flight into water drops its arc at the waterline. `default` (zero) is "carrying
  nothing".
- **`CharacterMovement.IntendedHorizontalTargetAtSpeed(position, cmd, dt, speed)`** (14.27.0) - the unconstrained
  target a command reaches in one step at an EXPLICIT speed. The existing `IntendedHorizontalTarget(..., tuning,
  speedScale)` delegates to it for legacy commands. Precise tuning intent uses the shared resolved axis/facing
  fraction and effective walk/run pace. Precise scalar intent shares the camera resolver, preserves finite nonzero
  input below the legacy dead zone and applies the caller's already resolved speed once. Public signatures and old
  unflagged behavior are retained. Correct for any caller whose travel direction is its input direction, which is
  every grounded step and every airborne one without momentum.
- **`CharacterMovement.IntendedHorizontalTargetAtVelocity(position, velocity, dt)`** (16.0.0) - the vector form,
  `position.XZ + velocity * dt`. No command and no camera basis, because the direction comes from the velocity.
  Pair it with `CommandedVelocity`. This is the form the movement-anomaly check uses.
- **`MovementMedium`** - the fluid medium at one world sample the medium provider returns: `WaterSurfaceY`,
  `InWater`, `WadeSpeedScale` (a per-sample zone multiplier, default 1). `default` / `MovementMedium.Dry` is dry land.
- **`MoveState.LandingImpactSpeed`** (17.26.0) - sim-local step OUTPUT (not replicated): the DOWNWARD speed in m/s,
  non-negative, that this tick's landing erased, captured before the ground contact zeroes `VerticalVelocity`. Set
  on exactly the tick a character transitions airborne to grounded and 0 on every other tick, so it is a per-tick
  EVENT rather than carried state. It is the authoritative fall-damage input, following the `StepDeltaY` precedent
  of exporting the fact the sim already computed: the speed is gone by the time anything downstream can read the
  state, so without it a game has to finite-difference a position across the very tick the ground clamp moved it.
  Inherently capped by `MaxFallSpeed`, which is terminal velocity and therefore physical. A landing that a
  BUFFERED JUMP re-launches on the same tick still reports its impact (so `Grounded` may be false while this is
  nonzero), because suppressing it would let a bunny-hop cancel fall damage. Swimming never fabricates one (a swim
  tick is never grounded). A spawn or teleport reports about `Gravity * dt` on its first tick, honestly, since
  `default(MoveState).Grounded` is false, so **consumers should threshold** rather than treat any nonzero value as
  a fall. The server-side read path is NetWorld's `WorldServer.OnAfterTick` / `ShardedWorldServer.OnAfterTick`.
- **`MoveState.SupportGranted`** (17.29.0) - sim-local step OUTPUT (not replicated): `true` on a tick that RESOLVED
  support, read BEFORE the jump consumes it. `Grounded` is the state the tick ENDED in, and those are not the same
  fact: the jump step launches off the support the tick just found and sets `Grounded` false on the way out, so a
  player holding the button reports false on every tick of a hop cycle and any support granted underneath is
  invisible. That gap is what let a 21 m cliff climb read as ZERO footing grants while it was taking a wedge grant
  every few seconds ([#468](https://github.com/APKiwiOrg/KhaozEngine/issues/468)), so this is the signal a
  server-side anomaly check or a telemetry recorder needs to see a character finding footing where the terrain
  grants none. Set on EVERY supported tick rather than only on transitions (a transition is still derivable by
  comparing it with the previous tick's), `false` on a swim tick, and mirrored server-side onto
  `MovementState.SupportGranted` as a sim-local field exactly as `LandingImpactSpeed` is.
- **`MoveState.FacingYaw`** (17.26.0) - the CARRIED heading in radians, in the same convention as
  `MoveCommand.CameraYaw`: 0 faces world -Z, a positive angle swings toward -X, canonical range `[-pi, pi)` with
  the low end inclusive. See "Authoritative facing" below. It affects NO position output, which is what makes
  every existing game bit-identical across the feature. Replicated as `MovementState.FacingYawQ`.
- **`MoveTuning`** - all speed and feel constants:
  `WalkSpeed` / `RunSpeed` / `CapsuleHalfHeight` / `MaxSlopeRadians` / `CapsuleRadius` (default 0.4) /
  `StepHeight` (default 0.4) /
  `Gravity` / `JumpSpeed` / `MaxFallSpeed` / `CoyoteTime` / `JumpBuffer` / `AirControl` / `GroundedEpsilon` /
  `WadeStartDepthFraction` (default 0.15) / `WadeEndDepthFraction` (default 0.65) / `WadeMinSpeedScale` (default 0.45) /
  `SwimEnterDepthFraction` (default 0.65) / `SwimExitDepthFraction` (default 0.55) / `SwimSpeed` (default 2.5) /
  `SwimSurfaceSubmersionFraction` (default 0.6) / `SwimBuoyancyStiffness` (default 8) /
  `MaxStepClimbSpeed` (default 3.5) / `AirMomentum` (default false) / `AirBrakeAccel` (default 0) /
  `FacingTurnSpeed` (default `float.PositiveInfinity`, which snaps) /
  `TractionHysteresisRadians` (default 3 degrees) / `SlideFrictionRampRadians` (default 8 degrees) /
  `StrafeSpeedScale` (default 1) / `BackpedalSpeedScale` (default 1) / `BackpedalAllowsRun` (default true).
  The selector, contact foot fraction and ordinary water policy are init-only properties outside that list.
- **`MoveSector`** (17.30.0) - which directional sector a command's axis falls in relative to the character's
  facing: `Forward` / `Strafe` / `Reverse`. Returned by `CharacterMovement.Sector(cmd)`, and what the directional
  speed scales are charged by while `MoveCommand.FaceCamera` is held. Public so presentation (which locomotion
  animation to play) reads the same answer the movement did rather than a hand-copied predicate.
- **`ContactShell`** (`KhaozEngine.Locomotion.Contacts`) - the contact controller's shell for callers outside
  locomotion: the upright capsule from `feet + StepHeight` to `feet + 2 * CapsuleHalfHeight` that blocks walls and
  ceilings. `Validate(tuning)`, `Shape(tuning)` and `Centre(feet, tuning)` delegate to the controller's own shell
  geometry, so the body model has one implementation. `KhaozEngine.MapDoc.Physics` sweeps it for physical clearance.

## Jump apex at a fixed step

`JumpSpeed` is a launch velocity, not a height. `JumpSpeed^2 / (2 * Gravity)` gives the continuous arc's
apex. `CharacterMovement.Step` applies gravity before moving, so its sampled apex is lower. The unchanged
default launch of 9.79796 m/s with gravity 25 m/s^2 has a continuous apex near 1.92 m and peaks near 1.76 m
at a 30 Hz fixed step.

Use `MoveTuning.JumpSpeedForApex(apexMetres, gravity, stepSeconds)` to choose a launch for that fixed step:

```csharp
const float stepSeconds = 1f / 30f;
var tuning = MoveTuning.Default;
tuning = tuning with { JumpSpeed = MoveTuning.JumpSpeedForApex(1f, tuning.Gravity, stepSeconds) };
```

The helper computes `sqrt(2 * gravity * apexMetres) + gravity * stepSeconds / 2` with double intermediates.
It accepts a finite nonnegative apex and finite positive gravity and step duration. Invalid arguments throw
`ArgumentOutOfRangeException`. A launch beyond the finite float range throws `OverflowException`.

Use the same gravity and fixed step when calling `CharacterMovement.Step` on authority and prediction. For
free flight under constant gravity, with no collision or other vertical intervention, the corrected parabola
peaks at the requested height. Its sampled peak is lower by at most `gravity * stepSeconds^2 / 8`, before
float rounding. The helper does not change the default tuning or compensate for variable steps, ceilings,
swimming, support changes or other forces.

## Player state publication

`PlayerMovementPublication` owns the state a player carries between steps. `MovementStateQuantization` owns
its unchanged wire grids. `EffectiveMovementBinding.StepPlayer` and `StepPlayerTowards` prepare the canonical
input, execute the real controller and publish the canonical result under the same query lease. Use them for
player simulation and certified Drop execution. NetWorld applies this policy to forward prediction, pending
replay, both authorities and admitted placements. The local Contact `CharacterController3D` uses it too.

`CertifyPlayerPlacement` performs the same cold classification as `ValidatePlacement` and returns an opaque
`MovementColdPlacement` on success. `StepPlayerWithPlacement` can consume it for one identical first player
Step in the same read. Copies share that single use. The certificate binds raw and prepared state bits,
selection, frame, binding identity (including immutable tuning, water policy and composition), boundary and
exact lease. The controller authenticates the current generations and reconstructs selection before reuse.
A default, consumed or mismatched certificate takes the regular validation path. Keep the certificate inside
the caller's read scope, discard it on correction or replay, and never serialize it. Disposal invalidates
its use. `StepPlayer` always performs cold placement validation. Its numeric water and proposal queries may
still reuse exact results, so it is not a switch to an uncached kernel. Those caches never authenticate a lease
or extend a placement certificate across reads.

Horizontal velocity rounds independently per axis to 1/256 m/s and clamps to +/-127 m/s. Speed scale uses the
existing offset-from-one 1/1024 grid and 0 through 8 range. Heading and climb rate keep their existing wire grids.
The next ascent average starts from the positive decoded climb signal, exactly as owner reconstruction and
handoff do. A previous `StepDeltaY` is cleared before the next step. New step events and the unconstrained
`CommandedVelocity` remain available to their consumers without quantization. Pose, vertical velocity, both feel
timers, water excursion and commitment remain exact.

Rounding is IEEE binary32 ties-to-even implemented with bit operations. The grid arithmetic uses explicit
float operations and no platform math library. The same input bits therefore publish the same bits on Linux,
macOS and Windows. Horizontal and speed-scale quanta are powers of two, so their decodes are exact.

Raw `Step` and `StepTowards` remain full precision for unreplicated locomotion. Ordinary NPC steering does not
inherit player wire limits. An NPC explicitly executing a certified Contact Drop must execute that proof's
publication policy, which `NpcGroundMovement.Step` does for `Dropping`.

## Airborne momentum (16.0.0, opt-in)

Off by default. With `MoveTuning.AirMomentum = false` a character in free flight has no inertia: the horizontal is
recomputed from the command every tick, so a mid-air `SpeedScale` change collapses a committed arc and releasing
input stops horizontal travel dead. That is the pre-16.0.0 model and it is what every game gets until it opts in.

With `AirMomentum = true` the AIRBORNE step flies the carried `MoveState.HorizontalVelocity` instead. A jump at
speed S travels its whole arc at S whatever the command does afterwards, releasing input holds both speed and
direction, and pressing into the arc can ACCELERATE it but never brake it. **Grounded motion is untouched either
way** - it stays instant-to-target with no acceleration and no friction. `AirControl` becomes the STEERING
authority over the direction of travel rather than a speed scale, which gives it a reading it never had: `1` is
still full control (an instant 180 mid-flight, still at the carried speed), and `0` is now a true ballistic arc
rather than "frozen horizontally in mid-air". Between those endpoints it blends once per simulation tick, without
`dt` scaling. A different tick rate changes the bend over the same airtime. Keep prediction and authority on the
same fixed tick rate. `AirBrakeAccel` below is a rate per second and does use `dt`.

`MoveTuning.AirBrakeAccel` (m/s^2, default 0) bleeds a conserved speed down toward a STRICTLY SLOWER commanded
speed, stopping there and never going below it. `0` is pure conservation. It is there for a root or a snare
landing mid-flight, and it is the one knob that dials back toward the old feel without turning momentum off. It
never accelerates: braking is its job alone and steering is the blend's, and the two deliberately do not overlap.

Networked play needs nothing extra - the carried velocity replicates and survives a reconcile - but it is a wire
break, see `KhaozEngine.NetWorld/README.md`. Rationale and the full per-tick resolve are in
`docs/design/AIRBORNE-MOMENTUM-DESIGN-2026-07-26.md`.

## Authoritative facing (17.26.0)

Which way a character POINTS is now part of the movement model rather than something each presentation layer
re-derived from a position delta. That derivation cannot turn a stationary character at all, and it reads a fast
diagonal or a slope walk as a turn that never happened.

`MoveCommand.FaceCamera` selects the target: with it set the character turns toward `CameraYaw` whatever the move
axis is doing, and without it toward the yaw of the commanded world-space move direction while there is input, or
the current heading when there is none (an idle character holds its heading rather than snapping to a default).
The result is `MoveState.FacingYaw`, carried tick to tick, radians, **0 faces world -Z and a positive angle swings
toward -X** - the basis the step already resolves a camera-relative command in (forward is
`(-sin yaw, 0, -cos yaw)`), so a character walking straight forward under camera yaw `y` faces exactly `y`.
Canonical range `[-pi, pi)`, low end inclusive. Convert with `CharacterMovement.FacingYawOf` and
`CharacterMovement.WrapYaw`. A consumer whose gameplay basis is the opposite converts at its own boundary, once.

`MoveTuning.FacingTurnSpeed` (rad/s) rate-limits the turn, always along the SHORTEST ARC, and lands exactly on the
target on the tick the remaining gap fits inside one step's budget - so a rate changes how long a turn takes and
never where it ends. The default `float.PositiveInfinity` SNAPS, deliberately rather than some plausible finite
rate: before facing became authoritative state a consumer pointed its model straight at `CameraRelativeDir` with
no smoothing, so infinite is the feel every existing game already has. A finite value (2 to 10 rad/s is the usual
range) leans the body into its turns and does so identically on the server, in client prediction and on every
remote, because the turn is part of the authoritative step rather than a smoother each end runs its own version
of. A value of 0, which is what a bare `default(MoveTuning)` reads, FREEZES the heading rather than meaning "no
limit": treating 0 as unlimited would make the un-configured case the most aggressive setting there is.

The HEADING is an OUTPUT and nothing else (the `FaceCamera` FLAG is a different matter since 17.30.0: see
"Directional speed under `FaceCamera`" below). No position, velocity or grounded value is derived from it, so
every existing game is bit-identical on position across the feature. Networked play needs the heading on the wire
(it is carried state that the next tick turns FROM), which is a wire break: see `KhaozEngine.NetWorld/README.md`.
Rationale and the phase plan are in `docs/design/PHYSICS-LOCOMOTION-DESIGN-2026-08-02.md`.

## Directional speed under `FaceCamera` (17.30.0)

A character that turns to face wherever it walks has no reverse. One pinned to the camera does, and the usual
third-person feel charges for it. Three knobs, consulted ONLY while `MoveCommand.FaceCamera` is held:

| Knob | Default | What it does |
| --- | --- | --- |
| `MoveTuning.StrafeSpeedScale` | `1` | Speed multiplier in the strafe sector. Run honoured. |
| `MoveTuning.BackpedalSpeedScale` | `1` | Speed multiplier in the reverse sector. |
| `MoveTuning.BackpedalAllowsRun` | `true` | Whether the run bit is honoured while backing up. `false` puts the reverse scale on `WalkSpeed`. |

All three are neutral by default, so a game that never sets them is bit-identical to every release before 17.30.0.
Without `FaceCamera` nothing is consulted at all.

**The sector rule.** `CharacterMovement.Sector(cmd)` classifies the command's own camera-relative axis (never a
world vector) into `MoveSector.Forward` / `Strafe` / `Reverse`. With `a = |Move.X|`: `Move.Y >= a` is forward,
`Move.Y <= -a` is reverse, everything else is strafe. An absolute value and two comparisons, so it is exact on
every head, needs no `atan2`, and does not care about the axis's LENGTH (half a stick deflection classifies as a
full one does). Forward and reverse are CLOSED wedges, which is what decides the boundary rays: exactly 45 degrees
is forward and exactly 135 is reverse. That matters because a keyboard lands on them - the WASD axis is built from
whole +/-1 components, so W+D IS the vector `(1, 1)`, and reading the most common forward diagonal in the game as
a strafe would be wrong. Mirrored, S+D is a retreat with a lean rather than a sidestep. An idle command reads as
`Forward`, the sector that scales nothing. `Sector` is public so a consumer picking a locomotion animation reads
the same answer the movement did.

**Where it applies.** The scale multiplies the resolved speed FRACTION at the player entry point, so it composes
once with `MoveState.SpeedScale`, the wade ramp, the medium's zone scale and `AirControl` in whatever combination
the tick is in, and it is inside `MoveState.CommandedVelocity` - which is what NetWorld's anti-cheat measures its
correction against, so a backpedalling player is denied nothing rather than reading as a full-speed correction on
every tick. Airborne command speed scales exactly as grounded does. A committed `AirMomentum` arc does NOT (the
carried velocity is not a command, so the scale steers it and never shrinks it). The world-space
`StepTowards` agent path has no camera and no sectors, so an NPC is untouched. A negative or NaN scale reads as 0
rather than reversing travel, and 0 itself is legitimate, with its ticks treated as idle downstream.

## Usage

```csharp
using KhaozEngine.Locomotion;

// Horizontal-only (top-down / no air):
Vector3 next = CharacterMovement.Step(pos, new MoveCommand(move, run, cameraYaw), dt,
                                      terrain.GroundHeight, MoveTuning.Default);

// Vertical physics (gravity + jump + swept 3D collision):
MoveState s = CharacterMovement.Step(s, new MoveCommand(move, run, cameraYaw, jump), dt,
                                     terrain.GroundHeight, MoveTuning.Default,
                                     groundNormal: terrain.GroundNormal, world: physicsWorld);
// s.Position, s.VerticalVelocity, s.Grounded

// Server-authoritative enemy NPC: same collision as the player, steered by a world heading.
Vector2 toTarget = Vector2.Normalize(new Vector2(target.X - a.Position.X, target.Z - a.Position.Z));
a = CharacterMovement.StepTowards(a, toTarget, run: true, dt,
                                  terrain.GroundHeight, enemyTuning,
                                  groundNormal: terrain.GroundNormal, world: physicsWorld,
                                  clampXz: bounds.Clamp);
```

Depends on `KhaozEngine.Primitives` and `KhaozEngine.Physics` (the `IPhysicsWorld` seam). No input, render,
or netcode dependency. Part of the `Foundation` umbrella metapackage.

Part of [KhaozEngine](https://github.com/APKiwiOrg/KhaozEngine).

### Explicit play-area certificates

The explicit entry points optionally accept `MovementBoundary`. Its immutable physics-frame snapshot
classifies the starting centre, proposes constrained motion and certifies every complete segment.
The same resolver rechecks it after solid/water corrections. Rectangle and circle factories use exact
dyadic membership, including the affine endpoint that a stored float can round inward. A failed
boundary proof publishes no prefix. A known outside placement is PlacementRefused.
