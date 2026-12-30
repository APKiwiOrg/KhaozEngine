#!/bin/sh
# Exercises the --tree mode that check-dashes, check-file-size, check-prose, check-scratch and check-home-paths share:
# each tracked file is judged by its content in the index, or by its working copy when that differs. One fixture
# repository holds a file for every state that content can be in, and each guard runs over all of them at once.
# The last sections hold the counts and modes of the two ratchets.
#
# Fixture text is assembled at runtime so this file passes the guards it exercises.
# Run it from anywhere:  sh scripts/tests/tree-guards.test.sh [scripts-dir] [guard...]
set -eu

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
SCRIPTS=$(CDPATH='' cd -- "${1:-$here/..}" && pwd)
if [ "$#" -gt 0 ]; then shift; fi
GUARDS=${*:-dashes file-size prose scratch home-paths}
TMPROOT=$(mktemp -d)
trap 'rm -rf "$TMPROOT"' EXIT
FILESIZE_CAP=5
export FILESIZE_CAP

pass=0
fail=0
ok() { pass=$((pass + 1)); echo "  ok    $1"; }
bad() { fail=$((fail + 1)); echo "  FAIL  $1"; sed 's/^/        /' "$2"; }

. "$here/tool-shims.sh"

tests() { case " $GUARDS " in *" $1 "*) ;; *) return 1 ;; esac; }
out() { printf '%s/out.%s' "$SCRATCH" "$1"; }
run() {
  set +e
  sh "$SCRIPTS/check-$1.sh" "${2:---tree}" > "$SCRATCH/out.$1" 2>&1
  rc=$?
  set -e
  guard_output=$(cat "$SCRATCH/out.$1")
}
exits() { if [ "$rc" = "$2" ]; then ok "$1"; else bad "$1 (expected exit $2, got $rc)" "$(out "$3")"; fi; }
says() {
  case "$guard_output" in
    *"$3"*) ok "$1" ;;
    *) bad "$1 (without '$3')" "$(out "$2")" ;;
  esac
}
quiet() {
  case "$guard_output" in
    *"$3"*) bad "$1 (with '$3')" "$(out "$2")" ;;
    *) ok "$1" ;;
  esac
}

mkdir "$TMPROOT/seed"
(
  cd "$TMPROOT/seed"
  git init -q --template= .
  git config user.email t@t.t
  git config user.name t
  git config commit.gpgsign false
  git config core.autocrlf false
  : > .prose-baseline
  : > .filesize-baseline
)
fresh() {
  rm -rf "$SCRATCH/repo"
  cp -RP "$TMPROOT/seed" "$SCRATCH/repo"
  cd "$SCRATCH/repo"
}
commit() { git add -A -f; git commit -q --no-verify -m fixture; }

violation=$(printf 'A dash \342\200\224 and a stop; see super%s/plans/x.md in /%s/%s/work.' powers Users fixture-person)
lines() { i=0; while [ "$i" -lt "$1" ]; do i=$((i + 1)); echo "// $i"; done; }
# A .md file that breaks every guard but the size one, and a .cs file that breaks that one.
dirty() { printf '%s\n' "$violation" > "$1.md"; lines 6 > "$1.cs"; }
clean() { echo 'Clean text.' > "$1.md"; lines 2 > "$1.cs"; }
# Leave <stem>.md and <stem>.cs unmerged, every side holding what is on disk now.
conflict() {
  for type in md cs; do
    blob=$(git hash-object -w "$1.$type")
    for stage in 1 2 3; do printf '100644 %s %s\t%s\n' "$blob" "$stage" "$1.$type"; done
  done | git update-index --index-info
}

# The states no guard may report, first what is committed and then what changes after it. An entry in the baselines
# would name a file as smaller if a guard counted a file that is not there.
IGNORED='deleted|repaired|uncached|repaired two words|assumed|dangling|moved-from|moved-to|module|untracked|conflict-repaired'
IGNORED="$IGNORED|folder|folder-link"
commit_ignored() {
  for stem in deleted repaired uncached 'repaired two words'; do dirty "$stem"; done
  clean assumed
  clean folder
  { lines 12; printf '%s\n' "$violation"; } > moved-from.md
  lines 8 > moved-from.cs
  for type in md cs; do
    ln -s nowhere "dangling.$type"
    ln -s . "folder-link.$type"
    mkdir "module.$type"
  done
  for stem in deleted dangling module; do
    echo "3 $stem.md" >> .prose-baseline
    echo "3 $stem.cs" >> .filesize-baseline
  done
  commit
  for type in md cs; do printf '160000 %040d 0\tmodule.%s\n' 1 "$type"; done | git update-index --index-info
  git commit -q --no-verify -m modules
}
change_ignored() {
  rm deleted.md deleted.cs moved-from.md moved-from.cs folder.md folder.cs
  mkdir folder.md folder.cs
  clean repaired
  clean 'repaired two words'
  git rm -q --cached uncached.md uncached.cs
  dirty assumed
  git update-index --assume-unchanged assumed.md assumed.cs
  # Git reads a deleted file and a new one like it as one rename, which must not hide the deletion.
  lines 12 > moved-to.md
  lines 5 > moved-to.cs
  git add -N moved-to.md moved-to.cs
  dirty untracked
  dirty conflict-repaired
  conflict conflict-repaired
  clean conflict-repaired
}

# The states every guard must report, and the ones that git grep skips in the two guards built on it.
letters=$(printf 'n\303\251 \344\270\255')
NAMES="two words|$letters|quo\"te'd|:[glob]*|-n"
REPORTED="committed|staged|changed|intended|conflict|$NAMES|two words changed|$letters changed|quo\"te'd changed"
REPORTED="$REPORTED|:[glob]* changed|-n changed"
REPORTED_FROM_DISK='binary|binary changed|link|replaced'
clean_changed() { clean "$1 changed"; }
dirty_changed() { dirty "$1 changed"; }
commit_reported() {
  dirty committed
  clean changed
  each "$NAMES" dirty
  each "$NAMES" clean_changed
  clean replaced
  clean 'binary changed'
  binary binary
  printf '%s\n' "$violation" > "$SCRATCH/target.md"
  lines 6 > "$SCRATCH/target.cs"
  for type in md cs; do ln -s "$SCRATCH/target.$type" "link.$type"; done
  commit
}
binary() {
  { printf 'nul \000 byte\n'; printf '%s\n' "$violation"; } > "$1.md"
  { printf 'nul \000 byte\n'; lines 6; } > "$1.cs"
}
change_reported() {
  dirty changed
  each "$NAMES" dirty_changed
  binary 'binary changed'
  for type in md cs; do ln -sf "$SCRATCH/target.$type" "replaced.$type"; done
  dirty staged
  git add staged.md staged.cs
  dirty intended
  git add -N intended.md intended.cs
  clean conflict
  conflict conflict
  dirty conflict
}

# each <list> <command>: run the command with every stem of a | separated list as $1.
each() {
  rest="$1|"
  while [ -n "$rest" ]; do
    "$2" "${rest%%|*}"
    rest=${rest#*|}
  done
}
# The text that names a file in the output of the current guard. git quotes a name that holds a double quote.
named() {
  if [ "$guard" = file-size ]; then named="$1.cs"; else named="$1.md"; fi
  case "$guard $named" in
    scratch*\"*|home-paths*\"*) named=" \"$(printf '%s' "$named" | sed 's/"/\\"/')\"" ;;
    *) named=" $named" ;;
  esac
}
reports() { named "$1"; says "$guard reports $1" "$guard" "$named"; }
ignores() { named "$1"; quiet "$guard ignores $1" "$guard" "$named"; }

# section <function>: runs it with a scratch folder of its own, so that sections can run beside each other.
section() {
  SCRATCH="$TMPROOT/$1"
  mkdir "$SCRATCH"
  SHIM_OUT="$SCRATCH/shim.out"
  "$1"
}

nothing_to_report() {
  echo "== a tree with nothing to report =="
  fresh; commit_ignored; change_ignored
  for guard in $GUARDS; do
    run "$guard"; exits "$guard passes" 0 "$guard"
    each "$IGNORED" ignores
  done
}
group section nothing_to_report

something_to_report() {
  echo "== the same tree with something to report =="
  fresh; commit_reported; commit_ignored; change_ignored; change_reported
  for guard in $GUARDS; do
    run "$guard"; exits "$guard fails" 1 "$guard"
    each "$REPORTED" reports
    case "$guard" in
      scratch|home-paths) each "$REPORTED_FROM_DISK" ignores ;;
      *) each "$REPORTED_FROM_DISK" reports ;;
    esac
    each "$IGNORED" ignores
    if [ "$guard" != scratch ] && [ "$guard" != home-paths ]; then
      named conflict
      count=$(grep -F -- " $named" "$(out "$guard")" | grep -c '^  [^ ]' || true)
      if [ "$count" = 1 ]; then ok "$guard names an unmerged file once"
      else bad "$guard names an unmerged file once (named $count times)" "$(out "$guard")"; fi
    fi
  done
}
group section something_to_report

folder_below_the_root() {
  echo "== a folder below the root =="
  fresh; mkdir docs; clean docs/changed; dirty docs/committed; dirty outside; commit; dirty docs/changed; dirty outside
  cd docs; run dashes
  says dashes_names_an_indexed_file_from_the_folder dashes '  committed.md'
  says dashes_names_a_changed_file_from_the_folder dashes '  changed.md'
  quiet dashes_stays_inside_the_folder dashes outside
}
if tests dashes; then group section folder_below_the_root; fi

# settle <index|disk> <file>...: commit the files as they are, or commit older text under them.
settle() {
  if [ "$1" = index ]; then commit; return; fi
  shift
  mkdir "$SCRATCH/kept"
  tar -cf "$SCRATCH/kept/files.tar" -- "$@"
  for f in "$@"; do echo 'Old text.' > "$f"; done
  commit
  tar -xf "$SCRATCH/kept/files.tar"
  rm -r "$SCRATCH/kept"
}

odd_names_staged() {
  echo "== odd names in the staged mode =="
  fresh; clean kept; commit
  each "$NAMES" dirty
  git add -A
  for guard in $GUARDS; do
    case "$guard" in prose|dashes) ;; *) continue ;; esac
    run "$guard" staged; exits "${guard}_staged_fails" 1 "$guard"
    if [ "$guard" = prose ]; then each "$NAMES" reports; fi
  done
}
group section odd_names_staged

staged_while_a_guard_runs() {
  echo "== a file that is staged while a guard runs =="
  fresh; clean racing; commit; dirty racing
  for guard in $GUARDS; do
    shimmed STAGE_AFTER_CALL none sh "$SCRIPTS/check-$guard.sh" --tree
    read -r calls < "$SHIMS/calls/git.$shim_id"
    while [ "$calls" -gt 0 ]; do
      git reset -q
      shimmed STAGE_AFTER_CALL "git $calls" sh "$SCRIPTS/check-$guard.sh" --tree
      if [ "$rc" = 1 ]; then ok "${guard}_reports_a_file_staged_after_git_call_$calls"
      else bad "${guard}_reports_a_file_staged_after_git_call_$calls (exit $rc)" "$SHIM_OUT"; fi
      calls=$((calls - 1))
    done
  done
}
group section staged_while_a_guard_runs

name_with_a_newline() {
  echo "== a name with a newline =="
  newline=$(printf 'two\nlines')
  fresh; clean "$newline"; commit; dirty "$newline"
  for guard in $GUARDS; do
    case "$guard" in dashes|scratch|home-paths) run "$guard"; exits "${guard}_reports_a_changed_name_with_a_newline" 1 "$guard" ;; esac
  done
  commit
  for guard in $GUARDS; do run "$guard"; exits "${guard}_reports_an_indexed_name_with_a_newline" 1 "$guard"; done
}
group section name_with_a_newline

unreadable_file() {
  echo "== a changed file that cannot be read =="
  fresh; clean locked; commit; dirty locked; chmod 000 locked.md locked.cs
  if [ -r locked.md ]; then echo "  skip  this account reads every file"
  else
    for guard in $GUARDS; do run "$guard"; exits "${guard}_does_not_pass_an_unreadable_file" 2 "$guard"; done
  fi
}
group section unreadable_file

unreadable_blob() {
  echo "== a blob git cannot read =="
  fresh; dirty lost; commit
  for type in md cs; do
    blob=$(git rev-parse ":lost.$type")
    rm -f ".git/objects/${blob%"${blob#??}"}/${blob#??}"
  done
  for guard in $GUARDS; do run "$guard"; exits "${guard}_does_not_pass_an_unreadable_blob" 2 "$guard"; done
}
group section unreadable_blob

size_ratchet() {
  echo "== size ratchet =="
  # half <lines>: that many lines and one more without its newline, which the baseline does not count.
  half() { lines "$1"; printf '// tail'; }
  for source in index disk; do
    fresh
    printf '7 half.cs\n7 grown.cs\n8 same.cs\n# big by its data\nexempt data.cs\n' > .filesize-baseline
    mkdir obj
    half 7 > half.cs; lines 8 > grown.cs; lines 8 > same.cs; lines 9 > data.cs
    half 5 > half-cap.cs; lines 6 > new.cs; lines 9 > obj/built.cs; lines 9 > Table.g.cs
    settle "$source" *.cs obj/*.cs
    run file-size
    printf '%s\n' '  grown.cs: 8 lines, baseline is 7 (this file may shrink, not grow)' \
      '  new.cs: 6 lines, over the 5-line cap and not in .filesize-baseline' > "$SCRATCH/want"
    grep '^  [^ ]' "$(out file-size)" > "$SCRATCH/got" || true
    if cmp -s "$SCRATCH/want" "$SCRATCH/got"; then ok "size_counts_as_the_baseline_does_from_$source"
    else bad "size_counts_as_the_baseline_does_from_$source" "$(out file-size)"; fi

    : > emptied.cs; rm grown.cs new.cs
    printf '7 half.cs\n9 emptied.cs\n' > .filesize-baseline
    git add -A
    if [ "$source" = disk ]; then lines 9 > emptied.cs; git add emptied.cs; : > emptied.cs; fi
    FILESIZE_CAP=20
    run file-size
    FILESIZE_CAP=5
    exits "size_of_an_emptied_file_passes_from_$source" 0 file-size
    says "size_reports_an_emptied_file_as_smaller_from_$source" file-size '  emptied.cs: 0 lines, baseline is 9'
    quiet "size_does_not_report_an_unterminated_line_as_growth_or_slack_from_$source" file-size half.cs
  done

  fresh; lines 6 > six.cs; half 5 > half.cs; lines 7 > 'se ven.cs'; commit; lines 9 > six.cs
  rm .filesize-baseline
  run file-size --preview
  printf '9 six.cs\n7 se ven.cs\n' > "$SCRATCH/want"
  if cmp -s "$SCRATCH/want" "$(out file-size)"; then ok size_preview_lists_the_files_over_the_cap
  else bad size_preview_lists_the_files_over_the_cap "$(out file-size)"; fi
}
if tests file-size; then group section size_ratchet; fi

prose_ratchet() {
  echo "== prose ratchet =="
  # What --init or --update wrote below the header, which ends at the first blank line.
  entries() { sed '1,/^$/d' .prose-baseline > "$SCRATCH/got"; }
  # Each file that leaves something open is followed by one that must not inherit it.
  for source in index disk; do
    fresh
    printf 'Text.\n\n```\ncode;\n' > a1-fence.md
    printf 'Text with a `span;\n' > b1-span.md
    printf -- '---\ntitle: a; b\n' > c1-front.md
    for f in a2 b2 c2; do printf 'One; two.' > "$f.md"; done
    printf -- '---\nkey: a; b\n---\nPlain `a; b` text.\n\n    code;\n\n~~~\ncode;\n~~~\n<!-- a; b --> `open;\nclosed;` end.\n' > code.md
    printf 'Clean.\n\nThree; four.\nFive; six.\n' > grown.md
    printf 'One; two.\nThree; four.\n' > listed.md
    printf 'One; two.\n' > exempt.md
    : > empty.md
    printf '1 grown.md\n2 listed.md\n1 exempt.md\nexempt exempt.md\n' > .prose-baseline
    settle "$source" *.md
    run prose
    {
      echo 'check-prose: .md files carry more prose semicolons than .prose-baseline allows:'
      for f in a2 b2 c2; do
        echo "  $f.md: 1 prose semicolons, and not in .prose-baseline (an unlisted file must have none)"
        echo "    $f.md:1: One; two."
      done
      echo '  grown.md: 2 prose semicolons, baseline is 1 (this file may improve, not regress)'
      echo '    grown.md:3: Three; four.'
      echo '    grown.md:4: Five; six.'
      echo ''
    } > "$SCRATCH/want"
    sed '/^$/q' "$(out prose)" > "$SCRATCH/got"
    if cmp -s "$SCRATCH/want" "$SCRATCH/got"; then ok "prose_lists_each_hit_from_$source"
    else bad "prose_lists_each_hit_from_$source" "$(out prose)"; fi
  done

  printf '3 listed.md\n1 empty.md\nexempt grown.md\n' > .prose-baseline
  rm a2.md b2.md c2.md exempt.md; run prose
  exits prose_below_the_baseline_passes 0 prose
  says prose_reports_a_file_below_its_baseline prose '  listed.md: 2 prose semicolons, baseline is 3'
  says prose_reports_an_emptied_file_below_its_baseline prose '  empty.md: 0 prose semicolons, baseline is 1'

  fresh; rm .prose-baseline
  printf 'One; two.\n' > one.md; printf 'One; two.\nThree; four.\n' > 'two words.md'; clean none; commit
  printf 'One; two.\nThree; four.\nFive; six.\n' > one.md
  run prose --init
  entries
  printf '3 one.md\n2 two words.md\n' > "$SCRATCH/want"
  if cmp -s "$SCRATCH/want" "$SCRATCH/got"; then ok prose_init_freezes_the_tree; else bad prose_init_freezes_the_tree "$SCRATCH/got"; fi

  printf 'One; two.\n' > one.md; printf 'One; two.\nThree; four.\n' > local.md
  printf 'One; two.\n' > last.md
  printf '3 one.md\n1 two words.md\n5 local.md\n1 none.md\n1 gone.md\n# not ours\nexempt none.md\n1 last.md' > .prose-baseline
  run prose --update
  entries
  printf '2 local.md\n1 two words.md\n1 one.md\n1 last.md\n# not ours\nexempt none.md\n' > "$SCRATCH/want"
  if cmp -s "$SCRATCH/want" "$SCRATCH/got"; then ok prose_update_only_lowers_and_reads_an_untracked_entry
  else bad prose_update_only_lowers_and_reads_an_untracked_entry "$SCRATCH/got"; fi
}
if tests prose; then group section prose_ratchet; fi

groups_wait

SCRATCH="$TMPROOT/tools"
mkdir "$SCRATCH"
SHIM_OUT="$SCRATCH/shim.out"
echo "== a tool that fails =="
# Each guard passes here only when every step works: it reports the upstream files when it loses its exceptions, its
# baseline or the parents of the merge.
inherited=$(printf 'See super%s/plans/x.md in /%s/%s/work.' powers Users fixture-person)
fresh
clean kept
printf 'One; two.\n' > listed.md; lines 7 > listed.cs
printf 'One; two.\n' > exempt.md
printf '2 listed.md\n# quoted\nexempt exempt.md\n' > .prose-baseline
printf '9 listed.cs\n# data\nexempt upstream.cs\n' > .filesize-baseline
ln -s kept.md link.md; ln -s kept.cs link.cs
commit
git checkout -q -b side
mkdir docs
printf '%s\n' "$inherited" > upstream.md; lines 9 > upstream.cs
printf '%s\n' "$inherited" > docs/old-2026-10-24.md
printf 'upstream.md\ndocs/old-2026-10-24.md\n' > .home-paths-ignore
commit
git checkout -q -
git merge -q --no-ff --no-commit side
echo 'Staged text.' > kept.md; lines 3 > kept.cs
git add kept.md kept.cs
echo 'Changed text.' > kept.md; lines 8 > listed.cs
for guard in $GUARDS; do
  # Whole-tree mode has no merge parents to excuse the upstream files.
  cp .home-paths-ignore .scratch-check-ignore
  fails_with_every_tool "$guard --tree" sh "$SCRIPTS/check-$guard.sh" --tree
  rm .scratch-check-ignore
  fails_with_every_tool "$guard staged" sh "$SCRIPTS/check-$guard.sh"
  case "$guard" in
    file-size) baseline=.filesize-baseline; entries=$(printf '8 listed.cs\n# data\nexempt upstream.cs')
      fails_with_every_tool "$guard --file" sh "$SCRIPTS/check-$guard.sh" --file kept.cs ;;
    prose) baseline=.prose-baseline; entries=$(printf '1 listed.md\n# quoted\nexempt exempt.md') ;;
    *) continue ;;
  esac
  fails_with_every_tool "$guard --preview" sh "$SCRIPTS/check-$guard.sh" --preview
  # An update replay can rewrite the baseline that the next one reads.
  GROUP_LIMIT=1
  fails_with_every_tool "$guard --update" sh "$SCRIPTS/check-$guard.sh" --update
  GROUP_LIMIT=4
  if [ "$(sed '1,/^$/d' "$baseline")" = "$entries" ]; then ok "${guard}_update_that_failed_kept_every_entry"
  else bad "${guard}_update_that_failed_kept_every_entry" "$baseline"; fi
done

echo ""
echo "passed: $pass   failed: $fail"
[ "$fail" -eq 0 ]
