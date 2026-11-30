# Jolt spike evidence

Collect the six adoption bars from the spike pull request and its approved hosted campaigns.
Use a checkout containing the full source commit, an authenticated GitHub CLI and artifact IDs
within their retention period.

```sh
python3 tools/JoltSpike/evidence/collect-ci.py --repo APKiwiOrg/KhaozEngine --head "$head" --run "$pr_run" --output "$receipt"
```

A `.md` output contains the evidence table and writes the structured receipt beside it as `.json`,
recording that file's SHA-256, because a full campaign receipt runs to hundreds of megabytes. A `.json`
output contains only the structured receipt. Add `--approval "$approval_file"` and one `--campaign-run <run-id>` per
approved campaign window. Held bars give exit 1 with the first failure or missing proof.
Collection rejects a foreign run head or workflow.

The PR caller is `m3-jolt-spike.yml`. The campaign push caller is `m3-jolt-campaign.yml`.
Both use the same-commit `m3-jolt-package.yml` for the four native builds and feed. The package
workflow takes the checkout SHA and campaign admission record, and exports the feed identity
and version. Collection requires the complete selected attempt.
Campaign attempts may include the expected inactive lane's skipped jobs.

Each artifact joins the exact source tree, event revision, producer job and run attempt.
The receipt records the verified ZIP, packaged runtime, managed assembly and recipe hashes.
The candidate artifact carries the paired movement TRX separately from the native trace
comparison. The cost receipts keep allocators, phase distributions and cold-cook and flag
comparisons. Artifact links lead to the full samples, TRX and physical witness data.

PR elapsed time uses one coherent pull request check set and measures the span from the earliest
running check to the last completion. The collector removes the spike jobs and adds the union of
matching hosted runner occupancy during the terminal baseline job's queue. The expected baseline
includes Product CI, cross-platform GPU, foliage conformance, terrain portability, tooling
validation and Windows console. Missing workflows and runner-less or partial baseline attempts
hold attribution. The interval union charges finished spike jobs across all attempts of
superseded runs, including runs still in progress. A failed run-list or jobs query holds the
grade. The receipt lists known non-spike background occupancy separately.

## Campaign branches and approval

A campaign runs when a branch under `m3-campaign/` is pushed at the approved source commit.
The ref suffix encodes the workload, RID, determinism, samples and one-based window number.

```text
m3-campaign/<workload>/<host>/<determinism>/<samples>/w<window>
m3-campaign/physics/linux-x64/on/120/w1
m3-campaign/cloth/osx-arm64/on/120/w1
m3-campaign/trace/all/on/3/w1
```

Physics accepts `linux-x64` or `osx-arm64`, `on` or `off`, and 1 to 600 ticks per case and
backend. Cloth accepts the same hosts with `on` and 3 to 600 observed frames per cohort and
rate. Trace uses `all/on/3` and runs all four packaged RIDs. A window is 1 to 999. The workflow
checks the non-deletion push, exact checkout and attempt before it admits the campaign. PR jobs exclude campaign refs. It
computes the recipe hash from the checked-out bytes. Every cost or trace job checks the admitted
record again before doing its work.

The controller's JSON approval file lives outside the repository. It has the full `sha`, a
`recipe_sha256` object with full lowercase SHA-256 digests for `physics`, `cloth` and `trace`,
and a `campaigns` array. Each entry has `workload`, `host` and `determinism` strings, plus
`samples` and `windows` integers. For example, a campaign entry for two windows is:

```json
{"workload":"physics","host":"linux-x64","determinism":"on","samples":120,"windows":2}
```

The collector expects windows `w1` through `w2` for that entry. A bar holds for a missing,
repeated or unapproved window. Each physics host, sample count and window requires both
determinism variants. The executed recipe bytes travel with the measurements and traces. The
collector reads the committed blobs at `--head` from the checkout's Git object store. The three recipes are
[physics-ticks.json](../Cost/Fixtures/physics-ticks.json),
[wearer-32.json](../Cost/Fixtures/wearer-32.json) and
[ordered-world.bin](../Trace/Fixtures/ordered-world.bin).

## Build configurations

Physics and cloth build probe-free scoring and instrumented attribution on the same runner.
The physics determinism-off variant provides the flag comparison. Cloth builds a detached
reference host for each pass with matching probe settings. The scoring build checks the
compiled adapter, cost tool and fallback DLLs for attribution members. The receipt attests
each managed cloth probe configuration. The job stamps and uploads the scoring artifact
before building or running attribution. The collector attempts to authenticate the
available archives from each supplied run in an approved window. It retains verified
evidence and records run failures in the receipt even when the campaign is ineligible.
A missing, duplicate or unapproved window, or an incomplete attempt, holds the bar.
Qualification requires both passes for each approved cost run.

Cloth uses the two-support owner and 31 layered peers in the 32-wearer cohort. The untimed
receipt keeps distinct layered frame-zero controls and the 60 Hz reference endpoint refusal.
Both measured passes cover six wearer rungs at both rates. The scoring receipt records caller
wall ticks, thread CPU and caller and process managed bytes. Only that receipt supplies the
added CPU median, p95 and warm allocation grades. The scorer checks both baselines even on
an excluded reference endpoint. The attribution receipt adds native work and fixed per-frame
phase totals with exclusive wall ticks and switch counts. A trace refusal retains its frame
and structured reason while subsequent observations continue. The collector matches attribution
frame identities and counts to scoring and checks that its samples cover every accepted
observation. Each accepted attribution frame needs a measured caller window, six measured
phase totals and native work counters. Body-only and full-fallback frames record zero native
work. Worker CPU fields can be null when no worker measurement is available.

Qualification also needs the full renderer preparation window and the closing-contact velocity
and backstop friction fixes. The cloth cost job allows 150 minutes for both builds and
passes. The physics job allows 60 minutes.

The trace campaign runs two uninterrupted trials and one restore at tick 32 for each worker mode
on each RID. Each trace must cover the complete fixture tick count. Ordinary PRs run one packaged
trace with the restore control, the selected Game, Movement and TileWorld fixture cases, and the
installed-shape query suite against the same packaged library. The checked-in case inventory
requires the expected unique case and theory names in every TRX. Strict cape grades cover both
underlayers and submission modes on each RID. The macOS package smoke and strict cape step
publish separate results on the same runner.

PR artifacts identify the merge revision and the base from the run's event payload. The
collector checks the merge parents and requires the recorded base to remain in main's
history. For earlier receipts, the recorded merge revision supplies its first parent.
The evidence table reports the image, version and architecture from the artifact's
producer receipt, including artifacts held by a later validation check.

Run the collector contracts offline with Python 3.11 or later.

```sh
python3 -m unittest discover -s tools/JoltSpike/evidence -p 'test_*.py'
```
