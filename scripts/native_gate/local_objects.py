"""Whether the gate's build shares objects with other worktrees, and how many of them it took over."""

import json
import re
import shutil

HOOK = "scripts/native_gate/local_object_cache.cmake"
STATE = re.compile(r"^KHAOZ_OBJECT_CACHE_STATE:INTERNAL=(.*)$", re.M)
# Why a build folder shares nothing. local_object_cache.cmake sets all but the first two.
REASONS = {
    "no-ccache": "ccache is not installed",
    "dev-preset": "the dev preset has precompiled headers",
    "precompiled-headers": "the build has precompiled headers",
    "not-apple-clang": "it works with Apple Clang only",
    "other-launcher": "another compiler launcher is set",
    "build-folder": "the build folder is not below native/out/build",
    "not-configured": "this folder was not configured for it",
}


def describe(report):
    """One line for the summary of a run."""
    if report["cache"] == "on":
        return f"{report['taken over']} of {report['of']} objects taken over from the object cache"
    return f"no object cache, {REASONS[report['cache']]}"


class LocalObjects:
    def __init__(self, gate):
        self.gate = gate
        self.local = gate.is_mac and not gate.ci
        # The precompiled headers of the dev preset hold paths of their worktree, so its objects stay its own.
        self.ccache = shutil.which("ccache") if self.local and not gate.preset.endswith("-dev") else None

    def configure_options(self):
        return [f"-DCMAKE_PROJECT_khaoz_native_INCLUDE={self.gate.root / HOOK}"] if self.ccache else []

    def configure_inputs(self):
        """What a configured folder depends on. Nothing without ccache, so such a folder stays as it is."""
        return [self.ccache] if self.ccache else []

    def report(self, folder):
        """What the receipt keeps of this build, or None where no local cache is meant to work."""
        if not self.local:
            return None
        if self.gate.preset.endswith("-dev"):
            return {"cache": "dev-preset"}
        if not self.ccache:
            return {"cache": "no-ccache"}
        state = STATE.search((folder / "CMakeCache.txt").read_text(encoding="utf-8"))
        if not state or state[1] != "on":
            return {"cache": state[1] if state else "not-configured"}
        entries = json.loads((folder / "compile_commands.json").read_text(encoding="utf-8"))
        taken = sum(self._taken_over(folder / f"{entry['output']}.ccache-log") for entry in entries)
        return {"cache": "on", "taken over": taken, "of": len(entries)}

    @staticmethod
    def _taken_over(log):
        try:
            return "preprocessed_cache_hit" in log.read_text(encoding="utf-8", errors="replace").splitlines()
        except FileNotFoundError:
            return False
