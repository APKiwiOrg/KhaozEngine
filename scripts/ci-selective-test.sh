#!/usr/bin/env bash
#
# Selective CI test runner: build and test only the slice a push or PR actually affects.
#
# Called by .github/workflows/ci.yml for the push (main) and pull_request events. Tag pushes and
# workflow_dispatch keep the full restore/build/test/pack sequence inline in the workflow (a tag that
# reuses the hosted gate skips its test steps, and only tags publish) and do NOT call this script.
# Spec: docs/design/CI-SELECTIVE-TESTS.md (Decisions 4, 5 and 7).
#
# Usage: scripts/ci-selective-test.sh <BASE_SHA> <HEAD_SHA>
#   BASE_SHA  commit to diff from (github.event.before on pushes, the PR base sha on PRs)
#   HEAD_SHA  commit to diff to   (github.sha)
#
# Two outcomes:
#   FULL       restore + build + full test + determinism double-pass over the whole solution. Fired
#              when the base sha is missing or unusable, or when the diff touches an infra file class
#              that can change what "affected" means. No pack here (dispatch and tag runs pack, tags publish).
#   SELECTIVE  dotnet-affected walks the project graph, the affected set is intersected with the test
#              projects in KhaozEngine.slnx, and only those are restored, built, and tested. An empty
#              intersection (the common docs-only push) skips build and test entirely.
#
# Both outcomes also COMPILE the projects KhaozEngine.slnx does not list, through
# scripts/outside-solution-projects.py: all of them on FULL, the ones dotnet-affected names on SELECTIVE.
# No solution build sees those projects, and they compile engine code by reference and by linked source
# file, so without this an engine change can stop one compiling and stay green here (#1847). They are
# compiled and never tested: their suites keep their own workflow and trigger.
#
set -euo pipefail
cd "$(dirname "$0")/.."

BASE=${1-}
HEAD=${2-}

SLNX="KhaozEngine.slnx"
ZERO_SHA="0000000000000000000000000000000000000000"
DEFAULT_TEST_FILTER="Category!=LiveSocket&Category!=Diagnostic&NativeRendererGpu!=Required"
FOUNDATION_TESTS="KhaozEngine.Foundation.Tests/KhaozEngine.Foundation.Tests.csproj"
FLOATING_POINT_TESTS="KhaozEngine.FloatingPoint.Tests/KhaozEngine.FloatingPoint.Tests.csproj"
FLOATING_POINT_DETERMINISM="FullyQualifiedName~DeterministicFp|FullyQualifiedName~FannedOutDeterminism"
# dotnet-affected's exit code for "no affected projects were found". It is not an error, it is the
# docs-only fast path, so the script maps it to a clean skip rather than a failure.
AFFECTED_NONE_RC=166

fail() {
  echo "ci-selective-test: $1" >&2
  exit 1
}

# The full path: everything a workflow_dispatch run does in build-test-pack, minus pack.
run_full() {
  echo "ci-selective-test: FULL ($1)"
  dotnet restore || fail "restore failed"
  sh scripts/build-release-tests.sh KhaozEngine.slnx --no-restore || fail "build failed"
  python3 scripts/outside-solution-projects.py build || fail "a project outside the solution no longer compiles"
  dotnet test -c Release --no-build --filter "$DEFAULT_TEST_FILTER" || fail "test failed"
  # Determinism guard: the FP-scope tests must stay byte-identical under both JIT tiering modes. The
  # DeterministicFp tests that keep the default environment live in KhaozEngine.Foundation.Tests, and the ones
  # that start from a changed rounding mode, with the fan-out tests, in KhaozEngine.FloatingPoint.Tests, so the
  # pass is scoped to those two projects (the workflow's tag path scopes it the same way).
  for tc in 0 1; do
    echo "DOTNET_TieredCompilation=$tc"
    DOTNET_TieredCompilation="$tc" dotnet test "$FOUNDATION_TESTS" -c Release --no-build \
      --filter "FullyQualifiedName~DeterministicFp" || fail "determinism (tiering=$tc) failed"
    DOTNET_TieredCompilation="$tc" dotnet test "$FLOATING_POINT_TESTS" -c Release --no-build \
      --filter "$FLOATING_POINT_DETERMINISM" || fail "determinism (tiering=$tc) failed"
  done
}

# Force-FULL file classes. A change to any of these can invalidate the selective diff, so the whole
# solution is validated instead. $1 is a file holding the changed paths, one per line.
touches_full_class() {
  grep -qE '^\.github/workflows/|^scripts/|^Directory\.Build\.props$|^nuget\.config$|\.slnx$|^\.config/dotnet-tools\.json$|^\.testhealth-baseline$' "$1"
}

# FULL fallback guards on the base sha, checked before any diff is attempted.
if [ -z "$BASE" ]; then
  run_full "no base sha"
  exit 0
fi
if [ "$BASE" = "$ZERO_SHA" ]; then
  run_full "all-zero base sha (new branch or first push)"
  exit 0
fi
if ! git cat-file -e "${BASE}^{commit}" 2>/dev/null; then
  run_full "base sha ${BASE} not in history (shallow clone or force-push)"
  exit 0
fi

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

git diff --name-only "$BASE" "$HEAD" > "$TMP/changed.txt" || fail "git diff ${BASE}..${HEAD} failed"
if touches_full_class "$TMP/changed.txt"; then
  run_full "diff touches an infra file class (workflow, script, build props, nuget config, slnx, or tool manifest)"
  exit 0
fi

# Selective path.
dotnet tool restore || fail "dotnet tool restore failed"

# dotnet-affected returns AFFECTED_NONE_RC when nothing is affected, so its exit code is captured
# rather than left to abort under set -e. The text format is written to the temp dir, never the repo
# root, so no artifact is left behind.
set +e
dotnet tool run dotnet-affected -- --from "$BASE" --to "$HEAD" \
  --format text --output-dir "$TMP" --output-name affected
affected_rc=$?
set -e

if [ "$affected_rc" -eq "$AFFECTED_NONE_RC" ]; then
  # Outside-solution project edits may have no affected graph roots. Their XML still belongs to
  # the architecture guard, so preserve that route even when the graph walker reports nothing.
  if grep -qE '\.csproj$' "$TMP/changed.txt"; then
    : > "$TMP/affected.txt"
    affected_rc=0
  else
    echo "selective: no affected test projects, skipping build/test"
    exit 0
  fi
fi
if [ "$affected_rc" -ne 0 ]; then
  fail "dotnet affected exited ${affected_rc}"
fi

# Compile the projects outside the solution that this diff reaches, before any test: a project that no
# longer compiles is a build failure. The intersection below keeps their tests out, and this is the only
# place the selective path sees them. With nothing reached it builds nothing.
python3 scripts/outside-solution-projects.py build --changed "$TMP/changed.txt" --affected "$TMP/affected.txt" \
  || fail "a project outside the solution no longer compiles"

# Intersect the affected project list with the slnx test projects. The two globs *.Tests.csproj and
# *Tests.csproj select every real test assembly and, by name, leave out the TestSupport helper libs.
grep -oE 'Path="[^"]+"' "$SLNX" | sed -E 's/^Path="(.*)"$/\1/' > "$TMP/slnx_all.txt"
: > "$TMP/slnx_tests.txt"
while IFS= read -r path; do
  base=${path##*/}
  case "$base" in
    *.Tests.csproj|*Tests.csproj) printf '%s\n' "$path" >> "$TMP/slnx_tests.txt" ;;
  esac
done < "$TMP/slnx_all.txt"

# A test project is affected when an affected line ends with "/<relpath>". dotnet-affected prints
# absolute paths and the slnx holds repo-relative ones, so the suffix match bridges the two without
# caring how either tool spells the repo root.
: > "$TMP/affected_tests.txt"
while IFS= read -r rel; do
  if grep -qF -- "/$rel" "$TMP/affected.txt"; then
    printf '%s\n' "$rel" >> "$TMP/affected_tests.txt"
  fi
done < "$TMP/slnx_tests.txt"

# The architecture-test rump (KhaozEngine.Tests) enforces the repo's layering/seam rules by parsing
# every project's *.csproj XML at runtime, not by compiling against them, so it carries ZERO
# ProjectReferences and has no edge in the graph dotnet-affected walks. A csproj-only change that
# violates one of those rules (a disallowed PackageReference/ProjectReference, umbrella membership,
# opt-in-backend reachability, third-party containment) would otherwise dodge selective CI and surface
# only at the next full run. So whenever the diff touches any *.csproj, force the rump into the
# affected set. It parses XML and is fast, so the cost is trivial (#212).
RUMP_TESTS="KhaozEngine.Tests/KhaozEngine.Tests.csproj"
if grep -qE '\.csproj$' "$TMP/changed.txt" && ! grep -qxF "$RUMP_TESTS" "$TMP/affected_tests.txt"; then
  echo "selective: a .csproj changed, adding the architecture-test rump ($RUMP_TESTS)"
  printf '%s\n' "$RUMP_TESTS" >> "$TMP/affected_tests.txt"
fi

if [ ! -s "$TMP/affected_tests.txt" ]; then
  echo "selective: no affected test projects, skipping build/test"
  exit 0
fi

echo "selective: affected test projects:"
cat "$TMP/affected_tests.txt"

# Restore, then build, then test each affected test project. Building a test project pulls in exactly
# its (minimal) project references, which is the whole point of the split.
while IFS= read -r proj; do
  echo "selective restore: $proj"
  dotnet restore "$proj" || fail "restore failed for $proj"
done < "$TMP/affected_tests.txt"

while IFS= read -r proj; do
  echo "selective build: $proj"
  sh scripts/build-release-tests.sh "$proj" --no-restore || fail "build failed for $proj"
done < "$TMP/affected_tests.txt"

while IFS= read -r proj; do
  echo "selective test: $proj"
  dotnet test "$proj" -c Release --no-build --filter "$DEFAULT_TEST_FILTER" || fail "test failed for $proj"
done < "$TMP/affected_tests.txt"

# Determinism double-pass, for each project holding determinism tests that is itself in the affected set.
if grep -qF "$FOUNDATION_TESTS" "$TMP/affected_tests.txt"; then
  for tc in 0 1; do
    echo "DOTNET_TieredCompilation=$tc"
    DOTNET_TieredCompilation="$tc" dotnet test "$FOUNDATION_TESTS" -c Release --no-build \
      --filter "FullyQualifiedName~DeterministicFp" || fail "determinism (tiering=$tc) failed"
  done
fi
if grep -qF "$FLOATING_POINT_TESTS" "$TMP/affected_tests.txt"; then
  for tc in 0 1; do
    echo "DOTNET_TieredCompilation=$tc"
    DOTNET_TieredCompilation="$tc" dotnet test "$FLOATING_POINT_TESTS" -c Release --no-build \
      --filter "$FLOATING_POINT_DETERMINISM" || fail "determinism (tiering=$tc) failed"
  done
fi

echo "selective: done"
