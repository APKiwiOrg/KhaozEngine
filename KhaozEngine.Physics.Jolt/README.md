# KhaozEngine.Physics.Jolt

Jolt is the engine's shipped 3D physics backend. Reference this opt-in `IPhysicsWorld` adapter
in the host that installs the world. It depends on `KhaozEngine.Physics` and the matching `KhaozEngine.Native`
package, which provides the physics domain for macOS arm64, Windows x64 and Linux x64 and arm64.

```csharp
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

using IPhysicsWorld physics = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
```

The factory requires a native library with the matching ABI version and the physics exports. It probes the tick, live and rebase
preview leaf evidence records and the live origin record on the empty world. If that probe fails it reports
`PhysicsBackendUnavailableReason.MissingEvidenceRecords` through `PhysicsBackendUnavailableException`.
The world supports selected query views, authenticated read leases, floating-origin rebases and certified
collision queries.
The [consumer guide](../docs/USING-KHAOZENGINE.md#set-up-jolt) lists the refusal reasons
and NativeAOT support. See the [native physics contract](../native/README.md#physics-domain) for
query behavior, installation limits and same-build checkpoint tooling. Restore checks the envelope origin against
the live native frame before publishing any query evidence.

`JoltWorldOptions.Default` reserves 65,536 body slots, 8,192 body pairs, 8,192 contact constraints and
16 MiB of scratch per world. Adding a body past the configured limit throws `PhysicsWorldException`
with `PhysicsWorldFailureReason.InsufficientCapacity`. Set the budget at creation, for example with
`JoltWorldOptions.Default with { BodyCapacity = 100_000 }`. If the world installs native dynamic
bodies, set `PairCapacity` and `ContactCapacity` for its expected simultaneous collision load.
Grimhollow's Hollowmere installs 9,328 bodies per world. The capacity probe on engine `403a510b2` measured
21.732 MiB of empty-world native heap at 65,536 body slots. [Capacity qualification](https://github.com/APKiwiOrg/KhaozEngine/issues/2102)
The native world maintains Jolt's broadphase as bodies are installed, so navigation capture can
query a dense installation before the first simulation step.

Ordinary upright capsule queries use ideal aligned planes for interior box faces when the stored
body and leaf quaternions each describe a cube rotation. An authored quarter turn qualifies only if
its stored nonzero components have equal magnitudes. Jolt stores compound child rotations as XYZ
and reconstructs W, which can make the magnitudes unequal.
The face path applies only inside a numeric domain of 4,096 m, checked on every query from live
values. The request's swept capsule envelope, the body's centre of mass and the envelope of its
eligible box leaves around that centre must each lie within 4,096 m on every axis. Outside the
domain Jolt's contact result stands for every leaf of the body.
Inside the domain a classified face is the only answer for its leaf, including a closing contact at
the sweep endpoint or a unique nearest exit from inside the axially expanded box during penetration.
Face candidates come from one broadphase query over the capsule envelope widened
by a fixed 15.625 mm pad. The pad covers the binary32 rounding of Jolt's cached compound-local and
world bounds at that magnitude, the 1 mm primitive placement allowance and the float residue of a
stored cube rotation. Each query also confirms that Jolt's cached bound for the body lies within
the pad of its ideal box envelope, and treats a body that fails as outside the domain. No world state
feeds the pad, so a distant body cannot widen a local query.
Each face decision carries a bound on its binary64 rounding. An operation whose result is exact adds
nothing, so a contact built from exact operations is classified even on its boundary. The comparisons
along the face normal (separation, closing within the sweep and a touching start) stay below
6.4e-12 m inside the domain. The interior test projects the contact onto the face, so a shallow
approach amplifies its bound by the ratio of the tangential to the closing component of the
direction. A decision inside its bound leaves the leaf to Jolt, as do edge and corner contacts.
[The physics pipeline](../docs/PHYSICS-PIPELINE.md#jolt-box-faces) gives the derivation.
In certified sweeps, the general radius, half-length and query coordinate limits apply when a
selected leaf requires the general proof.
An identity-box-only selection retains its wider query domain after removal or exclusion of general
leaves. Selected leaf coordinates still have to be within the stored coordinate limit.
Each admitted evidence snapshot prepares its sweep eligibility once. Queries use that summary with
their mobility and static exclusions. Warm admission work depends on problem leaves and exclusions.
For identity boxes the sweep index encloses the same installed centres and half extents as the exact
solver. Native placement padding alone cannot push an identity box into the sweep work budget.

Static evidence reports mesh packing and placement drift in the current frame through
`PhysicsEvidenceFace.AuthoredDriftMetres`. A rebase measures the translation from the installation
frame. The static evidence tree widens each leaf by its drift, including bounds above 1 mm.
Map-sized captures reserve geometry work from the caller's feature limit. The allowance is capped at
seven work units per entry in the maximum 1,048,576-triangle index inventory. Leaf selection and index
construction retain separate ceilings. Refusals during capture publish no faces.
The world and its views return true for `IPhysicsStaticEvidence.MayDriftFromAuthored`. The feature overload of
`RaycastStaticEvidence` supplies the selected authored mesh triangle within its installed leaf.
Static ray evidence validates that hit against the installed inventory without collecting capsule sweep candidates.
Ordinary and static evidence rays report the same entry normal at a box edge, stock hull edge or
cylinder rim.
At a packed mesh seam, both return the incident triangle that most opposes the ray when the shared
edge is inside the leaf's drift bound across the ray. The solver's point and distance are preserved.

Installation audits primitive placement against the exact normalized authored rotations, including compound
leaves and cylinder recentering. A bound above 1 mm refuses with `PhysicsWorldFailureReason.ShapeGeometryAuditFailed`.
Mesh cooking keeps authored triangle indices across omitted exact zero-area triangles and same-winding duplicates.
If all faces are omitted or Jolt treats a remaining face as degenerate before or after packing, the whole mesh
refuses with `PhysicsWorldFailureReason.MeshCookingTriangleLoss`.
See [Evidence and certification](../docs/PHYSICS-PIPELINE.md#evidence-and-certification) for how to compare
authored geometry to an installed proof.

Rebasing advances the query geometry generation and publishes evidence in the new local frame. The
static geometry generation describes installed statics and stays stable across that frame change.
Rebase staging checks translated bounds against cached local box and mesh extents when their
orientation stays fixed. Repeated rebases reuse the outward extent projection for a rotated leaf until
its orientation changes. A binary64 comparison checks axis-aligned extents with outward rounding.
Staging performs full placement admission when these bounds cannot prove enclosure.
The native preview fills the retained readback buffer directly and retries with a larger buffer when needed.
When translated rows match the current evidence inventory, the rebase stages those rows in the
published leaf order. A stale inventory or a row mismatch takes the ordinary inventory admission path.
Successful world and view read leases contribute to the active support query capture.

Represented support capture is single-flight per leaf. Readers of the same cold leaf wait for
the first capture, then share the published representation. Capture computes only that leaf
and takes no other lock.

Large support meshes use the represented triangle bounds index to crop proposals, footprints and
neighborhoods before polygon construction. A neighborhood charges triangles whose outward bounds can
reach the probe or whose geometry domain needs validation. The selected meshes may contain up to
65,536 represented triangles in total, regardless of whether their indexes are already cached.
Index admission happens before any triangle index is built. A neighborhood that exhausts a work
budget refuses without writing elements or joins. Downward proposals can pass a back-facing
triangle when the stationary capsule axis is proved entirely behind it. Raw mesh rays keep their
one-sided behaviour. See the
[physics pipeline](../docs/PHYSICS-PIPELINE.md#evidence-and-certification).

Contact evidence reuses the world's query workspace on each reader thread. Warm reads
reuse contact samples, capture scratch and closest-feature storage. Moving kinematic meshes
reuse their placed vertex and normal buffers after topology has been captured.
Contacts on coplanar interior mesh seams keep only perpendicular witnesses. A positive Gram determinant
and two strictly interior closest parameters certify a witness orthogonal to both segments. The edge
belongs to the face, so the witness is perpendicular to the face exactly when the capsule axis is
tangent. When the interval test cannot decide, Jolt evaluates the axis dot product with the face normal
using exact expansions over the represented axis, local triangle vertices and placement coefficients.
Contact normals and separation still come from the bounded closest pair. For an endpoint against an
edge, the proof can cross-multiply the edge projection. Exposed mesh boundaries can produce lateral contacts.

Convex contact witnesses use interval bounds first to certify which side of the contact plane the
solid occupies. When the interval sign is undecided, Jolt attempts an exact proof from represented
axis and collider operands. It clears the projection denominators before testing the sign. Contact
output uses the bounded closest pair. If the proof remains undecided, Jolt refuses the whole receipt.
