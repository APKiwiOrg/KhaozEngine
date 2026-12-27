#!/bin/sh
# Keep personal absolute home paths out of tracked text.
# Default: inspect added staged lines, like check-dashes.sh. --tree: inspect all tracked text for CI, each file
# from the index or from its working copy when that differs. An untracked file is not inspected.
# Allow the hosted runner accounts (runner on Linux and macOS, runneradmin on Windows), Shared and
# angle-bracket placeholders. Published renderer evidence records runner paths verbatim.
# .home-paths-ignore holds exceptional pathspecs, one per line, with blank lines and # comments ignored.
# Staged mode reads that list from the index.
# Exit 0 clean, 1 on a violation, 2 on bad usage or a git error.
set -eu
# Bytes, so that no tool stops at a name or a line in another encoding.
export LC_ALL=C

mode=${1:-staged}
case "$mode" in
  staged|--tree) ;;
  *) echo "check-home-paths: unknown mode '$mode' (expected: staged, --tree)" >&2; exit 2 ;;
esac
top=$(git rev-parse --show-toplevel 2>/dev/null) || {
  echo 'check-home-paths: not inside a git work tree' >&2
  exit 2
}
cd "$top"
g() { git -c core.quotePath=false "$@"; }

ignore=
if [ "$mode" = --tree ]; then
  if [ -f .home-paths-ignore ]; then ignore=$(cat .home-paths-ignore); fi
elif g cat-file -e :.home-paths-ignore 2>/dev/null; then
  ignore=$(g show :.home-paths-ignore)
fi
specs=$(printf '%s\n' "$ignore" | sed 's/^[[:space:]]*//; s/[[:space:]]*$//')
set -- .
while IFS= read -r spec; do
  case "$spec" in ''|'#'*) continue ;; esac
  set -- "$@" ":(exclude)$spec"
done <<EOF
$specs
EOF

# Windows separators may be escaped in source or JSON. The memory form uses a dash as its separator.
home_pattern='/Users/([-A-Za-z0-9._+@ ]+|<[^>]+>)/|/home/([-A-Za-z0-9._+@ ]+|<[^>]+>)/|[A-Za-z]:\\+[Uu][Ss][Ee][Rr][Ss]\\+([-A-Za-z0-9._+@ ]+|<[^>]+>)\\+|-Users-([A-Za-z0-9._+@ ]+|<[^>]+>)-'
classify='
BEGIN { pattern = ENVIRON["CHECK_HOME_PATTERN"] }
{
  if (!match($0, /:[0-9]+:/)) next
  file = substr($0, 1, RSTART - 1)
  line = substr($0, RSTART + 1, RLENGTH - 2)
  text = substr($0, RSTART + RLENGTH)
  while (match(text, pattern)) {
    path = substr(text, RSTART, RLENGTH)
    text = substr(text, RSTART + RLENGTH)
    name = path
    if (name ~ /^-Users-/) {
      sub(/^-Users-/, "", name)
      sub(/-$/, "", name)
    } else {
      sub(/^\/(Users|home)\//, "", name)
      sub(/^[A-Za-z]:\\+[Uu][Ss][Ee][Rr][Ss]\\+/, "", name)
      sub(/[\/\\]+$/, "", name)
    }
    if (name == "runner" || name == "runneradmin" || name == "Shared" || name ~ /^<[^>]+>$/) continue
    printf "check-home-paths: %s:%s: absolute home path %s\n", file, line, path
  }
}'

# Keep new-file line numbers even when a user configures diff.interHunkContext.
added_lines='
/^diff --git / { hdr = 1; next }
hdr && /^\+\+\+ / { file = substr($0, 7); sub(/\t$/, "", file); next }
/^@@ / {
  hdr = 0
  h = $0
  sub(/^@@ -[0-9,]+ \+/, "", h)
  sub(/[^0-9].*$/, "", h)
  ln = h + 0
  next
}
hdr { next }
/^\+/ { print file ":" ln ":" substr($0, 2); ln++; next }
/^ / { ln++ }'

# A program for sh -c, because xargs cannot call a function. It takes git grep arguments. git grep exits 1 on no
# match, and only prints an error for a blob it could not read. Every form of home_pattern holds one of these strings,
# and git finds a string far faster than the pattern.
search='
  exec 3>&1
  errors=$(git -c core.quotePath=false -c grep.column=false --no-pager grep -I -n -i -F --no-color \
    -e /users/ -e /home/ -e "users\\" -e -users- "$@" 2>&1 >&3)
  status=$?
  case "$errors" in *error:*) status=2 ;; esac
  [ -z "$errors" ] || printf "%s\n" "$errors" >&2
  [ "$status" -le 1 ]'

# tree_refs <pathspec>...: path:line:text for every tracked line that search finds. The index holds every file in a
# few packs, so only a file that differs on disk is opened. One list decides which side answers for a file. It comes
# first, and its files are left out of the index that is searched, so a file that is staged meanwhile is still judged.
tree_refs() {
  g diff --name-only --no-renames --ignore-submodules=all -z -- "$@" > "$work/changed" || return 2
  index=$(git rev-parse --git-path index) || return 2
  if [ -f "$index" ]; then cp "$index" "$work/index" || return 2; fi
  GIT_INDEX_FILE="$work/index" git update-index -z --force-remove --stdin < "$work/changed" || return 2
  GIT_INDEX_FILE="$work/index" sh -c "$search" sh --cached -- "$@" > "$work/refs" || return 2
  if [ -s "$work/changed" ]; then
    GIT_LITERAL_PATHSPECS=1 xargs -0 sh -c "$search" sh -- < "$work/changed" >> "$work/refs" || return 2
  fi
  sort -s -t: -k1,1 "$work/refs"
}

if [ "$mode" = --tree ]; then
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
  refs=$(tree_refs "$@") || { echo 'check-home-paths: git grep failed' >&2; exit 2; }
else
  diff=$(g diff --cached --no-color --no-ext-diff --no-textconv --unified=0 --inter-hunk-context=0 \
    --src-prefix=a/ --dst-prefix=b/ --diff-filter=d -- "$@") || {
    echo 'check-home-paths: git diff failed' >&2
    exit 2
  }
  refs=$(printf '%s\n' "$diff" | awk "$added_lines")
fi
# Environment transport preserves regex backslashes without awk -v decoding them a second time.
out=$(printf '%s\n' "$refs" | CHECK_HOME_PATTERN="$home_pattern" awk "$classify")
if [ -n "$out" ]; then printf '%s\n' "$out" >&2; exit 1; fi
