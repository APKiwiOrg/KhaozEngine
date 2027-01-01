"""Read declarations from C# test sources without a build."""

import re
import subprocess
from dataclasses import dataclass

STRING = r'"(?:\\.|[^"\\\n])*"'
HOLE = r'\{(?:[^{}"]|' + STRING + r")*\}"
OPAQUE = re.compile(r"//[^\n]*|/\*.*?\*/|^[ \t]*\#[^\n]*" + r"""|\$*(?P<raw>"{3,}).*?(?P=raw)"""
                    + r'|(?:\$@|@\$)"(?:""|\{\{|' + HOLE + r'|[^"{])*"|(?:\$@|@\$|@)"(?:[^"]|"")*"'
                    + r'|\$"(?:\\.|\{\{|' + HOLE + r'|[^"\\\n{])*"|\$?' + STRING + r"|'(?:\\.|[^'\\\n])+'", re.DOTALL | re.MULTILINE)
CONDITIONAL = re.compile(r"^[ \t]*\#[ \t]*(?:if|elif|else|endif)\b", re.MULTILINE)
REGION = re.compile(r"[ \t]*\#[ \t]*(if|endif)\b")
MODIFIERS = r"\s*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|unsafe|file|readonly|ref|new)\s+)*"
TYPE = re.compile(MODIFIERS + r"(?:class|struct|interface|record(?:\s+(?:class|struct))?)\s+(\w+)\s*(?:<([^<>]*)>)?")
NAMESPACE = re.compile(r"\s*namespace\s+([\w.]+)")
METHOD = re.compile(r"(\w+)\s*(?:<[^<>()]*>)?\s*\(")
ATTRIBUTE = re.compile(r"\s*(?:\w+\s*:(?!:)\s*)?(?:\w+\s*(?:\.|::)\s*)*(\w+)\s*(?:<[^()]*>)?\s*(\()?")


def tracked(root, *paths, accept=lambda _: True, working=False):
    """Read Git blobs in bulk and optionally take the working copy of a changed file."""
    git = ["git", "-C", str(root)]
    def names(*args):
        return subprocess.check_output([*git, "ls-files", "-z", *args, "--", *paths]).decode("utf-8").split("\0")

    # A search for untracked files opens every folder, which takes a minute where a virus scanner looks at each of them.
    changes = {path for path in names("-m", "-d") if path and accept(path)} if working else set()
    blobs = []
    for entry in filter(None, names("-s")):
        details, path = entry.split("\t", 1)
        if not accept(path) or path in changes:
            continue
        mode, blob, stage = details.split()
        if stage != "0":
            raise ValueError(f"{path} has an unresolved merge")
        if mode in ("100644", "100755"):
            blobs.append((path, blob))
    data = subprocess.run([*git, "cat-file", "--batch"], input="".join(f"{blob}\n" for _, blob in blobs).encode(),
                          stdout=subprocess.PIPE, check=True).stdout
    offset = 0
    for path, _ in blobs:
        start = data.index(b"\n", offset) + 1
        size = int(data[offset:start].split()[2])
        offset = start + size + 1
        yield path, data[start:start + size].decode("utf-8-sig", errors="replace")
    for path in sorted(changes):
        source = root / path
        if not source.is_symlink() and source.is_file():
            yield path, source.read_text(encoding="utf-8-sig")


def mask(text):
    """Blank comments and literal contents while keeping source offsets."""
    return OPAQUE.sub(hide, text)


def conditional_spans(text):
    """The spans from each outer #if to its #endif. A name declared there may not reach the Release build."""
    if not CONDITIONAL.search(text):
        return []
    spans, depth, start = [], 0, 0
    for match in OPAQUE.finditer(text):
        if not (region := REGION.match(match.group())):
            continue
        if region[1] == "if":
            start = match.start() if depth == 0 else start
            depth += 1
        else:
            depth -= 1
            if depth == 0:
                spans.append((start, match.end()))
    if depth:
        raise ValueError("an #if has no #endif")
    return spans


def hide(match):
    """Comments leave nothing, strings leave their quotes. The length stays, so a position fits the source as well."""
    text = match.group()
    if text[0] in "/#" or text.lstrip()[0] == "#":
        return re.sub(r"[^\n]", " ", text)
    return '"' + "_" * (len(text) - 2) + '"'


def closing(code, start):
    """The position after the bracket that closes the one at start."""
    depth = 0
    for match in re.compile(r"[(\[{}\])]").finditer(code, start):
        depth += 1 if match.group() in "([{" else -1
        if depth == 0:
            return match.end()
    raise ValueError("a bracket has no partner")


def split(code, start, end, *, type_arguments=False):
    """The spans between the commas of one list."""
    first, position, angles = start, start, 0
    while position < end:
        if code[position] in "([{":
            position = closing(code, position)
        elif type_arguments and code[position] == "<":
            angles += 1
            position += 1
        elif type_arguments and code[position] == ">" and angles:
            angles -= 1
            position += 1
        elif code[position] == "," and not angles:
            yield first, position
            position = first = position + 1
        else:
            position += 1
    if code[first:end].strip():
        yield first, end


def attributes(code, start, end):
    """The attributes of one [...] as (name, spans of the arguments)."""
    for first, last in split(code, start + 1, end - 1):
        match = ATTRIBUTE.match(code, first, last)
        if match:
            spans = list(split(code, match.end(), closing(code, match.end() - 1) - 1)) if match.group(2) else []
            yield match.group(1).removesuffix("Attribute"), spans


@dataclass
class Declaration:
    kind: str
    name: str
    attributes: list
    parameters: tuple
    position: int
    begin: int
    bases: tuple = ()
    abstract: bool = False
    conditional: bool = False


def base_types(header, start):
    if header[start:start + 1] == "(":
        start = closing(header, start)
    inheritance = header[start:].strip()
    if not inheritance.startswith(":"):
        return ()
    listed = re.split(r"\bwhere\b", inheritance[1:], maxsplit=1)[0]
    bases = []
    for first, last in split(listed, 0, len(listed), type_arguments=True):
        name = re.match(r"\s*(?:global::)?([\w.]+)\s*(<)?", listed[first:last])
        if name:
            base = name[1]
            if name[2]:
                arguments = listed[first + name.end():listed.rindex(">", first, last)]
                base += f"`{sum(1 for _ in split(arguments, 0, len(arguments), type_arguments=True))}"
            bases.append(base)
    return tuple(bases)


def parameters_of(code, opening):
    names = []
    for first, last in split(code, opening + 1, closing(code, opening) - 1, type_arguments=True):
        while code[first:last].lstrip().startswith("["):
            first = closing(code, code.index("[", first, last))
        parameter = code[first:last].partition("=")[0].rstrip()
        if not (name := re.search(r"\b\w+$", parameter)):
            raise ValueError("a method parameter has no readable name")
        names.append(name[0])
    return tuple(names)


def declarations(code, is_test_attribute):
    """Yield types and attributed test methods using reflection names."""
    namespace, owners, scopes, pending, start, begin, position = "", [], [], [], 0, 0, 0
    find = re.compile(r"[{};\[]").search
    while match := find(code, position):
        position, token, header = match.end(), match.group(), code[start:match.start()]
        if token == "[":
            end = closing(code, match.start())
            if not header.strip():
                begin = begin if pending else match.start()
                pending += attributes(code, match.start(), end)
                start = end
            position = end
            continue
        begin = begin if pending else match.start()
        if token == "}":
            if not scopes:
                raise ValueError("a bracket has no partner")
            namespace, depth = scopes.pop()
            del owners[depth:]
        elif not owners and (declared := NAMESPACE.match(header)):
            if token == "{":
                scopes.append((namespace, len(owners)))
            namespace = ".".join(filter(None, (namespace, declared[1])))
        elif declared := TYPE.match(header):
            name = declared[1] + (f"`{declared[2].count(',') + 1}" if declared[2] else "")
            full_name = ".".join(filter(None, (namespace, "+".join([*owners, name]))))
            yield Declaration("type", full_name, pending, (), match.start(), begin, base_types(header, declared.end()),
                              bool(re.search(r"\babstract\b", header[:declared.start(1)])))
            if token == "{":
                scopes.append((namespace, len(owners)))
                owners.append(name)
        else:
            if owners and any(is_test_attribute(attribute) for attribute, _ in pending):
                owner = ".".join(filter(None, (namespace, "+".join(owners))))
                signature = header.partition("=>")[0]
                declared = METHOD.search(signature)
                if declared and "=" not in signature[:declared.start()]:
                    opening = start + declared.end() - 1
                    yield Declaration("test", f"{owner}.{declared[1]}", pending, parameters_of(code, opening), match.start(), begin)
                else:
                    yield Declaration("unread", " ".join(header.split()), pending, (), match.start(), begin)
            if token == "{":
                position = closing(code, match.start())
        pending, start = [], position
    if scopes:
        raise ValueError("a bracket has no partner")
