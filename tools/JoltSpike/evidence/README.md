# Jolt spike evidence

Collect the six adoption bars from the spike pull request and its approved manual runs. Use a
checkout containing the full source commit, an authenticated GitHub CLI and artifact IDs that
are still within their retention period.

```sh
python3 tools/JoltSpike/evidence/collect-ci.py --repo APKiwiOrg/KhaozEngine --head "$head" --run "$pr_run" --output "$receipt"
```

Choose an output ending in `.md` for the table and detailed receipt, or `.json` for structured
data alone. Add `--manual-run <run-id>` for each approved measurement or trace run. The collector
exits 1 when a bar is held. Read the receipt for the first failure or missing proof. A different
run head or event is rejected before collection.

The receipt records the pushed source SHA, any separate PR check-suite SHA, the source tree and
recipe digests, and verified ZIP, runtime and managed assembly identities. Each artifact is
joined to the matching run attempt and runner. Fetch the named artifact by ID for full TRX,
cloth witness or cost sample data. Cost audits bind each staged configuration to its compilation
database and the loaded native bytes. Package smoke and trace receipts bind the managed executable
to the packaged RID asset verified against the four staged libraries.

PR wall time uses the span from the earliest check start to the last completion across the
selected head and pull request event. The collector removes the spike jobs from that timeline
and adds the union of runner occupancy that overlaps a terminal baseline job's queue for the
same hosted pool. The contention term is an upper bound. The receipt keeps each queue interval,
raw elapsed time and total spike runner minutes.

## Manual inputs

Each campaign requires the full checkout SHA in `cost_ref` and the selected fixture SHA-256
in `cost_fixture_sha256`. The dispatch selects the branch or tag at that SHA. GitHub requires a
workflow on the default branch for manual dispatch. [GitHub Actions dispatch rules](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#workflow_dispatch)

| Campaign | `cost_workload` | `cost_host` | `cost_determinism` | `cost_samples` | Recipe |
| --- | --- | --- | --- | --- | --- |
| Physics | `physics` | `linux-x64` or `osx-arm64` | `on` or `off` | 1 to 600 ticks per case and backend | [physics-ticks.json](../Cost/Fixtures/physics-ticks.json) |
| Wearable cloth | `cloth` | `linux-x64` or `osx-arm64` | `on` | 3 to 600 frames per cohort and rate | [wearer-32.json](../Cost/Fixtures/wearer-32.json) |
| Determinism | `trace` | `all` | `on` | 3 trials per worker mode and RID | [ordered-world.bin](../Trace/Fixtures/ordered-world.bin) |

Physics builds separate probe-free scoring and instrumented attribution configurations on the
same runner. The off variant records diagnostic cost. Cloth uses the detached reference host
for the two-support owner and layered peers. The 60 Hz handoff reference refusal and layered
frame-zero controls remain evidence. The full cloth bar also requires a complete preparation
window and resolution of the rebind, closing-contact and friction defects.

The trace job uses two uninterrupted trials and one restore at tick 32 for each worker mode
on each RID. Hosted comparisons check within each package, and the collector compares all
24 traces against one reference. Ordinary PRs run one packaged trace and the selected
movement, tile and game fixtures. The strict cape jobs grade both underlayers and submission
modes on each packaged RID.

Run the collector contracts offline with Python 3.11 or later.

```sh
python3 -m unittest discover -s tools/JoltSpike/evidence -p 'test_*.py'
```
