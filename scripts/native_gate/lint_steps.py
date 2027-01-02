"""Steps that check native sources one at a time."""

import re

from .steps import Step, python
from .tree import is_compiled

TIDY = "native/scripts/tidy-source.py"
# What TIDY makes the precompiled header of a local lint with.
LINT_HEADER = ("native/scripts/lint_header.py", "native/cmake/precompiled/standard.hpp")
# Words in the path or the text of a source that only a Mac compiles, or compiles in part.
MAC_PATH, MAC_TEXT = re.compile(r"\.mm?$|metal|cocoa"), re.compile(r"\b(?:__APPLE__|__emutls_\w+|metal_stdlib)\b")


def mac_sources(gate):
    """The files of the native tree that hosted lint, which runs on Linux, does not see whole."""
    paths = [path for path in gate.tree.files if path.startswith("native/") and is_compiled(path) and "/third_party/" not in path]
    return {path for path, text in gate.tree.texts(paths).items()
            if path.endswith("_macos.cpp") or MAC_PATH.search(path) or MAC_TEXT.search(text)}


class Format(Step):
    """The format of native files."""

    kind = "lint"
    area = "native"

    def files(self):
        files = self.gate.tree.files
        return {path: files[path] for path in [*self.details["files"], "native/.clang-format"]}

    def tools(self):
        return [self.gate.tools.describe(*self.gate.tools.clang_format(), "--version")]

    def perform(self, log):
        files = self.details["files"]
        for start in range(0, len(files), 200):
            self.call(log, *self.gate.tools.clang_format(), "--dry-run", "--Werror", "--", *files[start:start + 200])
        return {}


class Tidy(Step):
    """One source through its entry in the lint database."""

    kind = "lint"
    area = "native"

    def files(self):
        gate, source = self.gate, self.details["source"]
        return [gate.build.files_read(source), gate.build.units[source].arguments,
                *(gate.tree.files.get(path) for path in ("native/.clang-tidy", TIDY, *LINT_HEADER))]

    def tools(self):
        return [self.gate.tools.describe(*self.gate.tools.clang_tidy(), "--version"), *self.gate.tools.compiler()]

    def outside(self):
        return self.gate.preset

    def perform(self, log):
        gate = self.gate
        # Nobody else lints what only a Mac compiles, so a final run takes no header that could hide something.
        header = ["--without-header"] if gate.options.final else []
        self.call(log, *python(TIDY), *header, "-p", gate.build.folder / "lint", gate.root / self.details["source"],
                  environment={"CLANG_TIDY": gate.tools.clang_tidy()[0]})
        return {}
