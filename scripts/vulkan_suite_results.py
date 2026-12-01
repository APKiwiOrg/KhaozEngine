"""Reconcile VSTest discovery and execution inventories for Vulkan evidence."""
from collections import Counter
import json
from pathlib import PurePosixPath
import re
import xml.etree.ElementTree as ET

TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
FAILURE_PREFIX = "KE_VULKAN_FAILURE "


def assembly_name(path):
    return PurePosixPath(path.replace("\\", "/")).stem


def discoveries(path):
    if not path.is_file():
        return Counter()
    with path.open(encoding="utf-8") as inventory:
        return Counter(tuple(json.loads(line)) for line in inventory)


def result_rows(paths):
    for path in paths:
        root = ET.parse(path).getroot()
        units = {unit.attrib["id"]: unit for unit in root.iter(TRX + "UnitTest")}
        for result in root.iter(TRX + "UnitTestResult"):
            unit = units[result.attrib["testId"]]
            method = unit.find(TRX + "TestMethod")
            assembly = assembly_name(method.attrib["codeBase"])
            identity = f"{method.attrib['className']}.{method.attrib['name']}"
            output = result.find(TRX + "Output")
            if output is None:
                output = ET.Element("Output")
            error = output.find(TRX + "ErrorInfo")
            message = "" if error is None else error.findtext(TRX + "Message", "")
            stdout = output.findtext(TRX + "StdOut", "")
            payloads = [line.strip().removeprefix(FAILURE_PREFIX) for line in stdout.splitlines()
                        if line.strip().startswith(FAILURE_PREFIX)]
            yield {"assembly": assembly, "test": result.attrib["testName"], "method": identity,
                   "case_id": result.attrib["testId"],
                   "outcome": result.attrib["outcome"], "reason": message or stdout.strip(),
                   "boundary": payloads, "execution": result.get("executionId"),
                   "hosts": re.findall(r"^[ \t]*KE_VULKAN_TEST_HOST (\d+)[ \t]*$", stdout, re.MULTILINE)}


def reconcile(expected, rows):
    actual = Counter((row["assembly"], row["method"], row["test"], row["case_id"]) for row in rows)
    executions = Counter(row["execution"] for row in rows)
    return {"missing": sorted((expected - actual).elements()),
            "unexpected": sorted((actual - expected).elements()),
            "non_unique_executions": sorted(identity or "" for identity, count in executions.items()
                                            if not identity or count != 1)}


def classify(rows):
    refusals, unattributed = [], []
    for result in rows:
        boundaries = result["boundary"]
        identity = {"assembly": result["assembly"], "test": result["test"]}
        if result["outcome"] != "Failed":
            if boundaries:
                unattributed.append({**identity, "issue": "BOUNDARY_ON_NONFAILURE"})
            continue
        if len(boundaries) != 1:
            issue = "AMBIGUOUS_FAILURE_BOUNDARY" if boundaries else "UNMATCHED_FAILURE"
            unattributed.append({**identity, "issue": issue})
            continue
        for entry in json.loads(boundaries[0]):
            if "reason" in entry:
                refusals.append({**identity, **entry})
            else:
                unattributed.append({**identity, "issue": "UNCLASSIFIED_EXCEPTION", "type": entry["type"]})
    return refusals, unattributed
