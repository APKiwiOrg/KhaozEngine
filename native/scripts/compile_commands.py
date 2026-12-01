"""Read CMake compilation databases and tokenize compiler invocations."""

import json
import shlex


def read_compile_commands(contents):
    entries = json.loads(contents)
    if not isinstance(entries, list) or not entries:
        raise ValueError("expected a nonempty compilation database")
    return entries


def compiler_options(entry, rid):
    source = entry["file"]
    if "arguments" in entry:
        arguments = entry["arguments"]
    elif rid == "win-x64":
        # Preserve Windows path separators while joining quoted operands to their options.
        command = shlex.shlex(entry["command"], posix=True)
        command.whitespace_split = True
        command.commenters = ""
        command.quotes = '"'
        command.escape = ""
        arguments = list(command)
    else:
        arguments = shlex.split(entry["command"])

    if not isinstance(arguments, list) or len(arguments) < 2 or not all(isinstance(arg, str) for arg in arguments):
        raise ValueError(f"{source}: missing compiler invocation")
    options = arguments[1:]
    if not options or any(option.startswith("@") for option in options):
        raise ValueError(f"{source}: expected expanded compiler options")
    if "--" in options:
        if rid == "win-x64":
            raise ValueError(f"{source}: unexpected option terminator for MSVC")
        options = options[:options.index("--")]
    return options
