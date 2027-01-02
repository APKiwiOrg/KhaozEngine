"""Share what CMake finds out about Apple's compilers between the configures of this host."""

import re

from .receipts import read_json, write_json
from .tools import cache_folder
from .tree import digest

FORMAT = 1
LANGUAGES = ("C", "CXX", "OBJC", "OBJCXX")
NAMES = frozenset(f"CMake{language}Compiler.cmake" for language in LANGUAGES) | {"CMakeSystem.cmake"}
# What a compiler file says after each of its probes went well.
WORKS = ("COMPILER_WORKS TRUE", "ABI_COMPILED TRUE", "COMPILER_ID_RUN 1")
THREADS = "CMAKE_HAVE_LIBC_PTHREAD"


def _all_yes(name, text):
    language = name.removeprefix("CMake").removesuffix("Compiler.cmake")
    return name == "CMakeSystem.cmake" or all(f"set(CMAKE_{language}_{answer})" in text for answer in WORKS)


class CompilerAnswers:
    """Keeps the files of a detection in which every answer was yes. Any other one is found out anew each time."""

    def __init__(self, toolchain, presets, domains, root):
        # The toolchain names the compiler, the SDK and the version of CMake.
        self.key = digest([FORMAT, toolchain, presets, domains])
        self.record = cache_folder() / "compiler-answers" / f"{self.key}.json"
        self.root = str(root)

    def load(self, folder):
        """Put kept answers where CMake looks for its own, and return the options that make it read them."""
        kept = read_json(self.record)
        if not isinstance(kept, dict) or kept.get("digest") != digest([self.key, kept.get("version"), kept.get("files")]):
            return []
        made = folder / "CMakeFiles" / kept["version"]
        made.mkdir(parents=True, exist_ok=True)
        for name, text in kept["files"].items():
            (made / name).write_text(text, encoding="utf-8")
        return ["-DCMAKE_PLATFORM_INFO_INITIALIZED=1", f"-D{THREADS}=1"]

    def publish(self, folder):
        """Keep the answers of a configure that succeeded, unless one of them was no or names the checkout."""
        cache = (folder / "CMakeCache.txt").read_text(encoding="utf-8")
        if not re.search(rf"^{THREADS}:INTERNAL=1$", cache, re.M):
            return
        for made in {path.parent for path in (folder / "CMakeFiles").glob("*/CMakeCXXCompiler.cmake")}:
            files = {path.name: path.read_text(encoding="utf-8") for path in made.iterdir() if path.name in NAMES}
            if "CMakeSystem.cmake" in files and all(_all_yes(name, text) and self.root not in text for name, text in files.items()):
                write_json(self.record, {"version": made.name, "files": files, "digest": digest([self.key, made.name, files])})
