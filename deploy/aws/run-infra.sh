#!/usr/bin/env bash
# Runs Redis 7 (in-memory only) and PostgreSQL 16 on the dedicated infra EC2 instance.
# Uses --network host so gateway nodes connect directly via this instance's private IP.
# Usage: bash deploy/aws/run-infra.sh
set -euo pipefail

POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-chat_bench_pass}"

docker rm -f chat-redis chat-postgres >/dev/null 2>&1 || true

echo "Starting Redis 7 (persistence disabled, host network)..."
docker run -d \
  --name chat-redis \
  --restart unless-stopped \
  --network host \
  --ulimit nofile=200000:200000 \
  redis:7-alpine \
  redis-server --save "" --appendonly no --protected-mode no --maxclients 50000

echo "Starting PostgreSQL 16 (host network)..."
docker run -d \
  --name chat-postgres \
  --restart unless-stopped \
  --network host \
  -e POSTGRES_DB=chat \
  -e POSTGRES_USER=chat \
  -e POSTGRES_PASSWORD="${POSTGRES_PASSWORD}" \
  postgres:16-alpine \
  postgres -c max_connections=300 -c shared_buffers=1GB -c work_mem=16MB

echo "Infra started. Private IP for gateway nodes:"
hostname -I | awk '{print $1}'
