#!/bin/bash
# =============================================================================
# Terraform Validation Platform — Lightsail Setup Script
# Run this on a fresh Ubuntu 22.04 Lightsail instance
# =============================================================================

set -euo pipefail

echo "=== Terraform Platform — Lightsail Setup ==="
echo ""

# 1. Update system
echo "[1/7] Updating system..."
sudo apt-get update -y && sudo apt-get upgrade -y

# 2. Install Docker
echo "[2/7] Installing Docker..."
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER

# 3. Install Docker Compose
echo "[3/7] Installing Docker Compose..."
sudo apt-get install -y docker-compose-plugin openssl

# 4. Install Node.js (for building frontend)
echo "[4/7] Installing Node.js 20..."
curl -fsSL https://deb.nodesource.com/setup_20.x | sudo -E bash -
sudo apt-get install -y nodejs

# 5. Create app directories. The work folder holds Terraform working copies and is mounted at the
#    same path in the API container (runner containers bind-mount it by host path).
echo "[5/7] Setting up application directories..."
sudo mkdir -p /opt/terraform-platform/work
sudo chown -R $USER:$USER /opt/terraform-platform
# The API container runs as a non-root user; let it write working copies.
sudo chmod 777 /opt/terraform-platform/work

# 6. Pull the default Terraform runner image
echo "[6/7] Pulling the Terraform runner image..."
sudo docker pull hashicorp/terraform:1.9.8

# 7. Create the environment file with generated secrets (never overwrite an existing one)
echo "[7/7] Creating environment file..."
ENV_FILE=/opt/terraform-platform/.env
if [ -f "$ENV_FILE" ]; then
  echo "  $ENV_FILE already exists; leaving it unchanged."
else
  umask 077
  DB_PASSWORD=$(openssl rand -hex 24)
  cat > "$ENV_FILE" << EOF
# Database superuser. The API connects as DB_APP_USER.
DB_PASSWORD=${DB_PASSWORD}
DB_APP_USER=platform
DB_APP_PASSWORD=${DB_PASSWORD}
# Non-superuser role created on first start. To let PostgreSQL enforce tenant isolation (row-level
# security), set DB_APP_USER=platform_app and DB_APP_PASSWORD to this value.
PLATFORM_APP_PASSWORD=$(openssl rand -hex 24)

# Redis
REDIS_PASSWORD=$(openssl rand -hex 24)

# JWT signing key (at least 32 bytes)
JWT_SECRET=$(openssl rand -hex 32)

# Group id of the docker socket, so the API can start runner containers
DOCKER_GID=$(getent group docker | cut -d: -f3)

# Plan-only by default. Set to true only if this platform may change real AWS infrastructure.
ALLOW_REAL_AWS_APPLY=false

# Public URL of the UI (for CORS), e.g. https://your-domain.com
CORS_ORIGIN=http://localhost

# AI (optional — set your API key)
AI_PROVIDER=openai
OPENAI_API_KEY=
ANTHROPIC_API_KEY=
AI_ENABLED=true
EOF
  echo "  Created $ENV_FILE with generated secrets (readable only by $USER)."
fi

echo ""
echo "=== Setup Complete ==="
echo ""
echo "Next steps:"
echo "  1. Review /opt/terraform-platform/.env (AI keys, CORS_ORIGIN, ALLOW_REAL_AWS_APPLY)"
echo "  2. Configure the Terraform environments (see deploy/README.md)"
echo "  3. Clone your repo to /opt/terraform-platform/app"
echo "  4. Run: cd /opt/terraform-platform/app/deploy && ./deploy.sh"
echo ""
echo "NOTE: Log out and back in for docker group to take effect"
