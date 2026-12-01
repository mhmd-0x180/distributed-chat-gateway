#!/usr/bin/env bash
# Builds and runs one Chat.Api gateway container on a c6i.xlarge EC2 instance.
# Usage:
#   NODE_ID=node-1 INFRA_IP=10.0.1.10 ROUTING_MODE=Custom bash deploy/aws/run-gateway.sh
set -euo pipefail

NODE_ID="${NODE_ID:?Set NODE_ID (e.g. node-1, node-2, node-3)}"
INFRA_IP="${INFRA_IP:?Set INFRA_IP (private IP of the Redis+Postgres EC2 instance)}"
ROUTING_MODE="${ROUTING_MODE:-Custom}"
POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-chat_bench_pass}"
JWT_SIGNING_KEY="${JWT_SIGNING_KEY:-dev-only-super-secret-signing-key-at-least-32-bytes-long}"
OTEL_CONSOLE_EXPORTER="${OTEL_CONSOLE_EXPORTER:-false}"

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

echo "Building chat-gateway image from ${REPO_ROOT}..."
docker build -t chat-gateway:latest -f "${REPO_ROOT}/src/Chat.Api/Dockerfile" "${REPO_ROOT}"

docker rm -f "chat-${NODE_ID}" >/dev/null 2>&1 || true

echo "Starting chat-${NODE_ID} (ROUTING_MODE=${ROUTING_MODE}, INFRA_IP=${INFRA_IP})..."
docker run -d \
  --name "chat-${NODE_ID}" \
  --restart unless-stopped \
  --network host \
  --ulimit nofile=200000:200000 \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e ENABLE_DEV_ENDPOINTS=true \
  -e ASPNETCORE_URLS=http://0.0.0.0:8080 \
  -e NODE_ID="${NODE_ID}" \
  -e ROUTING_MODE="${ROUTING_MODE}" \
  -e OTEL_CONSOLE_EXPORTER="${OTEL_CONSOLE_EXPORTER}" \
  -e REDIS_CONNECTION="${INFRA_IP}:6379,abortConnect=false" \
  -e POSTGRES_CONNECTION="Host=${INFRA_IP};Port=5432;Database=chat;Username=chat;Password=${POSTGRES_PASSWORD}" \
  -e JWT_SIGNING_KEY="${JWT_SIGNING_KEY}" \
  chat-gateway:latest

sleep 3
curl -fsS http://127.0.0.1:8080/health && echo ""
