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

Contact evidence reuses the world's query workspace on each reader thread. Warm reads
reuse contact samples, capture scratch and closest-feature storage. Moving kinematic meshes
reuse their placed vertex and normal buffers after topology has been captured.
