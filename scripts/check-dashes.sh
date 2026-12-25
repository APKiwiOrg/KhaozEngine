#!/bin/sh
# Template-managed: canonical copy is game-template/scripts/check-dashes.sh. Do not hand-edit in a game repo:
# change it in the template and re-propagate (scaffold-game-repo skill). Commits are gated by the pre-commit template-sync check.
# check-dashes.sh - enforce the em/en-dash ban (global CLAUDE.md writing style, restated in this
# repo's AGENTS.md) in .md/.cs files. Two modes so the local hook and CI cannot drift apart on what
# counts as a violation:
#
#   (default)   staged mode - checks only ADDED lines in the currently staged diff. What
#               .githooks/pre-commit runs at commit time: pre-existing dashes elsewhere in a touched
#               file are ignored, only what you are adding is checked.
#   --tree      whole-tree mode - checks every tracked .md/.cs file: its content in the index, or its
#               working copy when that differs. An untracked file is not checked. What CI runs, so a
#               commit that bypassed the hook (--no-verify, another IDE, the GitHub web UI) still gets
#               caught.
set -eu

mode=${1:-staged}

case "$mode" in
  --tree)
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    # The index holds every file in a few packs, so only what differs on disk is opened. A symbolic link is
    # read from disk too, because its blob is only the name of its target.
    git diff --name-only --no-renames --ignore-submodules=all --relative -z -- '*.md' '*.cs' > "$work/changed" || exit 2
    git ls-files -s -z -- '*.md' '*.cs' > "$work/index" || exit 2
    status=0
    errors=$(LC_ALL=C git grep --cached --no-recurse-submodules --no-color -l -z -F -e '—' -e '–' -- '*.md' '*.cs' \
      2>&1 > "$work/hits") || status=$?
    # git grep exits 1 on no match, and only prints an error for a blob it could not read.
    case "$errors" in *error:*) status=2 ;; esac
    [ -z "$errors" ] || printf '%s\n' "$errors" >&2
    if [ "$status" -gt 1 ]; then exit 2; fi
    {
      tr '\0' '\n' < "$work/changed"
      tr '\0' '\n' < "$work/index" | awk '/^120000 / { sub(/^[^\t]*\t/, ""); print }'
    } > "$work/disk"
    hit=$({
      tr '\0' '\n' < "$work/hits" | awk 'side == "disk" { disk[$0] = 1; next } !($0 in disk)' side=disk "$work/disk" side=hits -
      tr '\n' '\0' < "$work/disk" | LC_ALL=C xargs -0 grep -lF -e '—' -e '–' -- 2>/dev/null || true
    } | LC_ALL=C sort -u)
    if [ -n "$hit" ]; then
      echo "check-dashes: em-dash or en-dash found in tracked .md/.cs files (banned in shipped text):" >&2
      printf '%s\n' "$hit" | sed 's/^/  /' >&2
      exit 1
    fi
    ;;
  staged)
    added=$(git diff --cached --unified=0 -- '*.md' '*.cs' 2>/dev/null | grep -E '^\+' | grep -vE '^\+\+\+' || true)
    if printf '%s' "$added" | LC_ALL=C grep -qF -e '—' -e '–'; then
      echo "check-dashes: staged .md/.cs additions contain an em-dash or en-dash (banned in shipped text)." >&2
      exit 1
    fi
    ;;
  *)
    echo "check-dashes: unknown mode '$mode' (expected: staged, --tree)" >&2
    exit 2
    ;;
esac
