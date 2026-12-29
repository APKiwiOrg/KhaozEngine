"""The clang-cl sub-builds of the Windows library, for the Ninja qualification and the compiler option audits."""

from typing import NamedTuple

FLOOR_AND_FP = frozenset({"/clang:-march=x86-64", "/clang:-fno-fast-math", "/clang:-ffp-contract=off"})


class SubBuild(NamedTuple):
    """A clang-cl project of its own inside the build, and what its one shipped library compiles."""

    directory: str
    target: str
    sources: str
    # The options forwarded to Clang.
    forwarded: frozenset
    # Every option of a compile beside paths and dependency files, or None for vendored code built as CMake sets it up.
    options: frozenset | None = None

    @property
    def archive(self):
        return f"{self.directory}/{self.target}.lib"


WORLDMATH = SubBuild("worldmath-core-math", "khaoz_core_math", "third_party/core-math/**/*.c",
                     FLOOR_AND_FP | {"/clang:-std=gnu11"})
POSE_PASSES = SubBuild(
    "render-pose-passes", "khaoz_pose_passes", "src/render/animation/pose_passes_fma.cpp", FLOOR_AND_FP,
    FLOOR_AND_FP | {"/DWIN32", "/D_WINDOWS", "/DNDEBUG", "/EHsc", "/O2", "/Ob2", "/std:c++20", "/MT", "/Z7",
                    "/W4", "/WX", "/permissive-"})
SUB_BUILDS = {sub_build.directory: sub_build for sub_build in (WORLDMATH, POSE_PASSES)}
