"""Expected managed results for the packaged candidate fixture suites."""

import argparse
from pathlib import Path
import runpy


SUITES = {
    "game": ("KhaozEngine.Game.Tests", (
        "PhysicsRebaseTests", "ConstraintTests", "ConstraintMotorAllocTests", "DynamicBodyTests",
        "BepuCertifiedCapsuleSweepTests", "CertifiedSweepBoundsTests", "CertifiedMeshSweepCoverageTests",
        "CertifiedRigidSweepCorrespondenceTests", "ClosedFootprintProposalTests", "AuthoredAddressInventoryTests",
        "CapturedStairExplicitSweepTests", "PairedMovementTraceTests",
        "SupportNeighborhoodEquivalenceTests", "SupportDecisionOracleTests",
    ), (
        "*.PhysicsRebaseTests.Rebase_SettledStack_KeepsItsContacts*candidate: True*",
        "*.ConstraintMotorAllocTests.SetConstraintTarget_SteadyState_AllocatesNothing*candidate: True*",
        "*.CertifiedSweepBoundsTests.LargeAuthoredHullPreservesSolidQueries*jolt: True*",
        "*.CertifiedMeshSweepCoverageTests.SelectedMeshRetainsTheExactFirstTriangleEvent*jolt: True*",
        "*.CertifiedRigidSweepCorrespondenceTests.RotatedBoxRigidRootSubtractionCannotPublishClear*jolt: True*",
        "*.PairedMovementTraceTests.StreamedSelectionPublishesInstallEvictAndRebaseTogether*candidate: True*",
        "*.SupportNeighborhoodEquivalenceTests.NeighborhoodsAndSupportMatchTheRecordedFixture*candidate: True*",
        "*.SupportNeighborhoodEquivalenceTests.FrozenSupportDecisionsMatchAcrossRepresentedBackends",
        "*.SupportNeighborhoodEquivalenceTests.FrozenSupportNumericEnclosuresCoverEachRepresentedGeometry",
    ), 354),
    "movement": ("KhaozEngine.Movement.Tests", ("LowLipTraversalTests",),
                 ("*.LowLipTraversalTests.RouteCrossesOntoTheDeck*candidate: True*",), 24),
    "tile": ("KhaozEngine.TileWorld.Physics.Tests", ("CharacterOnTileWorldTests",),
             ("*.CharacterOnTileWorldTests.ABodyWalksUpASlopeAndStaysOnTheGround*candidate: True*",), 24),
    "installed-shapes": ("KhaozEngine.Physics.Jolt.Tests", ("InstalledShapeQueryTests",), (
        "*.InstalledShapeQueryTests.DegenerateHullRefusesBeforeInstallation*",
        "*.InstalledShapeQueryTests.ReducedHullWithInteriorPaddingKeepsStockFaces*",
        "*.InstalledShapeQueryTests.OrdinaryAndSelectedQueriesHonorFilters",
        "*.InstalledShapeQueryTests.FlatCompoundKeepsBaseAlignmentAndPublishesRepresentedLeaves",
        "*.InstalledShapeQueryTests.RecycledStaticIsVisibleThroughAnOldExclusion",
    ), 8),
}


def required_cases(suite):
    _, classes, specific, minimum = SUITES[suite]
    return (*specific, *(f"*.{name}.*" for name in classes)), minimum


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("suite", choices=SUITES)
    parser.add_argument("results", nargs="?")
    args = parser.parse_args()
    project, classes, _, _ = SUITES[args.suite]
    if args.results is None:
        print(project)
        print("|".join(f"FullyQualifiedName~{name}" for name in classes))
        return 0

    from sys import argv
    guard = Path(__file__).resolve().parents[3] / "native/scripts/check-required-tests.py"
    required, minimum = required_cases(args.suite)
    argv[:] = [str(guard), args.results, "--minimum", str(minimum)]
    for pattern in required:
        argv.extend(("--require", pattern))
    return runpy.run_path(str(guard))["main"]()


if __name__ == "__main__":
    raise SystemExit(main())
