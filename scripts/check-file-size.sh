#!/bin/sh
# Engine copy. Enforcement in this repo is the KhaozEngine.CodeHealth.Analyzers KESIZE analyzer at
# compile time (wired in Directory.Build.props) PLUS the --tree leg .github/workflows/ci.yml runs on
# every push and PR, which is what covers the projects a selective build never compiles (#554). The
# local git hooks here call neither leg, so --init/--update/--preview stay this copy's interactive use.
# The canonical enforcement copy (hooks + CI) is game-template/scripts/check-file-size.sh, which is
# also the semantic authority the analyzer mirrors. Keep the body identical when refreshing.
# check-file-size.sh - a RATCHET on source-file size, not a cap.
#
# Why a ratchet and not a cap: every game in the fleet grew its fattest file the same way, and it was
# always the frame-loop owner or a screen (the class that already holds OnUpdate/OnDraw and the live
# state is the cheapest place to put the next feature). A hard cap does not fix that. Its natural
# response is splitting at line N to appease the linter, which yields two god halves and is strictly
# worse than one. So this check does not ask "is this file big", it asks "did this file get BIGGER".
#
# Two rules, plus an escape hatch for the files where the rules are a category error:
#   1. A file recorded in .filesize-baseline must not exceed its recorded size. It may shrink freely
#      (no baseline edit needed). It may never grow.
#   2. A file NOT in the baseline must stay under the cap (default 800 lines, FILESIZE_CAP overrides).
#
# So existing debt is frozen where it stands and pressure lands only on the files that are already
# bad, while new files get a soft ceiling. Nobody is forced into a big-bang refactor and nobody can
# make it worse. See docs/CODE-LAYOUT-STANDARD.md for the convention this backs.
#
# The escape hatch: a file whose size is CONTENT rather than STRUCTURE (a generated lookup table, an
# embedded data blob) is not a ratchet candidate at all. Freezing it means every legitimate addition
# either interrupts the user or pressures an agent into splitting the file at an arbitrary line, which
# is the "two god halves" failure this check exists to prevent. THE TEST IS GROWTH, NOT SYNTAX: does
# the file grow only when the DATA grows, or does it also grow whenever its subsystem gains a feature?
# A file of nothing but constants can still fail that test, and the fleet's own near-miss is the
# example worth remembering (see docs/CODE-LAYOUT-STANDARD.md). Mark the path with an "exempt <path>" line in
# .filesize-baseline instead of a number, with the reason on a "#" comment line above it: no baseline,
# no cap, no diagnostic for that path, in every mode below. Always a deliberate hand-edit (see
# write_baseline_header and docs/CODE-LAYOUT-STANDARD.md). --init and --update never write one.
#
# Since engine 14.6.0 the same ratchet is ALSO enforced at compile time by the
# KhaozEngine.CodeHealth.Analyzers package (KESIZE001/002, errors), which every umbrella carries and
# which reads this same .filesize-baseline via auto-discovered AdditionalFiles. This script stays as
# the earlier, cheaper feedback layer (write-time hook, pre-commit, pre-push, CI) and as the
# baseline management tool (--init/--update). The analyzer mirrors THIS script's semantics: if the
# two ever disagree, this script is the authority and the analyzer has the bug.
#
# Modes (the local hook and CI share one implementation so they cannot drift on what counts):
#   (default)   staged mode - checks the STAGED content of staged .cs files. What .githooks/pre-commit
#               runs at commit time.
#   --tree      whole-tree mode - checks every tracked .cs file: its content in the index, or its working
#               copy when that differs. An untracked file is not checked. What CI runs, and what
#               .githooks/pre-push also runs before a push leaves the machine, so a commit that bypassed
#               the local hook (--no-verify, another IDE, the GitHub web UI) still gets caught before
#               it ever reaches CI.
#   --file <path>   single-file mode - reads candidate CONTENT from stdin (not from disk) and checks it
#               against <path>'s baseline entry, the cap if <path> is unlisted, or nothing at all if
#               <path> is exempt. Lets a caller ask "if this content landed at this path, would it
#               violate the ratchet" without writing anything anywhere. The shared agent write-time
#               hook invokes this mode to simulate a Write, Edit or apply_patch result before it lands.
#               PreToolUse fires before the edit reaches disk, so the hook computes the candidate line
#               count and pipes equivalent content here rather than reading the old file.
#   --preview   print what --init would freeze, writing nothing. Works with or without an existing
#               baseline, so it also answers "what would this repo freeze if it adopted the ratchet".
#   --init      write .filesize-baseline from the current tree. Adoption only; refuses to overwrite.
#   --update    ratchet DOWN: lower entries that shrank, drop entries now under the cap or deleted.
#               Never raises an entry and never adds one, so it cannot be used to bless growth.
#               Blessing a genuinely new large file is a hand-edit of the baseline, which is a
#               deliberate act with a reviewable diff. Policy: once a baselined file has shrunk, run
#               --update in the SAME branch so the baseline follows the new low-water mark instead of
#               sitting stale (over-generous to the next growth) until someone else happens to notice.
#               Carries every "exempt <path>" line through unchanged, along with its preceding "#"
#               reason comment: exemption is a hand-edit, never touched by the ratchet, and --update
#               rewrites the whole file, so without this it would silently drop every exemption.
#
# Override a blocked commit with FILESIZE_OK=1 (the same idiom as TEMPLATE_DRIFT_OK / BACKLOG_FILE_OK).
# That override is a git-hook-level idiom only: the agent write-time hook that calls --file has no such
# escape hatch, matching how the em-dash and TODO.md/ROADMAP.md agent guards are also unconditional.
set -eu
# Bytes, so that no tool stops at a name or a line in another encoding.
export LC_ALL=C

CAP=${FILESIZE_CAP:-800}
BASELINE=.filesize-baseline
mode=${1:-staged}

# Generated and vendored code is not ours to shrink. Resource designers in particular are regenerated
# wholesale and routinely run to thousands of lines.
is_excluded() {
  case "$1" in
    obj/*|bin/*|vendor/*|*/obj/*|*/bin/*|*/vendor/*) return 0 ;;
    *.Designer.cs|*.g.cs|*.generated.cs|*.AssemblyInfo.cs) return 0 ;;
    *) return 1 ;;
  esac
}

# Read "<lines> <path>" rows on stdin and echo "over:<lines>:<limit>:<path>" or "shrunk:..." for each
# path that left its limit. An empty limit means the path is unlisted and over the cap.
judge() {
  # The side= operands tell the inputs apart. NR == FNR would read the rows as entries when the baseline is empty.
  awk -v cap="$CAP" '
    side == "baseline" {
      if ($0 ~ /^[[:space:]]*#/) next
      path = $0
      if ($1 == "exempt" && NF >= 2) {
        sub(/^[[:space:]]*exempt[[:space:]]+/, "", path)
        exempt[path] = 1
      } else if ($1 ~ /^[0-9]+$/) {
        sub(/^[[:space:]]*[0-9]+[[:space:]]+/, "", path)
        if (!(path in limit)) limit[path] = $1
      }
      next
    }
    {
      lines = $1
      path = $0
      sub(/^[0-9]+ /, "", path)
      if (path in exempt) next
      if (path in limit) {
        if (lines + 0 > limit[path] + 0) print "over:" lines ":" limit[path] ":" path
        else if (lines + 0 < limit[path] + 0) print "shrunk:" lines ":" limit[path] ":" path
      } else if (lines + 0 > cap + 0) print "over:" lines "::" path
    }
  ' side=baseline "$BASELINE" side=measured -
}

# The one wording for a violation, shared by every mode. Takes judge's rows on stdin.
violation_lines() {
  while IFS=: read -r verdict lines limit path; do
    if [ "$verdict" != over ]; then continue; fi
    if [ -n "$limit" ]; then
      printf '  %s: %s lines, baseline is %s (this file may shrink, not grow)\n' "$path" "$lines" "$limit"
    else
      printf '  %s: %s lines, over the %s-line cap and not in %s\n' "$path" "$lines" "$CAP" "$BASELINE"
    fi
  done
}

shrunk_lines() {
  while IFS=: read -r verdict lines limit path; do
    if [ "$verdict" != shrunk ]; then continue; fi
    printf '  %s: %s lines, baseline is %s\n' "$path" "$lines" "$limit"
  done
}

# The explanation appended after any violation listing, in batch mode and --file mode alike, so the
# two cannot drift on what the ratchet tells you when it fires. This is "the ratchet's own message":
# other callers (the agent write-time hook included) surface it verbatim rather than writing their own.
print_ratchet_footer() {
  echo "" >&2
  echo "            This is a ratchet: existing debt is frozen, it just may not get worse." >&2
  echo "            Put the new code in its own type rather than growing the file. For a frame-loop" >&2
  echo "            or screen class that is the usual offender, see docs/CODE-LAYOUT-STANDARD.md." >&2
  echo "            Do NOT split at an arbitrary line to satisfy this check: two god halves are worse" >&2
  echo "            than one. Deliberate exception: FILESIZE_OK=1." >&2
}

open_work() {
  work=$(mktemp -d) || return 2
  trap 'rm -rf "$work"' EXIT
}

# "<lines> <path>" for every tracked source the rules can reach, one over the cap or in the baseline. The index
# holds every file in a few packs, so only what differs on disk is opened, and a symbolic link, whose blob is only
# the name of its target. The list of what differs comes first, so a file that is staged meanwhile is still judged.
count_tree() {
  open_work || return 2
  git diff --name-only --no-renames --ignore-submodules=all --relative -z -- '*.cs' > "$work/changed" || return 2
  git ls-files -s -z -- '*.cs' > "$work/index" || return 2
  status=0
  errors=$(git grep --cached --no-recurse-submodules --no-color -c -z -e '' -- '*.cs' 2>&1 > "$work/counts") || status=$?
  # git grep exits 1 on no match, and only prints an error for a blob it could not read.
  case "$errors" in *error:*) status=2 ;; esac
  [ -z "$errors" ] || printf '%s\n' "$errors" >&2
  if [ "$status" -gt 1 ]; then return 2; fi
  # One name on each line. A name with a newline shows a question mark for it.
  tr '\0\n' '\n?' < "$work/changed" > "$work/changed.lines" || return 2
  tr '\0\n' '\n?' < "$work/index" > "$work/index.lines" || return 2
  tr '\0' '\t' < "$work/counts" > "$work/counts.lines" || return 2
  # awk stops at a folder, such as one in the place of a tracked file.
  while IFS= read -r f; do
    if [ -f "$f" ]; then printf '%s\n' "$f"; fi
  done < "$work/changed.lines" > "$work/files.lines" || return 2
  if [ -f "$BASELINE" ]; then baseline=$BASELINE; else baseline=/dev/null; fi
  # git grep and awk count an unterminated last line, which wc and so the baseline do not. Their counts only
  # pick the files that wc then counts, and so do a link and a file that awk cannot open.
  awk -v cap="$CAP" '
    side == "baseline" { if (sub(/^[[:space:]]*[0-9]+[[:space:]]+/, "")) listed[$0] = 1; next }
    side == "changed" { disk[$0] = 1; next }
    side == "files" { file[$0] = 1; next }
    side == "counts" {
      if ($0 !~ /\t[0-9]+$/) { start = start $0 "?"; next }
      lines = $NF
      sub(/\t[0-9]+$/, "")
      count[start $0] = lines
      start = ""
      next
    }
    {
      path = $0
      sub(/^[^\t]*\t/, "", path)
      if (path in seen) next
      seen[path] = 1
      if ($1 == "120000") {
        source = "disk"
        lines = cap + 1
      } else if (path in disk) {
        if (!(path in file)) next
        source = "disk"
        lines = 0
        while ((more = (getline text < path)) > 0) lines++
        close(path)
        if (more < 0) lines = cap + 1
      } else if ($1 == "160000") next
      else {
        source = $2
        lines = count[path]
      }
      if (path in listed || lines + 0 > cap + 0) print source " " path
    }
  ' side=baseline "$baseline" side=changed "$work/changed.lines" side=files "$work/files.lines" \
    side=counts "$work/counts.lines" side=index "$work/index.lines" > "$work/reached" || return 2
  while IFS= read -r row; do
    source=${row%% *}
    f=${row#* }
    if is_excluded "$f"; then continue; fi
    if [ "$source" != disk ]; then
      git cat-file blob "$source" > "$work/blob" || return 2
      count_file "$work/blob" "$f" || return 2
    elif [ -f "$f" ]; then count_file "$f" "$f" || return 2
    fi
  done < "$work/reached"
}

# count_file <file> <path>: "<lines> <path>" for the content of the file.
count_file() {
  lines=$(wc -l < "$1") || return 2
  printf '%s %s\n' "${lines##* }" "$2"
}

# "<lines> <path>" for every staged source, from the index rather than the working tree: the check must
# describe the commit being made. ACMR skips deletions. No output is a legitimate state (the placeholder
# template, a repo before its first project).
count_staged() {
  open_work || return 2
  git diff --cached --raw --no-abbrev --no-renames --diff-filter=ACMR -z -- '*.cs' > "$work/staged" || return 2
  tr '\0\n' '\n?' < "$work/staged" > "$work/staged.lines" || return 2
  # Each file is ":<old mode> <mode> <old blob> <blob> <status>" and then its path.
  while IFS= read -r entry && IFS= read -r f; do
    if is_excluded "$f"; then continue; fi
    case "$entry" in :*" 160000 "*) continue ;; esac
    blob=${entry#:* * * }
    git cat-file blob "${blob%% *}" > "$work/blob" || return 2
    count_file "$work/blob" "$f" || return 2
  done < "$work/staged.lines"
}

# Every tracked, non-excluded source file over the cap, as "<lines> <path>", largest first. The single
# definition of "what gets frozen", shared by --init and --preview so a preview cannot disagree with
# what --init then writes.
over_cap() {
  rows=$(count_tree) || return 2
  rows=$(printf '%s\n' "$rows" | awk -v cap="$CAP" '$1 + 0 > cap + 0') || return 2
  if [ -n "$rows" ]; then printf '%s\n' "$rows" | sort -rn; fi
}

write_baseline_header() {
  cat <<'EOF'
# .filesize-baseline - frozen sizes for source files that already exceed the size cap.
#
# Format: "<lines> <path>", largest first. Managed by scripts/check-file-size.sh:
#   scripts/check-file-size.sh --init     create this file (adoption only)
#   scripts/check-file-size.sh --update   ratchet down after shrinking something
#
# A listed file may shrink freely without editing this file. It may not grow. Ratchet an entry down
# with --update once real work has landed. Adding an entry or raising a number is a deliberate
# hand-edit, on purpose: it should show up in review as "we are blessing a new large file".
#
# A path can instead be marked "exempt <path>" in place of a number, for a file whose size is CONTENT
# rather than STRUCTURE (a generated lookup table, an embedded data blob): no baseline, no cap, no
# diagnostic for that path at all. The test is whether the file grows only when the DATA grows, never
# when its subsystem gains a feature. Put the reason on a "#" comment line right above the exempt
# line, since the line itself is the path verbatim (paths may contain spaces) and cannot also carry a
# trailing comment:
#
#   # size is content, not structure: regenerated wholesale, one row per ISO country code
#   exempt MyGame.Content/Generated/CountryCodes.cs
#
# Exemption is always a deliberate hand-edit: --init and --update never write an exempt line, only a
# human adds one, and --update carries every exempt line (and its comment) through unchanged when it
# rewrites this file. An exempt entry wins over a numeric entry for the same path, whichever appears
# first, because exemption is the more explicit statement.
#
# Compatibility note: an older check-file-size.sh, or a KhaozEngine.CodeHealth.Analyzers pin from
# before exemption shipped, does not understand an "exempt" line. It skips the line silently (the
# first field is not numeric), then sees that path as unlisted, so a file over the cap fails with
# KESIZE002 / the cap violation instead of passing. That is a loud, correctly-shaped failure and not
# silent corruption, so it is safe, but keep the engine pin and this script current in any repo that
# uses exempt lines.
#
# This file is per-repo and is NOT part of the verbatim template layer.

EOF
}

case "$mode" in
  --tree|staged)
    # No baseline at all means this repo has not adopted the ratchet yet, so pass. This is what keeps
    # propagating the template layer from reddening every game's CI the moment it lands: adoption is
    # "run --init and commit the result", a separate deliberate step. A scaffolded repo gets its
    # baseline (an empty one) at scaffold time, so a NEW repo is enforced from its first commit. The
    # notice is CI-only: nagging on every local commit in an unadopted repo would just train people to
    # ignore the hook.
    if [ ! -f "$BASELINE" ]; then
      if [ "$mode" = "--tree" ]; then
        echo "check-file-size: no $BASELINE in this repo, size ratchet not adopted yet (skipping)." >&2
        echo "            Adopt it with: scripts/check-file-size.sh --init && git add $BASELINE" >&2
      fi
      exit 0
    fi

    if [ "$mode" = "--tree" ]; then rows=$(count_tree); else rows=$(count_staged); fi
    judged=$(printf '%s\n' "$rows" | judge)

    violations=$(printf '%s\n' "$judged" | violation_lines)
    if [ -n "$violations" ]; then
      echo "check-file-size: source files grew past their limit:" >&2
      printf '%s\n' "$violations" >&2
      print_ratchet_footer
      exit 1
    fi

    # Informational only, and only in CI's whole-tree pass, so a commit is never blocked or nagged for
    # the good outcome. Tells you the ratchet has slack to take up.
    if [ "$mode" = "--tree" ]; then
      shrunk=$(printf '%s\n' "$judged" | shrunk_lines)
      if [ -n "$shrunk" ]; then
        echo "check-file-size: these files are now smaller than their baseline:" >&2
        printf '%s\n' "$shrunk" >&2
        echo "            Run 'scripts/check-file-size.sh --update' to ratchet the baseline down." >&2
      fi
    fi
    ;;

  --file)
    path=${2:-}
    if [ -z "$path" ]; then
      echo "check-file-size: --file requires a path argument" >&2
      exit 2
    fi
    # Same no-op as --tree: a repo that has not adopted the ratchet, or a generated/vendored path, has
    # nothing to enforce. Silent (not the --tree adoption notice), since a write-time hook firing on
    # every keystroke is the wrong place to nag about adoption.
    [ -f "$BASELINE" ] || exit 0
    if is_excluded "$path"; then exit 0; fi
    lines=$(wc -l)
    judged=$(printf '%s %s\n' "${lines##* }" "$path" | judge)
    violation=$(printf '%s\n' "$judged" | violation_lines)
    if [ -n "$violation" ]; then
      echo "check-file-size: source file grew past its limit:" >&2
      printf '%s\n' "$violation" >&2
      print_ratchet_footer
      exit 1
    fi
    ;;

  --init)
    if [ -f "$BASELINE" ]; then
      echo "check-file-size: $BASELINE already exists. --init is for adoption only." >&2
      echo "            To ratchet it down after shrinking a file, use --update." >&2
      exit 2
    fi
    tmp=$(mktemp)
    write_baseline_header > "$tmp"
    over_cap >> "$tmp"
    mv "$tmp" "$BASELINE"
    n=$(grep -cE '^[0-9]+ ' "$BASELINE") || [ $? -eq 1 ] || exit 2
    echo "check-file-size: wrote $BASELINE with $n file(s) over the $CAP-line cap."
    ;;

  --update)
    if [ ! -f "$BASELINE" ]; then
      echo "check-file-size: no $BASELINE to update. Create one with --init." >&2
      exit 2
    fi
    tmp=$(mktemp)
    write_baseline_header > "$tmp"
    # Walk the EXISTING entries only. A file that shrank under the cap or was deleted drops out; one
    # that shrank but is still over the cap gets its lower number. Nothing is ever added or raised.
    entries=$(grep -E '^[0-9]+ ' "$BASELINE") || [ $? -eq 1 ] || exit 2
    lowered=$(printf '%s\n' "$entries" | while IFS= read -r entry; do
      recorded=${entry%% *}
      path=${entry#* }
      [ -f "$path" ] || continue
      lines=$(wc -l < "$path") || exit 2
      lines=${lines##* }
      [ "$lines" -gt "$CAP" ] || continue
      if [ "$lines" -lt "$recorded" ]; then
        printf '%s %s\n' "$lines" "$path"
      else
        printf '%s %s\n' "$recorded" "$path"
      fi
    done) || exit 2
    if [ -n "$lowered" ]; then printf '%s\n' "$lowered" | sort -rn >> "$tmp"; fi
    # Exempt lines are a hand-edit the ratchet never touches: carry every "exempt <path>" line through
    # unchanged, along with any "#" comment line(s) immediately above it (the reason, by convention).
    # This rewrites the whole file like the numeric pass above, so without this step --update would
    # silently drop every exemption on its next run. A run of "#" lines not immediately followed by an
    # exempt line (an unrelated comment) is discarded, and a blank line clears the buffer.
    #
    # The LEADING comment block is the header, and it must be skipped rather than buffered.
    # write_baseline_header has already regenerated it into $tmp above, so buffering it here emits a
    # SECOND copy whenever the first entry in the file is an exempt line, which is exactly where a
    # human puts the first one (the header's own worked example sits directly above the entries).
    # Verified: without the past_header guard, one --update on such a file doubled a 32-line header to
    # 63 lines. The header ends at the first blank line (write_baseline_header emits one for this
    # purpose) or at the first entry, whichever comes first.
    awk '
      !past_header && /^[[:space:]]*$/ { past_header = 1; next }
      !past_header && /^[[:space:]]*#/ { next }
      { past_header = 1 }
      /^[[:space:]]*#/ { buf = buf $0 "\n"; next }
      /^[[:space:]]*exempt[[:space:]]+/ { printf "%s%s\n", buf, $0; buf = ""; next }
      { buf = "" }
    ' "$BASELINE" >> "$tmp"
    mv "$tmp" "$BASELINE"
    n=$(grep -cE '^[0-9]+ ' "$BASELINE") || [ $? -eq 1 ] || exit 2
    x=$(grep -cE '^[[:space:]]*exempt[[:space:]]+' "$BASELINE") || [ $? -eq 1 ] || exit 2
    echo "check-file-size: ratcheted $BASELINE down to $n file(s) over the $CAP-line cap, $x exempt."
    ;;

  --preview)
    over_cap
    ;;

  *)
    echo "check-file-size: unknown mode '$mode' (expected: staged, --tree, --file <path>, --preview, --init, --update)" >&2
    exit 2
    ;;
esac
