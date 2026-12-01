#!/usr/bin/env bash
# Run once on every Ubuntu 24.04 EC2 instance (gateway, infra, and load generator)
# inside a single AZ / single public subnet (private IPs between instances, no NAT/ALB).
# Usage: sudo bash deploy/aws/bootstrap-common.sh
set -euo pipefail

echo "[1/5] Installing Docker, chrony (NTP clock sync), and utilities..."
apt-get update -y
apt-get install -y ca-certificates curl gnupg chrony jq htop

if ! command -v docker >/dev/null 2>&1; then
  curl -fsSL https://get.docker.com | sh
  usermod -aG docker "${SUDO_USER:-ubuntu}" || true
fi

echo "[2/5] Applying kernel sysctl tuning for 30K+ WebSockets..."
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cp "${SCRIPT_DIR}/../sysctl.conf" /etc/sysctl.d/99-chat.conf
sysctl --system

echo "[3/5] Raising file descriptor limits (ulimit -n >= 200000)..."
cat >/etc/security/limits.d/99-chat.conf <<'EOF'
* soft nofile 200000
* hard nofile 200000
root soft nofile 200000
root hard nofile 200000
EOF

mkdir -p /etc/systemd/system/docker.service.d
cat >/etc/systemd/system/docker.service.d/limits.conf <<'EOF'
[Service]
LimitNOFILE=200000
EOF

systemctl daemon-reload
systemctl restart docker

echo "[4/5] Verifying chrony clock sync (required for cross-machine latency measurements)..."
systemctl enable --now chrony
chronyc tracking || true

echo "[5/5] Bootstrap complete. Log out and back in (or run 'newgrp docker') before starting containers."
