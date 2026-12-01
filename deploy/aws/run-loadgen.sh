#!/usr/bin/env bash
# Runs Chat.LoadGenerator on a load-generator EC2 instance against the 3 private gateway IPs.
# Requires .NET 10 SDK installed on the load-gen host (or build self-contained binary and copy it).
# Usage:
#   TARGETS="http://10.0.1.21:8080,http://10.0.1.22:8080,http://10.0.1.23:8080" \
#   SCENARIO=mixed DM_PAIRS=2500 DM_RATE=2000 LISTENERS=10000 POSTERS=5 POST_RATE=10 \
#   bash deploy/aws/run-loadgen.sh
set -euo pipefail

TARGETS="${TARGETS:?Set TARGETS (comma-separated private gateway URLs)}"
SCENARIO="${SCENARIO:-mixed}"
DM_PAIRS="${DM_PAIRS:-1000}"
DM_RATE="${DM_RATE:-1000}"
LISTENERS="${LISTENERS:-10000}"
POSTERS="${POSTERS:-5}"
POST_RATE="${POST_RATE:-10}"
RAMP_PER_SEC="${RAMP_PER_SEC:-500}"
DURATION="${DURATION:-60}"
SAME_PROCESS="${SAME_PROCESS:-true}"
RESET="${RESET:-false}"

ulimit -n 200000 || true
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

dotnet run --project "${REPO_ROOT}/tools/Chat.LoadGenerator" -c Release -- \
  --target "${TARGETS}" \
  --scenario "${SCENARIO}" \
  --dm-pairs "${DM_PAIRS}" \
  --dm-rate "${DM_RATE}" \
  --channel-listeners "${LISTENERS}" \
  --posters "${POSTERS}" \
  --post-rate "${POST_RATE}" \
  --ramp-per-sec "${RAMP_PER_SEC}" \
  --duration "${DURATION}" \
  --same-process "${SAME_PROCESS}" \
  --reset "${RESET}" \
  --results-dir "${REPO_ROOT}/results"
