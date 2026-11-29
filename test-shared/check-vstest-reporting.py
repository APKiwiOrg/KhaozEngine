#!/usr/bin/env python3
"""Check that a VSTest diagnostic host log reports each test event synchronously."""

import argparse
import json
from pathlib import Path


RECORD_START = "TestExecutionRecorder.RecordStart: Starting test: "
RECORD_RESULT = "TestExecutionRecorder.RecordResult: Received result for test: "
SEND_DATA = "TestRequestHandler.SendData: sending data from testhost: "


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host_log", type=Path)
    args = parser.parse_args()

    pending = {}
    recorded = updates = mismatches = 0
    with args.host_log.open(encoding="utf-8-sig") as log:
        for line in log:
            if RECORD_START in line or RECORD_RESULT in line:
                thread = line.split(", ", 2)[1]
                pending[thread] = "ActiveTests" if RECORD_START in line else "NewTestResults"
                recorded += 1
                continue
            prefix, separator, message = line.partition(SEND_DATA)
            if not separator:
                continue
            envelope = json.loads(message)
            if envelope["MessageType"] != "TestExecution.StatsChange":
                continue
            payload = envelope["Payload"]
            thread = prefix.split(", ", 2)[1]
            expected = pending.pop(thread, None)
            events = [kind for kind in ("ActiveTests", "NewTestResults") for _ in payload[kind] or []]
            updates += 1
            mismatches += events != [expected]

    print(f"{recorded} recorded events, {updates} updates, {mismatches} updates without a matching single event")
    return 0 if recorded and not pending and updates == recorded and not mismatches else 1


if __name__ == "__main__":
    raise SystemExit(main())
