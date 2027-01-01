# Movement tests

This solution-owned project tests engine movement and navigation contracts in default engine CI.
Its five SupportQueryCapture methods and two retention methods stay here, including both rows of
each enabled/disabled theory. These guard public counters, nested labels, exception restoration,
scope misuse, observer isolation, retention balance and complete versus partial retention lifetimes.

Run the engine suite from the repository root through the shared `build-slot` wrapper.

```sh
mkdir -p local-feed
sh scripts/build-release-tests.sh KhaozEngine.Movement.Tests/KhaozEngine.Movement.Tests.csproj
dotnet test KhaozEngine.Movement.Tests/KhaozEngine.Movement.Tests.csproj -c Release --no-build --filter 'Category!=LiveSocket&Category!=Diagnostic'
```

The three navigation capture research fixtures and their helpers live in the outside-solution
[NavCapture.Research.Tests](../tools/NavCapture.Research.Tests/README.md) project and run through its
explicit free tooling route. Movement.Tests does not reference that assembly. Production navigation
correctness tests remain here.

The `GroundCorpus` sets hold recorded answers and judge the native search through the product's own calls,
including the arrays that the native map is given. `ReferenceGround` asks the plain reference search of
`KhaozEngine.Game.Tests/Navigation/Reference`, whose files this project links, with the profile's area rule for
each cell, step and link. Its tests compare both on seeded random questions, in one go and in slices, on the corpus
maps and a rotated layer. Lease tests cover waiting order, cancellation, disposal, a throwing goal and concurrent
questions. The publication digests pin the call on which a route is ready.

Workspace factory tests cover pool size, default and declared query budgets, a zero count and a view's own
pool. Mover planning tests cover shared profile pools with per-mover fallback, rejection of an unrelated
navigation space, request adoption, lease hand-over on reset and arrival, and supported Drop and stall
behavior while a request is pending. Allocation guards cover immediate and queued begins and a warmed pending
slice.

The proof reuse tests bake small scenes serially and with 2, 3, 8 and more workers than rows. Admission splits the captured
rows, edges the rows of all layers and links their candidates, each into up to four bands per worker. A worker count that splits
all three like a smaller one repeats that bake, so `ContactNavigationProofReuseBaselineTests.Degrees` leaves it out. It works
from the three sizes of a scene, and the work tests check those sizes against every bake. `ParallelContactBakeTests` holds the
seven pinned scenes at one, two, three and eight workers with the default settings, where workers reuse proofs. A replay in
another source and direction order runs on the caller and reads the worker count only for a reuse that these tests switch off,
so one scene repeats it after workers have shared its context.

Passing a research fixture does not authorize a measurement campaign.
