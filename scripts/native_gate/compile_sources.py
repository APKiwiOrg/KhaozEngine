"""Detect source changes across the slices of a native compile."""

from time import time_ns

from .receipts import read_json, write_json
from .steps import StepFailed


class CompileSources:
    def __init__(self, gate):
        self.root = gate.root
        self.build = gate.build_folder.folder
        self.record = gate.run / "native-compile-start.json"
        self.started = read_json(self.record)

    def reset(self):
        self.record.unlink(missing_ok=True)
        self.started = None

    def begin(self):
        if self.started is None:
            self.started = time_ns()
            write_json(self.record, self.started)

    def check(self, paths):
        if self.started is None:
            return
        for path in paths:
            try:
                ctime = (self.root / path).lstat().st_ctime_ns
            except OSError:
                ctime = None
            self.check_ctime(path, ctime)

    def check_ctime(self, path, ctime):
        if self.started is not None and (ctime is None or ctime > self.started):
            (self.build / ".ninja_log").unlink(missing_ok=True)
            (self.build / "CMakeCache.txt").unlink(missing_ok=True)
            raise StepFailed(f"{path} changed during the native compile. Commit or restore the native changes and run it again.")
