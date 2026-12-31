"""The tools that the Windows Vulkan contract step calls, as stand-ins. RED names the one part that fails."""

import json
import os
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

ASSEMBLY = "KhaozEngine.Gpu.Vulkan.Tests"
TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
PYTHON = """case "$RED" in "${2##*/}"|"$3") exit 1 ;; esac
case "$2 $3" in
*" fetch") mkdir "$5" && echo '{"run": 42, "attempt": 1}' > "$5/provenance.json" ;;
*windows-vulkan-fixtures.py*) shift 2; exec "$PYTHON" -B "$SCRIPTS/windows-vulkan-fixtures.py" "$@" ;;
esac"""
MODELLED = 'exec "$PYTHON" -B "$STAND_IN" %s "$@"'
TOOLS = {"tools/cygpath": 'echo "$2"', "tools/python": PYTHON, "tools/python3": PYTHON, "tools/dotnet": MODELLED % "dotnet",
         "scripts/vulkan-suite-discover.sh": MODELLED % "discover"}


def install(root):
    """Write the tools below root and return the variables that they need."""
    for path, body in TOOLS.items():
        (root / path).parent.mkdir(exist_ok=True)
        (root / path).write_text(f"#!/bin/sh\n{body}\n")
        (root / path).chmod(0o755)
    return {"PATH": f"{root / 'tools'}{os.pathsep}{os.environ['PATH']}", "PYTHON": sys.executable, "RED": "",
            "SCRIPTS": str(Path(__file__).resolve().parents[1]), "STAND_IN": str(Path(__file__).resolve())}


def trx(path, *rows, outcome="Passed"):
    root = ET.Element(TRX + "TestRun")
    for _, method, display, identity in rows:
        class_name, method_name = method.rsplit(".", 1)
        unit = ET.SubElement(root, TRX + "UnitTest", id=identity)
        ET.SubElement(unit, TRX + "TestMethod", codeBase=rf"D:\tests\{ASSEMBLY.lower()}.dll",
                      className=class_name, name=method_name)
        ET.SubElement(root, TRX + "UnitTestResult", testId=identity, testName=display, outcome=outcome,
                      executionId=f"run-{identity}")
    ET.ElementTree(root).write(path)


def holds(text, properties):
    """Evaluate a test filter as VSTest does, where & binds closer than |."""
    tokens = re.findall(r"[()&|]|[^()&|]+", text)

    def either():
        found = both()
        while tokens[:1] == ["|"]:
            tokens.pop(0)
            found = both() or found
        return found

    def both():
        found = condition()
        while tokens[:1] == ["&"]:
            tokens.pop(0)
            found = condition() and found
        return found

    def condition():
        token = tokens.pop(0)
        if token == "(":
            found = either()
            assert tokens.pop(0) == ")", text
            return found
        name, operator, value = re.fullmatch(r"(\w+)(!~|!=|~|=)(.+)", token).groups()
        known = properties.get(name, "").casefold()
        found = value.casefold() in known if "~" in operator else value.casefold() == known
        return found != operator.startswith("!")

    found = either()
    assert not tokens, text
    return found


def stand_in(name, arguments):
    """Discovery and dotnet test on the cases in cases.json."""
    text = arguments[1] if name == "discover" else arguments[arguments.index("--filter") + 1]
    if '"' in text:
        sys.exit("MSB4177: Invalid property.")
    rows = [row for row, traits in json.loads(Path("cases.json").read_text())
            if holds(text, {"FullyQualifiedName": row[1], "DisplayName": row[2], **traits})]
    if name == "discover":
        with open(arguments[0], "a", encoding="utf-8") as stream:
            stream.writelines(json.dumps(row) + "\n" for row in rows)
        return
    logger = arguments[arguments.index("--logger") + 1].partition("LogFileName=")[2]
    trx(Path(arguments[arguments.index("--results-directory") + 1], logger), *rows)
    with open("hosts.jsonl", "a", encoding="utf-8") as stream:
        loader = os.environ["KHAOZ_NATIVE_VULKAN_LOADER"].rpartition("\\")[2]
        stream.write(json.dumps([loader, os.environ["KE_VULKAN_VALIDATION"], len(rows)]) + "\n")
    sys.exit(int(os.environ.get("RED") == logger))


if __name__ == "__main__":
    stand_in(sys.argv[1], sys.argv[2:])
