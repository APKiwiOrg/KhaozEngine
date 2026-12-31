"""Tell whether the files of a native compile held still, and which ones to doubt after one that did not end well."""

from contextlib import contextmanager
from time import time_ns

from .receipts import read_json, stamp, write_json
from .steps import StepFailed, Unfinished


class CompileSources:
    """The last compile in a build folder: its run, its start, and Ninja's log before it and at its end."""

    def __init__(self, gate, paths=()):
        self.gate = gate
        self.paths = paths
        self.record = gate.state / f"compiling-{gate.preset}.json"
        self.last = read_json(self.record) or {}

    @property
    def started(self):
        """The start of this run's compile, or None when it has none."""
        return self.last["started"] if self.last.get("run") == self.gate.run.name else None

    def doubtful(self):
        """The files that changed since a compile that was refused or cut off, or that somebody else followed with another."""
        if not self.last or self.last["end"] and self.last["end"] == self._log():
            return set()
        return set(self._changed())

    def begin(self):
        self.last = {"run": self.gate.run.name, "started": time_ns(), "before": self._log(), "end": None}
        write_json(self.record, self.last)

    def check(self):
        if path := next(self._changed(), None):
            raise StepFailed(f"{path} changed during the native compile. Commit or restore the native changes and run it again.")

    @contextmanager
    def held(self):
        """Refuse a compile whose files changed. One that was cut off or refused keeps its record without an end."""
        try:
            yield
        except Unfinished:
            self.check()
            raise
        except StepFailed:
            self._finish()
            raise
        self._finish()

    def _finish(self):
        self.check()
        end = self._log()
        if end != self.last["before"] and (strange := self.gate.build_folder.strangers(self.last["started"])):
            raise StepFailed(f"The native compile read {min(strange)}, which Git does not know. Run it again without that file.")
        self.last["end"] = end
        write_json(self.record, self.last)

    def _changed(self):
        for path in self.paths:
            try:
                changed = (self.gate.root / path).lstat().st_ctime_ns
            except OSError:
                changed = None
            if changed is None or changed > self.last["started"]:
                yield path

    def _log(self):
        return stamp(self.gate.build_folder.folder / ".ninja_log")
