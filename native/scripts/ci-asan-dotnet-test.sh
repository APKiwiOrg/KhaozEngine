#!/bin/sh
set -eu

[ "$#" -eq 1 ] || { echo "usage: $0 <results-dir>" >&2; exit 2; }
results=$1

runtime=$("${CLANG:-clang}" -print-file-name="libclang_rt.asan-$(uname -m).so")
test -f "$runtime"
echo "ASan runtime: $runtime"

test_output=KhaozEngine.Physics.Jolt.Tests/bin/Release/net10.0
library="$test_output/NativeTestAssets/libkhaoz_native.so"
imports=$(nm -D --undefined-only "$library")
if ! printf '%s\n' "$imports" | grep -q ' __asan_init$'; then
    echo "::error::$library is missing ASan instrumentation"
    exit 1
fi

logs="$results/asan"
mkdir "$logs"
settings="$results/asan.runsettings"
# Preload only the managed test host and its children. Preloading the dotnet CLI can abort before VSTest starts.
cat > "$settings" <<SETTINGS
<RunSettings>
  <RunConfiguration>
    <EnvironmentVariables>
      <LD_PRELOAD>$runtime</LD_PRELOAD>
      <ASAN_OPTIONS>detect_leaks=0:halt_on_error=1:abort_on_error=1:atexit=1:log_path=$logs/testhost</ASAN_OPTIONS>
      <UBSAN_OPTIONS>halt_on_error=1:print_stacktrace=1</UBSAN_OPTIONS>
    </EnvironmentVariables>
  </RunConfiguration>
</RunSettings>
SETTINGS

status=0
dotnet test "$test_output/KhaozEngine.Physics.Jolt.Tests.dll" --settings "$settings" \
    --filter "Category!=Diagnostic&Category!=LiveSocket" --logger "trx;LogFileName=asan.trx" \
    --results-directory "$results" || status=$?
echo "dotnet test exit status: $status"

set -- "$logs"/testhost.*
if [ ! -f "$1" ]; then
    echo "::error::ASan wrote no test host log"
    exit 1
fi
for log; do
    echo "== $log"
    head -n 6 "$log"
done
if grep -l "ERROR: AddressSanitizer" "$@"; then
    echo "::error::AddressSanitizer reported an error in the test host"
    exit 1
fi
[ "$status" -eq 0 ] || exit "$status"
python3 native/scripts/check-required-tests.py "$results/asan.trx" --minimum 6 \
    --require 'KhaozEngine.Tests.Physics.Jolt.NativeLoaderTests.*'
