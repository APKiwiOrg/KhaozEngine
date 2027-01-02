#!/usr/bin/env python3
"""Write a checkpoint identity from the effective compiler commands and their input files."""

import argparse
import hashlib
import json
import os
import re
from concurrent.futures import ThreadPoolExecutor
from functools import cache
from pathlib import Path

from checkpoint_commands import DEFINITIONS, HIDDEN_SETTINGS, SYSTEM_SETTINGS, checkpoint_commands
from checkpoint_includes import literal_includes

# A virus scanner can hold each open for 20 ms, and one core reads the text of all files in a second.
READERS = 8
RELATIVE_INCLUDE = re.compile(r'''^(\s*#\s*include\s*")(\.\.?/[^"]*)"''', re.M)


def path_normalizer(root, build):
    # No argument can hold the first character of these names.
    prefixes = sorted(((root.as_posix(), "\0source"), (build.as_posix(), "\0build")),
                      key=lambda entry: -len(entry[0]))
    replacements = []
    for prefix, name in prefixes:
        spelling = re.escape(prefix)
        if os.name == "nt":
            spelling = spelling.replace("/", r"[/\\]")
        else:
            spelling = spelling.replace(r"\ ", r"(?: |\\ )")
        replacements.append((re.compile(spelling + r"""(?=$|[/\\\s"'=:;,])""", re.I if os.name == "nt" else 0), name))

    def normalize(text):
        for pattern, name in replacements:
            text = pattern.sub(name, text)
        return text

    return normalize


def absolute_includes(text, folder):
    """The header that CMake made, with what it names relative to itself by its path, so that both ways count alike."""
    return RELATIVE_INCLUDE.sub(lambda match: f'{match[1]}{Path(os.path.abspath(folder / match[2])).as_posix()}"', text)


def command_inputs(commands, root, build, identity, normalize):
    pch = {path for command in commands if command.pch_header for path in (command.source, command.pch_header)}
    queue = []
    recipes = []
    is_file = cache(Path.is_file)

    @cache
    def look(name, places):
        candidates_to_check = candidates(name, places)
        present = [path for path in candidates_to_check if path == identity or is_file(path)]
        inputs = tuple(path for path in present if path != identity and (path in pch or path.is_relative_to(root) and
                       (root.is_relative_to(build) or not path.is_relative_to(build))))
        outside = next((path for path in present if not path.is_relative_to(root) and not path.is_relative_to(build)), None)
        return inputs, bool(present), outside

    def resolve(name, places, reader):
        inputs, present, outside = look(name, places)
        if outside:
            raise ValueError(f"{reader} includes {outside}, which is outside the checkout and the build, so the checkpoint identity "
                             "cannot follow it. Copy the file into the checkout and include it from there.")
        return inputs, present

    for command in commands:
        if not command.source.is_relative_to(root) and command.source not in pch:
            raise ValueError(f"{command.source}: checkpoint source is outside the source tree")
        if outside := command.outside(root, build):
            raise ValueError(f"The compile command of {command.source} names {outside[0]}, which is outside the checkout and the "
                             "build, so the checkpoint identity cannot follow it. Move it into the checkout or drop the option.")
        for argument in command.arguments:
            if argument.startswith(DEFINITIONS) and normalize(argument) != argument:
                raise ValueError(f"The compile command of {command.source} defines {argument}. The checkpoint identity leaves the path "
                                 "of the checkout out, so give the code a path relative to it.")
        folders, forced = command.paths
        queue.append((command.source, folders))
        if command.pch_header:
            queue.append((command.pch_header, folders))
        for header in forced:
            found, _ = resolve(header, (command.directory, command.source.parent, *folders), command.source)
            queue.extend((path, folders) for path in found)
        recipes.append((normalize(command.source.as_posix()), command.target, normalize(command.output.as_posix()),
                        normalize(command.entry["directory"]), tuple(map(normalize, command.arguments))))

    def read(path):
        data = path.read_bytes()
        hashed = normalize(absolute_includes(data.decode("utf-8"), path.parent)).encode("utf-8") if path in pch else data
        return hashlib.sha256(hashed).hexdigest(), tuple(literal_includes(path, data))

    files = {}
    seen = set()
    with ThreadPoolExecutor(READERS) as readers:
        while queue := [entry for entry in dict.fromkeys(queue) if entry not in seen]:
            seen.update(queue)
            unread = [path for path in dict.fromkeys(path for path, _ in queue) if path not in files]
            files.update(zip(unread, readers.map(read, unread)))
            following = []
            for path, folders in queue:
                for name, quoted in files[path][1]:
                    places = (path.parent, *folders) if quoted else folders
                    found, present = resolve(name, places, path)
                    if not present and quoted:
                        raise ValueError(f'{path} includes "{name}", which no include folder of its commands holds. Add the '
                                         "folder to the target, or write angle brackets for a header of the system.")
                    following.extend((include, folders) for include in found)
            queue = following
    return sorted(recipes), {path: digest for path, (digest, _) in files.items()}


def candidates(name, places):
    path = Path(name)
    if path.is_absolute():
        yield Path(os.path.abspath(path))
    else:
        for place in places:
            yield Path(os.path.abspath(place / path))


def depfile_path(path):
    return path.as_posix().replace("$", "$$").replace("#", r"\#").replace(" ", r"\ ")


def write_identity(root, build, folder, configuration, compiler, *, multi_config):
    if hidden := [name for name in HIDDEN_SETTINGS if os.environ.get(name)]:
        raise ValueError(f"The environment sets {', '.join(hidden)}, which changes what a compiler reads without a trace in its command. "
                         "Unset it and build again, or the checkpoint identity could be the one of another build.")
    normalize = path_normalizer(root, build)
    output = folder / "checkpoint_build.hpp"
    commands = checkpoint_commands(build, configuration, multi_config=multi_config)
    recipes, files = command_inputs(commands, root, build, output, normalize)
    settings = [normalize((folder / name).read_text(encoding="utf-8")) for name in ("checkpoint_settings.txt", "checkpoint_link.txt")]
    settings += [f"{name}={os.environ.get(name, '')}" for name in SYSTEM_SETTINGS]
    digests = sorted((normalize(path.as_posix()), digest) for path, digest in files.items())
    with compiler.open("rb") as binary:
        compiler_digest = hashlib.file_digest(binary, "sha256").hexdigest()
    payload = (configuration, settings, compiler_digest, recipes, digests)
    identity = hashlib.sha256(json.dumps(payload, separators=(",", ":")).encode("utf-8")).hexdigest()
    content = f'#define KHAOZ_CHECKPOINT_BUILD "{identity}"\n'.encode("ascii")
    deps = " \\\n ".join(map(depfile_path, sorted(files)))
    (folder / "checkpoint_build.d").write_bytes(f"{depfile_path(output)}: {deps}\n".encode("utf-8"))
    if not output.exists() or output.read_bytes() != content:
        temporary = output.with_suffix(".tmp")
        temporary.write_bytes(content)
        temporary.replace(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "build", "folder", "compiler"):
        parser.add_argument(name, type=Path)
    parser.add_argument("configuration")
    parser.add_argument("--multi-config", action="store_true")
    args = parser.parse_args()
    try:
        write_identity(args.source, args.build, args.folder, args.configuration, args.compiler,
                       multi_config=args.multi_config)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
