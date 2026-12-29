#!/bin/sh
# Print this machine's processor to the log, or say that it is unavailable. Never fails the calling step.
# Runs a copy outside the repository, whose build settings would add a Debug build of the analyzers.
work=
if ! {
  work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/processor-facts.XXXXXX") &&
    cp "$(dirname -- "$0")/processor-facts.cs" "$work/processor-facts.cs" &&
    dotnet run --file "$work/processor-facts.cs" --verbosity quiet
}; then
  echo 'Vulkan processor unavailable'
fi
[ -z "$work" ] || rm -rf -- "$work" || true
