#!/bin/sh
# A lock that a stopped maintenance run left behind is named at the start of a session, a fresh one is not.
set -eu
script=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)/session-context.sh
folder=$(mktemp -d)
trap 'rm -rf "$folder"' EXIT
cd "$folder"
git init -q .
lock=.git/objects/maintenance.lock
says() { bash "$script" | jq -e '.hookSpecificOutput.additionalContext | test("GIT HAS NOT TIDIED UP since 2020-02-03.*maintenance[.]lock")' > /dev/null; }

if says; then echo "session-context.test: it warned without a lock" >&2; exit 1; fi
touch "$lock"
if says; then echo "session-context.test: it warned about a lock that can still have its owner" >&2; exit 1; fi
touch -t 202002031200 "$lock"
says || { echo "session-context.test: it kept silent about an old lock" >&2; exit 1; }
bash "$script" | jq -e '.hookSpecificOutput.additionalContext | test("git worktrees:")' > /dev/null
echo "session-context.test: ok"
