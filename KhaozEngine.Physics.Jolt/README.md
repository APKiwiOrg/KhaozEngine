# KhaozEngine.Physics.Jolt

This opt-in backend implements the headless `IPhysicsWorld` seam with Jolt. It depends on
`KhaozEngine.Physics` and the four-RID `KhaozEngine.Native` runtime package.

Create a world with `JoltPhysicsWorld.Create(JoltWorldOptions.Default)` at host composition.
An unavailable runtime or incompatible native ABI raises `PhysicsBackendUnavailableException`.
See the [native physics contract](../native/README.md#physics-domain) for supported RIDs and
world, query and checkpoint behavior.
