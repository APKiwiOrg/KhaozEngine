"""Receipts of passed steps, each named by a hash of everything the step read."""

from datetime import datetime, timezone
import json
import os
import re
import time

from .tree import digest

FORMAT = 1
KEPT = 12


class Inputs:
    """The labelled values and files that decide what a step does."""

    def __init__(self):
        self.values = {}
        self.sets = {}

    def value(self, label, value):
        self.values[label] = value
        return self

    def files(self, label, files):
        self.sets[label] = dict(files)
        return self

    def summary(self):
        return {**self.values, **{label: {"files": len(files), "set": digest(files)} for label, files in self.sets.items()}}

    @property
    def key(self):
        return digest(self.summary())


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(f".{path.name}.{os.getpid()}")
    temporary.write_text(json.dumps(value, indent=1, sort_keys=True) + "\n", encoding="utf-8")
    os.replace(temporary, path)


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


class Receipts:
    """The receipts of one worktree. Disabled ones are neither read nor written."""

    def __init__(self, folder, tree, enabled=True, base=None):
        self.folder = folder
        self.tree = tree
        self.enabled = enabled
        self.base = base
        self._base_time = tree.commit_time(base) if base else None

    def _folder(self, step):
        name = re.sub(r"[^A-Za-z0-9._-]+", "-", step)
        return self.folder / "receipts" / (name if name == step else f"{name[:80]}-{digest(step)[:8]}")

    def path(self, step, key):
        return self._folder(step) / f"{key}.json"

    def find(self, step, inputs):
        """The receipt of an earlier pass with these inputs, or None."""
        if not self.enabled:
            return None
        key = inputs.key
        receipt = read_json(self.path(step, key))
        if not isinstance(receipt, dict) or receipt.get("format") != FORMAT:
            return None
        if receipt.get("step") != step or receipt.get("key") != key or digest(receipt.get("inputs")) != key:
            return None
        if self.base and not self._since_base(receipt):
            return None
        return receipt

    def _since_base(self, receipt):
        return (receipt["epoch"] >= self._base_time
                and self.tree.contains(self.base, receipt["head"]))

    def write(self, step, inputs, seconds, log, data):
        if not self.enabled:
            return None
        for files in inputs.sets.values():
            path = self.folder / "sets" / f"{digest(files)}.json"
            if not path.exists():
                write_json(path, files)
        path = self.path(step, inputs.key)
        write_json(path, {
            "format": FORMAT, "step": step, "key": inputs.key, "inputs": inputs.summary(),
            "passed": datetime.now(timezone.utc).isoformat(timespec="seconds"), "epoch": time.time(),
            "head": self.tree.commit("HEAD"), "seconds": round(seconds, 1), "log": str(log), "data": data,
        })
        for old in self._history(step)[KEPT:]:
            old.unlink(missing_ok=True)
        return path

    def _history(self, step):
        folder = self._folder(step)
        if not folder.is_dir():
            return []
        return sorted(folder.glob("[0-9a-f]*.json"), key=lambda path: path.stat().st_mtime, reverse=True)

    def explain(self, step, inputs):
        """What differs from the step's last pass, for the log."""
        if not self.enabled:
            return "receipts are off"
        history = self._history(step)
        last = read_json(history[0]) if history else None
        if not last:
            return "no earlier pass"
        reasons = []
        summary = inputs.summary()
        for label in sorted(summary.keys() | last["inputs"].keys()):
            now, then = summary.get(label), last["inputs"].get(label)
            if now == then:
                continue
            reason = label
            if label in inputs.sets and isinstance(then, dict):
                files = read_json(self.folder / "sets" / f"{then['set']}.json") or {}
                current = inputs.sets[label]
                names = sorted(path for path in files.keys() | current.keys() if files.get(path) != current.get(path))
                more = f" and {len(names) - 3} more" if len(names) > 3 else ""
                reason = f"{label}: {', '.join(names[:3])}{more}"
            reasons.append(reason)
        if reasons:
            return "changed " + "; ".join(reasons)
        return "its receipt is older than the branch base" if self.base else "its receipt is damaged"
