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

Rebasing advances the query geometry generation and publishes evidence in the new local frame. The
static geometry generation describes installed statics and stays stable across that frame change.
Rebase staging checks translated bounds against cached local box and mesh extents when their
orientation stays fixed. It performs full placement admission when the cached bounds cannot prove enclosure.
When translated rows match the current evidence inventory, the rebase stages those rows in the
published leaf order. A stale inventory or a row mismatch takes the ordinary inventory admission path.
Successful world and view read leases contribute to the active support query capture.

Contact evidence reuses the world's query workspace on each reader thread. Warm reads
reuse contact samples, capture scratch and closest-feature storage. Moving kinematic meshes
reuse their placed vertex and normal buffers after topology has been captured.
Contacts on coplanar interior mesh seams keep only perpendicular witnesses. When the rounded edge
projection cannot settle perpendicularity, the proof uses undivided source data. For a closest pair
interior to both segments, their two directions can prove perpendicularity by spanning the face plane.
For an endpoint against an edge, the proof can cross-multiply the edge projection. Exposed mesh
boundaries can produce lateral contacts.
