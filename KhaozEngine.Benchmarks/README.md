# KhaozEngine.Benchmarks - server-tick benchmark (jobs-0/1/2 + the jobs-3 gate)

A headless, repeatable benchmark of **one server tick** across a matrix of (cells `C`, entities/cell `E`,
systems `S`), of the parallel-job-system program.
jobs-0 established the **single-threaded baseline** every later layer must move; jobs-1 added parallel cell ticks (the
**cell axis**), so each regime is run **inline and with cells fanned across cores**; jobs-2 added the **entities axis**,
shown in a dedicated section where one hot cell's system fans its entity rows across cores via `World.ParallelForEach`.
The `--gate` run is jobs-3's **decision tool**: it measured whether a system scheduler (the *systems axis*) was worth
building, and the answer was no (see "jobs-3 gate" below). The program is complete at layer 2.
Without the benchmark we'd optimize blind, so it landed first.

Not a shipped package (`IsPackable=false`) and not on the engine version line. The timing loop only runs via
`dotnet run`. Default engine CI keeps this server-tick timing loop out of its test path. The harness's deterministic
and structural behaviour *is* covered by `KhaozEngine.Server.Tests/Benchmarks/ServerTickBenchmarkTests.cs`, which run in CI.

## What it measures

The real owned-tick path: `ShardHost.Tick` -> every `CellSim.Tick` -> `FixedTickHost.Advance` -> `World.Update`,
running `S` trivial per-row-pure systems (`IntegratePositionSystem`: `pos += vel * dt`) over `E` entities in each of
`C` cells. One server tick is `O(S·N)` work, `N = C·E`. Ghosting / handoff / snapshotting are never invoked - this
is the pure owned simulation cost.

Population is seeded (`DeterministicRng`), built in a fixed order, so re-running a config is bit-identical and its
timings are stable. Warmup ticks are excluded; per-tick wall-clock divides elapsed time by the ticks **actually**
produced, so float accumulator drift can't skew it.

## Run it

```bash
# full matrix (N = 65,536 per regime; a few seconds in Release)
dotnet run --project KhaozEngine.Benchmarks -c Release

# fast smoke (smaller N, fewer ticks; sub-second)
dotnet run --project KhaozEngine.Benchmarks -c Release -- --quick

# jobs-3 gate: should we build a system scheduler? (runs alone, prints a verdict)
dotnet run --project KhaozEngine.Benchmarks -c Release -- --gate

# replication-hotpath jobs-1 matrix only (runs alone, no cell/entities/ownership-lookup sections)
dotnet run --project KhaozEngine.Benchmarks -c Release -- --replication

# one 960x540 quality 70 JpegWriter encode, mean and p95 over 200 runs (runs alone)
dotnet run --project KhaozEngine.Benchmarks -c Release -- --jpeg
```

Always run in `-c Release`. Debug numbers are not representative.

## Read it

Each regime is run twice - inline (`SingleThreadedJobScheduler`) and across cores (`ThreadPoolJobScheduler`):

```
regime                   C         E           N   S   inline ms      par ms  speedup   par entities/sec
--------------------------------------------------------------------------------------------------------
many small cells      1024        64       65536   4       2.970       0.284   10.46x        230,866,242
one hot cell             1     65536       65536   4       0.442       0.446    0.99x        147,031,538
mid (8x8 cells)         64      1024       65536   4       0.486       0.119    4.07x        548,808,776
```

(Representative 12-core run; absolute numbers vary by machine.)

- **inline ms** - mean wall-clock for one single-threaded server tick. The jobs-0 baseline.
- **par ms** - same tick with cells fanned across cores (`ShardHost.Scheduler = new ThreadPoolJobScheduler()`).
- **speedup** - `inline ms / par ms`. Scales ~linearly with cores **up to the cell count**.
- **par entities/sec** - parallel throughput (`N` per tick / per-tick seconds).

The three regimes are the shapes the program's big-O table distinguishes, held at **equal N**. **Many small cells**
(C >> cores) is the dominant MMO shape and the one parallel cell ticks speeds up most (near-linear in cores).
**One hot cell** (C=1) can't be split by the cell axis at all (~1x) - that is the **entities axis** (jobs-2), in its
own section below. **Mid** lands in between.

### Entities axis (jobs-2)

After the cell-axis table the benchmark prints a second section (`EntitiesAxisBenchmark`): one hot `World` of `E`
entities - the single-cell case the cell axis **can't** split - with its dominant pass run single-threaded
(`World.ForEach`) versus fanned across cores (`World.ParallelForEach`). It **sweeps the per-row work** because that is
the whole story: a fork/join has a fixed cost, so over trivial per-row work the dispatch overhead dominates and the
parallel pass loses; as the per-row compute grows toward what a real hot system does, it amortizes the fork/join and
scales toward ~P×.

```
entities axis - one hot World (E=65536), ForEach vs ParallelForEach, sweeping per-row work (jobs-2)
    work/row    ForEach ms        Par ms    speedup   par entities/sec
-----------------------------------------------------------------------
           1         0.170         0.524      0.32x        125,057,167
           8         0.346         0.542      0.64x        120,804,429
          32         1.694         0.326      5.20x        201,269,399
         128        12.502         1.868      6.69x         35,090,525
         512        64.505         8.661      7.45x          7,566,443
```

(Representative 12-core run; absolute numbers vary by machine. The **speedup curve** is the result.)

- **work/row** - times the integrate inner-loop is repeated per entity, a proxy for how heavy the hot system is.
- **ForEach ms** / **Par ms** - mean wall-clock of one pass over all `E` entities, single-threaded vs across cores.
- **speedup** - `ForEach ms / Par ms`. Below ~1x for trivial work (fork/join-bound), crossing 1x and climbing toward
  ~P× as per-row work grows. This is the ceiling parallel cell ticks (`~1x` for one cell) cannot reach: the entities
  axis splits a single hot system's rows across cores, so even a degenerate single-cell load uses every core - **once
  the per-row work clears the fork/join floor**. That caveat is why the benchmark prints the whole curve, not one row.

### Ownership-lookup axis (gap 6)

After the entities axis the benchmark prints a third section (`OwnerLookupBenchmark`): `ShardHost.TryGetOwner` -
the per-player / per-NPC-per-tick owner lookup - timed as the O(1) `netId -> (cell, entity)` index it uses today
against a naive linear owner-scan over the same host (the pre-index behaviour: scan every cell and
`World.ForEach` for the netId). It sweeps the total entity count with the cell count held fixed, so it shows the
index cost stay flat while the naive scan grows linearly - the quadratic-population wall the index removed.

```
ownership-lookup axis - ShardHost.TryGetOwner: O(1) index vs pre-index linear scan, sweeping total entities (gap 6)
N (entities) index ns/lookup  scan ns/lookup   scan/index
----------------------------------------------------------
        4096           130.5         18026.6         138x
       16384           117.1         13293.1         113x
       65536            27.1         42502.0        1570x
      262144            25.2        147964.4        5865x
```

(Representative 12-core run. Absolute numbers vary by machine.)

- **N (entities)** - total owned entities across the grid for that row.
- **index ns/lookup** - mean nanoseconds per `TryGetOwner` call (the O(1) index path).
- **scan ns/lookup** - mean nanoseconds per naive linear owner-scan at the same `N` (sampled at a stride, not every
  netId, to keep the O(N^2) naive path tractable to time, the reported per-lookup cost is unaffected).
- **scan/index** - `scan ns/lookup / index ns/lookup`, how many times slower the naive scan is at that `N`.

**index ns/lookup stays ~constant as `N` grows** (a dictionary hit). **scan ns/lookup grows ~linearly with `N`**.
The per-tick cost is that lookup cost times (players + NPCs), so the index turns an `O(population x entities)`
quadratic into `O(population)`.

### Replication axis (replication-hotpath jobs-1)

After the ownership-lookup axis the benchmark unconditionally runs a fourth section (`ReplicationTickBenchmark`,
matrix from `ReplicationBenchmarkMatrix`): the real `AoiDeltaReplicator` hot path against a populated
`ReplicationRegistry` - `NetId` entities carrying a few replicated components, `C` simulated clients each with an
area-of-interest, movement-heavy steady state (every entity moves every tick, each client acks the previous
tick's snapshot one tick later). The interest grid is rebuilt once per tick and shared across clients, matching
`ShardHost.HomeInterest`'s per-serve-pass cadence inside `ShardedWorldServer`, and the world is captured once per
tick into one consolidated buffer with `(offset, length)` segments (no per-component `byte[]`), so the win being
measured is the shared once-per-tick scan and capture, not a cheaper per-client walk - each client's own
`WriteFor` projection still walks the whole shared capture, filtering by its own interest set.

```
regime                  C       E  comp  per-tick ms    alloc B/tick   gen0/Kt   gen1/Kt   gen2/Kt     wire B/tick
------------------------------------------------------------------------------------------------------------------
C=8  E=4096  comp=1     8    4096     1        5.884       2,427,875     300.0     166.7      66.7          84,598
C=8  E=4096  comp=4     8    4096     4        7.138       2,866,008     333.3     166.7      66.7          83,937
C=8  E=16384 comp=1     8   16384     1       11.211       8,775,216    1100.0     500.0     166.7         342,206
C=64 E=4096  comp=1    64    4096     1        7.095       5,780,610     700.0     266.7     133.3         668,503
C=64 E=16384 comp=1    64   16384     1       34.641      22,161,168    3200.0    1533.3     666.7       2,708,327
C=64 E=16384 comp=4    64   16384     4       43.965      23,813,686    3400.0    1666.7     700.0       2,668,843
```

(Representative 12-core run. Absolute numbers vary by machine. `--replication` runs this matrix alone.)

- **C** / **E** / **comp** - client count, entity count, and replicated components per entity for that row.
- **per-tick ms** - movement + the one shared (interest-grid rebuild + world capture) + every client's own
  (Query + `WriteFor`), mean over the timed ticks.
- **alloc B/tick** - bytes allocated on the benchmark thread per tick (`GC.GetAllocatedBytesForCurrentThread` delta).
- **gen0/1/2 per Kt** - GC collections per 1000 ticks, by generation.
- **wire B/tick** - total bytes `WriteFor` returned, summed across all clients for that tick.

This measures the shared per-tick path only (one interest-grid rebuild plus one world capture per tick, however
many clients read from it), not a from-scratch per-client capture.

### jobs-3 gate (`--gate`): is a system scheduler worth building?

`--gate` (`SystemAxisGate.cs`) is the decision tool for the program's conditional layer 3. It models **one cell with
several distinct systems** - a 4-system Position/Velocity conflict cluster + 3 independent bookkeeping systems, each
declaring a jobs-2 `AccessSet` - and compares the per-cell tick three ways, swept over entity count:

```
 entities    T_seq ms     T_l2 ms      l2 x   T_l3ceil ms      l3 x       verdict
---------------------------------------------------------------------------------
      256       0.414       0.200     2.07x         0.187     2.22x       L3 WINS
     1024       1.611       0.500     3.22x         0.733     2.20x       L2 wins
     4096       3.052       1.724     1.77x         1.679     1.82x       L2/L3 ~tie (noise)
    16384       6.514       2.843     2.29x         3.445     1.89x       L2 wins
    65536      20.250       4.089     4.95x         9.871     2.05x       L2 wins
   262144      80.748      12.624     6.40x        38.961     2.07x       L2 wins
```

- **T_seq** - all systems single-threaded, sequential (today's per-cell tick).
- **T_l2** - each system via `ParallelForEach`, sequential between systems (jobs-2, **shipped**).
- **T_l3ceil** - the most optimistic overlap of the *single-threaded* systems: a list-schedule of each system's measured
  solo cost honouring the `AccessSet` conflict graph on all cores. The best a system scheduler could do alone.

**Verdict: gate not met, layer 3 de-scoped.** Layer 3's overlap is capped at **~2.1×** (the conflict-graph width) and
does not grow with `E`; layer 2 parallelizes *within* a system and scales to **~5-6×**, so for any cell heavy enough to
matter (≥16k) layer 2 already beats the best-possible layer 3 by 2.4-3×. They share the same cores, layer 2 ~reaches
the total-work/P floor, and the only "L3 WINS" rows are a 0.2 ms cell (E=256, the cell axis's job) and fork/join noise
(E=4096). A hot cell's bottleneck is *entities*, which layer 2 already splits across every core. Re-run `--gate` if a
game ever has the opposite shape (many tiny independent systems over few entities).

## Parameterising

`BenchmarkConfig` exposes `GridWidth`/`GridHeight` (-> `C`), `EntitiesPerCell` (`E`), `Systems` (`S`), `WarmupTicks`,
`TimedTicks`, `Seed`, `CellSize`, `TickSeconds`. `BenchmarkMatrix.Default()` is the standard matrix; construct your own
`BenchmarkConfig` and call `ServerTickBenchmark.Run(config, scheduler)` (pass a `ThreadPoolJobScheduler` for the
parallel cell-tick path, or omit for inline) to compare a single point - jobs-1 does exactly this to show its win. For
the entities axis, `EntitiesAxisBenchmark.Measure(entities, workPerRow, warmup, timed, scheduler)` times one hot
`World` both ways at a chosen per-row work.

## Durable mutation journal

The `mmo-mixed-v1` journal workload exercises the real executor and store with seeded MMO-shaped work. The mix
includes inventory changes, bank transfers, atomic two-player trades, selected projection reads, operation replays,
snapshots, and snapshot-only compaction. Compaction passes no prune boundary, so the benchmark never deletes journal
events. Event, projection, result, and snapshot payloads are non-empty and bounded by `--payload-bytes`.

SQLite is the default provider. Pass an absolute `--database` path to keep its file. Every run receives its own
internal stream and operation namespace, so repeating one seed against a retained database measures fresh writes
without colliding with the prior baseline.

SQL Server credentials are accepted only through the named environment variable supplied by `--sql-server-env`.
The connection string never appears in command arguments or result JSON. Its `Initial Catalog` must contain the
dedicated `-journal-benchmark-` marker. The tool rejects other catalogs before opening a provider connection.

### Refusals

An unset or blank named connection variable throws `JournalBenchmarkConfigurationException` with `Reason` set to
`JournalBenchmarkRefusal.ConnectionVariableMissing` or `JournalBenchmarkRefusal.ConnectionVariableBlank`. Its
`SourceName` is the variable name, never its value. A connection whose `Initial Catalog` lacks
`-journal-benchmark-` throws `JournalBenchmarkArgumentException` with `Reason`
`JournalBenchmarkRefusal.DedicatedDatabaseRequired`. Its `RequiredMarker` is `-journal-benchmark-`, and the
refusal never carries the connection string. Both exception `Reason` properties have type
`JournalBenchmarkRefusal`. These are benchmark tooling types outside the packaged engine.

```bash
dotnet run --project KhaozEngine.Benchmarks -c Release -- --journal --operations 10000 --players 1000 --seed 835

dotnet run --project KhaozEngine.Benchmarks -c Release -- --journal-soak --players 1000 --seed 835 --duration-seconds 300 --progress-seconds 10 --database /tmp/khaoz-journal-soak.db

dotnet run --project KhaozEngine.Benchmarks -c Release -- --journal-soak --players 1000 --seed 835 --duration-seconds 300 --sql-server-env KE_SQLSERVER_BENCHMARK_CONNSTRING
```

The benchmark prints one stable JSON result. The soak prints newline-delimited progress records and then the final
result. A soak progress interval must be no greater than its duration. Pass an absolute JSON path through `--output`
to atomically create or safely replace a saved baseline after the run completes. The result records the workload,
seed, players, workers, payload bound, provider, machine, framework, and processor facts. It also reports mutation
throughput, p50, p95 and p99 commit latency, replay, retry, busy and backpressure rates, database bytes when available,
retained event tail length, current projection bytes, compaction lag, allocation per operation, and every integrity
failure counter. It does not encode a universal throughput target. The final JSON is written before the process
returns a failing exit code for any nonzero checksum, duplicate-effect, sequence, or partial-commit counter.

The checked-in SQLite baseline is
`Baselines/journal-sqlite-mmo-mixed-v1-seed835-10000ops.json`.

The baseline's 698.46 operations per second is the offered rate of this mixed workload, not measured SQLite store
capacity. Zero backpressure, busy and retry rates, together with a 1.17 ms p50 commit latency, show that this run
did not measure store saturation.

Reproduce it on the current machine with:

```bash
dotnet run --project KhaozEngine.Benchmarks -c Release -- --journal --operations 10000 --players 1000 --seed 835 --output "$PWD/KhaozEngine.Benchmarks/Baselines/journal-sqlite-mmo-mixed-v1-seed835-10000ops.json"
```

The `--journal-crash-probe` mode is an internal release gate used by the test suite. It accepts an absolute SQLite
database path, operation GUID, and either `before-commit` or `after-commit-before-response`. At the requested internal
provider hook it writes and flushes exactly one `JOURNAL_CHECKPOINT <phase>` line, then waits on standard input so the
parent can kill the process tree and prove recovery.

The `--resident-memory-check` mode checks the reading behind every memory budget against memory of a known size: a live
set, blocks that land in gaps of the large object heap, a region the collector takes back, and nothing at all. It
prints one JSON line per step with the expected and the measured bytes. `ResidentMemoryTests` in Server.Tests runs it in
default CI. It needs a process of its own, because the reading covers the whole process and a test host gives back
memory of earlier tests at any moment.

The `--catalog-crash-probe` mode is the out-of-process half of the content catalog's publish crash safety, spec 15.6.
It runs BOTH roles of the same executable. Run alone it is the harness: for each of the nine `ContentPublishStep`
points it seeds a fresh SQLite catalog and `FileSystemPackStore` in a temp directory, stages one reprice in the open
draft, spawns a child that publishes it, waits for the child's `CATALOG_CHECKPOINT <step>` line, kills the process
tree there, then REOPENS the database under `ValidateOnly` and asserts the three properties: the store is entirely at
the old version or entirely at the new one, every hash any version references is in the pack and readable, and the
retried publish produces the same manifest hash the uninterrupted publish did. One line per step, a summary line, and
a nonzero exit code if any step did not recover.

```bash
dotnet run --project KhaozEngine.Benchmarks -c Release -- --catalog-crash-probe
```

With `--child --root <absolute dir> --pause-at <step>` it is the victim instead, which is what the harness spawns and
never something to run by hand. In-process hooks prove the ORDERING, which the suite in
`KhaozEngine.Catalog.Tests/Publish/PublishCrashSafetyTests.cs` does by throwing from the same hook, and a real kill
proves the DURABILITY: a thrown exception unwinds the stack and lets every connection close run, and a kill does not.

## Item instances (`--items`)

The measurement mode for `docs/design/ITEM-INSTANCES-DESIGN-2026-09-15.md`, which started as that
document's stage 5 proof spike. It measures every one of the thirteen performance budgets in section 16,
plus the "several million instances in memory" scale test its test plan names, against synthetic content at
the owner's scale: 2,000 mods with eight tiers and five tag weights each, 50,000 bases over 300 authored tag
signatures, 20 rarities and 200 rare name words, all built from one seed through `DeterministicRng`.

**Budgets 5 and 9 measure the SHIPPED generator.** `SyntheticContentRows` publishes the synthetic set
through `ContentSnapshotBuilder` into about 207,000 real rows of fourteen types, the instance band's `mod`,
`mod_group`, `mod_tier`, `mod_tier_weight`, `stat_line`, `rarity_rule`, `rarity_weight`, `socket_type`,
`rare_name_word` and `rare_name_word_weight` beside the engine's own `tag`, `stat`, `item` and
`base_socket`. Budget 9 times `ModCandidateTables.Build` over that snapshot and every roll in the run goes
through `ItemGenerator`, so a regression in either one moves a number the mode reports. Two shapes the flat
arrays allowed and a row set cannot: one `(tier, tag)` pair is one weight row rather than two, and a weight
of zero is no row at all. **Budget 6 measures the shipped `ContentStatEvaluator`** over that same snapshot,
so the clamp and the scale it folds against are the published `stat` rows' rather than a constructor default
a spike chose.

The rest of `Items/` is a throwaway but clean implementation of the byte formats the two design documents
define, and nothing else. It is not a package and nothing outside the benchmark references it. It carries
the canonical TLV payload of the contracts document's section 9, container codec version 2 and its 100 slot
pages, the page fragmenter and delta, and the remap rule pass.
Rewiring budgets 1, 2, 3, 4, 8 and 11 onto the shipped commit builder, codec and visibility function is
[#951](https://github.com/APKiwiOrg/KhaozEngine/issues/951). Anything that commits goes through the REAL
journal: `SqliteMutationJournalStore` under `MutationJournalExecutor`, at `JournalLimits.Maximum`, because a
6.9 KB page has to sit against the engine's own projection section cap rather than a benchmark-shaped one.

```bash
# the full matrix, about two minutes in Release, and how the checked-in baseline was produced
dotnet run --project KhaozEngine.Benchmarks -c Release -- --items --seed 915 \
  --output "$PWD/KhaozEngine.Benchmarks/Baselines/items-sqlite-v1-seed915.json"

# reduced matrix: 200 players, 200,000 generations, a 10 second throughput leg, 500,000 scale instances
dotnet run --project KhaozEngine.Benchmarks -c Release -- --items --quick

# one budget at a time, by shrinking the axis that dominates the run
dotnet run --project KhaozEngine.Benchmarks -c Release -- --items --quick --players 50 --generations 50000

# keep the SQLite file rather than deleting it with the run
dotnet run --project KhaozEngine.Benchmarks -c Release -- --items --database /tmp/khaoz-items.db
```

`--players` drives budgets 12 and 13, `--generations` budget 5, and `--crafts` budget 4.
`--resident-players` sets budget 12's players apart from budget 13's. `--seed` picks the content set and
every draw in it. Always `-c Release`.

Five Items option, limit, declared-field, JSON and atomic-output methods and four resident-memory
calibration and regression methods remain in `KhaozEngine.Server.Tests` and gate default engine CI.
The process-memory-sensitive end-to-end quick fact runs separately in
[`tools/Items.Benchmark.Tests`](../tools/Items.Benchmark.Tests/README.md), outside `KhaozEngine.slnx`.
Its free `tooling-validation.yml` suite `items` runs on GitHub-hosted Ubuntu for benchmark tooling,
baseline and shared-input changes, or by explicit dispatch. It requires the named fact to pass in
Release with zero skips in its own test process.

Before publishing or refreshing Items benchmark evidence, require a passing Items acceptance run at
the exact benchmark code commit and record its run URL and code SHA beside that evidence. A baseline
JSON change triggers it automatically. The quick fact validates instrument and workload structure.
The separately authorized benchmark produces actual performance evidence. Validation launches no
full benchmark or load campaign.

**Baseline note: what the spike's deletion moved.** Replacing the spike's own generator with the shipped
one re-baselined seed 915, and the fields it moved are wider than budgets 5 and 9. Every one below is
PAYLOAD DERIVED: those phases encode pages from ROLLED items, so replacing the roll replaced their input.
Budget 3's `budget3PageBytesGeneratedRares` and `budget3GeneratedEntryMeanBytes`. Budget 10's
`budget10ReferenceIdsVisited` and `budget10LoadWithRewritesAllocatedBytes`. Budget 12's
`budget12PageBytesSum`, `budget12PageResidentBytes`, `budget12AdmittedResidentBytes`,
`budget12TotalResidentBytes` and `budget12TotalMemoryDeltaBytes`. Budget 13's `budget13DatabaseBytes`. The
whole scale block, `scalePageBytesSum`, `scaleResidentBytes`, `scaleTotalMemoryDeltaBytes` and
`scaleBytesPerInstance`, which went from 52.983 to 57.457 bytes an instance. The table shape moved
`contentTagBandEntries` and `budget9SuppressedEntries` with it, because one `(tier, tag)` pair is one
weight row rather than two. Timings moved too and a control run of the pre-change code moved the same
timings on its own, so those are not evidence of anything. A later re-bake should expect this list rather
than rediscover it.

The run prints one row per budget with its target, its measurement and a MEETS or MISS verdict, then a
block of detail lines, then one stable JSON result. `--output` writes that JSON to an absolute path,
atomically. The checked-in baseline is `Baselines/items-sqlite-v1-seed915.json`.

Four things about the measurements that a reader would otherwise have to reverse engineer:

- **Resident memory is read as the live bytes a forced compacting collection finds**, which is
  `HeapSizeBytes` less `FragmentedBytes` of that full blocking collection, not as
  `GC.GetTotalMemory(true)`. Against a known live set of 27,620,000 bytes built with the churn a page
  builder produces, `GetTotalMemory(true)` answered 61,105,168 and `HeapSizeBytes` answered 27,800,304.
  `HeapSizeBytes` alone also counts the free gaps a swept large object heap keeps, so a retention could
  land in them without moving it, and a region handed back between two readings read as a release
  ([#1043](https://github.com/APKiwiOrg/KhaozEngine/issues/1043),
  [#1018](https://github.com/APKiwiOrg/KhaozEngine/issues/1018)). Both readings are in the JSON so the
  difference stays visible, and the exact sum of the page byte arrays is there too as a third
  cross-check.
- **Budgets 12 and the scale test cycle a pool of 10,000 distinct generated rares** rather than
  generating three million. A page blob copies the payload bytes into itself and every slot still takes
  a fresh instance id, so the page bytes are the same either way and the run is minutes shorter.
- **Budget 5's pool size and suppressed entry count are read off the TABLES, after the timing.** The
  shipped generator carries no counters, and a counter added for a benchmark would be measured by it, so the
  pass walks the same base and item level sequence the timed loop did and asks `ModCandidateTables` for the
  live count and the suppressed count of each roll's own signature and band. `budget5PoolSuppressedEntries`
  is named for what it measures: the entries a later tag position repeats, summed over every kind and tag
  position of the pool. It is NOT the dead entries a roll walks, which is a merge of that list with the runs
  a placement excluded, taken only as far as the draw, and which has no instrument yet
  ([#988](https://github.com/APKiwiOrg/KhaozEngine/issues/988)). The allocation figure beside them is
  what a generation costs today. `ItemGenerator` reuses its `ItemInstancePayloadBuilder` working storage, so a
  warmed generation allocates only the final payload array. Budget 5 still records that allocation beside its
  time target rather than treating it as an unmeasured assumption.
- **Budget 13 drops a refused submission rather than retrying it**, which is what section 16 says a
  consumer must do on `Backpressure`. The executor runs at the engine default stream queue depth of 8.
  Latency is measured from `Submit` to the completion being dequeued, so it includes queueing behind
  the store rather than just the store's own commit time.
- **Budget 5 is measured three ways** because one number hid the answer: a hot set of 512 bases over 60
  item levels, which thrashes the 4,096 entry memo, a warm set of 64 bases over 4 item levels, which
  runs at a 100 percent hit rate, and a uniform draw over the whole 50,000 base catalog.
## `--catalog`

The content catalog mode measures every budget of section 14 of
`docs/design/CONTENT-CATALOG-DESIGN-2026-09-15.md` against a synthetic catalog it publishes first. It runs
alone, like `--journal`, and prints one stable JSON result to standard output while the per-budget log goes
to standard error.

Flags are `--definitions`, `--types`, `--chunk-slots`, `--languages`, `--edit-count` and `--compose`, plus
`--seed`, `--output`, `--quick`, `--pack-root`, `--link-mbit`, `--fetch-concurrency`,
`--comparison-chunk-slots` and `--phases`. `--phases` takes a comma separated list of `publish`, `edit`,
`load`, `text`, `fetch`, `compose` or `all`, which is how the stress figure is run in pieces when one
process would sit past a harness timeout. `--pack-root` is an absolute path that keeps the published pack
instead of writing it to a temporary directory that is removed after the run. A run that finds a pack
already at that root reuses it rather than republishing, which is what makes a true cold boot measurable in
a second process.

`--compose` is P11's flag. It boots against an already published pack, builds the text chunk and a stand-in
per-type load index of 25 MB, and times from process start to a listener opening, reporting the composed
figure alongside its attribution. Used alone it implies `--phases compose`. A run that had to publish the
pack itself reports `composeProcessStartMs` as null, because its own publish is inside the elapsed time and
that is not a boot.

The checked-in baselines are `Baselines/catalog-v1-seed835-50000.json`,
`Baselines/catalog-v1-seed835-50000-compose.json` and `Baselines/catalog-v1-seed835-1000000.json`.
Reproduce them on the current machine, in this order, with:

```bash
dotnet run --project KhaozEngine.Benchmarks -c Release -- --catalog --definitions 50000 --seed 835 --pack-root /tmp/kecat-50k --output "$PWD/KhaozEngine.Benchmarks/Baselines/catalog-v1-seed835-50000.json"

dotnet run --project KhaozEngine.Benchmarks -c Release -- --catalog --definitions 50000 --seed 835 --compose --pack-root /tmp/kecat-50k --output "$PWD/KhaozEngine.Benchmarks/Baselines/catalog-v1-seed835-50000-compose.json"

dotnet run --project KhaozEngine.Benchmarks -c Release -- --catalog --definitions 1000000 --seed 835 --pack-root /tmp/kecat-1m --output "$PWD/KhaozEngine.Benchmarks/Baselines/catalog-v1-seed835-1000000.json"
```

The compose command must run second and against the same `--pack-root` as the command before it, because it
reports a cold boot only when it finds the pack already published. A one line sanity check that finishes in
a few seconds is `--catalog --quick`, which drops to 5,000 definitions and shortens the timed loops.

P3's index time, heap and allocation now include all five engine indexes. Its reverse-reference term creates
one synthetic satellite edge per item row, so the 50,000 definition owner run measures 50,000 one-to-one
buckets and reports `referenceIndexEdges`, `referenceIndexBuildMilliseconds`,
`referenceIndexBuildAllocatedBytes` and `referenceIndexApproximateBytes`. The allocation number is transient
GC allocation during the fifth-index build. The approximate number is the arrays retained by the runtime.
The term is derived during load and does not change the published pack shape used by the other budgets.

Always `-c Release`. Debug numbers are not representative, and the P7 and P9 figures in particular are
timed loops whose Debug values say nothing. Like every mode here the project is `IsPackable=false`, is not
on the engine version line, and CI never invokes its timing loop.
## Water prism mode

`--water-prism` runs the fixed Contact water workloads described by the
[water prism census](../test-shared/WaterPrismCensus/README.md). It reports indicative microsecond timings and
has no timing assertions. Both this mode and `--query-cost` use Jolt. The census guide shows how to
[stage the host library and build](../test-shared/WaterPrismCensus/README.md#indicative-timing).
Use a normal Release build, without `WaterPrismCensus=true`, and run it with
`DOTNET_TieredCompilation=0`. The mode refuses to run otherwise: with tiering on, a case whose kernel first
runs during measurement is timed in unoptimized code and can read several times slower than steady state.

## Contact query cost mode

`--query-cost` runs dry standing, dry walking, real collider walking, flat open water, shore standing and shore
walking. It reports fixed-basis and advancing Contact/Legacy histories from isolated worlds. The shared
[census documentation](../test-shared/WaterPrismCensus/README.md#contact-query-cost-diagnostic) defines the fixtures,
sample counts and commands. Every stopwatch is opt-in. `--timers` enables whole-step elapsed samples and requires
`DOTNET_TieredCompilation=0`. `--trace-timers` additionally times water traces. `--counters` independently records
existing work counters. `--quick` is a small untimed smoke check by default. No timing value gates CI and this mode
contains no optimization prototype or production probe API.
The legacy proposal-admission counters stay at zero.
