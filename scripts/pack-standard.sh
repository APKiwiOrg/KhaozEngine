# pack-standard.sh - shared "may this version be packed into local-feed" standard. POSIX sh, meant to
# be SOURCED (not executed) by scripts/pack-local-feed.sh (the ritual pack), scripts/check-local-feed.sh
# (the feed report) and scripts/hooks/pack-release-guard.sh (the agent-side deny), so the single
# definition of a safe pack cannot drift between the three. Same shape and same reason as
# scripts/tag-standard.sh, which is the tag half of the same standard and which callers source too
# (this file deliberately sources nothing, so a caller controls its own cwd).
#
# THE HAZARD (issue #492). The finishing ritual packs the CURRENT <KhaozEngineVersion> to local-feed on
# every finish, and the version stays put until someone bumps it. So after v17.30.0 is tagged, the next
# finish still reads 17.30.0, packs it again, and local-feed's 17.30.0 silently becomes a second,
# larger build of a released version number. A consumer vendoring from the feed in that window ships an
# engine build no tag describes, its tag-to-tag adopt sweep reads the wrong release, and "which engine
# build is this?" stops having an answer. GitHub Packages holds the immutable published copy, so nothing
# is lost, but the two disagree and the tag is the one everybody reads.
#
# THE RULE. Packing v<version> into local-feed is allowed when the version is STAGED (no such tag yet,
# which is the ordinary case and the whole point of the ritual), or when HEAD is exactly that tag's
# commit with a clean tree (re-packing then reproduces the released bytes, which is how a pruned or lost
# local-feed is rebuilt). Anything else is a re-pack OVER a release and is refused. The override for a
# deliberate exception is PACK_RELEASED_OK=1, matching the repo's other *_OK escape hatches
# (BACKLOG_FILE_OK, FILESIZE_OK).
#
# Note on the release pack itself: scripts/tag-release.sh creates the tag AFTER the ritual's pack and
# commit, so at tag time no v<version> tag exists yet and the state is plain "staged". The guard is
# silent through a normal release. It only speaks in the window this issue is about, which is the one
# between a tag and the next bump.
#
# WHERE THE FEED IS (issue #1063) is part of the same standard, because the pack and the report have to
# agree on it: pack_feed_dir below is the one answer both use. The shared feed also carries only clean
# commits already on origin/main (#1135). A KHAOZENGINE_FEED outside it may carry a branch build.

# pack_feed_dir -> the feed a pack writes and the report reads, as an absolute path on stdout. Run with
# cwd at the toplevel, which both callers cd to first.
# KHAOZENGINE_FEED wins when set, the same variable consumers' scripts/refresh-engine.sh read. A relative
# value resolves against that toplevel, not against wherever the caller was standing. Otherwise it uses
# pack_shared_feed_dir below.
pack_feed_dir() {
  if [ -n "${KHAOZENGINE_FEED:-}" ]; then
    case "$KHAOZENGINE_FEED" in
      /*) printf '%s' "$KHAOZENGINE_FEED" ;;
      *) printf '%s/%s' "$(pwd -P)" "$KHAOZENGINE_FEED" ;;
    esac
    return 0
  fi
  pack_shared_feed_dir
}

# pack_shared_feed_dir -> the MAIN checkout's local-feed from any worktree. The common git dir is shared
# by every worktree and its parent is the main checkout. A linked worktree's own local-feed is a dead end.
# A bare repository or separate git dir returns 1 rather than guessing a shared location.
pack_shared_feed_dir() {
  _pfc=$(git rev-parse --git-common-dir 2>/dev/null) || return 1
  _pfc=$(CDPATH='' cd -- "$_pfc" 2>/dev/null && pwd -P) || return 1
  [ "${_pfc##*/}" = .git ] || return 1
  _pfc_parent=${_pfc%/*}
  printf '%s/local-feed' "${_pfc_parent:-/}"
}

# pack_dir_identity <path> -> a physical absolute directory identity. Existing components resolve
# symlinks. Missing components are retained, and a later .. removes them exactly as mkdir -p will.
pack_dir_identity() (
  _pdi_path=$1
  case "$_pdi_path" in /*) ;; *) return 1 ;; esac
  _pdi_resolved=/
  _pdi_suffix=''
  _pdi_ifs=$IFS
  _pdi_added_noglob=0
  case $- in *f*) ;; *) set -f; _pdi_added_noglob=1 ;; esac
  IFS=/
  set -- $_pdi_path
  IFS=$_pdi_ifs
  [ "$_pdi_added_noglob" = 0 ] || set +f
  for _pdi_component in "$@"; do
    case "$_pdi_component" in
      ''|.) continue ;;
      ..)
        if [ -n "$_pdi_suffix" ]; then
          _pdi_suffix=${_pdi_suffix%/*}
        elif [ "$_pdi_resolved" != / ]; then
          _pdi_resolved=${_pdi_resolved%/*}
          _pdi_resolved=${_pdi_resolved:-/}
        fi
        ;;
      *)
        if [ -n "$_pdi_suffix" ]; then
          _pdi_suffix="$_pdi_suffix/$_pdi_component"
          continue
        fi
        if [ "$_pdi_resolved" = / ]; then
          _pdi_next="/$_pdi_component"
        else
          _pdi_next="$_pdi_resolved/$_pdi_component"
        fi
        if [ -d "$_pdi_next" ]; then
          CDPATH='' cd -P -- "$_pdi_next" 2>/dev/null || return 1
          _pdi_resolved=$PWD
        elif [ -e "$_pdi_next" ] || [ -L "$_pdi_next" ]; then
          return 1
        else
          _pdi_suffix="/$_pdi_component"
        fi
        ;;
    esac
  done
  if [ "$_pdi_resolved" = / ] && [ -n "$_pdi_suffix" ]; then
    printf '%s' "$_pdi_suffix"
  else
    printf '%s%s' "$_pdi_resolved" "$_pdi_suffix"
  fi
)

# pack_feed_scope <path> -> shared, private or unknown. An unresolvable candidate is unknown so callers
# can fail closed. A repository layout with no implicit shared feed still permits an explicit feed.
pack_feed_scope() {
  _pfs_candidate=$(pack_dir_identity "$1") || { printf unknown; return 0; }
  _pfs_shared=$(pack_shared_feed_dir) || { printf private; return 0; }
  _pfs_shared=$(pack_dir_identity "$_pfs_shared") || { printf unknown; return 0; }
  if [ "$_pfs_candidate" = "$_pfs_shared" ]; then printf shared; else printf private; fi
}

# pack_origin_main_commit -> the current local origin/main commit, or empty when unavailable.
pack_origin_main_commit() {
  git rev-parse -q --verify 'refs/remotes/origin/main^{commit}' 2>/dev/null || true
}

# pack_commit_on_origin_main <commit> -> 0 when commit is an ancestor of current origin/main.
pack_commit_on_origin_main() {
  _pcom_commit=$1
  _pcom_main=$(pack_origin_main_commit)
  [ -n "${_pcom_main:-}" ] || return 1
  git merge-base --is-ancestor "$_pcom_commit" "$_pcom_main" 2>/dev/null
}

# pack_shared_feed_refusal_lines <head-commit> <origin-main-commit> -> the shared-feed refusal.
pack_shared_feed_refusal_lines() {
  _psfr_head=$1
  _psfr_main=$2
  if [ -z "${_psfr_main:-}" ]; then
    echo "Refusing to pack the shared feed: origin/main is unavailable."
    echo "Fetch origin/main, or set KHAOZENGINE_FEED to an explicit private feed."
    return 0
  fi
  echo "Refusing to pack the shared feed."
  echo "HEAD ${_psfr_head:-unknown} is not an ancestor of origin/main $_psfr_main."
  echo "Merge it to main and fetch, or set KHAOZENGINE_FEED to an explicit private feed."
}

# pack_tree_clean -> 0 when tracked and untracked package inputs match HEAD.
pack_tree_clean() {
  [ -z "$(git status --porcelain 2>/dev/null)" ]
}

# pack_shared_feed_dirty_refusal_lines -> the dirty shared-feed refusal.
pack_shared_feed_dirty_refusal_lines() {
  echo "Refusing to pack the shared feed: the worktree is not clean."
  echo "Uncommitted files can change package bytes while the nuspec still stamps HEAD."
  echo "Commit and merge the change, or set KHAOZENGINE_FEED to an explicit private feed."
}

# pack_newest_mtime <path>... -> the newest modification time across the paths in unix seconds, 0 when
# none can be read. One stat process serves the whole list, so a version of many packages costs one.
# GNU and BSD stat disagree on the flag, and picking wrong is not a clean failure: GNU's -f is
# --file-system and its %m is the MOUNT POINT, so `stat -f %m file` succeeds on Linux and returns
# nonsense. Probe for GNU coreutils by its --version, which BSD stat does not have.
pack_newest_mtime() {
  {
    if stat --version >/dev/null 2>&1; then
      stat -c %Y "$@"
    else
      stat -f %m "$@"
    fi
  } 2>/dev/null | awk 'BEGIN { n = 0 } /^[0-9]+$/ { if ($1 + 0 > n) n = $1 + 0 } END { printf "%.0f", n }'
}

# pack_tag_time <tag> -> when the tag was CREATED, in unix seconds (empty when the tag does not exist).
# An annotated tag carries its own taggerdate, which is the number that matters: the release moment. A
# lightweight tag has none, so it falls back to the commit date. Run from anywhere inside the repo.
pack_tag_time() {
  _pt=$(git for-each-ref --format='%(taggerdate:unix)' "refs/tags/$1" 2>/dev/null | head -1)
  [ -n "${_pt:-}" ] || _pt=$(git for-each-ref --format='%(committerdate:unix)' "refs/tags/$1" 2>/dev/null | head -1)
  printf '%s' "${_pt:-}"
}

# pack_release_state <version> -> one word on stdout. Run with cwd anywhere inside the repo.
#   staged        no v<version> tag exists. The ordinary case: packing is the ritual. ALLOWED.
#   at-tag        the tag exists, HEAD is its commit, and the tree is clean. Re-packing reproduces the
#                 released bytes, so it is a rebuild rather than an overwrite. ALLOWED.
#   at-tag-dirty  the tag exists and HEAD is its commit, but the tree carries changes, so the pack would
#                 NOT reproduce the released bytes. REFUSED without the override.
#   released      the tag exists and HEAD is somewhere else. This is the #492 window exactly. REFUSED.
pack_release_state() {
  _pv=$1
  _ptag="v$_pv"
  git rev-parse -q --verify "refs/tags/$_ptag" >/dev/null 2>&1 || { printf staged; return 0; }
  _ptc=$(git rev-parse -q --verify "refs/tags/$_ptag^{commit}" 2>/dev/null || true)
  _phc=$(git rev-parse -q --verify 'HEAD^{commit}' 2>/dev/null || true)
  if [ -n "${_ptc:-}" ] && [ "${_ptc:-x}" = "${_phc:-y}" ]; then
    # Untracked files count: an untracked .cs is compiled into the package just like a modified one, so
    # the plain porcelain listing (which already skips gitignored paths, local-feed included) is the
    # right question to ask.
    if [ -z "$(git status --porcelain 2>/dev/null)" ]; then printf at-tag; else printf at-tag-dirty; fi
    return 0
  fi
  printf released
}

# pack_state_allows <state> -> 0 when that state may pack, 1 when it must be refused.
pack_state_allows() {
  case "$1" in
    staged|at-tag) return 0 ;;
    *) return 1 ;;
  esac
}

# pack_override_set -> 0 when PACK_RELEASED_OK=1 is in the environment.
pack_override_set() { [ "${PACK_RELEASED_OK:-}" = 1 ]; }

# pack_refusal_lines <version> <state> -> the explanation, one line per line of output, shared by the
# wrapper (which prints it) and the PreToolUse hook (which folds it into its deny reason), so the two
# cannot come to say different things.
pack_refusal_lines() {
  _rv=$1; _rs=$2
  echo "Refusing to pack $_rv into local-feed: v$_rv is already a released tag."
  if [ "$_rs" = at-tag-dirty ]; then
    echo "HEAD is v$_rv but the tree is not clean, so this pack would not reproduce the released bytes."
  else
    echo "HEAD is not v$_rv, so this pack would overwrite the released $_rv in the feed with a larger"
    echo "build of the same version number. A consumer vendoring from the feed would then ship an engine"
    echo "build no tag describes, and its tag-to-tag adopt sweep would read the wrong release (#492)."
  fi
  echo "Bump <KhaozEngineVersion> in Directory.Build.props first, add the CHANGELOG entry, then pack."
  echo "Deliberate exception (rebuilding a pruned feed, a known-good re-pack): PACK_RELEASED_OK=1."
}
