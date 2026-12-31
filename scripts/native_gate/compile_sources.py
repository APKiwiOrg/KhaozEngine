"""Tell whether the files of a native compile held still, and which ones to doubt after one that did not end well."""

from contextlib import contextmanager
from time import time_ns

from .receipts import read_json, stamp, write_json
from .sources import sources_record
from .steps import StepFailed, Unfinished

LOG = ".ninja_log"
CONFIGURE = ("build.ninja", "CMakeCache.txt")


class CompileSources:
    """The last compile in a build folder: its run, its start, Ninja's log before it, and the state at its end.

    Objects count as unproven from the start of the first compile after the last one that ended well.
    """

    def __init__(self, gate, paths=()):
        self.gate = gate
        self.paths = paths
        self.record = gate.state / f"compiling-{gate.preset}.json"
        self.last = read_json(self.record) or self._older()

    @property
    def started(self):
        """The start of this run's compile, or None when it has none."""
        return self.last["started"] if self.last.get("run") == self.gate.run.name else None

    def configure_stands(self):
        """Whether the last compile came to a good end and nobody configured since."""
        return self._as_left(*CONFIGURE)

    def doubtful(self):
        """The files that changed since the start of a compile that did not end well, or that somebody followed by hand."""
        return set(self._changed()) if self.last and not self._as_left(LOG, *CONFIGURE) else set()

    def begin(self):
        now = time_ns()
        proven = not self.last or self._as_left(LOG)
        self.last = {"run": self.gate.run.name, "started": now, "before": self._state()[LOG], "end": None,
                     "unproven": now if proven else self.last.get("unproven", self.last["started"])}
        write_json(self.record, self.last)

    def resume(self):
        """Go on with a compile that gave its slot back, unless something changed in the meantime."""
        self.check()
        if self.last.get("paused") != self._state():
            raise StepFailed("Something else configured or built in the native build folder during the compile. Run it again.")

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
            self._note("paused")
            raise
        except StepFailed:
            self._finish()
            raise
        self._finish()

    def _finish(self):
        self.check()
        started, unproven = self.last["started"], self.last["unproven"]
        compiled = self._state()[LOG] != self.last["before"] or unproven < started
        if compiled and (strange := self.gate.build_folder.strangers(unproven, started)):
            raise StepFailed(f"The native compile read {min(strange)}, which Git does not know. Run it again without that file.")
        self._note("end")

    def _note(self, moment):
        self.last[moment] = self._state()
        write_json(self.record, self.last)

    def _changed(self):
        for path in self.paths:
            try:
                changed = (self.gate.root / path).lstat().st_ctime_ns
            except OSError:
                changed = None
            if changed is None or changed > self.last["started"]:
                yield path

    def _state(self):
        return {name: stamp(self.gate.build_folder.folder / name) for name in (LOG, *CONFIGURE)}

    def _as_left(self, *names):
        end, now = self.last.get("end"), self._state()
        return bool(end) and all(end[name] == now[name] for name in names)

    def _older(self):
        """A gate without this record wrote the one of the sources just before it configured."""
        sources = stamp(sources_record(self.gate, self.gate.preset))
        return {"started": sources[1], "end": None} if sources else {}
