#!/bin/sh
# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/492
# All packs use a dry run or fake dotnet in a scratch checkout with its own feed.
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
SRC=$here/..

for f in pack-standard.sh tag-standard.sh pack-local-feed.sh pack-packages.sh check-local-feed.sh check-shader-package-graph.py hooks/pack-release-guard.sh; do
  [ -f "$SRC/$f" ] || { echo "pack-local-feed.test: missing script under test: $SRC/$f" >&2; exit 2; }
done

TMPROOT=$(mktemp -d "${TMPDIR:-/tmp}/pack-local-feed.XXXXXX")
TMPROOT=$(cd "$TMPROOT" && pwd -P)
trap 'rm -rf "$TMPROOT"' EXIT
GIT="git -c user.email=t@example.invalid -c user.name=t -c commit.gpgsign=false -c tag.gpgsign=false"

pass=0
fail=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then pass=$((pass+1)); echo "  ok    $1"
  else fail=$((fail+1)); echo "  FAIL  $1 (expected $2, got $3)"; echo "  ----- output -----"; sed 's/^/  | /' "$OUTFILE"; fi
}
says() { case "$product_out" in *"$1"*) r=0 ;; *) r=1 ;; esac; }
absent_says() { says "$1"; r=$((1 - r)); }

. "$here/case-groups.sh"

write_version() {
  printf '<Project>\n  <PropertyGroup>\n    <KhaozEngineVersion>%s</KhaozEngineVersion>\n  </PropertyGroup>\n</Project>\n' "$2" > "$1/Directory.Build.props"
}

seed="$TMPROOT/seed"
seed_version=2.0.0
mkdir -p "$seed/scripts/hooks" "$seed/local-feed"
cp "$SRC/pack-standard.sh" "$SRC/tag-standard.sh" "$SRC/pack-local-feed.sh" "$SRC/pack-packages.sh" \
  "$SRC/check-local-feed.sh" "$SRC/check-shader-package-graph.py" "$seed/scripts/"
cp "$SRC/hooks/pack-release-guard.sh" "$seed/scripts/hooks/"
python3 -B "$here/pack-stage-fixture.py" copy "$seed"
# Tag parsing uses this file as the marker for the engine version knob.
echo '#!/bin/sh' > "$seed/scripts/check-doc-versions.sh"
write_version "$seed" "$seed_version"
printf 'local-feed\n.worktrees/\n' > "$seed/.gitignore"
(
  cd "$seed"
  $GIT init -q --template=
  git config maintenance.auto false
  $GIT add -A
  $GIT commit -q --no-verify -m "chore: fixture"
  git update-ref refs/remotes/origin/main HEAD
)
FIXTURE_STAGE="$TMPROOT/verified-stage"
python3 -B "$here/pack-stage-fixture.py" stage "$seed" "$FIXTURE_STAGE"

# Explicit stage validation compares native inputs, which version-only commits leave intact.
newfixture() {
  REPO="$TMPROOT/$1"
  AT=$REPO
  FEED="$REPO/local-feed"
  REAL=$REPO
  cp -RP "$seed" "$REPO"
  if [ "$2" != "$seed_version" ]; then
    write_version "$REPO" "$2"
    (
      cd "$REPO"
      $GIT commit -qam "chore: set fixture version" --no-verify
      git update-ref refs/remotes/origin/main HEAD
    )
  fi
}

# addworktree -> a linked worktree of the fixture at .worktrees/wt on a new branch, the layout the
# contributor rules prescribe. Sets WT and points AT at it.
addworktree() {
  WT="$REPO/.worktrees/wt"
  ( cd "$REPO" && $GIT worktree add -b wt "$WT" >/dev/null 2>&1 )
  AT=$WT
}

# tagit <version> -> annotated tag v<version> at the fixture's HEAD.
tagit() { ( cd "$REPO" && $GIT tag -a "v$1" -m "release($1): fixture" ); }

# advance -> one more commit on top, leaving the tree clean and HEAD off the tag.
advance() {
  ( cd "$REPO" && echo "more" >> README.md && $GIT add -A \
    && $GIT commit -q --no-verify -m "chore: more" \
    && git update-ref refs/remotes/origin/main HEAD )
}

# package <id> <version> <commit> [feed] -> a minimal nupkg carrying the same repository commit metadata
# the .NET SDK writes into real packages. The fixture's shared feed is the default destination.
package() {
  _id=$1; _version=$2; _commit=$3; _feed=${4:-$FEED}
  _pkgdir="$TMPROOT/package-$group_id-$_id-$_version"
  mkdir -p "$_pkgdir" "$_feed"
  cat > "$_pkgdir/$_id.nuspec" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<package>
  <metadata>
    <id>$_id</id>
    <version>$_version</version>
    <repository type="git" url="https://example.invalid/repo" commit="$_commit" />
  </metadata>
</package>
EOF
  ( cd "$_pkgdir" && zip -q "$_feed/$_id.$_version.nupkg" "$_id.nuspec" )
}

# packrun [VAR=VALUE ...] -> the fixture's wrapper in --dry-run from $AT, never invoking dotnet.
packrun() {
  set +e
  (
    cd "$AT" || exit 2
    unset PACK_RELEASED_OK KHAOZENGINE_FEED
    export KHAOZ_NATIVE_STAGE="$FIXTURE_STAGE" "$@"
    exec sh scripts/pack-local-feed.sh --dry-run
  ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
}

fakebin="$TMPROOT/fake-dotnet-bin"
mkdir -p "$fakebin"
cat > "$fakebin/dotnet" <<'EOF'
#!/bin/sh
set -eu
out=''
while [ $# -gt 0 ]; do
  case "$1" in
    -o|--output) out=$2; shift 2 ;;
    -o=*|--output=*) out=${1#*=}; shift ;;
    -p:KhaozNativeStage=*) printf '%s\n' "${1#*=}" > "$FAKE_PACK_LOG.native"; shift ;;
    *) shift ;;
  esac
done
[ -n "$out" ] || { echo "fake dotnet: no output directory" >&2; exit 2; }
[ -d "$out" ] || mkdir -p "$out"
printf '%s\n' "$out" > "$FAKE_PACK_LOG"
[ "${FAKE_PACK_FAIL:-0}" = 0 ] || exit 17
for artifact in "$FAKE_PACK_SOURCE"/*; do
  [ -f "$artifact" ] || continue
  target="$out/${artifact##*/}"
  [ -e "$target" ] || cp "$artifact" "$target"
done
EOF
chmod +x "$fakebin/dotnet"

# The fake skips existing packages as the SDK's incremental pack target does.
packrun_actual() {
  _source=$1
  _log=$2
  _fail=$3
  shift 3
  set +e
  (
    cd "$AT" || exit 2
    unset PACK_RELEASED_OK KHAOZENGINE_FEED
    export PATH="$fakebin:$PATH" FAKE_PACK_SOURCE="$_source" FAKE_PACK_LOG="$_log" FAKE_PACK_FAIL="$_fail" \
      KHAOZ_NATIVE_STAGE="$FIXTURE_STAGE" "$@"
    exec sh scripts/pack-local-feed.sh
  ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
}

feedrun() {
  set +e
  (
    cd "$AT" || exit 2
    unset KHAOZENGINE_FEED
    while [ $# -gt 0 ]; do
      case "$1" in *=*) export "${1?}"; shift ;; *) break ;; esac
    done
    exec sh scripts/check-local-feed.sh "$@"
  ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
}

hookrun() {
  set +e
  printf '%s' "$1" | jq -Rs '{tool_input: {command: .}}' \
    | ( cd "$REPO" && sh scripts/hooks/pack-release-guard.sh ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
}
hookrun_feed() {
  set +e
  printf '%s' "$2" | jq -Rs '{tool_input: {command: .}}' \
    | ( cd "$REPO" && KHAOZENGINE_FEED=$1 sh scripts/hooks/pack-release-guard.sh ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
}
denied() { says '"permissionDecision":"deny"'; }
allowed() { [ -s "$OUTFILE" ] && r=1 || r=0; }

help_cases() {
  echo "== help: both scripts print help through relative and absolute paths from a subdirectory =="
  newfixture help 2.0.0
  mkdir -p "$REPO/sub"
  for script in pack-local-feed.sh check-local-feed.sh; do
    for path in "../scripts/$script" "$REPO/scripts/$script"; do
      case "$path" in ../*) form="a relative" ;; *) form="an absolute" ;; esac
      set +e
      ( cd "$REPO/sub" && sh "$path" --help ) >"$OUTFILE" 2>&1
      rc=$?
      set -e
      product_out=$(cat "$OUTFILE")
      check "$script help succeeds through $form path" 0 "$rc"
      says "$script - ";  check "  and prints its header" 0 "$r"
    done
  done
}
group help_cases

staged_cases() {
  echo "== staged: the version carries no tag, so the ritual pack is the ordinary case =="
  newfixture staged 2.0.0
  packrun
  check "wrapper succeeds" 0 "$rc"
  says "2.0.0 is staged";        check "  says the version is staged" 0 "$r"
  says "dotnet pack -c Release -o $REAL/local-feed"
  check "  prints the command it would run, into the checkout's own feed" 0 "$r"
  says "nothing packed";         check "  and did not run it" 0 "$r"
}
group staged_cases

released_cases() {
  echo "== released: the tag exists and HEAD moved past it, which is the #492 window =="
  newfixture released 2.0.0
  tagit 2.0.0
  advance
  packrun
  check "wrapper refuses" 1 "$rc"
  says "v2.0.0 is already a released tag";    check "  names the released tag" 0 "$r"
  says "Bump <KhaozEngineVersion>";           check "  says to bump first" 0 "$r"
  says "PACK_RELEASED_OK=1";                  check "  names the override" 0 "$r"
  absent_says "dotnet pack";                  check "  and never reaches the pack command" 0 "$r"

  echo "== override: the same refused state packs when PACK_RELEASED_OK=1 is set =="
  packrun PACK_RELEASED_OK=1
  check "wrapper succeeds" 0 "$rc"
  says "PACK_RELEASED_OK=1 is set, packing anyway"
  check "  says it is overriding rather than staying silent" 0 "$r"
  says "dotnet pack -c Release -o $REAL/local-feed"
  check "  reaches the pack command" 0 "$r"
}
group released_cases

at_tag_cases() {
  echo "== at-tag: HEAD IS the tag with a clean tree, so a re-pack reproduces the released bytes =="
  newfixture attag 2.0.0
  tagit 2.0.0
  packrun
  check "wrapper succeeds with no override" 0 "$rc"
  says "reproduces the released bytes";  check "  says why it is allowed" 0 "$r"
  says "dotnet pack";                    check "  reaches the pack command" 0 "$r"
}
group at_tag_cases

refresh_cases() {
  echo "== at-tag refresh: stale same-version outputs are rebuilt and other versions remain =="
  newfixture refresh 2.0.0
  OLD_COMMIT=$(cd "$REPO" && git rev-parse HEAD)
  package KhaozEngine.App 2.0.0 "$OLD_COMMIT"
  package KhaozEngine.Gui 2.0.0 "$OLD_COMMIT"
  cp "$FEED/KhaozEngine.App.2.0.0.nupkg" "$FEED/KhaozEngine.App.2.0.0.snupkg"
  cp "$FEED/KhaozEngine.Gui.2.0.0.nupkg" "$FEED/KhaozEngine.Gui.2.0.0.snupkg"
  package KhaozEngine.Legacy 2.0.0 "$OLD_COMMIT"
  cp "$FEED/KhaozEngine.Legacy.2.0.0.nupkg" "$FEED/KhaozEngine.Legacy.2.0.0.snupkg"
  package KhaozEngine.App 1.9.0 "$OLD_COMMIT"
  OLDER_SUM=$(cksum "$FEED/KhaozEngine.App.1.9.0.nupkg")
  STALE_SUM=$(cksum "$FEED/KhaozEngine.App.2.0.0.nupkg")

  advance
  tagit 2.0.0
  TAG_COMMIT=$(cd "$REPO" && git rev-parse 'refs/tags/v2.0.0^{commit}')
  FRESH="$TMPROOT/refresh-fresh"
  mkdir -p "$FRESH"
  package KhaozEngine.App 2.0.0 "$TAG_COMMIT" "$FRESH"
  package KhaozEngine.Gui 2.0.0 "$TAG_COMMIT" "$FRESH"
  cp "$FRESH/KhaozEngine.App.2.0.0.nupkg" "$FRESH/KhaozEngine.App.2.0.0.snupkg"
  cp "$FRESH/KhaozEngine.Gui.2.0.0.nupkg" "$FRESH/KhaozEngine.Gui.2.0.0.snupkg"
  FAKE_LOG="$TMPROOT/refresh-output"

  packrun_actual "$FRESH" "$FAKE_LOG" 1
  check "failed pack is refused" 17 "$rc"
  [ "$(cksum "$FEED/KhaozEngine.App.2.0.0.nupkg")" = "$STALE_SUM" ] && r=0 || r=1
  check "  failed pack leaves the feed unchanged" 0 "$r"
  [ ! -d "$(cat "$FAKE_LOG")" ] && r=0 || r=1
  check "  failed pack removes its scratch directory" 0 "$r"

  packrun_actual "$FRESH" "$FAKE_LOG" 0
  check "wrapper succeeds over stale outputs" 0 "$rc"
  [ "$(cat "$FAKE_LOG" 2>/dev/null || true)" != "$REAL/local-feed" ] && r=0 || r=1
  check "  packs through a fresh output directory" 0 "$r"
  [ ! -d "$(cat "$FAKE_LOG")" ] && r=0 || r=1
  check "  successful pack removes its scratch directory" 0 "$r"
  unzip -p "$FEED/KhaozEngine.App.2.0.0.snupkg" '*.nuspec' | grep -qF "$TAG_COMMIT" && r=0 || r=1
  check "  refreshes the symbol package" 0 "$r"
  [ ! -e "$FEED/KhaozEngine.Legacy.2.0.0.nupkg" ] && [ ! -e "$FEED/KhaozEngine.Legacy.2.0.0.snupkg" ] && r=0 || r=1
  check "  removes obsolete current-version packages" 0 "$r"
  [ "$OLDER_SUM" = "$(cksum "$FEED/KhaozEngine.App.1.9.0.nupkg")" ] && r=0 || r=1
  check "  preserves every other version" 0 "$r"
  feedrun --strict
  check "  refreshed feed passes the strict report" 0 "$rc"
  says "RELEASED   2.0.0  commit $TAG_COMMIT"
  check "  and current packages carry the tag commit" 0 "$r"

  echo "== at-tag-dirty: same commit, dirty tree, so the pack would not reproduce those bytes =="
  ( cd "$REPO" && echo "uncommitted" >> README.md )
  packrun
  check "wrapper refuses" 1 "$rc"
  says "the tree is not clean";  check "  names the dirty tree as the reason" 0 "$r"
  packrun PACK_RELEASED_OK=1
  check "  and the release override does not bypass shared-feed cleanliness" 1 "$rc"
  ATTAG_PRIVATE="$TMPROOT/attag-private"
  packrun PACK_RELEASED_OK=1 KHAOZENGINE_FEED="$ATTAG_PRIVATE"
  check "  while the release override plus a private feed gets through" 0 "$rc"
}
group refresh_cases

report_cases() {
  echo "== check-local-feed: tagged versions are classified by their nuspec commit stamps =="
  newfixture feed 3.0.0
  tagit 1.0.0
  tagit 1.1.0
  TAG_COMMIT=$(cd "$REPO" && git rev-parse 'refs/tags/v1.0.0^{commit}')
  advance
  WRONG_COMMIT=$(cd "$REPO" && git rev-parse HEAD)
  package KhaozEngine.App 1.0.0 "$TAG_COMMIT"
  package KhaozEngine.Gui 1.0.0 "$TAG_COMMIT"
  package KhaozEngine.App 1.1.0 "$TAG_COMMIT"
  package KhaozEngine.Gui 1.1.0 "$WRONG_COMMIT"
  package KhaozEngine.Render2D 3.0.0 "$WRONG_COMMIT"
  # Times deliberately contradict the commit stamps. The matching 1.0.0 files look newer than the tag,
  # while the mismatched 1.1.0 files look older. Commit identity must decide both classifications.
  touch -t 209901010000 "$FEED/KhaozEngine.App.1.0.0.nupkg" "$FEED/KhaozEngine.Gui.1.0.0.nupkg"
  touch -t 200001010000 "$FEED/KhaozEngine.App.1.1.0.nupkg" "$FEED/KhaozEngine.Gui.1.1.0.nupkg"
  feedrun
  check "report succeeds without --strict" 0 "$rc"
  says "RELEASED   1.0.0  commit $TAG_COMMIT";  check "  matching package commits are RELEASED" 0 "$r"
  says "DRIFTED    1.1.0  tag commit $TAG_COMMIT";  check "  any wrong package commit is DRIFTED" 0 "$r"
  says "KhaozEngine.Gui.1.1.0.nupkg: commit $WRONG_COMMIT";  check "  names the wrong package and stamp" 0 "$r"
  says "STAGED     3.0.0  commit $WRONG_COMMIT on origin/main";  check "  a main commit is safely STAGED" 0 "$r"
  says "1 staged, 0 unsafe, 1 released, 1 drifted"
  check "  the summary counts all three" 0 "$r"
  feedrun --strict
  check "--strict fails on a drifted version" 1 "$rc"
  cp "$OUTFILE" "$TMPROOT/feed-default.out"

  echo "== check-local-feed: --version, --current and --all choose the versions checked (#1442) =="
  feedrun --all
  cmp -s "$OUTFILE" "$TMPROOT/feed-default.out" && r=0 || r=1
  check "--all prints exactly what the default walk prints" 0 "$r"
  feedrun --strict --version 1.0.0
  check "--version on a released version passes --strict" 0 "$rc"
  says "RELEASED   1.0.0  commit $TAG_COMMIT";  check "  reports that version" 0 "$r"
  absent_says "1.1.0";                          check "  without judging the drifted one" 0 "$r"
  absent_says "3.0.0";                          check "  or the staged one" 0 "$r"
  says "0 staged, 0 unsafe, 1 released, 0 drifted";  check "  and counts one version" 0 "$r"
  feedrun --version 1.1.0 --strict
  check "--version on a drifted version fails --strict" 1 "$rc"
  says "DRIFTED    1.1.0  tag commit $TAG_COMMIT";  check "  with the same DRIFTED line" 0 "$r"
  says "KhaozEngine.Gui.1.1.0.nupkg: commit $WRONG_COMMIT";  check "  and the same package detail" 0 "$r"
  feedrun --current --strict
  check "--current passes --strict on the staged version" 0 "$rc"
  says "STAGED     3.0.0  commit $WRONG_COMMIT on origin/main"
  check "  reads <KhaozEngineVersion> from Directory.Build.props" 0 "$r"
  says "1 staged, 0 unsafe, 0 released, 0 drifted";  check "  and checks only it" 0 "$r"
  feedrun --strict --version 9.0.0
  check "--version absent from the feed is a quiet success" 0 "$rc"
  says "holds no KhaozEngine 9.0.0 packages; nothing to check";  check "  and names the version" 0 "$r"
  feedrun --version 1.0
  check "--version rejects a value that is not X.Y.Z" 2 "$rc"
  feedrun --version
  check "--version without a value is a usage error" 2 "$rc"
  feedrun --current --version 1.0.0
  check "two scopes together are a usage error" 2 "$rc"
  says "at most one of --all, --current and --version";  check "  and says so" 0 "$r"
  ( cd "$REPO" && sed 's/<KhaozEngineVersion>3.0.0</<KhaozEngineVersion></' Directory.Build.props > props.tmp \
    && mv props.tmp Directory.Build.props )
  feedrun --current
  check "--current without a readable version is a usage error" 2 "$rc"
}
group report_cases

detail_cases() {
  echo "== check-local-feed: per-package details keep their wording and order =="
  # package_nuspec <file> <repository-element> [nonl] -> a package whose nuspec carries exactly that
  # repository element. nonl drops the nuspec's final newline, the shape the SDK writes.
  package_nuspec() {
    _pn_dir="$TMPROOT/nuspec-$1"
    mkdir -p "$_pn_dir"
    printf '<?xml version="1.0" encoding="utf-8"?>\n<package>\n  <metadata>\n    %s\n  </metadata>\n</package>' \
      "$2" > "$_pn_dir/p.nuspec"
    [ "${3:-}" = nonl ] || printf '\n' >> "$_pn_dir/p.nuspec"
    ( cd "$_pn_dir" && zip -q "$FEED/$1" p.nuspec )
  }
  newfixture details 7.0.0
  tagit 6.0.0
  DTAG=$(cd "$REPO" && git rev-parse 'refs/tags/v6.0.0^{commit}')
  advance
  DMAIN=$(cd "$REPO" && git rev-parse HEAD)
  DOFF=$(cd "$REPO" && echo off | $GIT commit-tree "HEAD^{tree}" -p HEAD)
  repo() { printf '<repository type="git" url="https://example.invalid/repo" commit="%s" />' "$1"; }
  package_nuspec KhaozEngine.App.7.0.0.nupkg "$(repo "$DMAIN")"
  package_nuspec KhaozEngine.Gui.7.0.0.nupkg "$(repo "$DOFF")"
  package_nuspec KhaozEngine.Net.7.0.0.nupkg '<repository type="git" url="https://example.invalid/repo" />'
  package_nuspec KhaozEngine.Ui.7.0.0.nupkg "$(repo "$DMAIN")" nonl
  package_nuspec KhaozEngine.App.7.0.0.snupkg "$(repo "$DMAIN")"
  package_nuspec KhaozEngine.Gui.7.0.0.snupkg "$(repo "$DOFF")" nonl
  package_nuspec KhaozEngine.App.6.0.0.nupkg "$(repo "$DTAG")"
  package_nuspec KhaozEngine.Gui.6.0.0.nupkg '<repository type="git" />'
  package_nuspec KhaozEngine.Net.6.0.0.snupkg "$(repo "$DMAIN")" nonl
  touch -t 202601020304 "$FEED"/*.nupkg "$FEED"/*.snupkg
  touch -t 202601020506 "$FEED/KhaozEngine.Gui.7.0.0.snupkg"
  feedrun --strict
  check "the mixed feed fails --strict" 1 "$rc"
  cat > "$TMPROOT/details.expected" <<EOF
  UNSAFE     7.0.0  packed 2026-01-02 05:06  (no v7.0.0 tag)
             KhaozEngine.Gui.7.0.0.nupkg: commit $DOFF not on origin/main
             KhaozEngine.Net.7.0.0.nupkg: no repository commit in nuspec
             KhaozEngine.Gui.7.0.0.snupkg: commit $DOFF not on origin/main
  DRIFTED    6.0.0  tag commit $DTAG  packed 2026-01-02 03:04
             KhaozEngine.Gui.6.0.0.nupkg: no repository commit in nuspec
             KhaozEngine.Net.6.0.0.snupkg: commit $DMAIN
check-local-feed: 0 staged, 1 unsafe, 0 released, 1 drifted (feed: $REAL/local-feed).
check-local-feed: an UNSAFE staged version contains a package commit not on origin/main (#1135).
                  Do not vendor it from the shared feed. Re-pack from origin/main, or use an
                  explicit private KHAOZENGINE_FEED for intentional branch builds.
check-local-feed: a DRIFTED version contains a build its tag does not describe (#492, #1136).
                  Do not vendor it into a consumer. Re-pack from a checkout of the tag or
                  restore the published copy from GitHub Packages.
EOF
  cmp -s "$OUTFILE" "$TMPROOT/details.expected" && r=0 || r=1
  check "  prints every status line, detail line and note exactly" 0 "$r"
  [ "$r" = 0 ] || diff "$TMPROOT/details.expected" "$OUTFILE" || true
  feedrun --version 7.0.0
  says "UNSAFE     7.0.0  packed 2026-01-02 05:06  (no v7.0.0 tag)"
  check "  the scoped run prints the same version line" 0 "$r"
  says "KhaozEngine.Gui.7.0.0.snupkg: commit $DOFF not on origin/main"
  check "  and the same details" 0 "$r"
}
group detail_cases

clean_feed_cases() {
  echo "== check-local-feed: a clean feed and a missing feed are both quiet successes =="
  newfixture cleanfeed 3.0.0
  tagit 1.0.0
  CLEAN_TAG_COMMIT=$(cd "$REPO" && git rev-parse 'refs/tags/v1.0.0^{commit}')
  package KhaozEngine.App 1.0.0 "$CLEAN_TAG_COMMIT"
  feedrun --strict
  check "--strict passes when every released package matches its tag" 0 "$rc"
  rm -rf "$FEED"
  feedrun --strict
  check "no feed at all is not a failure" 0 "$rc"
  says "nothing to check";  check "  and says so" 0 "$r"
}
group clean_feed_cases

worktree_cases() {
  echo "== worktree: a pack from a linked worktree lands in the MAIN checkout's feed (#1063) =="
  newfixture wtmain 2.0.0
  addworktree
  WTREAL=$(cd "$WT" && pwd -P)
  packrun
  check "wrapper succeeds from the worktree" 0 "$rc"
  says "feed is $REAL/local-feed";                    check "  resolves the main checkout's feed" 0 "$r"
  says "dotnet pack -c Release -o $REAL/local-feed";  check "  and packs into it" 0 "$r"
  absent_says "$WTREAL/local-feed";                   check "  never into the worktree's own feed" 0 "$r"
  absent_says "-o ./local-feed";                      check "  nor into a cwd-relative one" 0 "$r"
  [ -d "$WT/local-feed" ] && r=0 || r=1
  check "  the worktree still gets the local-feed its nuget.config source needs" 0 "$r"
  WT_COMMIT=$(cd "$WT" && git rev-parse HEAD)
  package KhaozEngine.App 2.0.0 "$WT_COMMIT"
  feedrun
  check "report succeeds from the worktree" 0 "$rc"
  says "STAGED     2.0.0  commit $WT_COMMIT on origin/main"
  check "  reads the safe package in the main checkout's feed" 0 "$r"
  says "(feed: $REAL/local-feed)";   check "  and names that feed" 0 "$r"

  echo "== worktree: the released-version guard still runs in front of the resolved feed =="
  tagit 2.0.0
  ( cd "$WT" && echo "more" >> README.md && $GIT add -A && $GIT commit -q --no-verify -m "chore: more" )
  packrun
  check "wrapper refuses from the worktree" 1 "$rc"
  says "feed is $REAL/local-feed";            check "  names the feed it refused to write" 0 "$r"
  says "v2.0.0 is already a released tag";    check "  names the released tag" 0 "$r"
  absent_says "dotnet pack";                  check "  and never reaches the pack command" 0 "$r"
  packrun PACK_RELEASED_OK=1
  check "  the release override does not bypass the shared-feed boundary" 1 "$rc"
  says "not an ancestor of origin/main";  check "  names the remaining refusal" 0 "$r"
  RELEASED_PRIVATE="$TMPROOT/released-private"
  packrun PACK_RELEASED_OK=1 KHAOZENGINE_FEED="$RELEASED_PRIVATE"
  check "  release override plus a private feed gets through" 0 "$rc"
  says "dotnet pack -c Release -o $RELEASED_PRIVATE";  check "  into only the private feed" 0 "$r"
}
group worktree_cases

shared_boundary_cases() {
  echo "== unmerged worktree: shared feed refuses it, private feed allows it (#1135) =="
  newfixture unmerged 4.0.0
  addworktree
  MAIN_COMMIT=$(cd "$REPO" && git rev-parse refs/remotes/origin/main)
  ( cd "$WT" && echo "branch" >> README.md && $GIT add -A && $GIT commit -q --no-verify -m "chore: branch" )
  BRANCH_COMMIT=$(cd "$WT" && git rev-parse HEAD)
  packrun
  check "shared-feed pack refuses the unmerged HEAD" 1 "$rc"
  says "Refusing to pack the shared feed";  check "  names the shared-feed boundary" 0 "$r"
  says "HEAD $BRANCH_COMMIT is not an ancestor of origin/main $MAIN_COMMIT"
  check "  prints both commits" 0 "$r"
  says "KHAOZENGINE_FEED";  check "  points to the private-feed escape path" 0 "$r"
  absent_says "dotnet pack";  check "  never reaches the shared pack command" 0 "$r"
  packrun KHAOZENGINE_FEED="$REAL/local-feed"
  check "an absolute override naming the shared feed is still refused" 1 "$rc"
  says "not an ancestor of origin/main";  check "  keeps the ancestry guard" 0 "$r"
  packrun KHAOZENGINE_FEED=../../local-feed
  check "a relative override resolving to the shared feed is still refused" 1 "$rc"
  says "not an ancestor of origin/main";  check "  canonicalizes before deciding" 0 "$r"
  packrun KHAOZENGINE_FEED="$REAL/missing/../local-feed"
  check "a shared alias behind a missing component is still refused" 1 "$rc"
  says "not an ancestor of origin/main";  check "  normalizes missing components before deciding" 0 "$r"
  ALT="$TMPROOT/unmerged-private"
  packrun KHAOZENGINE_FEED="$ALT"
  check "explicit private-feed pack succeeds" 0 "$rc"
  says "dotnet pack -c Release -o $ALT";  check "  reaches only the private feed" 0 "$r"

  echo "== dirty tree: shared feed refuses it, private feed allows it (#1135) =="
  UNMERGED_REPO=$REPO
  UNMERGED_FEED=$FEED
  UNMERGED_WT=$WT
  newfixture dirtyshared 6.0.0
  echo "dirty" >> "$REPO/README.md"
  packrun
  check "shared-feed pack refuses a dirty tree" 1 "$rc"
  says "the worktree is not clean";  check "  names uncommitted package bytes" 0 "$r"
  packrun KHAOZENGINE_FEED="$REAL/missing/../local-feed"
  check "a dirty tree cannot use a missing-component shared alias" 1 "$rc"
  says "the worktree is not clean";  check "  retains the cleanliness guard" 0 "$r"
  DIRTY_PRIVATE="$TMPROOT/dirty-private"
  packrun KHAOZENGINE_FEED="$DIRTY_PRIVATE"
  check "dirty private-feed pack succeeds" 0 "$rc"
  says "dotnet pack -c Release -o $DIRTY_PRIVATE";  check "  reaches only the private feed" 0 "$r"
  NESTED_PRIVATE="$TMPROOT/private-missing/nested/feed"
  packrun KHAOZENGINE_FEED="$NESTED_PRIVATE"
  check "a nonexistent nested private feed remains allowed" 0 "$rc"
  says "dotnet pack -c Release -o $NESTED_PRIVATE";  check "  keeps the distinct private path" 0 "$r"
  packrun KHAOZENGINE_FEED="$REPO/Directory.Build.props/feed"
  check "an unresolvable feed path fails closed" 1 "$rc"
  says "cannot be resolved safely";  check "  explains the path refusal" 0 "$r"

  echo "== staged report: package commits outside origin/main are unsafe (#1135) =="
  REPO=$UNMERGED_REPO
  FEED=$UNMERGED_FEED
  WT=$UNMERGED_WT
  AT=$WT
  package KhaozEngine.App 4.0.0 "$BRANCH_COMMIT"
  feedrun
  check "unsafe staged report succeeds without --strict" 0 "$rc"
  says "UNSAFE     4.0.0";  check "  flags the staged version" 0 "$r"
  says "KhaozEngine.App.4.0.0.nupkg: commit $BRANCH_COMMIT not on origin/main"
  check "  names the package and unmerged commit" 0 "$r"
  says "0 staged, 1 unsafe, 0 released, 0 drifted";  check "  counts unsafe separately" 0 "$r"
  feedrun --strict
  check "--strict fails on an unsafe staged version" 1 "$rc"
}
group shared_boundary_cases

safe_report_cases() {
  echo "== staged report: a package commit on origin/main remains safe =="
  newfixture stagedmain 5.0.0
  MAIN_COMMIT=$(cd "$REPO" && git rev-parse refs/remotes/origin/main)
  package KhaozEngine.App 5.0.0 "$MAIN_COMMIT"
  feedrun --strict
  check "safe staged report passes --strict" 0 "$rc"
  says "STAGED     5.0.0  commit $MAIN_COMMIT on origin/main"
  check "  prints the package commit and ancestry" 0 "$r"
}
group safe_report_cases

override_cases() {
  echo "== KHAOZENGINE_FEED: one override moves the pack and the report together =="
  newfixture wtoverride 2.0.0
  addworktree
  ALT="$TMPROOT/altfeed"
  mkdir -p "$ALT"
  ALT_COMMIT=$(cd "$WT" && git rev-parse HEAD)
  package KhaozEngine.App 9.9.9 "$ALT_COMMIT" "$ALT"
  packrun KHAOZENGINE_FEED="$ALT"
  check "wrapper succeeds with the override" 0 "$rc"
  says "dotnet pack -c Release -o $ALT";  check "  packs into the override" 0 "$r"
  absent_says "$REAL/local-feed";         check "  instead of the main checkout's feed" 0 "$r"
  feedrun KHAOZENGINE_FEED="$ALT"
  check "report succeeds with the override" 0 "$rc"
  says "STAGED     9.9.9  commit $ALT_COMMIT on origin/main";  check "  reads the same safe override" 0 "$r"
  feedrun KHAOZENGINE_FEED="$ALT" --feed "$FEED"
  says "nothing to check";   check "  and --feed still beats it" 0 "$r"
  absent_says "9.9.9";       check "  without reading the override" 0 "$r"

  echo "== KHAOZENGINE_FEED: a relative override resolves against the toplevel the scripts cd to =="
  WTREAL=$(cd "$WT" && pwd -P)
  mkdir -p "$WT/relfeed"
  package KhaozEngine.App 8.8.8 "$ALT_COMMIT" "$WT/relfeed"
  packrun KHAOZENGINE_FEED=relfeed
  check "wrapper succeeds with a relative override" 0 "$rc"
  says "dotnet pack -c Release -o $WTREAL/relfeed";  check "  packs into it, made absolute" 0 "$r"
  feedrun KHAOZENGINE_FEED=relfeed
  says "STAGED     8.8.8  commit $ALT_COMMIT on origin/main";  check "  the report reads the same place" 0 "$r"
  mkdir -p "$WT/sub"
  set +e
  ( cd "$WT/sub" && env -u PACK_RELEASED_OK KHAOZENGINE_FEED=relfeed KHAOZ_NATIVE_STAGE="$FIXTURE_STAGE" sh ../scripts/pack-local-feed.sh --dry-run ) >"$OUTFILE" 2>&1
  rc=$?
  set -e
  product_out=$(cat "$OUTFILE")
  check "  from a subdirectory too" 0 "$rc"
  says "dotnet pack -c Release -o $WTREAL/relfeed";  check "  the toplevel is the base" 0 "$r"
  absent_says "$WTREAL/sub/relfeed";                  check "  not the directory it ran from" 0 "$r"
}
group override_cases

separate_git_dir_cases() {
  echo "== a layout with no main checkout to find refuses rather than guessing a feed =="
  newfixture sepdir 2.0.0
  ( cd "$REPO" && $GIT init -q --separate-git-dir "$TMPROOT/sepdir-gitdir" . >/dev/null 2>&1 )
  packrun
  check "wrapper refuses under a separate git dir" 1 "$rc"
  says "set KHAOZENGINE_FEED";  check "  and asks for the override" 0 "$r"
  absent_says "dotnet pack";    check "  never reaching the pack command" 0 "$r"
  packrun KHAOZENGINE_FEED="$TMPROOT/sepfeed"
  check "  the override gets it through" 0 "$rc"
  feedrun
  check "report refuses the same layout as a usage error" 2 "$rc"
  feedrun KHAOZENGINE_FEED="$TMPROOT/sepfeed"
  check "  and the override gets it through" 0 "$rc"
}
group separate_git_dir_cases

native_stage_cases() {
  echo "== native stage resolution before any package is written =="
  newfixture native-stage 2.0.0
  native_id=$(git -C "$REPO" rev-parse HEAD:native)
  build_commit=$(git -C "$REPO" rev-parse HEAD)
  advance
  cache_root="$TMPROOT/cache"
  cached_stage="$cache_root/khaozengine/native-stage/$native_id"
  private_feed="$TMPROOT/native-private-feed"
  log="$TMPROOT/native-pack"
  FRESH="$TMPROOT/native-fresh"
  package KhaozEngine.App 2.0.0 "$build_commit" "$FRESH"
  gh_bin="$TMPROOT/gh-bin"
  mkdir "$gh_bin"
  cat > "$gh_bin/gh" <<'EOF'
#!/bin/sh
set -eu
if [ "${GH_FORBID:-}" = 1 ]; then
  touch "$GH_FIXTURE/unexpected-request"
  exit 2
fi
case "$1" in
  run)
    [ "$2 $3 $4 $5 $6 $7 $8" = 'list --repo APKiwiOrg/KhaozEngine --workflow product-ci.yml --status success' ]
    cat "$GH_FIXTURE/runs.json"
    ;;
  api)
    [ "$2" = --include ]
    for endpoint do :; done
    case "$endpoint" in repos/APKiwiOrg/KhaozEngine/*) ;; *) exit 2 ;; esac
    file=$(printf '%s' "${endpoint#repos/APKiwiOrg/KhaozEngine/}" | tr / _)
    printf 'HTTP/2 200 OK\r\nContent-Type: application/octet-stream\r\n\r\n'
    cat "$GH_FIXTURE/$file"
    ;;
  *) exit 2 ;;
esac
EOF
  chmod +x "$gh_bin/gh"
  export PATH="$gh_bin:$PATH"
  export GH_FIXTURE="$TMPROOT/gh-artifacts"
  stale_stage="$TMPROOT/stale-native-stage"
  python3 -B "$here/pack-stage-fixture.py" stage "$REPO" "$stale_stage" stale-inputs
  newer_stage="$TMPROOT/newer-native-stage"
  python3 -B "$here/pack-stage-fixture.py" stage "$REPO" "$newer_stage"
  newer_commit=$(git -C "$REPO" rev-parse HEAD)
  python3 -B "$here/pack-stage-fixture.py" publish "$GH_FIXTURE" 1 "$stale_stage" "$newer_commit"
  python3 -B "$here/pack-stage-fixture.py" publish "$GH_FIXTURE" 2 "$FIXTURE_STAGE" "$build_commit"
  python3 -B "$here/pack-stage-fixture.py" publish "$GH_FIXTURE" 3 "$newer_stage" "$newer_commit"
  printf '[{"databaseId":2,"createdAt":"2026-11-28T00:00:00Z","event":"push","headSha":"%s"},{"databaseId":1,"createdAt":"2026-11-30T00:00:00Z","event":"push","headSha":"%s"},{"databaseId":3,"createdAt":"2026-11-29T00:00:00Z","event":"push","headSha":"%s"}]\n' \
    "$build_commit" "$newer_commit" "$newer_commit" > "$GH_FIXTURE/runs.json"

  native_pack() {
    rm -f "$log" "$log.native"
    packrun_actual "$FRESH" "$log" 0 KHAOZENGINE_FEED="$private_feed" XDG_CACHE_HOME="$cache_root" KHAOZ_NATIVE_STAGE="$1"
  }

  native_pack "$FIXTURE_STAGE"
  check "explicit stage packs" 0 "$rc"
  check "  explicit stage reaches native pack" "$FIXTURE_STAGE" "$(cat "$log.native" 2>/dev/null || true)"

  native_pack "$stale_stage"
  check "stale explicit stage refuses despite a hosted match" 21 "$rc"
  [ ! -e "$log" ] && r=0 || r=1
  check "  stale stage never invokes a pack" 0 "$r"

  native_pack ''
  check "hosted stage selects the newest eligible matching checkout" 0 "$rc"
  check "  downloaded stage reaches native pack via the cache" "$cached_stage" "$(cat "$log.native" 2>/dev/null || true)"
  cmp "$newer_stage/inventory.json" "$cached_stage/inventory.json" >/dev/null 2>&1 && r=0 || r=1
  check "  cached inventory matches the successful run" 0 "$r"

  printf '%s\n' '[{"databaseId":1,"createdAt":"2026-11-29T00:00:00Z","event":"push"}]' > "$GH_FIXTURE/runs.json"
  export GH_FORBID=1
  native_pack ''
  unset GH_FORBID
  check "valid cache hit packs with no matching hosted run" 0 "$rc"
  [ ! -e "$GH_FIXTURE/unexpected-request" ] && r=0 || r=1
  check "  a valid cache hit never requests GitHub" 0 "$r"
  check "  cached stage reaches native pack" "$cached_stage" "$(cat "$log.native" 2>/dev/null || true)"
  packrun KHAOZENGINE_FEED="$private_feed" XDG_CACHE_HOME="$cache_root" KHAOZ_NATIVE_STAGE=
  check "dry run resolves the selected stage" 0 "$rc"
  says "$cached_stage"; check "  dry run reports the stage path" 0 "$r"

  rm -rf "$cached_stage"
  native_pack ''
  check "missing matching stage has a distinct exit code" 22 "$rc"
  [ ! -e "$log" ] && r=0 || r=1
  check "  missing stage never invokes a pack" 0 "$r"

  printf '[{"databaseId":2,"createdAt":"2026-11-28T00:00:00Z","event":"push","headSha":"%s"}]\n' \
    "$newer_commit" > "$GH_FIXTURE/runs.json"
  native_pack ''
  check "coherent artifacts from another checkout do not authenticate the run" 22 "$rc"
  [ ! -e "$log" ] && r=0 || r=1
  check "  mismatched run provenance never causes a pack" 0 "$r"
  rm -rf "$cached_stage"
  printf '%s\n' '[{"databaseId":2,"createdAt":"2026-11-28T00:00:00Z","event":"pull_request","headSha":"ffffffffffffffffffffffffffffffffffffffff"}]' > "$GH_FIXTURE/runs.json"
  native_pack ''
  check "a matching artifact from an unrelated PR commit is refused" 22 "$rc"
  [ ! -e "$log" ] && r=0 || r=1
  check "  an unrelated PR never causes a pack" 0 "$r"
}
group native_stage_cases

if ! command -v jq >/dev/null 2>&1; then
  echo "== hook cases SKIPPED (no jq on PATH) =="
else
  hook_released_cases() {
  echo "== hook: denies the remembered raw command in the released state =="
  newfixture hookreleased 2.0.0
  tagit 2.0.0
  advance
  hookrun "cd $REPO && dotnet pack -c Release -o ./local-feed"
  check "hook exits 0 (it decides by output, never by status)" 0 "$rc"
  denied;  check "  the raw ritual command is denied" 0 "$r"
  says "already a released tag";   check "  the deny reason carries the explanation" 0 "$r"
  says "pack-local-feed.sh";       check "  and points at the wrapper" 0 "$r"

  PRIVATE_FEED="$TMPROOT/hook-private"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  denied;  check "  a literal KHAOZENGINE_FEED output is denied" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release --output \"\$KHAOZENGINE_FEED\""
  denied;  check "  the long output form with a separate value is denied" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release -o=\"\$KHAOZENGINE_FEED\""
  denied;  check "  the short output equals form is denied" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release --output=\"\$KHAOZENGINE_FEED\""
  denied;  check "  the long output form with a literal KHAOZENGINE_FEED is denied" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release -o $PRIVATE_FEED"
  denied;  check "  an expanded KHAOZENGINE_FEED output is denied" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release -o \"$PRIVATE_FEED\""
  denied;  check "  a quoted expanded KHAOZENGINE_FEED output is denied" 0 "$r"

  echo "== hook: the allow paths =="
  hookrun "cd $REPO && PACK_RELEASED_OK=1 dotnet pack -c Release -o ./local-feed"
  allowed;  check "an inline override is allowed through" 0 "$r"
  hookrun "cd $REPO && dotnet pack -c Release -o ./artifacts --no-build"
  allowed;  check "a pack that misses local-feed entirely is not this hook's business" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && dotnet pack -c Release -p:RestoreSources=\"\$KHAOZENGINE_FEED\" -o ./artifacts"
  allowed;  check "a feed mentioned outside the output option does not redirect the pack" 0 "$r"
  hookrun "cd $REPO && sh scripts/pack-local-feed.sh"
  allowed;  check "the wrapper is left to speak for itself" 0 "$r"
  hookrun "cd $REPO && git commit -m 'chore: dotnet pack into local-feed later'"
  allowed;  check "a quoted mention of the command is not the command" 0 "$r"
  hookrun_feed "$REAL/local-feed" "cd $REPO && git commit -m 'chore: dotnet pack -o \"\$KHAOZENGINE_FEED\" later'"
  allowed;  check "a quoted KHAOZENGINE_FEED mention is not the command" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && git commit -m 'chore: dotnet pack -o \"$PRIVATE_FEED\" later'"
  allowed;  check "a quoted expanded feed mention is not the command" 0 "$r"
  hookrun_feed "$PRIVATE_FEED" "cd $REPO && PACK_RELEASED_OK=1 dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  allowed;  check "the release override allows a configured private feed" 0 "$r"
  hookrun "cd $REPO && dotnet build"
  allowed;  check "an unrelated dotnet command is untouched" 0 "$r"
  }
  group hook_released_cases

  hook_worktree_cases() {
  echo "== hook: a raw pack from a linked worktree into the main checkout's feed is still caught =="
  newfixture hookworktree 2.0.0
  addworktree
  tagit 2.0.0
  ( cd "$WT" && echo "more" >> README.md && $GIT add -A && $GIT commit -q --no-verify -m "chore: more" )
  hookrun "cd $WT && dotnet pack -c Release -o $REAL/local-feed"
  denied;  check "the raw command aimed at the resolved feed is denied" 0 "$r"
  }
  group hook_worktree_cases

  hook_unmerged_cases() {
  echo "== hook: an untagged unmerged HEAD cannot write the shared feed =="
  newfixture hookunmerged 2.0.0
  addworktree
  ( cd "$WT" && echo "branch" >> README.md && $GIT add -A && $GIT commit -q --no-verify -m "chore: branch" )
  hookrun "cd $WT && dotnet pack -c Release -o $REAL/local-feed"
  denied;  check "the raw staged pack from an unmerged HEAD is denied" 0 "$r"
  says "not an ancestor of origin/main";  check "  the deny names the ancestry failure" 0 "$r"
  hookrun "cd $WT && PACK_RELEASED_OK=1 dotnet pack -c Release -o $REAL/local-feed"
  denied;  check "  PACK_RELEASED_OK does not bypass the shared-feed boundary" 0 "$r"
  hookrun_feed "$REAL/local-feed" "cd $WT && dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  denied;  check "  a configured shared feed keeps the ancestry guard" 0 "$r"
  UNMERGED_PRIVATE="$TMPROOT/hook-unmerged-private"
  hookrun_feed "$UNMERGED_PRIVATE" "cd $WT && dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  allowed;  check "  a configured private feed allows the unmerged HEAD" 0 "$r"
  }
  group hook_unmerged_cases

  hook_dirty_cases() {
  echo "== hook: an untagged dirty tree cannot write the shared feed =="
  newfixture hookdirty 2.0.0
  echo "dirty" >> "$REPO/README.md"
  hookrun "cd $REPO && dotnet pack -c Release -o $REAL/local-feed"
  denied;  check "the raw staged pack from a dirty tree is denied" 0 "$r"
  says "the worktree is not clean";  check "  the deny names uncommitted package bytes" 0 "$r"
  hookrun_feed "$REAL/local-feed" "cd $REPO && dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  denied;  check "  a configured shared feed keeps the cleanliness guard" 0 "$r"
  DIRTY_HOOK_PRIVATE="$TMPROOT/hook-dirty-private"
  hookrun_feed "$DIRTY_HOOK_PRIVATE" "cd $REPO && dotnet pack -c Release -o \"\$KHAOZENGINE_FEED\""
  allowed;  check "  a configured private feed allows the dirty tree" 0 "$r"
  }
  group hook_dirty_cases

  hook_staged_cases() {
  echo "== hook: stays silent while the version is staged =="
  newfixture hookstaged 2.0.0
  hookrun "cd $REPO && dotnet pack -c Release -o ./local-feed"
  allowed;  check "the ordinary ritual pack is never denied" 0 "$r"
  }
  group hook_staged_cases
fi

groups_wait

echo ""
echo "passed: $pass   failed: $fail"
[ "$fail" -eq 0 ]
