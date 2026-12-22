"""Work out the jobs a manual dispatch runs. A construct this module does not know is an error, never a guess."""

from dataclasses import dataclass
from functools import lru_cache
import itertools
import json
import math
import os
from pathlib import Path
import re
import subprocess
import tempfile

WORKFLOW_KEYS = {"name", "on", "permissions", "concurrency", "env", "jobs"}
CALL_KEYS = {"name", "needs", "if", "uses", "with", "permissions", "strategy"}
JOB_KEYS = {"name", "needs", "if", "runs-on", "steps", "outputs", "env", "strategy", "permissions", "timeout-minutes"}
STEP_KEYS = {"name", "id", "if", "uses", "with", "run", "shell", "env", "timeout-minutes", "continue-on-error"}
SHELLS = {None: ("bash", "-e"), "bash": ("bash", "--noprofile", "--norc", "-eo", "pipefail")}
RUNNER_OS = {"ubuntu": "Linux", "windows": "Windows", "macos": "macOS"}
# The assumed run is green, which every required row needs anyway.
STATUS = {"always": True, "cancelled": False, "failure": False}
ABSENT_EVENTS = {"action", "label", "merge_group", "pull_request"}
RUN_ONLY = {"ref", "ref_name", "repository", "run_attempt", "run_id", "sha", "token", "workspace"}
SCRATCH = "<runner.temp>"
EXECUTE = object()


class Unreadable(Exception):
    def __init__(self, file, where, construct):
        super().__init__(f"{file}: {where}: cannot read {construct}")
        self.file, self.where, self.construct = file, where, construct


class Unsupported(ValueError):
    """An Unreadable whose place in the file the caller knows."""


@dataclass(frozen=True)
class Unknown:
    """A value only the run knows. Its truth may already be settled."""
    truth: bool | None = None


@dataclass(frozen=True)
class Step:
    name: str
    runs: bool | None


@dataclass(frozen=True)
class Job:
    name: str
    runner: str
    steps: tuple
    uploads: tuple


class Document:
    """The YAML these workflows use: block maps and lists, one-line scalars, flow collections, | and >- text."""

    KEY = re.compile(r"""(?:'([^']*)'|"([^"\\]*)"|([\w./-]+)) *:(?= |$)""")
    QUOTED = re.compile(r"""(?:'((?:[^']|'')*)'|"([^"\\]*)")(?:\s+#.*)?$""")
    NUMBER = re.compile(r"[-+]?(\.\d+|\d+(\.\d*)?)([eE][-+]?\d+)?|0[ox][\da-fA-F]+")
    FLOW = re.compile(r"""\s*(?:([][{},]|:(?=\s))|'((?:[^']|'')*)'|"([^"\\]*)"|"""
                      r"""([^][{},:'"&*!|>%@`#\s](?:[^][{},:#]|:(?!\s)|(?<!\s)#)*))""")

    def __init__(self, file, text):
        self.file, self.lines, self.at = file, text.split("\n"), 0

    def read(self):
        result = self.node(-1)
        if self.peek()[0] >= 0:
            self.fail()
        return result

    def fail(self, construct=None):
        raise Unreadable(self.file, f"line {self.at + 1}", construct or self.lines[self.at].strip())

    def peek(self):
        while self.at < len(self.lines):
            body = self.lines[self.at].lstrip(" ")
            if body.strip() and not body.startswith("#"):
                return len(self.lines[self.at]) - len(body), body.rstrip()
            self.at += 1
        return -1, ""

    def node(self, parent):
        indent, body = self.peek()
        if indent <= parent:
            return None
        if body.startswith("- "):
            return self.sequence(indent)
        if self.KEY.match(body):
            return self.mapping(indent)
        return self.value(body, parent)

    def mapping(self, indent):
        result = {}
        while True:
            at, body = self.peek()
            if at < indent:
                return result
            match = self.KEY.match(body)
            if at > indent or not match:
                self.fail()
            key = next(group for group in match.groups() if group is not None)
            if key in result:
                self.fail()
            result[key] = self.value(body[match.end():].strip(), indent)

    def sequence(self, indent):
        result = []
        while True:
            at, body = self.peek()
            if at < indent:
                return result
            if at > indent or not body.startswith("- "):
                self.fail()
            item = body[2:].lstrip()
            if self.KEY.match(item):
                inner = indent + len(body) - len(item)
                self.lines[self.at] = " " * inner + item
                result.append(self.mapping(inner))
            else:
                result.append(self.value(item, indent))

    def value(self, text, indent):
        if not text or text.startswith("#"):
            self.at += 1
            return self.node(indent)
        if text in ("|", ">-"):
            self.at += 1
            return self.block(text, indent)
        if text[0] in "[{":
            return self.flow(text)
        result = self.scalar(text)
        self.at += 1
        if self.peek()[0] > indent:
            self.fail()
        return result

    def scalar(self, text):
        if quoted := self.QUOTED.match(text):
            single, double = quoted.groups()
            return double if single is None else single.replace("''", "'")
        text = re.split(r"\s+#", text)[0]
        if text in ("true", "false"):
            return text == "true"
        if re.fullmatch(r"0|-?[1-9]\d*", text):
            return int(text)
        if (text[0] in "&*!|>%@`?'\"" or text.startswith("- ") or re.search(r":(\s|$)", text) or self.NUMBER.fullmatch(text)
                or text.lower() in ("~", "null", "yes", "no", "on", "off", "true", "false")):
            self.fail()
        return text

    def block(self, style, indent):
        first, body = self.at, []
        while self.at < len(self.lines):
            line = self.lines[self.at]
            if line.strip() and len(line) - len(line.lstrip(" ")) <= indent:
                break
            body.append(line)
            self.at += 1
        while body and not body[-1].strip():
            body.pop()
        width = min((len(line) - len(line.lstrip(" ")) for line in body if line.strip()), default=0)
        if not body or len(body[0]) - len(body[0].lstrip(" ")) != width or (style == ">-" and "" in map(str.strip, body)):
            self.at = first
            self.fail()
        body = [line[width:] for line in body]
        if style == "|":
            return "\n".join(body) + "\n"
        # A more indented line keeps its line breaks when the rest fold.
        return "".join(line + ("\n" if line[0] == " " or after[0] == " " else " ")
                       for line, after in zip(body, body[1:])) + body[-1]

    def flow(self, text):
        tokens, depth, position = [], 0, 0
        while True:
            while match := self.FLOW.match(text, position):
                mark, single, double, plain = match.groups()
                if mark:
                    tokens.append((mark, None))
                elif plain:
                    tokens.append((None, self.scalar(plain.strip())))
                else:
                    tokens.append((None, double if single is None else single.replace("''", "'")))
                depth += {"[": 1, "{": 1, "]": -1, "}": -1}.get(mark, 0)
                position = match.end()
                if not depth:
                    break
            if text[position:].strip() and not re.match(r"\s+#", text[position:]):
                self.fail()
            self.at += 1
            if not depth:
                return self.collection(tokens)
            text, position = self.peek()[1], 0
            if not text:
                self.fail("an unclosed flow collection")

    def collection(self, tokens):
        mark, value = tokens.pop(0)
        if not mark:
            return value
        close = {"[": "]", "{": "}"}.get(mark) or self.fail(f"a misplaced {mark}")
        items = []
        while tokens[0][0] != close:
            if items:
                self.expect(tokens, ",")
            item = self.collection(tokens)
            if close == "}":
                self.expect(tokens, ":")
                item = item, self.collection(tokens)
            items.append(item)
        tokens.pop(0)
        if close == "]":
            return items
        if len(dict(items)) < len(items):
            self.fail("a repeated key")
        return dict(items)

    def expect(self, tokens, mark):
        if tokens.pop(0)[0] != mark:
            self.fail(f"a flow collection without {mark}")


TOKEN = re.compile(r"\s*(?:(&&|\|\||[!=]=|[!().,])|'((?:[^']|'')*)'|([A-Za-z_][\w-]*)|(\d+)(?![\w.]))")
TEMPLATE = re.compile(r"\$\{\{((?:'[^']*'|[^'}])*)\}\}")
LITERALS = {"true": True, "false": False, "null": None}


@lru_cache(maxsize=None)
def parse(text):
    """Turn one expression into nested tuples."""
    tokens, position = [], 0
    while text[position:].strip():
        match = TOKEN.match(text, position)
        if not match:
            raise Unsupported(text[position:].strip())
        tokens.append(match.groups())
        position = match.end()
    tokens.append(("end", None, None, None))

    def take(*marks):
        if tokens[0][0] in marks:
            return tokens.pop(0)[0]
        return None

    def expect(mark):
        if not take(mark):
            raise Unsupported(text.strip())

    def joined(mark, operand):
        left = operand()
        while take(mark):
            left = (mark, left, operand())
        return left

    def compared():
        left = unary()
        while mark := take("==", "!="):
            left = (mark, left, unary())
        return left

    def unary():
        if take("!"):
            return ("!", unary())
        if take("("):
            inner = either()
            expect(")")
            return inner
        mark, string, name, number = tokens.pop(0)
        if string is not None:
            return ("value", string.replace("''", "'"))
        if number is not None:
            return ("value", int(number))
        if name is None:
            raise Unsupported(text.strip())
        if name in LITERALS:
            return ("value", LITERALS[name])
        if take("("):
            arguments = []
            while not take(")"):
                if arguments:
                    expect(",")
                arguments.append(either())
            if name not in FUNCTIONS and name not in STATUS:
                raise Unsupported(name)
            return ("call", name, *arguments)
        path = [name]
        while take("."):
            if tokens[0][2] is None:
                raise Unsupported(text.strip())
            path.append(tokens.pop(0)[2])
        return ("path", tuple(path))

    def either():
        return joined("||", lambda: joined("&&", compared))

    result = either()
    expect("end")
    return result


def truth(value):
    return value.truth if isinstance(value, Unknown) else value not in (None, False, 0, "")


def string(value):
    if isinstance(value, bool):
        return str(value).lower()
    if value is None or isinstance(value, (str, int)):
        return "" if value is None else str(value)
    raise Unsupported(f"{type(value).__name__} as text")


def number(value):
    if isinstance(value, str):
        value = value.strip()
        return float(value or 0) if re.fullmatch(r"(-?\d+(\.\d+)?)?", value) else math.nan
    return float(value or 0)


def equal(left, right):
    if isinstance(left, (dict, list)) or isinstance(right, (dict, list)):
        raise Unsupported("a comparison with an object")
    if isinstance(left, str) and isinstance(right, str):
        return left.lower() == right.lower()
    return number(left) == number(right)


def contains(items, item):
    return any(equal(entry, item) for entry in items) if isinstance(items, list) else \
        string(item).lower() in string(items).lower()


def formatted(text, *values):
    if re.search(r"\{\{|\}\}", text):
        raise Unsupported(text)
    return re.sub(r"\{(\d+)\}", lambda match: string(values[int(match[1])]), text)


FUNCTIONS = {"contains": contains, "format": formatted, "fromJSON": json.loads,
             "startsWith": lambda text, start: string(text).lower().startswith(string(start).lower())}


def status_checked(node):
    return isinstance(node, tuple) and (node[0] == "call" and node[1] in STATUS or any(map(status_checked, node)))


class Context:
    """What an expression at one place in a workflow can see."""

    def __init__(self, call, job, matrix=None, runner=None):
        self.call, self.job, self.matrix, self.runner = call, job, matrix, runner
        self.steps, self.step, self.scratch = {}, {}, None

    def attempt(self, action, *arguments):
        try:
            return action(*arguments)
        except (Unsupported, json.JSONDecodeError, IndexError, TypeError) as error:
            raise Unreadable(self.call.file, self.job, str(error)) from error

    def value(self, text):
        return self.attempt(self.resolve, text)

    def text(self, text):
        """The string an attribute must have before the run starts."""
        value = self.value(text)
        if isinstance(value, Unknown):
            raise Unreadable(self.call.file, self.job, text)
        return self.attempt(string, value)

    def condition(self, text):
        if isinstance(text, bool):
            return ("value", text)
        whole = TEMPLATE.fullmatch(text.strip())
        if not whole and "${{" in text:
            raise Unreadable(self.call.file, self.job, text)
        return self.attempt(parse, whole[1] if whole else text)

    def holds(self, condition):
        return truth(self.attempt(self.evaluate, condition))

    def resolve(self, text):
        if isinstance(text, dict):
            return {key: self.resolve(item) for key, item in text.items()}
        if isinstance(text, list):
            return [self.resolve(item) for item in text]
        if not isinstance(text, str):
            return text
        if whole := TEMPLATE.fullmatch(text.strip()):
            return self.evaluate(parse(whole[1]))
        plain, expressions = TEMPLATE.split(text)[::2], TEMPLATE.split(text)[1::2]
        if any("${{" in part for part in plain):
            raise Unsupported(text)
        values = [self.evaluate(parse(item)) for item in expressions]
        if any(isinstance(value, Unknown) for value in values):
            return Unknown()
        return "".join(part + string(value) for part, value in zip(plain, [*values, ""]))

    def evaluate(self, node):
        kind, *parts = node
        if kind == "value":
            return parts[0]
        if kind == "path":
            return self.lookup(*parts[0])
        if kind == "call":
            if parts[0] in STATUS:
                return STATUS[parts[0]]
            values = [self.evaluate(part) for part in parts[1:]]
            return Unknown() if any(isinstance(value, Unknown) for value in values) else FUNCTIONS[parts[0]](*values)
        left = self.evaluate(parts[0])
        settled = truth(left)
        if kind == "!":
            return Unknown() if settled is None else not settled
        if kind in ("&&", "||"):
            stop = kind == "||"
            if settled is stop:
                return left
            right = self.evaluate(parts[1])
            return right if settled is not None else Unknown(stop if truth(right) is stop else None)
        right = self.evaluate(parts[1])
        if isinstance(left, Unknown) or isinstance(right, Unknown):
            return Unknown()
        return equal(left, right) == (kind == "==")

    def lookup(self, head, *rest):
        path = ".".join((head, *rest))
        if head == "github" and rest:
            if rest == ("event_name",):
                return "workflow_dispatch"
            if rest[0] == "event" and rest[1:2] and rest[1] in ABSENT_EVENTS:
                return None
            if rest == ("token",) and self.scratch:
                return ""
            if len(rest) == 1 and rest[0] in RUN_ONLY:
                return Unknown()
        elif head == "runner" and self.runner:
            if rest == ("os",) and self.runner.split("-")[0] in RUNNER_OS:
                return RUNNER_OS[self.runner.split("-")[0]]
            if rest == ("temp",):
                return self.scratch or Unknown()
        elif head == "inputs" and len(rest) == 1 and rest[0] in self.call.inputs:
            return self.call.inputs[rest[0]]
        elif head == "matrix" and len(rest) == 1 and self.matrix is not None:
            return self.matrix.get(rest[0])
        elif head == "env" and len(rest) == 1 and rest[0] not in self.step.get("env", {}):
            for scope in (self.call.jobs[self.job], self.call.document):
                if rest[0] in scope.get("env", {}):
                    value = self.resolve(scope["env"][rest[0]])
                    return value if isinstance(value, Unknown) else string(value)
        elif head == "needs" and len(rest) > 1 and rest[0] in self.call.needs(self.job):
            if rest[1:] == ("result",):
                return "success" if self.call.runs(rest[0]) else "skipped"
            if rest[1] == "outputs" and len(rest) == 3:
                return self.call.output(rest[0], rest[2])
        elif head == "steps" and len(rest) > 1 and rest[0] in self.steps:
            step, runs = self.steps[rest[0]]
            if rest[1:] in (("outcome",), ("conclusion",)):
                return Unknown() if runs is None or step.get("continue-on-error") else "success" if runs else "skipped"
            if rest[1] == "outputs" and len(rest) == 3:
                return None if runs is False else self.output(step, runs, rest[2])
        raise Unsupported(path)

    def output(self, step, runs, name):
        planned = self.call.dispatch.planned.get(f"{self.call.file}/{self.job}/{step['id']}")
        if planned is None:
            return Unknown()
        if planned is not EXECUTE and name in planned:
            return planned[name]
        if planned is not EXECUTE or runs is None or "run" not in step or step.get("shell") not in SHELLS:
            raise Unsupported(f"steps.{step['id']}.outputs.{name}")
        current, self.step, self.scratch = self.step, step, SCRATCH
        try:
            scopes = (self.call.document, self.call.jobs[self.job], step)
            env = {key: self.text(value) for scope in scopes for key, value in scope.get("env", {}).items()}
            return execute(self.call.dispatch.root, step.get("shell"), self.text(step["run"]),
                           tuple(env.items())).get(name)
        finally:
            self.step, self.scratch = current, None


@lru_cache(maxsize=None)
def execute(root, shell, script, env):
    """Run a step that only plans the run, and return its outputs."""
    with tempfile.TemporaryDirectory() as scratch:
        output, source = Path(scratch, "output"), Path(scratch, "step.sh")
        output.touch()
        source.write_text(script)
        values = {name: value.replace(SCRATCH, scratch) for name, value in env}
        runner = {name: os.environ[name] for name in ("HOME", "PATH")} | {
            "RUNNER_TEMP": scratch, "GITHUB_OUTPUT": str(output), "GITHUB_STEP_SUMMARY": str(Path(scratch, "summary")),
            "PYTHONDONTWRITEBYTECODE": "1"}
        result = subprocess.run([*SHELLS[shell], str(source)], cwd=root, env=runner | values, capture_output=True, text=True)
        lines = output.read_text().splitlines()
    if result.returncode or not all(re.match(r"[\w-]+=", line) for line in lines):
        raise Unsupported(f"a planning step that exits {result.returncode}: {(result.stderr or result.stdout)[-300:]}")
    return dict(line.split("=", 1) for line in lines)


class Call:
    """One workflow file with its inputs bound."""

    def __init__(self, dispatch, file, trigger, given):
        self.dispatch, self.file = dispatch, file
        if file not in dispatch.workflows:
            raise Unreadable(file, "the workflow directory", file)
        self.document = Document(file, dispatch.workflows[file]).read()
        self.check_keys("the workflow", self.document, WORKFLOW_KEYS, ("on", "jobs"))
        self.jobs = self.document["jobs"]
        self.inputs = self.bind(trigger, given)
        self.ran, self.contexts = {}, {}
        for job, entry in self.jobs.items():
            if "uses" in (entry or {}):
                self.check_keys(job, entry, CALL_KEYS)
            else:
                self.check_keys(job, entry, JOB_KEYS, ("runs-on", "steps"))
            for name in self.needs(job):
                if name not in self.jobs:
                    raise Unreadable(file, job, name)

    def check_keys(self, where, mapping, keys, required=()):
        if not isinstance(mapping, dict):
            raise Unreadable(self.file, where, mapping)
        for key in (*(key for key in mapping if key not in keys), *(key for key in required if key not in mapping)):
            raise Unreadable(self.file, where, key)

    def bind(self, trigger, given):
        events = self.document["on"]
        self.check_keys("on", events, events, (trigger,))
        declared = {event: (events[event] or {}).get("inputs") or {} for event in ("workflow_call", "workflow_dispatch")
                    if event in events}
        # An input of the other trigger exists but is null here.
        values = {name: None for inputs in declared.values() for name in inputs}
        for name in given:
            if name not in declared[trigger]:
                raise Unreadable(self.file, trigger, name)
        for name, spec in declared[trigger].items():
            self.check_keys(name, spec, {"description", "type", "required", "default", "options"}, ("type",))
            if name not in given and spec.get("required"):
                raise Unreadable(self.file, trigger, name)
            value = given.get(name, spec.get("default", False if spec["type"] == "boolean" else ""))
            if spec["type"] not in ("string", "boolean", "choice") or value not in spec.get("options", [value]):
                raise Unreadable(self.file, name, value)
            values[name] = value if spec["type"] == "boolean" or isinstance(value, Unknown) else string(value)
        return values

    def needs(self, job):
        needs = self.jobs[job].get("needs", [])
        return [needs] if isinstance(needs, str) else needs

    def runs(self, job):
        if job not in self.ran:
            context = Context(self, job)
            condition = context.condition(self.jobs[job].get("if", True))
            self.ran[job] = (status_checked(condition) or self.reached(job)) and context.holds(condition)
            if self.ran[job] is None:
                raise Unreadable(self.file, job, self.jobs[job]["if"])
        return self.ran[job]

    def reached(self, job):
        """A skip carries down the whole chain of needs."""
        return all(self.runs(name) and self.reached(name) for name in self.needs(job))

    def output(self, job, name):
        entry = self.jobs[job]
        if name not in entry.get("outputs", {}) or "strategy" in entry:
            raise Unsupported(f"needs.{job}.outputs.{name}")
        if not self.runs(job):
            return None
        if job not in self.contexts:
            self.contexts[job] = Context(self, job, runner=Context(self, job).text(entry["runs-on"]))
            self.steps(self.contexts[job])
        value = self.contexts[job].value(entry["outputs"][name])
        return value if isinstance(value, Unknown) else string(value)

    def matrices(self, job):
        if "strategy" not in self.jobs[job]:
            return [None]
        strategy = self.jobs[job]["strategy"]
        self.check_keys(job, strategy, {"fail-fast", "matrix"}, ("matrix",))
        matrix = Context(self, job).value(strategy["matrix"])
        if not isinstance(matrix, dict):
            raise Unreadable(self.file, job, strategy["matrix"])
        if "include" in matrix or "exclude" in matrix:
            self.check_keys(job, matrix, {"include"})
        rows = matrix.get("include")
        if "include" not in matrix and all(isinstance(values, list) for values in matrix.values()):
            rows = [dict(zip(matrix, values)) for values in itertools.product(*matrix.values())]
        if not isinstance(rows, list) or not rows or not all(isinstance(row, dict) for row in rows):
            raise Unreadable(self.file, job, strategy["matrix"])
        return rows

    def display(self, context):
        job, matrix = context.job, context.matrix
        name = self.jobs[job].get("name")
        if name is None:
            values = [context.attempt(string, value) for value in (matrix or {}).values()]
            name = f"{job} ({', '.join(values)})" if values else job
            # GitHub shortens a generated name past this length, and no run has shown how.
            if len(name) > 100:
                raise Unreadable(self.file, job, name)
            return name
        if matrix is not None and "matrix." not in name:
            raise Unreadable(self.file, job, name)
        return context.text(name)

    def steps(self, context):
        steps, uploads = [], []
        for step in self.jobs[context.job]["steps"]:
            self.check_keys(context.job, step, STEP_KEYS, () if "uses" in step else ("run",))
            context.step = step
            runs = context.holds(context.condition(step.get("if", True)))
            action = step.get("uses", "")
            name = step.get("name") or "Run " + (action or step["run"].strip().split("\n")[0])
            steps.append(Step(context.text(name), runs))
            if action.startswith("actions/upload-artifact@") and runs is not False:
                given = step.get("with") or {}
                self.check_keys(context.job, given, given, ("name",))
                archive = context.value(given["name"])
                uploads.append(None if isinstance(archive, Unknown) else context.attempt(string, archive))
            if "id" in step:
                context.steps[step["id"]] = step, runs
        return tuple(steps), tuple(uploads)

    def expand(self, prefix=""):
        for job, entry in self.jobs.items():
            if not self.runs(job):
                continue
            for matrix in self.matrices(job):
                context = Context(self, job, matrix)
                name = prefix + self.display(context)
                if "uses" in entry:
                    local, file = os.path.split(entry["uses"])
                    if local != "./.github/workflows":
                        raise Unreadable(self.file, job, entry["uses"])
                    given = context.value(entry.get("with", {}))
                    yield from Call(self.dispatch, file, "workflow_call", given).expand(name + " / ")
                else:
                    context.runner = context.text(entry["runs-on"])
                    yield Job(name, context.runner, *self.steps(context))


@dataclass(frozen=True)
class Dispatch:
    """Workflow texts by file name, where their scripts run, and the steps whose outputs are known before the run."""
    workflows: dict
    root: Path
    planned: dict

    def jobs(self, file, inputs):
        return list(Call(self, file, "workflow_dispatch", inputs).expand())
