"""Find tooling test classes that name a repository script, directly or through their helpers."""

import posixpath
import re

from csharp_test_source import mask
from managed_test_index import TestIndex, entries

from .tree import GateError

WORKFLOW = ".github/workflows/tooling-validation.yml"
SCRIPT_WORD = re.compile(r"[\w.-]+")
IDENTIFIER = re.compile(r"\b[^\W\d]\w*")
TYPE = re.compile(r"\b(?:class|struct|interface|record|enum)\s+(?:(?:class|struct)\s+)?(\w+)")


def selected_tests(gate):
    """Yield the project, selected test classes and named script inputs for each affected suite."""
    tree, changed = gate.tree, gate.changed
    changed_scripts = {path for path in changed if path.startswith("scripts/")}
    workflow = tree.texts([WORKFLOW]).get(WORKFLOW, "")
    script_paths = {path for path in tree.files.keys() | changed_scripts if path.startswith("scripts/")}
    for project in sorted(gate.projects.graph):
        folder = posixpath.dirname(project)
        if not (folder.startswith("tools/") and folder.endswith(".Tests") and project in workflow
                and not gate.projects.in_solution(project) and project not in gate.projects.registered
                and gate.projects.is_test(project)):
            continue
        prefix = f"{folder}/"
        project_changed = any(path.startswith(prefix) for path in changed)
        if not (project_changed or changed_scripts):
            continue
        sources = tree.texts(path for path in tree.files if path.startswith(prefix) and path.endswith(".cs"))
        scripts = named_files(sources, script_paths if project_changed else changed_scripts)
        seeds = {path for path, names in scripts.items() if names}
        if not seeds:
            continue
        classes = reached_classes(project, sources, seeds)
        if classes:
            named = named_files(sources, tree.files.keys() | changed)
            paths = sorted(set().union(*named.values()))
            words = {word for source in sources.values() for word in SCRIPT_WORD.findall(source)}
            projects = [other for other in sorted(gate.projects.graph) if other != project
                        and names_project(words, other)]
            yield project, classes, {"files": paths, "projects": projects}


def names_project(words, path):
    stem = posixpath.basename(path).removesuffix(".csproj")
    return any(stem + suffix in words for suffix in ("", ".csproj", ".dll", ".exe"))


def named_files(sources, paths):
    """Match file names, including names whose punctuation keeps them from being one token."""
    names = {posixpath.basename(path) for path in paths}
    unusual = [name for name in names if not SCRIPT_WORD.fullmatch(name)]
    files = {}
    for path in paths:
        files.setdefault(posixpath.basename(path), []).append(path)
    found = {}
    for path, source in sources.items():
        mentioned = names.intersection(SCRIPT_WORD.findall(source))
        mentioned.update(name for name in unusual if re.search(rf"(?<![\w.-]){re.escape(name)}(?![\w.-])", source))
        found[path] = {file for name in mentioned for file in files[name]}
    return found


def reached_classes(project, sources, seeds):
    reached = reached_sources(sources, seeds)
    try:
        index = TestIndex((project, path, text) for path, text in sources.items())
        declared = {item.name for path in reached for item in entries(path, sources[path])[1] if item.kind == "type"}
    except ValueError as error:
        raise GateError(str(error)) from error
    owners = {method.rpartition(".")[0] for method in index.methods}
    return sorted(name for name in owners & declared if "`" not in name)


def reached_sources(sources, seeds):
    """Follow source files that use any type declared in the files already selected."""
    remaining = {path: set(IDENTIFIER.findall(text)) for path, text in sources.items() if path not in seeds}
    frontier, reached = seeds, set(seeds)
    while frontier:
        types = {name for path in frontier for name in TYPE.findall(mask(sources[path]))}
        frontier = {path for path, words in remaining.items() if types & words}
        reached.update(frontier)
        for path in frontier:
            del remaining[path]
    return reached
