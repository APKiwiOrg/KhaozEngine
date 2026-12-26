#!/bin/sh
# Template-managed: canonical copy is game-template/scripts/check-prose.sh. Do not hand-edit in a game repo:
# change it in the template and re-propagate (scaffold-game-repo skill). Commits are gated by the pre-commit template-sync check.
# check-prose.sh - the prose-semicolon ban (global CLAUDE.md writing style, restated in this repo's
# AGENTS.md) in .md files: a hard rule on what you ADD, and a RATCHET on what is already written.
#
# Semicolons in CODE are fine, so the checker strips fenced code blocks (``` / ~~~), indented code
# blocks, inline code spans, YAML front matter, and HTML comments before looking, and only ever reads .md.
#
# Why a baseline and not a mass rewrite: the rule postdates the docs, so the fleet carries a four-figure
# pile of pre-existing hits (measured for #35: 33 in the template, 73 Hardpoint, 169 SpaceGame, 400
# Nullwake, 1634 KhaozEngine). Whole-tree mode used to report all of them and exit 1
# everywhere, which is worse than not checking at all: a guard that is red in every repo on every run
# teaches everyone to scroll past it, and then it also fails to flag the one line that IS new.
#
# Sweeping them instead was considered and rejected, because of WHERE they are. They are overwhelmingly
# historical rather than current: per-version adoption-ledger entries, dated design records, released
# player-changelog builds, and third-party asset CREDITS files. Those are the three cases worth naming,
# since each fails a different way under a mass rewrite:
#   - A RELEASED changelog entry describes a build that shipped. Editing its wording later is
#     revisionism against a record players already read.
#   - A DATED design record or per-version ledger entry is a note about what was decided then. Rewriting
#     it to today's house style quietly restates history in a document whose whole value is that it was
#     written at the time.
#   - THIRD-PARTY ATTRIBUTION text is not ours to reword at all. Reflowing a licence or credit line to
#     dodge a linter risks misstating the terms, which is a real problem in exchange for a cosmetic one.
# On top of that, none of it is going to be re-read. The fix would carry all the risk and reach no
# reader. So: freeze the count each file already has, block every new one, and let real cleanup happen
# incrementally in the files someone is editing anyway.
#
# NEXT READER: this is not an oversight waiting to be tidied. Do NOT "finish the job" by sweeping the
# changelog, the ledger, or a CREDITS file to drive the numbers to zero. Lowering a count is welcome
# when you were editing that text for its own sake, and --update then follows you down.
#
# Two rules on the tree, plus an escape hatch for the files where the rules are a category error:
#   1. A file recorded in .prose-baseline must not exceed its recorded count. It may fall freely (no
#      baseline edit needed). It may never rise.
#   2. A file NOT in the baseline must have none at all.
#
# The escape hatch: a file whose text is NOT OURS TO REWRITE (a vendored licence, a CREDITS file
# quoting an upstream notice verbatim) is not a ratchet candidate in the first place. Its count moves
# when the UPSTREAM text changes, not when our writing does, so freezing it just fails the next honest
# re-sync of that file and pressures whoever hits it into editing text they should be copying. THE TEST
# IS AUTHORSHIP, NOT SUBJECT: could we correct this sentence ourselves and still be telling the truth?
# Mark the path with an "exempt <path>" line in .prose-baseline instead of a number, with the reason on
# a "#" comment line above it: no baseline, no zero rule, no diagnostic for that path in whole-tree
# mode. Always a deliberate hand-edit (see write_baseline_header). --init and --update never write one.
#
# Modes (the local hook and the whole-tree sweep share one scanner so they cannot drift on what counts):
#   (default)   staged mode - checks only ADDED lines in the currently staged diff, and does NOT consult
#               the baseline at all. What .githooks/pre-commit runs at commit time: pre-existing
#               semicolons elsewhere in a touched file are ignored, only what you are adding is checked.
#               This is the leg that actually prevents new violations, so the ratchet deliberately does
#               not soften it. There is no PROSE_OK-style override either (pre-commit prints its own
#               --no-verify hint, and that is the only way past, same as the dash ban).
#   --tree      whole-tree mode - the ratchet above, over every tracked .md file: its content in the
#               index, or its working copy when that differs. An untracked file is not checked. A manual
#               sweep and the pre-push/CI-shaped leg, so a commit that bypassed the local hook still
#               gets caught. No baseline in the repo means the ratchet is not adopted yet and this
#               no-ops, so propagating the template layer cannot redden a repo that has not run --init.
#   --preview   print what --init would freeze, writing nothing. Works with or without an existing
#               baseline, so it also answers "what would this repo freeze if it adopted the ratchet".
#   --init      write .prose-baseline from the current tree. Adoption only, refuses to overwrite.
#   --update    ratchet DOWN: lower entries whose file now has fewer, drop entries that reached zero or
#               whose file is gone. Never raises an entry and never adds one, so it cannot be used to
#               bless a new violation. Blessing one is a hand-edit of the baseline, which is a
#               deliberate act with a reviewable diff. Policy: once you have cleaned prose out of a
#               listed file, run --update in the SAME branch so the baseline follows the new low-water
#               mark instead of sitting stale (over-generous to the next regression). Carries every
#               "exempt <path>" line through unchanged, along with its preceding "#" reason comment:
#               exemption is a hand-edit the ratchet never touches, and --update rewrites the whole
#               file, so without this it would silently drop every exemption.
#
# Accuracy, since a ratchet bakes the scanner's mistakes into a committed file: of 1135 tree hits
# measured for #35, 5 were false positives, 4 of them one unbackticked `net8.0;net10.0` in
# docs/SERVER-STATUS.md replicated per repo. A false positive frozen in the baseline costs nothing (the
# number only has to not grow) and is dropped by --update the day the line is backticked.
set -eu
# Bytes, so that no tool stops at a name or a line in another encoding.
export LC_ALL=C

BASELINE=.prose-baseline
mode=${1:-staged}

# Shared by both modes. carries() takes every line of a file in order, numbered from 1, and is true for a prose
# line with a semicolon.
scanner='
function carries(line, nr,    head, p) {
  if (nr == 1) {
    fence = ""
    span = 0
    fm = (line == "---")
    if (fm) return 0
  }
  if (fm) { if (line == "---" || line == "...") fm = 0; return 0 }

  head = ""
  if (line ~ /^[ \t]*(```|~~~)/) {
    match(line, /^[ \t]*/)
    head = substr(line, RLENGTH + 1, 3)
  }
  if (fence != "") { if (head == fence) fence = ""; return 0 }
  if (head != "") { fence = head; span = 0; return 0 }

  # a code span cannot contain a blank line, so a paragraph break always closes one (this bounds
  # the damage a stray unpaired backtick can do to one paragraph instead of the rest of the file)
  if (line ~ /^[ \t]*$/) { span = 0; return 0 }

  # indented code block (4+ spaces)
  if (line ~ /^(    |\t)/) return 0

  if (!index(line, ";") && !index(line, "`")) return 0

  gsub(/<!--.*-->/, " ", line)
  # tail of an inline code span opened on an earlier line: drop everything up to its close
  if (span) {
    p = index(line, "`")
    if (p == 0) return 0
    line = substr(line, p + 1)
    span = 0
  }
  while (match(line, /`[^`]*`/)) line = substr(line, 1, RSTART - 1) " " substr(line, RSTART + RLENGTH)
  # an unclosed backtick opens a span that continues on the next line: drop the tail, do not guess
  p = index(line, "`")
  if (p > 0) { line = substr(line, 1, p - 1); span = 1 }
  return index(line, ";") > 0
}
'

# stdin = markdown, stdout = "<lineno><TAB><line>" for each prose line carrying a semicolon.
scan() {
  awk "$scanner"'carries($0, NR) { printf "%d\t%s\n", NR, $0 }'
}

report() {
  echo "check-prose: prose semicolon found in .md (banned in shipped text: split the sentence, or use a comma, colon, or parentheses):" >&2
  cat >&2
}

# Read scan_docs rows on stdin. Put each path that went over its limit in $work/over with its hits, and each path
# that fell below it in $work/fewer.
judge() {
  # The side= operands tell the inputs apart. NR == FNR would read the rows as entries when the baseline is empty.
  awk -v baseline="$BASELINE" -v over_file="$work/over" -v fewer_file="$work/fewer" '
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
    $1 == "hit" {
      if (over) print "    " substr($0, 5) > over_file
      next
    }
    {
      count = $2 + 0
      path = $0
      sub(/^doc [0-9]+ /, "", path)
      over = 0
      if (path in exempt) next
      line = "  " path ": " count " prose semicolons, "
      if (!(path in limit)) {
        if (count > 0) over = 1
        if (over) print line "and not in " baseline " (an unlisted file must have none)" > over_file
      } else if (count > limit[path] + 0) {
        over = 1
        print line "baseline is " limit[path] " (this file may improve, not regress)" > over_file
      } else if (count < limit[path] + 0) print line "baseline is " limit[path] > fewer_file
    }
  ' side=baseline "$BASELINE" side=rows -
}

# The explanation appended after any whole-tree violation listing. This is "the ratchet's own message":
# other callers surface it verbatim rather than writing their own.
print_ratchet_footer() {
  echo "" >&2
  echo "            This is a ratchet: the prose already written is frozen, it just may not get worse." >&2
  echo "            Split the sentence, or use a comma, colon, or parentheses. Semicolons in code are" >&2
  echo "            fine and are stripped before this check looks, so backtick the offender if it is code." >&2
  echo "            Do NOT drive a baseline to zero by rewriting a released changelog entry, a dated" >&2
  echo "            design record, or a third-party CREDITS file. See the header of this script for why." >&2
}

# Drop the "disk <path>" rows with no file behind them, such as a deleted file.
on_disk() {
  # The last line of a baseline that a person wrote may lack its newline.
  while IFS= read -r row || [ -n "$row" ]; do
    # if/then rather than "[ -f x ] || continue", so that no failing test can end the subshell under set -e.
    case "$row" in "disk "*) if [ ! -f "${row#disk }" ]; then continue; fi ;; esac
    printf '%s\n' "$row"
  done
}

# "<blob> <path>" for every tracked .md file, or "disk <path>" when the working copy differs from the index, and for
# a symbolic link, whose blob is only the name of its target. Deliberately the same set as staged mode sees (no
# vendor/generated exclusion list): text we did not write is handled by an "exempt" line, which is explicit and
# reviewable, rather than by a path pattern that would also silently stop checking anything new added under it.
# The list of what differs comes first, so a file that is staged meanwhile is still judged.
list_docs() {
  git diff --name-only --no-renames --ignore-submodules=all --relative -z -- '*.md' > "$work/changed" || return 2
  git ls-files -s -z -- '*.md' > "$work/index" || return 2
  # One name on each line. A name with a newline shows a question mark for it.
  tr '\0\n' '\n?' < "$work/changed" > "$work/changed.lines" || return 2
  tr '\0\n' '\n?' < "$work/index" > "$work/index.lines" || return 2
  awk '
    side == "changed" { disk[$0] = 1; next }
    {
      path = $0
      sub(/^[^\t]*\t/, "", path)
      if (path in seen) next
      seen[path] = 1
      if (path in disk || $1 == "120000") print "disk " path
      else if ($1 != "160000") print $2 " " path
    }
  ' side=changed "$work/changed.lines" side=index "$work/index.lines" > "$work/listed" || return 2
  on_disk < "$work/listed"
}

# "doc <count> <path>" for each row of a list_docs file, followed by one "hit <path>:<lineno>: <line>" for each prose
# line carrying a semicolon. One git process hands every blob to one awk, under a header line that names it.
scan_docs() {
  mark="check-prose $$"
  sed '/^disk /d; s/ .*//' "$1" > "$work/blobs" || return 2
  # awk accepts nothing short of every blob and the end line, which a failing git does not write.
  { git cat-file --batch="$mark %(objectname)" < "$work/blobs" && echo "$mark end"; } | awk -v mark="$mark" "$scanner"'
    function take(line) { if (carries(line, ++nr)) hit[doc, ++count[doc]] = nr ": " line }
    function expect_next() {
      do blob++; while (blob <= docs && source[blob] == "disk")
      header = mark " " (blob <= docs ? source[blob] : "end")
    }
    side == "docs" {
      source[++docs] = $1
      path[docs] = substr($0, length($1) + 2)
      next
    }
    !blob { expect_next() }
    $0 == header {
      if (blob > docs) complete = 1
      else { doc = blob; nr = 0; expect_next() }
      next
    }
    { take($0) }
    END {
      if (!complete) {
        print "check-prose: git could not read " path[blob] > "/dev/stderr"
        exit 2
      }
      for (doc = 1; doc <= docs; doc++) {
        if (source[doc] == "disk") {
          nr = 0
          while ((more = (getline text < path[doc])) > 0) take(text)
          if (more < 0) {
            print "check-prose: cannot read " path[doc] > "/dev/stderr"
            exit 2
          }
          close(path[doc])
        }
        print "doc " (count[doc] + 0) " " path[doc]
        for (i = 1; i <= count[doc]; i++) print "hit " path[doc] ":" hit[doc, i]
      }
    }
  ' side=docs "$1" side=blobs -
}

# Every tracked .md file carrying at least one prose semicolon, as "<count> <path>", worst first. The
# single definition of "what gets frozen", shared by --init and --preview so a preview cannot disagree
# with what --init then writes.
with_hits() {
  list_docs > "$work/docs" || return 2
  scan_docs "$work/docs" > "$work/rows" || return 2
  sed -n '/^doc 0 /d; s/^doc //p' "$work/rows" > "$work/hits" || return 2
  sort -rn "$work/hits"
}

open_work() {
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
}

write_baseline_header() {
  cat <<'EOF'
# .prose-baseline - frozen prose-semicolon counts for .md files written before the ban.
#
# Format: "<count> <path>", worst first. Managed by scripts/check-prose.sh:
#   scripts/check-prose.sh --preview  what --init would freeze, writes nothing
#   scripts/check-prose.sh --init     create this file (adoption only)
#   scripts/check-prose.sh --update   ratchet down after cleaning some out
#
# A listed file may drop its count freely without editing this file. It may not raise it. A file NOT
# listed here must have none at all. Ratchet an entry down with --update once real work has landed.
# Adding an entry or raising a number is a deliberate hand-edit, on purpose: it should show up in
# review as "we are blessing new prose semicolons in shipped text".
#
# These counts are HISTORY, not a cleanup queue. They sit in released changelog builds, dated design
# records, per-version ledger entries, and third-party attribution files. Rewriting that text to drive
# a number down is revisionism at best and a misstated licence at worst. Read the header of
# scripts/check-prose.sh before you decide to sweep any of it.
#
# A path can instead be marked "exempt <path>" in place of a number, for a file whose text is not ours
# to rewrite (a vendored licence, a CREDITS file quoting an upstream notice verbatim). Its count moves
# when the upstream text changes rather than when our writing does, so a frozen number would just fail
# the next honest re-sync. Put the reason on a "#" comment line right above the exempt line, since the
# line itself is the path verbatim (paths may contain spaces) and cannot also carry a trailing comment:
#
#   # upstream licence text, copied verbatim, not ours to reword
#   exempt assets/thirdparty/CREDITS.md
#
# Exemption is always a deliberate hand-edit: --init and --update never write an exempt line, only a
# human adds one, and --update carries every exempt line (and its comment) through unchanged when it
# rewrites this file. An exempt entry wins over a numeric entry for the same path, whichever appears
# first, because exemption is the more explicit statement.
#
# Staged mode (the pre-commit hook) never reads this file. What you ADD must be clean regardless of
# what the file already carries.
#
# This file is per-repo and is NOT part of the verbatim template layer.

EOF
}

case "$mode" in
  --tree)
    # No baseline at all means this repo has not adopted the ratchet yet, so pass. This is what keeps
    # propagating the template layer from reddening every game the moment it lands: adoption is "run
    # --init and commit the result", a separate deliberate step. Same contract as check-file-size.sh.
    if [ ! -f "$BASELINE" ]; then
      echo "check-prose: no $BASELINE in this repo, prose ratchet not adopted yet (skipping)." >&2
      echo "            Adopt it with: scripts/check-prose.sh --init && git add $BASELINE" >&2
      exit 0
    fi

    open_work
    list_docs > "$work/docs" || exit 2
    scan_docs "$work/docs" > "$work/rows" || exit 2
    judge < "$work/rows" || exit 2

    if [ -s "$work/over" ]; then
      echo "check-prose: .md files carry more prose semicolons than $BASELINE allows:" >&2
      cat "$work/over" >&2
      print_ratchet_footer
      exit 1
    fi

    # Informational only, so nothing is ever blocked for the good outcome. Tells you the ratchet has
    # slack to take up.
    if [ -s "$work/fewer" ]; then
      echo "check-prose: these files now carry fewer prose semicolons than their baseline:" >&2
      cat "$work/fewer" >&2
      echo "            Run 'scripts/check-prose.sh --update' to ratchet the baseline down." >&2
    fi
    ;;

  staged)
    # Unchanged by the ratchet, and deliberately so: this is the leg that stops the pile growing. It
    # never reads $BASELINE, so a baselined file still cannot ADD a semicolon in a new line.
    open_work
    # -z, since git quotes a name that is not plain ASCII and the quoted name is no file.
    git diff --cached --name-only -z --diff-filter=ACMR --ignore-submodules=all -- '*.md' > "$work/names" || exit 2
    [ -s "$work/names" ] || exit 0
    tr '\0' '\n' < "$work/names" > "$work/files" || exit 2
    while IFS= read -r f; do
      [ -n "$f" ] || continue
      git --literal-pathspecs diff --cached --unified=0 -- "$f" > "$work/diff" || exit 2
      awk '
        /^@@ / {
          n = $3
          sub(/^\+/, "", n)
          c = n
          len = 1
          if (index(n, ",")) { split(n, a, ","); c = a[1]; len = a[2] }
          for (i = 0; i < len; i++) print c + i
        }' "$work/diff" > "$work/added" || exit 2
      [ -s "$work/added" ] || continue
      git show ":0:$f" > "$work/blob" || exit 2
      scan < "$work/blob" > "$work/hits" || exit 2
      awk -v f="$f" '
        side == "added" { added[$0] = 1; next }
        {
          at = index($0, "\t")
          if (substr($0, 1, at - 1) in added) printf "  %s:%s: %s\n", f, substr($0, 1, at - 1), substr($0, at + 1)
        }
      ' side=added "$work/added" side=hits "$work/hits" >> "$work/found" || exit 2
    done < "$work/files"
    if [ -s "$work/found" ]; then
      report < "$work/found"
      exit 1
    fi
    exit 0
    ;;

  --init)
    if [ -f "$BASELINE" ]; then
      echo "check-prose: $BASELINE already exists. --init is for adoption only." >&2
      echo "            To ratchet it down after cleaning a file, use --update." >&2
      exit 2
    fi
    open_work
    tmp=$(mktemp)
    write_baseline_header > "$tmp"
    with_hits >> "$tmp"
    mv "$tmp" "$BASELINE"
    n=$(grep -cE '^[0-9]+ ' "$BASELINE") || [ $? -eq 1 ] || exit 2
    total=$(awk '/^[0-9]+ /{ s += $1 } END { print s + 0 }' "$BASELINE")
    echo "check-prose: wrote $BASELINE with $n file(s) carrying $total prose semicolon(s)."
    ;;

  --update)
    if [ ! -f "$BASELINE" ]; then
      echo "check-prose: no $BASELINE to update. Create one with --init." >&2
      exit 2
    fi
    open_work
    tmp=$(mktemp)
    write_baseline_header > "$tmp"
    # Walk the EXISTING entries only. A file cleaned to zero or deleted drops out, one that improved
    # but still has hits gets its lower number. Nothing is ever added or raised.
    sed -n 's/^[0-9][0-9]* /disk /p' "$BASELINE" > "$work/listed" || exit 2
    on_disk < "$work/listed" > "$work/docs"
    scan_docs "$work/docs" > "$work/rows" || exit 2
    awk '
      { path = $0 }
      side == "baseline" {
        if (sub(/^[0-9]+ /, "", path) && !(path in recorded)) recorded[path] = $1
        next
      }
      sub(/^doc [0-9]+ /, "", path) && $2 > 0 { print ($2 + 0 < recorded[path] + 0 ? $2 : recorded[path]) " " path }
    ' side=baseline "$BASELINE" side=rows "$work/rows" > "$work/lowered" || exit 2
    sort -rn "$work/lowered" >> "$tmp" || exit 2
    # Exempt lines are a hand-edit the ratchet never touches: carry every "exempt <path>" line through
    # unchanged, along with any "#" comment line(s) immediately above it (the reason, by convention).
    # This rewrites the whole file like the numeric pass above, so without this step --update would
    # silently drop every exemption on its next run. A run of "#" lines not immediately followed by an
    # exempt line (an unrelated comment) is discarded, and a blank line clears the buffer.
    #
    # The LEADING comment block is the header, and it must be skipped rather than buffered.
    # write_baseline_header has already regenerated it into $tmp above, so buffering it here would emit
    # a SECOND copy whenever the first entry in the file is an exempt line, which is exactly where a
    # human puts the first one. The header ends at the first blank line (write_baseline_header emits
    # one for this purpose) or at the first entry, whichever comes first. Same guard, and the same past
    # bug, as check-file-size.sh --update.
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
    total=$(awk '/^[0-9]+ /{ s += $1 } END { print s + 0 }' "$BASELINE")
    echo "check-prose: ratcheted $BASELINE down to $n file(s) carrying $total prose semicolon(s), $x exempt."
    ;;

  --preview)
    open_work
    with_hits
    ;;

  *)
    echo "check-prose: unknown mode '$mode' (expected: staged, --tree, --preview, --init, --update)" >&2
    exit 2
    ;;
esac
