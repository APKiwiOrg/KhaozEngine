#!/bin/sh
# Bounded command fixtures. No real build, test workload or network is executed.
set -eu
real_dotnet=$(command -v dotnet)
source=$(CDPATH='' cd -- "$(dirname -- "$0")/../.." && pwd)
task_tmp=$(mktemp -d)
trap 'rm -rf "$task_tmp"' EXIT
python3 - "$source" "$task_tmp/source" <<'PY'
import pathlib, shutil, subprocess, sys
source, sandbox = map(pathlib.Path, sys.argv[1:])
for relative in subprocess.check_output(['git', 'ls-files', '-z'], cwd=source).decode().split('\0'):
    if relative.startswith(('scripts/', '.github/workflows/')) or relative.endswith(('.slnx', '.csproj')) or relative == 'build/WorldDataTestStage.targets':
        path = source / relative
        if path.is_file():
            destination = sandbox / relative
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, destination)
PY
root="$task_tmp/source"
tool=tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj
mkdir -p "$root/$(dirname "$tool")" "$task_tmp/bin"
# The fixture also runs before the move creates the real project.
[ -f "$root/$tool" ] || printf '<Project />\n' > "$root/$tool"
export PREREQUISITE_COMMANDS="$task_tmp/commands"
cat > "$task_tmp/bin/dotnet" <<'STUB'
#!/bin/sh
printf '%s\n' "dotnet $*" >> "$PREREQUISITE_COMMANDS"
if [ -n "${PREREQUISITE_FIRST_COMMAND:-}" ]; then
  printf '%s\n' "${KhaozNativeLibPath:-}" "${KhaozNativeLibraryOnly:-}" "${KE_UPDATE_SHADER_BUNDLE_HASHES:-}" >> "$PREREQUISITE_COMMANDS"
  exit "$PREREQUISITE_FIRST_COMMAND"
fi
if [ "$1 $2 $3" = 'tool run dotnet-affected' ]; then
  if [ "${PREREQUISITE_AFFECTED_NONE:-0}" = 1 ]; then exit 166; fi
  while [ "$#" -gt 0 ]; do
    if [ "$1" = --output-dir ]; then shift; out=$1; fi
    shift
  done
  printf '%s/%s\n' "$PWD" "$PREREQUISITE_AFFECTED" > "$out/affected.txt"
fi
case "$*" in *Renderer.Perf.Verify.csproj*) exit "${PREREQUISITE_FAIL:-0}" ;; esac
STUB
cat > "$task_tmp/bin/git" <<'STUB'
#!/bin/sh
case "$1" in
  cat-file) exit 0 ;;
  diff) printf '%s\n' "${PREREQUISITE_CHANGED:-tools/Renderer.Perf.Tooling.Tests/Gpu/RendererPerf/RendererPerfUnit.cs}" ;;
  # The sandbox holds exactly the tracked project files, so a scan of it is the tracked list.
  ls-files) find . -name '*.csproj' | sed 's#^\./##' ;;
  *) exit 2 ;;
esac
STUB
chmod +x "$task_tmp/bin/dotnet" "$task_tmp/bin/git"
export PATH="$task_tmp/bin:$PATH"
export GITHUB_ACTIONS=true KhaozNativeLibPath="$task_tmp/existing-stage"
cd "$root"
release_references=' -p:ShouldUnsetParentConfigurationAndPlatform=false'
selected_only() {
  [ "$(sed -n '1p' "$PREREQUISITE_COMMANDS")" = "dotnet build $1 -c Release --no-restore$release_references" ]
  [ "$(wc -l < "$PREREQUISITE_COMMANDS" | tr -d ' ')" -eq 1 ]
}
with_verifier() {
  [ "$(sed -n '1p' "$PREREQUISITE_COMMANDS")" = "dotnet build $1 -c Release --no-restore$release_references" ]
  [ "$(sed -n '2p' "$PREREQUISITE_COMMANDS")" = 'dotnet build tools/Renderer.Perf.Verify/Renderer.Perf.Verify.csproj -c Release' ]
  [ "$(wc -l < "$PREREQUISITE_COMMANDS" | tr -d ' ')" -eq 2 ]
}
run_build() {
  : > "$PREREQUISITE_COMMANDS"
  sh scripts/build-release-tests.sh "$1" --no-restore
}
# `set -e` does not stop on a failing command that begins with `!`, so an absence check has to fail by itself.
absent() {
  if grep -Eq -- "$1" "$PREREQUISITE_COMMANDS"; then
    printf 'a recorded command matches %s, which this case forbids\n' "$1" >&2
    exit 1
  fi
}
# Ordinary CI compiles a project outside the solution with this exact command and never tests one. The engine
# setup script always adds an argument after the configuration, so the bare form is the outside compile alone.
compiled() { grep -qxF "dotnet build $1 -c Release" "$PREREQUISITE_COMMANDS"; }
outside_compiles() { grep -Ec '^dotnet build [^ ]+ -c Release$' "$PREREQUISITE_COMMANDS" || true; }
no_outside_test() { absent '^dotnet test .*(tools/|OracleHarness)'; }
outside_total=$(python3 scripts/outside-solution-projects.py list | grep -c .)
[ "$outside_total" -gt 1 ]
workflow_build=$(awk '/- name: Build \(full\)/ {found=1;next} found && /run:/ {sub(/^.*run: /, "");print;exit}' .github/workflows/ci.yml)
[ -n "$workflow_build" ]
: > "$PREREQUISITE_COMMANDS"
sh -c "$workflow_build"
absent 'Renderer\.Perf\.Verify'
printf 'workflow full build excludes tooling verifier\n'
workflow_outside=$(awk '/- name: Build projects outside the solution \(full\)/ {found=1;next} found && /run:/ {sub(/^.*run: /, "");print;exit}' .github/workflows/ci.yml)
[ -n "$workflow_outside" ]
: > "$PREREQUISITE_COMMANDS"
sh -c "$workflow_outside"
[ "$(outside_compiles)" -eq "$outside_total" ]
compiled "$tool"
compiled tools/Renderer.Perf.Verify/Renderer.Perf.Verify.csproj
absent '^dotnet test '
printf 'workflow full sequence compiles every project outside the solution and tests none\n'
for target in KhaozEngine.slnx ./KhaozEngine.slnx "$root/KhaozEngine.slnx" \
  KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj KhaozEngine.Attachments.Tests/KhaozEngine.Attachments.Tests.csproj; do
  run_build "$target"
  selected_only "$target"
done
printf 'engine solution and test project builds exclude tooling verifier\n'
for affected in KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj KhaozEngine.Attachments.Tests/KhaozEngine.Attachments.Tests.csproj "$tool"; do
  export PREREQUISITE_AFFECTED=$affected
  : > "$PREREQUISITE_COMMANDS"
  bash scripts/ci-selective-test.sh base head > "$task_tmp/output" 2>&1
  absent 'Renderer\.Perf\.Verify'
  no_outside_test
  # The project the affected set names is compiled and never tested. A solution test project names none.
  if [ "$affected" = "$tool" ]; then
    absent '^dotnet test '
    compiled "$tool"
    [ "$(outside_compiles)" -eq 1 ]
  else
    [ "$(grep -c '^dotnet test ' "$PREREQUISITE_COMMANDS")" -eq 1 ]
    [ "$(outside_compiles)" -eq 0 ]
  fi
done
printf 'selective engine tests stay bounded, and a named outside-solution project is compiled and never tested\n'
export PREREQUISITE_CHANGED=$tool PREREQUISITE_AFFECTED=$tool
: > "$PREREQUISITE_COMMANDS"
bash scripts/ci-selective-test.sh base head > "$task_tmp/output" 2>&1
grep -q '^dotnet test KhaozEngine.Tests/KhaozEngine.Tests.csproj ' "$PREREQUISITE_COMMANDS"
[ "$(grep -c '^dotnet test ' "$PREREQUISITE_COMMANDS")" -eq 1 ]
compiled "$tool"
# The graph walker reports nothing here, so the project file in the diff is what selects the compile.
export PREREQUISITE_AFFECTED_NONE=1
: > "$PREREQUISITE_COMMANDS"
bash scripts/ci-selective-test.sh base head > "$task_tmp/output" 2>&1
grep -q '^dotnet test KhaozEngine.Tests/KhaozEngine.Tests.csproj ' "$PREREQUISITE_COMMANDS"
[ "$(grep -c '^dotnet test ' "$PREREQUISITE_COMMANDS")" -eq 1 ]
compiled "$tool"
[ "$(outside_compiles)" -eq 1 ]
unset PREREQUISITE_AFFECTED_NONE
# FULL compiles every project outside the solution, the verifier among them as a project in its own right,
# and still tests none of them.
export PREREQUISITE_CHANGED=.testhealth-baseline
: > "$PREREQUISITE_COMMANDS"
bash scripts/ci-selective-test.sh base head > "$task_tmp/output" 2>&1
grep -q 'FULL' "$task_tmp/output"
[ "$(outside_compiles)" -eq "$outside_total" ]
compiled tools/Renderer.Perf.Verify/Renderer.Perf.Verify.csproj
no_outside_test
unset PREREQUISITE_CHANGED
printf 'tool csproj changes select architecture rump and compile that project, and baseline changes force FULL with every outside compile\n'
mkdir -p "$task_tmp/no-python"
printf '#!/bin/sh\nexit 97\n' > "$task_tmp/no-python/python3"
chmod +x "$task_tmp/no-python/python3"
for target in KhaozEngine.slnx ./KhaozEngine.slnx "$root/KhaozEngine.slnx" "$root/scripts/../KhaozEngine.slnx" \
  KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj; do
  : > "$PREREQUISITE_COMMANDS"
  PATH="$task_tmp/no-python:$PATH" sh scripts/build-release-tests.sh "$target" --no-restore
  selected_only "$target"
done
printf 'canonical engine setup retains its shell-only fast path\n'
for target in "$tool" "./$tool" "$root/$tool" "$root/scripts/../$tool"; do
  : > "$PREREQUISITE_COMMANDS"
  PATH="$task_tmp/no-python:$PATH" sh scripts/build-release-tests.sh "$target" --no-restore
  with_verifier "$target"
done
printf 'owned tooling paths build verifier after target without Python\n'
export PREREQUISITE_FAIL=37
: > "$PREREQUISITE_COMMANDS"
rc=0
sh scripts/build-release-tests.sh "$tool" --no-restore || rc=$?
[ "$rc" -eq 37 ]
unset PREREQUISITE_FAIL
printf 'verifier failure propagates exact exit code\n'
mkdir -p "$task_tmp/foreign project/Renderer.Perf.Tooling.Tests" "$task_tmp/canonical basename"
foreign_project="$task_tmp/foreign project/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj"
printf '<Project />\n' > "$foreign_project"
foreign_relative=$(python3 -c 'import os,sys; print(os.path.relpath(sys.argv[1]))' "$foreign_project")
for target in "$foreign_project" "$foreign_relative"; do run_build "$target"; selected_only "$target"; done
foreign_solution="$task_tmp/canonical basename/KhaozEngine.slnx"
for project in "$foreign_project" "$root/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj" "$root/$tool"; do
  python3 - "$foreign_solution" "$project" <<'PY'
import pathlib, sys, xml.etree.ElementTree as ET
solution, project = sys.argv[1:]
root = ET.Element('Solution')
ET.SubElement(root, 'Project', Path=project)
ET.ElementTree(root).write(solution)
PY
  relative=$(python3 -c 'import os,sys; print(os.path.relpath(sys.argv[1]))' "$foreign_solution")
  for target in "$foreign_solution" "$relative"; do
    run_build "$target"
    if [ "$project" = "$root/$tool" ]; then with_verifier "$target"; else selected_only "$target"; fi
  done
done
printf 'foreign same-basename paths inspect actual roots and never claim ownership\n'
# Windows-style separators normalize before identity and reduced-solution checks.
windows_tool=$(printf '%s' "$tool" | tr '/' '\\')
: > "$PREREQUISITE_COMMANDS"
OS=Windows_NT sh scripts/build-release-tests.sh "$windows_tool" --no-restore
with_verifier "$windows_tool"
python3 - "$foreign_solution" "$tool" "$root" <<'PY'
import sys, xml.etree.ElementTree as ET
solution, tool, root = sys.argv[1:]
node = ET.Element('Solution')
ET.SubElement(node, 'Project', Path=(root+'/'+tool).replace('/', '\\'))
ET.ElementTree(node).write(solution)
PY
run_build "$foreign_solution"
with_verifier "$foreign_solution"
printf 'Windows project and solution-root separators normalize without widening selection\n'
# Execute native workflow setup with stubs. Render shards no longer own tooling process tests.
native_build=$(awk '/- name: Build the shard in Release/ {found=1;next} found && /^        run: \|/ {body=1;next} body && /^          / {sub(/^          /, "");print;next} body {exit}' .github/workflows/cross-platform-gpu.yml)
[ -n "$native_build" ]
for shard in render-2 rest; do
  export SHARD=$shard BUILD_TARGET="$task_tmp/$shard.slnx"
  python3 scripts/gpu-test-shards.py build-solution metal-native "$shard" KhaozEngine.slnx "$BUILD_TARGET"
  : > "$PREREQUISITE_COMMANDS"
  bash -e -c "$native_build"
  selected_only "$BUILD_TARGET"
done
# A Vulkan shard prints its processor first, from a copy outside the checkout that the Debug output check scans.
: > "$PREREQUISITE_COMMANDS"
GPU_BACKEND=vulkan-native bash -e -c "$native_build"
facts=$(sed -n '1s/^dotnet run --file \(.*\/processor-facts\.cs\) .*/\1/p' "$PREREQUISITE_COMMANDS")
case "$facts" in
  "$root"/*) printf 'the processor program is built inside the checkout: %s\n' "$facts" >&2; exit 1 ;;
  /*) ;;
  *) printf 'the Vulkan shard does not print its processor from an absolute path\n' >&2; exit 1 ;;
esac
grep -qF "dotnet build $BUILD_TARGET -c Release --no-restore" "$PREREQUISITE_COMMANDS"
export SHARD='' BUILD_TARGET=KhaozEngine.slnx
: > "$PREREQUISITE_COMMANDS"
bash -e -c "$native_build"
selected_only "$BUILD_TARGET"
printf 'native Render-only and other shards exclude verifier and retain Release propagation\n'
mkdir -p "$root/bin/Debug"
: > "$PREREQUISITE_COMMANDS"
if sh scripts/gpu-shard-build.sh KhaozEngine.slnx > "$task_tmp/debug-output" 2>&1; then exit 1; fi
grep -q 'A Release shard produced Debug output' "$task_tmp/debug-output"
rmdir "$root/bin/Debug" "$root/bin"
printf 'native shard still refuses Debug outputs\n'

unset KhaozNativeLibPath
cat > scripts/resolve-native-stage.py <<'PYTHON'
import os, sys
expected = os.environ.get('FIXTURE_STAGE_FLAGS', '--host --allow-reused-objects --world-data --allow-ci-build')
assert sys.argv[1:] == expected.split(), sys.argv
if os.environ['FIXTURE_STAGE_AVAILABLE'] == 'true':
    print(os.environ['FIXTURE_STAGE'])
else:
    sys.exit(22)
PYTHON
project=KhaozEngine.Server.Tests/KhaozEngine.Server.Tests.csproj
printf '<Solution><Project Path="%s" /></Solution>\n' "$root/$project" > "$task_tmp/world-data.slnx"
export FIXTURE_STAGE_AVAILABLE=false FIXTURE_STAGE="$task_tmp/worlddata-stage"
status=0
run_build "$task_tmp/world-data.slnx" > "$task_tmp/output" 2>&1 || status=$?
[ "$status" -eq 22 ]
grep -qF 'khaoz_native' "$task_tmp/output"
grep -qF "$project" "$task_tmp/output"
[ ! -s "$PREREQUISITE_COMMANDS" ]
stage_later=-p:KhaozNativeStageLater=true
sh scripts/build-release-tests.sh "$project" --no-restore "$stage_later"
grep -qxF "dotnet build $project -c Release --no-restore $stage_later$release_references" "$PREREQUISITE_COMMANDS"
: > "$PREREQUISITE_COMMANDS"
env KhaozNativeStageLater=true sh scripts/build-release-tests.sh "$project" --no-restore
selected_only "$project"
: > "$PREREQUISITE_COMMANDS"
status=0
KhaozNativeStageLater=true sh scripts/build-release-tests.sh "$project" --no-restore -p:KhaozNativeStageLater=false \
  > "$task_tmp/output" 2>&1 || status=$?
[ "$status" -eq 22 ]
[ ! -s "$PREREQUISITE_COMMANDS" ]
printf 'native staging is deferred only for an opted-in build\n'
physics=KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj
status=0
export FIXTURE_STAGE_FLAGS='--host --allow-reused-objects'
run_build "$physics" > "$task_tmp/physics-output" 2>&1 || status=$?
unset FIXTURE_STAGE_FLAGS
[ "$status" -eq 22 ]
grep -qF "$physics" "$task_tmp/physics-output"
[ ! -s "$PREREQUISITE_COMMANDS" ]
: > "$PREREQUISITE_COMMANDS"
status=0
sh scripts/build-release-tests.sh "$physics" --no-restore -p:KhaozNativeLibPath= > "$task_tmp/empty-override" 2>&1 || status=$?
[ "$status" -eq 2 ]
grep -qF 'empty KhaozNativeLibPath' "$task_tmp/empty-override"
[ ! -s "$PREREQUISITE_COMMANDS" ]
: > "$PREREQUISITE_COMMANDS"
sh scripts/build-release-tests.sh "$project" --no-restore "-p:KhaozNativeLibPath=$FIXTURE_STAGE"
grep -qxF "dotnet build $project -c Release --no-restore -p:KhaozNativeLibPath=$FIXTURE_STAGE$release_references" "$PREREQUISITE_COMMANDS"
: > "$PREREQUISITE_COMMANDS"
property_option="-property:Configuration=Release,KhaozNativeLibPath=$FIXTURE_STAGE"
sh scripts/build-release-tests.sh "$project" --no-restore "$property_option"
grep -qxF "dotnet build $project -c Release --no-restore $property_option$release_references" "$PREREQUISITE_COMMANDS"
: > "$PREREQUISITE_COMMANDS"
sh scripts/build-release-tests.sh "$project" --no-restore --property "KhaozNativeLibPath=$FIXTURE_STAGE"
grep -qxF "dotnet build $project -c Release --no-restore --property KhaozNativeLibPath=$FIXTURE_STAGE$release_references" "$PREREQUISITE_COMMANDS"
foundation=KhaozEngine.Foundation.Tests/KhaozEngine.Foundation.Tests.csproj
run_build "$foundation"
selected_only "$foundation"
export FIXTURE_STAGE_AVAILABLE=true
run_build "$project"
grep -qxF "dotnet build $project -c Release --no-restore -p:KhaozNativeLibPath=$FIXTURE_STAGE -p:KhaozNativeLibraryOnly=true$release_references" "$PREREQUISITE_COMMANDS"
directory=${project%/*}
run_build "$directory"
grep -qxF "dotnet build $directory -c Release --no-restore -p:KhaozNativeLibPath=$FIXTURE_STAGE -p:KhaozNativeLibraryOnly=true$release_references" "$PREREQUISITE_COMMANDS"
printf 'transitive world-data builds, including project directories, require the stage and preserve explicit properties\n'
cat > "$task_tmp/test-stage.proj" <<XML
<Project>
  <PropertyGroup>
    <TargetDir>$task_tmp/output-bin/</TargetDir>
    <NETCoreSdkPortableRuntimeIdentifier>osx-arm64</NETCoreSdkPortableRuntimeIdentifier>
    <FixtureDomains Condition="'\$(FixtureDomains)' == ''">worlddata</FixtureDomains>
  </PropertyGroup>
  <Import Project="$source/build/StageNativeAssets.targets" />
  <Import Project="$source/build/WorldDataTestStage.targets" />
  <Target Name="ResolveNativeTestStageRequirements">
    <PropertyGroup><_KhaozRequiredTestDomains>\$(FixtureDomains)</_KhaozRequiredTestDomains></PropertyGroup>
  </Target>
  <Target Name="PrepareForBuild" />
  <Target Name="VSTest">
    <Touch Files="$task_tmp/started" AlwaysCreate="true" />
  </Target>
</Project>
XML
if "$real_dotnet" msbuild "$task_tmp/test-stage.proj" -t:PrepareForBuild > "$task_tmp/output" 2>&1; then exit 1; fi
"$real_dotnet" msbuild "$task_tmp/test-stage.proj" -t:PrepareForBuild -p:KhaozNativeStageLater=true
for staged in missing invalid; do
  if [ "$staged" = invalid ]; then
    mkdir -p "$task_tmp/output-bin"
    printf 'not a Mac library\n' > "$task_tmp/output-bin/libkhaoz_native.dylib"
  fi
  if "$real_dotnet" msbuild "$task_tmp/test-stage.proj" -t:VSTest -p:VSTestNoBuild=true \
       -p:KhaozNativeStageLater=true > "$task_tmp/output" 2>&1; then exit 1; fi
  [ ! -e "$task_tmp/started" ]
done
printf 'deferred build still refuses absent and invalid libraries before a no-build test starts\n'
# An unpacked output gets the library in the projects whose own build stages it, and in no other.
rm -rf "$task_tmp/output-bin"
mkdir -p "$task_tmp/unpacked-stage"
printf 'a library\n' > "$task_tmp/unpacked-stage/libkhaoz_native.dylib"
stage_output() {
  "$real_dotnet" msbuild "$task_tmp/test-stage.proj" -t:StageNativeTestOutput -p:VSTestNoBuild=true "$@" > "$task_tmp/output" 2>&1
}
if stage_output; then exit 1; fi
if stage_output "-p:KhaozNativeLibPath=$task_tmp/unpacked-stage"; then exit 1; fi
[ ! -e "$task_tmp/output-bin/libkhaoz_native.dylib" ]
stage_output "-p:KhaozNativeLibPath=$task_tmp/unpacked-stage" -p:FixtureDomains= -p:_KhaozStageForTestDomains=true
[ ! -e "$task_tmp/output-bin/libkhaoz_native.dylib" ]
stage_output "-p:KhaozNativeLibPath=$task_tmp/unpacked-stage" -p:FixtureDomains=
[ -e "$task_tmp/output-bin/libkhaoz_native.dylib" ]
printf 'an unpacked output refuses absent and invalid libraries and gets one only where its own build stages it\n'
render=tools/Renderer.Perf.Tests/Renderer.Perf.Tests.csproj
python3 -B scripts/world_data_projects.py --render "$render" | grep -qxF "$render"
export FIXTURE_STAGE_FLAGS='--host --allow-reused-objects --render --allow-ci-build'
run_build "$render"
grep -qxF "dotnet build $render -c Release --no-restore -p:KhaozNativeLibPath=$FIXTURE_STAGE -p:KhaozNativeLibraryOnly=true$release_references" "$PREREQUISITE_COMMANDS"
printf 'a transitive Render3D build requests the render stage\n'

export FIXTURE_STAGE_FLAGS='--host --allow-reused-objects --world-data --render --allow-ci-build'
: > .testhealth-baseline
: > "$PREREQUISITE_COMMANDS"
export PREREQUISITE_FIRST_COMMAND=91
status=0
sh scripts/check-test-health.sh --preview > "$task_tmp/output" 2>&1 || status=$?
[ "$status" -eq 1 ]
grep -qxF "dotnet build KhaozEngine.slnx -c Release --no-incremental -p:KhaozTestHealthMode=report -p:TreatWarningsAsErrors=false" "$PREREQUISITE_COMMANDS"
grep -qxF "$FIXTURE_STAGE" "$PREREQUISITE_COMMANDS"
grep -qxF true "$PREREQUISITE_COMMANDS"
[ "$(wc -l < "$PREREQUISITE_COMMANDS" | tr -d ' ')" -eq 4 ]
[ ! -s .testhealth-baseline ]

: > "$PREREQUISITE_COMMANDS"
status=0
sh scripts/update-shader-bundle-hashes.sh --logger 'console;verbosity=quiet' -- RunConfiguration.MaxCpuCount=1 > "$task_tmp/output" 2>&1 || status=$?
[ "$status" -eq 91 ]
grep -qxF "dotnet test $root/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj -c Release --filter FullyQualifiedName~ShaderBundleHashTests --logger console;verbosity=quiet -- RunConfiguration.MaxCpuCount=1" "$PREREQUISITE_COMMANDS"
grep -qxF "$FIXTURE_STAGE" "$PREREQUISITE_COMMANDS"
grep -qxF true "$PREREQUISITE_COMMANDS"
grep -qxF 1 "$PREREQUISITE_COMMANDS"
printf 'test-health and shader hash maintenance stage their first command\n'
