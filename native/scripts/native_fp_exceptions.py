"""Documented source-local FP options shared by the native audits."""

from pathlib import Path


NATIVE = Path(__file__).resolve().parents[1]
MATRIX_INVERSE_SOURCE = NATIVE / "src/common/matrix_inverse.cpp"
MATRIX_INVERSE_DOMAINS = {"render", "worlddata"}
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
