"""Deliberate faults that tests have to catch, proven by the repository's fault tool on a list the caller gives."""

import hashlib
from pathlib import Path
import re

from .native_steps import native_sources
from .steps import Step, StepFailed, python
from .tree import GateError

TOOL = "scripts/native-break.py"
# What a fault costs beside one that is compiled behind a guard, and what one part of a list should cost.
OWN_BUILD, PART = 5, 100


def read_list(path):
    """The faults of a list, each with the defaults above it. The tool itself checks what they say."""
    try:
        import tomllib
        defaults = tomllib.loads(Path(path).read_text(encoding="utf-8"))
    except (ImportError, OSError, ValueError) as error:
        raise GateError(f"{path}: {error}") from error
    faults = [{**defaults, **row} for row in defaults.pop("fault", [])]
    if not faults:
        raise GateError(f"{path} names no fault")
    return faults


def fault_steps(gate, path):
    """One step for each part of a list. The parts share what the tool built, in a folder outside the tree."""
    faults = read_list(path)
    managed = [fault for fault in faults if str(fault.get("file", "")).endswith(".cs")]
    projects = []
    for name in sorted({str(fault.get("project", "")) for fault in managed}):
        found = [project for project in gate.projects.graph if project.endswith(f"/{name}.csproj")]
        if len(found) != 1:
            raise GateError(f"{path}: {name or 'a C# fault without a project'} is not one project of this tree")
        projects += found
    cost = sum(OWN_BUILD if fault in managed or fault.get("own-build") else 1 for fault in faults)
    count = min(len(faults), -(-cost // PART))
    details = {"list": path, "projects": projects, "native": len(managed) < len(faults)}
    return [Faults(gate, f"faults {Path(path).stem} {number}/{count}", shard=f"{number}/{count}", **details)
            for number in range(1, count + 1)]


class Faults(Step):
    kind = "break"

    def inputs(self):
        gate, details = self.gate, self.details
        inputs = self.base_inputs(gate.tools.python())
        inputs.value("list", hashlib.sha256(Path(details["list"]).read_bytes()).hexdigest())
        inputs.files("fault tool", {name: gate.tree.files[name] for name in gate.references.closure(TOOL)})
        if details["native"]:
            inputs.value("compiler", gate.tools.compiler()).value("programs", [gate.preset, gate.build.identities])
            inputs.files("native files", gate.tree.select(native_sources))
        for project in details["projects"]:
            inputs.value(f"output of {project}", [gate.outputs.inputs(project).key, gate.outputs.native(project)])
        return inputs

    def perform(self, log):
        gate, details = self.gate, self.details
        for project in details["projects"]:
            if gate.outputs.state(project) != "current":
                raise StepFailed(f"the build output of {project} is not from this tree and native library")
        code = self.call(log, *python(TOOL, details["list"], "--shard", details["shard"], "--build", gate.build.folder),
                         check=False)
        outcomes = dict(re.findall(r"^(caught|survived|not run) (\d+: .*)$", log.read_text(encoding="utf-8", errors="replace"), re.M))
        if code != 0:
            missed = [f"{name} {outcomes[name]}" for name in ("survived", "not run") if not outcomes.get(name, "0:").startswith("0:")]
            raise StepFailed("; ".join(missed) or f"{Path(TOOL).name} exited with {code}")
        return {"note": f"{outcomes.get('caught', '0:').partition(':')[0]} faults caught"}
