"""Expected managed results for the packaged candidate fixture suites."""

import argparse
from collections import Counter
import json
from pathlib import Path
from xml.etree import ElementTree

from evidence_checks import require


SUITES = {
    "game": ("KhaozEngine.Game.Tests", (
        "PhysicsRebaseTests", "ConstraintTests", "ConstraintMotorAllocTests", "DynamicBodyTests",
        "BepuCertifiedCapsuleSweepTests", "CertifiedSweepBoundsTests", "CertifiedMeshSweepCoverageTests",
        "CertifiedRigidSweepCorrespondenceTests", "ClosedFootprintProposalTests", "AuthoredAddressInventoryTests",
        "CapturedStairExplicitSweepTests", "PairedMovementTraceTests",
        "SupportNeighborhoodEquivalenceTests", "SupportDecisionOracleTests",
    )),
    "movement": ("KhaozEngine.Movement.Tests", ("LowLipTraversalTests",)),
    "tile": ("KhaozEngine.TileWorld.Physics.Tests", ("CharacterOnTileWorldTests",)),
    "installed-shapes": ("KhaozEngine.Physics.Jolt.Tests", ("InstalledShapeQueryTests",)),
}

EXPECTED = json.loads(Path(__file__).with_name("candidate-cases.json").read_bytes())


def trx_rows(root):
    for test in root.findall(".//{*}UnitTestResult"):
        details = [test.findtext(f"{{*}}Output/{part}") for part in ("{*}ErrorInfo/{*}Message", "{*}StdOut")]
        yield test.attrib["testName"], test.get("outcome") == "Passed", "\n".join(filter(None, details))


def verify_inventory(suite, data):
    rows = list(trx_rows(ElementTree.fromstring(data)))
    failure = next((f"{name}: {detail}" for name, passed, detail in rows if not passed), None)
    require(not failure, "test_failed", failure or "")
    expected = Counter(EXPECTED[suite])
    require(expected and all(count == 1 for count in expected.values()), "missing_tests",
            f"{suite}: the expected inventory is empty or repeats a case")
    observed = Counter(name for name, _, _ in rows)
    require(observed == expected, "missing_tests",
            f"{suite}: missing {list((expected - observed).elements())}, "
            f"unexpected or duplicate {list((observed - expected).elements())}")
    return len(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("suite", choices=SUITES)
    parser.add_argument("results", nargs="?", type=Path)
    args = parser.parse_args()
    project, classes = SUITES[args.suite]
    if args.results is None:
        print(project)
        print("|".join(f"FullyQualifiedName~{name}" for name in classes))
        return 0
    try:
        passed = verify_inventory(args.suite, args.results.read_bytes())
        print(f"{args.results}: {passed} required cases passed")
    except (OSError, ValueError, ElementTree.ParseError) as error:
        parser.exit(1, f"{args.results}: {error}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
