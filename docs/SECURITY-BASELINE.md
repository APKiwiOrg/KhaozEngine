# KhaozEngine security baseline

Every game built on KhaozEngine shares this documented threat model and layered security posture.

Audience: the engine maintainer and game authors, not end users. A security reviewer should be able
to check each claim here against the code. Where a claim names a package or file, that is the place
to audit it.

This doc states the posture and the tradeoffs. It does not restate the update-channel internals
(see [UPDATER.md](UPDATER.md)) or the engine layering (see [PACKAGES.md](PACKAGES.md) and
[INDEX.md](INDEX.md)).

## Posture summary

KhaozEngine targets `net10.0` and is overwhelmingly **managed, memory-safe** code.
That memory-safety is the foundational mitigation: the bulk of the engine (rendering submission,
ECS, content, persistence, netcode logic, particles, gameplay glue) cannot be made to corrupt memory
by hostile input the way a C/C++ stack can. Whole classes of attack (stack/heap overflow, use-after-free
of game state, type confusion) do not apply to the managed surface.

The engine reaches platform APIs and bundled native code through narrow seams:

| Native lib | Reached via | What it parses / handles |
|---|---|---|
| SDL3 (static in `khaoz_native`), the stock window host | `KhaozEngine.Windowing` (`AppWindow` only) | OS window + input events, clipboard text, gamepads |
| Silk.NET + GLFW (natives bundled per-RID), the other window host | `KhaozEngine.Windowing` (`AppWindow` only) | OS window + input events, clipboard text, gamepads |
| The platform graphics driver (Metal, Vulkan) | `KhaozEngine.Gpu.Metal` / `.Vulkan`, behind `KhaozEngine.Gpu` (the only graphics-API-aware layer) | GPU command submission |
| Metal shader library compiler | `KhaozEngine.Gpu.Metal` | Native compilation of MSL stages from shader bundles |
| Silk.NET.OpenAL | `KhaozEngine.Audio` | audio device output |
| `khaoz_native`, engine-owned C++ with vendored Vulkan headers, volk, VMA and metal-cpp | `KhaozEngine.Gpu.Vulkan` and `KhaozEngine.Gpu.Metal` through `KhaozEngine.Native`, the default backends of every system | In-process device creation and graphics resource management, compiled SPIR-V and bundled MSL admission, submission and readback |
| `khaoz_native` physics domain, engine-owned C++ with statically linked Jolt | `KhaozEngine.Physics.Jolt` through `KhaozEngine.Native` | All shipped 3D physics, including collision geometry installation, rigid-body simulation and queries, and checkpoint capture and restore |

A memory-safety bug in this code can affect the game process. Consumers republish to pick up fixes
to bundled native code. The engine-owned C ABI checks descriptor sizes and versions, token kinds,
ownership and lifetimes before dispatch.

Restore only trusted Jolt snapshots whose build identity matches the running engine. Keep restore out
of untrusted network, content and save ingestion. The build and schema checks establish compatibility.
Unkeyed integrity checks detect corruption. The host establishes provenance before passing bytes to the
[checkpoint interface](../native/README.md#checkpoint-area).

### Native build and runtime trust

GitHub-hosted Product CI builds the native library from the committed `native/` subtree. Its build
recipe pins the manylinux images by digest and defines the toolchains accepted by the stage validator.
The build jobs verify SHA-256 for the exact CMake and Ninja release archives before extraction, then
verify the executables' versions. Staging also checks the versions recorded by the build.
The subtree ID includes the recipe, so changing it moves the cache key and invalidates earlier stages.
The four-RID inventory binds each runtime and its symbols to source provenance, ABI, domains, recipe
and SHA-256. Packing validates the inventory, binary architecture and expected runtime paths before
publishing the package.

Whoever has write access to this repository is trusted with its native libraries, because that person can
already change every source and script a library comes from. Pull requests from forks and outsiders are not:
GitHub gives their runs a read-only token, they cannot set a label and they cannot write a cache that `main`
reads, so they cannot fill the [native object cache](../native/README.md#object-cache-of-product-ci) or open or
close its switch.

Artifact reuse requires a matching verified stage. Pull request reuse requires a head from this
repository, the selected attempt's verified checkout and producer-logged artifact IDs and SHA-256.
The Linux GPU gate installs lavapipe and its validation layer from version-pinned packages and
verifies each SHA-256 on download and cache hits.

The C++ Vulkan backend resolves the platform Vulkan loader inside the game process. The operator who launches
the process owns `KHAOZ_NATIVE_VULKAN_LOADER` and any path it names. A loader selected through this
override runs with the process's privileges. The qualified CI gate uses the pinned driver and
validation layer under [the native package's test contract](../native/README.md#gpu-domain).

## Threat model: where untrusted bytes enter a game

Seven categories of untrusted input cross into a game. Everything else (the game's own embedded assets,
its own code) is trusted by construction.

### 1. Hostile network input (multiplayer)

Packages: `KhaozEngine.Netcode`, `KhaozEngine.Netcode.LiteNetLib`, `KhaozEngine.Netcode.Abstractions`.

Wire data arrives from untrusted peers or clients. Two shapes:

- **Client -> authoritative server.** A server running the sim consumes commands from clients it does
  not trust. The netcode primitives are built to not trust the wire: `RemoteCommandQueue<TCommand>`
  dedups retransmits, rejects negative sequence numbers and any seq at or below a slot's processed
  high-water mark (so a replayed or stale seq cannot be reprocessed or regress the acknowledged seq),
  caps the per-slot buffer and the number of distinct slots (so a flood cannot grow memory without
  bound), and returns a neutral command for an empty slot, so a malformed or replayed command stream
  degrades to "no input" rather than corrupting or unbounding the queue. The high-water mark is scoped to a
  live session: `Forget(slot)` clears it when a slot is released, so the next connection that recycles the
  slot (a new session whose seqs legitimately restart at 0) is accepted while replay protection still holds
  within each session. `UnitAxisQuantizer` is a
  fixed-range 8-bit codec: `Dequantize` clamps its input, so a decoded axis is always in `[-1, 1]`
  regardless of the byte received and a hostile byte cannot push an out-of-range magnitude into the sim.
- **Server -> predicting client.** `ClientPrediction<TState, TCommand>` reconciles against an
  authoritative basis; a client cannot be trusted to self-report its own state.

What the engine provides: transport-free primitives that bound and normalize wire values. What stays
the game's job: **authoritative validation of game semantics** (is this move legal, is this rate
plausible, is this slot allowed to act). The engine does not know the game's rules and does not enforce
them. Treat every field off the wire as attacker-controlled and validate it server-side. The netcode
layer is transport-free and makes no claim about encryption or authentication of the channel itself;
that is the transport's and the game's responsibility.

### 2. Untrusted content (config, assets, saves, meshes)

- **Config / content JSON** (`KhaozEngine.Content`): `ConfigLoader.Load<T>` reads embedded-resource
  or disk JSON; `JsonSchemaValidator` validates against JSON Schema, and `KhaozEngine.Content.Validator`
  enforces schemas at build time when `KhaozContentDataDir` is set. Content a game ships is trusted, but
  the schema path is the gate for any content a game chooses to load from a less-trusted location (user
  config, downloaded data packs). Validation is opt-in per game: the engine gives the validator; the
  game must point it at its schemas and decide what is trusted.
- **Saves / settings** (`KhaozEngine.Persistence`): `AtomicJsonWriter` (crash-safe atomic writes, flushed
  to disk before the rename) and `PersistenceQueue` (coalesced writes, numbered backup-generation
  rotation) give corruption resilience. `SaveEncoder` wraps save payloads in a versioned Base64 +
  HMAC-SHA256 envelope. Read the HMAC claim precisely: it is a **tamper-deterrent, not a security
  boundary**. The HMAC key ships in the game binary either way, so it detects casual save edits and
  corruption, but it does not defend against an attacker who has the binary (they have the key). The
  default pipeline (`GameStorage`/`FileSettingsStorage`, via `TamperPolicy.Strict`) REJECTS a save whose
  HMAC does not verify and recovers from a backup generation or a fresh default instead of loading it.
  `TamperPolicy.Lenient` is an opt-in escape hatch (typically for hand-editing saves during dev) that
  restores accept-and-log. The low-level `SaveEncoder.Decode` legacy method is still lenient on its own
  (it recovers the JSON even on an HMAC mismatch, logging a warning). See
  `KhaozEngine.Persistence/SaveEncoder.cs` and its package README for the full API and the
  strict-by-default `LoadWithOutcome` recovery ladder.
- **Save posture: saves encoded, settings plaintext.** Fleet policy is that game saves (progress,
  unlocks, campaign state) carry the `SaveEncoder` envelope in every KhaozEngine game, and settings and
  user-set config (window position, preferences) stay plaintext because they are the player's to
  hand-edit. `GameStorage` enforces the save half at compile time: both constructors take a required
  `SaveEncoding`, either `SaveEncoding.Encoded(encoder)` or the explicit `SaveEncoding.Plaintext`, and
  `GameStorageOptions` has no encoder field to leave unset. A plaintext save is therefore a visible,
  greppable decision at the construction site, never a default. The settings half is structural:
  `GameStorage.Settings` and `CreateSettingsManager` never see the encoder and write plaintext JSON under
  either posture. Audit it in `KhaozEngine.Persistence/SaveEncoding.cs` and `GameStorage.cs`.
- **Serialization** (`KhaozEngine.Serialization`): shared `System.Text.Json` defaults (tolerant-read).
  The engine does not use `BinaryFormatter` or any known-unsafe deserializer; JSON is the wire/disk format.
- **glTF meshes** (`KhaozEngine.Render3D`): `GltfLoader` passes GLB and standalone text glTF path imports
  to the native reader, which
  bounds size, nesting, table lengths, decoded bytes and visited elements. It checks rig size and
  joint indices before skinning. For path imports, managed code opens declared external resources,
  checks the opened file type and caps bytes per file and across the load. Ordinary material loading
  limits distinct encoded image ranges and decoded RGBA8 bytes to 1 GiB each per load. Strict loading
  limits the encoded ranges the same way and decodes within the image and peak allowances of its caller.
  The native image decoder refuses a JPEG with more than 256 scans, because each scan costs a pass over the
  whole picture. The default file
  resolution follows filesystem links. The internal policy receives the normalized requested path
  with links still in it. A policy for a restricted content root must resolve links before allowing
  the path it returns. When `ke-tileedit` checks clearance or measures heights for a world,
  it resolves each external buffer and image relative to its model and refuses it if the resolved
  path leaves the open session's content root. The glTF reader refuses absolute resource references.
  See [Model files (glTF)](../native/README.md#model-files-gltf).

### 3. Monetized or leaderboard-scored currency

Package: `KhaozEngine.Commerce`. Any currency that can be bought with real money, or that feeds a
leaderboard score, must be **server-authoritative through `KhaozEngine.Commerce`**: the server owns the
balance (an atomic, idempotent `IWalletStore` ledger, not a client-reported number), grants a periodic
reward (`PeriodicGrant`) off the **server clock**, never a client timestamp, and a client-held balance is
treated as a cache/display value the server can always overrule. A client that can set or spoof its own
balance can buy anything for free or top a leaderboard by lying. Identity/auth is the consumer's seam: the
wallet is keyed by a verified `AccountId` the consumer supplies (a session/token the game already
authenticated), not something `KhaozEngine.Commerce` verifies itself. Purchases are redeemed through an
`IEntitlementValidator` that turns an untrusted external proof (a store receipt, a signed webhook) into a
`VerifiedEntitlement`; the wallet never trusts a client-asserted purchase.

### 4. Player identity (sign-in)

Packages: `KhaozEngine.Identity`, `KhaozEngine.Identity.Oidc`, `KhaozEngine.Identity.Discord`, the exchange
(`KhaozEngine.Identity.Exchange` and `KhaozEngine.Identity.Exchange.AspNetCore`), the account registry
(`KhaozEngine.Accounts`, `.Sqlite`, `.SqlServer`) and `SigningSecret` and `SignedToken` in `KhaozEngine.Netcode`.

A provider credential (an OIDC id_token, a Discord access token) is untrusted client input until the auth service
verifies it. `IIdentityValidator` (`OidcTokenValidator` against the issuer's discovery document + JWKS,
`DiscordTokenValidator` against Discord's `oauth2/@me` token-introspection endpoint, checking the token's issuing
`application.id` against the consumer's own client id) is the only place a subject is established. The client-side
`IIdentityProvider` and `IdentitySession` never assert a verified identity. They only produce the credential the auth
service exchanges. Two hardening details are baked into the client flow:

- **PKCE + `state`** (`KhaozEngine.Identity.Oidc.Pkce`, mirrored in `KhaozEngine.Identity.Discord`): the
  authorization-code flow is generated with a PKCE code verifier and challenge (RFC 7636), so a stolen authorization
  code cannot be redeemed without the verifier that only the originating client holds. The `state` parameter is
  checked against the loopback redirect before the code is accepted, closing the cross-site request forgery gap in a
  bare auth-code exchange. A refused sign-in carries `SignInException.Reason` and typed identifiers, and none of
  them holds a token, an authorization code, a `state` value, a client secret, the authority URL or a response
  body. A state mismatch reports only the provider id.
- **Token-at-rest posture** (`FileTokenCache`): the on-disk cached session is obfuscated (base64 + a fixed
  in-assembly HMAC tag) and, on unix, written with owner-only file permissions (`0600`). Read this precisely, the same
  as the `SaveEncoder` claim above: it is a **casual-read/tamper deterrent, not a security boundary**. The HMAC key
  ships in the assembly, and a mismatched HMAC is tolerated on load so a tampered or foreign-written file still
  round-trips its payload. An OS keychain-backed `ITokenCache` is future hardening for a consumer that needs real
  at-rest confidentiality. Swap it in behind the same seam.

**The exchange.** `AuthExchange` (the decision) behind `MapAuthExchange` (the endpoint) verifies a provider credential
and trades it for a `SignedToken` the game server's `HmacTokenAuthenticator` verifies at the connect door.
`POST /auth/exchange` is a public, unauthenticated endpoint, so the engine owns its guarantees rather than each game
re-deriving them:

- **Key strength.** `SigningSecret.Load` and `Decode` accept only standard base64 decoding to at least
  `SigningSecret.MinimumBytes` (32) bytes, the HMAC-SHA256 output size. Unset reads as null, and set but invalid throws
  `SigningSecretException` with the variable as `SourceName` and a `SigningSecretRefusal`, never the value. `AuthExchange` refuses a shorter key at construction. Local
  development uses `SigningSecret.CreateEphemeral()`, a random key that cannot leave the process, never a source
  constant. `HmacTokenAuthenticator` checks no key length, so the game server loads its key through `SigningSecret`
  too.
- **Constant-time verification.** `SignedToken.TryVerify`, behind `HmacTokenAuthenticator`, and `SessionToken.TryVerify`
  compare MACs with `CryptographicOperations.FixedTimeEquals`. The exchange compares no secret, and no bearer secret
  guards the endpoint.
- **Per-client rate limit.** A fixed one minute window, 5 exchanges by default, with no queue. The client key is the
  IPv4 address, an IPv4-mapped IPv6 address folded to IPv4 first, or the IPv6 /64, so one host rotating through its
  address block is one client. A connection with no address shares one bucket, so a missing address fails closed. A
  refusal is a bare 429 whose `Retry-After` is the full window.
- **Global bound.** 20 exchanges at once with a 20 deep oldest-first queue, scoped to the exchange endpoint, so a
  distributed flood that stays under every per-client limit still cannot pile up provider calls and store round
  trips, and a health probe beside the endpoint is never starved.
- **Bounded provider cost.** A 10 s `ProviderTimeout` around every validator, which holds even for one that ignores
  its cancellation token or blocks synchronously (the call starts on the thread pool), so a stalled provider cannot
  park every place under the bound.
- **Enforced mount order.** `MapAuthExchange` throws at map time when `AddAuthExchangeHosting` ran but
  `UseAuthExchangeHosting` never did, because named proxies without their middleware would put every caller in one
  rate-limit bucket.
- **Body caps.** An 8 KiB endpoint cap (413), applied as endpoint metadata and again by the handler's own bounded read,
  an optional server-wide Kestrel cap, and a 4096 character credential cap checked before any provider call. The
  per-client window runs first, the body cap second and the global bound third, so a flood is refused before any JSON
  is parsed. The body is read before the global bound, so a slow upload holds a connection and never a place reserved
  for work.
- **Visible ASCII credentials.** A credential carrying any character outside visible ASCII (`!` to `~`), such as a
  control character, a space or a non-ASCII character, is `Malformed` (a bare 400) at the shape step, before any
  provider call, so a CR or LF never reaches a provider's HTTP client as an outage and a logged stack trace.
- **Forwarded headers only from named proxies.** `X-Forwarded-For` and `X-Forwarded-Proto` are believed only from the
  networks in `AuthExchangeHostingOptions.TrustedProxies`, and the list is empty by default, which turns them off.
  The framework's default loopback entries are removed, every network is registered in both address families, and
  the forward limit is one, so only the hop the trusted proxy appended is read and a client cannot choose its own
  bucket. A catch-all is refused when the hosting is added: any /0 in either family, which is what
  `default(IPNetwork)` is, or an IPv6 network holding the whole IPv4-mapped block. The refusal is
  `TrustedProxyConfigurationRefusal.CatchAllNetwork` with the list position in `Index`, and never carries the value.
- **One failure envelope, no account oracle.** A provider outage, the provider deadline, a store fault and a policy
  fault all answer the same 503 `unavailable` body, so a response never says which dependency failed. A refused
  credential and a malformed request answer before any account lookup. Every answer that names an account follows a
  verified credential and describes the caller's own account, and the store is find-or-create, so no answer means "no
  such account".
- **Ban before whitelist.** `AuthAdmission.Decide` refuses an active ban before a missing whitelist flag, and no policy
  can reorder it, so a banned player never learns whether they were whitelisted. The ban reason and expiry reach the
  client only with `IncludeBanDetails`, which is off by default.
- **Token hygiene.** Every exchange answer carries `Cache-Control: no-store`. The engine adds no CORS header, and the
  token is never a cookie. The wire is read and written with fixed JSON options a host's settings cannot change.
- **Logging without secrets.** One line per exchange with the outcome, the cause, the provider id, the HTTP status and
  the elapsed time, and the exception on a fault. A rate-limit refusal logs at Debug only, so a flood does not turn
  into log volume. Never the credential, the session token, the key, the subject, the
  display name, the ban reason or the client address. The provider id is logged only once it matched a registered
  validator. The engine account stores log nothing and quote no account data in an exception. A game's own store may,
  so the Warning line that carries the fault goes where account data may go.
- **Least privilege and reserved subjects.** `AccountSchemaMode.ValidateOnly` lets the SQL Server store's runtime
  identity run with DML only. A subject carrying `.` or under the reserved `guest:` prefix is never minted, whichever
  store returned it.
- **Exact subject match.** `SqliteAccountStore` refuses at ensure an adopted table whose subject key (the primary key
  or a unique index on `subject` alone) is not `BINARY` collated. Find-or-create's `ON CONFLICT(subject)` matches
  under the key's collation, so a `NOCASE` key would let `oidc:alice` sign in as `oidc:Alice`.

The endpoint serves plain HTTP behind a TLS-terminating proxy, which is how both games deploy. A service exposing
Kestrel directly configures TLS itself.

**One ban list.** `AccountBanStore` adapts the account store to `IBanStore`, so a ban is filed only on the account row.
Handed to the door, the join and the admin endpoint, it refuses a banned account at connect even with an unexpired
token, and the next exchange reads the same row.

The signing key (the one `SignedToken` and `SessionToken` sign and check against) lives in the **consumer's own secret
store** (an environment variable, Key Vault, whatever the consumer's server already uses) under the game's own variable,
the same way `KhaozEngine.Commerce`'s `AccountId` is consumer-supplied. `SigningSecret` loads and validates it. The
engine never generates a production key or stores one. Rotating the key invalidates every outstanding token.

### 5. Durable player mutations and admin projections

Packages: `KhaozEngine.WorldStore`, `KhaozEngine.WorldStore.Sqlite`, and
`KhaozEngine.WorldStore.SqlServer`. Client operation IDs and normalized intent are untrusted until the server
authenticates the account, authorizes the action, derives the permitted stream keys, and validates the game rule.
The client never supplies an arbitrary stream key. The journal limits keys, counts, and bytes before database I/O.

The server commits ownership and progression before applying them to live state or reporting success. While an
operation receipt is retained, its stable ID and exact frozen intent return the original outcome without repeating
the effect. After purge, events remain, while game-domain state, expected versions, and consumed-source validation
provide the permanent duplicate defense. An unknown outcome resolves the same identity and retries the identical
operation only when absent. A new ID after an unknown outcome can duplicate ownership.

Journal projections are opaque game-owned server bytes. They can contain display names, account metadata,
inventory, bank contents, and quest state. They are not safe browser DTOs. An admin endpoint authenticates and
authorizes each selected-stream lookup, audits it, parses the section with a bounded versioned game codec, removes
fields outside the operator's permission, and returns a shaped response. Raw projection bytes never go to an
untrusted browser.

Poll only the selected account while its detail view is active. There is no all-player detail poll and no
inventory, bank, skill, or quest snapshot on a simulation tick. Presence is separate transient state and cannot
overwrite a durable projection.

Protect database connection strings as deployment secrets. Prefer managed identity or a secret manager, grant DDL
to the migration identity only, and give the runtime identity only the DML and schema-validation access documented
by its provider. Encrypt database transport and storage. Do not log payloads, result bytes, display names, raw
account IDs, or connection strings.

Backups include every journal table as one unit. A restore happens with writers stopped, followed by store-epoch
rotation, snapshot and stream-continuity verification, external-consumer reconciliation, and then traffic. A
checksum or sequence fault quarantines the affected streams and blocks the session until operator recovery proves a
clean snapshot plus tail.

### 6. The update channel (highest impact)

Package: `KhaozEngine.Updates`. This is the highest-impact surface in the engine: it downloads files and
replaces the running game's executables. A spoofed or compromised feed that the client accepts is remote
code execution across every game that adopts the updater.

Because of that impact, the update channel was hardened to close a full audit (10 findings, P0-P2). The deep
dive is the canonical reference:

**[UPDATER.md](UPDATER.md).**

The short version of what the updater mandates (read UPDATER.md for detail):
mandatory RSA-2048 / PKCS#1 v1.5 / SHA-256 signed manifests with no unsigned path, file-URL origin
locking, path-traversal guards on both download staging and apply (one shared check, so a hostile manifest
path never reaches disk in the first place) plus symlink/reparse guards on apply, per-file/total/free-disk size caps, strict
downgrade rejection on the signed version, and macOS `codesign` re-verify before relaunch.

### 7. In-game bug report uploads

Packages: `KhaozEngine.BugReports.Contracts`, `KhaozEngine.BugReports`,
`KhaozEngine.BugReports.Relay` and the opt-in `KhaozEngine.BugReports.Relay.Azure` backend.
Bundles, descriptions, sections, media and server snapshot bodies are untrusted input to the relay.

- **Authenticate before reading the body.** `BugReportRelay.IntakeAsync` resolves the bearer token through
  `IReporterAuthenticator`, refuses blocked subjects and checks per-account and global quota before
  reading the stream. Reporter identity comes only from the authenticator, never a client-supplied subject.
  The defaults are 5 reports per account per UTC hour, 20 per account per UTC day and 100 globally per UTC day.
  Validation and retries can over-count quota because counters are consumed first and are not transactional.
- **Bound and validate before publishing.** Intake caps the streamed bundle at 16 MiB, checks it with
  `BundleValidator`, and matches the report id and game id. The entry whitelist, size and hash checks,
  section bounds and image validation prevent arbitrary files and mislabeled images from being published.
  Media stores enforce `ReportPaths.IsValid` for every relative path. Every blob carries an explicit
  content type, and the only HTML served is the engine's viewer page.
- **Treat public report URLs as capabilities.** Each folder carries a 128-bit random token and the relay's
  received UTC month. Anyone with the URL can read its report. Keep Pending private, avoid public listings,
  use HTTPS off loopback and apply the prefix-scoped retention in the relay's Host duties. Reporter identity
  and issue state stay in private `records/` and `accepted/` documents. Public server snapshots omit the
  authenticated subject. Games must still keep their own secrets out of custom sections and captured media.
  Configure `BugReportServiceOptions.ReporterIdentityTerms` with the display name, subject and every other logged
  identity spelling. It is read once per report at finish time and masks literal terms in every section. Direct
  capture callers can supply a `ReportRedactor.WithReporterIdentityTerms` snapshot. Short terms under three
  characters are ignored, and a source or pattern construction failure masks every section string.
- **Separate server authentication.** Snapshot intake checks a service key before reading its capped 1 MiB
  body. The key must hold at least 32 characters. `ServiceKeyCheck` compares SHA-256 hashes of both UTF-8
  values with `CryptographicOperations.FixedTimeEquals`, equalizing comparison lengths. A snapshot merges
  only for the authenticated reporter's subject. A mismatch is dropped with a report-id-only warning and
  still returns 202, so the response does not reveal the report's owner. The game server must derive that
  subject from its authenticated connection.
- **Escape every display boundary.** `BugReportViewerPage` treats report data as untrusted and escapes it.
  Issue composition neutralizes mentions, issue references and backlinks and bounds the title and body.
  Client and server section finishing uses `ReportRedactor`, but it cannot make arbitrary screenshots or
  game-authored section contents safe to publish. The player chooses which media to send.
- **Keep credentials and identity out of logs.** The host owns the service key, GitHub App RSA key and storage
  credentials. Do not log a bearer token, service key, installation token, JWT or subject. Relay diagnostics
  use report ids and references. Grant only the Azure backend's documented data roles on its resources.

Queue delivery is at least once. Epoch claims and result markers suppress repeated issue and comment writes
within their lease and saved-result limits. They cannot fence a worker past its 10-minute lease or resolve a
successful GitHub POST hidden by a crash, failed marker write or transport timeout. The
[relay guarantees and residuals](../KhaozEngine.BugReports.Relay/README.md#guarantees-and-residuals) define
those duplicate windows and recovery after all 64 epochs are used. The host owns visibility backoff,
poison routing, daily requeue and retention. Authentication and quota do not replace upstream request rate
limits or service availability controls.

## Layered defenses

The posture is defense in depth: no single control is the whole story.

1. **Managed memory-safety (foundational).** The managed core is the primary mitigation; see Posture
   summary. Independently, **DEP and ASLR remain in force** on the process regardless of the CETCompat
   decision below. CETCompat only governs the CET shadow-stack feature, not DEP/ASLR.

2. **Hostile-input validation.** Netcode primitives bound and normalize wire values; the content layer
   gives JSON-schema validation (build-time and runtime). These are the gates for categories 1 and 2 of
   the threat model. They are primitives the game wires up, not automatic guarantees.

3. **Patched dependencies via self-contained publish.** Each game ships as a self-contained build: its
   own pinned .NET runtime plus native libraries such as `khaoz_native` with SDL3, GLFW, the platform
   graphics loader and OpenAL for its RID. Shader bundles carry the target payloads and binding table. When a
   runtime or native-library CVE lands, the game
   re-publishes a self-contained build to pick up the fix and ships it (the signed updater is the
   delivery mechanism). Adoption path: a game bumps its `KhaozEngine.*` pin and re-publishes; the runtime
   version travels with the publish, not the engine packages. If a head single-file publishes
   (`PublishSingleFile=true`), the native libs must stay **loose** next to the exe, never bundled into the
   self-extracting host (Silk.NET's loader probes the apphost directory and can't see bundled natives). Foundation
   defaults `IncludeNativeLibrariesForSelfExtract=false` for every head so this is correct out of the box
   (overridable per head). See [USING-KHAOZENGINE.md "Game head build settings"](USING-KHAOZENGINE.md#game-head-build-settings-cetcompat).

4. **Signed, integrity-checked updates.** The update channel's mandatory signing + the apply-time guards
   (origin lock, path/symlink guards, size caps, downgrade rejection) are what keep category 6 from being
   an open RCE. See [UPDATER.md](UPDATER.md). A
   game must wire this correctly (next section) for the guarantee to hold.

5. **CET / CETCompat decision.** The x64 apphost defaults `CETCompat=false`, inherited
   from `KhaozEngine.Foundation` by every game head (directly or transitively through
   `Game2D`/`Game3D`/`Server`). This is a **deliberate, reversible tradeoff**, not an oversight:

   - CET (Control-flow Enforcement Technology) is a *hardware* ROP/JOP mitigation. It protects against
     return-oriented programming over the **native** surface. KhaozEngine games are overwhelmingly
     managed, so the surface CET would protect is small.
   - DEP, ASLR, and the signed auto-updater remain in force whether CET is on or off.
   - .NET 9+ marks the x64 apphost CET-compatible by default, which **hard-aborts at boot** on Windows 10
     builds with only partial CET / shadow-stack support (e.g. 20H2): *"Your Windows doesn't fully
     support CET."* Disabling it buys broad old-Windows compatibility.
   - The net trade: give up a hardware ROP mitigation over a small native surface (DEP/ASLR/signed
     updates still standing) to run on more machines. For a game, that is the right default.
   - **Reversible per head:** set `<CETCompat>true</CETCompat>` in a head's `Directory.Build.props` or
     `.csproj` and that head's value wins. The mechanism (how the default is packed and inherited) is
     documented in [USING-KHAOZENGINE.md "Game head build settings"](USING-KHAOZENGINE.md#game-head-build-settings-cetcompat);
     the full rationale is in the [CHANGELOG 7.23.0 entry](../CHANGELOG.md).

## Out of scope / not claimed

To keep the doc from overpromising, these are explicitly **not** provided or claimed:

- **Anti-cheat.** The engine does not detect or prevent cheating. Client prediction is a smoothing/UX
  feature, not a cheat-proofing one; cheat resistance comes from server-authoritative validation the
  game writes, not from the engine.
- **DRM / copy protection.** None. `SaveEncoder` is a tamper-deterrent (key ships in the binary), not
  DRM and not a security boundary.
- **Sandboxing untrusted mods or scripts.** The engine runs no untrusted code in a sandbox. A game that
  loads third-party mods/plugins is running them with full process trust; isolating them is the game's
  problem and out of scope here.
- **Side-channel resistance.** Beyond the fixed-time comparisons in token verification and relay service-key checks, no constant-time
  guarantees and no timing/cache/power side-channel hardening. The crypto in use (RSA verify for updates, HMAC for
  saves and tokens) uses BCL primitives as-is.
- **Confidentiality of the network channel.** Netcode is transport-free; the engine does not encrypt or
  authenticate the multiplayer channel. That is the transport's/game's responsibility.
- **Protection against a malicious local user.** Anyone with the binary has the embedded HMAC key and the
  embedded update public key. The trust model defends players from a hostile *feed/peer/content source*,
  not the machine owner from their own client.

## Per-game responsibilities vs engine-provided guarantees

The engine provides primitives and one hardened channel; a game still has to use them correctly.

**Engine-provided guarantees:**

- A memory-safe managed core and a versioned, validated native distribution.
- The update channel's signing + apply-time guards, *once wired* (signed manifests, origin lock, path/
  symlink guards, size caps, downgrade rejection).
- Input-bounding netcode primitives (`RemoteCommandQueue` dedup + high-water seq-reject + per-slot/slot
  caps + optional backlog catch-up wired by `WorldServerConfig.MaxInputBacklog`, so a flooded/ungated client
  cannot make the server crawl a deep input backlog one move per tick, `UnitAxisQuantizer` clamp).
- A JSON-schema validation primitive (runtime + build-time) for content.
- An HMAC tamper-deterrent on saves (deterrent, not a boundary), with the save posture a required
  `GameStorage` constructor argument so plaintext saves are never an accident.
- The CETCompat default + DEP/ASLR on every head.
- A server-side identity verification seam (`IIdentityValidator`) + PKCE-protected client sign-in flows
  (`KhaozEngine.Identity.Oidc` / `.Discord`), and fixed-time-compared HMAC tokens (`SignedToken`, `SessionToken`).
- A sign-in exchange (`KhaozEngine.Identity.Exchange` + `.AspNetCore`) with a validated signing key, per-client and
  global rate limits, body caps, forwarded headers only from named proxies, one failure envelope with no account
  oracle, ban-before-whitelist, `no-store` answers and logging without secrets (category 4), and one ban list over the
  account registry (`AccountBanStore`).
- A provider-neutral durable mutation journal with stable identity, atomic multi-stream commit, checked replay,
  bounded admission, snapshot verification, and selected-stream projection cursors.

**Per-game responsibilities (the game author must still do these):**

- **Validate your own content.** Write JSON schemas for any content you load from a non-trusted location
  and run the validator against it. The engine won't guess your data's shape.
- **Validate game semantics server-side.** For multiplayer, treat every wire field as attacker-controlled
  and enforce your game's rules on an authoritative server. The netcode layer bounds values; it does not
  know your rules.
- **Wire the signed updater correctly.** Generate a keypair, embed the trusted public key in
  `UpdateServiceOptions.TrustedPublicKeys`, sign the manifest at publish, and hardcode `ServerBaseUrl` in
  release builds (do not read a feed-URL env override in release). An unsigned or misconfigured feed is
  the whole RCE surface. Follow [UPDATER.md](UPDATER.md).
- **Keep dependencies patched.** Re-publish self-contained to pick up .NET runtime and native-lib
  security fixes, and ship the new build through the updater. The engine pins versions; the game owns the
  publish.
- **Decide CETCompat per head** if you have a reason to re-enable it (e.g. you only target current Windows
  and want the hardware mitigation back).
- **Encode your saves.** Construct `GameStorage` with `SaveEncoding.Encoded` and a game-specific
  `SaveEncoder` prefix and key. Reserve `SaveEncoding.Plaintext` for a storage that holds no game saves,
  and keep settings in `GameStorage.Settings`, which stays plaintext by design.
- **Don't treat the save HMAC as security.** If you need real integrity/confidentiality of player data,
  put it server-side; the client-side key is not a secret.
- **Run `KhaozEngine.Commerce` server-side for real or scored currency.** The wallet balance and ledger
  live on the server; a client copy is a cache. Supply your own `IEntitlementValidator` for your purchase
  provider and your own verified `AccountId`; the engine does not authenticate players for you.
- **Never trust a provider credential without server-side validation.** A client-held `ProviderCredential`
  is not a verified identity. Exchange it through `AuthExchange`, or call `IIdentityValidator.ValidateDetailedAsync`
  on the server, before treating a subject as real. Own the signing key in your own secret store (the engine never
  generates or stores a production key), load it with `SigningSecret` on the auth service AND the game server, and
  rotate it like any other server secret, knowing that rotation signs every player out.
- **Name your trusted proxies.** Set `AuthExchangeHostingOptions.TrustedProxies` to the networks your
  TLS-terminating proxy forwards from. Left empty, every caller behind the proxy shares its rate-limit bucket.
  `TrustedProxyNetworks.PrivateRanges` trusts every RFC 1918 host, so name the proxy's own subnet when the private
  network is shared with anything you do not control.
- **Keep ban details off unless you want banned players to see the reason.** `IncludeBanDetails` sends the operator's
  ban reason and expiry to the banned client. Leave it off unless those reasons are written for players.
- **Authorize journal streams and projections.** Derive stream keys from the authenticated session. Keep gameplay
  validation on the simulation thread. Shape selected-stream projection data through a bounded game codec and an
  audited admin authorization check. Never expose raw projection bytes or add all-player polling.

## Repository secret scanning

The Git pre-commit hook scans the index. Product CI scans the full Git history, including secrets
removed from the current tree. Both scans redact findings. Rotate a real credential and report it
privately before suppressing its historical fingerprints.

For a proven false positive, add a same-line `gitleaks:allow` comment with the reason. For a finding
in a past commit, add its exact fingerprint to `.gitleaksignore`. Generated files that cannot
take comments need an allowlist scoped to the detection rule, the affected paths and the anchored
line shape. Keep the rest of each file subject to scanning.

## Reporting a vulnerability

See [SECURITY.md](../SECURITY.md) in the repo root for how to report. Report privately; do not open a
public issue for a suspected vulnerability.
