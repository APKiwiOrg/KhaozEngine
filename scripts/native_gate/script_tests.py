"""Find tooling test classes that name a repository script, directly or through their helpers."""

import posixpath
import re

from csharp_test_source import declarations, mask

WORKFLOW = ".github/workflows/tooling-validation.yml"
SCRIPT_SUFFIXES = (".py", ".ps1", ".sh")
SCRIPT_WORD = re.compile(r"[\w.-]+")
IDENTIFIER = re.compile(r"\b[^\W\d]\w*")
TYPE = re.compile(r"\b(?:class|struct|interface|record|enum)\s+(?:(?:class|struct)\s+)?(\w+)")


def selected_tests(gate):
    """Yield the project, selected test classes and named script inputs for each affected suite."""
    tree, changed = gate.tree, gate.changed
    changed_scripts = {path for path in changed if path.startswith("scripts/")}
    workflow = tree.texts([WORKFLOW]).get(WORKFLOW, "")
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
        scripts = {posixpath.basename(path) for path in changed_scripts}
        names = {path: set(SCRIPT_WORD.findall(text)) for path, text in sources.items()}
        all_names = set().union(*names.values())
        inputs = {path for path in tree.files if path.startswith("scripts/") and path.endswith(SCRIPT_SUFFIXES)
                  and posixpath.basename(path) in all_names}
        if project_changed:
            scripts.update(map(posixpath.basename, inputs))
        seeds = {path for path, words in names.items() if scripts & words}
        if not seeds:
            continue
        code = {path: mask(text) for path, text in sources.items()}
        reached = reached_sources(code, seeds)
        classes = {item.name.rpartition(".")[0] for path in reached
                   for item in declarations(code[path], is_test_attribute) if item.kind == "test"}
        if classes:
            inputs.update(path for path in changed_scripts if posixpath.basename(path) in all_names)
            yield project, sorted(classes), sorted(inputs)


def is_test_attribute(name):
    return name.endswith(("Fact", "Theory"))


def reached_sources(code, seeds):
    """Follow source files that use any type declared in the files already selected."""
    remaining = {path: set(IDENTIFIER.findall(text)) for path, text in code.items() if path not in seeds}
    frontier, reached = seeds, set(seeds)
    while frontier:
        types = {name for path in frontier for name in TYPE.findall(code[path])}
        frontier = {path for path, words in remaining.items() if types & words}
        reached.update(frontier)
        for path in frontier:
            del remaining[path]
    return reached
