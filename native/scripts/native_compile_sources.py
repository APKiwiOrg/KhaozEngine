"""Identify source paths owned by SDL's generated compile targets."""


def is_sdl_target_output(build, directory, entry):
    sdl_build = build / "src" / "platform" / "sdl"
    output = entry.get("output")
    return bool(output) and (directory / output).resolve().is_relative_to(sdl_build / "CMakeFiles" / "SDL3-static.dir")


def is_sdl_generated_source(build, directory, source, entry):
    return source.is_relative_to(build / "src" / "platform" / "sdl") and is_sdl_target_output(build, directory, entry)
