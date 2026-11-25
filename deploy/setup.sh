#!/bin/bash
# =============================================================================
# Terraform Validation Platform — Lightsail Setup Script
# Run this on a fresh Ubuntu 22.04 Lightsail instance
# =============================================================================

set -euo pipefail

echo "=== Terraform Platform — Lightsail Setup ==="
echo ""

# 1. Update system
echo "[1/6] Updating system..."
sudo apt-get update -y && sudo apt-get upgrade -y

# 2. Install Docker
echo "[2/6] Installing Docker..."
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER

# 3. Install Docker Compose
echo "[3/6] Installing Docker Compose..."
sudo apt-get install -y docker-compose-plugin

# 4. Install Node.js (for building frontend)
echo "[4/6] Installing Node.js 20..."
curl -fsSL https://deb.nodesource.com/setup_20.x | sudo -E bash -
sudo apt-get install -y nodejs

# 5. Create app directory
echo "[5/6] Setting up application directory..."
sudo mkdir -p /opt/terraform-platform
sudo chown $USER:$USER /opt/terraform-platform

# 6. Create environment file
echo "[6/6] Creating environment file..."
cat > /opt/terraform-platform/.env << 'EOF'
# Database
DB_PASSWORD=your_secure_password_here

# AI (optional — set your API key)
AI_PROVIDER=openai
OPENAI_API_KEY=
ANTHROPIC_API_KEY=
AI_ENABLED=true

# Domain (set your domain or use IP)
DOMAIN=your-domain.com
EOF

echo ""
echo "=== Setup Complete ==="
echo ""
echo "Next steps:"
echo "  1. Edit /opt/terraform-platform/.env with your passwords and API keys"
echo "  2. Clone your repo to /opt/terraform-platform/app"
echo "  3. Run: cd /opt/terraform-platform/app/deploy && ./deploy.sh"
echo ""
echo "NOTE: Log out and back in for docker group to take effect"
