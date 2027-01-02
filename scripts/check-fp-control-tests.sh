#!/bin/sh
# Keep every source that can change a floating point rounding or flush control in a floating point test assembly,
# one whose assembly name ends in .FloatingPoint.Tests. Machine code the JIT optimizes while a control is changed,
# and threads created then, outlive the test that changed it, so a test that changes a control runs in its own test
# process (docs/CONTRIBUTOR-RULES.md). Four rules:
#   1. Only a file on the allow-list below declares a native control setter: a DllImport or LibraryImport of one of
#      SETTERS, by entry point or method name, or the name passed to a native export lookup.
#   2. A partial half of WaterFloatingPointEnvironment other than its core half lies inside a floating point test
#      project. Such a half can pass nonzero bits to the core half's writer.
#   3. Nothing but a floating point test project compiles a control-setting source (a mode half from rule 2, or an
#      allow-list entry marked fp): no project by its own directory, and no tracked file of any kind by a Compile
#      item, so .props, .targets and .projitems imports count. Double or single quotes. A path is resolved against
#      its file's directory, with $(MSBuildThisFileDirectory) and $(MSBuildProjectDirectory) understood. Any other
#      property cannot be resolved here, so the part after its last ) is matched from a path boundary when a separator
#      or ./ follows the property, and from anywhere when the property ends inside a path segment. A parent segment
#      after the property folds the folder before it. One that consumes the first name after the property, or climbs
#      above it, leaves a rest that is matched from a path boundary. A rest that folds to nothing matches every path.
#   4. Every floating point test project compiles the default-environment guard and its registration test, so a test
#      that leaves a control changed fails itself instead of a later test.
# A .cs file that names a setter or the fixture class anywhere is read with its lines joined, so a declaration split
# across lines still matches.
# Default: read the index. --tree: read tracked files in the work tree, for CI.
# Limits: an item list (@(...)) or metadata (%(...)) in a Compile path is not expanded, and a raw > inside an attribute
# before Include cuts the tag short, so a link written in one of those forms can pass. A project's own Compile Remove
# is not honoured, which only widens. The literal part of a path is compared as written: a percent escape, a
# recursive wildcard that spans no folder and a different letter case are not resolved, so a link that reaches a file
# only through one of those can pass. Markdown files are not read, as MSBuild never imports documentation. Machine
# code a test writes and runs itself is not recognised. --tree judges what git add -u would store, so it does not read a
# submodule, a file behind a folder that became a link, or the text from before an attribute or a filter changed it.
# Exit 0 clean, 1 on a violation, 2 on bad usage or a git error.
set -eu

mode=${1:-staged}
case "$mode" in
  staged|--tree) ;;
  *) echo "check-fp-control-tests: unknown mode '$mode' (expected: staged, --tree)" >&2; exit 2 ;;
esac
top=$(git rev-parse --show-toplevel 2>/dev/null) || {
  echo 'check-fp-control-tests: not inside a git work tree' >&2
  exit 2
}
cd "$top"
# The user's settings must not let Git take a changed file for an unchanged one.
g() { git -c core.quotePath=false -c core.fsmonitor=false -c core.trustctime=true -c core.checkStat=default "$@"; }

# The native calls that write a rounding, flush or trap control. Left out because they only reset to the default or
# only touch status flags: _fpreset, feclearexcept, fesetexceptflag, feraiseexcept, fesetexcept, fpsetsticky.
SETTERS='fesetenv|fesetround|feholdexcept|feupdateenv|fesetmode|feenableexcept|fedisableexcept|_controlfp|_controlfp_s|_control87|__control87_2|_set_controlfp|__setfpucw|fpsetround|fpsetmask'

# path|scope|reason. Scope any: may be compiled anywhere, because it only returns a thread to the default or to the
# controls it found. Scope fp: sets a non-default control, so only a floating point test project compiles it.
ALLOW='KhaozEngine.Determinism/FpNative.cs|any|DeterministicFpScope installs the canonical environment and restores the one it found.
KhaozEngine.Physics/PhysicsFloatingPointControls.cs|any|It reads the controls. Its _controlfp_s call passes a zero mask, which writes nothing.
KhaozEngine.TileWorld.Physics.Tests/Fixtures/WaterFloatingPointEnvironment.cs|any|The fixture core half restores the captured controls and returns to the default. Other bits come only from a mode half.
KhaozEngine.FloatingPoint.Tests/Fixtures/FpPoke.cs|fp|Sets round toward zero for the determinism scope tests.'
CORE=KhaozEngine.TileWorld.Physics.Tests/Fixtures/WaterFloatingPointEnvironment.cs
GUARD='KhaozEngine.TileWorld.Physics.Tests/Fixtures/DefaultFloatingPointEnvironmentAttribute.cs
KhaozEngine.TileWorld.Physics.Tests/DefaultFloatingPointEnvironmentGuardTests.cs'
# This script's own test holds violating project text on purpose, as fixtures for throwaway repos.
SELF_TEST=scripts/tests/check-fp-control-tests.test.sh

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
fail=0
violation() { echo "check-fp-control-tests: $1" >&2; fail=1; }
fatal() { echo "check-fp-control-tests: $1" >&2; exit 2; }
tab=$(printf '\t')
# Everything is read from Git's own store, because opening every file takes a minute on a machine that scans each open.
# For --tree a private index takes up what the work tree changed.
if [ "$mode" = --tree ]; then
  objects=$(git rev-parse --path-format=absolute --git-path objects)
  # Git compares the time of the index with that of each file to find an edit made in the second of git add.
  cp -p "$(git rev-parse --git-path index)" "$TMP/index" || fatal 'could not copy the index'
  mkdir "$TMP/objects"
  GIT_INDEX_FILE=$TMP/index
  GIT_OBJECT_DIRECTORY=$TMP/objects
  GIT_ALTERNATE_OBJECT_DIRECTORIES=$objects${GIT_ALTERNATE_OBJECT_DIRECTORIES:+:$GIT_ALTERNATE_OBJECT_DIRECTORIES}
  export GIT_INDEX_FILE GIT_OBJECT_DIRECTORY GIT_ALTERNATE_OBJECT_DIRECTORIES
  # Exits 1 when a file has changed, and takes the assume-unchanged mark off such a file.
  g update-index -q --really-refresh > "$TMP/refreshed" || [ $? -eq 1 ] || fatal 'git could not refresh the index'
  g add -u --sparse || fatal 'git could not read the work tree'
fi
# git grep on the index. It exits 1 on no match, and only prints an error for a file that it could not read.
search() {
  status=0
  LC_ALL=C git -c core.quotePath=false grep --cached --no-recurse-submodules --no-color --no-line-number --no-column \
    "$@" 2> "$TMP/errors" || status=$?
  errors=$(cat "$TMP/errors") || fatal 'cat failed'
  case "$errors" in *error:*) status=2 ;; esac
  if [ "$status" -gt 1 ]; then printf '%s\n' "$errors" >&2; fatal 'git could not search the index'; fi
}
# Writes each file of the list $1 to $2 as one line: its path, a tab, a semicolon and its text.
join_() {
  list=$1 joined=$2
  : > "$joined"
  set --
  while IFS= read -r file; do set -- "$@" ":(literal)$file"; done < "$list"
  if [ $# -eq 0 ]; then return 0; fi
  search -a -z -e '' -- "$@" > "$TMP/lines"
  LC_ALL=C tr '\0\r' '\t ' < "$TMP/lines" > "$TMP/text" || fatal 'tr failed'
  LC_ALL=C awk -v asked=$# '
    { at = index($0, "\t"); path = substr($0, 1, at - 1) }
    path != last { if (files++) print ""; printf "%s\t;", path; last = path }
    { printf "%s ", substr($0, at + 1) }
    END { if (files) print ""; exit files != asked }' "$TMP/text" > "$joined" || fatal 'git did not return every file'
}

# Declarations, matched on each candidate file's text with its lines joined. A setter is a quoted entry or export
# name, or an extern or partial method named for it. A half is a partial class of the fixture's name.
setter_pattern="\"($SETTERS)\"|(extern|partial)[^;=]*[^A-Za-z0-9_]($SETTERS)[[:space:]]*\\("
half_pattern='partial[[:space:]]+class[[:space:]]+WaterFloatingPointEnvironment([^A-Za-z0-9_]|$)'
# Plain words, because the regular expressions of Git on macOS take twenty times as long.
words=$(printf '%s\n' "$SETTERS|WaterFloatingPointEnvironment" | tr '|' '\n')
search -lF -e "$words" -- '*.cs' > "$TMP/candidates"
join_ "$TMP/candidates" "$TMP/joined"
# Writes the path of each joined file that matches $1 to $2. Neither pattern crosses the semicolon, so none begins in a path.
# The second search works on bytes, because the first stops at one that is no character in the locale of the caller.
declaring() {
  grep -aE "$1" "$TMP/joined" > "$TMP/matches" || [ $? -eq 1 ] || fatal 'grep failed'
  LC_ALL=C grep -aE "$1" "$TMP/joined" >> "$TMP/matches" || [ $? -eq 1 ] || fatal 'grep failed'
  LC_ALL=C cut -f1 "$TMP/matches" > "$TMP/paths" || fatal 'cut failed'
  LC_ALL=C sort -u "$TMP/paths" > "$2" || fatal 'sort failed'
}
declaring "$setter_pattern" "$TMP/setters"
declaring "$half_pattern" "$TMP/halves"
g ls-files -- '*.csproj' > "$TMP/csprojs"
search -l '<AssemblyName>' -- '*.csproj' > "$TMP/renamed"
search -l '<Compile' -- . ':(exclude)*.cs' ':(exclude)*.md' ":(exclude)$SELF_TEST" > "$TMP/compiling"
# Sets dir, without a subshell.
dir_of() { case "$1" in */*) dir=${1%/*} ;; *) dir=. ;; esac; }

# Floating point test project directories, named by assembly name: the AssemblyName property, else the file name.
renamed=$(cat "$TMP/renamed")
: > "$TMP/fpprojects"
while IFS= read -r project; do
  case "
$renamed
" in *"
$project
"*) continue ;; esac
  case "$project" in */*.FloatingPoint.Tests.csproj) printf '%s\n' "$project" >> "$TMP/fpprojects" ;; esac
done < "$TMP/csprojs"
join_ "$TMP/renamed" "$TMP/named"
LC_ALL=C sed -n "s/^\([^$tab]*\)$tab;.*<AssemblyName>[[:space:]]*\([^<[:space:]]*\)[[:space:]]*<\/AssemblyName>.*/\1$tab\2/p" "$TMP/named" > "$TMP/names" || fatal 'sed failed'
while IFS=$tab read -r project name; do
  case "$name" in *.FloatingPoint.Tests) printf '%s\n' "$project" >> "$TMP/fpprojects" ;; esac
done < "$TMP/names"
while IFS= read -r project; do dir_of "$project"; printf '%s\n' "$dir"; done < "$TMP/fpprojects" > "$TMP/fpdirs"
in_fp_project() {
  while IFS= read -r fpdir; do
    case "$1" in "$fpdir"/*) return 0 ;; esac
  done < "$TMP/fpdirs"
  return 1
}

# Rule 1, and the stale-entry check that keeps the allow-list short.
: > "$TMP/fponly"
while IFS='|' read -r path scope reason; do
  if ! grep -qxF "$path" "$TMP/setters"; then violation "$path: allow-list entry declares no control setter, remove it"; fi
  if [ "$scope" = fp ]; then printf '%s\n' "$path" >> "$TMP/fponly"; fi
done <<EOF
$ALLOW
EOF
printf '%s\n' "$ALLOW" | cut -d'|' -f1 > "$TMP/allowed"
grep -vxF -f "$TMP/allowed" "$TMP/setters" > "$TMP/strangers" || [ $? -eq 1 ] || fatal 'grep failed'
while IFS= read -r file; do
  violation "$file: declares a native floating point control setter outside the allow-list"
done < "$TMP/strangers"
while IFS='|' read -r path scope reason; do
  if [ "$scope" = fp ] && ! in_fp_project "$path"; then
    violation "$path: sets a non-default control, so it belongs in a floating point test project"
  fi
done <<EOF
$ALLOW
EOF

# Rule 2.
while IFS= read -r file; do
  if [ "$file" = "$CORE" ]; then continue; fi
  if in_fp_project "$file"; then printf '%s\n' "$file" >> "$TMP/fponly"
  else violation "$file: a WaterFloatingPointEnvironment half outside the floating point test projects"
  fi
done < "$TMP/halves"

# Rule 3. A project compiles every source under its own directory, and each Compile item, resolved against its
# file's directory with .. and . folded and matched as a shell pattern, so * and ** both match across directories.
# A path with any other property is matched by the part after its last ). That part is matched from a path boundary
# when a separator follows the property, and from anywhere when the property ends inside a path segment.
compiles() { violation "$1: compiles $2, which can set a non-default floating point control"; }
# Every Compile item of every file that has one: the file, a tab and the pattern of the item.
join_ "$TMP/compiling" "$TMP/imports"
LC_ALL=C awk -v q="'" '
    function fold(path,    n, m, i, part, kept, out) {
      n = split(path, part, "/"); m = 0; climbed = 0
      for (i = 1; i <= n; i++) {
        if (part[i] == "" || part[i] == ".") continue
        # climbed: a parent segment consumed the first kept name or went above it, so the rest starts at a boundary.
        if (part[i] == "..") { if (m > 0) m--; if (m == 0) climbed = 1; continue }
        kept[++m] = part[i]
      }
      out = ""
      for (i = 1; i <= m; i++) out = out (i > 1 ? "/" : "") kept[i]
      return out
    }
    function items_of(tag,    value, count, items, k, item, rest, at, edge) {
      if (!match(tag, "Include[ \t]*=[ \t]*(\"[^\"]*\"|" q "[^" q "]*" q ")")) return
      value = substr(tag, RSTART, RLENGTH)
      sub("^Include[ \t]*=[ \t]*", "", value)
      value = substr(value, 2, length(value) - 2)
      count = split(value, items, ";")
      for (k = 1; k <= count; k++) {
        item = items[k]
        gsub(/\\/, "/", item); sub(/^[ \t]+/, "", item); sub(/[ \t]+$/, "", item)
        sub(/^\$\(MSBuildThisFileDirectory\)/, "", item); sub(/^\$\(MSBuildProjectDirectory\)\//, "", item)
        if (item == "") continue
        if (index(item, "$(") > 0) {
          rest = item
          while ((at = index(rest, ")")) > 0) rest = substr(rest, at + 1)
          edge = (rest ~ /^(\.)?\//)
          rest = fold(rest)
          if (climbed) edge = 1
          if (rest == "") { print file "*"; continue }
          if (edge) { print file rest; print file "*/" rest } else print file "*" rest
          continue
        }
        print file fold(dir "/" item)
      }
    }
    {
      at = index($0, "\t")
      dir = substr($0, 1, at - 1); file = dir "\t"; text = substr($0, at + 2)
      if (!sub(/\/[^\/]*$/, "", dir)) dir = "."
      while (match(text, /<Compile[^>]*>/)) {
        tag = substr(text, RSTART, RLENGTH); text = substr(text, RSTART + RLENGTH)
        items_of(tag)
      }
    }' "$TMP/imports" > "$TMP/items" || fatal 'awk failed'
matched() {
  while IFS=$tab read -r owner pattern; do
    if [ "$owner" != "$1" ]; then continue; fi
    # shellcheck disable=SC2254 # the item is a pattern on purpose
    case "$2" in $pattern) return 0 ;; esac
  done < "$TMP/items"
  return 1
}
while IFS= read -r project; do
  if in_fp_project "$project"; then continue; fi
  dir_of "$project"
  while IFS= read -r source; do
    case "$source" in "$dir"/*) compiles "$project" "$source" ;; esac
  done < "$TMP/fponly"
done < "$TMP/csprojs"
while IFS=$tab read -r project pattern; do
  while IFS= read -r source; do
    # shellcheck disable=SC2254 # the item is a pattern on purpose
    case "$source" in $pattern) printf '%s\t%s\n' "$project" "$source" ;; esac
  done < "$TMP/fponly"
done < "$TMP/items" > "$TMP/links"
LC_ALL=C sort -u "$TMP/links" > "$TMP/linked" || fatal 'sort failed'
while IFS=$tab read -r project source; do
  if in_fp_project "$project"; then case "$project" in *.csproj) continue ;; esac; fi
  compiles "$project" "$source"
done < "$TMP/linked"

# Rule 4.
printf '%s\n' "$GUARD" > "$TMP/guard"
while IFS= read -r project; do
  dir_of "$project"
  while IFS= read -r source; do
    case "$source" in "$dir"/*) continue ;; esac
    if ! matched "$project" "$source"; then violation "$project: a floating point test project that does not compile $source"; fi
  done < "$TMP/guard"
done < "$TMP/fpprojects"

if [ "$fail" -ne 0 ]; then
  echo 'check-fp-control-tests: a test that changes a floating point control runs in a floating point test assembly. See docs/CONTRIBUTOR-RULES.md.' >&2
fi
exit "$fail"
