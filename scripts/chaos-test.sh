#!/usr/bin/env bash
# Runs the chaos scenario against a local 3-node Docker Compose cluster and SIGKILLs node2 mid-run.
# Usage: bash scripts/chaos-test.sh
set -euo pipefail

DURATION="${DURATION:-30}"
KILL_AFTER="${KILL_AFTER:-10}"
TARGETS="http://localhost:5001,http://localhost:5002,http://localhost:5003"

docker compose up --build -d
for port in 5001 5002 5003; do
  until curl -fsS "http://localhost:${port}/health/ready" >/dev/null 2>&1; do
    sleep 1
  done
done

(
  sleep "${KILL_AFTER}"
  echo "[chaos] Killing node2 (SIGKILL)..."
  docker compose kill node2
) &
KILL_PID=$!

trap 'wait "${KILL_PID}" 2>/dev/null || true; docker compose up -d node2 >/dev/null 2>&1 || true' EXIT

dotnet run --project tools/Chat.LoadGenerator -c Release -- \
  --target "${TARGETS}" \
  --scenario chaos \
  --dm-pairs 40 \
  --dm-rate 160 \
  --posters 5 \
  --channel-listeners 200 \
  --post-rate 15 \
  --ramp-per-sec 200 \
  --duration "${DURATION}" \
  --reset true
