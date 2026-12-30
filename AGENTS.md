# KhaozEngine

KhaozEngine is the shared 2D and 3D engine used by the APKiwiOrg games. The root
[`README.md`](README.md) is the front door for a newcomer. [`docs/PACKAGES.md`](docs/PACKAGES.md) is the
authoritative package and umbrella catalog, and each package's own README is its detailed page.
[`docs/USING-KHAOZENGINE.md`](docs/USING-KHAOZENGINE.md) is the consumer contract.

This is the canonical tool-neutral instruction entry point. `CLAUDE.md` imports it and Codex reads it
directly. Keep this root short enough to load with global guidance. Detailed repository rules live in
[`docs/CONTRIBUTOR-RULES.md`](docs/CONTRIBUTOR-RULES.md).

## Route by task

| Task | Read first |
|---|---|
| Engine code or tests | [Contributor rules: Engine code and test contracts](docs/CONTRIBUTOR-RULES.md#engine-code-and-test-contracts) |
| Writing, changing or deleting tests | [Contributor rules: Writing tests](docs/CONTRIBUTOR-RULES.md#writing-tests) |
| Package or dependency changes | [Contributor rules: Dependencies and package structure](docs/CONTRIBUTOR-RULES.md#dependencies-and-package-structure), [DEPENDENCY-SEAMS.md](docs/DEPENDENCY-SEAMS.md) |
| Build or CI work | [Contributor rules: Build and CI](docs/CONTRIBUTOR-RULES.md#build-and-ci), [CI selective design](docs/design/CI-SELECTIVE-TESTS.md) |
| Version, pack or release work | [Contributor rules: Version, package and release rules](docs/CONTRIBUTOR-RULES.md#version-package-and-release-rules) |
| Documentation | [Contributor rules: Documentation governance](docs/CONTRIBUTOR-RULES.md#documentation-governance), [docs index](docs/INDEX.md) |
| Discovered work or handoffs | [Contributor rules: Issues and handoffs](docs/CONTRIBUTOR-RULES.md#issues-and-handoffs) |
| Rendering verification | [CROSS-PLATFORM.md](docs/CROSS-PLATFORM.md), relevant pipeline and design docs |
| Security-sensitive work | [SECURITY-BASELINE.md](docs/SECURITY-BASELINE.md) |
| Starting, continuing or finishing a long-running program | [Programs](docs/programs/README.md) and the owner's program store |

## Before changing anything

- Work in an isolated worktree. Inspect active worktrees, branches and fetched state first. Join a
  matching worktree or branch from current `origin/main`. The narrow clean-main exception is limited
  to a self-contained documentation typo, comment, governance edit or one-line non-API fix with no
  conflicting work.
- Use `feature/<name>` or `fix/<name>`. Promotion batches may use `<batchN>-promote`.
- This repository is not a game-template adopter. Do not bulk-copy game manifests, version rules,
  feeds or hooks into it. Adopt a shared script only when its contract applies, and preserve the
  engine-specific release, local-feed and doc-version guards.
- In shared worktrees, stage and commit explicit paths. Never use the shared stash for coordination.
- Existing unrelated changes belong to their owner. Do not revert or absorb them.

## Binding engine contracts

- `AppWindow` is the only class that touches a window host's raw input. All other code reads
  `InputState` through `InputManager` and `Pointer`, including hit tests.
- New behavior gets a headless test in the matching area test project. Test projects reference only
  the engine projects they use and keep namespaces under `KhaozEngine.Tests.*`.
- Tests that mutate process-global state use a collection definition with
  `DisableParallelization = true`.
- A refusal callers may tell apart carries a public reason enum and its promised identifiers on a
  refusal-family exception derived from the type thrown before, filled at every throw site. Messages are
  prose, never a contract. Plain parameter checks stay BCL.
- Player-facing text resolves through the localization catalog with `StringId`. Prefer
  `LocalizedText` at GUI sinks. Raw text is limited to developer output and non-localizable tokens.
- Third-party libraries sit behind dependency-free engine seams with opt-in backends. Read
  `docs/DEPENDENCY-SEAMS.md` before changing an edge.
- KESIZE is a structure ratchet. Put new behavior in a new type. Do not split at an arbitrary line.
  Baseline growth and exemptions require owner approval. Ratchet down freely with
  `scripts/check-file-size.sh --update`.
- KETEST is a test-health ratchet. Baseline growth and exemptions require owner approval. Ratchet
  down with `build-slot --kind test --heavy --label testhealth-update -- sh scripts/check-test-health.sh --update`.
- Warnings are errors. Fix them at the source. Do not add blanket suppressions or disable the rule.
- CI tests Release. Validate any Debug-only behavior in Release with a configuration-independent
  observable.
- No em-dash or en-dash glyphs in shipped prose or comments. No prose semicolons in Markdown. Run the
  whole-tree guards before completion.

## Writing tests

These are binding here and in every game repo. The numbered list:
[Contributor rules: Writing tests](docs/CONTRIBUTOR-RULES.md#writing-tests).

- EVERY TEST GUARDS SOMETHING DISTINCT: a contract, a rule, an owner ruling or a past regression. Decide a
  test is needed before writing it, and favour a similar existing test: extend it with a theory row or
  combine the two. A new test is for behaviour no test covers.
- ASSERT THE CONTRACT, NEVER INCIDENTAL DETAIL: no exception message wording, call counts on fakes, private
  members by reflection, log text or internal order. Exact values only where they are the contract.
  KETEST001 and KETEST002 fail the build on two of these.
- KEEP ABSENCE CHECKS AND DOCUMENTED DIAGNOSTIC VALUES. They are contracts, not wording.
- A TEST MUST BE ABLE TO FAIL, AND IS NEVER DELETED OR WEAKENED WITHOUT NAMING ITS SURVIVOR.
- TIMING NEVER GATES DEFAULT CI, AND FLAKES GET A DETERMINISTIC FIX, NEVER A SLEEP OR RETRY. Report-only
  tests carry `[Trait("Category", "Diagnostic")]`.

## Build and test

Run a check that takes over three minutes and needs no Mac with `python3 -B scripts/linux-check.py`, on hosted Linux
runners. Never write a workflow of your own for a branch. Metal, macOS, window work and quick focused tests stay on
the Mac. See [Linux check](docs/CONTRIBUTOR-RULES.md#linux-check).

Create the gitignored local source before restore:

```sh
mkdir -p local-feed
sh scripts/build-release-tests.sh KhaozEngine.slnx
dotnet test KhaozEngine.slnx -c Release --no-build --filter "Category!=LiveSocket&Category!=Diagnostic"
```

The Release wrapper requires a staged `khaoz_native` library with the physics domain for physics
tests and the worlddata domain for tests that reach Terrain, TileWorld or MapDoc.

For native work run `python3 -B scripts/native-gate.py`, never a gate script of your own. It builds the dev preset
and runs the native, managed, GPU and lint steps the change seems to reach, and it can miss a test. Commit and finish
with `--final`, which runs what Product CI cannot show. A final run that exits with 0 counts as evidence beside a green
Product CI, and it prints the hosted GPU runs that you still have to start. After a change under
`native/` it exits with 4 on a Mac until `Build: native-osx-arm64` of that commit is done, because the dev preset hides
a missing include. Run it again then.
See [Native gate](docs/CONTRIBUTOR-RULES.md#native-gate).

Also run the checks appropriate to the files changed. Repository governance changes run at least:

```sh
sh scripts/check-dashes.sh --tree
sh scripts/check-prose.sh --tree
sh scripts/check-home-paths.sh --tree
sh scripts/check-file-size.sh --tree
sh scripts/check-agent-instructions.sh --tree
bash scripts/check-doc-versions.sh
```

Plain `dotnet test` skips GPU facts. GPU work follows `docs/CROSS-PLATFORM.md` and uses the relevant
backend CI bake. Do not launch consumer clients for engine tooling or documentation work.

Work files (specs, plans, ledgers, briefs, reports, receipts, private evidence and sourced scripts) go in the
work folder `~/.local/share/agent-work/khaozengine/<key>/`, outside this public repository. Regenerable captures,
coverage evidence, raw buffers and CI downloads go under `/tmp/khaozengine-<key>/` with mode 0700, never inside
a worktree or its `.superpowers/` folder, because /tmp is cleared at boot. Delete per-frame images and raw buffers
once the metrics and contact sheets they feed exist, unless the brief asks to keep them. Fetch only the artifact
you need with `gh run download <run-id> -n <artifact> -D <dir>` and delete it once read, since the run keeps its
own copy until it expires. One coverage evidence download is about 4 GB, and kept downloads once filled 30 GB of a
worktree.

## Version and release boundary

`Directory.Build.props` contains the single `<KhaozEngineVersion>` used by every package. Tooling,
documentation and repository governance do not bump it.

Package-bearing work follows the full ritual in
[`docs/CONTRIBUTOR-RULES.md`](docs/CONTRIBUTOR-RULES.md#version-package-and-release-rules). The durable
minimum is:

1. Re-read current `main`, the version and tags before selecting a version.
2. Put the `CHANGELOG.md` entry in the same commit as a version bump.
3. Update every declaration guarded by `scripts/check-doc-versions.sh`.
4. Build and test Release. Use an explicit private `KHAOZENGINE_FEED` for any pre-merge pack proof.
5. Reconcile through the owning orchestrator, push the validated result, then run
   `scripts/pack-local-feed.sh` from `main` after `origin/main` contains that commit.

Never run a bare pack into `local-feed`. Never hand-create a release tag. `scripts/tag-release.sh`
creates the canonical annotated tag only when a release is explicitly due. The sole automatic tag
exception is an explicitly pinned and waiting consumer. Check `scripts/release-lock.sh status` before
merging into or pushing `main`, and wait while a release holds the lock.

## Code comments

Comments are rare. Comment only logic that departs from standard practice or rests on a niche
product, platform or API reason, and give that reason in one or two lines, with an upstream bug or
vendor link when one exists. A doc comment (XMLDoc, JSDoc, docstring) is one summary line, never a
paragraph, remarks or parameter blocks. No narration, section banners, Arrange, Act and Assert
markers, commented-out code, TODOs or history such as ticket numbers. Comments a tool reads, such as
version trailers, pragmas and generated markers, are exempt. A suppression carries its one-line
reason. A change brings comments on the lines it edits up to this bar or removes them, and leaves
the rest alone.

## Programs, docs and scratch

- Docs describe the system as it is today. Update them in the same commit as the behaviour they describe,
  with each reason or gotcha next to the behaviour it explains. Delete superseded text, git history is the
  archive. Never name a doc by date.
- Long-running program state lives in the owner's program store. Read it with gauge:program_get,
  using the old tracker basename as its id when resuming. Follow docs/programs/README.md. Never commit
  program state under docs/programs/.
- Specs, plans, subagent ledgers, briefs, reports, receipts and sourced scripts are work files. They live in
  the work folder `~/.local/share/agent-work/<repo>/<key>/` from the moment they are written, never only in
  `/tmp` or a worktree. Keep them out of Git. `scripts/check-scratch.sh` rejects tracked references to files
  inside `docs/superpowers/` or `.superpowers/`. Complete fingerprints in the root `.gitleaksignore` may
  name paths from historical commits. Regenerable output such as captures, frames, CI downloads and logs
  goes in `/tmp/<repo>-<key>/` with mode 0700. Details are in
  [docs/programs/README.md](docs/programs/README.md).
- A branch is not done until the docs describe its behaviour and every ruling, reason or gotcha from its
  plan that still applies is in a doc or in the program's decisions in force.
- A merge that reports a modify/delete conflict on a scratch file: copy the file aside, `git rm --cached`
  it, then put the copy back.

## Documentation and issues

Each fact has one source:

- Packages and umbrella membership: `docs/PACKAGES.md`, one line per package linking its README.
- Public API use: `docs/USING-KHAOZENGINE.md` and each package README.
- Dependency edges: `docs/DEPENDENCY-SEAMS.md`.
- Release history: `CHANGELOG.md`.
- Design rationale: `docs/design/`, indexed in `docs/INDEX.md`.
- Open work: GitHub Issues.

Every feature, fix and API change gets a full Markdown sweep for the changed names and old behavior.
Guarded version declarations are only part of that sweep.

`docs/TODO.md` and `docs/ROADMAP.md` are retired. Search with
`scripts/ledger.sh search <identifier>` before filing. Use `kind/backlog` for actionable work and
`kind/roadmap` when a design spec is required. Every issue carries one `confidence/*` label.
Cross-repository handoffs use `needs/upstream` and full GitHub URLs. Consumer fit failures are linked
issue pairs with code evidence and the engine `parity` label.

## Hook layout

- `.claude/settings.json` is Claude's project hook registration.
- `.codex/hooks.json` is Codex's native project hook registration. It mirrors the Claude registration.
- `.githooks/` is the tool-independent backstop through `core.hooksPath`.
- `scripts/hooks/file-change-guard.pl` normalizes Claude Write/Edit payloads and Codex apply patches.

The agent hooks preserve engine-specific behavior: local-feed and ledger SessionStart setup, dash and
retired-file guards, the KESIZE approval and preflight checks, tag collision, released-pack refusal,
the engine version to changelog reminder and the Stop doc-version check. Do not replace this set with
the smaller game hook set.
