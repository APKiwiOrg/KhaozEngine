"""Documented source-local FP options shared by the native audits."""

from pathlib import Path


NATIVE = Path(__file__).resolve().parents[1]
SHARED_RENDER_WORLDDATA_DOMAINS = {"render", "worlddata"}
SHARED_RENDER_WORLDDATA_BOUNDARIES = {
    NATIVE / "src/common/matrix_inverse.cpp",
    NATIVE / "src/worlddata/json/json_reader.cpp",
}
SOURCE_FP_OPTIONS = {
    ("khaoz_native_objects.dir", "src/image/jpeg_thumbnail.cpp"): {
        "msvc": ("/fp:strict",),
        "unix": ("-ffp-contract=off",),
    },
}


def documented_fp_options(target, source, *, msvc):
    if not source.is_relative_to(NATIVE):
        return ()
    by_driver = SOURCE_FP_OPTIONS.get((target, source.relative_to(NATIVE).as_posix()), {})
    return by_driver.get("msvc" if msvc else "unix", ())
