"""Steps that check changed native sources one at a time."""

import functools
from pathlib import Path
import re

from .steps import Step, StepFailed
from .tree import GateError

# GCC and MSVC raise these where the Mac's Clang is silent. They are reported and never fail the step.
REPORTED = ("-Wshadow-all", "-Wunreachable-code-aggressive")
TOLERATED = ("shadow", "shadow-all", "shadow-field", "shadow-field-in-constructor", "shadow-field-in-constructor-modified",
             "shadow-uncaptured-local", "unreachable-code", "unreachable-code-aggressive", "unreachable-code-break",
             "unreachable-code-return", "unreachable-code-loop-increment", "unreachable-code-fallthrough")
SITE = re.compile(r"^(/[^:\n]+:\d+):\d+: warning: (.*)$", re.M)


class Format(Step):
    """The format of the changed native files."""

    kind = "lint"

    def inputs(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.describe(*gate.tools.clang_format(), "--version"))
        files = {path: gate.tree.files[path] for path in self.details["files"]}
        return inputs.files("files", {**files, "native/.clang-format": gate.tree.files["native/.clang-format"]})

    def perform(self, log):
        files = self.details["files"]
        for start in range(0, len(files), 200):
            self.call(log, *self.gate.tools.clang_format(), "--dry-run", "--Werror", "--", *files[start:start + 200])
        return {"files": len(files)}


class SourceStep(Step):
    """A check of one source through its entry in the lint database."""

    kind = "lint"

    @property
    def unit(self):
        source = self.details["source"]
        unit = next((unit for unit in self.gate.build.units if unit.source == source), None)
        if unit is None:
            raise GateError(f"{source} is not in the lint database of {self.gate.preset}")
        return unit

    def source_inputs(self, *tools):
        unit = self.unit
        files = self.gate.build.files_read(unit)
        if files is None:
            raise GateError(f"{unit.source} has no dependency record in {self.gate.preset}")
        return (self.base_inputs(*tools).value("arguments", [self.gate.preset, unit.arguments])
                .files("files", files))


    @property
    def parse(self):
        """The compiler call of the source, without its object."""
        compiler, *options = self.unit.arguments
        kept = []
        words = iter(options)
        for word in words:
            if word == "-o":
                next(words)
            elif word != "-c":
                kept.append(word)
        return compiler, [*kept, "-fsyntax-only"]


class Parse(SourceStep):
    """Parse a source as a shipping build does. The precompiled headers of the dev preset hide a missing include."""

    def inputs(self):
        return self.source_inputs(*self.gate.tools.compiler())

    def perform(self, log):
        compiler, options = self.parse
        self.call(log, compiler, *options, folder=self.unit.directory)
        return {}


class Tidy(SourceStep):
    def inputs(self):
        gate = self.gate
        inputs = self.source_inputs(gate.tools.describe(*gate.tools.clang_tidy(), "--version"))
        return inputs.value("rules", gate.tree.files["native/.clang-tidy"])

    def perform(self, log):
        gate = self.gate
        self.call(log, *gate.tools.clang_tidy(), "-quiet", "-p", gate.build.folder / "lint",
                  f"--config-file={gate.root / 'native/.clang-tidy'}", gate.root / self.details["source"])
        return {}


class SignedEnums(SourceStep):
    """Parse a source against public headers whose enums are signed, as MSVC sees them, to find what narrows there."""

    def inputs(self):
        return self.source_inputs(*self.gate.tools.compiler())

    def perform(self, log):
        compiler, options = self.parse
        code = self.call(log, compiler, f"-I{signed_headers(self.gate.root, self.gate.run)}", *options,
                         "-Wno-switch", *REPORTED, *(f"-Wno-error={name}" for name in TOLERATED),
                         folder=self.unit.directory, check=False)
        text = log.read_text(encoding="utf-8", errors="replace")
        if code != 0:
            errors = [line for line in text.splitlines() if "error:" in line]
            raise StepFailed(errors[0] if errors else f"the compiler exited with {code}")
        root = f"{self.gate.root}/"
        sites = {f"{place.removeprefix(root)}: {message}" for place, message in SITE.findall(text)}
        return {"sites": sorted(site for site in sites if site.partition(":")[0] in self.gate.changed)}


@functools.lru_cache(maxsize=None)
def signed_headers(root, run):
    """Write the public headers with a negative value in every enum and return their include folder."""
    folder = Path(run) / "signed"
    (folder / "khaoz").mkdir(parents=True, exist_ok=True)
    count = 0

    def signed(match):
        nonlocal count
        count += 1
        return f"{match[0]}\n    KHAOZ_FORCE_SIGNED_{count} = -1,"

    for header in sorted((root / "native/include/khaoz").glob("*.h")):
        text = re.sub(r"^enum \w+ \{", signed, header.read_text(encoding="utf-8"), flags=re.M)
        (folder / "khaoz" / header.name).write_text(text, encoding="utf-8")
    return folder
