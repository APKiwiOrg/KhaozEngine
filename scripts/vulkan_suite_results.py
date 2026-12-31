"""Reconcile VSTest discovery and execution inventories for Vulkan evidence."""
from collections import Counter
import json
from pathlib import PurePosixPath
import re
import xml.etree.ElementTree as ET

TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def assembly_name(path):
    return PurePosixPath(path.replace("\\", "/")).stem


def discoveries(path):
    if not path.is_file():
        return Counter()
    with path.open(encoding="utf-8") as inventory:
        return Counter(tuple(json.loads(line)) for line in inventory)


def result_rows(paths, *, prefix="KE_VULKAN", assemblies=None):
    failure_prefix = f"{prefix}_FAILURE "
    host_pattern = rf"^[ 	]*{re.escape(prefix)}_TEST_HOST (\d+)[ 	]*$"
    for path in paths:
        root = ET.parse(path).getroot()
        units = {unit.attrib["id"]: unit for unit in root.iter(TRX + "UnitTest")}
        for result in root.iter(TRX + "UnitTestResult"):
            unit = units[result.attrib["testId"]]
            method = unit.find(TRX + "TestMethod")
            assembly = assembly_name(method.attrib["codeBase"])
            if assemblies is not None:
                assembly = assemblies.get(assembly.casefold(), assembly)
            identity = f"{method.attrib['className']}.{method.attrib['name']}"
            output = result.find(TRX + "Output")
            if output is None:
                output = ET.Element("Output")
            error = output.find(TRX + "ErrorInfo")
            message = "" if error is None else error.findtext(TRX + "Message", "")
            stdout = output.findtext(TRX + "StdOut", "")
            payloads = [line.strip().removeprefix(failure_prefix) for line in stdout.splitlines()
                        if line.strip().startswith(failure_prefix)]
            evidence = {}
            if prefix == "KE_METAL":
                for key, tag in (("case_evidence", "KE_METAL_CASE_EVIDENCE "), ("metal_contracts", "KE_METAL_CONTRACT ")):
                    evidence[key] = [json.loads(line.strip().removeprefix(tag))
                                     for line in stdout.splitlines() if line.strip().startswith(tag)]
            yield {"assembly": assembly, "test": result.attrib["testName"], "method": identity,
                   "case_id": result.attrib["testId"], "codebase": method.attrib["codeBase"],
                   "outcome": result.attrib["outcome"], "reason": message or stdout.strip(),
                   "boundary": payloads, "execution": result.get("executionId"),
                   "hosts": re.findall(host_pattern, stdout, re.MULTILINE),
                   "stock_providers": re.findall(r"^[ \t]*KE_GPU_STOCK_PROVIDER (\w+)[ \t]*$", stdout, re.MULTILINE), **evidence}


def case_identity(row):
    return row["assembly"], row["method"], row["test"], row["case_id"]


def reconcile(expected, rows):
    actual = Counter(map(case_identity, rows))
    executions = Counter(row["execution"] for row in rows)
    return {"missing": sorted((expected - actual).elements()),
            "unexpected": sorted((actual - expected).elements()),
            "non_unique_executions": sorted(identity or "" for identity, count in executions.items()
                                            if not identity or count != 1)}


def census_errors(census, shown=10):
    """The annotations of a census, one for each test that the list and the results count differently."""
    counts = {}
    for side, key in enumerate(("missing", "unexpected")):
        for assembly, method, *_ in census[key]:
            counts.setdefault((assembly, method), [0, 0])[side] += 1
    lines = [f"{assembly}, {method}: {listed} listed without a result, {ran} results that were not listed"
             for (assembly, method), (listed, ran) in sorted(counts.items())]
    if census["non_unique_executions"]:
        lines.append(f"{len(census['non_unique_executions'])} execution ids are empty or appear twice")
    if len(lines) > shown:
        lines[shown:] = [f"{len(lines) - shown} more in the census of the receipt"]
    return [f"::error title=TEST_CENSUS_MISMATCH::{line}" for line in lines]
