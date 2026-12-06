# KhaozEngine.Physics.Jolt

This opt-in backend implements the headless `IPhysicsWorld` seam with Jolt. Reference it in the host
that installs the world. It depends on `KhaozEngine.Physics` and the matching `KhaozEngine.Native`
package, which provides the physics domain for macOS arm64, Windows x64 and Linux x64 and arm64.

```csharp
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

using IPhysicsWorld physics = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
```

The factory requires the native library, the matching ABI and the physics exports. It reports
unavailable backends through `PhysicsBackendUnavailableException`. The world supports selected
query views, authenticated read leases, floating-origin rebases and certified collision queries.
The [consumer guide](../docs/USING-KHAOZENGINE.md#choose-a-physics-backend) lists the refusal reasons
and NativeAOT support. See the [native physics contract](../native/README.md#physics-domain) for
query behavior, installation limits and same-build checkpoint tooling.

Ordinary upright capsule queries use the plane of an axis-aligned box for interior face contacts,
including closing contacts at the sweep endpoint. In certified sweeps, the general radius,
half-length and query coordinate limits apply when a selected leaf requires the general proof.
An identity-box-only selection retains its wider query domain after removal or exclusion of general
leaves. Selected leaf coordinates still have to be within the stored coordinate limit.

Static evidence reports mesh packing and primitive placement drift through `PhysicsEvidenceFace.AuthoredDriftMetres`.
Mesh feature IDs follow the authored triangle indices across omitted zero-area triangles and exact duplicates.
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

Large support meshes use the represented triangle bounds index to crop proposals and footprint members
before polygon construction. Downward proposals can pass a back-facing triangle when the stationary
capsule axis is proved entirely behind it. Raw mesh rays keep their one-sided behaviour. See the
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
