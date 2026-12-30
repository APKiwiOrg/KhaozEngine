# KhaozEngine.Catalog.SqlServer

SQL Server and Azure SQL `IContentAuthoringStore` backend over `Microsoft.Data.SqlClient`. The production and
shared-authoring store for the content catalog. Opt-in: it is in no umbrella, and a game client never links it,
because the read side is `KhaozEngine.Catalog` and takes no database dependency at all.

It uses parameterized async ADO.NET with `@name` parameters and no ORM.

```csharp
using KhaozEngine.Catalog.SqlServer;

var store = new SqlServerContentAuthoringStore(
    "Server=.;Database=catalog;Integrated Security=true;TrustServerCertificate=true",
    registry,
    packStore);

await store.InitializeAsync(ContentAuthoringSchemaMode.ValidateOnly);

ContentDraft draft = await store.ApplyEditsAsync(
    [ContentEdit.Add(itemType, new ContentKey("iron_sword"), fields)],
    actor: "admin-endpoint",
    operatorId: "oid:8f2c",
    note: "autumn pass");

ContentPublishResult published = await store.PublishAsync(
    new ContentPublishRequest("admin-endpoint", "oid:8f2c", "autumn pass", expectedBaseVersion: 0) { ExpectedDraftHash = draft.Hash });
```

The constructor opens nothing and touches no schema: that is `InitializeAsync`, because whether a database
carrying no catalog table may be created into is the caller's decision. There is nothing to dispose, because
the store holds no connection between calls.

Guarded operator pins use `IContentVersionSelectionStore.TrySetPinnedVersionAsync` to confirm the
checked catalog epoch, active version and pin in the same transaction as the pin and audit write.
Trusted `SetPinnedVersionAsync` recovery calls keep their existing semantics.

Store admission and commit failures carry `ContentAuthoringException.Refusal` with the same members and
identifier sets as the in-memory and SQLite stores. See the shared
[store refusal table](../KhaozEngine.Catalog.Authoring/README.md#store-admission-and-confirmation-refusals).
Legacy string `Reason` tokens, `Type`, `Id` and `Findings` retain their meanings. Metadata absence uses
`SchemaMetadataMissing`, a non-null stored scalar of the wrong CLR type uses `StoredScalarTypeMismatch`,
and registry pairing conflicts use `TypeIdentityMismatch` with the full persisted Int64 `StoredTypeId`.
`DraftRowDisappeared` and `StoredEditOperationUnknown` identify malformed persisted inputs or host-trigger
effects, which DDL validation does not exclude.

SQL Server's insert-identity guards use `DraftEditIdentityMissing` (`Type`, `Id`) and
`FamilyIdentityMissing` (`Type`, `FamilyKey`). An `INSTEAD OF INSERT` trigger can suppress a row and leave
`SCOPE_IDENTITY()` null, so these are input refusals. The identity is read through a bigint output
parameter, so result sets from an `AFTER INSERT` trigger cannot redirect family blocks or edit fields.
A contention refusal uses `TransactionContended`
with the typed `SqlErrorNumber` (1205, 3960 or -2). Its legacy token remains `base-version-moved`, so existing
409 handling keeps working. No provider message is parsed.

Operator imports support `IContentPolicyImportStore.ImportWithPolicyAsync` with a required-policy
`ContentPolicyImportRequest`. The host's admin registration binds the policy and the existing frozen
publisher enforces it. Trusted `ImportBundleAsync` and `ImportTextBundleAsync` calls keep their existing
behavior. See the [consumer policy contract](../KhaozEngine.Catalog.Authoring/README.md#consumer-operator-publication-policy).

## The schema, and its two modes

Nineteen tables: `catalog_metadata`, `catalog_type`, `catalog_version`, `catalog_row`, `catalog_row_field`,
`catalog_family`, `catalog_family_block`, `catalog_id_high_water`, `catalog_draft`, `catalog_draft_edit`,
`catalog_draft_edit_field`, `catalog_audit`, `catalog_remap_rule`, `catalog_chunk`, `catalog_content_upgrade`,
`catalog_draft_text_edit`, `catalog_draft_text_language`, `catalog_text` and `catalog_text_chunk`, shipped as the
embedded resource `CatalogSchemaV4.sql`. The first fourteen are version 1, the ledger is what version 2 adds,
version 3 adds the row time columns, and version 4 adds the four text tables. Every key column is
`nvarchar(N) COLLATE Latin1_General_100_BIN2`, because
content keys compare ordinally and never case insensitively, and a SQL Server database default usually is case
insensitive. Every size cap is a `CHECK`, `LEN` for text and `DATALENGTH` for binary, and every foreign key is
declared, so a row can never point at a version that does not exist.

**Every constraint is named**, `ck_<table>_<what>`, `pk_<table>`, `fk_<table>_<what>`, `df_<table>_<column>`.
Validation compares NAMES against `sys.tables`, `sys.indexes`, `sys.check_constraints`, `sys.foreign_keys`
and `sys.default_constraints`, so an unnamed constraint (SQL Server would generate a per-database name for it)
could not be verified at all.

**Every parameter carries its column's SQL type.** A write binds through the binder named for the column
(`BindInt`, `BindBigInt`, `BindText`, `BindLargeText`, `BindBlob`, `BindTime`) rather than letting SqlClient
read a type off the value, because a null value has no type to read and SqlClient falls back to `nvarchar` for
it. SQL Server refuses nvarchar into `varbinary(max)` outright, so an absent field payload could not be written
at all, and the conversions it does allow are implicit and silent. `SqlServerCatalogParameterTypeTests` cross
checks every binding in the provider against the embedded DDL, with no instance needed.

`ContentAuthoringSchemaMode.AutoCreate` creates the schema when the database carries no catalog table and then
validates it, under an exclusive application lock inside one transaction, so two hosts starting at once do not
race. `ContentAuthoringSchemaMode.ValidateOnly` refuses an empty or mismatched database rather than creating
anything, which is what a production host sets so a typo in a connection string cannot silently create a second
empty catalog and serve it. A mismatch throws `ContentAuthoringException` with reason `schema-mismatch`, naming
the object and the migration `catalog-v4-text-authoring`. Structured `Refusal` and identifier members follow
the shared [durable schema and reset table](../KhaozEngine.Catalog.Authoring/README.md#durable-schema-and-reset-refusals).
`SchemaMissing` carries `RequiredMigration`. `SchemaVersionUnsupported` carries `ActualVersion`, owned
`SupportedVersions` (currently `[4]`) and that migration. An absent metadata row or NULL required scalar uses
`SchemaValidationMetadataMissing`. A noninteger schema version uses `SchemaVersionMalformed` with
`MetadataType` and the migration, without copying the stored value.

Only SQL Server errors 207 and 208 from a
schema read become the unreadable mismatch. Lock timeouts, deadlocks, permission failures, cancellations and
failed creates or migrations surface as their original provider or cancellation exception. A translated
`SchemaMetadataUnreadable` keeps `RequiredMigration` and the original `SqlException` as `InnerException`,
including its typed `Number`. A negative `sys.sp_getapplock` result uses `SchemaApplicationLockNotGranted`
with `ReturnCode` and `RequiredMigration`. The same rule covers create, migration and reset.

Schema version 2 adds `catalog_content_upgrade`, the content upgrade ledger behind `IContentUpgradeLedger`. An
applied ledger row is written inside the publish commit, so a duplicate upgrade id refuses the whole publish.
`OpenUpgradeDraftAsync` locks the place of the draft row before it checks anything, so of two openers one waits and is
refused with `draft-open`.

Schema version 3 gives every catalog table a row creation time and every table whose rows change an update time,
as nullable `datetimeoffset(7)` columns named `created_at_utc` and `updated_at_utc`. A column that already is the
insert time serves as the creation time with no twin: `catalog_version.published_at_utc`,
`catalog_audit.occurred_at_utc`, `catalog_content_upgrade.recorded_at_utc` and `catalog_draft.opened_at_utc`.
`catalog_draft_edit.edited_at_utc` is rewritten by every re-edit, so it is that table's update time. The store sets
each time in the statement that writes the row. The rows a publish writes carry the version's publish time, and a
type sync, an id mark or a draft write that changes no stored value moves no update time. Validation checks every
time column's type and nullability as well as the object names. `SchemaObjectMissing` and
`SchemaObjectUnexpected` carry `ExpectedVersion`, `RequiredMigration` and `ObjectName` as `kind:name`,
for example `index:catalog_row.ix_catalog_row_live`. A row time column retains the raw shape entry,
such as `row time column:catalog_row.created_at_utc|datetimeoffset|3|NULL`, so a wrong scale remains
distinguishable without reading exception prose.

Schema version 4 adds catalog text authoring. `catalog_draft_text_edit` holds the open draft's text intents, one
per canonical target in first-applied order, and `catalog_draft_text_language` its language introductions.
`catalog_text` holds temporal values like `catalog_row`, with one live revision per string, and
`catalog_text_chunk` is each committed version's complete language record, canonical identity, wire spelling and
chunk hash, empty languages included. `catalog_audit.language_tag` is a nullable language on a text audit row,
and `catalog_version.text_snapshot_complete` is a nullable completeness flag every new commit sets. Values are
`nvarchar(max)` under `Latin1_General_100_BIN2` with no length `CHECK`, because their bound is strict UTF-8 bytes,
which neither `LEN` nor `DATALENGTH` measures, so the store enforces it before any statement. Every language
column also checks that it holds only ASCII letters, digits and hyphens. The new tables' time columns are NOT
NULL, because they start empty.

`CatalogSchemaV4.sql` is what a fresh create runs, so a new database is version 4 directly, and
`CatalogSchemaV1.sql`, `CatalogSchemaV2.sql` and `CatalogSchemaV3.sql` ship beside it as the operator's record of
the shapes the migrations move. An older database opened under `AutoCreate` is migrated behind the same
application lock the create takes, version 1 through versions 2 and 3 to version 4 in one open, each step one
transaction. Version 1 to 2 adds the ledger table and changes nothing else. Migration
`catalog-v3-row-timestamps` adds the time columns, each add guarded by `COL_LENGTH`, backfills, and moves the version last. A legacy row gets an exact time or NULL.
`catalog_row`, `catalog_row_field`, `catalog_chunk` and `catalog_remap_rule` take the publish time of the version
that wrote them, a closed row's update time is the publish time of the version that replaced it, and every other
new column stays NULL, because nothing records when a family, a block, a mark, a draft or an edit was written. The
backfill rewrites those four tables whole, and each migration statement runs under the schema's fixed 60-second
command timeout. Migration `catalog-v4-text-authoring` creates the four empty text tables and their indexes from
the very statements `CatalogSchemaV4.sql` declares, adds the two nullable columns with their named checks and
moves the version last. It writes no text, no language and no completeness, so a legacy version's completeness
stays NULL, which means unknown: it reads as text free only on a read-only proof that its manifests named no
language, and is refused with `text-provenance-unknown` otherwise. Under either validation mode a version 1, 2 or 3
database is refused instead, naming the migration, so a hosted catalog runs its schema migration step, one
`AutoCreate` open under the migration credential, before a `ValidateOnly` server on this version starts. An older
engine refuses a version 4 database, so rolling back past this upgrade needs a restore.

`InitializeAsync` under `AutoCreate` or `ValidateOnly` also synchronizes the registry into `catalog_type`
in a Serializable transaction using `MERGE WITH (HOLDLOCK)`. It inserts new registrations and refreshes
changed chunk slots, default visibility and id ceilings. Changed settings move the row's update time.
A rename and a reassignment are refused because either one repoints stored rows.

For a hosted upgrade preview, open with `ContentAuthoringSchemaMode.ValidateOnlyWithoutTypeSync`.
It validates the existing schema and checks stored type id/key compatibility using reads only, with
no create, migration, registration write or row time change. It takes no type synchronization transaction
or `HOLDLOCK`. New registrations and changed nonidentity settings are accepted without storing them.
`ExportBundleAsync` and upgrade previews use the stored type settings and omit registrations absent from
`catalog_type`. Field schemas still come from this build's registry, so each stored type being exported
must be registered.

This mode governs initialization only and does not disable later writes. `ReadPublishBaselineAsync`
can clear a stale draft freeze. Use `ExportBundleAsync` or `ContentUpgradeRunner.RunAsync` in `Preview`
mode for the read-only preview, then reopen with `ValidateOnly` or `AutoCreate` for an apply or authoring
host. Ordinary reads can still wait on a database lock held by another writer.

## Replacing the catalog: `SqlServerCatalogReset`

A game that ships its client content pack inside the client build cuts that pack from a fresh store, so the
pack is always content version 1. The connect door compares the version NUMBER as well as the manifest hash,
and the number is inside the hashed manifest, so such a game cannot publish its server store forward to
version 2. It has to REPLACE the store from its committed bundle on every content release, and
`ImportBundleAsync` refuses a store that has published anything, or an open draft holding any row, text or
language work. Pending work reports `DraftOpen` and `draft-open` before staging and leaves the draft unchanged.
An open draft without work does not block. Staging freezes the imported draft in the same transaction.
Rival draft changes refuse with `PublishInProgress` and `publish-in-progress` until commit or failure reset.
A failure after commit preserves the version and any later draft. `SqlServerCatalogReset` is the way back to an
importable store.

```csharp
ContentCatalogResetResult reset = await SqlServerCatalogReset.ResetAsync(
    migrationConnectionString,
    actor: "release-runner",
    operatorId: "oid:8f2c",
    note: "autumn pass",
    force: false);

Console.WriteLine(reset.Summary);          // one operator line, also filed in the new catalog_audit

var store = new SqlServerContentAuthoringStore(connectionString, registry, packStore);
await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
await store.ImportBundleAsync(bundle, "release-runner", "oid:8f2c", "autumn pass");   // version 1 again
```

It drops every catalog object and recreates the schema from the same embedded DDL the initializer creates
from, in ONE transaction. Either the catalog is replaced or it is exactly as it stood, which matters because
a half-dropped catalog refuses the next open outright: the initializer creates only when it counts zero
catalog tables and validates every object by name otherwise.

**The drop names the schema's own INVENTORY, not a name pattern.** It is the same set
`SqlServerCatalogSchemaDriftTests` pins against `CatalogSchemaV4.sql`, intersected with what `sys.tables`
holds, so a table added to the schema is dropped without anyone having to remember it here and a table this
build does not declare is never touched. A pattern could not do that job: a host table named
`catalog_overrides_by_host` matches every name rule an engine could write while belonging to nobody here. Keep
whatever tables you like in the same database. The reset destroys exactly the tables the schema declares. A
host table whose name really starts with `catalog_` survives a reset like any other, but the store's own open
refuses it as an object the schema does not declare, so keep host tables outside that prefix.

**A host foreign key INTO the catalog fails the reset.** SQL Server refuses to drop a table any foreign key
references, whatever the key's delete action, so the reset fails with SQL error 3726 and rolls back as a whole,
leaving the catalog and the host's rows exactly as they stood. The SQLite reset refuses the same host shape
before it drops anything, because there a drop would fire the key's action. Keep host references to the
catalog out of foreign keys.

Drop and recreate rather than `DELETE`, because a delete leaves the `IDENTITY` marks on `catalog_family`,
`catalog_draft_edit`, `catalog_audit`, `catalog_draft_text_edit` and `catalog_draft_text_language` where they
stood, and the next family created after a reimport would land above the bundle's ids.

It is a separate type taking its own connection string rather than a member on `IContentAuthoringStore`,
because a reset is DDL and the everyday authoring path is DML. A production application login should not hold
DDL at all, so the reset runs under the migration credential and the authoring seam keeps the surface it had.

An open draft is refused with reason `draft-open`, because the reset would destroy unpublished authoring with
nothing left afterwards that says what it held. Pass `force: true` to take it anyway.

**A database carrying NONE of the schema's tables is not an error.** The reset creates the schema through the
same script, in the same transaction, with the same audit row, and returns a result saying nothing stood. The
scripted release path is reset then import, so the first release against a new database takes that branch
rather than being refused for a migration that exists only as this script.

**A database carrying SOME of them is a half-finished deletion**, which no store can open and no read can
describe. Without `force` it is refused with reason `catalog-partial` and a sentence naming the remedy. With
`force` the reset drops what is left, recreates the schema and returns a result whose `PriorState` is
`Unreadable`, because there is nothing truthful it can put in the version and the hashes. What stood is
still dropped, and the summary says so. A catalog whose schema version cannot be read, because its metadata
row is gone, is the same case whatever stands, every table included: refused under `catalog-partial` without
`force` and repaired with it.

**The schema version decides the rest, whenever it can be read.** A catalog at an OLDER schema version than
this build writes is reset like any other and comes back at this build's version, because the recreate runs
this build's script. A whole version 1 catalog, without the `catalog_content_upgrade` table version 2 added, is a
whole catalog rather than a partial one and needs no `force`, and neither does a version 2 catalog, which lacks
only the version 3 columns, or a version 3 catalog, which lacks only the version 4 tables and columns. A catalog at a NEWER schema version is refused with `schema-mismatch` before anything is dropped, force
or no force, because recreating an older schema over it would move the database backwards. The refusal names the
remedy, which is a reset from a build that writes that version. The result carries both numbers,
`PriorSchemaVersion` and `SchemaVersion`, and `reset.Summary` says both.

Reset uses the same structured members as SQLite for the same rules. `ResetTablesPartial` carries
`StandingTableCount`, `ExpectedTableCount` (19), `ActualVersion` and `ForceRequired`. An unreadable version
uses `ResetVersionUnreadable` with the same counts and force requirement and no version. `ResetVersionNewer`
carries `ActualVersion` and inclusive `MaximumVersion` (4). `ResetDraftOpen` carries `DraftCount`.

Required reset scalars missing or NULL use `SchemaValidationMetadataMissing` and `RequiredMigration`.
A non-null scalar with the wrong CLR type uses `StoredScalarTypeMismatch` with `ExpectedScalarType` and
`ActualScalarType`. Even after recreation these are input checks. A host database DDL trigger can reshape
the new metadata table and install a trigger that alters or suppresses its seed. The reset rolls back the
drops, recreation and host trigger writes together on refusal.

`actor`, `operatorId` and `note` are checked against the caps `dbo.catalog_audit` declares (1 to 128, 128 and
1024 characters) BEFORE the transaction opens, and an argument outside them is an `ArgumentException` with
nothing dropped. The insert that would otherwise catch it is the reset's LAST statement. The lengths are
measured the way `LEN` measures them, which ignores trailing spaces.

**The store epoch is NEW.** The recreate mints one, the same as a first create, and that is deliberate: a
reset store shares no history with the one it replaced, so a durable page stamped against the old epoch must
not be taken for a page of this one.

**The reset writes one audit row and it is the first row in the new store.** `catalog_audit` is dropped with
everything else, so the reset cannot record itself in the old one. The table carries no foreign key to
`catalog_version` and defaults every target column, so a row naming no version is a shape the schema already
accepts. It holds the action `reset`, the actor, the operator, the note, and `reset.Summary` in
`before_value`.

**The pack store is NOT touched.** The reset knows nothing about a pack root, and a pack root left
standing under a replaced catalog still holds a `versions/<n>` pointer naming the manifest of the content that
was there before. A caller that replaces content at the same version number must therefore CLEAR its pack
root or REBUILD it. The import that follows a reset overwrites the pointer only in the pack store it was handed,
so any other root a server boots from keeps the old one. `ContentPackRebuild.RunAsync` writes one published
version's whole pack out of the store's own rows and rules, verified against the manifest digests the version
row records. Do not leave that to the boot to notice.
`ContentCatalogResetResult` carries the ACTIVE version's server and client manifest hashes, read before the
drop, so a caller can tell an old pack root from a new one. No version row holds them after the reset, and the
reset's own audit row files them in `before_value` as part of `reset.Summary`. A store pinned below its active
version served the pin, which the result does not report.

## What the tables hold, and what they do not

A row is TEMPORAL: `catalog_row` carries one row per row VERSION, with `valid_from_version` and a nullable
`replaced_in_version`, so "what did item 12 look like at version 40" is a query rather than an audit replay.
Its values live one per field in `catalog_row_field`, which is what makes the audit and the diff field level.

The store implements the optional `IContentVersionRowSource` capability. `ReadVersionRowsAsync` uses the
shared revision reader's two queries to read every registered type at one version, without paging. Stored
types outside the provider registry are omitted before their fields and rows are decoded. The read includes
retired rows and historical revision metadata, ordered by type id then definition id. Version 0 resolves the
active published version with one additional metadata read and ignores the open draft and operator pin.

The encoded row blob is NOT stored. It is computed at publish through the type's codec, and the only thing
persisted about it is the chunk hash in `catalog_chunk`, one row per side, because a type with a server-only
field encodes two different runs of bytes for one id range.

`catalog_remap_rule` is append only. There is no `UPDATE` and no `DELETE` for it anywhere in this package, and
no delete-guard trigger standing in for one: that guard exists to permit a retention sweep and there is no
retention sweep here.

## Catalog text

The store implements `IContentTextAuthoringStore`, so it applies row and text changes atomically, publishes one
`KECT` chunk per declared language, reads an exact version's text, discards an expected draft atomically, imports
and exports format 2 bundles, rolls rows and text back together and rebuilds a version's text chunks. A commit
writes the text revisions, every language mapping and the version's completeness in the same Serializable
transaction as its rows. Text keys compare ordinally under the binary collation. The row-only routes refuse with
`text-unrepresented` rather than drop text the store holds. `KhaozEngine.Catalog.Authoring/README.md` documents
the contract.

## Concurrency, and what a contended write looks like

A fresh pooled `SqlConnection` per call, no in-process semaphore. The SQLite backend serializes in process
behind one held connection, which is correct for the single-node case it exists for. This backend exists for
the shared case, where the second console is in another process, so the database does the serializing instead:
every write runs in an `IsolationLevel.Serializable` transaction.

Every transaction that writes the draft, and the one that sets the version hold, locks the draft's row first with
`UPDLOCK, HOLDLOCK`, whether or not a draft is open. The second one waits there and then works on what the first one
left. Without that order both read under shared locks and each keeps the other from writing, so SQL Server ends one of
them as a deadlock victim, which can be the publish. An edit that arrives while step 10 is running waits for it and
opens a new draft on the new version. A wait that outlasts the command timeout is a `TransactionContended` with
`SqlErrorNumber` -2 and nothing written. Reads take no place in the line, so a diff or a dry run waits for step 10
only at its end, once the draft is deleted.

A publish writes every pack file first, at content-addressed names nothing references yet, and then commits ONE
transaction: the version row, every row close and insert, every appended rule, every chunk row, every audit
row, the draft delete, and the active pointer LAST. The pack's version pointer is written after those
statements and before the commit, so only the publisher that won the version writes it. A crash at any moment
leaves either the old version or the new one and never a torn one. Inside that transaction the commit RE-READS the highest published version and
refuses a plan whose base moved, with reason `base-version-moved`.

`GetOpenDraftAsync` runs outside a transaction. It reads the draft's row again after the edits and starts over when the
row changed or went, so a draft that another session just removed never comes back without its edits. A lock held from
the row to the edits would deadlock with a commit, which deletes the edits first.

Serializable covers step 10 alone, so what holds the DRAFT across steps 1 to 10 is a durable marker instead:
step 1 writes `catalog_draft.frozen_for_base_version`, and `ApplyEditsAsync` and `DiscardDraftAsync` refuse
while it stands, with reason `publish-in-progress`. The publish clears it on every exit path but one, a failed
first publish onto an empty catalog that found it standing. A marker naming a version the database has moved
past was left by an older server, and the next baseline read clears it. A marker naming the current version
may belong to a live publisher or one that died before commit, so draft writes never clear it. After proving
no publisher is live, call
`IContentAuthoringStore.ClearDraftFreezeAsync` from a host recovery path to release the marker and preserve
every pending edit, so editing or an intentional discard can continue. Run `catalog-publish` only when the
current draft is intentionally ready to publish. Step 10 confirms the marker
and the edits step 1 froze before it writes anything, and refuses a draft that changed.

**A serialization failure keeps that legacy reason token.** SQL error 1205 (deadlock victim) and 3960
(snapshot update conflict), and a wait for another draft writer past the command timeout, have the same remedy as a moved base: nothing was written, so re-read the baseline
and prepare again. The structured refusal is TransactionContended with SqlErrorNumber, since the provider
knows which SQL rule refused the transaction but no expected or actual version pair.

## Ids

`catalog_id_high_water` carries `reserved_through` and `issued_through` per type. A range is reserved durably
BEFORE any id in it is issued, in its own transaction, so a crash can skip ids that were never issued and can
never reissue one. Reserving a family block advances the type's issued mark to the block top in the same
transaction as the block insert, which is what keeps the plain counter from walking under the block.
Family allocation locks the block cursor and checks the remaining type and id range for published rows.
This advances stale cursors left by older direct imports in the same transaction that takes the next id.

`CreateFamilyAsync` writes the family, its first block, both high-water marks and the `family-create` audit
in one Serializable transaction. It locks the type's high-water row before the family reads and writes.
An audit failure rolls them all back, and a retry reserves the same initial definition id range. SQL Server
may consume a family or audit identity on rollback. Later block reservations keep their separate
reserve-before-issue commits.

`catalog_family.family_id` and `catalog_draft_edit.edit_ordinal` are `IDENTITY(1,1)`. The only place identity is
turned off is the family restore inside a bundle import, which keeps the bundle's own family ids so a row's
family membership survives the import.

## Permissions

`AutoCreate` needs DDL rights plus `EXECUTE` on `sys.sp_getapplock`. `ValidateOnly` needs only `SELECT` on the
`sys` catalog views plus the ordinary read and write rights on the nineteen tables, which is what a production
application login should have.

`ValidateOnlyWithoutTypeSync` initialization and upgrade preview need metadata visibility plus `SELECT`
on the catalog tables. They need no DDL, type synchronization or write permission. The mode does not
grant permission for other store operations.

`SqlServerCatalogReset.ResetAsync` needs DDL rights plus `EXECUTE` on both `sys.sp_executesql` and
`sys.sp_getapplock`, so give it the migration credential rather than the application login. It takes the SAME
exclusive application lock the schema create takes, on the same resource name, as the first statement of its
transaction, and so do the migrations. A lock one side holds and the other does not is not a lock:
without it a reset could drop every catalog table while a starting host was half way through creating or
migrating them. The schema modification locks each
statement takes for itself do not cover that, because they serialize one statement at a time and not the
sequence.

## Testing this backend

The engine's provider conformance suite and its publish crash-safety facts run against this backend only when
the environment variable `KE_CATALOG_SQLSERVER` holds a reachable connection string. The `catalog-sqlserver` CI job
sets it against a SQL Server 2022 service on tags, manual runs and pushes that touch the catalog, and fails unless
every selected test executed. Elsewhere they skip, so point the variable at a throwaway database before trusting a
local change to this package.

For a dev, test or single-node deployment use `KhaozEngine.Catalog.Sqlite` against the same
`IContentAuthoringStore` contract.
