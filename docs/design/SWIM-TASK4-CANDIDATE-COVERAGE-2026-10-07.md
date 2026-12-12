# Swimming Task 4 candidate coverage

Status: historical candidate proposal with the installed rotated-box, hull, mesh and compound extensions recorded below.
The checkpoint sections retain their original evidence. Current restrictions live in the
[backend README](../../KhaozEngine.Physics.Jolt/README.md).

## Final general-family acceptance

The [general-sweep acceptance record](CERTIFIED-GENERAL-SWEEPS-2026-10-18.md#task-6-captured-content-evidence-and-gb-r13)
completes #1355 for admitted rotated boxes, installed hulls, finite one-sided mesh triangles,
spheres, capsules, cylinders and supported flat compound descendants. It adds actual acquired
cost-scene ticks and player-scale captured Grimhollow stairs. Both split and eight-hull compound
installations retain installed vertex/centroid identity. Off-tangency quarter-turn ascent/descent
advances every tick and reaches the exact Euclidean 1 mm arrival ball at both physics origins.
At the general-sweep baseline, the six exact-edge rows retained Clear shell sweeps and Unsupported
footprints with Blocked movement. [Lane C](CONTACT-CONTROLLER-FOLLOWUPS-C-2026-10-19.md) resolves
#1494 using represented support. Those unchanged rows now complete and advance, with the historical
real-quaternion/represented-matrix discriminants retained. No support, roof, raw identity, reach or lifetime rule changes. GS-3 ceilings,
GS-9 sidedness/culling, GS-10 non-rigid seam refusal and whole-query atomic refusal remain binding.
Native G1b, SG-12/#1334 timing/cost, navigation, release and consumer adoption remain separate.

## Candidate coverage on Jolt

The adapter authenticates a snapshot of installed native leaves under the selected read interval.
Each retained leaf has represented placement and geometry. Outward leaf bounds and the represented
triangle bounds index support bounded candidate selection. Eligibility is classified at publication
so a query can check the selected numerical domain before traversing its aperture. Mobility and
view exclusions apply to both domain checks and traversal. Installation failure or stale evidence
cannot authorize a Clear. An early hit still requires every relevant descendant to complete.

See the [current sweep design](CERTIFIED-GENERAL-SWEEPS-2026-10-18.md) for placement, primitive
proofs and atomic refusal. The remaining checkpoint evidence records the original Bepu
implementation and its test fixtures.

## Historical aperture fixture checkpoint

Eight pure aperture facts compiled and failed at the absent helper type after independent endpoint
rounding controls passed. Zero passes/skips, exit 1 in `/tmp/swim-aperture-red.log`. No tree preflight
or bound-metadata production was present. These cases address query enclosure only.

The aperture helper passed all eight unchanged direct assertions, zero failures/skips, exit 0 in
`/tmp/swim-aperture-green.log`. It uses the unchanged path/interval primitives and publishes both
bounds only after every axis succeeds. Tree traversal and registration evidence remain unimplemented.

## Preflight value and fixture proposal

The internal `CapsuleTreePreflight.TryValidate(in Tree tree, Vector3 min, Vector3 max,
int maximumNodes, int maximumLeaves, int maximumPending, out int nodes, out int leaves,
out int pending)` reports counts only on complete success. All outputs are zero on refusal.
Maximum accepted policy values are 8192 visited internal nodes, 4096 visited leaves and 128 pending
B branches per tree. These are query-work limits, not tree/world-size limits. Pruned subtrees do
not consume their descendant visits. Two trees therefore have at most twice the per-tree work cap,
with an independent later aggregate candidate cap. All caps enter the eventual backend policy identity.

The pending cap stays below the pinned enumerator's fixed stack capacity. Both traversals use its
A-first/B-pending order. Validate live NodeCount/LeafCount before buffer access and child indices
against those counts, never merely against allocated capacity. Refuse invalid query bounds, visited
bounds, cycles exhausting work/stack or unsupported policy sizes without exposing partial counts.
The preflight is not a canonical topology, geometry or registration validator.

Twelve prepared facts use owned finite tree buffers. Known A-heavy and reversed three-leaf trees
have different pending peaks (2 versus 1). Other cases cover empty/single-leaf closed contact against
the real pinned enumerator, node/leaf/stack exhaustion, live-count versus capacity indices, malformed
bounds, a bounded cycle, invalid inputs and subtree pruning. Malformed trees are never passed to the
raw backend enumerator. These are traversal-preparation fixtures, not a native or selected-world proof.

## Mutation inventory refinement, source only

Current physical mutation entry points are below. Static registration hooks alone are insufficient.
Even a selected statics query can encounter sleeping-body leaves in the static tree, and a wake can
transfer them. Unsupported finite bound geometry and structurally invalid stored bounds must remain
distinct. Excluding an invalid leaf does not prove that its ancestors still bound other selected leaves.

| Entry point | Evidence affected |
| --- | --- |
| AddStatic / RemoveStatic | Shape lifetime, handles, static leaves and ancestor bounds |
| AddDynamic / RemoveDynamic | Active/sleeping leaves, shape lifetime, constraints removed with a body |
| AddConstraint / RemoveConstraint | Shapeless anchor lifetime and body wake/removal effects |
| SetConstraintTarget | Wake and active/static tree membership effects |
| SetDynamicVelocity | Wake and active/static tree membership effects |
| Step | Pose integration, bounds, refit/refinement and sleeping/waking |
| Rebase | Every pose, source origin/frame and all updated bounds |
| Dispose | Permanently unavailable source |
| QueryView.Dispose | Receiver becomes unavailable, with existing changesGeometry=false semantics |

One possible fail-closed bookkeeping design needs no QueryLease signature or EnterMutation change.
After entering a physical mutation, capture evidence only if its stamp matches the exact previous
GeometryGeneration, then invalidate it before any write. An explicit successful completion can carry
it forward only when that operation's full effect was audited, its original stamp was valid and no
nested/unexpected generation intervened. A missed hook leaves a generation gap. A later unrelated
successful hook cannot bridge that gap. Partial failure leaves evidence invalid. No catch/finally may
unconditionally advance the stamp.

This is a proposed implementation pattern, not permission to treat every successful operation as
preserving geometry. Each row still needs its exact disposition, including known pre-write refusal,
unsupported geometry, invalid stored bounds and any allowed recovery. No mutation hooks or lifecycle
changes have been implemented. Any required EnterMutation/QueryLease delta returns to the shared-seam
review before editing, as agreed with the feature owner.

The first preflight invocation stopped at fixture compilation, CS0246 for `IBreakableForEach<>`
at line 188. The required BepuUtilities root import was omitted. No tests executed and no capability
RED was established. Exit 1 in `/tmp/swim-tree-preflight-red.log`, with production still absent.

Restoring the single import produced valid compilation and twelve expected missing-helper failures,
zero passes/skips, exit 1 in `/tmp/swim-tree-preflight-red2.log`. Leading raw-enumerator/capacity controls
passed where reached. Assertions after a missing-helper call remain unexecuted until GREEN.

The preflight implementation passed all twelve unchanged direct assertions, zero failures/skips,
exit 0 in `/tmp/swim-tree-preflight-green.log`. The A-first pending peaks, raw valid-tree controls,
live-count refusals and zero outputs on incomplete traversal now have finite behavior evidence.
Topology, installed geometry bounds, mutation tracking and selected-world completeness remain separate
premises. No public sweep forwarding or registration hook was added by this slice.

## Evidence bookkeeping fixture proposal

The next isolated helper is a lifecycle guard, not a second lease, registry or geometry proof.
`CapsuleSweepEvidence(object source)` starts only from the caller premise of a newly constructed,
known-empty source at generation zero. Future backend integration must create it once in the owner,
never recreate it to repair an already mutated source. `IsCurrent(object source, long generation)`
requires reference identity and the accepted generation. It neither acquires a gate nor samples data.

`BeginMutation(long advancedGeneration)` immediately invalidates readiness and returns an instance-
bound token. It may carry evidence only from exactly advancedGeneration-1. `CompleteMutation(token,
long currentGeneration, bool recordsComplete)` accepts only that exact pending token, owner,
generation and complete-record assertion. Otherwise it clears pending/readiness. Abandoned, missing,
replayed, foreign, out-of-order and incomplete completions cannot be healed by an unrelated success.
No automatic recovery or generation reset is included.

Twelve prepared facts pin those lifecycle transitions, including distinct source objects equal by
value. They do not prove actual registration facts or mutation-hook coverage. Real backend hooks,
known pre-write failures and the complete mutation inventory still require separate integration proof.

The twelve lifecycle facts compiled and failed at the absent `CapsuleSweepEvidence` type, zero
passes/skips, exit 1 in `/tmp/swim-evidence-lifecycle-red.log`. No lifecycle behavior or actual
registration proof is inferred from this RED result.

The lifecycle helper passed all twelve unchanged direct assertions, zero failures/skips, exit 0 in
`/tmp/swim-evidence-lifecycle-green.log`. Source/token identity, immediate invalidation and persistent
refusal now have isolated behavior evidence. Known-empty initialization, the actual source generation,
physical gate ownership and complete registration records remain caller premises. No backend hook or
geometry certificate was added by this slice.

## Integrated backend batch

The next implementation/test batch is the actual optional backend sweep, not another isolated value
helper. Thirty-two prepared facts use the real Bepu owner or its exact restricted view and actual read
leases. At this historical checkpoint production did not implement IPhysicsCapsuleSweep, so initial
RED expected missing backend capability after valid setup. No native producer or movement adoption is part of this batch.

Planned production scope:

| File | Responsibility |
| --- | --- |
| `BepuPhysicsWorld.SweepBounds.cs` | Derived per-registration bound status, actual stored-bound observation, source count checks and bounded unsupported-selection checks |
| `BepuPhysicsWorld.CertifiedSweeps.cs` | Input/filter domain, current evidence, checked aperture/tree preflight, bounded selected collection, complete per-leaf dispatch and earliest-bracket aggregation |
| `BepuPhysicsWorld.SweepMutations.cs` | Existing-generation transaction bookkeeping and audited record refresh after successful physical mutations |
| `BepuPhysicsWorld.cs` | Initialize evidence once after creation of the known-empty simulation and hook all physical mutation entry points already inventoried |
| `BepuPhysicsWorld.Rebase.cs` | Refresh every translated static/dynamic bound, including the successful no-op generation transition |
| `BepuPhysicsWorld.QueryView.cs` | Only the optional sweep interface and its exact receiver/exclusion forwarding |

No EnterMutation/QueryLease or feature-query method change is planned. Each physical operation begins
evidence bookkeeping after the existing generation increment. Failed operations never complete it.
Successful completion is conditional on the original token and all required record checks. Read-lease
refusal occurs before that increment and before bookkeeping, preserving unchanged evidence.

Observe actual registered shape, pose and stored broad-phase bounds under the owner's gate. Finite
ordered stored bounds are a structural prerequisite. For an identity box, require those bounds to
contain the pinned binary32 box-face calculation. Combined with the outward query aperture and the
monotonic-rounding argument, this permits conservative stored-bound expansion. Other geometry bounds
remain explicitly unproved. Unproved selected bounds refuse even outside the raw aperture. Explicit
view/mobility exclusion may omit them only while tree structure/bounds remain valid. No invalid stored
bound may be silently discarded merely because its object is excluded.

Static records update on registration/removal and all refresh on rebase. Dynamic bounds need refresh
after operations that can integrate, wake or transfer bodies, including static and constraint changes.
The initial correctness implementation may revisit registered dynamics at mutation completion. That
cost is explicit and needs measurement before finish. It is not a per-query world scan or permission
to add an unbounded acquisition walk. Existing legacy movement/query outputs remain unchanged.

Complete source counts compare the existing handle/reverse maps, derived records, actual static count
and the sum of active/static broad-phase leaves. Shapeless constraint anchors do not contribute leaves.
Missing or partially failed writes invalidate evidence persistently. A later successful add cannot
heal them. Unsupported but structurally valid records remain distinguishable from incomplete records.

Before raw overlap enumeration, both exact tree/aperture preflights must succeed in the same gate.
Collection bounds every examined callback, including excluded entries, and keeps refusal sticky across
trees. Use a 4096 aggregate callback/candidate cap and a 4096 unsupported-record examination cap, in
addition to the preflight's per-tree caps. Each admitted selected leaf receives the same original path.
Any unresolved leaf refuses the complete result, including when another leaf already reports Hit(0).
Across complete Hit brackets, min(lower) and min(upper) enclose the earliest event. Their width is
bounded by the maximum admitted per-leaf error. Clear requires every selected leaf to certify Clear.
These capacities, numerical domain and policy versions enter the later profile identity integration.

Fixture coverage includes owner/view queries, insertion order, exclusions, filters, thin walls,
ceilings, bed-plus-wall, closed endpoints/start contacts, invalid requests, unsupported bounds away
from the aperture, live add/remove/handle replacement, dynamic velocity/step/removal, rebase/no-op,
leased mutation refusal, successful constraint changes, actual partial constraint failure, an injected
missed generation hook, receiver disposal and one finite 4097-static capacity case. The latter uses
non-overlapping small boxes, checks actual leaf count and bounded preflight refusal, and never invokes
the raw overlap enumerator directly on that over-budget tree. There are no loops of test runs or stress
loads. The partial-failure fixture observes the newly allocated shapeless anchor before asserting
persistent refusal, rather than inferring partial mutation from an exception alone.

The initial identity-box sweep/bound domain was this checkpoint's backend capability limit. These
fixtures alone did not finish Task 4, general-shape support, the full movement resolver or native G1b.
The final general-family acceptance above supersedes that shape limit, with native G1b still separate.

Integrated RED compiled and all 32 facts failed at the expected missing IPhysicsCapsuleSweep backend
capability (25 owner, 7 view). Zero passes/skips and no compiler/setup failure, exit 1 in
`/tmp/swim-backend-red.log`. Assertions and capacity population after the capability check remain
unexecuted. This is capability absence evidence only.

### Allocation compatibility refinement

Hooking the isolated class-token helper into every mutation would allocate a token on each existing
allocation-free SetConstraintTarget call. The integrated batch therefore carries immutable tokens by
value, with the same exact owner reference and a checked, never-reset local issuance number. Completion
requires the complete pending issued identity, generation and carry state. An older successful token
cannot authorize a newer pending mutation. This is local bookkeeping only, not a source registry, wire
identity or change to the actual read-lease object. Issuance overflow leaves readiness/pending cleared.

The original twelve lifecycle assertions remain, with one new previously-successful-token replay
control. The existing SetConstraintTarget_SteadyState_AllocatesNothing regression is required alongside
the integrated batch. No allocation-free or integration claim is made before those commands pass.

### Pinned maintenance argument and proposed numerical bound

The backend keeps the authoritative topology. The wrapper does not accept arbitrary external trees as
world evidence. Pinned [Tree_Add](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/Trees/Tree_Add.cs)
merges inserted bounds up the chosen path. [Tree_Remove](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/Trees/Tree_Remove.cs)
repairs leaf/parent links and refits removal ancestors. [Tree_Refit](https://github.com/bepu/bepuphysics2/blob/v2.4.0/BepuPhysics/Trees/Tree_Refit.cs)
uses componentwise minimum/maximum unions. BroadPhase maintains the private leaf-reference array when
adding or swapping a removed leaf. The same gate binds preflight and enumeration to this maintained tree.
These source invariants are distinct from the preflight's finite traversal/count checks.

The source audit also found that binned-refinement selection uses float area/count-weighted costs.
Finite stored coordinates alone do not bound intermediate costs. The proposed initial certified domain
therefore requires every stored broad-phase coordinate to lie within +/-1,000,000 local metres. This
keeps extents and the pinned int-count-weighted area costs well below binary32 overflow. Rebase/local
frames remain the route for larger logical worlds. This is an explicit conservative backend bound,
not approval of native residency or a world-size limit. Excluding an object cannot erase an unsupported
structural tree bound. Leaving this domain invalidates evidence, with no automatic recovery path.

Two new facts are authored before this guard is implemented: the inclusive stored-bound limit versus
the next float, and an out-of-domain bound on an excluded object. Their expected first result is refusal
assertion failure from today's unguarded backend, alongside the first execution of the original 32
integrated cases. No extreme overflow or stress scene is run. The bound is not claimed validated yet.

First integrated validation stopped at compilation in SweepBounds.cs, CS0206/CS1061 at lines 24/26.
The StaticHandle indexer returns StaticReference, not the raw Static record. No original 32 case or
proposed-domain case executed. Exit 1 in `/tmp/swim-backend-first.log`. The corrected access must use
the already validated dense integer index. No formula or assertion change is indicated by this failure.

Corrected first validation compiled. All original 32 integrated cases passed, including the finite
capacity, actual partial mutation, exclusion/filter and source-lifecycle controls. Both proposed-domain
cases failed only at their final refusal assertions, returning Clear with encoded distance 4. Their
preceding setup/boundary assertions passed. Total 32 passed, 2 failed, zero skipped, exit 1 in
`/tmp/swim-backend-first2.log`. This establishes desired-policy RED, not an overflow reproduction or
acceptance of the numerical bound. The guard remains absent. Tracked evidence is
[the first backend proof](../verification/2026-10-07-certified-sweep-backend-first.json).

The follow-up lifecycle/allocation command passed 14/14 with zero failures/skips and exit 0 in
`/tmp/swim-backend-lifecycle-regressions.log`, using unchanged compiled sources. This covers all 13
evidence lifecycle facts and the existing steady-state SetConstraintTarget allocation regression.
Other affected legacy checks, numerical-domain acceptance and full backend verification remain open.

The unchanged-binary affected legacy batch passed 105/105, zero failures/skips and exit 0 in
`/tmp/swim-backend-legacy-regressions.log`. It covered query leases/views, rebase, contact coverage,
explicit sweep consumer/numeric guards and constraints. No original 32-case or 14-case repeat ran.

The conservative stored-coordinate guard is now accepted for code-only implementation. It is applied
inside ReadSweepStoredBounds before either output is published. The corrected
[numerical argument](SWIM-SWEEP-NUMERICAL-DOMAIN-2026-10-07.md) distinguishes signed grouped sums below
1e25 from normalized values below 1e35, pins scale 1, excludes sentinels and records the separate
source-derived exact-epsilon gap in #1324. No upstream code was changed. The guarded batch passed
48/48 with no skips, followed by scoped format apply and verification on the exact eleven source
files. Both target projects ran style and reference analyzers. Only initializer whitespace changed.
[Tracked hashes and results](../verification/2026-10-08-certified-sweep-domain.json) retain the before
and after sources. This does not certify the whole backend or native G1b.

## Shared resolver solid-path batch

Task 4 next composes the existing sweep, full contact set and whole-set projection into the single
`MovementCapsuleResolver`. Its internal `TryResolveSolids` stage accepts a body, displacement and
live MovementQueryLease, and returns a bounded tentative polyline through a caller span. It does not
publish MoveState or approve water traversal. The subsequent combined resolver must check all those
segments against water policy, including every correction. No second nav or water collision solver
is introduced.

The stage has at most eight contact corrections and nine polyline endpoints. Incomplete queries,
invalid inputs, capacity exhaustion, stale leases and unprovable initial placement return no prefix.
Initial penetration or exact solid tangency may refuse placement under F3 rather than invent recovery.
Separated tangent motion and supported poses retain their actual capsule centres.

At each impact, gather every solid contact through skin plus the certified sweep error, then project
against the complete normal set. Extend only the existing private contact-query helper to accept this
bounded margin, preserving its default support-query behavior and expanding scope checks coherently.
No shared Physics signature or backend feature-query ownership changes. Candidate projection never
proves clearance. Every proposed prefix and projected remainder needs another certified sweep.

The implementation must account for the stored binary32 endpoint separately from the exact affine
query path. Any enclosing inflation used for endpoint rounding must be outward, remain within the
existing one-millimetre budget and refuse when unproved. A returned distance bound alone is never an
accepted placement. The tentative path is copied only after every segment and final placement pass.

Twenty-three finite tests are authored in MovementCapsuleResolverTests and its Refusals partial.
They cover both body heights, clear/zero paths, thin walls, wall and bed sliding, ceilings, tied corners
and reversed insertion, selected exclusions, a live kinematic box, mirrored approach, actual read-gate
controls, initial placement refusal, unknown geometry, cold/stale context, invalid/scope/capacity and
failure after a proved prefix. Every returned nonempty segment must correspond to an observed Clear
query on the exact selected view. These fixtures prove the solid stage only. Wet-boundary policy,
step/support correction, native geometry and full mover acceptance remain subsequent Task 4 work.

The solid stage is now implemented. First execution stopped at fixture CS9107, before any behavior
ran. An explicit decorator constructor corrected that capture warning. The unchanged 23 assertions
then reached the missing resolver type under valid real leases. After implementation all 23 passed
with no skips. [Tracked evidence](../verification/2026-10-08-capsule-solid-resolver.json) distinguishes
those attempts. The implementation gathers all active normals before choosing a retreat, accounts
for approach angle rather than fixed along-path backoff, and freshly sweeps every proposed segment.
A bounded capsule enclosure covers the stored endpoint rounding. Dedicated numerical boundary and
affected support regression checks remain pending. No water traversal or MoveState publication is
implemented by this solid-stage checkpoint.

### Stored-pose enclosure and focused acceptance

The solid stage encloses endpoint storage error instead of accepting an unchecked rounded endpoint.
For each binary32 addition it bounds the exact sum around the binary64 sum by adjacent binary64
values, then bounds the difference to the stored binary32 endpoint. An outward L1 sum bounds the
whole vector error. Inflating the capsule radius by that bound contains the endpoint connector and
the straight segment between stored endpoints. The represented cylinder conversion is checked to
contain the requested cylinder too. The total admitted inflation remains at most one millimetre.
This is a query enclosure. A complete sweep is still required for every returned segment.

Impact-pose proposals use the original displacement and an upper distance. Full binary32 coordinate
spacings plus a conservative 32-binary64-roundoff bound cover the norm/division/product/sum chain.
The positive finite float inputs keep the norm products inside the normal binary64 range. The
resolver refuses when the bracket width, pose bound and query inflation do not fit the active-contact
margin. A proposed contact point or projected vector never becomes an accepted placement by itself.

Ten independent numerical facts passed, including exact integer-dyadic checks for lost coordinate
bits, the represented cylinder, multi-axis endpoint error and a rational Pythagorean impact point.
An additional scope-boundary fact exposed a float extent addition rounding inward. It returned Known
where the requested contact region extended past the certified bound. Using double extents corrected
that measured failure. The combined affected batch passed 84/84 without skips. Scoped apply and
verify formatting passed with no source changes, with analyzers active in both target projects.
Combined water traversal, support-path correction and broader acceptance remain pending.

Four additional adversarial consumer cases now cover a bracket too wide to locate the active set,
a Hit with no active contacts, caller capacity exhausted after a slide is computed, and exhaustion
of all eight corrections. These synthetic-result cases prove refusal and bounded control flow, not
backend geometry. The real tied-corner fixture now also checks identical full polylines under reversed
insertion and observes both normals in one contact query. All 27 resolver cases passed without skips.
