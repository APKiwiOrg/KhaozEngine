"""Put several faults into one copy of a C++ source, each behind a guard."""

from dataclasses import dataclass
import re


LITERAL_OR_COMMENT = re.compile(
    r"""//[^\n]*|/\*.*?\*/"""
    r"""|(?:u8|[uUL])?R"(?P<mark>[^()\\\s]*)\(.*?\)(?P=mark)\""""
    r"""|(?<![\w'])\d(?:'?[\w.])*"""
    r"""|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'"""
    r"""|^[ \t]*\#(?:\\\n|[^\n])*""", re.S | re.M)
ATTRIBUTE = re.compile(r"\[\[.*?\]\]|\b(?:alignas|__attribute__)\s*\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)", re.S)
CLASS_HEAD = re.compile(r"\b(?:class|struct|union)\b[^()=]*$")
NAMESPACE_HEAD = re.compile(r"(?:\bnamespace\b[^()=]*|\bextern\s*)$")
FUNCTION_TAIL = re.compile(
    r"\)\s*(?:(?:const|volatile|override|final|try|noexcept(?:\s*\([^{}]*\))?|&&?|->[^{};=]*)\s*)*$")
CONSTRUCTOR_LIST = re.compile(r"\)\s*(?:noexcept(?:\s*\([^{}]*\))?\s*)?:(?!:)")
REQUIRES_EXPRESSION = re.compile(r"\brequires\s*\([^()]*\)\s*$")
OPERATOR_NAME = re.compile(r"\boperator\s*[^\s\w(]+")


@dataclass(frozen=True)
class Body:
    """The braces of an outermost function body, by position in the source."""

    start: int
    end: int


def blank(text):
    """Return the text with literals, comments and directives as spaces, at the same length."""
    def cover(match):
        found = match[0]
        return found if found[0].isdigit() else re.sub(r"[^\n]", " ", found)

    return LITERAL_OR_COMMENT.sub(cover, text)


def closing_brace(code, start):
    depth = 0
    for position in range(start, len(code)):
        if code[position] == "{":
            depth += 1
        elif code[position] == "}":
            depth -= 1
            if depth == 0:
                return position
    return None


def without_template_head(head):
    head = head.strip()
    while head.startswith("template"):
        depth = 0
        for position, character in enumerate(head):
            depth += (character == "<") - (character == ">")
            if character == ">" and depth == 0:
                head = head[position + 1:].strip()
                break
        else:
            return head
    return head


def assigns(head):
    """Tell whether the head holds an assignment outside its parentheses."""
    depth = 0
    for position, character in enumerate(OPERATOR_NAME.sub("operator", head)):
        depth += (character == "(") - (character == ")")
        if character == "=" and depth == 0:
            return True
    return False


def brace_kind(head):
    """Classify the brace that follows the head: a scope, a function body, one for the compiler too, or a part."""
    head = without_template_head(ATTRIBUTE.sub(" ", head))
    if head.count("(") != head.count(")") or REQUIRES_EXPRESSION.search(head):
        return "part"
    if NAMESPACE_HEAD.search(head) or CLASS_HEAD.search(head) and not re.search(r"\benum\b", head):
        return "scope"
    if "(" not in head or assigns(head):
        return "part"
    if head.rstrip()[-1] not in ")}" if CONSTRUCTOR_LIST.search(head) else not FUNCTION_TAIL.search(head):
        return "part"
    return "constant" if re.search(r"\bconst(?:expr|eval)\b", head) else "function"


def function_bodies(text):
    code = blank(text)
    bodies = []
    head = position = 0
    while position < len(code):
        character = code[position]
        if character in ";}":
            head = position + 1
        elif character == "{":
            kind = brace_kind(code[head:position])
            if kind == "scope":
                head = position + 1
            else:
                end = closing_brace(code, position)
                if end is None:
                    return bodies
                if kind == "function":
                    bodies.append(Body(position, end))
                if kind != "part":
                    head = end + 1
                position = end
        position += 1
    return bodies


def changed_span(fault, text):
    """Return where the fault's text really changes, without the start and the end that old and new share."""
    start = text.index(fault.old)
    end = start + len(fault.old)
    old, new = fault.old, fault.new
    shared = next((at for at, pair in enumerate(zip(old, new)) if pair[0] != pair[1]), min(len(old), len(new)))
    old, new = old[shared:], new[shared:]
    tail = next((at for at, pair in enumerate(zip(reversed(old), reversed(new))) if pair[0] != pair[1]),
                min(len(old), len(new)))
    return start + shared, end - tail


def faulted_body(fault, text, bodies):
    """Return the function body that holds the whole fault and its text with the fault, or None."""
    start, end = changed_span(fault, text)
    body = next((body for body in bodies if body.start < start and end <= body.end), None)
    if body is None:
        return None
    broken = text.replace(fault.old, fault.new)
    broken_end = body.end + len(broken) - len(text)
    if closing_brace(blank(broken), body.start) != broken_end:
        return None
    return body, broken[body.start + 1:broken_end]


def guardable(fault, text):
    return faulted_body(fault, text, function_bodies(text)) is not None


def guarded_source(text, path, faults, numbers, support, diagnose=False):
    """Return the source with every fault behind its guard. Each fault has to be guardable."""
    bodies = function_bodies(text)
    chosen = {}
    for fault in faults:
        body, broken = faulted_body(fault, text, bodies)
        chosen.setdefault(body, []).append((fault, broken))

    def line(position):
        return f'\n#line {text.count(chr(10), 0, position) + 1} "{path}"\n'

    pieces = [f'#include "{support}"', line(0)]
    position = 0
    for body in sorted(chosen, key=lambda body: body.start):
        pieces.append(text[position:body.start + 1])
        for fault, broken in chosen[body]:
            location = f'\n#line 1 "khaoz-break:{fault.name}"\n' if diagnose else line(body.start)
            pieces.append(f"if (khaoz_break::select({numbers[fault.name]})) {{"
                          f"{location}{broken}\n}} else ")
        pieces.extend(("{", line(body.start), text[body.start + 1:body.end], "\n}", line(body.end)))
        position = body.end
    pieces.append(text[position:])
    return "".join(pieces)


def support_header():
    """Return the header that reads the chosen fault once and records that its guard was reached."""
    return f"""#pragma once
#include <cstdio>
#include <cstdlib>
namespace khaoz_break {{
inline int find() {{
    if (const char* path = std::getenv("KHAOZ_NATIVE_BREAK"))
        if (std::FILE* file = std::fopen(path, "r")) {{
            int number = -1;
            const bool valid = std::fscanf(file, "%d", &number) == 1;
            std::fclose(file);
            if (valid)
                return number;
        }}
    return 0;
}}
inline const int chosen = find();
__attribute__((noinline, cold)) inline void reached() {{
    static const bool recorded = [] {{
        if (const char* path = std::getenv("KHAOZ_NATIVE_BREAK_REACHED"))
            if (std::FILE* file = std::fopen(path, "w"))
                std::fclose(file);
        return true;
    }}();
    static_cast<void>(recorded);
}}
inline bool select(int number) {{
    if (chosen == number || chosen == -number)
        reached();
    return chosen == number;
}}
}} // namespace khaoz_break
"""


def broken_guards(output, faults):
    """Return the faults that share a function with the compiler's errors, or all of them when none does."""
    errors = {(match[1], int(match[2])) for match in re.finditer(r"^(.+?):(\d+):\d+: (?:fatal )?error: ", output, re.M)}

    def is_broken(fault):
        text = fault.text()
        body, _ = faulted_body(fault, text, function_bodies(text))
        first, last = (text.count("\n", 0, position) + 1 for position in (body.start, body.end))
        return any(path == f"khaoz-break:{fault.name}" or path == str(fault.source) and first <= line <= last
                   for path, line in errors)

    return [fault for fault in faults if is_broken(fault)] or list(faults)
