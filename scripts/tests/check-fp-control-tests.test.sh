#!/bin/sh
# Exercise every rule of check-fp-control-tests.sh against throwaway repos that mirror the real allow-list paths.
# Each red case breaks one rule beside a clean control. Fixture setter names are assembled at runtime so this file
# does not itself declare one.
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
SCRIPT=${1:-$here/../check-fp-control-tests.sh}
case "$SCRIPT" in /*) ;; *) SCRIPT=$(CDPATH= cd -- "$(dirname -- "$SCRIPT")" && pwd)/$(basename -- "$SCRIPT") ;; esac
TMPROOT=$(mktemp -d)
trap 'rm -rf "$TMPROOT"' EXIT
OUTFILE="$TMPROOT/out"
pass=0
fail=0
case_no=0
check() {
  if [ "$2" = "$rc" ]; then pass=$((pass+1)); echo "  ok    $1"
  else fail=$((fail+1)); echo "  FAIL  $1 (expected exit $2, got $rc)"; sed 's/^/        /' "$OUTFILE"; fi
}
run() { set +e; sh "$SCRIPT" "$@" >"$OUTFILE" 2>&1; rc=$?; set -e; }
said() { if ! grep -qF -- "$1" "$OUTFILE"; then rc="$rc, without '$1'"; fi; }
commit() { git -c user.email=t@t.t -c user.name=t -c commit.gpgsign=false commit -q --no-verify -m fixture; }
put() { mkdir -p "$(dirname -- "$1")"; printf '%s\n' "$2" > "$1"; }

q='"'
set_env=fe$(printf setenv)
set_round=fe$(printf setround)
control=_control$(printf fp_s)
import() { printf '[DllImport("libm.so.6", EntryPoint = %s%s%s)] static extern int Set(int value);' "$q" "$1" "$q"; }
CORE=KhaozEngine.TileWorld.Physics.Tests/Fixtures/WaterFloatingPointEnvironment.cs
MODES=KhaozEngine.TileWorld.Physics.FloatingPoint.Tests/Fixtures/WaterFloatingPointEnvironment.Modes.cs
POKE=KhaozEngine.FloatingPoint.Tests/Fixtures/FpPoke.cs
GUARD_ATTRIBUTE=KhaozEngine.TileWorld.Physics.Tests/Fixtures/DefaultFloatingPointEnvironmentAttribute.cs
GUARD_TEST=KhaozEngine.TileWorld.Physics.Tests/DefaultFloatingPointEnvironmentGuardTests.cs
project() { put "$1" "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>$2</ItemGroup></Project>"; }
link() { printf '<Compile Include="%s" Link="L/%s" />' "$1" "$(basename -- "$1")"; }

# The real layout in miniature: both production setters, the core half, the mode half in the water floating point
# assembly, the rounding poke in the other one, default projects that link the core half, and floating point projects
# that link the default-environment guard and its registration test.
fresh() {
  case_no=$((case_no+1))
  mkdir "$TMPROOT/case$case_no"
  cd "$TMPROOT/case$case_no"
  git init -q .
  put KhaozEngine.Determinism/FpNative.cs "$(import "$set_env")"
  put KhaozEngine.Physics/PhysicsFloatingPointControls.cs "$(import "$control")"
  put "$CORE" "internal sealed partial class WaterFloatingPointEnvironment { $(import "$set_env") }"
  put "$MODES" 'internal sealed partial class WaterFloatingPointEnvironment { }'
  put "$POKE" "$(import "$set_round")"
  put "$GUARD_ATTRIBUTE" 'public sealed class DefaultFloatingPointEnvironmentAttribute { }'
  put "$GUARD_TEST" 'public sealed class DefaultFloatingPointEnvironmentGuardTests { }'
  guard="$(link "../$GUARD_ATTRIBUTE")$(link "../$GUARD_TEST")"
  project KhaozEngine.TileWorld.Physics.Tests/KhaozEngine.TileWorld.Physics.Tests.csproj ''
  project KhaozEngine.TileWorld.Physics.FloatingPoint.Tests/KhaozEngine.TileWorld.Physics.FloatingPoint.Tests.csproj \
    "$(link "../$CORE")$guard"
  project KhaozEngine.FloatingPoint.Tests/KhaozEngine.FloatingPoint.Tests.csproj "$(link "../$CORE")$(link "../$MODES")$guard"
  project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj "$(link "../$CORE")"
  put KhaozEngine.Game.Tests/Physics/Reader.cs '[DllImport("libm.so.6", EntryPoint = "fegetenv")] static extern int Get(ref long env);'
  git add -A
  commit
}
stage() { git add -A; }

fresh; run --tree; check tree_clean 0
run; check staged_clean 0

# --tree reads what the work tree changed, the default reads the index, and neither stages anything.
fresh; put KhaozEngine.Game.Tests/Physics/Reader.cs "$(import "$set_round")"
run --tree; said 'Reader.cs: declares a native floating point control setter'; check unstaged_setter_tree 1
run; check unstaged_setter_staged 0
rc=$(git diff --cached --name-only); check index_untouched ''
stage; git checkout -q HEAD -- KhaozEngine.Game.Tests/Physics/Reader.cs; rm "$POKE"
run --tree; said "$POKE: allow-list entry declares no control setter"; check unstaged_removal_tree 1
run; check unstaged_removal_staged 0
# Nor does it miss an edit that Git overlooks: marked as unchanged, outside the sparse checkout, unknown to the monitor.
fresh; for file in Marked Sparse/Outside Monitored; do put KhaozEngine.Game.Tests/$file.cs '// WaterFloatingPointEnvironment'; done; stage; commit
git update-index --assume-unchanged KhaozEngine.Game.Tests/Marked.cs
git sparse-checkout set --no-cone '/*' '!Sparse/'
put .git/monitor "#!/bin/sh
printf 'token\\0'"
chmod +x .git/monitor; git config core.fsmonitor .git/monitor; git status >/dev/null
for file in Marked Sparse/Outside Monitored; do put KhaozEngine.Game.Tests/$file.cs "$(import "$set_round")"; done
run --tree; for file in Marked Sparse/Outside Monitored; do said "$file.cs: declares a native floating point control setter"; done
check overlooked_edits 1
# An edit of equal size in the second of git add, with an index as old as the file.
fresh; file=KhaozEngine.Game.Tests/Physics/Reader.cs; old=202001010000
put "$file" "$(import "$set_round" | tr s g)"; touch -t $old "$file"; stage; touch -t $old .git/index
put "$file" "$(import "$set_round" | tr s g | sed "s/fegetround/$set_round/")"; touch -t $old "$file"
run --tree; said 'Reader.cs: declares a native floating point control setter'; check edit_in_the_second_of_the_add 1

# Rule 1: a setter outside the allow-list, by entry point, by method name, by LibraryImport and by export lookup.
fresh; put KhaozEngine.Game.Tests/Poke.cs "$(import "$set_round")"; stage
run --tree; said 'KhaozEngine.Game.Tests/Poke.cs: declares a native floating point control setter'; check entry_point 1
run; said 'KhaozEngine.Game.Tests/Poke.cs'; check entry_point_staged 1
fresh; put KhaozEngine.Server.Tests/Poke.cs "[DllImport(\"libm.so.6\")] static extern int $set_round(int mode);"; stage
run --tree; said 'KhaozEngine.Server.Tests/Poke.cs'; check method_name 1
fresh; put KhaozEngine.Foundation.Tests/Poke.cs "[LibraryImport(\"libm.so.6\")] private static partial int $set_env(ref long env);"; stage
run --tree; said 'KhaozEngine.Foundation.Tests/Poke.cs'; check library_import 1
fresh; put KhaozEngine.Game.Tests/Poke.cs "NativeLibrary.GetExport(handle, $q$control$q);"; stage
run --tree; said 'KhaozEngine.Game.Tests/Poke.cs'; check export_lookup 1
# The water default assembly may carry no import beside its core half.
fresh; put KhaozEngine.TileWorld.Physics.Tests/Fixtures/OtherEnvironment.cs "$(import "$set_env")"; stage
run --tree; said 'KhaozEngine.TileWorld.Physics.Tests/Fixtures/OtherEnvironment.cs'; check water_default_import 1
# An entry that no longer declares a setter, or a poke placed outside the floating point projects.
fresh; put KhaozEngine.Physics/PhysicsFloatingPointControls.cs 'static class Gone { }'; stage
run --tree; said 'allow-list entry declares no control setter'; check stale_entry 1
fresh; git rm -q "$POKE"; put KhaozEngine.FloatingPoint.Tests/Fixtures/Other.cs 'class Other { }'; stage
run --tree; said "$POKE: allow-list entry declares no control setter"; check missing_poke 1

# Rule 2: another half of the fixture outside the floating point projects, beside a half inside one.
fresh; put KhaozEngine.TileWorld.Physics.Tests/Fixtures/WaterFloatingPointEnvironment.Sneak.cs \
  'internal sealed partial class WaterFloatingPointEnvironment { bool Up() => Apply(0, 0x400000, 0, 0); }'; stage
run --tree; said 'WaterFloatingPointEnvironment.Sneak.cs: a WaterFloatingPointEnvironment half outside'; check sneak_half 1
fresh; put KhaozEngine.FloatingPoint.Tests/Fixtures/WaterFloatingPointEnvironment.More.cs \
  'internal sealed partial class WaterFloatingPointEnvironment { }'; stage
run --tree; check half_inside_floating_point_project 0

# Rule 3: a default project or an imported props compiles a control-setting source.
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj "$(link "../$CORE")$(link "../$MODES")"; stage
run --tree; said "KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj: compiles $MODES"; check links_mode_half 1
fresh; project KhaozEngine.Foundation.Tests/KhaozEngine.Foundation.Tests.csproj "$(link "..\\$POKE" | tr '/' '\\')"; stage
run --tree; said "compiles $POKE"; check links_poke_windows_separators 1
fresh; project KhaozEngine.Server.Tests/KhaozEngine.Server.Tests.csproj \
  '<Compile Include="../KhaozEngine.TileWorld.Physics.FloatingPoint.Tests/**/*.cs" />'; stage
run --tree; said "compiles $MODES"; check glob_link 1
fresh; project KhaozEngine.TileWorld.Physics.Tests/KhaozEngine.TileWorld.Physics.Tests.csproj \
  '<Compile Include="$(MSBuildThisFileDirectory)../KhaozEngine.FloatingPoint.Tests/Fixtures/FpPoke.cs" />'; stage
run --tree; said "compiles $POKE"; check property_rooted_link 1
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj \
  '<Compile Include="../$(SolutionName).FloatingPoint.Tests/Fixtures/FpPoke.cs" />'; stage
run --tree; said "compiles $POKE"; check property_ending_inside_a_segment 1
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj '<Compile Include="$(FpDir)Poke.cs" />'; stage
run --tree; said "compiles $POKE"; check property_directly_before_name 1
fresh; put KhaozEngine.FloatingPoint.Tests/c.cs \
  'internal sealed partial class WaterFloatingPointEnvironment { }'
project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj '<Compile Include="$(FpDir)/a/b/../c.cs" />'; stage
run --tree; check property_parent_segment_after_property 0
# A property that ends inside a folder name still matches from inside that name when a later parent segment only
# folds a deeper folder. Once a parent segment has consumed that name, what follows starts at a path boundary.
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj \
  '<Compile Include="$(FpDir)Tests/Fixtures/../Fixtures/FpPoke.cs" />'; stage
run --tree; said "compiles $POKE"; check property_inside_a_folder_name_then_parent_segment 1
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj \
  '<Compile Include="$(FpDir)Other/../Poke.cs" />'; stage
run --tree; check property_folder_consumed_by_parent_segment 0
# A property followed by a separator is matched from a path boundary, so a name that only ends the same way passes.
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj '<Compile Include="$(Fixtures)/Poke.cs" />'; stage
run --tree; check property_then_separator_other_name 0
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj \
  '<Compile Include="$(Fixtures)/Environment.Modes.cs" />'; stage
run --tree; check property_then_separator_other_modes_name 0
fresh; put docs/HOWTO.md 'Add <Compile Include="$(GeneratedFile)" /> to your project.'; stage
run --tree; check markdown_example_is_not_read 0
fresh; put test-shared/Modes.props "<Project><ItemGroup>$(link "../$MODES")</ItemGroup></Project>"; stage
run --tree; said "test-shared/Modes.props: compiles $MODES"; check props_link 1
# The name that counts is the assembly name, not the folder.
fresh; put KhaozEngine.FloatingPoint.Tests/KhaozEngine.FloatingPoint.Tests.csproj \
  "<Project><PropertyGroup><AssemblyName>KhaozEngine.Other.Tests</AssemblyName></PropertyGroup><ItemGroup>$(link "../$MODES")</ItemGroup></Project>"
stage; run --tree; said "compiles $MODES"; check renamed_assembly 1

# Forms that cannot be resolved or that split a declaration still fail.
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj \
  '<PropertyGroup><Root>..</Root></PropertyGroup><Compile Include="$(Root)/KhaozEngine.FloatingPoint.Tests/Fixtures/FpPoke.cs" />'
stage; run --tree; said "compiles $POKE"; check custom_property_link 1
fresh; project KhaozEngine.Game.Tests/KhaozEngine.Game.Tests.csproj "<Compile Include='../$MODES' />"; stage
run --tree; said "compiles $MODES"; check single_quoted_link 1
fresh; put test-shared/Fp.projitems "<Project><ItemGroup><Compile Include=\"\$(MSBuildThisFileDirectory)../$MODES\" /></ItemGroup></Project>"
stage; run --tree; said "test-shared/Fp.projitems: compiles $MODES"; check projitems_link 1
fresh; printf '[DllImport("libm.so.6")]\nstatic extern int\n%s(int mode);\n' "$set_round" > KhaozEngine.Game.Tests/Split.cs; stage
run --tree; said 'KhaozEngine.Game.Tests/Split.cs: declares a native floating point control setter'; check split_import 1
fresh; printf 'internal sealed partial\nclass WaterFloatingPointEnvironment { }\n' > KhaozEngine.Game.Tests/Split.cs; stage
run --tree; said 'KhaozEngine.Game.Tests/Split.cs: a WaterFloatingPointEnvironment half outside'; check split_half 1
fresh; put KhaozEngine.Game.Tests/Bsd.cs "[DllImport(\"libc\")] static extern int fp$(printf setround)(int mode);"; stage
run --tree; said 'KhaozEngine.Game.Tests/Bsd.cs'; check bsd_setter_name 1
# C# also splits a declaration at a space outside ASCII, here U+2003.
wide=$(printf '\342\200\203')
LC_ALL=$(locale -a | grep -iE '^(C|en_US)\.utf-?8$' | head -1); export LC_ALL
fresh; put KhaozEngine.Game.Tests/Wide.cs "internal sealed partial${wide}class WaterFloatingPointEnvironment { }"
put KhaozEngine.Game.Tests/Call.cs "[DllImport(\"libm.so.6\")] static extern int $set_round${wide}(int mode);"; stage
run --tree; said 'Wide.cs: a WaterFloatingPointEnvironment half outside'
said 'Call.cs: declares a native floating point control setter'; check wide_space 1
# A byte that is no character in the locale hides nothing behind it.
fresh; printf '// \351\n%s\n' "$(import "$set_round")" > KhaozEngine.Game.Tests/Latin.cs
mkdir KhaozEngine.Render.Tests; printf '<Project><!-- \351 --><AssemblyName>A.FloatingPoint.Tests</AssemblyName></Project>\n' \
  > KhaozEngine.Render.Tests/Latin.csproj; stage
run --tree; said 'Latin.cs: declares a native floating point control setter'
said "Latin.csproj: a floating point test project that does not compile $GUARD_TEST"; check byte_outside_the_locale 1
unset LC_ALL
# A file that Git cannot read is an error, never a pass.
fresh; blob=$(git rev-parse HEAD:KhaozEngine.Game.Tests/Physics/Reader.cs)
rm -f ".git/objects/$(printf %.2s "$blob")/${blob#??}"; run; check unreadable_file 2
# A floating point test project must carry the default-environment guard and its registration test.
fresh; project KhaozEngine.Render.FloatingPoint.Tests/KhaozEngine.Render.FloatingPoint.Tests.csproj "$(link "../$MODES")"; stage
run --tree; said "KhaozEngine.Render.FloatingPoint.Tests/KhaozEngine.Render.FloatingPoint.Tests.csproj: a floating point test project that does not compile $GUARD_ATTRIBUTE"
said "does not compile $GUARD_TEST"; check floating_point_project_without_guard 1
# A property then a separator and a name that only ends like the registration test does not stand in for it.
fresh; project KhaozEngine.Render.FloatingPoint.Tests/KhaozEngine.Render.FloatingPoint.Tests.csproj \
  "$(link "../$GUARD_ATTRIBUTE")"'<Compile Include="$(Shared)/GuardTests.cs" />'; stage
run --tree; said "does not compile $GUARD_TEST"; check floating_point_project_with_lookalike_guard_test 1

echo "check-fp-control-tests.test: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
