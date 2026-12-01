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
    tests, listing, assembly = Counter(), False, None
    for line in path.read_text(errors="replace").splitlines():
        host = re.fullmatch(r"Test run for (.+\.dll)(?: \(.*\))?", line.strip())
        if host:
            assembly, listing = assembly_name(host[1]), False
        elif line.strip() == "The following Tests are available:":
            listing = True
        elif assembly is not None and listing and line.startswith("    ") and line.strip():
            tests[assembly, line.strip()] += 1
        elif line.strip():
            listing = False
    return tests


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
                   "outcome": result.attrib["outcome"], "reason": message or stdout.strip(),
                   "boundary": payloads,
                   "hosts": re.findall(r"^[ \t]*KE_VULKAN_TEST_HOST (\d+)[ \t]*$", stdout, re.MULTILINE)}


def reconcile(expected, rows):
    counters = Counter((row["assembly"], row["test"]) for row in rows)
    exact = expected & counters
    missing, extra = expected - exact, counters - exact
    # A single method-only discovery can be a theory whose rows are enumerated at execution.
    deferred = []
    for key, count in list(missing.items()):
        assembly, method = key
        acceptable = {row["test"] for row in rows if row["assembly"] == assembly and row["method"] == method
                      and row["test"].startswith(method + "(")}
        matches = [row for row in extra if row[0] == assembly and row[1] in acceptable]
        if count == 1 and matches and all(extra[row] == 1 for row in matches):
            for match in matches:
                del extra[match]
            del missing[key]
            deferred.append({"assembly": assembly, "method": method, "rows": len(matches)})
    return {"missing": sorted(missing.elements()), "unexpected": sorted(extra.elements()), "deferred": deferred}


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
