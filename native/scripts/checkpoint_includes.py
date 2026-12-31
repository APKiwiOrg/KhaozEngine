"""Read literal include directives without evaluating preprocessor conditions."""

import re

SPLICE = re.compile(r"\\[ \t]*\n")
TRIVIA = re.compile(r'//[^\n]*|/\*.*?\*/|\b(?:u8|u|U|L)?R"(?P<delimiter>[^ ()\\\s]{0,16})\(.*?\)(?P=delimiter)"'
                    r'|"(?:[^"\\\n]|\\.)*"|(?<![\w\x27])\x27(?:[^\x27\\\n]|\\.)*\x27', re.S)
DIRECTIVE = re.compile(r"^[ \t\v\f]*(?:#|%:)[ \t\v\f]*(?:include(?:_next)?|import|embed)\b[^\n]*"
                       r"|\b__has_include(?:_next)?\b", re.M)
ORDINARY = re.compile(r'^[ \t]*#[ \t]*include[ \t]*(?:"([^"\n]+)"|<([^>\n]+)>)')


def literal_includes(path, data):
    """Yield the names and quoting of the directives the identity can follow."""
    text = data.decode("utf-8-sig", errors="surrogateescape").replace("\r\n", "\n").replace("\r", "\n")
    # Whether a trigraph is a line splice or plain text depends on the dialect.
    if "??/" in text or "??=" in text:
        raise ValueError(f"{path} holds a trigraph, which can hide or make an include. Write the character itself.")
    splices = []
    removed = 0
    for match in SPLICE.finditer(text):
        splices.append(match.start() - removed)
        removed += match.end() - match.start()
    text = SPLICE.sub("", text)
    # A block comment is one space even when it spans lines. Keep offsets for the diagnostic and literal check.
    masked = TRIVIA.sub(lambda match: (" " if match[0].startswith(("//", "/*")) else "\x01") * len(match[0]), text)
    for directive in DIRECTIVE.finditer(masked):
        line = text[directive.start():directive.end()]
        include = ORDINARY.match(line)
        if (include is None or masked[directive.start() + include.end():directive.end()].strip()
                or any(directive.start() <= splice <= directive.end() for splice in splices)):
            raise ValueError(f"{path}: the checkpoint identity cannot follow `{line.strip()}`. "
                             'Name the file itself, as in #include "file.hpp".')
        yield include[1] or include[2], include[1] is not None
