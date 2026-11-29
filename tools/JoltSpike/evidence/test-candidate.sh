#!/usr/bin/env bash
set -euo pipefail

out=$1
python tools/JoltSpike/evidence/receipt_io.py verify-feed "$KHAOZ_NATIVE_FEED"
mkdir -p local-feed "$out"
unset KhaozNativeLibPath LD_LIBRARY_PATH LD_PRELOAD DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH DYLD_INSERT_LIBRARIES

failed=0
stamp=()
run_fixtures() {
    local project=$1 suite=$2 filter='' pattern
    shift 2
    local required=()
    for pattern; do
        filter="${filter:+$filter|}FullyQualifiedName~$pattern"
        required+=(--require "*.$pattern.*")
    done
    dotnet test "$project" -c Release -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
        -p:RestoreConfigFile="$PWD/native/smoke/nuget.config" \
        --filter "($filter)&Category!=Diagnostic&Category!=LiveSocket" \
        --logger "trx;LogFileName=$suite.trx" --results-directory "$out" || failed=1
    case "$suite" in
        game) required+=(
            --require '*.PhysicsRebaseTests.Rebase_SettledStack_KeepsItsContacts*candidate: True*'
            --require '*.ConstraintMotorAllocTests.SetConstraintTarget_SteadyState_AllocatesNothing*candidate: True*'
            --require '*.CertifiedSweepBoundsTests.LargeAuthoredHullPreservesSolidQueries*jolt: True*'
            --require '*.PairedMovementTraceTests.StreamedSelectionPublishesInstallEvictAndRebaseTogether*candidate: True*'
            --require '*.SupportNeighborhoodEquivalenceTests.NeighborhoodsAndSupportMatchTheRecordedFixture*candidate: True*'
        ) ;;
        movement) required+=(--require '*.LowLipTraversalTests.RouteCrossesOntoTheDeck*candidate: True*') ;;
        tile) required+=(--require '*.CharacterOnTileWorldTests.ABodyWalksUpASlopeAndStaysOnTheGround*candidate: True*') ;;
    esac
    python native/scripts/check-required-tests.py "$out/$suite.trx" "${required[@]}" || failed=1
    local build="$project/bin/Release/net10.0"
    if [ -f "$build/$project.dll" ]; then
        cp "$build/$project.dll" "$out/$suite.dll"
        stamp+=(--file "$suite.dll=$out/$suite.dll")
    fi
    if [ -f "$out/$suite.trx" ]; then
        stamp+=(--file "$suite.trx=$out/$suite.trx")
    fi
    if [ -f "$build/KhaozEngine.Physics.Jolt.dll" ]; then
        cp "$build/KhaozEngine.Physics.Jolt.dll" "$out/$suite-adapter.dll"
        stamp+=(--file "$suite-adapter.dll=$out/$suite-adapter.dll")
    fi
    python tools/JoltSpike/evidence/receipt_io.py stamp candidate "$out/$suite-identity.json" \
        --feed "$KHAOZ_NATIVE_FEED" --rid "$RID" --file "native=$build/runtimes/$RID/native/libkhaoz_native.so" \
        "${stamp[@]}" || failed=1
    stamp=()
}

run_fixtures KhaozEngine.Game.Tests game PhysicsRebaseTests ConstraintTests ConstraintMotorAllocTests DynamicBodyTests \
    BepuCertifiedCapsuleSweepTests CertifiedSweepBoundsTests ClosedFootprintProposalTests AuthoredAddressInventoryTests \
    CapturedStairExplicitSweepTests PairedMovementTraceTests SupportNeighborhoodEquivalenceTests SupportDecisionOracleTests
run_fixtures KhaozEngine.Movement.Tests movement LowLipTraversalTests
run_fixtures KhaozEngine.TileWorld.Physics.Tests tile CharacterOnTileWorldTests
exit "$failed"
