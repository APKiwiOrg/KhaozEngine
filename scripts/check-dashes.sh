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
# Bytes, so that no tool stops at a name or a line in another encoding.
export LC_ALL=C

mode=${1:-staged}

case "$mode" in
  --tree)
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    # The index holds every file in a few packs, so only what differs on disk is opened. A symbolic link is
    # read from disk too, because its blob is only the name of its target. The list of what differs comes first,
    # so a file that is staged meanwhile is still judged.
    git diff --name-only --no-renames --ignore-submodules=all --relative -z -- '*.md' '*.cs' > "$work/changed" || exit 2
    git ls-files -s -z -- '*.md' '*.cs' > "$work/index" || exit 2
    status=0
    errors=$(git grep --cached --no-recurse-submodules --no-color -l -z -F -e '—' -e '–' -- '*.md' '*.cs' \
      2>&1 > "$work/hits") || status=$?
    # git grep exits 1 on no match, and only prints an error for a blob it could not read.
    case "$errors" in *error:*) status=2 ;; esac
    [ -z "$errors" ] || printf '%s\n' "$errors" >&2
    if [ "$status" -gt 1 ]; then exit 2; fi
    # One name on each line, with \001 for a newline inside a name.
    for list in changed index hits; do tr '\0\n' '\n\001' < "$work/$list" > "$work/$list.lines" || exit 2; done
    awk -v found="$work/found" '
      side == "changed" { disk[$0] = 1; print; next }
      side == "index" { if (sub(/^120000 [^\t]*\t/, "") && !($0 in disk)) { disk[$0] = 1; print }; next }
      !($0 in disk) { print > found }
    ' side=changed "$work/changed.lines" side=index "$work/index.lines" side=hits "$work/hits.lines" \
      > "$work/disk.lines" || exit 2
    tr '\n\001' '\0\n' < "$work/disk.lines" > "$work/disk" || exit 2
    # A deleted file is still listed, and grep exits 1 on no match.
    xargs -0 sh -c '
      for f; do shift; if [ -f "$f" ]; then set -- "$@" "$f"; fi; done
      [ "$#" -eq 0 ] || grep -lF -e "—" -e "–" -- "$@" || [ $? -eq 1 ]
    ' sh < "$work/disk" >> "$work/found" || exit 2
    if [ -s "$work/found" ]; then
      echo "check-dashes: em-dash or en-dash found in tracked .md/.cs files (banned in shipped text):" >&2
      tr '\001' '?' < "$work/found" | sort -u | sed 's/^/  /' >&2
      exit 1
    fi
    ;;
  staged)
    diff=$(git diff --cached --unified=0 -- '*.md' '*.cs') || exit 2
    added=$(printf '%s\n' "$diff" | awk '/^\+/ && !/^\+\+\+/ && (index($0, "—") || index($0, "–"))') || exit 2
    if [ -n "$added" ]; then
      echo "check-dashes: staged .md/.cs additions contain an em-dash or en-dash (banned in shipped text)." >&2
      exit 1
    fi
    ;;
  *)
    echo "check-dashes: unknown mode '$mode' (expected: staged, --tree)" >&2
    exit 2
    ;;
esac
