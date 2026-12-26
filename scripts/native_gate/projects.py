"""The managed project graph, and which projects a change can affect."""

import functools
import os
import posixpath
import re
import runpy
import subprocess
import sys

from .tree import GateError

INTEROP = "native/KhaozEngine.Native.csproj"


class Projects:
    def __init__(self, tree):
        self.tree = tree
        script = runpy.run_path(str(tree.root / "scripts/ci-product-build.py"))
        self._closure, self.write_solution = script["closure"], script["write_solution"]
        managed = runpy.run_path(str(tree.root / "native/scripts/run-managed-tests.py"))
        self.registered = managed["managed_projects"](tree.root)
        self.suites = managed["REQUIRED_SUITES"]
        helper = runpy.run_path(str(tree.root / "scripts/world_data_projects.py"))
        self._is_test = helper["is_test"]
        self.graph = self._graph(helper["document"])
        self._folders = {posixpath.dirname(project): project for project in self.graph}

    def _graph(self, document):
        graph = {}
        for project in self.tree.files:
            if project.endswith(".csproj"):
                folder = posixpath.dirname(project)
                graph[project] = {
                    posixpath.normpath(posixpath.join(folder, item.attrib["Include"].replace("\\", "/")))
                    for item in document(self.tree.root / project).iter("ProjectReference") if "Include" in item.attrib}
        for project, references in graph.items():
            if missing := references - graph.keys():
                raise GateError(f"{project} references {sorted(missing)}, which Git does not hold")
        return graph

    @functools.cached_property
    def _solution(self):
        text = (self.tree.root / "KhaozEngine.slnx").read_text(encoding="utf-8").replace("\\", "/")
        return set(re.findall(r'<Project\s[^>]*Path="([^"]+)"', text))

    def in_solution(self, project):
        return project in self._solution

    def is_test(self, project):
        return self._is_test(self.tree.root / project)

    @functools.cached_property
    def tests(self):
        """The test projects of the solution and the registered native ones outside it."""
        return sorted(project for project in self.graph
                      if project in self.registered or project in self._solution and self.is_test(project))

    @functools.lru_cache(maxsize=None)
    def closure(self, project):
        return frozenset(self._closure(self.graph, [project]))

    def users(self, project):
        """The projects that build with a project, itself included."""
        return {user for user in self.graph if project in self.closure(user)}

    @functools.lru_cache(maxsize=None)
    def owner(self, path):
        """The project whose folder holds the path. The interop project stands among sources that are not its own."""
        folder = posixpath.dirname(path)
        while folder and folder not in self._folders:
            folder = posixpath.dirname(folder)
        owner = self._folders.get(folder)
        return None if owner == INTEROP and not path.startswith(("native/managed/", "native/buildTransitive/", INTEROP)) else owner

    @functools.lru_cache(maxsize=None)
    def gpu_filter(self, backend):
        result = subprocess.run([sys.executable, "-B", "scripts/gpu-test-shards.py", "native-renderer-filter", backend],
                                cwd=self.tree.root, capture_output=True, text=True)
        if result.returncode != 0:
            raise GateError(f"gpu-test-shards.py: {result.stderr.strip() or result.stdout.strip()}")
        return result.stdout.strip()

    def strangers(self, projects):
        """Sources that MSBuild would compile into the projects or their references and that Git does not hold."""
        found = set()
        for member in set().union(*map(self.closure, projects)):
            top = "native/managed" if member == INTEROP else posixpath.dirname(member)
            for base, folders, names in os.walk(self.tree.root / top):
                folder = os.path.relpath(base, self.tree.root)
                folders[:] = [name for name in folders if name not in ("bin", "obj") and not name.startswith(".")
                              and posixpath.join(folder, name) not in self._folders]
                found.update(path for path in (posixpath.join(folder, name) for name in names if name.endswith(".cs"))
                             if path not in self.tree.files)
        return sorted(found)
