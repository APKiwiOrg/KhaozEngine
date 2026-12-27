"""One run of the gate works in a worktree at a time, until the last process of its parts has ended."""

import contextlib
import fcntl

from .tree import GateError


@contextlib.contextmanager
def _hold(path, kind):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "a+", encoding="utf-8") as file:
        try:
            fcntl.flock(file, kind | fcntl.LOCK_NB)
        except BlockingIOError:
            raise GateError("Another run of the gate works in this worktree. Wait for it to end") from None
        yield file


@contextlib.contextmanager
def run_lock(state, run):
    """Keep other runs out. Parts and the processes they started may outlive a run that was killed."""
    current = state / "run"
    with _hold(state / "run.lock", fcntl.LOCK_EX):
        with _hold(state / "parts.lock", fcntl.LOCK_EX):
            current.write_text(run, encoding="utf-8")
        yield
        current.write_text("", encoding="utf-8")


@contextlib.contextmanager
def part_lock(state, run):
    """Share the worktree with the other parts of the same run. A part that starts after its run ended is refused."""
    with _hold(state / "parts.lock", fcntl.LOCK_SH) as file:
        if (state / "run").read_text(encoding="utf-8") != run:
            raise GateError(f"The run {run} has ended, so its parts do not start any more")
        yield file
