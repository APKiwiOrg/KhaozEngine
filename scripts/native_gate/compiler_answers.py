"""Share what CMake finds out about Apple's compilers between the configures of this host."""

import contextlib
import re
import shutil

from .receipts import read_json, write_json
from .tools import cache_folder
from .tree import digest

FORMAT = 2
LANGUAGES = ("C", "CXX", "OBJC", "OBJCXX")
NAMES = frozenset(f"CMake{language}Compiler.cmake" for language in LANGUAGES) | {"CMakeSystem.cmake"}
# What a compiler file says after each of its probes went well.
WORKS = ("COMPILER_WORKS TRUE", "ABI_COMPILED TRUE", "COMPILER_ID_RUN 1")
THREADS = "CMAKE_HAVE_LIBC_PTHREAD"
# A detection leaves these in CMake's cache, where the checks of a build read them and SDL's answers take their key from.
FOUND = re.compile(r"CMAKE_(?:[A-Z]+_COMPILER(?:_AR|_RANLIB)?|ADDR2LINE|AR|DLLTOOL|EXECUTABLE_FORMAT|HAVE_LIBC_PTHREAD|INSTALL_NAME_TOOL"
                   r"|LINKER|NM|OBJCOPY|OBJDUMP|RANLIB|READELF|STRIP|TAPI|UNAME)")
ENTRY = re.compile(r"^((?://.*\n)+)([^:\n]+):([A-Z]+)=(.*)$", re.M)
SEED = "khaoz-compiler-answers.cmake"
MISSING = "-NOTFOUND"


def _all_yes(name, text):
    language = name.removeprefix("CMake").removesuffix("Compiler.cmake")
    return name == "CMakeSystem.cmake" or all(f"set(CMAKE_{language}_{answer})" in text for answer in WORKS)


def _entries(cache):
    """What the detection put into the cache: name, type, value and help, and whether it is an advanced one."""
    rows = {name: [kind, value, help.replace("//", "").replace("\n", "")] for help, name, kind, value in ENTRY.findall(cache)}
    return [[name, *row, f"{name}-ADVANCED" in rows] for name, row in rows.items() if FOUND.fullmatch(name)]


def _seed(entries):
    """The script that puts them there before the project starts."""
    lines = []
    for name, kind, value, help, advanced in entries:
        lines.append(f"set({name} [==[{value}]==] CACHE {kind} [==[{help}]==])\n")
        if advanced:
            lines.append(f"mark_as_advanced({name})\n")
    return "".join(lines)


def _turned_up(entries):
    """Whether a tool that was missing is there by now."""
    tools = [name.removeprefix("CMAKE_").lower() for name, _, value, *_ in entries if value.endswith(MISSING)]
    return any(shutil.which(name) for tool in tools for name in (tool, f"llvm-{tool}"))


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
        if not isinstance(kept, dict) or kept.get("digest") != digest([self.key, *(kept.get(part) for part in ("version", "files", "entries"))]):
            return []
        if _turned_up(kept["entries"]):
            return []
        made = folder / "CMakeFiles" / kept["version"]
        made.mkdir(parents=True, exist_ok=True)
        for name, text in kept["files"].items():
            (made / name).write_text(text, encoding="utf-8")
        (folder / SEED).write_text(_seed(kept["entries"]), encoding="utf-8")
        return ["-C", str(folder / SEED), "-DCMAKE_PLATFORM_INFO_INITIALIZED=1"]

    def publish(self, folder):
        """Keep the answers of a configure that succeeded, unless one of them was no or names the checkout."""
        # The build is done without them, so a cache folder that takes no file is no reason to fail.
        with contextlib.suppress(OSError):
            self._publish(folder)

    def _publish(self, folder):
        cache = (folder / "CMakeCache.txt").read_text(encoding="utf-8")
        if not re.search(rf"^{THREADS}:INTERNAL=1$", cache, re.M):
            return
        entries = _entries(cache)
        for made in {path.parent for path in (folder / "CMakeFiles").glob("*/CMakeCXXCompiler.cmake")}:
            files = {path.name: path.read_text(encoding="utf-8") for path in made.iterdir() if path.name in NAMES}
            if ("CMakeSystem.cmake" in files and all(_all_yes(name, text) for name, text in files.items())
                    and self.root not in "".join((*files.values(), _seed(entries)))):
                write_json(self.record, {"version": made.name, "files": files, "entries": entries,
                                         "digest": digest([self.key, made.name, files, entries])})
