"""The managed project graph: what each test project reads and which of them a change can affect."""

from collections import defaultdict
import functools
import os
from pathlib import Path
import posixpath
import re
import runpy
import subprocess
import sys

from .native_build import PUBLIC_NAME, native_only
from .tree import GateError, matches

SCOPE = ".github/ci-scope.txt"
BASELINES = (".filesize-baseline", ".testhealth-baseline")
# MSBuild or the compiler reads these for every project.
SHARED = ("Directory.*", "*.slnx", "global.json", "nuget.config", ".editorconfig", *BASELINES, "build/**", "test-shared/**",
          "KhaozEngine.CodeHealth.Analyzers/**", "tools/KhaozEngine.ShaderBuild/**")
PROJECT_FILES = (".csproj", ".props", ".targets")
# Its tests read every project file.
ARCHITECTURE = "KhaozEngine.Tests/KhaozEngine.Tests.csproj"
INTEROP = "native/KhaozEngine.Native.csproj"
DECLARED_TYPE = re.compile(r"^\s*(?:(?:public|internal|static|sealed|unsafe|partial|readonly|abstract)\s+)*"
                           r"(?:class|struct|interface|enum|record)\s+(\w+)", re.M)
INCLUDE = re.compile(r"""\b(?:Include|Project|Update)\s*=\s*(["'])(.*?)\1""")
PROPERTY = re.compile(r"\$\([^()]*(?:\([^()]*\)[^()]*)*\)")


class Projects:
    def __init__(self, tree, areas):
        self.tree = tree
        self.areas = areas
        script = runpy.run_path(str(tree.root / "scripts/ci-product-build.py"))
        self._closure, self.write_solution = script["closure"], script["write_solution"]
        managed = runpy.run_path(str(tree.root / "native/scripts/run-managed-tests.py"))
        self.registered = managed["managed_projects"](tree.root)
        self.suites = managed["REQUIRED_SUITES"]
        world_data = runpy.run_path(str(tree.root / "scripts/world_data_projects.py"))
        self._world_data = world_data["test_projects"]
        self._is_test = world_data["is_test"]
        self.graph = self._graph(world_data["document"])
        self.scope = self._scope()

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

    def _scope(self):
        rows = defaultdict(set)
        for line in (self.tree.root / SCOPE).read_text(encoding="utf-8").splitlines():
            name, separator, patterns = line.partition(":")
            if separator and not line.startswith("#"):
                rows[name.strip()].update(patterns.split())
        return rows

    @functools.cached_property
    def _solution(self):
        text = (self.tree.root / "KhaozEngine.slnx").read_text(encoding="utf-8").replace("\\", "/")
        return set(re.findall(r'<Project\s[^>]*Path="([^"]+)"', text))

    def in_solution(self, project):
        return project in self._solution

    @functools.cached_property
    def tests(self):
        """The test projects of the solution and the registered native ones outside it."""
        return sorted(project for project in self.graph if project in self.registered
                      or (project in self._solution and self._is_test(self.tree.root / project)))

    def gpu_filter(self, backend):
        result = subprocess.run([sys.executable, "-B", "scripts/gpu-test-shards.py", "native-renderer-filter", backend],
                                cwd=self.tree.root, capture_output=True, text=True)
        if result.returncode != 0:
            raise GateError(f"gpu-test-shards.py: {result.stderr.strip() or result.stdout.strip()}")
        return result.stdout.strip()

    @functools.lru_cache(maxsize=None)
    def closure(self, project):
        return frozenset(self._closure(self.graph, [project]))

    @functools.cached_property
    def _folders(self):
        return {posixpath.dirname(project): project for project in self.graph}

    @functools.lru_cache(maxsize=None)
    def owner(self, path):
        """The project whose folder holds the path."""
        folder = posixpath.dirname(path)
        while folder:
            if folder in self._folders:
                return self._folders[folder]
            folder = posixpath.dirname(folder)
        return None

    @functools.cached_property
    def _links(self):
        """Patterns of the files each project names outside its own folder. An unknown property may stand for any path."""
        links = {}
        files = [path for path in self.tree.files
                 if path.endswith(PROJECT_FILES) and self.owner(path)]
        for path, text in self.tree.texts(files).items():
            folder = posixpath.dirname(path)
            for _, value in INCLUDE.findall(text):
                for item in value.replace("\\", "/").split(";"):
                    item = re.sub(r"\$\(MSBuild(?:ThisFileDirectory|ProjectDirectory)\)/?", "./", item.strip())
                    if ".." not in item and "$(" not in item or item.endswith(".csproj"):
                        continue
                    item = PROPERTY.sub("**/", item)
                    pattern = posixpath.normpath(posixpath.join(folder, item)) if not item.startswith("**") else item
                    pattern = re.sub(r"\*\*/+(?:\*\*/+)*", "**/", pattern)
                    if pattern.strip("*/."):
                        links.setdefault(self.owner(path), set()).add(pattern)
        return links

    def _linked(self, project, path):
        return any(matches(path, self._links.get(member, ())) for member in self.closure(project))

    @functools.cached_property
    def _outside(self):
        """Files below no project that a test may still read. Prose and scripts reach a test only by name."""
        quiet = [*self.scope["ignore"], *self.scope["tooling"]]
        return {path for path in self.tree.files
                if self.owner(path) is None and not path.startswith("native/") and not matches(path, quiet)}

    def _lines(self, *patterns, paths, fixed=True):
        """Lines of code that hold a pattern, from the index and from the changed files on disk."""
        arguments = ["-F" if fixed else "-E", *(part for pattern in patterns for part in ("-e", pattern))]
        dirty = [path for path in self.tree.dirty if path in self.tree.files and matches(path, paths)]
        for source, names in (("--cached", [f":(glob){path}" for path in paths]), ("--untracked", dirty)):
            if not names:
                continue
            result = self.tree.git("grep", "-z", "-I", source, *arguments, "--", *names, check=False)
            if result.returncode not in (0, 1):
                raise GateError(f"git grep: {result.stderr.decode('utf-8', 'replace').strip()}")
            for record in result.stdout.split(b"\n"):
                name, _, line = record.partition(b"\0")
                path, line = os.fsdecode(name), line.decode("utf-8", "replace").strip()
                if source == "--cached" and path in self.tree.dirty:
                    continue
                if line and not (path.endswith(".cs") and line.startswith(("//", "* "))):
                    yield path, line

    @functools.cached_property
    def _native_names(self):
        """The native exports, fixtures and interop types each project names."""
        names = defaultdict(set)
        for path, line in self._lines("khaoz_", paths=("**/*.cs", "**/*.csproj", "**/*.targets")):
            if owner := self.owner(path):
                names[owner].update(PUBLIC_NAME.findall(line))
        if types := sorted(self._interop_types):
            known = re.compile(rf"\b(?:{'|'.join(types)})\b")
            for path, line in self._lines(*types, paths=("**/*.cs",)):
                owner = self.owner(path)
                if owner and owner != INTEROP:
                    names[owner].update(known.findall(line))
        return names

    @functools.cached_property
    def _interop_types(self):
        """The hand-written types of the interop project, each with the exports its file names."""
        types = {}
        paths = [path for path in self.tree.files
                 if path.startswith("native/managed/") and path.endswith(".cs") and not path.endswith(".g.cs")]
        for text in self.tree.texts(paths).values():
            for name in DECLARED_TYPE.findall(text):
                types.setdefault(name, set()).update(PUBLIC_NAME.findall(text))
        return types

    @functools.lru_cache(maxsize=None)
    def native_domains(self, project):
        """The native domains a project and everything it references can call. Core belongs to all of them."""
        domains = set()
        for member in self.closure(project) - {INTEROP}:
            for name in self._native_names.get(member, ()):
                domains.update(self.areas.owner(public) for public in {name} | self._interop_types.get(name, set()))
        return frozenset(domains - {None} | ({"core"} if INTEROP in self.closure(project) else set()))

    def fixtures(self, project):
        return {name for member in self.closure(project) for name in self._native_names.get(member, ())}

    def world_data(self, projects):
        roots = [self.tree.root / project for project in projects]
        return {Path(path).relative_to(self.tree.root).as_posix() for path in self._world_data(roots, self.tree.root)}

    def inputs(self, project):
        """Every file that building and running a test project may read, native sources left out."""
        closure = self.closure(project)
        named = self._named_scripts
        return self.tree.select(lambda path: not native_only(path) and (
            self.owner(path) in closure or path in self._outside
            or (project == ARCHITECTURE and path.endswith(PROJECT_FILES)) or matches(path, SHARED)
            or (path.startswith("native/managed/") and INTEROP in closure)
            or bool(named.get(path, set()) & closure) or self._linked(project, path)))

    @functools.cached_property
    def _named_scripts(self):
        """Scripts that a project file, target or test names, with the projects that name them."""
        scripts = defaultdict(set)
        for path in self.tree.files:
            if path.startswith(("scripts/", "native/scripts/", ".githooks/")):
                scripts[posixpath.basename(path)].add(path)
        known = re.compile("|".join(re.escape(name) for name in sorted(scripts, key=len, reverse=True)))
        named = defaultdict(set)
        for path, line in self._lines(*scripts, paths=("**/*.cs", "**/*.csproj", "**/*.targets", "**/*.props")):
            owners = {self.owner(path)} if self.owner(path) else self.graph.keys()
            for name in known.findall(line):
                for script in scripts[name]:
                    named[script] |= owners
        return named

    def baseline_paths(self, path, before):
        """The files whose recorded allowance changed, or None when a line names no file."""
        now = (self.tree.root / path).read_text(encoding="utf-8").splitlines() if path in self.tree.files else []
        changed = set(now) ^ set((before or "").splitlines())
        found = set()
        for line in changed:
            if not line.strip() or line.startswith("#"):
                continue
            names = [word for word in re.split(r"[\s:|]+", line) if "/" in word]
            if not names:
                return None
            found.update(names)
        return found

    def affected(self, changed, reach, before):
        """The test projects a set of changed paths can affect, with the first path that selected each."""
        reasons = {}
        for path in sorted(changed):
            for project in self._readers(path, reach, before):
                reasons.setdefault(project, path)
        return reasons

    def callers(self, domains, fixtures=frozenset()):
        return [project for project in self.tests
                if domains & self.native_domains(project) or fixtures & self.fixtures(project)]

    def compiles(self, project, path, reach):
        """Tell whether a file is compiled into a project, linked by it or part of the native code it calls."""
        if native_only(path):
            found = None if path.endswith(".md") else reach(path)
            if found is None:
                return not path.endswith(".md")
            return bool(found[0] & self.native_domains(project) or found[1] & self.fixtures(project))
        if binding := re.fullmatch(r"native/managed/KhaozNative\.(\w+)\.g\.cs", path):
            return self.areas.domains.get(binding[1].lower(), "core") in self.native_domains(project)
        owner = self.owner(path)
        if owner == INTEROP and not path.startswith(("native/managed/", INTEROP)):
            return False
        return owner in self.closure(project) or matches(path, SHARED) and path not in BASELINES \
            or self._linked(project, path)

    def ignored(self, path):
        """Tell whether the repository's own rules say that no test reads a file."""
        return matches(path, self.scope["ignore"]) and not matches(path, [*self.scope["full"], *self.scope["tooling"]], anywhere=True)

    def unplaced(self, path):
        """Tell whether no project, folder or scope rule says who reads a file."""
        rules = [pattern for name in ("full", "ignore", "tooling") for pattern in self.scope[name]]
        return not (path.startswith("native/") or self.owner(path) or matches(path, SHARED) or matches(path, rules, anywhere=True))

    def _readers(self, path, reach, before):
        if self.unplaced(path):
            return self.tests
        if native_only(path):
            if path.endswith(".md"):
                return []
            found = reach(path)
            if found is None:
                return [project for project in self.tests if INTEROP in self.closure(project)]
            return self.callers(*found)
        if path in BASELINES:
            named = self.baseline_paths(path, before(path))
            if named is not None:
                return sorted({project for name in named for project in self._readers(name, reach, before)}
                              if named - set(BASELINES) else set())
        if matches(path, SHARED):
            return self.tests
        if binding := re.fullmatch(r"native/managed/KhaozNative\.(\w+)\.g\.cs", path):
            return self.callers({self.areas.domains.get(binding[1].lower(), "core")})
        owner = self.owner(path)
        if owner == INTEROP and not path.startswith(("native/managed/", INTEROP)):
            owner = None
        named = self._named_scripts.get(path, set())
        readers = {project for project in self.tests
                   if (owner and owner in self.closure(project)) or named & self.closure(project) or self._linked(project, path)}
        if path.endswith(PROJECT_FILES):
            readers.add(ARCHITECTURE)
        if owner or path.startswith("native/"):
            return sorted(readers)
        if matches(path, self.scope["full"], anywhere=True):
            # Code reads such a file by its name or lists its folder, and both end a string literal.
            folder = posixpath.basename(posixpath.dirname(path))
            names = [f'{posixpath.basename(path)}"', *([f'{folder}"', f'{folder}/"'] if folder else [])]
            sources = {self.owner(source) for source, _ in self._lines(*names, paths=("**/*.cs",))}
            readers |= {project for project in self.tests if sources & self.closure(project)}
            return sorted(readers) or self.tests
        return sorted(readers)
