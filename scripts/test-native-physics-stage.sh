#!/bin/sh
set -eu
test "${KE_NATIVE_PHYSICS:-}" = 1
results=${RUNNER_TEMP:?}/native-physics-canary
project=KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj
if [ -n "${KE_PHYSICS_STAGE_QUALIFICATION:-}" ]; then
  mkdir -p "$results"
  KE_PHYSICS_LOAD_PROOF="$results/loaded.json"
  rm -f "$KE_PHYSICS_LOAD_PROOF"
  export KE_PHYSICS_LOAD_PROOF
fi
KE_NATIVE_TESTS=1 dotnet test "$project" -c Release "$@" --filter NativePhysicsStageCanary=true \
  --logger 'trx;LogFileName=canary.trx' --results-directory "$results"

python=python3
if [ "${RUNNER_OS:-}" = Windows ]; then python=python; fi
"$python" -B - "$results/canary.trx" <<'PY'
from sys import argv
from xml.etree import ElementTree

counters = ElementTree.parse(argv[1]).findall(".//{*}Counters")
expected = {"total": "1", "executed": "1", "passed": "1", "failed": "0"}
if len(counters) != 1 or any(counters[0].get(key) != value for key, value in expected.items()):
    raise SystemExit("The native physics staging canary must pass exactly once.")
print("Verified one passing native physics staging canary.")
PY
if [ -n "${KE_PHYSICS_STAGE_QUALIFICATION:-}" ]; then
  "$python" -B scripts/native_physics_attestation.py "$KE_PHYSICS_STAGE_QUALIFICATION" \
    --observation "$KE_PHYSICS_LOAD_PROOF" --test-host "$(dirname "$project")/bin/Release/net10.0"
fi
