"""Find xUnit methods and their result names in the repository's test projects."""

import json
import re
from collections import defaultdict
from dataclasses import dataclass, replace

from csharp_test_source import closing, conditional_spans, declarations, mask, split

IDENTIFIER = r"[^\W\d]\w*"
METHOD_NAME = re.compile(rf"{IDENTIFIER}(?:`\d+)?(?:[.+]{IDENTIFIER}(?:`\d+)?)+")
ARGUMENT = re.compile(rf"\s*({IDENTIFIER}):\s+\S")
XUNIT = {"Fact": "Fact", "Theory": "Theory"}


@dataclass(frozen=True)
class Method:
    kind: str
    parameters: tuple
    display: str | None
    conditional: bool = False


class TestIndex:
    def __init__(self, sources):
        code = [(project, path, text, *entries(path, text)) for project, path, text in sources]
        types, methods, names = {}, defaultdict(list), defaultdict(set)
        for project, _, _, _, declared in code:
            for declaration in declared:
                if declaration.kind != "type":
                    continue
                key = (project, declaration.name)
                if previous := types.get(key):
                    declaration = replace(declaration, bases=previous.bases + declaration.bases,
                                          abstract=declaration.abstract or previous.abstract,
                                          conditional=declaration.conditional and previous.conditional)
                types[key] = declaration
                names[short_name(declaration.name)].add(key)

        attributes = test_attributes(types.values())
        for project, path, text, masked, declared in code:
            for declaration in declared:
                if declaration.kind != "test":
                    continue
                owner, _, member = declaration.name.rpartition(".")
                for attribute, spans in declaration.attributes:
                    if attribute in attributes:
                        methods[project, owner].append((member, Method(
                            attributes[attribute], declaration.parameters, display_name(text, masked, spans), declaration.conditional)))

        self.methods = defaultdict(list)
        self.results = defaultdict(list)
        for (project, owner), declaration in types.items():
            if project is None or declaration.abstract:
                continue
            for member, method in inherited_methods((project, owner), types, names, methods):
                full_name = f"{owner}.{member}"
                method = replace(method, conditional=method.conditional or declaration.conditional)
                self.methods[full_name].append((project, method))
                self.results[method.display if method.display is not None else full_name].append((project, method))

    def problem(self, name, project=None, mode="result"):
        if mode in ("fragment", "selector"):
            if any((name in method if mode == "fragment" else f".{name.rstrip('.')}." in f".{method}.")
                   and not all(found.conditional for found in candidates(self.methods, method, project)) for method in self.methods):
                return None
            return "no test method or class matches this selector"

        lookup = self.results if mode == "result" else self.methods
        base, arguments = name, None
        matches = candidates(lookup, base, project)
        if mode == "result" and not matches:
            for delimiter in reversed(list(re.finditer(r"\(", name))):
                base, suffix = name[:delimiter.start()], name[delimiter.start():]
                if matches := candidates(lookup, base, project):
                    arguments = argument_names(suffix)
                    break
            else:
                if "(" in name:
                    base, suffix = name.split("(", 1)
                    argument_names("(" + suffix)

        if not matches:
            if not METHOD_NAME.fullmatch(base):
                raise ValueError("unreadable xUnit name or no matching DisplayName")
            if mode == "result" and (declared := candidates(self.methods, base, project)):
                return "xUnit writes " + describe(declared, base)
            owner, _, _ = base.rpartition(".")
            alternatives = sorted(method for method in self.methods if method.startswith(owner + ".")
                                  and "+" not in method[len(owner):] and candidates(self.methods, method, project))
            if alternatives:
                return "source methods include " + ", ".join(each.rpartition(".")[2] for each in alternatives[:8])
            return "no matching xUnit class or method in " + (project or "the test projects")

        matches = [method for method in matches if not method.conditional]
        if not matches:
            return "declared behind #if, so a Release build may not have it"
        if mode == "method" or any(
            (method.kind == "Fact" and arguments is None and not method.parameters)
            or (method.kind == "Theory" and arguments is not None and arguments == method.parameters)
            for method in matches
        ):
            return None
        return "xUnit writes " + describe(matches, base)


def entries(path, text):
    """The masked text and its declarations. One that touches an #if may not reach the Release build."""
    code = mask(text)
    try:
        hidden = conditional_spans(text)
        return code, [replace(each, conditional=any(start < each.position and each.begin < end for start, end in hidden))
                      for each in declarations(code, lambda _: True)]
    except ValueError as error:
        raise ValueError(f"{path}: {error}") from error


def short_name(name):
    return re.split(r"[.+]", name)[-1]


def test_attributes(types):
    attributes = dict(XUNIT)
    parents = [(short_name(declaration.name).removesuffix("Attribute"), short_name(base).removesuffix("Attribute"))
               for declaration in types if declaration.name.endswith("Attribute") for base in declaration.bases]
    while derived := {name: attributes[base] for name, base in parents if name not in attributes and base in attributes}:
        attributes.update(derived)
    return attributes


def candidates(lookup, name, project):
    return [method for assembly, method in lookup.get(name, ()) if project is None or project == assembly]


def describe(methods, base):
    return " or ".join(sorted({
        f"{method.display if method.display is not None else base}({', '.join(method.parameters)})"
        if method.kind == "Theory" else repr(method.display if method.display is not None else base)
        for method in methods
    }))


def argument_names(suffix):
    code = mask(suffix)
    if closing(code, 0) != len(code) or code[:-1].rstrip().endswith(","):
        raise ValueError("unreadable xUnit argument list")
    names = []
    for first, last in split(code, 1, len(code) - 1):
        if not (argument := ARGUMENT.match(code, first, last)):
            raise ValueError("expected a parameter name and value in the xUnit argument list")
        names.append(argument[1])
    return tuple(names)


def display_name(text, code, spans):
    """The name a test sets for itself. One that is no plain literal comes back as its source, which no listed name matches."""
    for first, last in spans:
        if match := re.match(r"\s*DisplayName\s*=\s*", code[first:last]):
            literal = text[first + match.end():last].strip()
            if literal == "null":
                return None
            try:
                value = json.loads(literal)
                if isinstance(value, str):
                    return value
            except json.JSONDecodeError:
                if literal.startswith('@"') and literal.endswith('"'):
                    return literal[2:-1].replace('""', '"')
            return f"DisplayName = {literal}"
    return None


def inherited_methods(key, types, names, methods):
    """The tests of a class and its base classes. An interface in the list adds none, whichever part names it."""
    seen, open_keys = set(), [key]
    while open_keys:
        key = open_keys.pop()
        if key in seen:
            continue
        seen.add(key)
        yield from methods[key]
        open_keys += filter(None, (base_type(key, base, names) for base in types[key].bases))


def base_type(key, base, names):
    """The class or interface of the test sources that a base list names, or nothing when it is not theirs or not clear."""
    assembly, owner = key
    options = names[short_name(base)]
    for option in ((assembly, f"{owner.rpartition('.')[0]}.{base}"), (assembly, base)):
        if option in options:
            return option
    qualified = {option for option in options if "." not in base or ("." + option[1].replace("+", ".")).endswith("." + base)}
    found = {option for option in qualified if option[0] == assembly} or qualified
    return next(iter(found)) if len(found) == 1 else None
