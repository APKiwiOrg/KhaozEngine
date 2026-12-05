# Dependency seams: how third-party libraries stay swappable

KhaozEngine wraps almost every third-party dependency behind a **seam**: a dependency-free contract
(interfaces + value types) that the rest of the engine codes against, with the real library contained in a
separate, opt-in backend that nobody else references. [RENDER-PIPELINE.md](RENDER-PIPELINE.md) and
[PHYSICS-PIPELINE.md](PHYSICS-PIPELINE.md) are the two worked examples; this doc is the convention they share
and the map of every place it is applied.

## The rule

```mermaid
flowchart TD
    GAME["Game / engine code<br/>(codes against the seam only)"]
    SEAM["Seam package - dependency-free contract<br/>interfaces + value types, System.Numerics at most"]
    BACK["Backend package - the ONLY assembly<br/>referencing the third-party library"]
    LIB["Third-party library"]

    GAME --> SEAM
    SEAM -. implemented by .-> BACK
    BACK --> LIB
```

Three properties fall out of it:

- **Headless-testable.** The seam has no native or GPU dependency, so behaviour is tested against the contract
  (or a fake/loopback/in-memory impl) with no real device. New behaviour ships with a headless test.
- **Swappable.** A second backend is a new `KhaozEngine.<Area>.<X>` package; upstream code is untouched.
- **Pay-for-what-you-use.** Backends that pull a heavy or platform-specific dependency are **opt-in** (not in
  any umbrella metapackage) and added by id, so a consumer that does not need them does not drag them in.

### Mechanically enforced

These graph rules are not just prose. Headless architecture tests in `KhaozEngine.Tests` read the real
`*.csproj` files and fail CI when an edit breaks them:

- `ArchitectureTests.cs` - third-party containment (every third-party PackageReference stays in its allowlisted
  seam/backend home, and any new one must be added to the allowlist deliberately), the layering invariants
  (`Primitives` is the zero-dependency leaf, `Simulation` may reference `Determinism` and nothing else, the
  Foundation umbrella stays GPU-free, `App` never references `Gui`), the locked ProjectReference membership of the four umbrellas, opt-in backends staying out of
  every umbrella's transitive closure, the `Microsoft.AspNetCore.App` framework reference staying in its two web
  packages (`AspNetCoreFramework_IsContainedToWebPackages`), the INVERSE rule for the three native GPU backends (every umbrella that
  carries `Gpu` must carry all three, since 18.0.0), `Render3D` staying seams-only and ECS-free, and the repository-wide
  one-shader-toolchain rule (`NoTwoShaderToolchains`, which since 18.0.0 subsumes the narrower per-backend
  no-`Veldrid`-package guard it replaced).
- `GpuPublicApiTests.cs` - reflection guards that walk the public and protected surface of `KhaozEngine.Gpu` and
  fail if a toolchain type leaks through it, proving the GPU seam keeps the SHADER TOOLCHAIN contained. Keeping
  the toolchain off the seam is the whole of what the rule guards since 18.0.0: the backend that used to sit
  behind the seam was deleted, and the toolchain it left behind was swapped for `Silk.NET.Shaderc` plus
  `Silk.NET.SPIRV.Cross`, so the walk that names Veldrid types can no longer fail and is kept as the pattern for
  whatever the toolchain is. `ArchitectureTests.NoTwoShaderToolchains` is the live half, and it refuses the
  package rather than the type. The same walk runs over `KhaozEngine.Gpu.D3D11` for `Veldrid`, `Vortice` and
  `SharpGen`, and the live half of that one is `Vortice` and `SharpGen`: a Direct3D type in a public signature
  would load a Windows-only assembly on a platform that has none. A third guard reads each native backend's own
  assembly references, which is the only way to catch a type crossing through an INTERNAL API that no surface
  scan looks at. Its `Veldrid` rows are kept deliberately even though nothing in the graph can fail them now,
  because the walk is the pattern a future toolchain leak is caught by and rewriting it from scratch later is
  the expensive half.

**"The incumbent", throughout the GPU packages and the GPU test assembly, means the Veldrid backend deleted in
`18.0.0`.** Each of the four GPU package READMEs says so at its head. `KhaozEngine.Render.Tests` has no README
to say it in, and around forty of its GPU test classes cite that backend's behaviour in their doc comments,
because reproducing it or diverging from it deliberately is why most of those assertions exist. Those citations
are history and are kept: the numbers they pin are still the numbers the goldens were baked against.

Changing a documented edge therefore means changing the matching expectation in these tests, so the graph and
this doc cannot silently drift apart.

The internal `PhysicsFloatingPointControls` reader lives in Physics, the existing common dependency of
Physics.Bepu and TileWorld.Physics. It reads native arithmetic controls through BCL interop without a
third-party package, public API or project edge. TileWorld.Physics's internal compatibility facade
forwards to this single implementation. Both numeric caches can therefore key controls without a
backend depending on the tile adapter or changing the caller's arithmetic environment.

The internal `KhaozEngine.Physics.Geometry` namespace holds backend-neutral proof routines for
certified capsule queries, support neighborhoods, support footprints and static geometry evidence.
Physics.Bepu and Physics.Jolt use them through their references to Physics. Physics retains zero
project references. Physics.Bepu owns the managed BepuPhysics binding. Physics.Jolt references
`KhaozEngine.Physics` and `KhaozEngine.Native`. The native package dependency supplies the RID
asset with Jolt linked inside the physics domain. Only engine-owned records and tokens cross that ABI.

## Every seam in the engine

| Area | Seam (dependency-free) | Backend(s) | Third-party library |
|---|---|---|---|
| GPU / rendering | `KhaozEngine.Gpu` (`GpuDeviceContext` + `GpuInterfaces`, `GpuBackendSelector`, `GpuBackendProviders` / `IGpuBackendProvider`, and `GpuRecording`, the mandatory open-recording gate described below). It builds NO device of its own since 18.0.0 | THREE engine-owned native backends, all of which ship outside the seam and all of which are carried by the `Game2D` / `Game3D` umbrellas since 18.0.0: `KhaozEngine.Gpu.D3D11` (`KhaozEngineD3D11.Register()`), `KhaozEngine.Gpu.Vulkan` (`KhaozEngineVulkan.Register()`) and `KhaozEngine.Gpu.Metal` (`KhaozEngineMetal.Register()`), plus any other registered out-of-package provider. `KhaozEngine.Windowing.GpuBackends` registers the running platform's one, and `AppWindow` calls it at boot | Silk.NET.Shaderc and Silk.NET.SPIRV.Cross (+ their `.Native` blobs and the shared Silk.NET.SPIRV enums) in the seam, as the SHADER TOOLCHAIN and nothing else, replacing Veldrid.SPIRV in 18.0.0, plus Vortice.Direct3D11 for the driver-threading probe. Vortice.Direct3D11 + Vortice.D3DCompiler in the D3D11 backend and Silk.NET.Vulkan (+ its KHR and EXT extension packages) in the Vulkan one. The Metal backend declares NO third-party binding at all: its Objective-C interop is engine-owned `libobjc` and `Metal.framework` P/Invoke. None of the three declares a shader toolchain package of its own |
| 3D physics | `KhaozEngine.Physics` (`IPhysicsWorld`, value-type shapes/poses/queries, and since the floating-origin release also the default-method `Origin` / `CanRebase` / `Rebase(newOrigin)`, so an existing implementer keeps compiling and correctly reports that it cannot rebase - the seam learns a plain `Vector3`, never a frame type, and keeps its zero project references) | `KhaozEngine.Physics.Bepu` (`BepuPhysicsWorld`, which overrides all three: bulk direct pose writes plus broadphase refits over every allocated body set and the statics, so sleeping bodies, contacts and constraints all survive a shift) | BepuPhysics v2 |
| Native 3D physics | `KhaozEngine.Physics` (`IPhysicsWorld`) | Opt-in `KhaozEngine.Physics.Jolt` references `KhaozEngine.Native` for the [native physics domain](../native/README.md#physics-domain) and its RID assets | Jolt, statically linked into the native runtime |
| Netcode transport | `KhaozEngine.Netcode` (`INetTransport` incl. the default-method `Stats` -> `NetTransportStats`, `LoopbackTransport`). `Send` BORROWS its payload span for the call only, so an implementation that needs the bytes afterwards copies them, which is what lets `NetServer.Broadcast` frame once and hand the same span to every peer. `Disconnect(id, reason)` is implemented by both in-tree transports rather than left to its reason-dropping default | `KhaozEngine.Netcode.LiteNetLib` (fills `Stats` via `EnableStatistics`, passes the span to `NetPeer.Send`, which copies) | LiteNetLib |
| Persistence | `KhaozEngine.WorldStore` (`IWorldStore`, `InMemoryWorldStore`) | `WorldStore.Sqlite`, `WorldStore.SqlServer`. The SQLite one also references `KhaozEngine.Sqlite` for `SqliteStoreConnection`, the shared unpooled open/gate/dispose lifecycle, and `SqliteSchemaWidening`, which reads declared tables, columns and optional indexes before acquiring and rechecking under a write lock. Schema DDL stays in the store | Microsoft.Data.Sqlite / SqlClient |
| Durable mutation journal | `KhaozEngine.WorldStore.Journal` (`IMutationJournalStore`, `IMutationJournalMaintenance`, additive `IMutationJournalAgeMaintenance` and `IMutationJournalStreamListing`, immutable values, canonical fingerprints, checked recovery, `InMemoryMutationJournalStore`, and bounded `MutationJournalExecutor`) | `WorldStore.Sqlite.SqliteMutationJournalStore`, `WorldStore.SqlServer.SqlServerMutationJournalStore`. Games own event meanings, reducers, live-state application, projection codecs, and admin authorization | Microsoft.Data.Sqlite / SqlClient only in the provider packages |
| Connect-time gate | `KhaozEngine.Netcode` (`IConnectionAuthenticator` + optional `IConnectionDisplayName` and `IConnectionPersistenceKey`, `AllowAllAuthenticator`, the layer codec `HandshakeToken` - `Wrap` / `TryUnwrap` plus the structured reject tokens `ke:banned`, `ke:incompatible-version:` and `ke:world-mismatch:`, plus the content catalog door's two PREFIXES `ke:content-mismatch:` and `ke:content-client-too-old:`, which `Catalog.Netcode.ContentRefusal` builds from and `NetWorld.WorldClient` recognizes without referencing the catalog - and `ConnectionGate.Wrap` / `BuildToken`, which compose the three decorators `VersionGateAuthenticator`, `WorldIdentityGateAuthenticator` and `BanGateAuthenticator` around the head's own token gate, and build the matching client token while all decorators preserve both verified claim companions) | the game's own `IConnectionAuthenticator` is the innermost layer and the only thing that knows what a token MEANS. Promoted out of a game into the engine in 17.40.0, which is why `KhaozEngine.NetWorld.ProtocolHandshake` and `VersionCheckingAuthenticator` are FORWARDERS now (`WrapToken` / `TryUnwrapToken` / `IncompatibleReason` onto `HandshakeToken`, the authenticator onto `VersionGateAuthenticator`): they keep their `NetWorld` names and their wire bytes, so no consumer moves, and `KhaozEngine.TileWorld.Netcode` reaches the same codec without referencing `NetWorld` | (no extra dep) |
| Commerce wallet | `KhaozEngine.Commerce` (`IWalletStore`, `IGrantScheduleStore`, `IEntitlementValidator`, `InMemoryWalletStore`) | `Commerce.Sqlite` (`SqliteWalletStore`, on `KhaozEngine.Sqlite`'s `SqliteStoreConnection` like every other SQLite store), `Commerce.SqlServer` (`SqlServerWalletStore`) | Microsoft.Data.Sqlite / SqlClient |
| Account registry | `KhaozEngine.Accounts` (`IAccountStore`: find-or-create from a verified `AccountSignIn`, read, keyset listing in ordinal order, the filed-ban list, and the whitelist and ban writes, none of which creates a row. The `AccountRecord`, `AccountBan` and `AccountSignIn` values, and `AccountStoreRules`, the subject minting, reserved `guest:` prefix and length rules every engine store applies alike. The STORE mints the subject, so a game adapter over its own schema can mint a provider-neutral id) | `InMemoryAccountStore` ships in the seam package as the reference and test store. `AccountBanStore` in the same package is the ONE `IBanStore` over any account store (see the ban row below). The two durable backends are OPT-IN siblings in no umbrella: `KhaozEngine.Accounts.Sqlite` (`SqliteAccountStore`, over `KhaozEngine.Sqlite`'s `SqliteStoreConnection` like every other SQLite store in the engine) and `KhaozEngine.Accounts.SqlServer` (`SqlServerAccountStore`, a fresh pooled connection per call and a lazy first-call bootstrap under `AutoCreate` or `ValidateOnly`), both on Grimhollow's flat `accounts` layout under a configurable table name so that database is adopted in place. The SQL Server leg of the conformance suite is gated on `KE_ACCOUNTS_SQLSERVER`, which CI's `accounts-sqlserver` job sets against a SQL Server service. A game adapter over its own schema implements the seam directly. The shared `AccountStoreConformance` suite in `KhaozEngine.Accounts.Tests` is the contract every engine backend runs, one subclass each | Microsoft.Data.Sqlite / SqlClient, only in the two provider packages. The seam package itself takes no third-party dependency and no SQL |
| Persistence enumeration | `KhaozEngine.WorldStore` (`IEnumerableWorldStore`, `WorldStoreEntry`) | `InMemoryWorldStore`, `SqliteWorldStore`, `SqlServerWorldStore` (all three implement it). Two engine boot paths feature-detect it and no-op without it: `CellPersistence.PreloadAsync` for cells, `StatePersistence<TState>.PrewarmHintsAsync` for the player resume hints | (no extra dep, streaming `EnumerateAsync(keyPrefix?)`) |
| Server ban list | ONE seam, `IBanStore` (+ `BanRecord`, `InMemoryBanStore`), consulted live on the host thread. It lives in the `KhaozEngine.Netcode` ASSEMBLY under its shipped `KhaozEngine.NetWorld` names, and `NetWorld` type-forwards all three, so a consumer naming `KhaozEngine.NetWorld.IBanStore` compiles and binds unchanged while `TileWorld.Netcode` takes it without referencing `NetWorld`. The DOOR is `KhaozEngine.Netcode.BanGateAuthenticator(inner, IBanStore)`, which refuses a banned account with `HandshakeToken.BannedReason` before a player entity exists at all. Its `Func<string, bool>` constructor stays for a head whose ban list is not a store | `WorldStoreBanStore` (persists over any `IWorldStore` keyspace `ban:{accountId}`, stays in `NetWorld` because it needs `WorldStore`). A float head hands ONE store to the gate and to `banStore:`, where `WorldServer` and `ShardedWorldServer` check it at JOIN and send the typed `Banned` notice when `ServerAdmin.BanAsync` kicks a live session. `WorldClient` maps both paths to terminal `DisconnectReason.Banned`. A tile head hands the same store to `TileWorldServerConfig.BanStore`, read at the door, at the join and once per tick over every live session, which it closes with the `ke:banned` notice token. `KhaozEngine.Accounts.AccountBanStore` adapts the account store to this seam, so the account row is the only place a ban is filed: a game on that seam hands the one `AccountBanStore` to the door, `banStore:`, `TileWorldServerConfig.BanStore` and `ServerAdmin(bans:)`, and must not also wire `WorldStoreBanStore`, whose `ban:{accountId}` keys would be a second list | (no extra dep, sync `IsBanned` via in-memory cache, `LoadAsync()` at startup) |
| Player persistence, the record-agnostic core | `KhaozEngine.WorldStore` (`IPersistenceHost<TState>`, the head's side: `PlayerJoined` / `PlayerLeaving` / `SetPlayerState` / `JoinedSlots` / `TryGetAccountId` / `TrySetPersistenceKeyResolver` / `TryGetPersistenceKey` / `TryGetPlayerState`, plus the join-seed pair `SetPositionHintProvider` + `TryGetConfiguredSpawn` as default interface methods. Plus `PersistenceBinding<TState>` - `PositionOf` / `Encode` / `Decode` (`RecordDecoder<TState>`) / `Validate` - which is the whole of what a movement model contributes) | `StatePersistence<TState>` (+ `PersistenceCoreConfig` and `PositionHintCache` / `PositionHintProvider` behind the join seed) installs the optional pre-spawn resolver, then owns the interval, the dirty pass, the per-session load guard, the per-key write ordering, quarantine, the guest policy and the rejoin hints for every head in the fleet | (no extra dep. `KhaozEngine.WorldStore` stays zero-dependency: the core's own log lines leave through `PersistenceCoreConfig.Diagnostic`, an `Action<string, Exception?>` a head wires to its own logging) |
| Player persistence, the float binding | `KhaozEngine.NetWorld` (`IWorldPersistenceHost`, the surface `WorldPersistence` drives, implemented by BOTH `WorldServer` and `ShardedWorldServer`, which since 17.40.0 DERIVES from `IPersistenceHost<PlayerMoveState>` and inherits every member below verbatim rather than declaring it: `PlayerJoined` / `PlayerLeaving` / `SetPlayerState` / `JoinedSlots` / `TryGetAccountId` / `TrySetPersistenceKeyResolver` / `TryGetPersistenceKey` / `TryGetPlayerState`, and since 17.37.0 the join-seed pair `SetResumePositionProvider` + `TryGetConfiguredSpawn`, both default interface methods so an existing implementer keeps compiling and simply keeps spawning every join at its configured spawn. `SetResumePositionProvider` keeps its NetWorld name and is bridged onto the generic `SetPositionHintProvider` by a re-implementation on this interface, so no implementer ever sees the generic one) | `WorldPersistence` (+ `WorldPersistenceConfig`, `PlayerRecord`, and the `ResumePositionCache` behind the join seed) is the FLOAT binding of `StatePersistence<PlayerMoveState>` (the row above) and wires it to any `IWorldStore`, keyed `player:{persistenceKey}` (the verified account subject by default, or one immutable pre-spawn resolver result). A TOKENLESS connection, which both heads hand over as `guest:{slot}`, is not persisted at all unless `WorldPersistenceConfig.PersistGuests` is set, and then under a durable per-session key rather than the seat) | (no extra dep, it rides whichever `IWorldStore` backend the game chose) |
| Tile-world movement | `KhaozEngine.TileWorld.Netcode` (`TileWorldServer` / `TileWorldClient` over `Netcode`, `Replication`, `Sharding`, `Simulation`, `WorldStore` and `TileWorld`) | a SIBLING of `NetWorld`, not a dependent: the two movement stacks share the generic layers and nothing else, so a tile server never carries the float locomotion stack. `TileMoveSimulator` is the discrete `ITickSimulator` both heads run. `TileActorTraversalProfile` is an opaque game key that binds a server-owned actor to a registered collision map while players and prediction keep the constructor map. `TileCollisionBaker.Bake` can replace only the ground rule for such a map, then applies its ordinary object and wall passes. `TileWorldPersistence` is the tile binding of the persistence core two rows up, and the connect door is `Netcode.ConnectionGate` rather than anything tile-shaped. The admin seam `IAdminControllable` and the ban seam `IBanStore` both live in the `Netcode` assembly under their `NetWorld` names, so `TileWorldServer` implements the one and takes the other without the edge. Enforced by `ArchitectureTests.TileWorldNetcode_NeverReferencesNetWorld`, which asserts it on the package AND on its test project | (no extra dep) |
| Tile target resolution | `KhaozEngine.TileWorld.Netcode` (`ITileTargets`, one required footprint-and-plane method plus default `TryGetAimPoint` and `GetInteractionReachPolicy` methods. `TileInteractionReachPolicy` can add diagonal and valid-overlap anchors through the shared `TileInteractionReach` kernel) | THREE implementations across TWO id spaces, which is the point of the seam. `TileDocumentTargets` is the read-through OBJECT space. `TileEntityTargets` is the server's tick-start ENTITY snapshot, excluding ghosts and holding a migrating entity only for its bounded grace window. `TileRemoteTargets` is the client's newest entity read. The optional seventh `TileWorldServer` and `TileWorldClient` constructor argument wraps those engine-owned entity resolvers with the same per-target policy selector on both heads. **TWO SPACES rather than one resolver is mandatory:** authored ids and net ids overlap exactly, so `TileCommandKind` discriminates them and `TileMoveSimulator` carries both resolvers. The entity resolver remains the final constructor argument on `TileMoveSimulator`, preserving positional callers. Combat continues to use default `TileReach` and ignores interaction policy. Presentation entity aim can be nominated through `TileWorldClient.EntityAimPointResolver` (`TileEntityAimPointResolver`), which receives the already-selected newest or delayed footprint and plane. Null, declined or nonfinite nominations use the centre, while unknown targets keep facing. Authored-object aim overrides remain on `ITileTargets.TryGetAimPoint` | (no extra dep) |
| Tile ground height | `KhaozEngine.TileWorld.Netcode` (`ITileGroundHeight`, one `HeightAt(float tileX, float tileZ, int plane)` taking TILE units on the lattice and answering world METRES, which `TilePresenter` samples at the planar centre it draws the pose at) | `TilePresenter(TileWorldDocument)` wires `TileDocumentGroundHeight`. This adapter converts the sample position to world metres and calls `KhaozEngine.TileWorld` for the drawn triangle height, or the bilinear lattice height where no ground is drawn. The `(tileSize, planeHeight)` presenter has a null `Ground` and draws each pose at its plane index times `PlaneHeight`. `TileWorldClient` installs this flat presenter before a document is loaded. A game can supply its own source for streamed or generated terrain | (no extra dep) |
| Tile actor behaviour | `KhaozEngine.TileWorld.Netcode` (`ITileActorBehaviour`, one `Decide` over a `TileActorContext` returning a `TileActorIntent`, plus `TileActorRandom`, the per-actor splitmix64 stream that lets an implementation stay stateless) | `TileWanderBehaviour` is the engine's own default (leash, chase, retaliate, stand-your-ground, wander, in that order), and a game replaces it wholesale rather than extending it. Nothing installs it: `TileActorHost.Behaviour` is null by default, so an actor with no behaviour stands where it was put. ONE behaviour instance is shared by every actor. The seam's line is drawn at exactly one place: an intent names a TILE or a TARGET and never a route, a step, a facing or a tick, so everything about HOW an actor moves stays inside the stepper both heads run and an actor can never move by a rule a player could not. The context carries a RESOLUTION answer for the held target and both damage records (`TargetResolved`, `LastDamagedByResolved`, `LastAttackedByResolved`), plus the actor's registered `TraversalProfile` and `TraversalMap`. The shipped wander behaviour uses that map for destinations, so mixed topologies do not leak through the behaviour seam | (no extra dep) |
| Tile actor spawn admission | `KhaozEngine.TileWorld.Netcode` (`TileActorHost.SpawnAdmission`, one synchronous predicate over the ready `TileActorSpawner`) | **game-side**, null by default so every ready authored spawner is admitted. A false answer keeps an initial spawner `Empty`, or a due respawner `Waiting` at zero ticks, and retries on a later authoritative tick before actor allocation, linkage, or the spawn event. The consumer keeps durable and remote work outside the tick, then exposes its completed state through an in-memory lookup. Direct `TileWorldServer.SpawnActor` calls bypass the seam | (no extra dep) |
| Tile combat rules | `KhaozEngine.TileWorld.Netcode` (`ITileCombatRules`: `Roll` over a `TileAttackContext` returning a `TileAttackOutcome`, and `AttackTicks` per attacker). The context carries both net ids, both committed tiles, both committed footprints (`AttackerFootprint` and `TargetFootprint`, trailing and defaulted since 19.0.0, for a rule that measures geometry itself), both healths and the tick | **game-side**, no engine implementation and deliberately none. The line is where a second game would disagree: the engine owns whether a swing is DUE (cooldown and optional preparation) and whether it is LEGAL (adjacency through `TileReach`), and this owns what it DOES. An actor's legality check uses its registered traversal map, which keeps final reach geometry aligned with its chase without adding combat styles or ranged rules. Players keep the constructor map. Null means nothing ever swings, which is the right default for a head that has not wired combat. The roll is NEVER predicted by a client, so the seam needs no cross-head determinism at all, only server-side reproducibility, which it gets from the engine's fixed roll order (oldest lock first, net id breaking the tie) | (no extra dep) |
| Tile combat preparation profile | `KhaozEngine.TileWorld.Netcode` (`ITileCombatPreparationRules.ProfileFor` returning `TileCombatPreparationProfile`) | **game-side**, deterministic and side-effect free. Supplies lead/strike ticks and an opaque public presentation key from admitted state. The engine owns scheduling, revisions, cancellation, authoritative outcomes and sampling. Null server configuration preserves default timing. Matching client opt-in and a distinct consumer protocol version are required. [Consumer contract](USING-KHAOZENGINE.md#authoritative-attack-preparation-20141) | (no extra dep) |
| Tile object look override | `KhaozEngine.TileWorld.Render3D` (`TileObjectProps.Build`'s optional `Func<long, string?> archetypeOverride`, and `TileWorldView.OverrideArchetype` / `ClearOverride` over it) | **game-side**, a function rather than an interface because it answers one question with one argument: which archetype does object N draw as. Null, or a null answer, draws the document's own, so a head that never sets one pays nothing and the seam adds no state to a view that does not use it. It is what turns `TileWorldClient.ObjectStateChanged` into a picture, and it is deliberately not state-shaped: the engine hands over an object id, never a `TileObjectState`, so a look that has nothing to do with replication (a season, a time of day, an editor preview) rides the same seam | (no extra dep) |
| Per-cell world persistence | `KhaozEngine.NetWorld` (`ICellPersistenceHost`, the surface `CellPersistence` drives, `ShardedWorldServer` implements it. Since 9.33.0 the host also carries `TryRestoreCell` for a non-throwing quarantining restore, a default interface method so existing implementers are unaffected. Since 10.0.0 the NetId high-water it carries - `NextNetId` / `EnsureNextNetIdAtLeast` - and the restored-id list are 64-bit `long`, and since 17.38.0 `SnapshotCell` skips any entity marked `KhaozEngine.Sharding.Transient`, the per-entity persist opt-out, which needs nothing of the host. Since 17.39.0 that mark carries a `TransientScope`, and the host also carries `SnapshotCell(coord, SnapshotPurpose)` plus `ReadTransientMarks` / `ApplyTransientMarks`, three more default interface methods, so `CellEvictor` can ask for an eviction-purpose freeze that keeps a `TransientScope.DurableOnly` entity and carry its mark beside the bytes, while an existing implementer keeps the durable-only-everywhere behaviour untouched, and the host also offers `Registry`, another default interface method, which `CellPersistence` takes as the default for `CellPersistenceConfig.Registry`, so a pre-v4 blob's generation is inferred against the host's live registry without the consumer wiring the same object in twice) | `CellPersistence` (+ `CellPersistenceConfig` with `RegisterMigration` + engine-provided migrations via `IncludeEngineMigrations`, `WorldMetaRecord`) wires it to any `IWorldStore`, migrating / quarantining / retaining on load and surfacing `CellPersistence.Issue` plus `CellRestoreApplied` after ownership and the NetId allocator are ready | Microsoft.Data.Sqlite / SqlClient (via the `IWorldStore` backend already chosen) |
| Cell eviction (unloading idle cells) | `KhaozEngine.NetWorld` (`ICellEvictionHost`, which EXTENDS `ICellPersistenceHost` with `CanEvictCell` / `EvictCell` / `TryReadEvictionSignals`, implemented by `ShardedWorldServer`), plus the policy seam `KhaozEngine.Sharding.ICellEvictionPolicy` over `CellEvictionSignals`, which is the game's to replace | `CellEvictor` (+ `CellEvictionConfig`) persists each candidate through `CellPersistence` and removes it from the `ShardHost` only once the write lands, restoring an evicted coordinate on recreation. The shipped policy is `IdleCellEvictionPolicy` | (no extra dep, it rides whichever `IWorldStore` backend `CellPersistence` already has) |
| World pickups (walk-over collectibles) | `KhaozEngine.NetWorld` (`IWorldPickupHost`, the surface `WorldPickups` drives, implemented by BOTH `WorldServer` and `ShardedWorldServer` - `JoinedSlots` / `TryGetPlayerNetId` / `TryGetPlayerState` / `SpawnEntity` are their pre-existing API verbatim, plus `TryGetEntity` / `DespawnEntity`, the resolve-and-remove halves `SpawnEntity` had been missing, neither of which ever touches a player entity, and since 17.38.0 `TryGetCellCoord`, a default interface method answering false so a host with no cell grid is unaffected) | `WorldPickups` (+ `WorldPickupsConfig` carrying the `OnCollect` decision hook and `OnRemoved`, the replicated `PickupState` built-in at `MoveProtocol.PickupTypeId`) owns spawn, the owner tag, the time-to-live, the linear proximity scan and the despawn, marks every pickup `Transient` so none is ever persisted, and follows a `CellEvictor` (`WorldPickupsConfig.Evictor` / `TrackEvictions`, with `ForgetCell` / `ForgetWhere` for a host that unloads its own way) so an evicted cell takes its pickups' tracking with it | (no extra dep. The payload is an opaque game-defined `long` the engine never interprets, and the ownership RULE lives in the consumer's `OnCollect`) |
| Instance id allocation | `KhaozEngine.ItemInstances` (`IInstanceIdStore`: `Read()` answering an `InstanceIdState`, and `Persist(in InstanceIdState)`. Taken as a CONSTRUCTOR argument by `InstanceIdAllocator`, never as an ambient static. Both members are SYNCHRONOUS on purpose: an async seam would push an await into every call site that wants an id, and a host whose store is async owns that bridge) | **host-side, and the engine ships NO provider at all**, which is the load-bearing part rather than an omission. A real store persists into the journal store, and any in-tree implementation would drag a Server package into Foundation, where this package lives so that a client can decode an item. What the engine DOES ship is the seam, the `(node << 48) | counter` packing mirrored from `NetIdAllocator` (a net id and an instance id are different spaces that must never share a counter), and the order that matters: the high-water mark is persisted BEFORE any id in its block is issued, because persisting after issuing leaves a window in which a crash hands the next boot an id it has already put on an item. The batch size is free and the order is the contract | (no extra dep) |
| Quarantine counter | `KhaozEngine.ItemInstances` (`InstanceValidationTelemetry.Report`'s `counter` parameter, an `Action<int, string>?` invoked once per QUARANTINED record with the content type id and the reason code, which are the two dimensions the contracts name, under the metric name `QuarantinedRecordsCounter`) | **consumer-side**, and a DELEGATE rather than an interface because **the engine has no counter seam to plug into**: it has `ILogger` and it has `FrameStats`, and nothing that counts a dimensioned event, so a package-wide metrics abstraction invented on the way past is exactly what this row refuses. Null counts nothing, which is what a headless test wants. The sibling `logger` parameter is NOT a new seam: it is `KhaozEngine.Diagnostics.ILogger` obtained through `LogManager.GetLogger`, injected rather than ambient, and null emits no line | (no extra dep) |
| Content pack store | `KhaozEngine.Catalog` (`IPackStore`: `ExistsAsync` / `GetAsync` / `PutAsync` / `ListAsync`, four members over a CONTENT-ADDRESSED store, with the delete path split out into `IPackStorePruning` so a read-only provider cannot be asked to prune and a misconfigured one cannot delete a production pack through the common interface. `IContentVersionPointerSource` is a separate read-only seam for `versions/<n>`, the one object in the store not named by its own hash, kept off `IPackStore` so a read-only provider cannot be a half-working publish target) | flavour 2 below for THREE of them, all in the seam package because none takes a dependency. `FileSystemPackStore` is the local one and the only one that also implements `IContentVersionPointerSource` and `IPackStorePruning`. It samples an open file's length against `ContentPackFormat.MaxObjectBytes` before allocating its contents, and it reads one probe byte past the sample so concurrent growth is still bounded. `HttpPackStore` is read-only over `HttpClient` and applies the same ceiling to declared and chunked bodies. `CachingPackStore` is the decorator a client runs: local in front, remote behind, every fetched body verified against its content address before it is kept and a refusal reported through its `onRefused` callback. The FOURTH is the opt-in sibling that declares its SDK there rather than here: `KhaozEngine.Catalog.AzureBlob`'s `AzureBlobPackStore`, `IPackStore` plus `IPackStorePruning` over one blob container, holding hash objects and NEITHER pointer interface, so a publish or a rebuild that resolves the pointer half refuses it at run time with `no-pack-store` and a full server pack can never reach a public container. `FileSystemPackStore.RelativeKeyFor` is the ONE statement of the key layout (`<hash[0..2]>/<hash[2..4]>/<hash>.kec`, lower case, forward slashes, no leading slash) and all three providers that derive a name from a hash go through it, which is what lets `HttpPackStore` read what the blob store wrote with no client change. `ContentOriginFill` is the copier over the seam: `ContentFetchLoop` with the origin as its local half, so the closure is walked once in the engine rather than once per direction | (no extra dep, `System.Net.Http` is in box and only `HttpPackStore` touches it. `Azure.Storage.Blobs` is declared in the opt-in blob package alone) |
| Content authoring store | `KhaozEngine.Catalog.Authoring` (`IContentAuthoringStore`, TWENTY-NINE members and the one shape every backend implements: schema init and version, the store epoch, the active version and the operator pin, the one open draft with its edits, freeze and discard, the publish baseline, commit and publish, rollback, row page and history reads, audit reads and the operational audit append, id allocation plain and in-family, family listing and creation, bundle import and export, plus the `PackStore` the operational pair works on. It INHERITS `KhaozEngine.Catalog`'s `IContentVersionDirectory`, which is where the active version and the operator pin are declared, so the boot's version seam and this one have ONE declaration of each and a host that boots off its authoring database hands `ContentBootOptions.Directory` the store itself. Pinned member by member by a test, over the seam's own declarations plus its inherited interface's, so a member added to one provider and not the others is red rather than latent. `IContentIdPersistence` is the smaller seam `ContentIdAllocator` sits on, and `IContentRowSideEncoder` is the publish's row-encoding seam. Optional `IContentVersionRowSource` supplies ordered whole-version reads for diff and rollback while existing stores retain paging. Optional `IContentTextAuthoringStore` is the text authoring companion, implemented by all three stores, and adds no dependency) | `InMemoryContentAuthoringStore` ships in the seam package for tests and tools, and the two durable backends are OPT-IN siblings in no umbrella: `KhaozEngine.Catalog.Sqlite` (`SqliteContentAuthoringStore`, over `KhaozEngine.Sqlite`'s `SqliteStoreConnection` like every other SQLite store in the engine) and `KhaozEngine.Catalog.SqlServer` (`SqlServerContentAuthoringStore`, a fresh pooled connection per call, every write `Serializable`). The same conformance suite runs against all three, and the SQL Server leg is gated on `KE_CATALOG_SQLSERVER`, which the `catalog-sqlserver` CI job sets against a real instance | Microsoft.Data.Sqlite / SqlClient, only in the two provider packages. The seam package itself takes NO third-party dependency and no SQL |
| Content load index | `KhaozEngine.Catalog` (`IContentLoadIndex`, one member, `Build(IContentSnapshot)`, handed to `RegisterContentType` beside the codec) | **game-side**, and the engine ships none through this seam on purpose. The engine's own five derived indexes (key to id, `ContentReferenceIndex`, `ContentTagIndex`, `ContentFamilyIndex`, `ContentLootIndex`) are built by `ContentDerivedIndexes` from the runtime's own constructor rather than registered through the seam, because a runtime must never exist with them missing. The seam is for a GAME's derived table, built eagerly at load beside them, because a lazy build inside a tick is the latency spike the design refuses | (no extra dep) |
| Content validation | `KhaozEngine.Catalog` (`IContentValidator`, one member, `Validate(type, candidate, findings)`, ACCUMULATING into the caller's collection rather than throwing or returning at the first problem, because an operator fixing content wants every finding at once) | the engine's own `ContentValidator` runs the cross-cutting sweep and its `KEC` finding codes. A per-TYPE validator is registered beside the codec, so a game type's own rule is checked by the same pass and reported in the same report. Null is legal and means the schema checks alone | (no extra dep) |
| Content validation against the PREVIOUS version | `KhaozEngine.Catalog` (`IContentHistoryValidator : IContentValidator`, one extra member, `Validate(candidate, previous, rules, findings)`, with the same PURE and ACCUMULATING contract. It exists because the plain seam carries no way to hand over the version a candidate is BASED on, so a change-shaped check reached from a publish saw the same null a boot does and was silently dead code) | reached ONLY by pass 6, the item-instances band, which is engine code and trusted. Pass 6 falls back to the plain seam for a band registration that does not implement it, and the GAME band never reaches this overload at all: a game validator is untrusted code and the previous snapshot is not something the engine hands it | (no extra dep) |
| Content strings under the game's own | `KhaozEngine.Catalog` (`ContentStringFallback`, a `delegate bool (string key, out string value)`, handed to `ContentStringCatalog`'s constructor) | **game-side**, and a DELEGATE rather than an interface because `IStringCatalog` lives in `KhaozEngine.App` and `KhaozEngine.Catalog` depends on `Primitives` alone. `ContentStringCatalog` matches `IStringCatalog`'s member shape without the implements clause for exactly that reason, so a game wires it in as the catalog `LocalizationManager` hands out and a key the pack does not carry falls through to the shipped resources | (no extra dep) |
| Audio | `KhaozEngine.Audio` (`IMusicBackend`, `ISfxBackend`, optional `ISfxLoopBackend`, `Null*` silent defaults) | (in-package) OpenAL and native adapters | Silk.NET.OpenAL with NLayer and NVorbis decode. The `Audio -> Native` interop edge provides the native decoder, mixer and device follower. |
| Server-status fetch | `KhaozEngine.ServerStatus` (`IServerStatusSource`, `ServerStatusReport` wire contract, `ServerStatusClient`, `ServerStatusEvaluator`) | (in-package) `HttpServerStatusSource`, a fake source in tests | System.Net.Http (BCL `HttpClient`, contained in `HttpServerStatusSource`) |
| Server heartbeat (liveness) | `KhaozEngine.ServerStatus` (`IServerHeartbeatSink`, `ServerHeartbeat`, `Null`/`InMemory` reference sinks, `ServerHeartbeatService`) | **game-side** (the one-table upsert against the status DB), no engine backend package | Microsoft.Data.SqlClient / any - in the game, never the engine |
| Bug report delivery | `KhaozEngine.BugReports` (`IBugReportSink`: one `SubmitAsync` returning a `BugReportSubmitResult` of Sent, Queued or Rejected for every delivery outcome, with only the caller's own cancellation thrown. `BugReportSubmitter` treats a sink that throws or returns nothing as a failed send and keeps its bundle in `BugReportOfflineQueue`) | (in-package) `HttpRelaySink` (the relay intake over the engine's `HttpRetry`) and `LocalFolderSink` (a folder plus the rendered viewer page, for development), a fake sink in tests | none. System.Net.Http (BCL `HttpClient`, supplied by the caller and contained in `HttpRelaySink`) |
| Bug report authentication | `KhaozEngine.BugReports.Relay.IReporterAuthenticator` resolves a bearer token to `ReporterIdentity` or null | The game's token verifier, supplied by the host | none in the relay |
| Bug report media | `KhaozEngine.BugReports.Relay.IReportMediaStore` provides bounded reads, existence checks, create-only or overwrite writes, recursive `ListAsync` and idempotent `DeleteAsync` in Public and Pending, enforcing `ReportPaths.IsValid`. The new list and delete members default to a named `NotSupportedException` | `InMemoryReportMediaStore` and opt-in `Relay.Azure.BlobReportMediaStore` over caller-built containers | Azure.Storage.Blobs only in Relay.Azure |
| Bug report work | `KhaozEngine.BugReports.Relay.IReportWorkQueue` enqueues `ReportWorkItem` for durable host delivery, including `PurgeRevoked`. Delayed `EnqueueAsync` accepts zero to seven days and defaults to a named `NotSupportedException` | `InMemoryReportWorkQueue` and opt-in `Relay.Azure.StorageQueueReportWorkQueue` over a caller-built queue. Delayed Azure sends use a time to live of the delay plus seven days | Azure.Storage.Queues only in Relay.Azure |
| Bug report quotas | `KhaozEngine.BugReports.Relay.IReportQuotaStore` reads `QuotaCounter` and conditionally writes a count with an opaque version | `InMemoryReportQuotaStore` and opt-in `Relay.Azure.TableReportQuotaStore` over a caller-built table | Azure.Data.Tables only in Relay.Azure |
| Bug report issues | `KhaozEngine.BugReports.Relay.IGitHubIssueClient` creates an issue, adds a comment or redacts and closes an issue through `UpdateIssueAsync`, preserving labels and returning Updated, Gone or Moved. The update member defaults to a named `NotSupportedException`. `IssuePageUrl` constructs the operator's deletion URL, defaulting to null when unavailable. API failures throw `GitHubApiException` | In-package `GitHubAppIssueClient`, with a host-owned `HttpClient` and GitHub App credentials | none. BCL HTTP and cryptography, with `KhaozEngine.Http` for token exchange retry only |
| Social / presence | `KhaozEngine.Social` (`ISocialProvider`, whose `TryInitialize` must be re-attemptable on the same instance and whose `IsConnected` is the RECOVERABLE way to report a dropped connection where a throw is the terminal one, value types, `NullSocialProvider` no-op, `SocialPresenceController` + `SocialPresenceState`/`SocialPresenceOptions`) | `KhaozEngine.Social.Discord` (`DiscordSocialProvider`) | none - hand-rolled Discord IPC over `System.IO.Pipes` / `System.Net.Sockets` (no third-party lib) |
| Player identity | `KhaozEngine.Identity` (`IIdentityProvider`, `IIdentityValidator` + `IdentityValidation` - the three-outcome result of `ValidateDetailedAsync`, so a backend can report a provider outage instead of flattening it onto a refused credential, `ITokenCache` + `FileTokenCache`, `IBrowserLauncher`, `ILoopbackListener`, shared `Interactive.SystemBrowserLauncher` and `Interactive.HttpLoopbackListener` adapters, `IdentitySession` orchestrator, `SessionToken` HMAC, `SignInException` - the shared base a backend's own sign-in failure derives from, so a consumer catches one type across every provider, with its `SignInRefusal` reason, and the `/auth/exchange` wire DTOs `AuthExchangeRequest`, `AuthExchangeResponse` and `AuthExchangeStatuses` a client and an auth service share) | `KhaozEngine.Identity.Oidc` (`OidcClientProvider`, `OidcTokenValidator`, legacy adapter wrappers), `KhaozEngine.Identity.Discord` (`DiscordClientProvider`, `DiscordTokenValidator`) | Microsoft.IdentityModel.Protocols.OpenIdConnect + Microsoft.IdentityModel.JsonWebTokens (Oidc only). Discord backend has no third-party lib (plain HTTP token-introspection call) |
| Sign-in exchange | `KhaozEngine.Identity.Exchange` (`AuthExchange`, the pure decision behind `/auth/exchange`: any `IIdentityValidator` keyed by provider id, any `IAccountStore`, a signing key of at least `SigningSecret.MinimumBytes`, and the fixed shape, provider deadline, find-or-create, admissible-subject, ban-then-whitelist and mint sequence. `AuthExchangeResult` with `AuthExchangeOutcome` and the log-only `AuthExchangeCause`, `AuthExchangeOptions`, `AuthAdmission.Decide`, and `IAuthExchangePolicy` + `SessionClaims`, the game's display name and token claims hooks, which cannot reorder the gate) | the game's own `IAuthExchangePolicy` (the reference consumer's character shell and v3 persistence key), or the defaults (Grimhollow's provider-subject name fallback and v2). The HTTP handler is `KhaozEngine.Identity.Exchange.AspNetCore`, a separate package over the core (`MapAuthExchange`, `AddAuthExchangeHosting`, `TrustedProxyNetworks`, `AuthExchangeClientKey`), so the core stays testable with no web server | (no extra dep in the core. Engine edges to `Identity`, `Accounts` and `Netcode` only, and no HTTP type. The handler takes the `Microsoft.AspNetCore.App` shared framework through a `FrameworkReference` and no package) |
| Windowing / input | `AppWindow` in `KhaozEngine.Windowing` reads raw input. Consumers read immutable `InputState` through `InputManager` and `Pointer`, and request rumble through `AppWindow.Rumble`. Both desktop providers expose no stock rumble motors | Silk.NET and GLFW by default. `KE_WINDOW_PROVIDER=native` selects the SDL3 candidate | Windowing uses the internal interop assembly in `KhaozEngine.Native` for the candidate |
| glTF load | `KhaozEngine.Render3D` `GltfLoader` (returns engine `GltfMesh`/`AnimationClip`/`Skeleton`) | (containment, in loader) | SharpGLTF |
| Visual image decode | `KhaozEngine.Render2D` `ImageRgba` and `ImageDecodeAdmission` | `RuntimeImageCodec` freezes the [codec selection](../KhaozEngine.Render2D/README.md#visual-image-decoding) at the first decode or codec-specific budget preflight. Native is the default on the four supported desktop RIDs | Render2D references the internal interop assembly in `KhaozEngine.Native` |
| Font rasterization | `KhaozEngine.Render2D` `SpriteFont` (glyphs baked to an engine texture atlas) | (containment, in `SpriteFont`) | StbTrueTypeSharp |
| Content validation | `KhaozEngine.Content` `JsonSchemaValidator` (`Validate` -> engine `ValidationReport`) | (containment, in validator) | JsonSchema.Net |
| MCP server protocol | The two dev tools, not engine packages: `KhaozEngine.MapEdit.Tool` (`Program.cs`, `ke-mapedit`) and `KhaozEngine.TileEdit.Tool` (`Program.cs`, `ke-tileedit`). No engine package references the SDK | (containment, not a swap) | ModelContextProtocol SDK |
| Per-frame input composition | `KhaozEngine.Windowing` `AppWindow.InputFilter`, a `Func<InputState, InputState>?` applied to the snapshot `BuildInput()` just built and before the frame latches it (`AppWindow.InputFilter.cs`, called from `AppWindow.Frames.cs`). Null is the raw snapshot with no allocation | `KhaozEngine.Automation`'s `AutomationInputInjector` is the only in-tree filter. It is a COMPOSITION seam and not an input source: it never reaches `InputAccumulator` and never touches a Silk or GLFW static, so the row above (`AppWindow` is the sole toucher) is unchanged | (no extra dep) |
| Playtest automation state and verbs | `KhaozEngine.Automation` (`AutomationHost.StateProvider`, a `Func<JsonNode?>`, and `Register(string, Func<JsonElement, JsonNode?>)`), both invoked on the WINDOW thread at the frame boundary | **game-side**, and deliberately no engine implementation. Projecting a tile to a screen pixel needs the live camera and only the game has it, so the engine defines the seam and knows nothing about tiles, inventories or panels | (no extra dep, `System.Text.Json` from the BCL) |
| Playtest automation diagnostics | `KhaozEngine.Automation` `AutomationOptions.Log`, an `Action<string, Exception?>?` called from a socket thread when a loop or a connection ends for a reason other than shutdown | **game-side and optional**, null by default (silent, which is what a headless test wants). A delegate rather than a dependency on `KhaozEngine.Diagnostics`, which `KhaozEngine.Windowing` does not reference either, so the package's one edge stays `Automation -> Windowing` | (no extra dep) |
| Gameplay randomness | `KhaozEngine.Primitives` (`IRandomSource`: `NextInt`, `NextULong`, `NextRollPosition`, `NextBytes`, `Skip`. `Skip` is a default interface member that discards one `NextInt(0, 2)` call, so an existing implementation need not add an override. Its underlying cost depends on that implementation. It reserves an explicit discarded slot because `NextInt(0, 1)` consumes nothing, including for a real singleton choice. `SeededRandomSource.Skip` discards exactly one underlying `NextULong`, while `CryptographicRandomSource.Skip` is a no-op because there is no reproducible position to advance. A live `NextInt` can consume extra 64-bit values during rejection sampling, so a logical draw schedule does not guarantee a fixed underlying stride for every bound. No seed, no state, no derived stream and no way to ask an instance what it will draw next, so a durable record carries the RESOLVED OUTCOME rather than a seed and a draw index, which is what makes the source swappable at any time. Integer draws only, so a weighted choice is made over an integer weight total. A consumer takes one as a CONSTRUCTOR PARAMETER and there is no engine-provided default instance, because a default is how a production server ends up on the test source) | flavour 2 below: both implementations ship in the seam package, because neither takes a dependency. `CryptographicRandomSource` is what a hosted server runs, drawing from the OS through `RandomNumberGenerator`. `SeededRandomSource(ulong seed)` is the deterministic one for tests and seeded replay, wrapping `DeterministicRng` so the engine keeps exactly one seeded stream definition. Both draw a bounded integer by rejection sampling rather than modulo, because modulo bias on a roll is an edge a player can farm | (no extra dep, `System.Security.Cryptography` is in box) |

`KhaozEngine.Sharding` gained the snapshot/restore primitives the per-cell persistence seam above is built on
(`CellSim.SnapshotOwned`/`RestoreOwned`/`MaxOwnedNetId`, `ShardHost.CellCreated`/`EnsureCell`) with no storage
dependency added: Sharding stays a pure ECS/Replication container and only returns/accepts `byte[]` snapshots.
Storage stays where it already lived, in `NetWorld` (`CellPersistence`) over `IWorldStore`. Cell eviction splits the
same way: the mechanical removal (`ShardHost.RemoveCell`/`CanRemoveCell`/`CellRemoved`) and the policy seam are
Sharding, while the persist-then-evict orchestration that decides a cell's bytes are durable is `NetWorld`
(`CellEvictor`). The inter-cell link seam grew two default-implemented members for it, `ICellLink.HasPending`
(eviction gate, defaults to `true` so a link that cannot answer blocks a lossy unload) and `ICellLink.Forget`
(defaults to a no-op), so an existing implementation is unaffected.

## Durable mutation journal edge

`KhaozEngine.WorldStore` owns the provider-neutral journal contract, canonical fingerprints, immutable buffers,
recovery values, in-memory model, and bounded executor. It keeps no ADO.NET reference. The SQLite and SQL Server
packages own schema lifecycle, transactions, locking, and provider error mapping behind the same interfaces.

The game stays above the seam. It authenticates the command, validates gameplay, chooses stream keys, encodes
events and projections, reduces committed events, authorizes admin reads, and shapes browser DTOs. No provider gets
a callback into game SQL. No game reducer runs on a journal worker.

`IWorldStore` is still checkpoint persistence and `BatchedWriter<T>` is still droppable telemetry. The journal is
the only one of these three contracts which can own commit-before-apply player mutations. The first release permits
multiple streams only when one orchestration host can update or invalidate every affected live session. Cross-host
trade needs durable delivery or a forced reload before either client receives success.

## Admin endpoint package edge

`KhaozEngine.Server.Admin` sits outside the seam/backend pattern: it is not a backend (the server heads implement
`IAdminControllable` themselves), but it is deliberately NOT in the `Server`
umbrella because it references ASP.NET Core (via a `FrameworkReference` on `Microsoft.AspNetCore.App`). It is one of
the two packages that do, with the sign-in exchange handler `KhaozEngine.Identity.Exchange.AspNetCore` (see the auth
exchange edge below), and `ArchitectureTests.AspNetCoreFramework_IsContainedToWebPackages` fails the build if a third
packable project takes the framework reference. Its dependency edge is:

```
KhaozEngine.Server.Admin -> KhaozEngine.NetWorld (ServerAdmin, plus IAdminControllable and IBanStore through NetWorld's Netcode edge)
KhaozEngine.Server.Admin -> KhaozEngine.WorldStore (IEnumerableWorldStore)
KhaozEngine.Server.Admin -> Microsoft.AspNetCore.App [shared framework, FrameworkReference]
```

A server that does not want an admin HTTP endpoint never references `Server.Admin`, so the web stack stays
out of its dependency closure.

`IAdminControllable` and the types it names (`PlayerRef`, `OnlinePlayer`, `MovementCommitmentRequest`,
`MovementCommitmentStopReason`) live in the `KhaozEngine.Netcode` ASSEMBLY under `KhaozEngine.NetWorld` names.
`NetWorld` type-forwards the interface and the three types that first shipped there (`TypeForwards.cs`), which is the
same move the ban seam made. The stop reason never shipped in `NetWorld`, so it needs no forward. That is what lets
`KhaozEngine.TileWorld.Netcode`'s `TileWorldServer` implement the interface with no `NetWorld` reference, so a tile
head hands itself to `ServerAdmin` exactly as a `WorldServer` or `ShardedWorldServer` does. `ServerAdmin` itself
stays in `NetWorld`, so a tile game that wants the facade or the endpoint takes `NetWorld` in its own head, which is
the head's choice and never the tile package's. `MovementCommitmentRequest` used to build a Locomotion
`MovementCommitment` to validate itself, and `Netcode` sits below `Locomotion`, so the request now restates those
refusals and `MovementCommitmentRequestParityTests` in `KhaozEngine.Server.Tests`, the one project that sees both,
holds the copy equal. `MovementCommitmentResult` names a Locomotion enum and stays in `NetWorld`.

The game-registered admin action registry (`ServerAdmin.RegisterAction`/`ActionNames`/`TryGetAction`, since
10.131.0) lives on `ServerAdmin` itself, on the `NetWorld` side of this edge, not in `Server.Admin`. The
`/actions` HTTP routes in `Server.Admin` are a thin dispatch shell over that registry, so this edge is
unchanged: the registry adds no reference to `Server.Admin`, whose edges are `NetWorld`, `WorldStore`, `Microsoft.AspNetCore.App` and the `Catalog.Authoring` reference recorded with the catalog admin actions below.

## Automation package edge, and the one seam it adds

`KhaozEngine.Automation` is the dev-only playtest endpoint. Its edge is a single line:

```
KhaozEngine.Automation -> KhaozEngine.Windowing (AppWindow, InputState, Key, MouseButton, BackgroundThrottlePolicy)
```

**It takes an `AppWindow` rather than a `GameApp`, and that is the smaller dependency AND the complete one.** The
window carries all three seams a running host touches: `InputFilter` (the composed snapshot), `BackgroundThrottle`
(so an unfocused window keeps its frame rate) and `Close` (the `quit` command). `GameApp` forwards only the throttle
publicly and keeps its `Window` protected, so a `GameApp` constructor would drag in `KhaozEngine.Game` and still not
reach two of the three. A game on `GameApp` constructs the host from inside its own subclass, where `Window` is in
scope.

Nothing references `Automation` back. It is in no umbrella, and a game head references it under
`Condition="'$(Configuration)' == 'Debug'"`, which is the whole point: restore runs per configuration, so a Release
`deps.json` carries zero references to the package and a shipping client CONTAINS no automation code. That is a
constraint rather than a preference, and it is why this package must never be added to an umbrella.

The seam it adds to `Windowing` is `AppWindow.InputFilter` (the two rows in the table above). It is deliberately a
delegate rather than an interface: one method, one caller, no state the window has to own, composition through a
lambda without a new public type, and it matches the delegate-shaped callbacks the frame loop already takes. The rule
it does NOT break is the one that matters here. A filter transforms an already-built immutable snapshot, so
`AppWindow` remains the only class in the engine that touches the Silk and GLFW input statics, and a filter has no
way to reach them.

## Commerce wallet seams

`KhaozEngine.Commerce` splits into three seams, not one, because the wallet has three independent axes a
game can swap:

- **`IWalletStore`** - the durable, transactional wallet backing store. Credit/Debit are atomic and
  idempotent by an `idempotencyKey`, scoped per `(account, currency)`; `GetBalanceAsync`/`GetLedgerAsync`
  read it back. `InMemoryWalletStore` (in the core package) is the reference/test backend; `Commerce.Sqlite`
  and `Commerce.SqlServer` are the durable opt-in backends, same contract, same idempotency semantics.
  An exact retry matches the stored signed delta and `LedgerReason`. Another amount, reason, or direction returns
  `Conflict=true` without changing the balance or ledger. `SourceRef` remains descriptive provenance.
  Keys (account, currency, idempotency key) compare by code point on all three, so they are case sensitive:
  the SQL Server schema pins a binary collation on those columns rather than inherit a database default that
  is usually case-insensitive, which would otherwise answer a differently-cased key as a replay.
- **`IGrantScheduleStore`** - persists the next-available instant per `(account, rewardId)` for
  `PeriodicGrant`. Last-write-wins is safe here because the wallet's credit idempotency key is the real
  double-grant guard, not this store. The first-ever (bootstrap) claim keys on a fixed sentinel retained
  in the wallet ledger, so it is a permanent one-shot: clearing this store while retaining the wallet
  ledger denies the re-grant. Re-open a reward with `PeriodicGrant.ResetAsync`, which WRITES a row here
  rather than deleting one, keeping the bootstrap path unreachable. `InMemoryWalletStore` implements both
  `IWalletStore` and `IGrantScheduleStore`, and so do the two SQL backends.
- **`IEntitlementValidator`** - turns an untrusted external proof (`EntitlementProof`: a webhook body, a
  store receipt) into a `VerifiedEntitlement`, or null if invalid. No default implementation ships: the
  proof format and the trust decision are consumer-specific (a webhook signature, a platform receipt
  verification API), so this seam has no `InMemory*` reference impl, unlike the two store seams above.

Dependency edges:

```
KhaozEngine.Commerce -> KhaozEngine.Progression (PeriodicGrant is built on WallClockRewardSchedule)
KhaozEngine.Commerce.Sqlite -> KhaozEngine.Commerce, Microsoft.Data.Sqlite
KhaozEngine.Commerce.SqlServer -> KhaozEngine.Commerce, Microsoft.Data.SqlClient
```

Same shape as the `WorldStore` persistence seam above (dependency-free contract + opt-in SQL backends,
neither backend bundled in the `Server` umbrella), but a distinct seam: `IWorldStore` is opaque-bytes
last-write-wins and cannot express atomic increments or idempotency, which a currency ledger needs.

## Auth exchange package edge

`KhaozEngine.Identity.Exchange` is the decision core of the sign-in exchange: engine edges only, no third-party
package and no HTTP type, and headless-testable against a scripted validator and the in-memory account store. Its
edges are:

```
KhaozEngine.Identity.Exchange -> KhaozEngine.Identity   (IIdentityValidator, IdentityValidation, VerifiedIdentity, and the wire DTOs ToResponse builds)
KhaozEngine.Identity.Exchange -> KhaozEngine.Accounts   (IAccountStore, AccountRecord, AccountBan, AccountStoreRules.IsAdmissibleSubject)
KhaozEngine.Identity.Exchange -> KhaozEngine.Netcode    (SignedToken, which it mints, and SigningSecret.MinimumBytes, which its constructor enforces)
```

The wire DTOs sit in `Identity` rather than here because a client needs them and `Identity` is already in every client
graph through `Foundation`, while this package is needed only by a dedicated auth service. It is in NO umbrella: that
service should carry neither the sim stack of `Server` nor a client umbrella.
`ArchitectureTests.IdentityExchange_ReferencesOnlyIdentityAccountsAndNetcode` pins the three edges and the absence of
any package reference, and `Identity.Exchange` is on the `OptInBackends` list.

**The ASP.NET Core handler.** `KhaozEngine.Identity.Exchange.AspNetCore` mounts the core as `POST /auth/exchange` and
configures the host around it. Its edges are:

```
KhaozEngine.Identity.Exchange.AspNetCore -> KhaozEngine.Identity.Exchange   (AuthExchange, AuthExchangeResult and the Identity wire DTOs it serializes)
KhaozEngine.Identity.Exchange.AspNetCore -> Microsoft.AspNetCore.App [shared framework, FrameworkReference]
```

The rate limiting (`System.Threading.RateLimiting`), the forwarded headers and the routing metadata it uses are all in
that shared framework, so it adds no package. It is the second package after `Server.Admin` to take the framework, and
it stays out of every umbrella on the same precedent: a sim server that runs no auth endpoint must not carry the web
stack. `ArchitectureTests.IdentityExchangeAspNetCore_ReferencesOnlyTheExchange` pins its edge,
`ArchitectureTests.AspNetCoreFramework_IsContainedToWebPackages` holds the framework reference to these two packages
among packable projects, and `Identity.Exchange.AspNetCore` is on the `OptInBackends` list.

**What the game plugs in, and what it cannot.** The validator set, the store and the policy are seams. The ORDER is
not: `AuthAdmission.Decide` refuses a ban before a missing whitelist flag, because that order is a disclosure property
(a banned player never learns whether they were whitelisted), so `IAuthExchangePolicy` issues claims only after
admission and cannot reorder it. The engine account stores mint `{ProviderId}:{ProviderSubject}`, and a game adapter
over its own schema may mint anything `AccountStoreRules.IsAdmissibleSubject` accepts. The exchange checks every
subject a store returns against that rule and treats a refusal as a server fault, never a token.

## Account store package edge

`KhaozEngine.Accounts` is a seam package in the sense above: engine edges only, no third-party package, and
headless-testable against its in-memory store. Its one edge is:

```
KhaozEngine.Accounts -> KhaozEngine.Netcode   (IBanStore and BanRecord, which AccountBanStore implements and returns)
```

It is a package of its own, rather than a section of whatever runs the sign-in exchange, because a game server and
an admin console need the store and the ban adapter without an exchange or `KhaozEngine.Identity` in their graph.
It is in NO umbrella, on the `Commerce` precedent rather than the `WorldStore` one: a server-only seam stays opt-in
until more than its first consumers want it. `ArchitectureTests.Accounts_ReferencesOnlyNetcode` pins the edge and
the absence of any package reference, and `Accounts` is on the `OptInBackends` list, so no umbrella can reach it.

The two durable backends add these edges, and nothing references either back. Both are on the `OptInBackends` list
too, and `ThirdPartyHomes` names each as a home of its driver:

```
KhaozEngine.Accounts.Sqlite    -> KhaozEngine.Accounts      (the seam it implements)
KhaozEngine.Accounts.Sqlite    -> KhaozEngine.Sqlite        (SqliteStoreConnection, the shared unpooled open/gate/dispose lifecycle)
KhaozEngine.Accounts.Sqlite    -> Microsoft.Data.Sqlite     (the driver, declared HERE and nowhere below it)
KhaozEngine.Accounts.SqlServer -> KhaozEngine.Accounts      (the same seam)
KhaozEngine.Accounts.SqlServer -> Microsoft.Data.SqlClient  (the driver, declared HERE and nowhere below it)
```

**One source of truth for bans.** The account store is the only place a ban is filed. `AccountBanStore` answers
`IsBanned` from an in-memory map of the filed bans, re-checking the expiry on every call, writes to the store before
the map, refuses a subject no account has with `ArgumentException` (which `POST /ban` renders as a 400), and
reloads through `LoadAsync`, which reads `ListBannedAsync` into a new map and swaps it in. Writes and reloads run one
at a time, so a reload never overwrites a ban written while it was reading. A console that writes SQL directly, or a
second server head, is picked up by the next reload, which a host may run on a timer.

**The engine subject rule.** The engine stores mint `{ProviderId}:{ProviderSubject}` through
`AccountStoreRules.MintSubject`, refuse a `.` anywhere (a `SignedToken` splits on it) and the reserved `guest:` prefix
(it names a tokenless seat, which persistence and the join gate both refuse), and bound the subject, display name
and ban reason at 128, 128 and 256 UTF-16 code units. The prefix literal restates
`PositionHintCache.GuestAccountPrefix`, which `Accounts` cannot reference, and a parity fact in
`KhaozEngine.Accounts.Tests` holds the two equal.

## Localization package edges

Compile-time localization enforcement adds two edges, both acyclic:

```
KhaozEngine.Gui -> KhaozEngine.App           (the LocalizedText sink type + StringId + LocalizationContext)
KhaozEngine.Game2D/Game3D -> KhaozEngine.Localization.Analyzers   (packed dependency, include="All", so the
                                                                   analyzer and generator run in the consumer build)
```

`App` is a pure-BCL foundation package (it references only `Diagnostics` and `Platform`, both GPU-free leaves)
and never references `Gui`, so the new `Gui -> App` edge introduces no cycle. `KhaozEngine.Localization.Analyzers`
is a `netstandard2.0` Roslyn analyzer and source generator with no runtime dependency. It ships its assembly
under `analyzers/dotnet/cs` plus compiler-visible AdditionalFiles metadata under `buildTransitive`, and flows to
a game only through the `Game2D` and `Game3D` umbrellas. A project that references neither never sees it. The
marker attributes it reads (`LocalizationExemptAttribute`, `LocalizationStringSinkAttribute`) live in `App`, so
the analyzer keys off fully qualified names rather than a hard reference. Generated code names `StringId` but
the analyzer assembly still does not reference `App` at runtime.

A third edge is test-only:

```
KhaozEngine.Localization.TestKit -> KhaozEngine.App   (reads StringId.Key to extract keys from a game's key class)
```

`KhaozEngine.Localization.TestKit` is a coverage-test helper a game references from its **test project**. It is in
no umbrella (a runtime build never pulls it) and references `App` only to read `StringId`, so the edge is acyclic
and carries no weight into shipped game code.

The GPU test kit uses these test-only dependencies:

```
KhaozEngine.Gpu.TestKit -> KhaozEngine.Gpu
KhaozEngine.Gpu.TestKit -> KhaozEngine.Gpu.D3D11
KhaozEngine.Gpu.TestKit -> KhaozEngine.Gpu.Vulkan
KhaozEngine.Gpu.TestKit -> KhaozEngine.Gpu.Metal
KhaozEngine.Gpu.TestKit -> KhaozEngine.Imaging
```

`KhaozEngine.Gpu.TestKit` is a framework-agnostic helper a game references from its test project. It belongs to
no umbrella and references no test framework. The backend edges let `GpuTestGate` register every native provider
before its cached headless probe. `BackendName` is taken from the device that probe created, so a fallback is
filed under the backend that rendered rather than the backend the OS probe first requested. The Imaging edge lets
the framework-neutral `GoldenImage` helper downsample, serialize and compare through `GoldenGrid` without copying
that algorithm into each consumer. `GoldenImage.Check` requires the `GpuBackendKind` reported by the device that
produced the capture and maps it through the same audited family table. It does not reuse the cached default probe,
so a capture from an explicitly selected or fallback device cannot be filed under another backend's golden.

`KhaozEngine.TestSupport.Gpu -> KhaozEngine.Gpu.TestKit` is the non-packable xUnit adapter edge.
`GpuFactAttribute` and `GpuTheoryAttribute` delegate the shared environment and device gate through it. The
support project retains direct backend edges for its uniform-ring adapters and its filtered registration-test
module initializer belt.

The file-size and test-health ratchets share one analyzer edge, from every umbrella:

```
KhaozEngine.Game2D/Game3D/Server/Foundation -> KhaozEngine.CodeHealth.Analyzers   (packed dependency,
                                                    PrivateAssets="none", so the analyzer runs in the consumer's build)
```

`KhaozEngine.CodeHealth.Analyzers` is a `netstandard2.0` Roslyn analyzer with no runtime dependency. It ships its
assembly under `analyzers/dotnet/cs` and its `buildTransitive` props independently discover the consumer's
`.filesize-baseline` and `.testhealth-baseline` and supply them as AdditionalFiles. Each ratchet stays silent
without its baseline. KETEST rules also require an xunit reference. The edge is analyzer-only and adds no
runtime dependency. All four umbrellas carry it because these ratchets apply across engine areas. The
[analyzer README](../KhaozEngine.CodeHealth.Analyzers/README.md) owns rule and adoption details.

## Shader build tool: a build-only edge

A project that sets `KhaozShaderManifest` gains one edge, added by `build/KhaozEngine.Shaders.targets`:

```
<shader-owning project> -> tools/KhaozEngine.ShaderBuild   (build-only, ReferenceOutputAssembly="false",
                                                            PrivateAssets="all")
```

The tool builds before the owning project, and the build runs it with `dotnet exec` to produce the embedded
shader bundle. No owning assembly references it and no package lists it as a dependency, so game repos and
players never need it. The targets file adds the edge, not the csproj, so the csproj-reading architecture tests
and the Product CI scope graph do not see it. `.github/ci-scope.txt` lists `tools/KhaozEngine.ShaderBuild/**`
under `full:` for that reason, since a tool change can change every bundle. [SHADERS.md](SHADERS.md) describes
the build step.

## Self-relaunch seam: process control

Cooperative self-restart (`KhaozEngine.App.AppRelaunch`) adds one edge, acyclic:

```
KhaozEngine.App -> KhaozEngine.Platform   (IProcessControl: resolve the running exe/pid/args/managed entry,
                                           spawn a detached instance, wait for a pid to exit)
```

`IProcessControl` gained one member in 17.23.0, `CurrentManagedEntryPath`, so the seam can name the app under
`dotnet <app>.dll` where `CurrentExecutablePath` resolves to the shared dotnet muxer instead. It has a DEFAULT
implementation returning null, which keeps an existing external implementation of a shipped public interface
compiling, and null simply means that shape is not repaired. No new edge: it reads `Environment` like the members
beside it.

`Platform` is a zero-ProjectReference leaf (pure BCL P/Invoke), so `App -> Platform` cannot cycle and keeps
`App` GPU-free. The process operations are behind `IProcessControl` (the seam) so the relaunch orchestration
is headless-testable against a fake; `ProcessControl.System` is the real one.

This is the generalized form of the desktop auto-updater's parent-pid-wait relaunch. The updater
(`KhaozEngine.Updates`) keeps its own `IUpdaterEnvironment` with tuned, updater-specific behaviour (antivirus /
torn-image retry, elevation, relocation, and a deliberately non-truthful `IsProcessAlive` on POSIX), so it was
NOT retrofitted onto `IProcessControl` - the two share the *pattern* (start a successor, have it wait on the
predecessor's pid so it never races the file the predecessor writes during shutdown), not the code. Collapsing
part of the updater's env onto the new primitive would split its process ops across two homes for no real gain,
so they stay separate.

## Single-instance guard seam: foreground signaling

`KhaozEngine.App.SingleInstanceGuard` adds one testability seam, no new package edge into the umbrella
closures (the packages it touches were already reachable):

```
KhaozEngine.App -> (BCL only: System.Threading.Mutex, System.IO)   (ISingleInstanceLock / SystemSingleInstanceLock)
KhaozEngine.Game -> KhaozEngine.App           (was already transitive via Gui -> App; made direct because
                                               GameApp calls SingleInstanceGuard.TryAcquire directly)
KhaozEngine.Game -> KhaozEngine.Diagnostics   (was already transitive via Gui -> App -> Diagnostics; made
                                               direct because GameApp logs the conflict path via Log.Info
                                               directly)
```

`ISingleInstanceLock` splits into two independent OS operations: ownership (claim-and-hold a key) and a
foreground-request signal (a losing second launch telling the current owner "come forward"). Ownership is a
named `Mutex` - confirmed the one named synchronization primitive .NET actually implements off Windows. The
foreground signal is deliberately **not** a named `EventWaitHandle` or `Semaphore`: both throw
`PlatformNotSupportedException` on macOS/Linux (confirmed against the .NET 10 runtime directly, not assumed
from docs - an early implementation using a named `EventWaitHandle` passed on Windows-shaped assumptions but
silently never signaled cross-instance off Windows, since the constructor call was wrapped in a swallow-all
try/catch). `SystemSingleInstanceLock` instead touches a small polled marker file under the OS temp
directory, which works identically on every platform this engine targets. The seam is what makes this
headless-testable: `KhaozEngine.Tests.App.SingleInstanceGuardTests` covers the guard's orchestration against
a fake `ISingleInstanceLock`, plus a couple of real-primitive integration tests (mutex contention across
threads, the marker-file signal) against `SystemSingleInstanceLock` itself.

This is deliberately a sibling of `AppRelaunch`'s `IProcessControl` seam, not a member of it - same
"headless-testable OS operation behind an interface" pattern, but ownership-and-signaling is a different
contract from process spawn-and-wait, so it gets its own seam rather than growing `IProcessControl` a second
unrelated responsibility.

## Design-viewport seam: device-pixel snapping

`IDesignViewport` (`KhaozEngine.Primitives`) is the design-viewport seam. Its implementers all live in
`KhaozEngine.Windowing`: `DesignViewport`, `AdaptiveViewport`, and `UiViewport` (the point-space viewport for
DPI-aware UI). The seam gained a `SnapsToDevicePixels` member, a default-interface-member defaulting
to `false`: `DesignViewport` / `AdaptiveViewport` inherit `false`, and `UiViewport` returns `true`. `SpriteBatch`
reads the flag through the seam to confine device-pixel snapping to the point-space path, so no new dependency
edge is introduced (`Render2D` already depends on `Primitives`).

The seam also carries `WindowBounds` (10.38.0), a default-interface-member giving the whole window mapped into
design space (`DesignBounds` plus the letterbox bars). It is derived from the existing scale + offset, so it needs
no new seam data and every implementer - including consumer test stubs - gets it for free; the three engine
viewports override it concretely (`DesignViewport` with the letterbox formula, `AdaptiveViewport` / `UiViewport`
returning `DesignBounds` since they never letterbox). `KhaozEngine.Gui` reads it to fill full-window scrims /
backgrounds through the same seam, no new edge.

## Server-status seams

`KhaozEngine.ServerStatus` carries two independent seams, both dependency-free (BCL + `KhaozEngine.Diagnostics`
+ `KhaozEngine.Primitives` only), so a game client and a headless server can both reference the package
without dragging in a web stack or a database driver.

- **`IServerStatusSource`** - the client-side fetch seam. The default `HttpServerStatusSource` contains a BCL
  `HttpClient` (HTTPS enforced, response size-capped, every transport/parse error swallowed to null), the same
  containment pattern as `HttpUpdateSource`. Tests inject a fake, so the poller and the state evaluator run
  headless with no sockets. There is no second HTTP backend planned, the seam exists for testability.
- **`IServerHeartbeatSink`** - the server-side liveness-write seam. Unlike the `WorldStore` / `Commerce`
  persistence seams, the durable SQL implementation is **not** an engine opt-in package: it lives in the game
  (or the game-template infra recipe). The status DB's schema and the one-row upsert are per-game cloud infra,
  and the game server already owns SQL access, so the engine ships only the contract plus `Null` / `InMemory`
  reference sinks and the `ServerHeartbeatService` cadence driver. Keeping the SQL out of the engine is what
  lets a game *client* reference `ServerStatus` for the poller without ever pulling a database driver.

```
KhaozEngine.ServerStatus -> KhaozEngine.Diagnostics   (logging only, no GPU, no DB, no web stack)
KhaozEngine.ServerStatus -> KhaozEngine.Primitives    (VersionComparer: shared numeric x.y.z compare)
```

The design authority split (CI/CD writes deploy facts, the game server heartbeats liveness, the endpoint
derives health, the client polls + evaluates) is documented in the package README and `USING-KHAOZENGINE.md`.
The public status endpoint itself (an Azure Function) is game infra and is NOT an engine artifact.

## Client job-scheduler seam: Game references Simulation

Turn-key client-side multi-core ECS scaling adds one edge, acyclic:

```
KhaozEngine.Game -> KhaozEngine.Simulation   (IJobScheduler / ThreadPoolJobScheduler / SingleThreadedJobScheduler)
```

`GameApp.JobScheduler` hands a game a shared worker-pool scheduler it wires into a world once
(`world.DefaultScheduler = App.JobScheduler`), so the type it returns (`IJobScheduler`, built as a
`ThreadPoolJobScheduler`) has to be visible from `KhaozEngine.Game`. `KhaozEngine.Simulation` sits at the bottom
of the server/netcode stack and owns the scheduler abstraction (the same one `ShardHost.Scheduler` uses on the
server),
so the new `Game -> Simulation` edge introduces no cycle: `Simulation` never references `Game`, `Windowing`, or
any renderer. The edge was already reachable transitively (`Game` pulls `Ecs` via the umbrellas, and
`Ecs -> Simulation`), but is made direct so `KhaozEngine.Game` alone, with no `Ecs`/`Foundation` reference, still
exposes the property. `World.DefaultScheduler` itself is the per-world seam in `KhaozEngine.Ecs`: it defaults to a
`SingleThreadedJobScheduler`, so a world stays byte-identical until a game opts in, and an explicit per-call
scheduler still wins over it.

## Wearer motion seams: Attachments.Render3D references Simulation and Determinism

```
KhaozEngine.Attachments.Render3D -> KhaozEngine.Simulation   (IJobScheduler for WornMotionBatch)
KhaozEngine.Attachments.Render3D -> KhaozEngine.Determinism  (DeterministicFpScope for wearer motion)
```

The renderer arm owns per-wearer stepping and validates the bound inputs before scheduling independent
solves. Using the existing scheduler seam lets games choose inline or dedicated workers without pulling a
scheduler into the GPU-free attachment definitions or the base renderer. Game3D already carries Simulation
through Game. The direct Determinism reference lets the arm apply the same floating-point controls to direct
and batched steps, including when a consumer supplies its own scheduler. The renderer arms' direct dependency
test pins both edges.

## PNG I/O: shared malformed-data base

`KhaozEngine.Imaging` references only `KhaozEngine.Primitives` for `MalformedDataException`, the shared
base of `PngDecodeDataException`. PNG and JPEG codecs use BCL APIs, including zlib, and take no
third-party image dependency. Unsupported PNG features use `PngDecodeNotSupportedException` on the
BCL `NotSupportedException` base. Both carry `PngDecodeRefusal`.

## Attachment definitions: GPU-free with shared primitives

`KhaozEngine.Attachments` references only the dependency-free `KhaozEngine.Primitives` for the shared
`MalformedDataException` base. It has no third-party dependency. It owns immutable definitions,
canonical JSON, reference checks, the `IAttachmentAssetSource` byte seam, directory source policy and
embedded rigid and skinned GLB preflight. `AttachmentGlb.ComputeRigIdentity` provides versioned body
fit evidence from raw accessor bytes and canonical rest frames, excluding animation and appearance.
Body region maps, the outfit rule and the coverage claim check live here too. The check takes plain
positions and indices, plus part IDs for pieces with motion and masks for the moving parts, so a tool can
explain or check an outfit offline.
Body collider data and the chain solver also live here. The solver takes world-space transforms
and capsules through `System.Numerics`, so a tool can simulate a worn set from exported poses. The core grants
`InternalsVisibleTo` to the renderer arm for preparing and advancing the same solver frame in separate phases.
JSON uses `System.Text.Json` and hashing uses SHA-256 from the BCL. No renderer or particular
skeleton type appears in its API. Publishers reference it directly. Foundation and Server do not
gain an attachment dependency.

`ArchitectureTests.Attachment_definitions_reference_only_the_shared_primitives` pins this single edge.
`ZeroDependencyLeaves_CarryNoProjectReferences` continues to pin Primitives as a leaf.
The renderer's existing dependency allowlist and ECS-free closure remain unchanged.

`KhaozEngine.Attachments.Render3D` references Attachments, Determinism, Render3D and Simulation. It resolves contract
joints to skin-bone indices, composes rigid transforms and binds garment palettes against an explicit
host mesh's inverse binds. Both kinds use the body's current joint model palette. A chained part
also uses its own rest or simulated joint frames. The arm binds colliders and owns per wearer motion.
Game3D carries this arm. `RendererArms_ReferenceOnlyTheirDeclaredDependencies` pins its edges
alongside the Render3D.Ecs arm, and the umbrella membership lock includes it. Foundation and Server
remain unchanged. Render3D's material-part memory importer reuses its existing glTF decoding.

The arm also owns verified byte snapshots, per-scene upload sharing and transactional resource leases.
`IAttachmentScene` is an optional upload and full-descriptor draw capability. Its Scene3D adapter
uses the renderer's deferred unload APIs. The shipped tile-world scene implements this capability
without adding attachment members to `ITileWorldScene`. Outfits need the separate optional
`IAttachmentViewScene`. Both shipped adapters also implement `IAttachmentDisplacedViewScene` for
parts that lift. The tile renderer references the attachment arm, and the attachment arm has no dependency
back to TileWorld. Dispose attachment caches before their scene.
Render3D grants `InternalsVisibleTo` to the arm for the attachment upload and binding paths. A skinned lease and a cache call
`Scene3D.RefuseSourcesWithLiveViews` before releasing anything, so a live mesh view refuses the release before any
handle unloads. An outfit reads each tagged mesh's index lists and any rest positions it needs for lift when it
binds. Scene3D leases lend their retained geometry. For a custom lease, the cache decodes verified bytes once per
mesh identity per bind. It uses `GltfLoader.LoadSkinnedPartGeometry` for a mesh used by any part that declares
lift and `GltfLoader.LoadSkinnedPartIndices` for other tagged meshes. Both paths skip material maps.
A chained bind reads the garment hierarchy and rest locals from those bytes through
`GltfLoader.LoadAttachmentSkeleton`, which skips geometry decoding and material maps. The shipped upload
lease also uses an internal Scene3D seam to grow a chained mesh's bounds and propagate them to its views.
These integration members are internal.

## Render3D ECS arm: the renderer carries no Ecs edge

`KhaozEngine.Render3D` references no ECS. Entity rendering is its own arm, split off exactly as
`Particles.Render3D`, `Telegraphs.Render3D`, `Snapshot.Render3D` and `Terrain.Render3D` are from their base
packages:

```
KhaozEngine.Render3D.Ecs -> KhaozEngine.Ecs        (IComponent and World, for Transform3D, MeshInstance and Scene3DBinder)
KhaozEngine.Render3D.Ecs -> KhaozEngine.Render3D   (Scene3D, MeshHandle, Material)
KhaozEngine.Game3D -> KhaozEngine.Render3D.Ecs     (umbrella ProjectReference, like every other Game3D package)
```

Before the split, `Render3D` referenced `Ecs` directly for those three types, and `Ecs` pulls `Simulation` and
`Serialization`. Every render-only consumer paid for all three: `ke-propbake` bakes collision and surface binaries
from a kit manifest, and `SnapshotTool` compares rendered PNGs, and neither touches an entity. The arm keeps the
base namespace `KhaozEngine.Render3D`, so source compiles unchanged once the package is referenced. It uses only
public `Render3D` surface and needs no `InternalsVisibleTo`. `Render3D_StaysSeamsOnly` no longer allows `Ecs`,
`Render3D_ClosureStaysEcsFree` refuses `Ecs`, `Simulation` and `Serialization` anywhere in the `Render3D` closure,
and `RendererArms_ReferenceOnlyTheirDeclaredDependencies` pins the arm's two edges.

## Determinism at the scheduling boundary: Simulation references Determinism

The floating-origin major added one edge, acyclic, and it cost `KhaozEngine.Simulation` its zero-dependency-leaf
status:

```
KhaozEngine.Simulation -> KhaozEngine.Determinism   (DeterministicFpScope around jobs and the caller fan-out)
```

`DeterministicFp` pins the floating-point control register (rounding mode, FTZ/DAZ, trap masks) on the CALLING
THREAD only, by its own contract. `ThreadPoolJobScheduler.For` hands its body to arbitrary BCL thread-pool workers,
which are neither the calling thread nor a dedicated sim thread, so their register is whatever the pool last left
it at - which is the exact class of bug the scope exists to remove, reintroduced one layer up at the
job-scheduling boundary (issue #197). Applying the scope there rather than at each call site means a consumer's own
`For()` is covered too. The scheduler also enters the scope on the calling thread for the length of a multi-job
fan-out, because a thread the pool creates for the call can start with its creator's controls: on Linux arm64 a
fan-out that was the process's first thread pool use, from a caller rounding toward zero, left every pool thread
rounding toward zero. `ShardHost.Tick` installs the same scope around each cell's step, so the guarantee holds
whichever scheduler is in use. Entering twice is harmless, since the inner scope restores exactly what the outer
one had already made canonical. `WorkerJobScheduler` uses the same scopes for its dedicated workers and caller.

`Determinism` references only `Diagnostics` (for one startup warning), so the transitive closure stays headless
and GPU-free and every umbrella-purity guard is unaffected. The architecture test is narrowed rather than deleted:
`Simulation` may reference `Determinism` and nothing else.

## Cell islands: Sharding references Physics

A frame is a property of a SPACE, and a physics world IS a space, so a shard cell owns both or neither:

```
KhaozEngine.Sharding -> KhaozEngine.Physics   (CellSim.Physics, the cell's own IPhysicsWorld)
```

`KhaozEngine.Physics` is itself a zero-project-reference seam package (it declares only `System.Numerics`), so the
edge adds nothing to the closure but the seam types. `CellSim` holds the world, disposes it with the cell, and
never touches its contents: the consumer builds and populates it through
`ShardedWorldServerConfig.PhysicsWorldFactory`, and the engine never adds a static to a cell world.

The conversion of an entity ARRIVING in a cell is the other half, and it does NOT add an edge. `Sharding` knows
nothing about `ReplicatedPosition` (that type is one layer up, in `NetWorld`, which references `Sharding`), so the
cell calls out through `ICellFrameAdapter` at each door an entity can arrive by and the layer that owns the
component supplies the conversion.

## Version comparison: one shared leaf, two thin wrappers

`KhaozEngine.Primitives.VersionComparer` is the single numeric, dot-separated `x.y.z` version-compare rule
in the engine. `KhaozEngine.Updates.UpdateVersion.IsNewer` and `KhaozEngine.ServerStatus.VersionOrder`
(`Compare`/`IsBelow`) both delegate to it instead of carrying their own copy:

```
KhaozEngine.Updates -> KhaozEngine.Primitives        (VersionComparer: IsNewer delegates)
KhaozEngine.ServerStatus -> KhaozEngine.Primitives   (VersionComparer: Compare/IsBelow delegate)
```

Before this, `VersionOrder` deliberately mirrored `UpdateVersion`'s segment-compare code rather than
referencing `KhaozEngine.Updates` directly, to avoid pulling the whole delta-update pipeline (+ `Platform`)
into a package a status-poller-only client would reference. `Primitives` being the zero-dependency leaf both
packages already sit above removes that trade-off: a shared home with no new heavy edge. Both public types
keep their existing signatures, so no caller-visible change. The one behavioural difference between the two
originals was null handling: `VersionOrder` already treated a null/blank version as the empty, all-zero
version, while `UpdateVersion.IsNewer`'s non-nullable parameters meant a null argument fell through to an
incidental `NullReferenceException` from an unguarded `Split` call. Since `VersionComparer` is null-tolerant
(needed for `VersionOrder`), `UpdateVersion.IsNewer` now guards explicitly with
`ArgumentNullException.ThrowIfNull` before delegating, so a null argument still fails loudly with a
documented, more precise exception type instead of silently comparing as `0.0.0`.

## Pathfinding seam: IPathPlanner

`KhaozEngine.Navigation` adds five edges, all acyclic:

```
KhaozEngine.Navigation -> KhaozEngine.Primitives   (System.Numerics only)
KhaozEngine.Navigation -> KhaozEngine.Collision     (WorldColliders footprints, NavGridBaker.BakeOverworld)
KhaozEngine.Navigation -> KhaozEngine.Terrain       (TerrainCollision slope, NavGridBaker.BakeOverworld)
KhaozEngine.Dungeon -> KhaozEngine.Navigation       (DungeonNav.Bake turns a DungeonLayout into a NavSpace)
KhaozEngine.Foundation -> KhaozEngine.Navigation    (umbrella ProjectReference, like every other Foundation package)
```

The Navigation project references remain exactly `KhaozEngine.Primitives`, `KhaozEngine.Collision`, and
`KhaozEngine.Terrain`. The grounded layered bake, immutable traversal graph, goal-region planner, and
region follower add no project reference. Navigation has no edge to `KhaozEngine.Physics` or
`KhaozEngine.Locomotion`: games provide surface and column probes through `INavSurfaceProvider` or
`INavColumnProvider`, and consume raw follower output from their movement layer.

`IPathPlanner` (`FindPath(start, goal, agentRadius, budget) -> NavPath`) is the seam callers code against.
`GridPathPlanner` is the one shipped implementation, grid A* over a `NavSpace`. Unlike the seams in the table
above, there is no third-party library on the other side of this one: the point of the interface is not
containment but swappability of the *algorithm* itself, so a future planner (a navmesh, a flow field, a
hierarchical search) can replace or sit alongside `GridPathPlanner` without touching `PathFollower` or any
other call site. `IRegionPathPlanner` extends the seam with the pure `NavGoalRegion` feet contract.
`PathFollower` and `PathPlannerExtensions.FindPath` (the default-budget convenience overload) depend on
the planner interfaces only, never on `GridPathPlanner` directly.

`Dungeon -> Navigation` is a forward edge onto a package that itself sits earlier in the dependency graph:
`Navigation` depends only on `Primitives`/`Collision`/`Terrain`, all of which `Dungeon` already reached
transitively through `MapDoc` (`MapDoc -> Terrain`, and `Terrain` itself depends on both `Primitives` and
`Collision`), so the new edge introduces no cycle. `DungeonNav.Bake` lives in `KhaozEngine.Dungeon` and
returns a `KhaozEngine.Navigation.NavSpace`, but nothing in `Navigation` references `Dungeon` back.
Its plot overload forwards yaw to `NavGrid`, whose optional `yawRadians` controls cell/world mapping
and planner visibility checks. Navigation keeps no dependency on `DungeonPlotTransform`.

`MapEditor -> Dungeon` is an authoring-only edge. `GenerateDungeonCommand` stages the Dungeon package's
MapDoc emitter output as one reversible editor command, and `MapEditorScene` exposes it through an
optional panel when the game supplies a `DungeonKitMap`. Dungeon never references MapEditor back, so
the edge adds no cycle. MapEditor stays outside every umbrella, so consumers that do not install the
editor do not gain this dependency.

`Terrain.Render3D -> MapDoc` carries the native asset adapter:

```
KhaozEngine.Terrain.Render3D -> KhaozEngine.MapDoc   (MapAssetManifestAdapter, verified closure to AssetEntry)
```

It is a forward edge onto a package already below the render arm (`MapDoc -> Terrain`), so it adds no cycle.
`MapDoc` stays render-free and references no `Render3D`, `Gpu`, `MapEditor` or `TileWorld` package, which
`NativeManifestAdapterTests` checks on the built assembly. `TileWorld.Render3D` now reaches `MapDoc` transitively
through its `Terrain.Render3D` edge. The document-level non-edge between `TileWorld` and `MapDoc` is unchanged.

## Movement composition edges

`KhaozEngine.Movement` is opt-in and outside every umbrella. Its project references are exactly:

```
KhaozEngine.Movement -> KhaozEngine.Locomotion
KhaozEngine.Movement -> KhaozEngine.Navigation
KhaozEngine.Movement -> KhaozEngine.Physics
```

These forward edges compose the existing seams without adding a reverse edge to Navigation or Physics.
Movement has no direct Primitives reference and carries no backend, input, rendering, ECS, NetWorld or
TileWorld dependency. The caller chooses any physics backend. The nonpackable Movement test project
references Movement, both physics adapters and TestSupport.Native for headless backend parity.

`MovementBody`, `ReachTarget` and `ReachGeometry` provide pure numeric 3D capsule, yawed-box and point
reach. Capsule half-height includes its radius. Box yaw follows a physics pose about +Y. Distance and
threshold arithmetic use double intermediates, with explicit finite-float result and threshold refusals.
See the [package README](../KhaozEngine.Movement/README.md) for the exact public contract.

The rest of Movement is the composition seam for absolute ground movement and physics-backed navigation.
`OrdinaryMovementEnvironment`, its pin, `OrdinaryServedDomain`, `OrdinaryMovementBoundary` and
`EffectiveMovementBinding` live in Locomotion. They use Locomotion and Physics types only, so NetWorld and
Game.Render3D gain no Movement dependency. Their public factories and `Preflight` own configuration checks.
MapDoc's legacy-only context restriction is a public construction option, with no production friend access
added for the phase 5a heads. Ordinary frames capture the boundary once, retain space-aware analytic delegates
and pass the physics origin into certified water queries. Owned views dispose with the binding. Supplied views
and public explicit contexts remain borrowed. Ordinary offset zero and public explicit offset 0.001 share one
contact kernel. Ordinary contact navigation creates separate source and proof bindings over the context's borrowed
view. Locomotion owns anchor discovery and movement outcomes, while Movement admits nodes, proves traversal and
projects resting heights through Navigation's internal raw-field copy and public `WithRestingHeights`.
Contact ground navigation, KENB format 2 serialization and public runtime validation are implemented in staged
20.38.0, with no wire generation or legacy bake byte change. Contact aquatic navigation, footprint-only seeds and
public explicit bake profiles remain deferred to [#1389](https://github.com/APKiwiOrg/KhaozEngine/issues/1389).
Phase 6 game adoption remains separate.
`GroundMoveContext` adapts absolute ground, normal, bounds and medium providers to a caller-owned local-origin
`IPhysicsWorld`, and changes only the state position's frame during a sequential step. Its ordinary contact overload
accepts the Locomotion field, registration and boundary, caches tuning validation and owns only an engine-created
query view. Its public construction restriction keeps resolver-1 MapDoc contexts legacy-only until native G1b.
It does not step, dispose or rebase the physics source. Movement gains no renderer dependency. The input adapter
`CharacterController3D` stays in Game.Render3D, uses the same Locomotion binding and owns its created view.
`PhysicsNavBake.Capture` samples static columns through
`PhysicsColumnProbe`, freezes absolute surface heights, headroom and caller-defined `uint` area tags, and keeps
the classifier and world out of the resulting immutable column store. `PhysicsNavBakeOptions` supplies checked
half-open bounds, probe settings and cell, layer, surface and edge budgets. Missing columns and outer-edge misses
stay blocked, with no analytic ground fallback.

`PhysicsNavBake.BuildProfile(in MoveTuning, NavAreaFilter)` composes the captured columns with
`NavLayerBaker.BakeGroundedLayered` and physical hold and directed-edge proofs. The overload with
`GroundProfileOptions { Aquatic = true }` composes a derived float view over the water `SampleWater` captured, and
proves float edges with swim steps through the same context and its existing physics penetration query, so it adds
no reference. `GroundNavigation` exposes `Space`, `Planner`, `AgentRadius`, `AgentHeight`, `Aquatic`,
`MaxDropMetres` and `AllowsSegment`. The profile matches capsule radius,
half-height, slope and step exactly, uses raw radius-zero grid checks after physical footprint admission,
retains accepted Stair links and independently opted-in Contact Drop links for guarded queries, and does not
generate Hop links. Navigation retains data-only edge identity and Drop acknowledgement, with no Locomotion
reference. Movement owns actual fall proofs, live launch preview and supported completion. Its internal walk-only
query keeps ordinary segment admission separate from the public graph-edge union. The returned profile
owns pure data and outlives the builder and its caller-owned physics world. This edge keeps Navigation and
Physics free of a reverse Movement reference.

`NavBakeExecution.UseStableLegacyReadScope`, default false, optionally reuses one thread-affine
`IPhysicsQueryLeaseSource` read interval per synchronous legacy profile. The complete source and any selected
movement view must declare that existing Physics capability themselves. Its live lease authenticates the exact owner,
view origin and captured geometry without acquiring a nested lease. Providers must be stable, deterministic and
read-only, with no mutation or incompatible explicit lease in a callback. Contact profiles ignore the property.
Default callers retain their existing path. No backend dependency, new seam or bake identity field is added.

Contact proof reuse adds the optional public `IPhysicsSupportFootprintReuseSource` and
`IPhysicsSupportFootprintReuseSession` in Physics. Locomotion's internal `MovementQueryLease`
bridge discovers the exact selected receiver and authenticates its current producer pin before
borrowing its physics lease. Movement groups same-layer edges by immutable profile and original
raw-source identity. Bepu owns bounded exact payload storage and fresh current-lease publication,
so neither Movement nor Locomotion gains a backend reference. The stable serial assertion is
`NavBakeExecution.UseStableContactHoldReuse`, default false. Parallel providers already assert
stability. No old result, selection or arena evidence crosses intervals. The
[consumer contract](USING-KHAOZENGINE.md#exact-completed-footprint-reuse) owns lifetime and key details.

`GroundNavigationBake` writes one capture's columns and named profiles as a versioned `KENB` file and loads them
without physics, rebuilding layer grids through `NavGrid.FromBlockedSurfaces`. Hashing uses the base library's
`IncrementalHash` and encoding uses `BinaryPrimitives`, so the bake adds no reference or package.

`KhaozEngine.Physics` grants `InternalsVisibleTo` to `KhaozEngine.Movement` for the per-worker diagnostics of a
parallel contact bake and its reference/diagnostic controls. Movement uses these internal members:

- `WorkerDiagnostics.Plan()`, which copies immutable diagnostic enablement, the active public capture label, the
  allocation-observer factory and a separately opted-in test Find observer. Ordinary caller ThreadState observers
  are never inherited.
- `WorkerDiagnostics.Merge(...)`, which adds worker records to the calling thread's recorder after the join.
- `WorkerDiagnosticsPlan.Observer(int)`, which gives one worker its own allocation observer during setup.
- `WorkerDiagnosticsRecord`, the counts, routes, label, lifetime completeness and per-session retention maxima one
  worker hands back.
- `WorkerDiagnosticsScope.Enter` and `Exit`, which swap a fresh recorder onto a worker thread and restore every prior
  thread value.
- `ContactAllocationPhase`, the argument type of the allocation observer delegate.
- `SupportQueryDiagnostics.Record` for actual EdgeSteps and separately reused initial Holds.
- `SupportReferenceEvaluation.Active` and `Begin` to bypass both reuse layers, including on workers.

None of them is safe as public API. They read and replace thread-local diagnostic state, and a public form would let
any caller swap another subsystem's recorder or observer. `WorkerDiagnostics.SetObserverFactory`,
`WorkerDiagnostics.ExchangeFindObserver`,
`SupportQueryDiagnostics.ThreadState` and `SupportQueryDiagnostics.Exchange` are used only by tests, through the
existing test assembly grants. The two packages ship together under one `KhaozEngineVersion`, so the grant cannot
skew across versions.

Consumers instead use public `SupportQueryCapture` and immutable `SupportQueryMeasurement` in Physics,
with `SupportQueryCounter`, `SupportQueryMetrics`, `SupportQueryRouteMetrics` and `SupportProofReuseMetrics`.
These wrap the same recorder without exposing mutable thread state or granting consumer friend access.
Physics also grants `InternalsVisibleTo` to NetWorld solely so `PlayerMovementSystem` records its per-entity
outer Steps through the existing internal recorder. Movement records its own NPC Hold and Step entry points.
The six controller-specific counters retain the same thread-local gates and worker reduction. The grant
adds no public recording API and no package dependency.
The existing worker bridge carries labels and lifetime completeness and merges once after join. Disabled
workers restore state without allocating or materializing widened records. The
[public contract](../KhaozEngine.Physics/README.md#support-query-measurement) owns scope, reduction and
retention semantics. No package dependency changes.

The same package owns `MoveToRange`, `DirectMoveToRange`, `RangeSteering`, `RangeMoveStatus`,
`NpcGroundMovement` and `PlayerPathMovement`. These adapters compose the three existing references only.
`MoveToRange` consumes guarded region planning and exact shape reach, `DirectMoveToRange` uses the same reach
without a planner, `NpcGroundMovement` resolves one shared ground step, and `PlayerPathMovement` emits an ordinary `MoveCommand` with no input, rendering, NetWorld, ECS or game-action edge.
The game owns NPC brains, target validity, nominal ranges, cancellation and combat. Player automation emits
ordinary client commands and the authority simulates those commands. The engine provides no server-side player
following or action queue.

`ArchitectureTests.Movement.cs` pins both project-reference sets, the absence of third-party packages,
and Movement's absence from every umbrella closure. Movement also joins the shared `OptInBackends` guard.

## Continuous-world legacy delta serving

`KhaozEngine.Netcode` grants `InternalsVisibleTo` to `KhaozEngine.NetWorld` for
`NetServer.SendFramedDataTo`. NetWorld passes the complete session Data frame through the ordinary connection lookup
and synchronous transport call. The frame uses the delta writer's buffer, which keeps it stable when a transport
callback sends ordinary session data through NetServer's session scratch.

`KhaozEngine.Replication` grants `InternalsVisibleTo` to NetWorld for `AoiDeltaReplicator.BorrowForServe`,
the returned `ServeFrame` window and its disposal, and `CompleteLegacyServePass` for buffer retention. The scope
keeps the frame borrowed through the transport call. A nested build gets independent bytes while the original
window is lent. NetWorld also reads `LegacyAllocationsForTests` and uses `LegacyDeltaAllocationProbe` and
`LegacyDeltaPhase` for optional allocation measurements from body build through send. Standalone callers use the
public owning `WriteFor` contract. These grants add no public borrowed-buffer or raw-send API, project reference
or third-party dependency. The packages ship together under `KhaozEngineVersion`.

## Client session and replication receive

- `KhaozEngine.Netcode` grants `InternalsVisibleTo` to `KhaozEngine.Netcode.LiteNetLib` for
  `IOwnedReceiveFrames`. The transport marks its connected receive arrays as dedicated to their queued events.
- `KhaozEngine.Netcode` grants `InternalsVisibleTo` to `KhaozEngine.TileWorld.Netcode` for the
  borrow-enabled `NetClient` constructor, `TryDequeueFrame`, and `ClientSessionFrame.Kind`,
  `RejectReason` and `Payload`. The tile client uses the frame only during synchronous dispatch.
- `KhaozEngine.Netcode` grants `InternalsVisibleTo` to `KhaozEngine.Server.Tests` solely for the allocation
  diagnostic's session phase. It uses the borrow-enabled `NetClient` constructor, `TryDequeueFrame`,
  and `ClientSessionFrame.Kind` and `Payload` to measure that phase independently of world dispatch.
- `KhaozEngine.Replication` grants `InternalsVisibleTo` to `KhaozEngine.TileWorld.Netcode` for
  `ClientReplicationView.TryApplyBorrowed`. The tile client passes the exact bounded snapshot body
  through apply without copying it from the envelope.
- The existing `KhaozEngine.Netcode` grant to `KhaozEngine.NetWorld` also covers the borrow-enabled
  `NetClient` constructor, `TryDequeueFrame`, and `ClientSessionFrame.Kind`, `RejectReason`, `Payload`
  and `Reliability`. The world client uses these during its synchronous session drain.
- The existing `KhaozEngine.Replication` grant to `KhaozEngine.NetWorld` also covers
  `ClientReplicationView.TryApplyBorrowed` for bounded legacy apply and `EnumerateEntities` for
  walking the live entity order without boxing the enumerator during render snapshot fill.

These grants use existing package references. The public session dequeue and the public protocol decoders
return owning results.

## Tile world package edges

`KhaozEngine.TileWorld` adds four edges, all acyclic and all onto packages that already sit below it:

```
KhaozEngine.TileWorld -> KhaozEngine.Primitives      (the foundation leaf, declared like every sibling package)
KhaozEngine.TileWorld -> KhaozEngine.Serialization   (Jsonc for the JSONC-tolerant manifest and catalog reads)
KhaozEngine.TileWorld -> KhaozEngine.Content         (JsonSchemaValidator against the embedded catalog schema)
KhaozEngine.Foundation -> KhaozEngine.TileWorld      (umbrella ProjectReference, like every other Foundation package)
```

It is a SIBLING of `KhaozEngine.MapDoc` rather than an extension of it, and there is no edge between the two in
either direction. `MapDoc` describes a continuous-terrain zone, `TileWorld` a discrete tile grid, and all they
share is the three foundation packages each already depends on (`Primitives`, `Serialization`, `Content`).
`TileWorld` deliberately does NOT reference
`Terrain` (which `MapDoc` does), because a tile lattice carries its own corner heights and has no analytic
field to sample, and it does not reference `Navigation` either: per-edge walls cannot be expressed in a
`NavGrid`'s per-cell blocking model, so `TilePathfinder` is its own BFS over `TileCollisionMap`. An
`IPathPlanner` adapter over it (tile centres to `Vector3`) is a follow-up for when NPC AI wants `Navigation`'s
utilities, and would live on the `TileWorld` side, so the non-edge holds either way.

`KhaozEngine.TileWorld.Render3D` is the render arm, split off exactly as `Terrain.Render3D` is from `Terrain`, so
the document package stays GPU-free for a server or a tool:

```
KhaozEngine.TileWorld.Render3D -> KhaozEngine.TileWorld          (the document it meshes, plus TileWorldSpace and TileTriangulation)
KhaozEngine.TileWorld.Render3D -> KhaozEngine.Render3D           (Scene3D, GltfMesh/GltfMeshPart, ModelVertex, MeshHandle, the cameras, Render3DSnapshot)
KhaozEngine.TileWorld.Render3D -> KhaozEngine.Render2D           (ImageRgba, to decode a catalog material's texture into a ground material layer)
KhaozEngine.TileWorld.Render3D -> KhaozEngine.Terrain            (GroundCoverDistribution and its render-free sample contract)
KhaozEngine.TileWorld.Render3D -> KhaozEngine.Terrain.Render3D   (prop and ground-cover instancing paths)
KhaozEngine.TileWorld.Render3D -> KhaozEngine.Attachments.Render3D (optional attachment upload leases and rigid draws)
KhaozEngine.Game3D -> KhaozEngine.TileWorld.Render3D             (umbrella ProjectReference, like every other Game3D package)
```

All seven are forward edges onto packages that already sit below it, and nothing references back.
`TileWorldRenderer_ReferencesTheOptionalAttachmentCapability` pins the tile renderer's reference set. The
`Terrain.Render3D` edge is the one worth naming: the tile world reuses `PropRenderer` for instancing and
complementary LOD transitions, `PropClusterRenderer` for generation-safe HLOD build, apply, draw and lifetime,
and the ground-cover renderer rather than growing a second placement path. `Scene3DChunkSink` and TileWorld now
delegate cluster ownership to the same component. The
render-free `Terrain` edge exists only for the generic distribution and sample records. This is why these edges
exist when there is no dependency from `TileWorld` to `Terrain`. `TileWorldView` reaches the scene
through its own `ITileWorldScene` seam rather than a `Scene3D` field, so every view and residency rule is testable
without a device, and `Scene3DTileWorldScene` is the one place the two meet.

`ITileWorldScene.ReleaseGroundCover(GroundCoverBatch)` releases retained GPU cover on rebuild and unload.
Its default is a no-op for existing scene fakes and adapters. `Scene3DTileWorldScene` forwards to the
Terrain.Render3D cache, which owns `Scene3D` foliage batches. This adds no new package dependency.

**The seam's additive members remain default interface implementations.**
`LoadTileGroundMaterial(TileGroundMaterialSet)` (defaults to an invalid handle),
`UnloadTileGroundMaterial(TileGroundMaterialHandle)` (a no-op), `LoadMesh(GltfMesh,
TileGroundMaterialHandle)` (falls through to the material-free `LoadMesh`, so the same geometry renders through
the model path), `DrawWater(in WaterPlane)` (a no-op, so no water is drawn) and
`DrawMeshSilhouette(MeshHandle, Matrix4x4, Color, float)` (a no-op, so no highlight rims are drawn).
`BeginMeshOutline(Color, float)` returns an inert frame-group handle by default, and
`DrawMeshOutline(MeshOutlineGroup, MeshHandle, Matrix4x4)` defaults to a no-op. Custom implementations that
support grouped pixel outlines construct and track their own public `MeshOutlineGroup(int)` indices.
`DrawMeshOutlineDissolved(MeshOutlineGroup, MeshHandle, Matrix4x4, float, bool)` defaults to the solid grouped
submission. The shipped adapter forwards the rigid dissolve and complement so TileWorld LOD and HLOD handoffs
keep their current visible coverage.
`DrawSkinnedOutline(MeshOutlineGroup, SkinnedMeshHandle, ReadOnlySpan<Matrix4x4>, Matrix4x4)` and
`DrawSkinnedOutlineDissolved(MeshOutlineGroup, SkinnedMeshHandle, ReadOnlySpan<Matrix4x4>, Matrix4x4, float, bool)`
add posed skinned parts to the same group. Their defaults are a no-op and a fallback to the plain grouped method,
and `Scene3DTileWorldScene` forwards both directly to `Scene3D`. The `Scene3D` convenience overloads start a group
and submit one skinned part, so they remain outside the tile-world seam.

A group may mix rigid and skinned parts and produces one outer projected silhouette. `Scene3D` copies the composed
pose during each skinned submission, and a group remains valid only for its scene and frame. An outline may be
submitted without an ordinary draw, and a different ordinary pose does not change the copied outline pose.
`UseGpuSkinning` selects GPU or CPU outline deformation when the frame renders, with both paths consuming that same
pose. The full mask applies geometry and alpha cutout while ignoring partial dissolve. The visible mask follows
the ordinary or complement dissolve keep rule. `SurfaceMaps.AlphaCutoff` reaches plain and dissolved ordinary
skinned colour draws and both target outline masks. Cascaded key-light skinned alpha cutout remains follow-up
[#1097](https://github.com/APKiwiOrg/KhaozEngine/issues/1097).
`DrawMeshDissolved(MeshHandle, Matrix4x4, float, float, Color)` defaults to the solid `DrawMesh` and forwards
the existing noise dissolve and shadow mask when the scene supports it. `DrawGroundCover` forwards cached
ground-cover instances to the scene and defaults to drawing none. `DrawOverlayMesh(MeshHandle, Matrix4x4)`
forwards the unlit, depth-tested, alpha-blended overlay pass. Its default throws `NotSupportedException`,
so a custom scene cannot silently turn a translucent request into an opaque mesh.
The two `LoadSkinnedMesh` forms, `UnloadSkinnedMesh`, `DrawSkinned` and `DrawSkinnedDissolved` also remain
default interface members, but every default throws `NotSupportedException`. The shipped adapter forwards them
to `Scene3D`. This keeps older custom scenes compiling while refusing a call that cannot preserve a skinned body.
`DrawMesh(in RigidInstanceDraw)` and `DrawSkinned(in SkinnedInstanceDraw, ReadOnlySpan<Matrix4x4>)` carry a full draw
descriptor, motion key included, and the shipped adapter forwards them to `Scene3D` whole. Their defaults fall back to
the older draws above. The rigid default keeps the mesh, the transform and the dissolve, drops the key, the tint, the
material, `CastsShadows` and `InvertShadowDissolve`, and does not forward `DissolveComplement`. It draws nothing for a
shadow-only descriptor, which an older scene never cast. It also draws nothing for a complement phase above one half
with no dissolve. `Scene3D` shows no body for that draw, at most a shadow, so the fallback treats it like a
shadow-only draw. A shadow-only descriptor with `CastsShadows = false` throws the shared Render3D
`DrawAdmissionArgumentException` with `DrawAdmissionRefusal.ShadowOnlyWithoutCasting`, `ShadowOnly`,
`CastsShadows` and `ParamName` set to `draw`. The scene's instance queue uses the same reason.
The skinned default keeps the tint as well, drops the key, the material
and `CastsShadows`, and still throws `NotSupportedException` where the older skinned draws do.
`CreatePropClusterOwner()` returns the view-owned `ITileWorldPropClusterOwner` used for detached CPU builds,
scene-thread apply and draw, invalidation, unload and disposal. Its default also throws `NotSupportedException`.
The owner's `DrawWithVisibility` accepts generation-aware `IPropClusterVisibility` and returns visible and
shadow-only placement counts. Its default retains `Draw` for uncontrolled layers and returns no counts, keeping
older non-roof adapters working. When `RequiresVisibility` is true it throws, so a roof layer cannot silently
expose hidden geometry. The shipped adapter implements the full colour and shadow-only paths.
An older custom scene can still host the default empty `TileWorldViewOptions.PropLayers`, while an opted-in
large-world view reports the missing capability at construction instead of drawing a partial horizon. Defaults
rather than abstract
members because two implementations sit outside this repo's control (a consumer's own, and Grimhollow's test
fake), and the alternative is a compile break in a downstream game for a feature it has not adopted. The seam
still adds no rendering policy of its own. `Scene3DTileWorldScene` forwards the draw members straight through and
adapts `CreatePropClusterOwner` onto Terrain.Render3D's `PropClusterRenderer`. The mesher takes a second, smaller seam for the same headless reason,
`ITileGroundSlotMap` (`SlotOf(materialId)`, `MissingSlot`), which is what lets a slot map be swapped for a stub in
a test. `TileGroundMaterialSet` implements it, and `IdentitySlotMap` is the shipped stand-in for a caller that has
not built a set.

`KhaozEngine.TileWorld.Editing` is the command layer, and it is deliberately NOT part of either of the two
packages above:

```
KhaozEngine.TileWorld.Editing -> KhaozEngine.TileWorld   (the document it mutates, plus TileRect, TileFootprint and the collision baker)
KhaozEngine.TileWorld.Editing -> KhaozEngine.Imaging    (PngReader, full-precision PNG height imports)
KhaozEngine.Foundation -> KhaozEngine.TileWorld.Editing  (umbrella ProjectReference, like every other Foundation package)
```

One forward edge and one umbrella edge, and `TileWorld` does not reference it back. It is GPU-free and
render-free on purpose: two frontends author a tile world (the `ke-tileedit` MCP tool now, a GUI tile editor
later), both need the same undo stack, and a command layer living in either one would let the two drift apart
on what a single edit is. The `MapDoc` side is the counter-example rather than the precedent: its command stack
sits inside `KhaozEngine.MapEditor`, which carries Gui, Render3D and Terrain.Render3D, so `ke-mapedit` drags a
renderer in for two verbs. That is why `TileEdit.Tool` references `TileWorld.Editing` where the design
originally had it referencing a `TileEditor` GUI package.

`KhaozEngine.TileWorld` grants `InternalsVisibleTo` to `KhaozEngine.TileWorld.Editing` (alongside its test
assembly). It exists for exactly two members, both of which are the undo half of a public operation and neither
of which is safe as public API: `TileWorldDocument.AddObjectWithId`, which re-adds an object at a GIVEN id so
an undone place or delete comes back with the id it left with (a public one would let content invent ids and
collide with the allocator), and `TileWorldDocument.RestoreRegion`, which re-attaches the exact region instance
a `DeleteRegionCommand` detached (a public one would let a caller attach a region built anywhere, with any
plane count, into any document).

The MCP tool sits above all three and is a dev tool rather than an engine package, exactly like
`KhaozEngine.MapEdit.Tool`:

```
KhaozEngine.TileEdit.Tool -> KhaozEngine.TileWorld.Editing    (every mutation is a command through TileEditingDocument)
KhaozEngine.TileEdit.Tool -> KhaozEngine.TileWorld.Render3D   (TileWorldSnapshot and GreyboxMeshResolver, for the two render verbs)
KhaozEngine.TileEdit.Tool -> KhaozEngine.Imaging              (PngWriter.Encode for captures, PngReader through the height-import command path)
KhaozEngine.TileEdit.Tool -> ModelContextProtocol             (the MCP server SDK, contained here as it is in ke-mapedit)
KhaozEngine.TileEdit.Tool -> Microsoft.Extensions.Hosting     (the stdio host, contained the same way)
```

It is in no umbrella and nothing in the engine references it. The `TileWorld.Render3D` edge is the whole reason
the render verbs need a GPU while the other 48 do not, and it is the one edge that would disappear if the
render verbs ever moved to a separate tool. `KhaozEngine.TileWorld` also grants the tool its internals for one
member, `TileWorldFile.WriteAtomic`, so the catalog writer behind `archetype_set_collision_heights` replaces a file
through the same temporary file and rename the world save uses.

`KhaozEngine.TileWorld.Physics` is the physics arm, opt-in and in NO umbrella, split off so the document package
stays physics-free for a server or a tool that never needs a collider:

```
KhaozEngine.TileWorld.Physics -> KhaozEngine.TileWorld    (the document it reads, plus the ground, water and object placement rules)
KhaozEngine.TileWorld.Physics -> KhaozEngine.Physics      (IPhysicsWorld and the shapes the static colliders are registered as)
KhaozEngine.TileWorld.Physics -> KhaozEngine.Locomotion   (MovementMedium, certified water fields and ordinary registration)
```

Three forward edges and no backend: the caller picks the `IPhysicsWorld`, and only the test project references
`Physics.Bepu`. The `Locomotion` edge carries `MovementMedium`, `IMovementWaterField` and captured ordinary
registration/extent values. Water column candidates are indexed by their actual rounded bounds. The height and normal delegates are plain
`Func` types, so the floor sampler would need no reference by itself. `KhaozEngine.TileWorld` grants it
`InternalsVisibleTo` for `TileObjectPlacement.PlanarBasis` and `AnchorPlanar`, so an object's box uses the
quarter-turn basis its drawn model uses. The physics sampler, its water proofs and the tile presenter share
the drawn triangle selection and height arithmetic in `KhaozEngine.TileWorld`.
`ArchitectureTests.TileWorldPhysics_ReferencesOnlyTileWorldPhysicsAndLocomotion` pins the three edges and the
absence of any package reference, and `TileWorld.Physics` is on the `OptInBackends` list.

## World map package edges

The world map family has three package boundaries, each pinned by the architecture tests:

```
KhaozEngine.WorldMap -> KhaozEngine.Primitives
KhaozEngine.TileWorld.WorldMap -> KhaozEngine.WorldMap, KhaozEngine.TileWorld
KhaozEngine.WorldMap.Gui -> KhaozEngine.WorldMap, KhaozEngine.Gui
```

The core owns `IWorldMapSource`, styles, CPU rasterization, feature anchors and the chunk cache and worker.
Its only edge is the foundation leaf, so a headless tool can produce imagery without TileWorld or a GPU.
The TileWorld adapter adds document reads without pulling in rendering. The Gui arm adds `WorldMapView`
over the existing UI stack, with frame-thread texture uploads and game-supplied icons, text and fonts.

`KhaozEngine.WorldMap.Gui.Tests` references only `KhaozEngine.WorldMap.Gui` and
`KhaozEngine.Gpu.TestKit`. The test kit gates opt-in native offscreen capture tests. This test-only
edge leaves the production package graph above unchanged, and the test project remains non-packable.

All three are opt-in and outside every umbrella. The core is optional for consumers without maps, the
adapter is optional for worlds using another format, and the view is optional for headless consumers or
games with another presentation. No third-party package is added. `ArchitectureTests.WorldMap.cs` pins the
exact project references and the opt-in exclusions. See [World map](USING-KHAOZENGINE.md#world-map) for wiring.

## Map document physics package edges

`KhaozEngine.MapDoc.Physics` is the physics arm of the native map document, opt-in and in NO umbrella, split off so
`KhaozEngine.MapDoc` stays physics-free for a tool or an editor that never needs a collider:

```
KhaozEngine.MapDoc.Physics -> KhaozEngine.MapDoc      (the document, the verified asset closure and MapDocumentException)
KhaozEngine.MapDoc.Physics -> KhaozEngine.Physics     (PropCollisionFormat, the shapes it reads and the IPhysicsWorld seam)
KhaozEngine.MapDoc.Physics -> KhaozEngine.Movement    (the reach and ground contracts the shared world composes)
KhaozEngine.MapDoc.Physics -> KhaozEngine.Locomotion  (the contact shell that physical clearance sweeps)
```

Four forward edges and no backend: the caller picks the `IPhysicsWorld`. It references no renderer, no GPU, no
TileWorld and no game. `Collider` and `Selection` resources carry `PropCollisionFormat` version 1 bytes, read
through the existing `Physics` seam, so the package adds no format and no third-party package. The nonpackable test
project references `MapDoc.Physics`, `Physics.Bepu` for proofs against the shipped backend, `Sharding`
for grid equivalence, and `MapDoc.Render3D` for collider and selection parity against prepared presentation geometry.
The presentation reference is test-only. The physics package retains its four render-free production edges. `ArchitectureTests.MapDocPhysics.cs` pins both project-reference sets, the absence of any
package reference and the package's absence from every umbrella closure, and `MapDoc.Physics` is on the
`OptInBackends` list.

One dev tool references it:

```
KhaozEngine.MapEdit.Tool -> KhaozEngine.MapDoc.Physics  (NativeCollisionService reads and measures native colliders)
```

`ke-mapedit` is in no umbrella, so the edge carries the package into no shipped game.

### Prefab runtime and authoring non-edges

The 20.40.0 R5 surface adds no package or umbrella edge. `Foundation` carries MapDoc, and Game3D and Server
inherit it. The effective resource policy `kemap/effective-resources/1` and query policy 2 identify one
captured GPU-free resource view. The Light/Support `resourceSchema` discriminant does not move decoding into
a renderer or physics backend, and unmarked bytes retain the released opaque path.

Rigid prefab payloads, persisted bindings, format-9 identity, strict immutable resource closure,
local support ownership, partial paint, room parenting, AuthoredOpen portals, bounded effective
witnesses, roof flags and versioned marker/light values stay in `MapDoc`. `MapDoc.Physics` consumes
that same effective village for statics, water inputs, membership and annotation intent. Neither
runtime producer references TileWorld, a renderer, GPU, MapEditor or a game. MapDoc also stays free
of the physics seam. MapEditor gains no MapDoc.Physics reference. The dev tool's existing explicit
physics edge supplies collider measurement, and introduces no runtime edge.

`ArchitectureTests.Prefabs.cs`, a partial of the existing architecture test class, checks these
transitive runtime non-edges and the editor's direct non-edge. The invented public village verifies
two independently loaded headless builds and the actual prefab/interior services and MCP commands.
`NativeManifestAdapterTests` remains the regression for the one-way verified native asset adapter.
No TileWorld oracle or game source data participates in the village. The
[MapDoc handoff table](../KhaozEngine.MapDoc/README.md#public-synthetic-village-acceptance) lists every
remaining R7 to R11 proof, native controller/route gates and live-door/rendering consumers.

### General marker runtime contract

General markers add no package or umbrella edge. Payload 2 with its Explicit and Support height modes, support
resolution through the shared seat query, value provenance, the witness rows, unique names, the registry and its
half-open rectangle index, role findings, typed views, adoption, window anchors and named-support readouts all live
in `MapDoc`. Its runtime closure stays free of TileWorld, the physics seam, GPU, rendering, MapEditor and game
projects, and carries no GPU package. `MapDoc.Physics` consumes the effective markers for annotation residency and
installs no static for them. MapEditor gains no MapDoc.Physics or TileWorld reference, so its marker readouts use
MapDoc's shared seat query. Roles, start selection, habitat and spawn policy remain game vocabulary passed in by the
caller.

`ArchitectureTests.Prefabs.cs` checks the MapDoc closure and the MapEditor direct non-edges in
`MarkerRuntime_HasNoTileWorldPhysicsOrGpuDependency`. The invented marker village proves monolithic and tiled
reloads, independent client and server heads, marker-only residency without physics or navigation change, and the
shared commands with real MCP verbs. The [marker handoff](../KhaozEngine.MapDoc/README.md#public-marker-village-acceptance)
names what R7 to R11, #1370 and #438 consume.

### Native foliage runtime and private comparison boundary

R7 adds no production package or umbrella edge. Payload 1, sparse storage, immutable full-snapshot context, prepared
support/clearance, distribution/differential, pure edits, public finalization and `MapFoliageRenderHandoff` live in
MapDoc over its existing Terrain edge. The handoff contains CPU records, `MapLocalBounds`, `MapBox3` and Numerics values.
It introduces no renderer/GPU type, TileWorld, physics, editor or consumer dependency. MapEditor still has no
MapDoc.Physics edge. MapDoc.Physics never consumes generated foliage for statics, world bounds or navigation.

`GroundCoverCandidateEvaluator` and the lazy-channel trace remain Terrain CPU APIs. The frozen released legacy sampler
is unchanged. The [private oracle harness README](../KhaozEngine.MapDoc.OracleHarness.Tests/README.md) is authoritative
for its eight test-only references and comparison protocol. It is nonpackable, unreferenced, outside the solution and
public CI. Do not copy that dependency into runtime code. Earlier private marker/building scaffolds keep their own
format policies, they do not become format-9-only requirements.

The [MapDoc foliage handoff](../KhaozEngine.MapDoc/README.md#public-foliage-acceptance-and-deferred-ownership) consolidates
OA9, both-head/storage proofs, real wire acceptance and hosted foliage-conformance. R8a adds
`MapWindowFoliageContext`, scoped completeness, native drawing and composite residency. R8b appearance,
R9 input, R10 complete verbs and R11 actual import remain separate gates.

### Optional native map rendering

`KhaozEngine.MapDoc.Render3D` directly references exactly MapDoc, Render3D and Terrain.Render3D.
It adds no third-party package or direct backend edge, has no editor, TileWorld or MapDoc.Physics edge,
and belongs to no umbrella. Render3D already carries Metal, D3D11 and Vulkan through Windowing.
MapDoc grants friend access only, with no renderer reference in the reverse direction.
Terrain.Render3D also grants MapDoc.Render3D friend access for the shared native prop emitter and
CPU cluster builder and its binary64 precision kernel. Positive-weld cluster requests expose a frozen,
member-aligned original binary32 placement inventory, validated and admitted by the upper adapter.
The upper adapter validates scene routing, the frozen
native layer inventory and bounded native region-cell domain, excludes effective roofs, and certifies every
anchor-relative vertex coordinate before calling that internal builder. Native regions span 64 document tiles,
with equal subdivisions capped at 1024 m. Render.Tests pins the native region constant to TileRegion.Size
without adding a production TileWorld reference. The lower builder has no building intent and makes no roof promise.
Accepted native cluster handles remain externally owned and are never uploaded or freed by ApplyNative.
MapDoc.Render3D and Terrain.Render3D grant the oracle harness test-only friend access to the
existing CPU completion and emission seams. This adds no runtime dependency. The harness alone directly
references both native and legacy render adapters and is excluded from the solution and public CI.
MapDoc.Render3D also grants Render.Tests test-only friend access to observe the guarded adapter boundary.
MapDoc grants that test assembly access to its canonical JSON text options for linked native fixtures.
Terrain.Render3D already carries the neutral Physics seam, so this adapter is a deliberate combined
MapDoc/Physics consumer. Foundation, Server and the GPU-free native builders remain independent.

Verified extent proofs retain metadata in MapDoc. Selected decoded payloads and shared input leases
live in the adapter. Bounded glTF/image admission and model-bound upload contracts live below it in
the render packages, without referencing upper-package exceptions or DTOs. The adapter alone maps
lower refusals to `MapRenderAssetStatus`. CPU recording needs no device or backend. See the
[package contract](../KhaozEngine.MapDoc.Render3D/README.md) for ownership and policy details.
`MapDoc`, `MapDoc.Physics`, Foundation and Server acquire no GPU edge. `MapSimulationResidency` has
independent required-domain leases. Visual windows cannot certify cell collision or navigation coverage.
R8b consumes bounded water optical inputs, scoped room/roof/mesh inventory for `IInteriorSource`,
`IMapPresentationCut` and domain-aware sky/camera policy. R9 consumes the viewport and commands,
R10 adds render findings and R11 consumes the draw-set contract. G3 also requires the separate native
CPU world-map source [#1370](https://github.com/APKiwiOrg/KhaozEngine/issues/1370).
The renderer measures borrowed `SceneUploadDescription` inputs before copying retained payloads.
The source oracle has one keyed consuming submission matcher for its full entry and public guards.
It independently enumerates scoped source foliage generations and rows, then checks all part material
maps and required writes. CPU guards do not instantiate a device. Snapshot diagnostics and backend
evidence use the actual sink, retaining ID-derived static light keys and explicit foliage focus.

## Capacity demand provenance: friend access, not public surface

`KhaozEngine.Diagnostics` publishes evaluated capacity demand through `CapacityDemandDiagnostics.Observe`,
`Enter`, `Check` and the `CapacityDemand` record. The provenance that turns a remainder or minimum allowance back
into its originating profile fields, `Derive`, `Inherit`, `Origins` and `CapacityDemandOrigin`, is internal.
`KhaozEngine.Diagnostics` grants `InternalsVisibleTo` to `KhaozEngine.MapDoc` and `KhaozEngine.MapDoc.Render3D`,
the only assemblies that derive limit copies, and to `KhaozEngine.MapDoc.Tests`, whose derived-origin rows build
synthetic provenance through MapDoc's internal helpers. `KhaozEngine.Render3D` and `KhaozEngine.Render2D` pass a derived
record as the public `allowanceSource` argument and need no grant. Provenance is keyed by object identity and
changes every subscribed collector's stream, so a public recorder would let any caller re-attribute an
engine-held record process-wide, and `Origins` would hand out the internal identity objects.

## Status effect package edges

The timed effect core has no engine runtime dependencies. The explicit adapter keeps ECS and server
hosting out of the book:

```
KhaozEngine.Foundation -> KhaozEngine.StatusEffects          (umbrella membership, inherited by every umbrella)
KhaozEngine.StatusEffects.Netcode -> KhaozEngine.StatusEffects (book, definitions and presentation entries)
KhaozEngine.StatusEffects.Netcode -> KhaozEngine.Ecs          (ActiveStatusEffects implements IComponent)
KhaozEngine.StatusEffects.Netcode -> KhaozEngine.Replication  (bounded component codec and channel flags)
KhaozEngine.StatusEffects.Netcode -> KhaozEngine.Sharding     (current-owner publication and IsInHandoff)
KhaozEngine.Server -> KhaozEngine.StatusEffects.Netcode       (server adapter umbrella membership)
```

`IStatusEffectProjectionTarget` is the adapter's publication seam. `ShardHostStatusEffectTarget` is its
turn-key Sharding binding. It reports `Deferred` during a temporary ownership gap and `Gone` only when
neither a live owner nor a frozen handoff source exists. The projection retries deferred actors' latest
shown entries. The component replicates and migrates without persistence. Neither package references
Stats, NetWorld, a renderer or a third-party backend. Games map modifier totals and choose the tick domain.

## Content catalog package edges

The family is seven packages, and every edge is forward and acyclic. `KhaozEngine.Catalog`, the read side, adds
exactly two:

```
KhaozEngine.Catalog -> KhaozEngine.Primitives   (the foundation leaf, and where the IRandomSource seam its random consumers take lives)
KhaozEngine.Foundation -> KhaozEngine.Catalog   (umbrella ProjectReference, like every other Foundation package)
```

**Pass 6 of the validator did not change that count.** The sweep's item-instances band runs a
registration's own validator, and `IContentHistoryValidator` hands it the previous version, yet
`KhaozEngine.Catalog` still references only `KhaozEngine.Primitives`. It CANNOT name the band: referencing
the package that registers it would close a cycle, since `KhaozEngine.ItemInstances -> KhaozEngine.Catalog`
already runs the other way. So the band arrives through the registration it already carried, dispatched on by
its declared `ContentRegistrationBand` and reached through an interface this package declares, and the
reserved `KEC0100` to `KEC0199` code range is what tells an operator whose finding it is. That is the whole
shape of the pass, and it is why it looks like an inversion rather than a call.

The six packages above it add these, and nothing else:

```
KhaozEngine.Catalog.GameTypes -> KhaozEngine.Catalog              (the registry's field schema types, the row codec base and EngineContentTypes' keys. NOTHING else, and no seam of its own: the package is thirteen schemas and their codecs)
KhaozEngine.Catalog.Authoring -> KhaozEngine.Catalog              (the registry, the codecs, the formats, IPackStore and the IContentVersionDirectory the store seam inherits. NOTHING else, and no SQL)
KhaozEngine.Catalog.Netcode   -> KhaozEngine.Catalog              (ContentVersionIdentity and the one content-address rule)
KhaozEngine.Catalog.Netcode   -> KhaozEngine.Netcode              (HandshakeToken's layer codec and IConnectionAuthenticator)
KhaozEngine.Catalog.Sqlite    -> KhaozEngine.Catalog.Authoring    (the seam it implements)
KhaozEngine.Catalog.Sqlite    -> KhaozEngine.Sqlite               (SqliteStoreConnection, the shared unpooled open/gate/dispose lifecycle)
KhaozEngine.Catalog.Sqlite    -> Microsoft.Data.Sqlite            (the driver, declared HERE and nowhere below it)
KhaozEngine.Catalog.SqlServer -> KhaozEngine.Catalog.Authoring    (the same seam)
KhaozEngine.Catalog.SqlServer -> Microsoft.Data.SqlClient         (the driver, declared HERE and nowhere below it)
KhaozEngine.Catalog.AzureBlob -> KhaozEngine.Catalog              (IPackStore, IPackStorePruning, the content-address rule and FileSystemPackStore.RelativeKeyFor. NOTHING else, and never the authoring half)
KhaozEngine.Catalog.AzureBlob -> Azure.Storage.Blobs              (the SDK, declared HERE and nowhere below it, and no Azure.Identity: the caller hands over a built BlobContainerClient)
KhaozEngine.Server            -> KhaozEngine.Catalog.Authoring    (umbrella ProjectReference)
KhaozEngine.Server            -> KhaozEngine.Catalog.Netcode      (umbrella ProjectReference)
KhaozEngine.Server.Admin      -> KhaozEngine.Catalog.Authoring    (CatalogAdminActions, the sixteen registered actions)
```

**Three of those placements are the load-bearing ones.** `Catalog.Authoring` and `Catalog.Netcode` are in the
`Server` umbrella and not in `Foundation`, because neither may enter a client graph: the door layer needs
`Netcode`, and the authoring seam is what every SQL provider hangs off. The two SQL providers are in NO
umbrella, the same rule the `WorldStore` and `Commerce` pairs follow, so an umbrella consumer takes no database
dependency for content it only reads. And `CatalogAdminActions` lives in `KhaozEngine.Server.Admin` rather than
in `Catalog.Authoring`: the helper needs `ServerAdmin` and the authoring store together, and putting it in the
authoring package would give every opt-in SQL provider a transitive edge to the whole netcode stack. The price
is that a game registering the actions on a `ServerAdmin` with no HTTP endpoint cannot reach the helper, which
is theoretical while there is one transport and the status codes are HTTP.

`KhaozEngine.Catalog.AzureBlob` follows the same opt-in rule as the two SQL providers: it is in NO umbrella and
a game references it explicitly, so nothing that merely reads content pulls an Azure SDK. Its one edge is on
`KhaozEngine.Catalog` and it never reaches the authoring half, because it implements a READ side seam and has
no business with a draft, a publish or a database. Inside the package the SDK is confined to the internal
`IBlobContainer` seam and its single adapter, which is what keeps `Azure.Storage.Blobs` out of every other
file: the store itself is ordinary code over five plain members, and the service's own shapes (a status code,
an `ETag` condition, a streaming download's declared length) stop at the adapter. The package's public surface
names one SDK type, the `BlobContainerClient` a caller hands to the constructor.

**Taking no third-party dependency at all is the load-bearing part**, not a side effect of a young package. A
game CLIENT needs the read side, and a client that reached it through a package carrying a database driver
would ship one. `System.IO.Compression` and `System.Security.Cryptography` are in box, so the pack formats and
the `kec/` digests declare nothing. The database sits the other side of a package boundary rather than a type
boundary: authoring, publish and the two SQL providers are `KhaozEngine.Catalog.Authoring` and its `Sqlite` /
`SqlServer` siblings, and `Catalog` never references any of them. That edge runs one way,
`Catalog.Authoring -> Catalog`, which is what keeps the graph acyclic. `ArchitectureTests.Catalog_CarriesNoPackage_AndNeverReachesItsAuthoringHalf`
asserts both halves of that on the project graph, so neither is a claim.

`KhaozEngine.Catalog` grants `InternalsVisibleTo` to `KhaozEngine.Catalog.Authoring` for one internal member,
`ContentFieldSchema.FindDefect` with its `ContentFieldSchemaFinding`. The bundle reader maps the first rule a
schema breaks to its own refusal from that finding, never from the message. A public form would add a second
validation contract beside the constructor's plain argument exceptions. The grant adds no project edge, so the
graph still runs `Catalog.Authoring -> Catalog`, and both packages ship under one `KhaozEngineVersion`, so the
grant cannot skew across versions.

The seams the family owns are in the table above: `IPackStore` (four providers now, not one),
`IContentAuthoringStore`, optional `IContentVersionRowSource`, `IContentLoadIndex`, `IContentValidator`,
`IContentVersionPointerSource` and
`ContentStringFallback`. Two more are read-only shapes the registry takes rather than backend seams, so they
have no row: `IContentRowCodec` is how a type turns a row into bytes and back, registered beside the schema,
and `IContentSnapshot` is the read face of one loaded version, which `ContentSnapshot` and `ContentRuntime`
both implement and which is what `KhaozEngine.ItemInstances` reads content through.

## Bug report package edges

The five opt-in packages sit outside every umbrella. E1 capture and the E2 client were introduced in
21.4.0, and the E3 relay and Azure backend are staged for 21.5.0. `KhaozEngine.BugReports.Contracts` is
BCL-only, with no project or third-party package references. The direct edges from the five csproj files are:

```text
KhaozEngine.BugReports           -> KhaozEngine.BugReports.Contracts
KhaozEngine.BugReports           -> KhaozEngine.Diagnostics
KhaozEngine.BugReports           -> KhaozEngine.Http
KhaozEngine.BugReports           -> KhaozEngine.Platform
KhaozEngine.BugReports.Client    -> KhaozEngine.BugReports
KhaozEngine.BugReports.Client    -> KhaozEngine.BugReports.Contracts
KhaozEngine.BugReports.Client    -> KhaozEngine.Diagnostics
KhaozEngine.BugReports.Client    -> KhaozEngine.Gpu
KhaozEngine.BugReports.Client    -> KhaozEngine.Windowing
KhaozEngine.BugReports.Client    -> KhaozEngine.Imaging
KhaozEngine.BugReports.Client    -> KhaozEngine.Gui
KhaozEngine.BugReports.Client    -> KhaozEngine.Game
KhaozEngine.BugReports.Client    -> KhaozEngine.App
KhaozEngine.BugReports.Relay     -> KhaozEngine.BugReports
KhaozEngine.BugReports.Relay     -> KhaozEngine.BugReports.Contracts
KhaozEngine.BugReports.Relay     -> KhaozEngine.Diagnostics
KhaozEngine.BugReports.Relay     -> KhaozEngine.Http
KhaozEngine.BugReports.Relay.Azure -> KhaozEngine.BugReports.Relay
KhaozEngine.BugReports.Relay.Azure -> Azure.Storage.Blobs  (SDK declared here)
KhaozEngine.BugReports.Relay.Azure -> Azure.Storage.Queues  (SDK declared here)
KhaozEngine.BugReports.Relay.Azure -> Azure.Data.Tables  (SDK declared here)
```

The client owns GPU capture and screen integration. Report previews reach the internal Render2D runtime
codec through the client's existing Gui and Game references. The reduced JPEG operation uses the Imaging
reader by default and the first-party native image decoder when selected.
The core and relay have no GPU, window or game
edge, so a headless server can take the core and an independent host can take the relay. The relay's
`BugReports` edge is the shared viewer page, its `BugReports.Contracts` edge is validation and wire
records, its `Diagnostics` edge is the engine `ILogger`, and its `Http` edge retries the GitHub App
token exchange. Issue and comment POSTs are never retried in-process.

`BugReportServiceOptions.ReporterIdentityTerms` is a game-owned `Func<IEnumerable<string>>`, called once on the
background finish thread for each report. `ReportRedactor.WithReporterIdentityTerms` snapshots that source through
the existing Diagnostics edge. No account, authentication or game dependency is added. The game supplies identity
spellings and the redactor masks them in every section. Source and pattern construction failures mask every section
string instead of sending identity unmasked.

`Relay.Azure` implements only the media, queue and quota seams. Its three SDK references are declared
there, with no `Azure.Identity` reference. Hosts supply built clients and own credentials, provisioning,
access policy, poison scheduling and retention. HTTP and queue triggers stay in the host. The relay
references no ASP.NET Core, Azure Functions or third-party package. Architecture tests pin these exact
references and keep both relay packages out of the umbrella closures.

## Item instance package edges, and the two deliberately not crossed

`KhaozEngine.ItemInstances` adds five edges, every one forward and acyclic:

```
KhaozEngine.ItemInstances -> KhaozEngine.Items         (the slots a payload rides in, and ItemSlot.MaxPayloadBytes, which the cap is rather than copies)
KhaozEngine.ItemInstances -> KhaozEngine.Catalog       (the content ids a payload references, IContentSnapshot, and the ONE varint definition in the tree)
KhaozEngine.ItemInstances -> KhaozEngine.Primitives    (the foundation leaf)
KhaozEngine.ItemInstances -> KhaozEngine.Diagnostics   (ILogger, for the validator's one log line, and nothing else)
KhaozEngine.Foundation    -> KhaozEngine.ItemInstances (umbrella ProjectReference, like every other Foundation package)
```

It sits ABOVE `Items` and `Catalog` in `Foundation`, which is the whole shape of the split: `Items` owns the
slot arithmetic and holds the payload bytes without ever reading them, and this package owns what the bytes
MEAN. It takes no third-party dependency, for the same reason `Catalog` takes none: a game CLIENT decodes an
item, and a client that reached the decoder through a package carrying a database driver would ship one.

**The `Diagnostics` edge buys exactly one log line.** `InstanceValidator` is pure and emits nothing, so the
emission lives in `InstanceValidationTelemetry`, and the `ILogger` it writes through ARRIVES BY ARGUMENT from
`LogManager.GetLogger` rather than through the ambient `Log` facade. `KhaozEngine.Diagnostics` references no
project of its own, so it sits below this package and the edge cannot close a cycle. Null logs nothing, which
is what a headless test wants.

**The interesting entry is the edge that was NOT added: `Items` does not reference `ItemInstances`.**
`ItemContainer.SetSlotAt` has to know whether the payload it is handed is canonical, and whether a
quarantined slot's bytes are a well formed `KECQ` wrapper. The decoder that can answer both lives in the
package ABOVE it, and writing a second varint reader down in `Items` is forbidden outright, because two
implementations of a canonical form is how a stored payload ends up legal to one of them and not the other.
So the checks arrive the same way the stacking rule already does, as predicates on the constructor:

```csharp
new ItemContainer(
    slotCount: 28,
    stackable: Stackable,
    payloadCanonical: ItemInstancePayload.IsCanonical,        // KhaozEngine.ItemInstances
    quarantineWellFormed: QuarantineWrapper.Verify);          // KhaozEngine.ItemInstances
```

Two details make that a real door rather than a gesture. Both predicates are `Func<ReadOnlyMemory<byte>,
bool>`, which is why `ItemInstancePayload.IsCanonical` carries a registry-free overload at all: the seam
shape came first. And **left null, the matching door is SHUT rather than open**. A container built with no
`payloadCanonical` refuses every non-empty, non-quarantined payload, and one built with no
`quarantineWellFormed` refuses every non-empty quarantined payload, so a caller that forgot to wire the
predicate gets a refusal instead of an unchecked write. The check runs on every call rather than under a
`Debug.Assert`, because a door that only guards on a developer machine is not a door.

The consequence a reader should expect: `KhaozEngine.Items` still declares zero project references and ships
as a leaf, and a consumer that wants plain stacks and nothing else never pulls the instance decoder in.

`PagedItemContainer` keeps `max_stack` behind the same content-free shape. Its optional `Func<int, int>`
`stackCap` returns the current cap for a definition on each operation. A consumer can close that delegate over
its catalog runtime, while `KhaozEngine.ItemInstances` stores no row and names no catalog row type. Null or a
zero answer keeps the engine ceiling. A negative answer is a caller error. The legacy five-argument
constructor remains for binary compatibility. The additive overload takes the cap as its required sixth
argument, after the two payload-door predicates, so existing three-to-five-argument calls are unambiguous.

### The content types, the generator, crafting and the stat evaluator add NO edge

`KhaozEngine.ItemInstances` gained four whole subsystems and its `ProjectReference` list did not move. The five
edges above are still the five. Each of the four is worth naming, because the obvious implementation of each
one would have added an edge:

- **The eighteen content types and their `KEC0100` validator** need the catalog's registry, schemas, row
  codecs and `IContentSnapshot`, which the package already referenced for the content ids a payload carries.
  They need no authoring store and no publish path: a type is REGISTERED from code and VALIDATED from a
  snapshot, and both sides of that are `KhaozEngine.Catalog`, the read half. `KhaozEngine.Catalog.Authoring`
  is a `Server` package and is not in the graph.
- **The candidate tables and the generator** need `IRandomSource`, which lives in `KhaozEngine.Primitives`
  and was already an edge. A generator takes one by CONSTRUCTOR, so the seam does not widen.
- **The crafting framework** needs nothing new either. `ICraftOperation` is an INVERTED seam: a game
  implements it and registers an instance in a `CraftingRegistry` the host constructs, so an exotic
  operation reaches the engine without the engine referencing the game, the same shape
  `GpuBackendProviders` uses one stack over.
- **The stat evaluator** reads `stat` rows off the same snapshot and folds integers.

**The interesting entry is again a seam deliberately not crossed: `KhaozEngine.Stats` is untouched, and
`ContentStatEvaluator` deliberately does not live in it.**

```
KhaozEngine.ItemInstances -> KhaozEngine.Stats    (NOT added, and the type stays out of Stats)
```

`KhaozEngine.Stats` is a shipped FLOAT kernel, and every number on this path is an integer because a client
and a server have to agree on a displayed value bit for bit. Putting the content stat evaluator inside
`Stats` would mean one package holding two incompatible arithmetics under one name, and the first reader
looking for "the stat system" would find whichever one the file order gave them. Putting it here instead
keeps each package answering one question, and the layering follows: `Stats` sits beside this package in
`Foundation` rather than under it, `ItemInstances` does not reference it, and a game picks ONE of the two for
a given stat rather than both. The engine's own `StatSet` is unchanged by any of this.

The consequence a reader should expect: `KhaozEngine.Foundation`'s graph is the same set of packages it was
before the four subsystems landed, and a client that decodes an item still pulls no database, no journal type
and no float stat kernel.

## The item instance JOURNAL edges, and the tile netcode edge that was not added

`KhaozEngine.ItemInstances.Journal` adds three edges, every one forward and acyclic:

```
KhaozEngine.ItemInstances.Journal -> KhaozEngine.ItemInstances   (the page, the paged container, the codec and the remap pass)
KhaozEngine.ItemInstances.Journal -> KhaozEngine.WorldStore      (JournalProjectionSection in, JournalCommit out)
KhaozEngine.Server                -> KhaozEngine.ItemInstances.Journal (umbrella ProjectReference, like every other Server package)
```

**It is a third small package for a LAYERING reason rather than a size one**, and both halves of that reason
are load bearing. Composing a `JournalCommit` needs `KhaozEngine.WorldStore`, which is a `Server` package, so
the same code inside `KhaozEngine.ItemInstances` would drag `WorldStore` into `Foundation` and therefore into
every client build, when the whole point of putting the record in `Foundation` is that a client decodes an
item with no database and no journal type in its graph. Putting it inside `KhaozEngine.WorldStore` instead
would give the journal an opinion about items, which the journal design ruled out and which the code still
honours: a grep for `ItemStack`, `ItemContainer` or `KhaozEngine.Items` across `WorldStore`, both providers
and both journal design docs returns zero hits.

**The two event BODIES added no edge either.** `ItemGeneratedEvent` and `ItemCraftedEvent` live here rather
than beside the generator and the executor that cause them, which is the same layering argument the package
itself is: an event body is a `Server`-side durable record, and putting one in `KhaozEngine.ItemInstances`
would put an event-shaped type in `Foundation`. The generator hands back a `GenerationResult` and the
executor hands back a re-encoded payload, and the caller composing the commit encodes either one, so neither
the generator nor the crafting framework writes a journal byte and neither needs to know a journal exists.
Both bodies are written in terms of types this package already had in its graph.

**The interesting entry here is again an edge that was NOT added: `KhaozEngine.TileWorld.Netcode` gained a
component and a fragmenter and NO items dependency.** A drop's instance is `TileGroundItemInstance`, an
opaque `long` and opaque bytes, seated beside `TileGroundItem` only when there is an instance. The tile
netcode never decodes either and has no way to, which is what lets a game bring its own item model to the
same server. `TileFragmentedMessage` and `TileFragmentReassembler` are item agnostic for the same reason: they
move bytes, and what a stream carries, what kind the game gives the frames and what decodes the reassembled
bytes are all the caller's. The format itself now lives in `KhaozEngine.Netcode` as `MessageFragmenter` and
`MessageReassembler`, with the tile types as wrappers at the tile width, over an edge this package already had.
`GroundItemPayloadProjection.Project` lives on the item-aware side and hands its
public bytes to `TileWorldServer.SpawnGroundItem`, so adding the safe projection door adds no reverse edge.
The split of the page sync follows from that and is by OWNERSHIP of the bytes.
`ContainerPageDelta` and `ContainerPageSyncRequest` live in `KhaozEngine.ItemInstances`, because only the
page codec may write the entry body they carry, and the envelope and the fragmenter live in
`KhaozEngine.TileWorld.Netcode`, because only it owns the frame. The SERVER composes the two.

### Three copied constants, and which of them a test can hold equal

Each of these is a number two packages both have to state, because the edge that would let one read the
other does not exist and must not. Two are covered by a test and the third cannot be.

| Constant | Copied from | Held equal by |
|---|---|---|
| `ContainerPageDelta.MaxGameMessageBytes` (and `GameMessageEnvelopeBytes`) | `TileProtocol.MaxGameMessageBytes` and its `GameMessageHeader`, in a `Server` package the `Foundation` delta cannot reference | `PageSyncFrameBoundTests` in `KhaozEngine.TileWorld.Netcode.Tests` |
| `TileProtocol.MaxInstancePayloadBytes` | `ItemSlot.MaxPayloadBytes` and `ItemInstancePayload.MaxInstancePayloadBytes`, in item packages the tile netcode must not reference | `InstancePayloadCapParityTests` in `KhaozEngine.Server.Tests` |
| `ItemContainerPageCodec.MaxPageBytes` | `JournalLimits.EngineMaximumProjectionSectionBytes`, a `Server` package the `Foundation` codec cannot reference | NOTHING, and nothing can. Moving one means moving the other by hand ([#910](https://github.com/APKiwiOrg/KhaozEngine/issues/910) item 4) |

The two that ARE covered are covered by a TEST PROJECT composing what the packages may not, which is the only
place the two sides of each copy meet. `KhaozEngine.TileWorld.Netcode.Tests` references
`KhaozEngine.ItemInstances` for `PageSyncFrameBoundTests` and for nothing else, with the reason written in the
csproj beside the reference so a later reader does not read it as the over-broad reference AGENTS.md warns
about: push CI selects test projects by the reference graph, so an unexplained extra reference degrades that
selection silently. `KhaozEngine.Server.Tests` already referenced `KhaozEngine.TileWorld.Netcode` and
`KhaozEngine.ItemInstances`, and is the only project that sees both, which is why the payload cap parity test
lives there rather than in a new project. The same project holds `ItemInstances.Journal`, because the load
path's facts need a real `JournalProjectionSection` and the page codec in one place.

The third has no such home. `KhaozEngine.ItemInstances` is `Foundation` and `KhaozEngine.WorldStore` is
`Server`, so a test project seeing both would have to be a server test project asserting on a `Foundation`
constant, which is possible, but the drift it would catch is a number nothing realistic approaches: a hundred
entries at the maximum non-quarantined entry size is 53,209 bytes against a 2 MiB cap. The const's own doc
names the declaring file, line and symbol instead, which is the cheapest thing that keeps the copy findable.

## Surface-source seam: INavSurfaceProvider (a deliberate non-edge)

The step-aware overworld bake (`NavGridBaker.BakeOverworldSteps`) needs a per-cell walkable surface
height. The obvious source for a game with real physics is a downward probe against its `IPhysicsWorld`
(`PhysicsGroundProbe` or similar), which would suggest a `KhaozEngine.Navigation -> KhaozEngine.Physics`
edge. That edge was deliberately NOT added:

```
KhaozEngine.Navigation -> KhaozEngine.Primitives   (unchanged)
KhaozEngine.Navigation -> KhaozEngine.Collision     (unchanged)
KhaozEngine.Navigation -> KhaozEngine.Terrain       (unchanged)
KhaozEngine.Navigation -x KhaozEngine.Physics       (no edge - INavSurfaceProvider is the seam instead)
```

`INavSurfaceProvider` (`TrySample(x, z, out height, out headroom) -> bool`) is the surface-source seam:
`KhaozEngine.Navigation` codes against the interface only. `TerrainSurfaceProvider`, the shipped default,
implements it over `KhaozEngine.Terrain`/`KhaozEngine.Collision`, both dependencies the package already
has. A game that wants a physics-probe surface instead implements `INavSurfaceProvider` itself (or wraps a
delegate in `DelegateSurfaceProvider`) in its own code, over its own `IPhysicsWorld`, and hands the
provider to `BakeOverworldSteps`. The hop bake (`NavGridBaker.BakeOverworldHops`) reads its heights
through the same provider seam as `BakeOverworldSteps`, so hop-link generation adds no dependency
either. `KhaozEngine.Navigation`'s dependencies stay exactly `Primitives`,
`Collision`, `Terrain`, matching the package-global rule that a nav bake never re-touches a physics world
at query time (it already does not re-touch `TerrainCollision`/`WorldColliders` either, per
`NavGridBaker.BakeOverworld`). This is the same shape as the pathfinding seam above: an interface exists
not to contain a third-party library, but to keep an optional data source out of a package's dependency
graph while still letting a consumer plug one in.

**Phase 2 widens the same seam to many surfaces per column, the same non-edge.** The layered overworld
bake (`NavLayerBaker.BakeOverworldLayered`, vertical worlds phase 2, issue #30) needs more than one
walkable surface per XZ column, since a bridge deck over a path or a roofed interior under its roof puts
two standable surfaces at the same point, and `INavSurfaceProvider.TrySample` can only ever report one.
`INavColumnProvider` (`SampleColumn(x, z, Span<NavSurfaceSample>) -> int`) is that widening: every
standable surface in the column, bottom-up, each with its own headroom. It inverts exactly like
`INavSurfaceProvider` did, so the dependency graph does not change:

```
KhaozEngine.Navigation -> KhaozEngine.Primitives   (unchanged)
KhaozEngine.Navigation -> KhaozEngine.Collision     (unchanged)
KhaozEngine.Navigation -> KhaozEngine.Terrain       (unchanged)
KhaozEngine.Navigation -x KhaozEngine.Physics       (still no edge - INavColumnProvider is the seam)
```

`SurfaceColumnAdapter` wraps an `INavSurfaceProvider` so a phase-1, single-surface world can run through
the layered bake unchanged (degenerating to one layer), and `DelegateColumnProvider` mirrors
`DelegateSurfaceProvider` for a provider supplied as a plain delegate. The physics-side counterpart is
`PhysicsColumnProbe` in `KhaozEngine.Physics`: a repeated downward raycast sweep that reports every
standable surface in a column with its headroom to the hit above it, the same STATICS-ONLY stance as
`PhysicsGroundProbe`. Physics cannot reference Navigation any more than Navigation can reference Physics
(the layering forbids the reverse edge too), so the game glues `PhysicsColumnProbe.Sample` to
`INavColumnProvider.SampleColumn` with a one-line delegate. No new package, no new dependency edge either
direction.

## GPU multisample capability contract

`GpuSampleCounts` is an engine-owned flags type, exposed through `GpuCapabilities.SupportedMsaaSampleCounts`.
Backends can supply sparse support through the named `FromSupportedMsaaSampleCounts` factory without changing
the existing constructor signature or exposing a native enum. `MaxMsaaSampleCount` is the highest member and
is a diagnostic, not proof that lower members exist. `AntiAliasing.ResolveFor` consumes the complete set.
Vulkan intersects framebuffer and per-format masks before populating it, and direct texture creation rejects
missing counts. Default capabilities describe the safe single-sample floor consistently.

## GPU backend-selection provenance: one new edge, `Gpu -> Diagnostics`

Since 17.21.0 `KhaozEngine.Gpu` references `KhaozEngine.Diagnostics`, so `GpuDeviceContext` can log which
backend it selected and where that decision came from:

```
KhaozEngine.Gpu -> KhaozEngine.Diagnostics   (logging only: one INFO line per created device naming the
                                              backend and its origin, plus a WARN when KE_GRAPHICS_BACKEND
                                              was set to something unparseable)
```

The edge is legitimate rather than a layering break. `Diagnostics` is a dependency-free leaf (its own catalog
row is "Pure .NET") and is already referenced by GPU-stack peers `Audio`, `Gui`, and `Terrain`, so it adds
nothing to any closure and changes no umbrella membership. It cannot reintroduce GPU into the GPU-free
`Foundation` / `Server` closures either, because the edge runs FROM `Gpu`, not INTO it. `ArchitectureTests`
needed no rule change: it constrains third-party `PackageReference` homes and umbrella membership, and this is
an engine-internal `ProjectReference` that alters neither.

Why it is worth an edge at all: without it, a mistyped `KE_GRAPHICS_BACKEND` is indistinguishable from the OS
default. The selector falls back to the probe, the run produces a perfectly ordinary trace, and the result reads
as "the requested backend did not help" when that backend never ran. `GpuBackendSelection` records the
provenance and the raw override value, and this edge is what lets the engine say so out loud.

The edge has since carried more per-device traffic without changing shape: the 17.22.0 Direct3D11 driver-threading
line and its WARN, and 17.24.0's adapter line, its Windows overlay-injector line and WARN, and the INFO line for
the `KE_D3D11_PREVENT_THREADING_OPTIMIZATIONS` flag. All of it is logging out of `Gpu` into `Diagnostics`, so the
reasoning above is unchanged and no new reference was needed. The 17.24.0 module scan uses `System.Diagnostics.Process`
from the BCL, not a new package.

### 17.25.0 puts a `Diagnostics` TYPE in a `Gpu` signature for the first time

`GpuTelemetry.WithGpu` fills a `KhaozEngine.Diagnostics.TelemetrySessionInfo` from a device, so the edge now
carries an API surface and not only log calls. Still no new reference and still the same direction, but it is
worth naming because it decided where the bridge lives. `Diagnostics` cannot map the GPU enums itself: it sits
UNDER `Gpu` on this edge, and naming `GpuBackendKind` there would be a cycle. So the header's GPU fields are
plain strings and nullable bools, and the mapping onto them is an extension method in the package that owns the
enums. A consumer holding only an `AppWindow` calls the value overload, which is why `AppWindow` needs no new
member and `Windowing` needs no new edge.

### 17.32.0 adds a second `Diagnostics`-typed `Gpu` surface, and one more seam member

`GpuTelemetryChannels` projects a `GpuDeviceCounters` onto `KhaozEngine.Diagnostics.TelemetryChannel` rows, which
is the same edge in the same direction as `GpuTelemetry.WithGpu` above and needs no new reference either. It is a
SEPARATE type rather than more methods on `GpuTelemetry`, because the two do different jobs: that one fills the
header's creation-time identity once, this one appends numbers that move to every sample row.

The seam member is `IGpuDevice.Counters`, default-implemented like `IGpuDevice.Diagnostics` beside it, so it was
appended without breaking any implementer and every backend that counts nothing answers honestly
(`GpuDeviceCounters.HasValue` false, which is a different fact from counting and finding zero). `GpuDeviceContext`
and `AppWindow` forward it, both reading THROUGH to the device on every access, because unlike everything else the
header carries these numbers change on every frame. The two NATIVE backends fill it: `KhaozEngine.Gpu.D3D11` from
17.32.0, and `KhaozEngine.Gpu.Vulkan` from 17.34.0, which is also where the struct gained its `AcquireWaitCount`
and `AcquireWaitMs` pair and `GpuTelemetryChannels` gained the matching `gpuAcquireWaits` and `gpuAcquireWaitMs`
columns.

**Two members mean subtly different things on the two native backends, and the seam scopes both rather than
pretending otherwise.** `BackpressureStallCount` folds a second wait onto one accumulator on Vulkan, the command
list meeting its own oldest buffer slot, because one lever sizes both that and the ring segments there.
`DrainCount` is the one that can mislead a reader COMPARING the two: a backend that can determine caught-up
without flushing does not count that call, and the native Vulkan drain can, while the native Direct3D 11 drain
must signal a fresh point and flush because its immediate context holds work no fence value describes
([#545](https://github.com/APKiwiOrg/KhaozEngine/issues/545)). Both are locally correct, so the same consumer
call pattern reads higher on Direct3D 11 for a reason that is not a stall, and `DrainMs` is the figure that
compares across backends. A seam member whose meaning is backend-shaped has to say so where it is defined, or
the first cross-backend reading is the place it gets discovered.

### The stored backend preference deliberately adds NO edge (17.23.0)

Letting a player pick the backend in game is naturally read as "`Gpu` needs to load a setting", which would mean
a settings or persistence reference and would invert the layering: `KhaozEngine.Gpu` sits at the bottom with
only `Diagnostics` + `Primitives`, and the persistence stack sits above it. So the preference is DATA, a
`GpuBackendKind?` passed down (`GameAppOptions` to `AppWindow` to `GpuDeviceContext`), and the engine does no
file IO for it. The same rule is why the creation fallback only REPORTS
(`GpuBackendSource.FallbackAfterFailure` plus `RequestedBackend`) and never clears the offending setting: the
game owns that write. Direction of flow is what keeps the closure intact, not the size of the dependency.

## D3D11 driver-threading probe: a declared package, not a new seam

Since 17.22.0 `KhaozEngine.Gpu` declares a `PackageReference` to `Vortice.Direct3D11`, mapped by
`ArchitectureTests` to the `Gpu` home:

```
KhaozEngine.Gpu -> Vortice.Direct3D11   (diagnostics only: ID3D11Device::CheckFeatureSupport with
                                         D3D11_FEATURE_THREADING, read once at device creation on
                                         Windows on the native Direct3D 11 backend, and nowhere else)
```

It arrived as a declaration of something the graph already had: `Vortice.Direct3D11` was a transitive dependency
of the `Veldrid` package the engine ran on until 18.0.0, and
`ArchitectureTests.EveryThirdPartyPackage_IsDeliberatelyMapped` requires every third-party reference a packable
library uses to be a deliberate edit rather than something inherited by accident. `Gpu` is the correct home for
THIS use: the probe reads a raw `ID3D11Device` pointer the backend hands across the seam, and nothing outside
`Internal/D3D11ThreadingProbe` names a Vortice type inside this package.

`Vortice.Direct3D11` now has a SECOND home, `KhaozEngine.Gpu.D3D11`, and that is a different use rather than a
widening of this one: that package IS the Direct3D 11 interop, so the binding is its subject matter and not a
diagnostic borrowed from a neighbour. Both homes pin the same Vortice 2.3.0 line, so there is exactly one D3D11
binding and one `SharpGen.Runtime` in the graph. That line was chosen because it was what the removed `Veldrid`
package depended on, and with it gone the pin is free to move, which is deliberately NOT part of 18.0.0
([#726](https://github.com/APKiwiOrg/KhaozEngine/issues/726)). The native backend adds
`Vortice.D3DCompiler` on the same line for its own FXC call, and that one is its alone.

It also does not widen what loads at runtime anywhere else. The probe's guard returns before any Vortice type is
named, so on macOS and Linux, and on any non-Direct3D11 backend, that assembly is never loaded at all. The
containment is therefore stronger than "confined to one package": it is confined to one method, on one OS, on one
backend. Why it is worth having at all is in [USING-KHAOZENGINE.md](USING-KHAOZENGINE.md): a driver that cannot
build command lists makes Windows emulate them in software, and until 17.22.0 nothing could tell that machine
apart from one that was simply slow.

## Out-of-package graphics backends: an INVERTED edge, `GpuBackendProviders`

Every backend before this one lived inside `KhaozEngine.Gpu`, so the seam and its implementation shared an
assembly and the selector could just construct one. A backend that ships in its own opt-in package (the native
Direct3D11 backend is the first) cannot work that way: `Gpu` referencing it would be a cycle, and folding it back
into `Gpu` would make its interop non-optional for every consumer including the Linux server heads.

So the edge is inverted. `KhaozEngine.Gpu` declares `IGpuBackendProvider` and a `GpuBackendProviders` registry
keyed by `GpuBackendKind`, the backend package implements the interface, and the CONSUMING APP joins the two with
one explicit call at startup:

```
KhaozEngine.Gpu.D3D11 -> KhaozEngine.Gpu      (the only direction. Gpu never references a backend package)
consumer              -> both                 (and calls KhaozEngineD3D11.Register() once)
```

Two properties are load-bearing, and both are decisions rather than conveniences. Registration is EXPLICIT, not a
`[ModuleInitializer]` and not reflection by assembly name: the CLR loads an assembly lazily on first type
reference, so a package reference with no static type use does not guarantee an initializer runs, and a silent,
machine-dependent failure is the worst shape for a switch whose purpose is attributing measurements to a backend.
And a MISSING registration throws rather than falling back for every provenance except one, which keeps it
distinguishable from the genuinely different fact that a machine cannot run the backend (that one is answered by
the provider's own functional probe and reported through the existing `FallbackAfterFailure` path). The
exception is a PLAYER'S STORED CHOICE (`GpuBackendSelection.CameFromStoredPreference`, which covers a
`UserPreference` and a preference already redirected off a member retired in 18.0.0): a settings file outlives
the build that wrote it and the machine it was written on, and refusing the boot leaves the player unable to
reach the setting that caused it, so that one falls back to the platform default and reports
`FallbackAfterFailure`, the signal a game clears the preference on. `GpuBackendSource.DefaultProviderMissing`,
which 17.40.0 appended for a DEFAULT with no provider, is retired at 18.0.0 with NO PRODUCER: there is no
incumbent to create instead, so that case now throws like any other wiring gap, and the member survives only
because the enum is append-only. Full reasoning in
[design/D3D11-NATIVE-BACKEND-DESIGN-2026-08-02.md](design/D3D11-NATIVE-BACKEND-DESIGN-2026-08-02.md), section 4.1
and decisions P4 and I2.

### The second instance: `KhaozEngine.Gpu.Vulkan`

The pattern above is used three times now, which is what turns it from a one-off into the shape an out-of-package
graphics backend has here. `KhaozEngine.Gpu.Vulkan` is phase 3 of the same program and takes the same inverted
edge. As of `17.34.0` it registers a real provider through `KhaozEngineVulkan.Register()`, answers a real
functional machine probe, and creates a real HEADLESS device
([#514](https://github.com/APKiwiOrg/KhaozEngine/issues/514)) that hands out command lists and submits them
([#517](https://github.com/APKiwiOrg/KhaozEngine/issues/517)), with a real resource factory behind it
([#519](https://github.com/APKiwiOrg/KhaozEngine/issues/519)) and real descriptors
([#520](https://github.com/APKiwiOrg/KhaozEngine/issues/520)). The recording members those lists can serve are
`UpdateBuffer`, which routes to the uniform ring or the per-list staging arena
([#518](https://github.com/APKiwiOrg/KhaozEngine/issues/518)), all four resource-set binds, which record into
a per-slot array and flush as contiguous-run `vkCmdBindDescriptorSets`
([#521](https://github.com/APKiwiOrg/KhaozEngine/issues/521)), and the whole rendering half: the framebuffer
bind, both clears and both scissor members, over a `vkCmdBeginRendering` deferred to the first draw with no
`VkRenderPass` and no `VkFramebuffer` behind it at all
([#522](https://github.com/APKiwiOrg/KhaozEngine/issues/522)), whose attachment layout transitions ride that
deferred begin from [#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524). The factory also builds shader
sets and compute
shaders ([#526](https://github.com/APKiwiOrg/KhaozEngine/issues/526)), which is the row that split the shader
seam in two (see the shader-seam section below), and both PIPELINES
([#523](https://github.com/APKiwiOrg/KhaozEngine/issues/523)), which closes its refusal list entirely: every
member of `IGpuResourceFactory` is built on this backend now. That row added two seams of its own rather than
one, and the split is load-bearing: `IVulkanPipelineApi` CREATES pipelines and is unreachable from the recording
type (a pipeline creation is a shader compile, and one inside a frame is the classic hitch), while
`IVulkanPipelineBinder` is the single `vkCmdBindPipeline` a command list holds and can make nothing. The BARRIER
AND LAYOUT TRACKER ([#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524)) added one more,
`IVulkanBarrierRecorder`, and it is a seam for a reason worth stating because it looks redundant next to the
budget seam that already carries `vkCmdPipelineBarrier2`: that one is consumed through a `where TSink : struct`
constraint so the JIT monomorphizes it onto the per-draw path, so it cannot be held as a FIELD without boxing,
and the tracker needs a held emitter. Both implementations are one call into a batching function that takes the
command sink as a generic parameter, so every barrier still passes through the budget seam, and the seam is
where the sink is SUBSTITUTED: the real recorder drives a `VulkanCmdSink` over the command buffer it is handed
and the device-free one drives the counting sink, which is what makes the per-draw barrier budget an assertion
that can fail rather than one that cannot see an image barrier at all. Since
[#527](https://github.com/APKiwiOrg/KhaozEngine/issues/527) the WINDOWED entry point is real too: a platform
surface chosen from `GpuWindowKind`, `VK_KHR_swapchain` on the device, and `SwapchainFramebuffer`,
`ResizeSwapchain` and `Present` all live behind a present boundary that acquires, resizes, recreates and
presents. **That row also changes what the seam's "a resize reconfigures nothing" wording means here**: on
Direct3D 11 and Metal vsync is an argument of the present call, and Vulkan cannot change a swapchain's present
mode in place at all, so a runtime `SyncToVerticalBlank` change on this backend queues a full recreate applied at
the next present boundary, exactly as a resize does. Since [#525](https://github.com/APKiwiOrg/KhaozEngine/issues/525) it DRAWS: every member of
`IGpuCommandList` is built, so a windowed run presents a frame the backend really rendered. Two more device-free
seams landed with it, on the same principle as every seam above. The DRAW emitter carries the vertex and index
binds, the draws, the dispatch and the dependent-dispatch barrier, and its two implementations reach the driver
through one batching function that takes the command sink as a GENERIC parameter, so the descriptor flush and the
command stay one monomorphized pair while the counting twin can see a `vkCmdDraw` at all: that is what completed
MV4, whose draw-call marginals read zero by construction until something emitted one. The TRANSFER sink carries
the six copy, blit and resolve calls and is deliberately NOT on the budget seam, because none of them scales with
draw count. **A vertex bind is the one class where widening the budget seam would have looked defensible**, since
it genuinely does scale with draw count, and it got its own line instead so the frozen marginals still mean what
they meant. **And the seam's compute rule 1 and rule 2 comment named a mechanism where it meant a rule**, which
is the failure mode a second implementation of one API creates: rule 1 is satisfied here by a real image barrier
at the sampled bind rather than by the queued layout restore that comment described, and a dependent-dispatch
chain inside one list IS ordered here. Both sentences were true of Veldrid's Vulkan backend and false of this
one. The comment names each mechanism separately from the portable rule
([#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529)). Rule 2 now guarantees in-list storage-buffer
visibility on every backend. A dispatch or draw reading an earlier dispatch's writes needs no intermediate
submit or drain. Vulkan emits a global dependency barrier, Direct3D 11 uses SRV/UAV conflict tracking and runtime
ordering, and Metal uses a serial compute encoder and hazard-tracked buffers
([#585](https://github.com/APKiwiOrg/KhaozEngine/issues/585)). Ordering between command lists still requires a
submit boundary and a wait. The ordering contract adds no explicit barrier member or capability flag.
It registers under `GpuBackendKind.VulkanNative`, which landed in
`17.32.0`, so the backend is selectable by name (`KE_GRAPHICS_BACKEND=vulkan-native`) and a machine that cannot
run it arrives through the reported fallback. **Since 17.40.0 the OS probe selects it on Linux**, and since
18.0.0 there is nothing behind it: a process that has not referenced the package has no provider to select and
fails to create a device
([#723](https://github.com/APKiwiOrg/KhaozEngine/issues/723) is the consumer-side shape of that). The
`vulkan-native` CI leg verifies the committed `vulkan-native` goldens on lavapipe, a byte-identical copy of the
incumbent family it was a guest in until `17.41.0`
([#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683)), which is the continuous exercise the rollout is
measured against.

```
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Gpu      (the only direction, again)
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Diagnostics   (the probe's one log line, same as the D3D11 instance)
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Native
KhaozEngine.Gpu.Vulkan -> Silk.NET.Vulkan(+.Extensions.KHR/.EXT)
```

The opt-in headless C++ candidate calls the shared native interop assembly through friend access.
It supports transfers, staging readback, eligible color mip chains, and single-sample graphics draws
with color and depth attachments. Compute, timestamps and presentation stay with the managed provider.
Its checked ABI and staged runtime are documented in [the native package](../native/README.md).


Two things differ from the Direct3D 11 instance, and both are worth knowing before reading one package as a
template for the other.

**No platform guards, and their absence is the decision** (V-P1 of
[design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md](design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md)). The
D3D11 package targets `net10.0` and then spends a whole `[SupportedOSPlatformGuard]`-over-`NoInlining`
apparatus keeping the Vortice interop off the load path on macOS and Linux, because Direct3D is a Windows API
in an assembly that must load everywhere. Vulkan is not: the same managed code runs on Windows and Linux, the
loader resolves at runtime, and a machine without one fails the functional probe and routes through the
existing fallback. So the Vulkan package has no OS-suffixed TFM, no guard attributes and no `NoInlining`
bodies, and adding them back by analogy would create a boundary the backend does not have.

**The binding is contained the same way the Direct3D 11 one is.** `Silk.NET.Vulkan` and its two extension
packages
are mapped to `Gpu.Vulkan` alone in `ArchitectureTests.ThirdPartyHomes`, and no `Silk` type may appear on the
package's externally visible surface (`GpuPublicApiTests.GpuVulkanPublicApi_DoesNotLeakBackendTypes`). The
reason is the seam rather than the load path: a `Silk.NET.Vulkan` type in a public signature makes a consumer
that merely reads it compile against the Vulkan binding, which turns an opt-in backend into a second GPU
vocabulary the engine would owe stability to. Both packages also have their surface pinned member by member
(`GpuD3D11PublicSurface_IsExactlyTheApprovedMembers` and `GpuVulkanPublicSurface_IsExactlyTheApprovedMembers`),
which is what catches a new member that leaks no forbidden type and is therefore invisible to every scan above.

**Both packages grant `InternalsVisibleTo` to `KhaozEngine.TestSupport.Gpu`, and that is the whole cost of one
decision.** Section 2.2 of the Vulkan design declined to extract either backend's uniform ring into a shared
PRODUCTION home, on the rule of three and on the observation that the policy is identical where the mechanism is
not. What is shared instead is the ring's SEMANTIC tests, run against both rings through one internal test-only
interface plus one adapter per backend, all of which live in `KhaozEngine.TestSupport.Gpu`. That project is
`IsPackable=false` and `IsTestProject=false`, so it ships nothing and no shared production home exists, and it
already references both backend packages for the `[GpuFact]` registration seats. So the visibility this costs is
one csproj line each, beside the `KhaozEngine.Render.Tests` grant both already carried. The edge direction is
unchanged: `TestSupport.Gpu -> Gpu.D3D11`, `TestSupport.Gpu -> Gpu.Vulkan` and, since the Metal instance below,
`TestSupport.Gpu -> Gpu.Metal`, never the reverse.

The no-toolchain-package rule below applies to ALL THREE packages, and both assertions are theories over the
three of them.

### The third instance: `KhaozEngine.Gpu.Metal`

`KhaozEngine.Gpu.Metal` is phase 4 and the LAST instance, because after it every API the engine renders on has
an engine-owned implementation behind this seam. It takes the same inverted edge for the third time, registering
through `KhaozEngineMetal.Register()` under `GpuBackendKind.MetalNative`, which landed in `17.35.0` with the
`metal-native` and `mtl-native` tokens, so the backend is selectable by name
(`KE_GRAPHICS_BACKEND=metal-native`) and a machine that cannot run it arrives through the reported fallback.
Neither `IGpuDevice` nor `IGpuCommandList` has an unbuilt member left: it creates devices headless and windowed,
compiles GLSL through SPIR-V to MSL, builds pipelines from a per-program binding table whose indices it AUTHORED
into that MSL, records and submits against an `MTLSharedEvent` timeline, draws, dispatches, and presents through a
`CAMetalLayer`. **Since 17.40.0 the OS probe selects it on macOS**, and since 18.0.0 there is nothing behind
it: a process that has not referenced the package has no provider to select and fails to create a device. The
`metal-native` CI leg verifies the committed `metal-native` goldens on real Apple hardware, a family this
backend has OWNED since `17.41.0` and was a guest in before that, which is the continuous exercise the rollout
is measured against.

```
KhaozEngine.Gpu.Metal -> KhaozEngine.Gpu           (the only direction, for the third time)
KhaozEngine.Gpu.Metal -> KhaozEngine.Diagnostics   (the probe's log lines, same as both siblings)
KhaozEngine.Gpu.Metal -> KhaozEngine.Native        (exact engine-version reference for the C++ candidate)
KhaozEngine.Gpu.Metal -> (no direct third-party package)
```

**That last line is the difference worth knowing, and it is a decision rather than an omission** (M-P3 of
[design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md](design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md)). Phase 2
took `Vortice.Direct3D11` and phase 3 took `Silk.NET.Vulkan` on the reasoning that owning the BACKEND and owning
the BINDING are different things. That reasoning is unchanged and it has nothing to point at here: Silk.NET
ships no Metal, Vortice ships no Metal, and Apple ships no managed binding of any kind. Vendoring
`Veldrid.MetalBindings` was rejected by name (the vendored fork was still in the tree when M-P3 was taken), so
the interop is an engine-owned `[LibraryImport]` layer over
`objc_msgSend` with blittable-only signatures, one file per Objective-C class, and this is the only backend in
the program whose `ArchitectureTests.ThirdPartyHomes` row is empty. **Do not add one for symmetry**, and read
an empty row there as the assertion it is rather than as a missing entry.

**The platform boundary is the Direct3D 11 shape, not the Vulkan one**, and picking the wrong sibling as a
template is the mistake this paragraph exists to stop. Metal is an OS-specific API exactly as Direct3D is, so
the package targets plain `net10.0` (M-P1) and carries the whole
`[SupportedOSPlatformGuard("macos")]`-over-`NoInlining`-`[SupportedOSPlatform("macos")]` apparatus the D3D11
package carries, which with warnings as errors makes CA1416 the compiler-enforced boundary. The Vulkan
package's deliberate ABSENCE of that apparatus (V-P1) is right for Vulkan and wrong here. A macOS-suffixed TFM
would stop this assembly compiling on the Linux `ci.yml` leg and both Windows legs, and stop
`KhaozEngine.Render.Tests` referencing it unconditionally, which is where its device-free tests live.

Everything else is the pattern as before. The surface is pinned member by member
(`GpuMetalPublicSurface_IsExactlyTheApprovedMembers`) beside the leak scan
(`GpuMetalPublicApi_DoesNotLeakBackendTypes`), it grants `InternalsVisibleTo` to `KhaozEngine.Render.Tests` and
to `KhaozEngine.TestSupport.Gpu` for the third shared ring adapter, and it declares no shader-toolchain
package.

### What the backend package may reference, and the one edge it may NOT

`KhaozEngine.Gpu.D3D11` references `KhaozEngine.Gpu`, `KhaozEngine.Diagnostics` (so the support probe can say
WHY a machine is unsupported instead of answering a bare false), `Vortice.Direct3D11` and `Vortice.D3DCompiler`.
It declares NO SHADER-TOOLCHAIN package, and that is decision P2 rather than an accident of ordering. P2 was
written as "no `Veldrid` package" when `KhaozEngine.Gpu` still built a Veldrid device and `Veldrid.SPIRV` was
the toolchain. Both of those are gone since 18.0.0, and what the decision was actually protecting is the
sentence above: the toolchain edge lives in ONE package.

The shader path needs glslang and, for Direct3D 11 and Metal, SPIRV-Cross. They arrive as `Silk.NET.Shaderc`
and `Silk.NET.SPIRV.Cross` (plus `Silk.NET.SPIRV` for the enums the two join on, and a `.Native` package
behind each), and until 18.0.0 they arrived as the single `Veldrid.SPIRV` package.
Referencing any of them from a backend would be the obvious shortcut and is rejected twice over: a toolchain
package inside a backend is a dependency no guard would think to look for, and it would scatter the next
toolchain swap across every backend package instead of keeping it in one.
The edge stays in `KhaozEngine.Gpu` behind internal helpers plus `InternalsVisibleTo`, which is where it already
belongs: this package owns `ShaderValidation`, which uses precisely that static API with no device in existence.

**THE RULE OUTLIVED THE BACKEND IT WAS WRITTEN AGAINST, and that is the point.** It was risk R7 of the removal
design: an engine that deletes the Veldrid incumbent and then lets `Veldrid.SPIRV` creep back out across three
backend packages has swapped one containment problem for a worse one, because the toolchain edge is the harder
of the two to see. `18.0.0` deleted the incumbent
([#687](https://github.com/APKiwiOrg/KhaozEngine/issues/687)) and left the toolchain exactly where it was, one
seat in `KhaozEngine.Gpu`. The swap that replaced it
([#691](https://github.com/APKiwiOrg/KhaozEngine/issues/691), row 8 of
[#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683)) landed in the same release and was a change to one
half of one file, which is the containment paying for itself. The two guards below are what held it there.
`ArchitectureTests.NoTwoShaderToolchains` is the third and the one that matters most now: with no Veldrid
assembly left in the graph, an IL walk for Veldrid types can only pass, so the live guard is the one that
refuses the PACKAGE. It has to, because two copies of glslang in one process corrupt each other, which makes
"reference both for a moment and compare them" a thing that cannot be done at all rather than a thing that is
merely untidy.

**AND THAT SEAM IS TWO MEMBERS NOW RATHER THAN ONE, which is decision V-S3** (section 12.3 of
[design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md](design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md), landed
by [#526](https://github.com/APKiwiOrg/KhaozEngine/issues/526)). `Internal/SpirvFrontEnd` is the glslang half
(GLSL 450 to SPIR-V, under `Internal/SpirvFrontEndPin`) and `Internal/SpirvCrossCompile` is the SPIRV-Cross half.

**THE BACK-END HALF EMITS TWO LANGUAGES NOW, and it has three consumers rather than two** (decision M-S1,
section 12.1 of
[design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md](design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md), landed by
[#575](https://github.com/APKiwiOrg/KhaozEngine/issues/575)). `SpirvCrossCompile` emits SPIR-V to HLSL under
`Internal/HlslCrossCompilePin` and SPIR-V to MSL under `Internal/MslCrossCompilePin`, as two pairs of members in
one file rather than a second file, because the SPIRV-Cross replacement
([#462](https://github.com/APKiwiOrg/KhaozEngine/issues/462)) has to stay one seat. The two pins are separate
because they freeze different option sets and drift independently.

BOTH HALVES INSTALL A NUMBERING between parsing and emitting, and that is the seam's own shape rather than a
detail of either backend. SPIRV-Cross left to itself numbers a resource from a counter of its own: the module's
raw `Binding` decoration on the HLSL path, and a per-stage running count over whatever that stage declares on
the MSL path. Neither is what a backend binds against, so the engine states the number instead of accepting it.

- `Internal/HlslRegisterRemap` installs the register numbering the Direct3D 11 backend binds against, per
  `(stage, set, binding)`. 18.0.0 had to make explicit what `Veldrid.SPIRV` had been doing inside the library.
- `Internal/MslIndexRemap` installs the `[[buffer(n)]]`, `[[texture(n)]]` and `[[sampler(n)]]` indices the
  native Metal backend binds against, through `spvc_compiler_msl_add_resource_binding`
  ([#693](https://github.com/APKiwiOrg/KhaozEngine/issues/693)). Until 18.0.0 the Metal backend READ its indices
  back out of the emitted MSL and joined each argument to a declared element through that stage's SPIR-V
  decorations, because the outgoing `libveldrid-spirv` exported no entry point that could pin one. That parse
  and that join are deleted.

The two rules are deliberately the same rule. Walk every resource the program declares in ascending
`(set, binding)`, take the next index from the counter its register file or argument table chooses, and run the
counters across the WHOLE program rather than per set or per stage, so one element has one number in every stage
that reads it. Each pin records which numbering its emission carries (`registers=perFile`, `indices=authored`),
because the numbering is in the bytes and in no SPIRV-Cross option, so a cache key would not otherwise move when
it changed.

The MSL half asks one question after the emission that the HLSL half does not: `spvc_compiler_msl_is_resource_used`,
per `(stage, set, binding)`, which is how the backend knows which elements a stage actually carries an argument
for. An element with no argument in a stage is not bound for that stage. It also refuses an emission needing one
of SPIRV-Cross's own helper buffers (`spvc_compiler_msl_needs_*`), because those are numbered from the top of
the buffer table, where decision M-B2 pins the vertex streams, and carry no `(set, binding)` for anything to see
them by.

- `KhaozEngine.Gpu.D3D11` reaches both halves, because DXBC is a function of both.
- `KhaozEngine.Gpu.Metal` reaches both halves too, and that is the Direct3D 11 shape rather than the Vulkan one:
  its sources are GLSL and Metal consumes MSL. It reaches one member more than its Direct3D 11 sibling,
  `Internal/MslIndexRemap`, whose scheme it calls a second time to derive its own binding table from the
  reflected layouts. One rule, called from both sides, rather than two derivations to keep in step.
  `Internal/SpirvResourceDecorations`, the `(id, set, binding)` walk the deleted id join used, is no longer
  reached from this backend at all, and `MetalShaderArchitectureTests` asserts its absence.
  `KhaozEngine.Gpu`'s own `Internal/MslBindingOrder` still reads it, from inside the package rather than across
  the seam, which is what lets `ShaderValidation` join an emitted Metal argument back to its declared
  `(set, binding)`. That is its last shipped caller and it leaves with
  [#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604).
- `KhaozEngine.Gpu.Vulkan` reaches the FRONT END ONLY, because Vulkan consumes SPIR-V and
  `vkCreateShaderModule` takes the bytes verbatim, so nothing on that backend's shader path is cross-compiled.

Those one-sided edges are asserted rather than intended, and they need their own assertions because the two
scans below cannot see them: every half lives in the same assembly, so a Vulkan call into `SpirvCrossCompile`
would compile, would add no package reference of its own, and would read identically to every package-level and
assembly-level check. `VulkanShaderFrontEndOnlyTests` reads that backend's `TypeRef` table off disk instead, and
asserts it names `SpirvFrontEnd` and no back-end type. `MetalShaderArchitectureTests` does the Metal half as a
MEMBER check rather than a type check, because that backend names `SpirvCrossCompile` legitimately and
`VertexFragmentToHlsl` is one letter away from `VertexFragmentToMsl` across the same grant. What both buy is
that the SPIRV-Cross migration stays a change to one half of one file.

```
KhaozEngine.Gpu.D3D11 -> Vortice.Direct3D11, Vortice.D3DCompiler   (its subject matter)
KhaozEngine.Gpu.D3D11 -> any shader toolchain package              (never, asserted two ways)
```

`Vortice.D3DCompiler` is CALLED from exactly ONE type, `Internal/D3D11Fxc`, which compiles emitted HLSL to DXBC
and reflects a vertex module's input signature. One further type names it without calling it:
`Internal/D3D11ShaderDebug` takes its two FXC flag values from `Vortice.D3DCompiler.ShaderFlags` in `const uint`
initializers, so the compiler folds them to literals and the built assembly carries the numbers rather than the
type. Both shapes are covered by the same load-path guard, `D3D11InteropLoad.AssertNotLoaded`, which asserts the
interop is absent from the process rather than reasoning about which reference survived compilation. Everything
else in the shader path (the target profiles, the cache key, the disk cache and the holed-signature rule) names
no Direct3D type at all, and all of it is tested headlessly on macOS and Linux. One FXC call site is also what lets
`KhaozEngineD3D11.ValidateShaderPair` be a genuine check rather than a second implementation: it compiles under
the same profile, the same flags and the same pinned cross-compile options as the shipped path, so it cannot
drift into validating a shader nobody ships.

Two ways, because one of them alone would not bind. `ArchitectureTests.ThirdPartyHomes` reads the project
files and maps the five shader-toolchain package ids to `KhaozEngine.Gpu` alone, which catches the deliberate
edit, and `ArchitectureTests.NoTwoShaderToolchains` rejects a `Veldrid` package id anywhere in the tree, which
is the one-toolchain rule stated as the only id it can currently name. Neither can
catch the subtler failure, because a toolchain assembly is in a backend's transitive closure through
`KhaozEngine.Gpu` whatever the project file says, so an INTERNAL helper signature mentioning a toolchain type
would compile, would put that assembly's reference in the backend's IL, and would be invisible to every
public-surface scan there is.
`GpuPublicApiTests.NativeGpuBackend_ReferencesNoVeldridAssembly`
reflects over the built assembly's references and closed exactly that gap while Veldrid was the toolchain. It
can only pass now, and it is kept because deleting it would delete the record of WHY the three natives are
shaped as they are, which is risk R7 of
[design/VELDRID-REMOVAL-DESIGN-2026-08-22.md](design/VELDRID-REMOVAL-DESIGN-2026-08-22.md) and the reason that
reasoning is written down HERE rather than only in a test name. The rule it enforced is why the toolchain
helper's whole contract is expressed in engine mirrors (`CrossCompiledPair` / `ShaderReflection` over
`GpuVertexElement` and `GpuResourceLayoutDescription`) rather than in the toolchain's own types: a backend that
could name a toolchain type would have no reason to accept a mirror, the mirrors would rot, and the next
toolchain swap would stop being a change to one half of one file. Both are theories over all three native
backend packages.

The same `InternalsVisibleTo` carries the other internal the backend needs, `IGpuDeviceLifecycle`: a natively
created device implements it to get the disposal latch the deleted Veldrid wrapper introduced in 2025, so a
resource wrapper disposed after the device no-ops instead of calling into freed driver objects.

**THE RUNTIME TOOLCHAIN IS LEAVING, and P2 is what makes that a contained change.** Engine programs move to Slang
compiled at build time ([SHADERS.md](SHADERS.md)), one family at a time. Bundled programs reach the backend
through `CreateShaders(GpuShaderProgram)` or `CreateComputeShader(GpuComputeProgram)`. Vulkan loads bundled
SPIR-V, Metal compiles bundled MSL and Direct3D 11 hands bundled HLSL to FXC. The backends read the
bundle's binding table and use its validated workgroup dimensions for compute. Both Vulkan providers
and the managed Metal and Direct3D 11 providers apply the bundle's
[precise compute policy](SHADERS.md#precise-compute-math) at native compilation.
The remaining GLSL programs use the runtime toolchain above, including `HlslRegisterRemap` and
`MslIndexRemap`. When the last family moves, `Silk.NET.Shaderc` and
`Silk.NET.SPIRV.Cross` leave `KhaozEngine.Gpu` and no backend changes, because none of them ever referenced
the toolchain. The build-time
compiler is not a package edge at all: it is slangc behind the
[build-only tool edge](#shader-build-tool-a-build-only-edge).

### The shared-internal seam: four types all three backends now sit on

The shader toolchain above was the FIRST thing the backends shared. It is not the only thing any more.
[#531](https://github.com/APKiwiOrg/KhaozEngine/issues/531) re-assessed every candidate once a third backend
existed and moved two of them into `KhaozEngine.Gpu/Internal/`, on the same `InternalsVisibleTo` grants, so the
edge shape is unchanged and only its contents grew. That ruling and its three written refusals are the row 18
addendum to section 2.8 of
[design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md](design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md).

- **`Internal/DeviceLiveness`**, holding `IDeviceLiveness`, `DeviceLiveness` and `LiveDevice`. The volatile
  once-flipped token every resource wrapper reads before releasing anything. It absorbed a FOURTH copy that
  already lived in this namespace for the Veldrid wrappers, so the seam has one liveness type rather than four.
  WHERE in teardown each backend flips it still differs and lives in the caller, and the Metal backend's second
  use of the token as device IDENTITY (Apple silicon reports one `MTLDevice` per process, so a handle comparison
  decides nothing) works on the shared interface exactly as it did on the per-backend class.
- **`Internal/WaitTotals`**, **`Internal/WaitAccumulator`** and **`Internal/RingPatchStats`**: the counter
  CARRIERS behind `GpuDeviceCounters`. A count-and-duration snapshot with its volatile per-field `Sample`, the
  nine-line accumulator behind it, and the off-timeline deferral counters.

**What did NOT move is the counting, and that is the load-bearing half of the ruling.** The accumulation sites
stayed per backend because every one of them differs for an argued reason: a Direct3D 11 present has no acquire
to wait on, a `VkCommandPool` cannot be reset while its buffers are in flight where an `MTLCommandBuffer` is
single-use, and `nextDrawable` has no zero-timeout form to probe with where `vkAcquireNextImageKHR` does.
`DrainCount` is a shipped seam channel, so a shared drain would have to pick one counting rule and would change a
number in the field on two backends.

`KhaozEngine.TestSupport.Gpu` gets its own `InternalsVisibleTo` for one reason only: the three shared uniform-ring
adapters build their backend's ring, which takes a `WaitAccumulator`, and read the stall count off a `WaitTotals`.
It reaches nothing else internal to `KhaozEngine.Gpu`.

## Three flavours of the same idea

The pattern is applied at the granularity the dependency warrants:

1. **Separate backend package** (the strongest split): GPU, physics, netcode transport, persistence,
   the commerce wallet. The third-party reference lives in its own package. Physics, worldstore and commerce
   SQL are genuinely opt-in (excluded from umbrellas). The three native GPU backends are NOT, and that is the
   `18.0.0` change: they were opt-in while `KhaozEngine.Gpu` still built a Veldrid device of its own, and
   deleting it made them the only implementations there are, so the `Game2D` and `Game3D` umbrellas carry all
   three. The LiteNetLib transport backend is bundled into the `Server` umbrella for the same shape of reason,
   because a server needs a real transport out of the box. The split still buys what it always did: the D3D11
   interop is not in a Linux server head's graph, because the `Foundation` and `Server` umbrellas carry no
   `Gpu` at all.
2. **Seam + providers + null, one package** (audio): the contract, native and OpenAL adapters, and a no-op
   `Null*` backend live together. The null backend keeps audio headless-testable and lets a server run with
   no device, while still being one `add` for a game that wants sound.
3. **Containment** (windowing/input, glTF load, image + font decode, content validation): a single class or loader owns the raw dependency and hands
   the rest of the engine an immutable snapshot or an engine-native type. There is no second backend planned,
   but the dependency is still corralled to one place so it cannot leak across the codebase. The input rule
   ("only `AppWindow` touches Silk.NET/GLFW input statics") is enforced as a hard rule in
   [USING-KHAOZENGINE.md](USING-KHAOZENGINE.md) and `../AGENTS.md`. Since 14.25.0 the containment is split in
   two: `AppWindow` owns the Silk/GLFW binding and the platform reads, and `InputAccumulator` owns the pure
   raw-event to `InputState` state machine with those reads passed in as arguments. The rule is unchanged
   (`AppWindow` is still the sole toucher), but the half that has no platform dependency is now on the testable
   side of the line, which is what the rule was always for. Two bugs, focus-loss release semantics and
   first-frame cursor priming, had no headless test purely because that half sat inside the GLFW-bound class.

## GPU seam gate: every engine recording opens through `GpuRecording` (17.36.0)

A new kind of seam member, and the first one that is a GATE rather than a contract: `GpuRecording` is where the
portable one-open-recording-per-device rule on `IGpuCommandList.Begin` stopped being a paragraph and started
being a refusal. `GpuRecording.Open(device, list, owner)` begins the list and claims the device, the returned
`GpuRecordingScope` ends it and releases the claim, and a second `Open` on a device that already has one throws
`GpuNestedRecordingException` naming both sides. Every command list the engine opens goes through it: the
windowed frame loop, both snapshot hosts, the preview, the offscreen 2D captures, the ocean's priming pass, the
retire barrier, the mip generates and every readback.

**Why the gate is at the seam and not in a backend.** The backends genuinely disagree about a second concurrent
recording, and each disagreement is structural for that backend rather than an oversight: the three
engine-owned native backends each tolerate N recordings for three different reasons, and the Veldrid legs the
gate was written against disagreed three more ways (the Direct3D11 one refused it, and the Metal and Vulkan
ones silently produced half a frame). A seam whose behaviour changes when a
failed device creation falls back to another backend is not a seam, so the rule is enforced above all of them,
where it reads the same everywhere and is provable with no GPU at all. That makes it the first place in this
document where the seam constrains its own callers rather than only its implementers.

**What it does not reach**, stated because it bounds the guarantee. A consumer that calls
`IGpuCommandList.Begin` directly on a list of its own is invisible to the register and gets whatever its backend
does. That still covers the case that matters, because the OUTER list in a nested pair is almost always the
engine's own frame list, and the outer one is whose bindings the inner recording destroys.

**No cross-device coupling, by construction.** The register is keyed by device instance in a
`ConditionalWeakTable`, so a disposed device takes its entry with it, and each entry carries its own lock. No
lock at all is held while a backend is inside `Begin`, which matters because Begin BLOCKS by design on the
native Metal and Vulkan backends while their rings wait for the GPU. A process-wide gate around it would have
turned one device's backpressure into every other device's stall, which is exactly what the first cut did.

**The gate outlived the backend it was written against, and so did the phase that lets callers honour it
(18.0.0, [#690](https://github.com/APKiwiOrg/KhaozEngine/issues/690)).** Three things were built for the Veldrid
Direct3D11 leg and planned for retirement with it: that fork's own second-recorder guardrail, the seven-site
list of engine calls that opened a list of their own, and the windowed loop's pre-record phase
(`AppWindow.Run(onFrame, onPrepare)` / `GameApp.OnPrepareWorld` / `Scene3D.PrepareFrame`). Only the first was
that leg's, and it went with the vendored fork. The other two stayed, for reasons that are this SEAM's rather
than any backend's, and the distinction is the whole point of writing a seam contract down:

- **The rule is not any one backend's.** The gate refuses a nested `Begin` on every backend, including the
  three that tolerate concurrent recording natively, and it went on refusing after the only backend that
  punished a nested `Begin` was deleted. A rule that binds only where a backend punishes you is a backend
  property with a rule's name on it.
- **The pre-record phase is where work needing its own list legally goes.** The shipped FFT ocean retains its
  separate submissions and explicit waits, so it must prepare before the frame's recording begins. The seam now
  orders dependent storage-buffer dispatches inside one list without a barrier call or intermediate wait.
  That contract does not make nested recording legal or change the ocean's submission pattern. Deleting the
  pre-record phase would still leave that consumer with no legal place to open its lists on a windowed frame.
- **The residual is a refusal and nothing else.** A host driving a `Render3DSurface` off a raw
  `AppWindow.Run(onFrame)` without passing `onPrepare` still nests, and gets `GpuNestedRecordingException`
  naming the fix. Under the fork that same case had a second, backend-specific exception under it. Nothing
  replaced that layer, because the register refuses before a list is begun and reads the same everywhere.

What DID retire is the urgency: the seven sites are no longer a hazard inventory waiting on a per-site design
decision, and the tests that drive them are kept as a cheap device-free regression net rather than as
outstanding work. `OpenListTrackingGpuDevice` is kept on the same footing. It is a device-free `IGpuDevice` over
`FakeGpuDevice` whose command lists share one open counter, so it answers the seam's question (did anything open
a second list while one was recording) on any machine, with no GPU and no CI leg. It was built as the headless
stand-in for a real device fault, since the Direct3D 11 backend the engine shipped until 18.0.0 made a command
list the device's immediate context in one of its modes, so a nested `Begin` silently invalidated the outer
list's bindings and faulted several draws later. The three natives all pass it trivially, which is why it costs
nothing and not a reason to delete it: a pass on either is evidence that nothing nested, never evidence about a
backend.

**What the gate COSTS, recorded as a chosen narrowing**
([#613](https://github.com/APKiwiOrg/KhaozEngine/issues/613)). All three native backends advertise N concurrent
recordings as an argued property of their design, each in its own README: the Direct3D 11 deferred driver
because two recorders are two arrays and neither touches device state, Vulkan because per-list command pools
plus list-local layout tracking mean nothing shared is read or written while recording, and Metal because each
list captures its own uniform segment at its own `Begin`. Those paragraphs are accurate and stay. What is new
since `17.36.0` is that engine code cannot reach the capability at all, where before there was only a rule
saying not to. That is the gate doing its job, and it is recorded because the alternative is somebody
rediscovering it as an obstruction the day they want a streaming upload thread or a parallel pass builder.

The answer that day is not to delete the register. It is an opt-in that keeps the refusal for everything else:
a per-device concurrency budget, or an explicit escape naming the backend the caller has checked and the list
they own. Not a global switch, because a failed device creation still swaps the backend under code that cannot
see it, so a process-wide relaxation would hand the permissive shape to whatever the fallback landed on.
[#463](https://github.com/APKiwiOrg/KhaozEngine/issues/463), which asks to SHIP multi-threaded recording on the
native Direct3D 11 backend, is one backend's supportability work and a separate question: whichever of the two
lands first, the other is still a gate it has to pass.

## GPU seam member: deferred retirement leaves Render3D (`GpuRetireQueue`, 17.37.0)

`GpuRetireQueue` is a new PUBLIC type on `KhaozEngine.Gpu` (with `GpuRetireBarrier` internal beside it), moved
wholesale out of `KhaozEngine.Render3D/Internal` where it was called `RetiredResourcePool`. It adds no reference
in either direction: the type only ever named `IGpuDevice`, `IGpuFence`, `IGpuCommandList` and `IDisposable`, so
it was already sitting one package too high, and `Render3D` reaches it now the same way it reaches every other
seam type. The move is what [#80](https://github.com/APKiwiOrg/KhaozEngine/issues/80) asked for: the safe
retire-instead-of-dispose idiom was hand-rolled per renderer, and a renderer that never copied it (Distortion,
Water) simply had the use-after-free instead.

**It is deliberately NOT a member of `IGpuDevice`.** `Retire(IDisposable)` on the interface was the shape #80
proposed, and it fails on two counts: a device has no frame boundary, which is the only point at which freeing is
provably safe, and adding an interface member breaks every backend implementation plus every test fake, which
is a major-version change to fix a hitch. A seam-owned type that any renderer instantiates gets the same
by-construction safety with an additive surface.

**The recording gate above is what shapes its two factories, and this is the interesting part.** `Create` mints
its fence by opening a command list of its own, so it can only be advanced where nothing is recording on the
device. `Scene3D.Begin` is in the frame's prepare phase and qualifies. `SpriteBatch.NewFrame` is in the RECORD
phase on every host it has (`GameApp` calls it inside the frame's list, and both offscreen 2D captures call it
inside their own `GpuRecording.Open` scope), so a fenced queue there would be refused by the gate on every frame
that retired anything. `CreateFrameCounted` is that caller's answer: no fence, no drain on the frame path, and
the frame count carries the whole argument. Two renderers on one seam type, taking different paths through it for
a reason that is a property of WHERE they sit in the frame, not of what they render.

**And the gate reaches the teardown path too, which is the edge that is easy to miss.** `FlushAll` is public and
drains, so it is reachable from inside a recording exactly as a fenced `BeginFrame` is, with a worse failure: a
drain waits out SUBMITTED work, an open list has not been submitted, so the disposals behind that drain are a
use-after-free the drain appears to justify. It reads the same register (`GpuRecording.OpenOwner`) and refuses with
`GpuDrainDuringRecordingException`, which is why the queue holds its `IGpuDevice` at all rather than only the drain
delegate it used to take.

`KhaozEngine.Gpu` grants `InternalsVisibleTo` to `KhaozEngine.Render3D` for the unpublished retirement queue's
constructor rollback. The queue uses its ordinary release loop after the construction scope attempts its drain.

**The seam owns the BOUND as well as the mechanism (17.38.0,
[#425](https://github.com/APKiwiOrg/KhaozEngine/issues/425)).** Fence-polled ripeness means a batch lives until the
GPU reaches it, and nothing in the original shape said how many could pile up first, so the queue inherited its
ceiling from whatever happened to throttle the caller. That is the difference between a designed bound and an
emergent one, and it is why `MaxSealedBatches` (a `Create` parameter, default 8) sits on the queue rather than
being left to the backend's ring backpressure to imply: past it the queue drains once and frees the whole holding,
so the bound holds identically on a backend with no ring at all and on an offscreen loop that never
presents. `ValveDrains` and the now-public `SealedBatchCount` are the two members that let a caller see it working.
The frame-counted factory needed none of this, since a frame count is already a bound.

**And the bound is sized against the backend rather than fixed
([#661](https://github.com/APKiwiOrg/KhaozEngine/issues/661)).** A designed bound still has to be the right size,
and 8 is right for the pipeline depth the three backends ship at. A consumer who raises
`KE_*_FRAMES_IN_FLIGHT` lets the CPU get further ahead, so the same 8 starts firing the valve on a loop that was
never behind, and the docs told that consumer to raise `MaxSealedBatches` with it through a parameter no public
route into a scene reached. `GpuRetireQueue.SealedBatchCapFor(device)` reads the running backend's own knob and
returns one more sealed batch per extra frame of depth, never below 8, and `Scene3D` passes it. That puts the
seam in the position of restating three env-var names it cannot reference, which is asserted rather than assumed:
`GpuRetireQueueSealedBatchCapTests` compares the reader's name and bounds against each backend package's own
constants.

## GPU-backend invariant: ONE uniform buffer per pipeline (RETIRED by #604, kept here as history)

**THE RULE IS GONE, AND NOTHING REPLACED IT.** For most of this engine's life every new render path was
required to read exactly ONE uniform buffer, at set 0 binding 0, folding everything any stage needed (the
vertex's ViewProj, bone palette and per-instance transforms AND the fragment's frame, lighting and shadow
uniforms) into that single block and keeping per-mesh textures at set 1 and up. That rule was lifted by
[#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604). A shader may spread its uniform
buffers across bindings and sets as its own structure wants. The emission and the binding table both walk the
reflected layout, so there is nothing left for a pipeline-wide count to get wrong. The section is kept because
several shipped pipelines still carry SHAPES the rule produced (a buffer both stages read placed first, for
instance), and reading them as a current requirement is the mistake this record exists to prevent.

**WHY IT EXISTED: THE VELDRID INCUMBENT'S BUFFER NUMBERING, measured 2026-08-11, and never a property of
Metal.** Veldrid's `MTLResourceLayout` numbered a buffer by counting every buffer element declared in the
preceding sets, and SPIRV-Cross numbered only the arguments the stage it was emitting actually REFERENCED. So a
pipeline mis-bound when a stage referenced fewer buffers than the declared layout array put before them: a
fragment function that read set 1 alone was emitted at `buffer(0)` while Veldrid wrote it at `buffer(1)`, and
the function read a slot nothing wrote. All zero, silently, with no validation error, surfacing as garbage
geometry or unlit/black shading rather than as a failure. It held offscreen as well as windowed. That backend
was deleted in `18.0.0` ([#687](https://github.com/APKiwiOrg/KhaozEngine/issues/687)), so the defect no longer
exists anywhere in the engine.

**TWO SYMPTOMS CAME OUT OF THAT ONE DISAGREEMENT, so a historical report matches on the mechanism rather than
on what someone saw.** Which one you got depended on whether the earlier buffer was bound to the READING stage
at the index the function ended up reading. Where nothing was bound there, the read was all zero, which is the
shape measured above. Where the earlier buffer WAS bound to that stage, the index held real bytes and the
function read ANOTHER buffer's contents instead of nothing, which is the splat terrain's recorded signature.
Same off-by-one either way.

**The narrower statement matters, because the broad one was false.** This section used to say that any pipeline
reading more than one uniform buffer mis-binds, full stop. Measured on an Apple M2 Max, two shapes that the
broad rule bound CORRECTLY on the incumbent: a vertex stage reading two uniform buffers at sets 0 and 1, and a
pipeline whose set-0 buffer is read by both stages with a fragment-only second buffer at set 1. The shape that
failed is the one the shipped record failed in, each stage referencing exactly one of the two buffers. TEXTURES
and samplers in a second set mapped fine in the shapes measured. Read that as a result about those shapes
rather than as a property of the texture index space: the count ran PER index space, so the identical per-stage
condition predicted a texture index disagreeing the same way on that retired backend. Its incident record
contains two texture-space mis-binds: a model pass reading the normal texture through the albedo sampler
and a crease term reading depth data. These historical failures do not impose sampling order on the native
backend.

**The engine's own native Metal backend (`GpuBackendKind.MetalNative`) never had the defect**, and since
`18.0.0` it cannot: it AUTHORS the index (`Internal/MslIndexRemap`, row 10, #693) rather than reading one back
out of the emission, so the writer's number and the reader's number are the same number by construction instead
of by agreement. The constructed counter-example above, a fragment reading set 1 alone, is emitted at
`buffer(1)` now, which is where a declaration-order count always said it was. All three shapes read correct
bytes there. The measurement is
`../KhaozEngine.Render.Tests/Gpu/MetalTwoUniformBufferGpuTests.cs`, three pixel-readback `[GpuFact]`s plus a
device-free row pinning the two numbers against each other, and section 2.3a of
`design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md` carries the values and the reasoning.

**Conditional texture sampling is proven on native Metal.**
`../KhaozEngine.Render.Tests/Gpu/MetalConditionalTextureOrderGpuTests.cs` samples a higher binding first
inside a runtime branch, then samples a lower binding. Pixel readback checks both branch outcomes against
distinct red and green textures. The native path returns the declared textures regardless of sample order.
The sample-every-texture-in-binding-order restriction is retired. Authored-index validation remains active.

**One historical signature is NOT explained by that mechanism and was not reproduced.** The original
vertex-stage report is a bone-palette array losing everything past element 0 rather than a second buffer
reading all zero, and it was recorded under an older Veldrid and SPIRV-Cross pin. The two-uniform-buffer vertex
shape measured above does not reproduce it today. That narrows what is currently reproducible without refuting
the record. The offscreen repro is kept either way, as
`GpuSkinningReproGpuTests.FoldMatrixIntoBoneBuffer_VertexReadsOneResource_ReadsEveryBone` (variant 3), which is
the split-stage layout the incumbent mis-bound and is now the record of a defect no shipped backend has.

**WHEN IT WAS LIFTED, AND WHAT CAME OUT WITH IT.** The rule outlived the backend that needed it by one release,
because the argument for keeping it was never the backend: it was that unfolding a combined buffer MOVES the
emission on all three backends, so it is its own work with its own gates rather than a free simplification.
#604 is that work, done across three commits in one branch, and #727 is the fourth unfold, done on its own
branch afterwards for the same reason.

- **The splat terrain pass.** It bound one buffer per material, the frame block at offset 0 with the material's
  112 bytes appended, and re-uploaded the frame block into every loaded material's copy each frame. Now the
  shared frame `U` sits at set 0 binding 0, read by both stages, and `SplatParams` is a FRAGMENT-only buffer at
  set 1 binding 0. `SplatUniformBuffer` and the per-material frame re-sync are both gone with it.
- **The GPU-skinning pass.** It read one 9472-byte per-draw slot, `{ Mvp; Model; P; <frame block>; bones[128] }`,
  with a whole copy of the frame block re-packed into every visible draw's slot each frame and `Mvp` folded on
  the CPU so the vertex needed no frame block. Now the shared frame `U` is at set 0 binding 0 and the per-draw
  `VBlock` is a VERTEX-only buffer at set 0 binding 1, which is the first shipped layout in this engine with two
  uniform buffers in ONE set. The vertex reads `ViewProj` out of the frame block, so pixel-parity with the CPU
  path is by construction. (`VBlock` was `{ Model; P; bones[128] }` when #604 landed. #407 later took the palette
  out of it too, see below.)
- **The shipped validation that enforced the rule.** `MslBindingOrder.CheckPrefix`, which required each stage's
  resources to be a PREFIX of the layout's per index space, is deleted. `MslBindingOrder.CheckStage` STAYS and
  is not part of what retired: it pins the agreement between the Metal index order an emission carries and the
  binding order the layout is walked in, which is the property the authored-index scheme produces and the native
  backend's binding table depends on.

**AND THE TILE-GROUND PASS FOLLOWED, which is where the combined shape ran out.** It appended its per-material
params after the frame block in one binding-0 block, exactly as the splat pass had, and
[#727](https://github.com/APKiwiOrg/KhaozEngine/issues/727) gave it the same split: the shared frame `U` at set 0
binding 0 and a fragment-only `TileGroundParams` at set 1 binding 0, written once at load.
`TileGroundUniformBuffer` went with it, as `SplatUniformBuffer` had, and `DrawTileGroundRuns` no longer walks
every loaded ground material to re-upload the frame block.

**AND THE LAST COMBINED BUFFER WENT WITH THE SKINNED SHADOW PASS, which is the one unfold that was never about
the frame block.** That pass read `{ LightMvp; bones[128] }`, one 8448-byte slot per (cascade, caster), so a
caster's whole palette was re-uploaded once per cascade for one changed matrix, and the main pass re-packed the
same bytes a fourth time into its own slot.
[#407](https://github.com/APKiwiOrg/KhaozEngine/issues/407) split the palette into `SkinnedBonePalette`, one
`{ bones[128] }` slot per CASTER in a buffer of its own, and both skinned pipelines bind it: at set 2 in the
model pair and at set 1 in the depth one, from ONE layout object and ONE resource set. A caster's bones now go
up once a frame and every reader takes them off that upload, which took a 24-caster, 48-bone, 4-cascade frame's
skinning-uniform term from 377,856 bytes to 82,944. What is left in the two per-draw slots really is per draw:
`{ Model; P }` and `{ LightMvp }`, 256 bytes each where both were 8448. It is also the reason a set could not
simply gain a binding: `IGpuCommandList.SetGraphicsResourceSet` carries ONE dynamic offset per set bind, and the
palette is indexed per caster while `{ LightMvp }` is indexed per caster-cascade.

**NO COMBINED BUFFER IS LEFT IN THE TREE.** The sky, decal, particle and distortion passes each read one uniform
buffer, and that is now a fact about how much those passes need rather than a rule they obey. Their frame
blocks are described where they live: `../KhaozEngine.Render3D/Rendering/ParticleRenderer.cs` and
`../KhaozEngine.Render3D/Rendering/DistortionRenderer.cs` are the two worth reading, because the reason their
per-sprite values ride an instanced vertex-attribute stream instead of a second buffer is a bandwidth argument
that survives #604 untouched.

**Texture sampling order is unrestricted on native Metal.** The conditional pixel-readback proof above
retires the old rule separately from #604's uniform-buffer work. `MslBindingOrder.CheckStage` checks
that authored indices reached emission. It does not require unconditional texture samples or matching
sample/declaration order. Existing passes can retain their current sample sequence without imposing it
on new shaders.

## GPU seam contract: `DepthClipEnabled` binds on every backend, Metal included (17.39.0)

**The question this settles.** `GpuRasterizerState` took its shape from Veldrid 4.9's
`RasterizerStateDescription` in 2025 and is the seam's own now, and four of its five members map one-to-one onto
a field every backend has.
`DepthClipEnabled` is the exception: Metal has no rasterizer depth-clip enable at all. So the seam had to say
whether the flag is a CONTRACT a backend must honour by whatever means its API offers, or a hint a backend may
drop where the concept is missing. It is a contract, and the answer lives on the member's XML doc as well as
here.

**What each backend does with it.** Direct3D 11 passes it straight to `RasterizerDescription.DepthClipEnable`.
Vulkan passes its INVERSE to `depthClampEnable` (the two flags are opposites, and it needs the `depthClamp`
device feature, which `VulkanFeatureChain` enables by name). Metal expresses `false` as
`-setDepthClipMode:MTLDepthClipModeClamp` on the render encoder, which is its equivalent, available since
macOS 10.11. Clamping keeps geometry outside the depth range and rasterizes it with its depth pinned to the
limit, rather than discarding it.

**The carve-out that used to sit here is closed: a render pass with no depth attachment honours the flag on
every backend.** Metal used to emit `-setDepthClipMode:` inside the same guard as the depth-stencil state, and
that guard is the bound FRAMEBUFFER having a depth attachment, because a depth-stencil state on a depth-less
pass is a validation failure. A colour-only target therefore rasterized at the encoder default,
`MTLDepthClipModeClip`, whatever the bound pipeline asked for, and `false` could not be expressed there at all,
while Direct3D 11 and Vulkan kept the flag in rasterizer state that exists with or without a depth attachment
and honoured it. [#674](https://github.com/APKiwiOrg/KhaozEngine/issues/674) hoisted the call out of the guard:
the clip mode is encoder RASTERIZER state, it sits beside the cull mode, the winding and the fill mode, and the
API validation layer accepts it on a depth-less pass. What stays guarded is the depth PAIR,
`-setDepthStencilState:` and `-setStencilReferenceValue:`
(`../KhaozEngine.Gpu.Metal/Internal/MetalRenderApi.cs` returns early on `!block.DepthPair`).

No pixel moved. The engine's colour-only passes are the fullscreen post ones, whose vertex stage emits z = 0
exactly, and `SpriteBatch` takes its z from a 2D ortho, both inside the depth range where clipping and clamping
agree, so no golden is sensitive to the difference in either direction. The row that proves the fix is
`DepthClipModeGpuTests.DepthClipDisabled_KeepsTheHalfInFrontOfTheNearPlane_OnAColourOnlyPass`, with its clipping
control beside it, and both run on whichever device the leg holds.

That the fix could land alone is a consequence of the fork going away. Until 18.0.0 the vendored Veldrid path
gated the same three calls on the same condition, so the two Metal backends had to move together or the shared
`metal` golden family reddened by construction. There is one Metal path now.

**Why it needed writing down.** Until 17.39.0 BOTH Metal paths derived the clip mode from
`DepthStencilState.DepthTestEnabled` and read `DepthClipEnabled` nowhere at all
([#598](https://github.com/APKiwiOrg/KhaozEngine/issues/598)). `Veldrid.MTL.MTLPipeline` did it first and
`KhaozEngine.Gpu.Metal` reproduced it deliberately, because the committed `metal` goldens of the day were baked
through that answer. The derivation agrees with the flag wherever the two happen to agree, and
four shipped Render3D pipelines are exactly where they do not: sky, starfield, ground decal and particles all
run the depth test with `depthClipEnabled: false`, so they clamped on Windows and Linux and clipped on macOS.

**The repair had to land on both Metal paths in one release, and the rule behind that outlived the pair.**
`GoldenCompare` mapped `GpuBackendKind.MetalNative` onto the `metal` family then, so the native backend was
verifying grids the other path had baked, and any behavioural change to one of them was a change to the other's
reference: a seam repair on one Metal path alone turned the guest leg red by construction. So this one shipped
as the vendored fork's `4.9.104` plus the matching native change together. Since `17.41.0` the native backend
owns `metal-native` outright and there is no second Metal path to keep in step, but the general form of the rule
still holds wherever one leg is a guest in another's family.

**Nothing rebaked, and the reason is worth keeping.** Three of the four pipelines are background passes whose
vertex stage emits `gl_Position = vec4(xy, 1.0, 1.0)`, so `z == w` exactly, and the far-plane boundary is
inclusive under clipping: clip and clamp rasterize those identically. The fourth draws projected billboards,
where the modes differ for a sprite crossing EITHER plane: clipping drops the outside fragments, clamping keeps
them and pins their depth to the limit, and at the FAR plane those clamped-to-1 fragments then pass the pass's
LessEqual test against a background depth of 1. No golden scene has a billboard crossing either plane. Both
Metal legs of the day ran the full suite green on the committed grids.

## GPU seam contract: a `CopyBuffer` offset is a multiple of four on every backend (17.40.0)

**The question this settles.** `IGpuCommandList.CopyBuffer(src, srcOffsetBytes, dst, dstOffsetBytes, sizeInBytes)`
had no stated constraint on either offset, and the four backends of the day did not agree about one. macOS
requires both offsets of `copyFromBuffer:sourceOffset:toBuffer:destinationOffset:size:` to be multiples of four,
so `KhaozEngine.Gpu.Metal` refused an unaligned offset by name from the day it shipped, while Veldrid, native
Vulkan and native Direct3D 11 all took it. The same public call therefore succeeded on three backends and threw
on the fourth ([#602](https://github.com/APKiwiOrg/KhaozEngine/issues/602)). The seam now carries the strictest
backend's requirement as its own contract, and every backend refuses identically.

**Where the rule lives.** `KhaozEngine.Gpu/Internal/GpuCopyAlignment.cs`, internal, reached by the three native
backend packages across the `InternalsVisibleTo` seam they already sit on. The Veldrid wrapper inside
`KhaozEngine.Gpu` reached it too until `18.0.0` deleted it. One helper means one refusal: `GpuCopyAlignmentException` derives from
`ArgumentOutOfRangeException` and carries `GpuCopyAlignmentRefusal.UnalignedOffset`. Its `ParamName` is the
seam's own `srcOffsetBytes` or `dstOffsetBytes`, `ActualValue` is the offset, and `Side`, `Context` and
`AlignmentBytes` identify the refused copy, whichever backend answered. `MetalCopyAlignment` keeps its name and its SIZE half, which is
Metal's alone (only Metal needs the size aligned, and it pads the size up rather than refusing it), and forwards
its offset half here.

**Why the seam tightened instead of Metal loosening.** The other direction existed: the incumbent routed an
unaligned copy through an embedded compute shader and a dedicated compute pipeline, and native Metal could have
reproduced that. It was declined for the same reason section 9.3 declined it originally, and rounding at the
helper was declined for a stronger one. An offset selects WHICH bytes come back, so rounding one UP hands the
caller a different slice than they asked for, and rounding it DOWN turns the copy into a read of a wider window
that can run off the end of the source. A refusal is the only answer that is wrong in no case. An unaligned
start is still legal to READ, just not to copy from, so a caller who genuinely needs one maps the buffer.

**What it cost in this repository: nothing, and that is measured rather than assumed.** All five in-repo
`GpuReadback.ReadBuffer<T>` callers leave `srcOffsetBytes` at its default of 0, and
`MetalCopyBufferCallSiteTests` sweeps every `CopyBuffer` call site in shipped source mechanically and finds no
unaligned offset anywhere. It was a behaviour change for a CONSUMER that passed one on any of the three
backends where the call used to be taken.

**Why it landed before the Veldrid removal rather than after.** Deleting that backend would have narrowed the
divergence from three-versus-one to two-versus-one and resolved nothing. Taking it while the backend was still
there is what makes a green suite evidence that nothing ever leaned on the tolerant behaviour, because it
enforced the new rule too and every golden of the day passed through it
(`docs/design/VELDRID-REMOVAL-DESIGN-2026-08-22.md` section 6, row 1 of section 7).

**Where it is pinned.** `KhaozEngine.Render.Tests/Gpu/CopyBufferOffsetContractTests.cs` drives every
implementation side by side with no device, which is the only place the agreement itself can be asserted, and
`CopyBufferOffsetGpuTests.cs` runs the same contract on whatever device the host resolves, so the three-leg
matrix checks it on three real drivers rather than on three fakes.

## Adding a new backend

To swap or add a backend for a seam that already has the separate-package split:

1. New project `KhaozEngine.<Area>.<Backend>` referencing the seam project and the third-party package.
2. Implement the seam interface (`IPhysicsWorld`, `INetTransport`, `IWorldStore`, ...). Keep it the **only**
   assembly that references the library.
3. Leave it out of the umbrella metapackages (`Foundation`/`Game2D`/`Game3D`/`Server`) unless it is
   non-optional, so it stays opt-in like `Physics.Bepu` / `WorldStore.Sqlite`. A GPU backend is the exception
   since `18.0.0`: `KhaozEngine.Gpu` builds no device of its own, so `Game2D` and `Game3D` carry all three
   native backends and `ArchitectureTests.NativeGpuBackends_AreCarriedByEveryUmbrellaThatCarriesGpu` asserts
   it.
4. Headless test against the contract; for backends with a real device, gate device tests as the existing
   ones are.
5. Run the full doc sweep (this table, the package catalog in `PACKAGES.md` and `../AGENTS.md`) so the
   new package is listed everywhere it should be.

## Where to look in the code

| Seam | Contract | Backend |
|---|---|---|
| GPU | `../KhaozEngine.Gpu/GpuDeviceContext.cs`, `GpuInterfaces.cs`, `GpuBackendSelector.cs`, `GpuBackendProviders.cs` | `../KhaozEngine.Gpu.Metal/`, `../KhaozEngine.Gpu.D3D11/`, `../KhaozEngine.Gpu.Vulkan/`, registered through `../KhaozEngine.Windowing/GpuBackends.cs` |
| Physics | `../KhaozEngine.Physics/IPhysicsWorld.cs` | `../KhaozEngine.Physics.Bepu/BepuPhysicsWorld.cs`, `../KhaozEngine.Physics.Jolt/JoltPhysicsWorld.cs` |
| Netcode | `../KhaozEngine.Netcode/` (`INetTransport`, `LoopbackTransport`) | `../KhaozEngine.Netcode.LiteNetLib/` |
| Connect-time gate | `../KhaozEngine.Netcode/IConnectionAuthenticator.cs`, `HandshakeToken.cs` | `../KhaozEngine.Netcode/ConnectionGate.cs` (the three decorators + `Wrap` / `BuildToken`), forwarded from `../KhaozEngine.NetWorld/ProtocolHandshake.cs` and `VersionCheckingAuthenticator.cs` |
| Persistence | `../KhaozEngine.WorldStore/IWorldStore.cs`, `InMemoryWorldStore.cs` | `../KhaozEngine.WorldStore.Sqlite/`, `../KhaozEngine.WorldStore.SqlServer/` |
| Commerce wallet | `../KhaozEngine.Commerce/IWalletStore.cs`, `IGrantScheduleStore.cs`, `Entitlements.cs` (`IEntitlementValidator`), `InMemoryWalletStore.cs` | `../KhaozEngine.Commerce.Sqlite/SqliteWalletStore.cs`, `../KhaozEngine.Commerce.SqlServer/SqlServerWalletStore.cs`, `../KhaozEngine.Sqlite/SqliteStoreConnection.cs` |
| Account registry | `../KhaozEngine.Accounts/IAccountStore.cs`, `AccountRecord.cs`, `AccountSignIn.cs`, `AccountStoreRules.cs` | `../KhaozEngine.Accounts/InMemoryAccountStore.cs`, `AccountBanStore.cs`, `../KhaozEngine.Accounts.Sqlite/SqliteAccountStore.cs`, `../KhaozEngine.Accounts.SqlServer/SqlServerAccountStore.cs`, conformance in `../KhaozEngine.Accounts.Tests/AccountStoreConformance*.cs` |
| Persistence enumeration | `../KhaozEngine.WorldStore/IEnumerableWorldStore.cs` | `InMemoryWorldStore.cs`, `SqliteWorldStore.cs`, `SqlServerWorldStore.cs` |
| Player persistence core | `../KhaozEngine.WorldStore/IPersistenceHost.cs`, `PersistenceBinding.cs`, `PersistenceCoreConfig.cs`, `PositionHintCache.cs` | `StatePersistence.cs` (+ `.Load.cs` / `.Save.cs`), bound by `../KhaozEngine.NetWorld/WorldPersistence.cs` and `../KhaozEngine.TileWorld.Netcode/TileWorldPersistence.cs` |
| Tile-world movement | `../KhaozEngine.TileWorld.Netcode/TileMoveState.cs`, `TileRoute.cs`, `TileCommand.cs`, `TileStepTicks.cs`, `TileMoveOptions.cs`, `TileActorTraversalProfile.cs`, `ITileTargets.cs`, `ITileGroundHeight.cs`, `TileProtocol*.cs`, `TileServerReason.cs`, `TileCells.cs` | `TileMoveSimulator.cs`, `TileReach.cs`, `TileActionQueue.cs`, `TileMovementSystem.cs`, `TileActorTraversalRegistry.cs`, `TileDocumentTargets.cs`, `TileDocumentGroundHeight.cs`, `TileWorldServer*.cs`, `TileWorldClient*.cs`, `TilePresenter.cs`, `TileDrawPriority.cs`, `TileDrawPriority.Footprints.cs`, `TileWorldPersistence.cs`, `TilePlayerRecord.cs`, plus `../KhaozEngine.TileWorld/TileCollisionBaker.cs` for alternate ground topology baking |
| Tile world physics | `../KhaozEngine.TileWorld.Physics/TileWorldColliders.cs`, `TileColliderRegistration.cs`, `TileColliderOptions.cs`, registered through `../KhaozEngine.Physics/IPhysicsWorld.cs` | any `IPhysicsWorld`, `../KhaozEngine.Physics.Bepu/BepuPhysicsWorld.cs` in its tests |
| Map document physics | `../KhaozEngine.MapDoc.Physics/MapAssetShapes.cs`, reading `../KhaozEngine.Physics/PropCollisionFormat.cs` resources from `../KhaozEngine.MapDoc/Assets/MapAssetClosure.cs` | any `IPhysicsWorld`, `../KhaozEngine.Physics.Bepu/BepuPhysicsWorld.cs` in its tests |
| Server ban list | `../KhaozEngine.Netcode/IBanStore.cs`, `InMemoryBanStore.cs` (forwarded from `../KhaozEngine.NetWorld/TypeForwards.cs`) | `../KhaozEngine.NetWorld/WorldStoreBanStore.cs`, `../KhaozEngine.Accounts/AccountBanStore.cs` |
| Admin HTTP endpoint | `../KhaozEngine.Netcode/IAdminControllable.cs` (seam, forwarded from `../KhaozEngine.NetWorld/TypeForwards.cs`) | `../KhaozEngine.Server.Admin/` (Kestrel, ASP.NET Core), over `ServerAdmin` and any head: `WorldServer`, `ShardedWorldServer`, `../KhaozEngine.TileWorld.Netcode/TileWorldServer.Admin.cs` |
| Audio | `../KhaozEngine.Audio/IMusicBackend.cs`, `ISfxBackend.cs`, `ISfxLoopBackend.cs`, `SfxLoop.cs`, `SfxLoopPool.cs`, `Null*Backend.cs` | `../KhaozEngine.Audio/OpenAl*Backend.cs` and the native adapters through the audio ABI |
| Server-status fetch | `../KhaozEngine.ServerStatus/IServerStatusSource.cs`, `ServerStatusReport.cs`, `ServerStatusClient.cs`, `ServerStatusEvaluator.cs` | `../KhaozEngine.ServerStatus/HttpServerStatusSource.cs` (contains `HttpClient`) |
| Server heartbeat | `../KhaozEngine.ServerStatus/ServerHeartbeat.cs` (`IServerHeartbeatSink`, `Null`/`InMemory` sinks), `ServerHeartbeatService.cs` | game-side SQL upsert (not in the engine) |
| Bug report delivery | `../KhaozEngine.BugReports/Sinks/IBugReportSink.cs`, `BugReportSubmission.cs`, `BugReportSubmitter.cs`, `BugReportOfflineQueue.cs` | `../KhaozEngine.BugReports/Sinks/HttpRelaySink.cs` (contains `HttpClient`), `LocalFolderSink.cs` |
| Social / presence | `../KhaozEngine.Social/ISocialProvider.cs`, `NullSocialProvider.cs`, `SocialPresenceController.cs` | `../KhaozEngine.Social.Discord/DiscordSocialProvider.cs` (+ `Internal/DiscordIpcClient.cs`, `NamedPipeDiscordTransport.cs`) |
| Player identity | `../KhaozEngine.Identity/IIdentityProvider.cs`, `IIdentityValidator.cs`, `IdentityValidation.cs`, `ITokenCache.cs`, `IBrowserLauncher.cs`, `ILoopbackListener.cs`, `SystemBrowserLauncher.cs`, `HttpLoopbackListener.cs`, `IdentitySession.cs`, `SessionToken.cs`, `FileTokenCache.cs`, `SignInException.cs`, `SignInRefusal.cs`, `SignInEndpointRole.cs`, `AuthExchangeProtocol.cs` | `../KhaozEngine.Identity.Oidc/OidcClientProvider.cs`, `OidcTokenValidator.cs`, `SystemBrowserLauncher.cs`, `HttpLoopbackListener.cs`, and `../KhaozEngine.Identity.Discord/DiscordClientProvider.cs`, `DiscordTokenValidator.cs` |
| Sign-in exchange | `../KhaozEngine.Identity.Exchange/IAuthExchangePolicy.cs`, `AuthExchangeOptions.cs`, `AuthExchangeOutcome.cs`, `AuthExchangeResult.cs` | `../KhaozEngine.Identity.Exchange/AuthExchange.cs`, `AuthAdmission.cs`, and the HTTP handler `../KhaozEngine.Identity.Exchange.AspNetCore/AuthExchangeEndpoints.cs`, `AuthExchangeHandler.cs`, `AuthExchangeHosting.cs`, `TrustedProxyNetworks.cs`, `AuthExchangeClientKey.cs` (ASP.NET Core) |
| Windowing/input | `../KhaozEngine.Windowing/AppWindow.cs` reads platform input and `InputAccumulator.cs` publishes snapshots | Silk.NET/GLFW or opt-in SDL3 through the native platform ABI |
| glTF load | `../KhaozEngine.Render3D/Models/GltfLoader.cs` (contains SharpGLTF) | (containment) |
| Visual image decode | `../KhaozEngine.Render2D/ImageRgba.cs`, `RuntimeImageCodec.cs` | StbImageSharp in the selector and native stb_image in `../native/src/image/` through `NativeVisualImageCodec.cs` |
| Font rasterization | `../KhaozEngine.Render2D/SpriteFont.cs` (contains StbTrueTypeSharp) | (containment) |
| Content validation | `../KhaozEngine.Content/JsonSchemaValidator.cs` (contains JsonSchema.Net) | (containment) |
| MCP server protocol | `../KhaozEngine.MapEdit.Tool/Program.cs`, `../KhaozEngine.TileEdit.Tool/Program.cs` (dev tools, the only referencers) | (containment) |

### Transport HUD and positional audio seams

`Gui` references `Netcode` for `NetTransportStats`, alongside its existing `Diagnostics` snapshot support.
`DiagnosticsHud.SetTransportStatsSource` and `DiagnosticsOverlay.NetworkSection(NetTransportStats)` expose
link health without a `WorldClient`. The transport and replication HUD providers replace one another.
The edge is acyclic because `Netcode` depends on `Netcode.Abstractions` and has no Gui dependency.

`ISfxBackend.Play` gains an attenuation-aware overload taking `SfxAttenuation`. Its default interface body
forwards to the existing priority overload. Custom backends retain their behavior until they consume the
curve, while the OpenAL backend applies it to positional voices.

`ISfxLoopBackend` is an optional companion to `ISfxBackend`, which gains no new abstract members or
changed signatures. It provides protected-loop admission, controls, logical ownership queries and
outcome-bearing `TryUnloadSfx`. Legacy backends keep their existing one-shot and void-unload paths.
New loop calls on them return `Unsupported` without a one-shot fallback.

OpenAL and the null backend own loop admission through `SfxLoopPool`. The native backend
owns admission through its C ABI and maps admitted playback tokens into managed slots.
Both playback providers expose four protected loops apart from the sixteen one-shot voices.
`AudioSystem` keeps mixer metadata keyed by backend identity and leaves admission to the backend.
The null backend uses an inert device with the same logical lifetime rules. Custom companion backends
must preserve identity expiry, bounded capacity and honest unload outcomes.

`KhaozEngine.Audio` references `KhaozEngine.Native` for the native decoder, mixer and output follower.
The package keeps the OpenAL, NVorbis and NLayer dependencies for systems selecting OpenAL and
explicit `OpenAlMusicBackend` callers. Provider selection happens inside Audio, behind the existing
interfaces. Vendored miniaudio and Xiph types stay behind the audio ABI.


### Shared host utilities

`Simulation.Hosting.DrainController` owns the dependency-free grace countdown used by NetWorld and TileWorld.Netcode.
NetWorld references Simulation directly for the controller. The existing NetWorld facade forwards to it. `ITileCombatRules.CanAttack` is a default interface admission hook,
so existing combat rules retain their behavior. `Identity -> Platform` supplies browser launch for shared interactive
adapters, while provider-specific token HTTP and IdentityModel dependencies remain in the provider packages.
