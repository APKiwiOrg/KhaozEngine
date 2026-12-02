"""Extract complete xUnit case identities from VSTest discovery diagnostics."""

import hashlib
import json
from pathlib import Path
import re
import sys
from uuid import UUID

from vulkan_suite_results import assembly_name


WIRE_PREFIX = "TestRequestHandler.SendData: sending data from testhost: "
XUNIT_CASE = re.compile(r"\[xUnit\.net [^\]]+\] [^:]+: Discovered test case '(.*)' "
                        r"\(ID = '([0-9a-f]+)', VS FQN = '([^']+)'\)", re.DOTALL)


def host_cases(path):
    names, cases, completions = {}, [], []
    with path.open(encoding="utf-8-sig") as log:
        for line in log:
            _, marker, message = line.partition(WIRE_PREFIX)
            if not marker:
                continue
            event = json.loads(message)
            kind, payload = event["MessageType"], event["Payload"]
            if kind == "TestSession.Message":
                match = XUNIT_CASE.fullmatch(payload["Message"])
                if match:
                    display, identity, method = match.groups()
                    names[identity, method] = display
            elif kind in ("TestDiscovery.TestFound", "TestDiscovery.Completed"):
                if kind == "TestDiscovery.Completed":
                    completions.append((payload["IsAborted"], payload["TotalTests"]))
                    payload = payload["LastDiscoveredTests"] or []
                cases.extend((case["ExecutorUri"], case["Source"], case["FullyQualifiedName"], case["Id"])
                             for case in payload)

    if completions != [(False, len(cases))]:
        raise ValueError(f"Incomplete VSTest discovery in {path.name}")

    # The pinned xUnit adapter hashes its original case identity into the VSTest case ID.
    # https://github.com/xunit/visualstudio.xunit/blob/2.8.2/src/xunit.runner.visualstudio/Sinks/VsDiscoverySink.cs
    executors = {executor for executor, _, _, _ in cases}
    displays = {}
    for (identity, method), display in names.items():
        for executor in executors:
            raw_id = hashlib.sha1((executor + identity).encode("utf-16-le"), usedforsecurity=False).digest()[:16]
            displays[str(UUID(bytes_le=raw_id)), method] = display

    if len(names) != len(cases):
        raise ValueError(f"Incomplete xUnit case inventory in {path.name}")
    for _, source, method, identity in cases:
        yield assembly_name(source), method, displays[identity, method], identity


def main():
    paths = sorted(Path(sys.argv[1]).glob("discovery.host.*.log"))
    if not paths:
        raise ValueError("VSTest produced no discovery diagnostics")
    rows = sorted(row for path in paths for row in host_cases(path))
    if len(rows) != len(set(rows)):
        raise ValueError("VSTest reported duplicate discovery identities")
    for row in rows:
        print(json.dumps(row))


if __name__ == "__main__":
    main()
