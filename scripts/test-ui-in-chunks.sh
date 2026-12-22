#!/usr/bin/env bash
# Runs the tests of one project in chunks, each chunk in a test host of its own: the headless UI tests get slower the longer one host
# runs (a start page late in the run takes 10 times as long as alone, on a hosted Windows runner up to ten minutes for one test), so a
# long run looked like a hang to the blame collector. Every chunk starts fresh; a hang is still stopped and dumped (results in <results>).
# Usage: scripts/test-ui-in-chunks.sh <project> <tests per chunk> <results> [more dotnet test arguments...]
# Locally (Debug build): TEST_CONFIGURATION=Debug scripts/test-ui-in-chunks.sh tests/MatDesk.UiTests 12 TestResults
# - the way to run the UI tests on a developer PC too: all in one host grew to over 20 GB of RAM (20.12.2026, MemoryGuard.cs).
set -uo pipefail
export DOTNET_CLI_UI_LANGUAGE=en VSLANG=1033
configuration="${TEST_CONFIGURATION:-Release}"

project="$1"
size="$2"
results="$3"
shift 3

names=$(dotnet test "$project" -c "$configuration" --no-build --list-tests 2>/dev/null \
  | sed -n '/The following Tests are available:/,$p' | tail -n +2 \
  | sed -e 's/^[[:space:]]*//' -e 's/(.*$//' | grep -E '^[A-Za-z_][A-Za-z0-9_.]*$' | sort -u)
total=$(printf '%s\n' "$names" | grep -c . || true)
if [ "$total" -eq 0 ]; then
  echo "no tests listed in $project"
  exit 1
fi

echo "$total tests in $project, $size per test host"
status=0
chunk=0
batch=()
run_batch() {
  chunk=$((chunk + 1))
  local filter
  filter=$(printf 'FullyQualifiedName=%s|' "${batch[@]}")
  filter="${filter%|}"
  echo "== chunk $chunk: ${#batch[@]} tests"
  dotnet test "$project" -c "$configuration" --no-build --filter "$filter" --results-directory "$results" "$@" || status=1
  batch=()
}

while IFS= read -r name; do
  [ -n "$name" ] || continue
  batch+=("$name")
  if [ ${#batch[@]} -ge "$size" ]; then
    run_batch "$@"
  fi
done <<< "$names"
if [ ${#batch[@]} -gt 0 ]; then
  run_batch "$@"
fi

exit $status
