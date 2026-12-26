"""Receipts of passed steps, keyed by a hash of all that decides their result."""

from datetime import datetime, timezone
import json
import os
import re
import threading
import time

from .tree import digest

FORMAT = 3
KEPT = 12


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(f".{path.name}.{os.getpid()}.{threading.get_ident()}")
    temporary.write_text(json.dumps(value, indent=1, sort_keys=True) + "\n", encoding="utf-8")
    os.replace(temporary, path)


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def stamp(path):
    """What stat knows of a file."""
    try:
        info = os.stat(path)
    except OSError:
        return None
    return [info.st_size, info.st_mtime_ns, info.st_ino]


class Receipts:
    """The receipts of one worktree. Inputs are digests under a label for each kind of input."""

    def __init__(self, folder, enabled=True, since=0):
        self.folder = folder
        self.enabled = enabled
        self.since = since

    def _folder(self, step):
        return self.folder / f"{re.sub(r'[^A-Za-z0-9._-]+', '-', step)[:80]}-{digest(step)[:8]}"

    def path(self, step, inputs):
        return self._folder(step) / f"{digest(inputs)}.json"

    def find(self, step, inputs):
        """The receipt of an earlier pass with these inputs, or None."""
        receipt = read_json(self.path(step, inputs)) if self.enabled else None
        if not isinstance(receipt, dict) or receipt.get("format") != FORMAT or receipt.get("step") != step:
            return None
        return receipt if receipt.get("inputs") == inputs and receipt["epoch"] >= self.since else None

    def write(self, step, inputs, seconds, log, data, head):
        path = self.path(step, inputs)
        write_json(path, {
            "format": FORMAT, "step": step, "inputs": inputs, "passed": datetime.now(timezone.utc).isoformat(timespec="seconds"),
            "epoch": time.time(), "head": head, "seconds": seconds, "log": log, "data": data,
        })
        for old in self._history(step)[KEPT:]:
            old.unlink(missing_ok=True)
        return path

    def _history(self, step):
        return sorted(self._folder(step).glob("[0-9a-f]*.json"), key=lambda path: path.stat().st_mtime, reverse=True)

    def explain(self, step, inputs):
        """Which inputs differ from the step's last pass."""
        if not self.enabled:
            return "receipts are off"
        last = next(filter(None, map(read_json, self._history(step))), None)
        if last is None or last.get("format") != FORMAT:
            return "no earlier pass"
        changed = [label for label, value in inputs.items() if last["inputs"].get(label) != value]
        return f"changed {', '.join(changed)}" if changed else "its last output was changed, or it is older than the branch base"
