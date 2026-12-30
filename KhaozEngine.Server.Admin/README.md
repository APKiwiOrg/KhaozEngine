# KhaozEngine.Server.Admin

Opt-in HTTPS admin endpoint for a KhaozEngine game server. A minimal Kestrel listener (TLS + a single bearer token)
exposing the generic `ServerAdmin` surface as a small REST API: list/teleport/kick/broadcast online players,
enumerate persisted accounts, ban/unban, and any game-registered admin actions.

This is one of the two KhaozEngine packages that reference ASP.NET Core (via a `FrameworkReference`), with the sign-in
exchange handler `KhaozEngine.Identity.Exchange.AspNetCore`, and it is **not** bundled in the `KhaozEngine.Server`
umbrella - add it explicitly when you want an admin endpoint, so a sim server that does not need one never pulls the
web stack.

```csharp
var admin = new ServerAdmin(worldServer, new WorldStoreBanStore(store), store);
admin.RegisterAction("set-time", payload =>
{
    float t = payload?.GetProperty("timeOfDay").GetSingle() ?? 0f;
    gameClockQueue.Enqueue(t);
    return AdminActionResult.Accepted();
});
await using var endpoint = new AdminHttpServer(admin, new AdminEndpointOptions
{
    Port = 9443,
    BearerToken = "<long-random-secret>",
    Certificate = AdminTlsCertificate.CreateSelfSigned("my-game-admin"),
});
await endpoint.StartAsync();
```

`ServerAdmin` takes any `IAdminControllable` head: `WorldServer`, `ShardedWorldServer`, or a tile world's
`TileWorldServer`, which implements the interface itself, so a tile game needs no adapter. The live routes are 202
once the head has queued the command. `POST /teleport` and `POST /broadcast` answer 400 with `{ "error": ... }` when
the head refuses the command on the caller's thread with an `ArgumentException`, which is how a tile head refuses a
broadcast that is not a wire-sized reason token. A tile teleport onto a blocked or unloaded tile is refused later,
on the host thread, and surfaces through the head's own `TileWorldServer.TeleportRefused` event rather than the
response.

`Port = 0` asks the OS for a free port instead, and `endpoint.BoundPort` reports the one Kestrel took once
`StartAsync` has returned. Prefer that over picking a port from a throwaway probe socket: the probe has to release
the port before Kestrel can bind it, and another listener on the host can take it in that window.

## Pre-auth exposure

The TLS handshake completes before the bearer token is ever read, so an unauthenticated peer can make this endpoint
do RSA work and hold connections open no matter what the token is. Three `AdminEndpointOptions` knobs bound that,
written onto `KestrelServerLimits`, and they default tighter than Kestrel's own because an admin endpoint serves an
operator and a script rather than the public web:

| Option | Default | Kestrel's default | What it bounds |
|---|---|---|---|
| `MaxConcurrentConnections` | 64 | unlimited | How many handshakes an unauthenticated peer can hold at once. |
| `RequestHeadersTimeout` | 10 s | 30 s | Slowloris. Runs before the bearer check, so it is the pre-auth one. |
| `KeepAliveTimeout` | 30 s | 130 s | How long an idle connection keeps occupying a slot. |

Set any of them to `null` to leave Kestrel's own value. A non-positive value throws from the `AdminHttpServer`
constructor rather than later inside Kestrel's start. None of this replaces the two real mitigations: keep the
endpoint on loopback or behind a tunnel, and keep the token long and random.

`MaxRequestBodySize` is a fourth knob on the same options and it is set the same way, onto
`KestrelServerLimits`, so it bounds the WHOLE admin surface rather than one route. It is the one knob NOT
tightened: the largest legitimate body here is a whole-catalog bundle for `catalog-import`, and a cap tuned to
an edit would refuse a seeding import at the worst possible moment. The default is Kestrel's own 30,000,000
bytes, pinned so the number is visible and settable rather than implicit, and a deployment that does not
import lowers it. It is also a POST-auth bound, unlike the three above: the bearer middleware answers 401
without reading the body, so an unauthenticated peer never spends it.

## Content catalog actions

`CatalogAdminActions.Register(admin, store, registry)` registers the content authoring API as ordinary
actions on this endpoint, so a game console reaches the whole catalog through `GET`/`POST
/admin/actions/{name}` with no second transport, no second listener and no second token. Call it once at
startup, beside your own registrations. Registering twice throws, which is the `ServerAdmin` duplicate-name
rule.

The helper lives here rather than in `KhaozEngine.Catalog.Authoring` because it needs `ServerAdmin` and the
authoring store together. The edge the other way would put the whole netcode stack behind every opt-in SQL
catalog provider, and this package already references `NetWorld`, already owns the dispatch, and is outside
the `KhaozEngine.Server` umbrella, so nothing inherits the cost.

```csharp
var registry = new ContentTypeRegistry();
// ... register your content types ...
IContentAuthoringStore store = new SqliteContentAuthoringStore(path, registry);
await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
CatalogAdminActions.Register(admin, store, registry);
```

It registers SIXTEEN action names, which is a count the spec states once and means, and a test asserts them
literally so a rename cannot drift past review.

`CatalogAdminActions.RegisterReads(admin, store, registry)` registers only the five read actions in the table
below and none of the other eleven. It is for a game whose catalog is bundle-derived: the committed
bundle is the only authority, so its console serves reads and must not put publish, import, pin or edit one
admin call away from the hosted store. Call it instead of `Register`, not beside it. `Register` reaches the
reads through the same registration, so a `Register` after `RegisterReads` is refused at the first read name,
exactly as a second `Register` is. A test dispatches all five over a store whose every write member throws.

Every handler runs on the HTTP request thread and touches only the authoring store, never the simulation, so
the threading contract holds by construction. The read actions:

| Action | Verb | Request | Response |
|---|---|---|---|
| `catalog-schema` | GET | none | `{ generation, types[] }`, each type with its id, key, visibility, chunk slots and its whole field list |
| `catalog-list` | POST | `{ typeKey, version, keyPrefix, includeRetired, skip, take }` | `{ version, total, skip, take, rows[] }` |
| `catalog-get` | POST | `{ typeKey, id }` or `{ typeKey, key }`, plus `includeAudit` | `{ typeKey, id, key, row, history[], audit, textKnown, text[] }` |
| `catalog-draft` | GET | none | `{ draft, edits[], textEdits[], languageIntroductions[] }`, and a null `draft` when none is open |
| `catalog-versions` | GET | none | `{ activeVersion, pinnedVersion, versions[] }` |

`version` 0 means the current live set and the response says which version it read at, so a console never has
to assume which number 0 resolved to. `take` is capped at 500 server side and the response echoes the take it
applied, which is what makes a console page rather than conclude the catalog holds what one page happened to
carry. Every refusal is a 400 carrying a reason that names what was wrong, never a throw the dispatch turns
into a 500.

`catalog-get` returns the row plus its full version HISTORY, which is the temporal model's payoff: "when did
this price change and what was it before" is answered from the row table rather than reconstructed from an
audit. `includeAudit` adds the row's own audit entries, newest first and filtered to that row, and is off by
default because the history is the answer to the usual question.

The other ELEVEN actions are registered `mutating: true`, which makes them POST only: a GET on one is a 405
with `Allow: POST` and never reaches the handler. `catalog-discard` and `catalog-sweep` are why, because both
are destructive and neither needs a body, so a bare GET used to run them. The other nine take a body a GET
cannot carry anyway, and one verb for the whole family is easier to hold than a per-action rule. The five
reads above take either verb.

The seven mutating actions:

| Action | Verb | Request | Response |
|---|---|---|---|
| `catalog-edit` | POST | `{ operator, note, edits[], textEdits[] }` | `{ draft, applied, textApplied }` |
| `catalog-discard` | POST | `{ operator }` | `{ discarded, editCount, textEditCount, languageIntroductionCount }` |
| `catalog-validate` | POST | none | `{ valid, findingCount, findings[], baseVersion, candidateVersion, draftHash }` |
| `catalog-diff` | POST | `{ from, to }`, where `to` 0 is the draft-applied candidate | `{ from, to, provisionalIds, changes[], chunkSummary[], draftHash, textKnown, textChanges[], languagesIntroduced[] }` |
| `catalog-publish` | POST | `{ operator, note, expectedBaseVersion, expectedDraftHash, minimumServerBuild, minimumClientBuild }` | `{ version, serverManifestHash, clientManifestHash, chunksWritten, chunksReused, bytesWritten, rulesAppended, elapsedMs }` |
| `catalog-pin` | POST | `{ operator, version }`, or an explicit null version to clear the hold | `{ pinnedVersion, configPinnedVersion, warnings[] }` |
| `catalog-rollback` | POST | `{ operator, toVersion, note }` | `{ draftCreated, editCount, blockedByRules[], textEditCount, languageIntroductionCount }` |

**The `edits` array is capped at 1,000 entries per request** and an array over it is a 400 that reads no entry.
Every entry other than an add costs a store round trip to resolve its target, so an uncapped array is an
unbounded amount of database work bought with one authenticated request. A thousand is far above any real save
from a grid, and an operator with more than that to change has `catalog-import` rather than one enormous edit.

An edit's `op` is `add`, `update`, `retire` or `fork`. A `fork` is an op VALUE rather than an action of its
own, because it is an edit against the open draft like the other three and it is saved, validated, diffed and
published through the same path. Every edit in one request applies in ONE transaction or none of them does,
so a batch save from a grid is atomic, and the edits are checked against the schema AT THE BOUNDARY with the
response carrying EVERY finding rather than the first.

**No edit ever carries a localized text key.** The key is derived from the type key, the row key and the
field name, so a payload naming a marker field is refused with `KEC0004` and the message names the derived
key. A retire names `placeholder` or `replacement`, and a replacement whose `replacementKey` resolves to no
live row is `KEC0017`. A fork names a `forkKey` that is free and a `flagField` the schema declares as `Bool`,
and fails any of those with `KEC0041`.

**A key an edit INTRODUCES is shape-checked here, with `KEC0001`.** An add's `key` and a fork's `forkKey` are
the only two keys an edit invents, and neither exists as a row for the publish sweep to walk, so the boundary
is the only place either can be caught before it enters the draft. A draft that accepted a malformed key was
wedged: every later `catalog-validate` reported the defect, every later `catalog-publish` refused, and the
only removal on the authoring seam is `catalog-discard`, which takes every other pending edit with it. The
boundary calls `ContentKeyShape` in `KhaozEngine.Catalog.Authoring`, which delegates to the lower catalog's
`ContentKeyRules` shared by the validator and fork precondition.

**`expectedBaseVersion` on a publish is REQUIRED optimistic concurrency.** Two consoles cannot both publish
the same draft: the second one's expectation is stale and it gets a 409 naming BOTH numbers. There is
deliberately no validation override flag anywhere in these actions, because a publish that bypassed the
validator would make boot the only real gate while boot fails closed. The repair path for a validator bug is
an engine patch: export the failing candidate and replay it in a unit test.

**`expectedDraftHash` on a publish is REQUIRED and names the draft that was reviewed.** `catalog-validate` and a
`catalog-diff` of the active version against the draft (`from` 0 and `to` 0) return it as `draftHash`, or null when no
draft is open. A diff from an older version returns null, because publishing changes the active version. Send the hash of the diff the operator saw,
and only when the dry run returned the same one. A script without a reviewer calls `catalog-validate` and sends its
hash. A publish of any other draft is a 409 under `frozen-draft-changed` with a `remedy`, and nothing is written. The
answer leaves out the hash that now stands, so the draft has to be read again. A request without the field is a 400
under `malformed-request`. `catalog-edit` and `catalog-draft` return no hash, because neither shows the change against
the live version. The hash is `ContentDraft.Hash`. It identifies a draft and grants nothing.

`catalog-validate` builds the candidate and runs the full sweep without allocating an id and without writing
a version or a row. A preview uses provisional new ids and never replaces the frozen publication check.
Its baseline read does perform the same stale-freeze recovery a publish's does, clearing a marker that names a
base version the store no longer stands at, which is a recovery rather than a side effect: only a publish that
died between its commit and its own cleanup leaves one, and the draft it names would otherwise refuse every
edit forever. Ids on
rows the draft ADDS are provisional there and in a diff against the candidate, which `provisionalIds` says:
the allocator issues the real ones at publish.

Set `CatalogAdminActionOptions.PublishPolicy` during registration to a host-owned `IContentPublishPolicy`
when a value a game's baked artifacts depend on must remain compatible with those artifacts. Validate
checks the preview baseline and candidate, and the original store's publisher checks the actual frozen
rows again before publication. The HTTP caller cannot supply, omit or override the policy. HTTP
`catalog-import` binds the same policy through `IContentPolicyImportStore`, implemented by the bundled
stores. A custom store without that capability refuses imports under `IContentPolicyImportStore.UnavailableReason`
when a policy is configured. The exception carries `ContentAuthoringRefusal.PolicyImportCapabilityMissing`
and `RequiredCapability` equal to `typeof(IContentPolicyImportStore)`. Its legacy token remains
`policy-import-unavailable`, with default `Type`, `Id` 0 and empty `Findings`, and HTTP still returns 400.
A lower provider refusal passes through as the original exception, keeping its reason, identifiers,
findings and inner cause. Trusted server seed, release and upgrade callers keep their existing store
paths without an operator policy.

Policies receive detached `ContentPublishPolicySnapshot` row views with typed field values and no store
or registry. `row.Finding(code, reason)` includes the structured type, id and stable row key. The response
adds `key` only when a finding carries it and preserves the consumer's code. A policy throw refuses under
`KEC0044`. Refusal preserves the active version and draft and releases its freeze. No configured policy
keeps the existing validation sequence and published bytes.
See the [authoring policy guide](../KhaozEngine.Catalog.Authoring/README.md#consumer-operator-publication-policy)
for the implementation contract.

`catalog-diff` reads 0 on `from` as the active version and 0 on `to` as the draft-applied candidate. Any
NON-zero endpoint the store does not hold is a 400 under the unknown-version reason, the same as
`catalog-pin`, `catalog-verify` and `catalog-export`, because an empty change set is the answer to "these two
versions are the same" and answering it to a typo tells an operator their edit is already published.

When the authoring store implements `IContentVersionRowSource`, a published-to-published `catalog-diff`
reads each version once through `ReadVersionRowsAsync`, with no page reads. The same capability reads the
target rows when rendering rollback blockers. Both paths keep only types in the admin registry and include
retired rows. Stores implementing only `IContentAuthoringStore` retain the existing 500-row paging fallback.

With `PublishPolicy` configured, `catalog-pin` checks changes to the operator's effective selection,
using the current pin or active version as baseline and the requested pin or active version as target.
An already effective selection succeeds without rereading rows or invoking the policy. Changed selections
load verified published snapshots, including retired rows. Incompatible values and policy exceptions
refuse with structured findings and preserve the hold. A consumer protecting row existence also compares
membership and retirement, rather than field values alone.

The provider's `IContentVersionSelectionStore` conditional setter checks the catalog epoch, active version
and pin before writing, so an unpin cannot select an active version that moved during validation.
Unreadable or mismatched snapshots, unsupported conditional pinning and changed selection metadata refuse
under `KEC0045`. A policy throw uses `KEC0044`. Trusted server calls to `SetPinnedVersionAsync` remain a separate in-process recovery path. With no policy the existing action,
warnings and direct setter behavior remain unchanged.

`catalog-pin` writes the operator's hold, and a version pinned in the SERVER'S OWN CONFIG wins over it,
always. A pin against such a server is a 200 carrying `configPinnedVersion` and a warning naming it, because
the write happened and takes effect the moment the config pin is removed, while a bare 200 for a call with no
effect on the next restart is the failure that answer exists to prevent. A pin naming a version whose
`minimumServerBuild` exceeds the running build is accepted with a warning, because an operator may be pinning
ahead of an upgrade on purpose and boot is the real gate. Pass a `CatalogAdminActionOptions` to `Register` to
tell the action about both numbers.

The bundle pair and the operational pair:

| Action | Verb | Request | Response |
|---|---|---|---|
| `catalog-import` | POST | `{ operator, note, bundle }` | `{ version, rowsImported, serverManifestHash, clientManifestHash, chunksWritten, bytesWritten, elapsedMs, languagesImported, textValuesImported }` |
| `catalog-export` | POST | `{ version }`, or none for the active version | `{ version, rowCount, bundle, formatVersion, languageCount, textValueCount }` |
| `catalog-sweep` | POST | `{ operator }` | `{ ran, kept, deleted, skipReason }` |
| `catalog-verify` | POST | `{ version }`, or none for the active version | `{ version, healthy, objectsChecked, mismatches[] }` |

A `bundle` is the whole catalog as ONE JSON document: a format version, the registered types with their
schemas, every live row with its id, key and fields, every family with its blocks, and the full remap rule
list. It is the seeding format and the LOSSLESS EXPORT format and there is only one of them.

**An import works into an EMPTY database only and is refused otherwise**, empty meaning the version table
holds no rows, with a 409 carrying the active version and no partial write. That single rule is the answer to
a whole class of seeding defect: an insert-if-absent seed that runs repeatedly against live data ends up
carrying guarded corrections that knowingly revert an operator's value. A deployed database's values change
through `catalog-edit` and `catalog-publish` and through nothing else, ever. Export at N then import into an
empty store reproduces the same rows, keys and IDS, because the export carries them and the import keeps
them. A bundle row's id is optional and a bundle may mix the two.

**A lossless export is not a backup, and the difference is the version LINE.** An import republishes at
version 1, so the new database's history starts there. When the version line must be preserved, the path is
an ordinary database restore of the authoring store, which is the provider's own tooling.

`catalog-sweep` runs publish step 11 alone, for an operator cleaning up after a crashed publish, and it obeys
the same skip-on-listing-failure rule: deleting files on the authority of a listing that failed is how a bad
publish turns into a lost pack. It calls `ContentPackSweep.RunForStoreAsync`,
which compares both manifest hashes in every pointer with its record before it deletes anything. Missing
pointer evidence or either hash disagreeing returns `ran: false`, `deleted: 0` and `skipReason: listing-failed`.
The keep set then comes directly from the durable records' manifest hashes. Replacing a pointer after those
checks cannot change which live objects the sweep preserves.
`catalog-verify` walks a version's two manifests, fetches every object they name and rehashes it.
**It is read only and it never repairs**, because a repair means deciding which copy is
right and only a republish can know that.

**A sweep while a publish holds the draft FROZEN is a 409 and deletes nothing.** The keep set is built from
the committed versions, and a publish writes every chunk and both manifests to the pack before its commit, so
a sweep inside that window would see the bytes the publish just wrote as orphans and delete them, leaving the
publish to commit a version whose pack is already missing. The frozen draft is the signal the store carries
for exactly that window, and `catalog-edit` and `catalog-discard` refuse on the same marker. The sweep lists the
files before it reads the marker, so a publish that starts later cannot lose a file it writes.

### Catalog text

`catalog-edit` takes `textEdits` beside `edits`, so an add and its display name are one request and a
translation pass needs no row edit at all. Each entry names one string by its row and the marker field,
never by a raw localization key, because that key is derived from the type key, the row key and the field:

```json
{ "op": "set", "typeKey": "thing", "key": "stone_sword", "field": "name", "language": "en", "value": "Stone Sword" }
{ "op": "remove", "typeKey": "thing", "key": "stone_sword", "field": "name", "language": "fr" }
```

A `set` carries a complete value and `""` is a present empty value. A `remove` carries no value and makes the
string absent, so a reader falls back. Values are stored exactly as sent. The `language` is normalized to its
lowercase canonical identity, so `EN-us` and `en-US` name one string. The array has the same 1,000 entry cap as
`edits`, and an empty or non-array `textEdits` is a malformed request.

Every finding across both arrays comes back in one `content-edit-refused` refusal, and nothing is applied
until all of them pass. Text findings use these codes:

| Code | Meaning |
|---|---|
| `KEC0004` | The entry is not an object, a member has the wrong shape, a member naming the target carries an unpaired surrogate, the type or field is unknown, the op is not `set` or `remove`, or the value is missing on a set or present on a remove |
| `KEC0006` | No row holds the key at the active version, retired rows included, and neither this request nor the open draft adds it or forks a copy under it |
| `text-target-ineligible` | The type or the field is not CLIENT visible, or the field is not a localized text marker |
| `text-language-invalid` | The language is not ASCII letters, digits and hyphens of 1 to 35 bytes with no empty segment and a leading letter |
| `text-bounds` | The value exceeds 8,192 strict UTF-8 bytes or carries an unpaired surrogate, or the derived key exceeds 192 bytes |
| `text-target-duplicate` | Two entries in one request name one canonical string |
| `text-language-undeclared` | A remove names a language neither the active version nor the draft declares |

A `set` introduces its language, and the introduction survives a later `remove` of the same string, so the
language still publishes as an empty layer. Removing an absent value in a declared language is a no-op.

The batch then lands through ONE `IContentTextAuthoringStore.ApplyChangesAsync` call with the captured actor
and the forwarded operator. A refusal from the store, such as a row intent colliding with the draft or a
publish holding it frozen, leaves the rows, the draft's text and introductions and the audit unchanged, and
keeps its own reason and status.

The other actions read and move text completely:

- `catalog-draft` lists `textEdits[]` with each derived key and `languageIntroductions[]`. The draft header
  adds `textEditCount`, `languageIntroductionCount` and `textRepresented`, which is false on a draft a
  row-only route built.
- `catalog-get` adds the row's `text[]` at the active version, and each audit entry carries its `language`.
- `catalog-diff` adds `textChanges[]`, each with `before` and `after` where null means absent, and
  `languagesIntroduced[]`.
- `textKnown` is false wherever the store has no text companion or cannot prove a version's text. Unknown is
  never rendered as empty.
- `catalog-discard` deletes a text-bearing draft through `TryDiscardChangesAsync`. A draft that changed after
  the discard read it is a 409 under `text-state-mismatch` that deletes nothing.
- `catalog-rollback` builds its draft through `RollbackTextToAsync`, restoring rows and strings together.
- `catalog-import` runs `ImportTextBundleAsync`, which reads format 1 as empty text, or `ImportBundleAsync`
  on a row-only provider. `catalog-export` reports the bundle's `formatVersion` with its language and value
  counts. An import through either provider path while the open draft
  holds any row, text or language work is a 409 under `draft-open` whose `remedy` says to publish or discard
  that draft first. Nothing is staged and the draft is unchanged. An open draft with no work does not block.

A store that implements only `IContentAuthoringStore` keeps every row-only behavior. Text input to it,
`textEdits` or a format 2 bundle, is refused under `text-operation-unavailable` before anything is applied or
staged, never run as a row-only request that drops the text.

## Operator identity

**The bearer token is ONE token and it is not an identity.** There is no per-operator layer at this endpoint,
so a console FORWARDS an operator identity as an `operator` field on every mutating request, and the engine
records it in the audit beside its own actor. The engine does not verify it, and the audit row says so by
keeping both columns: `actor` is what the engine AUTHENTICATED, the constant `admin-endpoint`, and `operator`
is what the console ASSERTED.

The field takes a STABLE identity, an object id rather than a display name, because a display name breaks the
audit trail the day someone renames themselves. A request with NO `operator` is accepted and audited with an
empty one, because refusing it would break a scripted maintenance call that has no human behind it, and one
over 128 characters is a 400.

`catalog-sweep` records a `sweep` audit row when it DELETED something, carrying the actor, the operator and
the deleted count, with the kept count in the note. It writes none when it deleted nothing, because an audit
an operator has to page through to find the deletions is worse than one that only holds them. The row goes in
after the deletions rather than inside a transaction with them, because the deletions are files in the pack
and no store transaction spans those.

A schema field carries `derived`, and that is what makes ONE generic editor possible: a derived field is not
the console's to set, so the cell renders read only without the console having to know which kinds are
derived. The one derived kind today is `LocalizedTextKey`, whose value is the key derived from the type key,
the row key and the field name.

Field values render by kind, the same way in every action:

| Kind | JSON |
|---|---|
| `Int`, `ScaledInt`, `KeyReference` | a number, the STORED integer, so a scaled value is the value times the schema's `scale` |
| `Bool` | `true` or `false` |
| `TagList` | an array of tag ids in authored order, never sorted |
| `OpaqueBytes` | lower hex, the same rendering the audit ledger uses |
| `LocalizedTextKey` | the derived key string, read only |
| absent | `null`, never a sentinel |

An `OpaqueBytes` value is WRITTEN as hex of either case and always RENDERED as lower hex. It carries no
whitespace, no separators and no odd length, and anything else is refused rather than reinterpreted, because
a field an author cannot read is exactly the field a silent reinterpretation ruins.

## What an action's result maps to

| `AdminActionResult` | Status | Body |
|---|---|---|
| `Ok()` | 200 | none |
| `Ok(payload)` | 200 | the payload as JSON |
| `Accepted()` | 202 | none |
| `BadRequest(error)` | 400 | `{ "error": "<message>" }` |
| `BadRequest(payload)` | 400 | the payload as JSON |
| `Conflict(payload)` | 409 | the payload as JSON |

The string `BadRequest` keeps its exact body, one `error` property and nothing else, so every caller written
against it is unaffected by the object overload beside it. The two object arms are what a handler uses when one
sentence cannot carry the answer: a finding list from a validator that accumulates every finding, or the pair of
version numbers an optimistic caller needs after losing a race. A 409 without them was a 500 with no body, which
reads as a server fault rather than as a race the caller resolves by re-reading and retrying.

Every refusal from the ELEVEN mutating catalog actions carries an OBJECT body rather than a bare string, so
one console parser reads all of them. A 400 is `{ error, reason, findingCount, findings[] }`, with `findings`
empty when the refusal is about the REQUEST rather than about the content. A 409 carries `error`, `reason` and
whatever the race needs: a stale publish adds `expectedBaseVersion` and `actualBaseVersion`, a draft a publish
is holding adds a `remedy`, text state that changed under a discard or a commit adds a `remedy` under
`text-state-mismatch`, a draft that is not the reviewed one adds a `remedy` under `frozen-draft-changed`, and a
blocked rollback adds `code`, `blockedByRules[]` and a `remedy`.

The legacy `ContentAuthoringException.Reason` token controls this HTTP projection. Adding `Refusal`
does not change a status, detail, remedy or payload shape, and a consumer-built exception with a null enum
keeps the same mapping. `publish-in-progress`, `edit-target-collision`, `text-state-mismatch`,
`frozen-draft-changed` and `draft-open` map to 409 in the shared refusal adapter. Other tokens map to 400 there, with a null token
rendered as `malformed-request`. Action-specific conflict bodies still carry their existing context.
Text reads likewise recognize the legacy `text-provenance-unknown` and `text-operation-unavailable`
tokens as unknown text rather than an empty snapshot, whether or not the exception carries an enum.
Other refusals propagate unchanged.

An escaped unpaired UTF-16 surrogate in a catalog string member is a 400 naming the member, rather than
a server fault. Request-level strings such as `operator` and `note` use `malformed-request`. Row edit
members and `OpaqueBytes` values use `content-edit-refused` with `KEC0004`, or `KEC0041` for `forkKey`
and `flagField`, matching their wrong-kind refusals. Text edits retain `text-bounds` for an unreadable
`value` and `KEC0004` for target members. Read filters retain the `{ error }` response below. A valid
surrogate pair decodes normally, then follows the member's existing rules, including hex for opaque bytes.

Each rollback blocker names its row through `type` and `fromId`. Its `kind` carries the matching rule's
actual name, normally `Retired`. If the provider's baseline has no matching rule, `kind` is JSON null and
both `sequence` and `introducedIn` are 0. The row still blocks the rollback.

The frozen-draft remedy first tells the operator to wait for the publisher and read the draft again. If the
publisher process died before commit, the marker is indistinguishable from a live publisher's marker. After
confirming no publisher is live, a host can call `IContentAuthoringStore.ClearDraftFreezeAsync` to release the
marker and preserve every pending edit, letting the operator continue editing or intentionally discard the
draft. Run `catalog-publish` only when the current draft is intentionally ready to publish. Neither
`catalog-edit` nor `catalog-discard` clears the marker as a side effect.

**The FIVE reads answer `{ error }` instead**, which is spec 10.2 and not an oversight: a read refuses for one
reason at a time, an unknown type key or a page argument out of range, and there is no finding list to carry.
A console that parses both shapes reads `error` from either.

An unknown action name is a 404 from the action lookup. The 501 arms belong to the four built-in routes
(`/accounts`, `/bans`, `/ban`, `/unban`), each gated on a `ServerAdmin` capability flag, so no registered action
ever returns one.

Routes (under `/admin`, all require `Authorization: Bearer <token>`): `GET /online`, `POST /teleport`, `POST /kick`,
`POST /broadcast`, `GET /accounts?prefix=`, `GET /bans`, `POST /ban`, `POST /unban`, `GET /actions` (lists registered
action names), `GET /actions/{name}` (dispatches with a null payload), `POST /actions/{name}` (dispatches with an
optional JSON body, an absent, empty, whitespace-only, or JSON-null body all reaching the handler as null).

`GET /accounts` lists the world store's persisted keys (`IEnumerableWorldStore`), which answer who has state, not who
may sign in. A game on the sign-in account registry (`KhaozEngine.Accounts`) passes its `AccountBanStore` as the ban
store, so `POST /ban` and `POST /unban` write the account row the sign-in exchange reads, and a ban or an unban
naming a subject with no account is a 400 that does not echo the subject.

An action registered with `mutating: true` is POST ONLY: the GET route answers 405 with `Allow: POST` and
never reaches the handler. Without it a destructive action with no required body is reachable by any GET a
browser address bar, a link preview or a crawler makes unasked. The flag defaults to false, so an action that
says nothing keeps the old behaviour. See
`docs/USING-KHAOZENGINE.md` ("Server administration").
