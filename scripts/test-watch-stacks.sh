#!/usr/bin/env bash
# Runs next to "dotnet test" (started in the background by the macOS test step): after WAIT seconds, and then every EVERY seconds, it writes the
# managed stacks of every running test host (dotnet-stack, over the diagnostics port - works on macOS, where dotnet-dump cannot read the hang dump)
# to <folder>/stacks-<pid>-<n>.txt. The step after the tests prints them when the tests failed. Usage: scripts/test-watch-stacks.sh <folder> [WAIT] [EVERY]
set -uo pipefail
folder="${1:-TestResults/stacks}"
wait_for="${2:-240}"
every="${3:-90}"
mkdir -p "$folder"
tools="${RUNNER_TEMP:-${TMPDIR:-/tmp}}/dotnet-stack-tool"
dotnet tool install dotnet-stack --tool-path "$tools" >/dev/null 2>&1 || true
sleep "$wait_for"
n=0
while true; do
  n=$((n + 1))
  for pid in $(pgrep -f 'testhost' 2>/dev/null); do
    "$tools/dotnet-stack" report -p "$pid" > "$folder/stacks-$pid-$n.txt" 2>&1 || true
  done
  sleep "$every"
done
