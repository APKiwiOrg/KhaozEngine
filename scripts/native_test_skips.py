"""Find tests of the native categories that skip by operating system."""

import re
from collections import defaultdict

from csharp_test_source import closing, declarations, mask

SYSTEM = re.compile(r"\b(?:OperatingSystem\s*\.\s*Is|RuntimeInformation\s*\.\s*IsOSPlatform\b)")
CONDITION = re.compile(r"[^?:;{}=]+")
ATTRIBUTE_CLASS = re.compile(r"\bclass\s+\w+Attribute\b")
NATIVE_TRAIT = re.compile(r'\s*"Category"\s*,\s*"Native(?:Physics)?"\s*')
PROBLEM = "skips by operating system, and the native suites refuse a skipped case. Use a discoverer that collects the test only where it runs"


def short(name):
    return re.split(r"[.+]", name)[-1].removesuffix("Attribute")


def native_attributes(sources):
    """The attributes that give a native category, and the ones whose own class skips by the system alone."""
    native, skipping = set(), set()
    for _, text in sources:
        if not ATTRIBUTE_CLASS.search(text):
            continue
        code = mask(text)
        for entry in declarations(code, lambda _: False):
            if not entry.name.endswith("Attribute") or code[entry.position] != "{":
                continue
            if any(name == "TraitDiscoverer" and any("NativeTraitDiscoverer" in text[first:last] for first, last in spans)
                   for name, spans in entry.attributes):
                native.add(short(entry.name))
            conditions = CONDITION.findall(code, entry.position, closing(code, entry.position))
            if any(SYSTEM.search(condition) and "&&" not in condition for condition in conditions):
                skipping.add(short(entry.name))
    return native, skipping


def system_skips(files):
    """The native tests that skip by the system alone, as (path, test, problem)."""
    sources = [(path, text) for path, text in files.items() if path.endswith(".cs")]
    native, skipping = native_attributes(sources)
    if not skipping:
        return
    used = re.compile(rf"\b(?:{'|'.join(map(re.escape, sorted(skipping)))})(?:Attribute)?\b")
    found, categories = [], defaultdict(bool)
    for path, text in sources:
        if not used.search(text) and not NATIVE_TRAIT.search(text):
            continue
        for entry in declarations(mask(text), lambda _: True):
            attached = {name for name, _ in entry.attributes}
            in_category = bool(attached & native) or any(
                name == "Trait" and spans and NATIVE_TRAIT.fullmatch(text, spans[0][0], spans[-1][1]) for name, spans in entry.attributes)
            if entry.kind == "type":
                categories[entry.name] |= in_category
            else:
                found += [(path, entry.name, attribute, in_category) for attribute in sorted(attached & skipping)]
    for path, name, attribute, in_category in found:
        if in_category or categories[name.rpartition(".")[0]]:
            yield path, name, f"[{attribute}] {PROBLEM}"
