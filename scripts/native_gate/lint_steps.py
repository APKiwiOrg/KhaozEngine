"""Steps that check native sources one at a time."""

from .steps import Step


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
        return [gate.build.files_read(source), gate.build.units[source].arguments, gate.tree.files["native/.clang-tidy"]]

    def tools(self):
        return [self.gate.tools.describe(*self.gate.tools.clang_tidy(), "--version"), *self.gate.tools.compiler()]

    def outside(self):
        return self.gate.preset

    def perform(self, log):
        gate = self.gate
        self.call(log, *gate.tools.clang_tidy(), "-quiet", "-p", gate.build.folder / "lint",
                  f"--config-file={gate.root / 'native/.clang-tidy'}", gate.root / self.details["source"])
        return {}
