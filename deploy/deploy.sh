#!/bin/bash
# =============================================================================
# Deploy script — builds and starts the platform
# Run from the deploy/ directory
# =============================================================================

set -euo pipefail

APP_DIR="$(cd "$(dirname "$0")/.." && pwd)"
DEPLOY_DIR="$APP_DIR/deploy"

echo "=== Deploying Terraform Platform ==="
echo "App directory: $APP_DIR"
echo ""

# Load environment
if [ -f /opt/terraform-platform/.env ]; then
    export $(cat /opt/terraform-platform/.env | grep -v '^#' | xargs)
fi

# 1. Build frontend
echo "[1/4] Building frontend..."
cd "$APP_DIR/packages/frontend"
npm ci --production=false
VITE_API_BASE_URL="" npm run build
echo "✓ Frontend built"

# 2. Copy frontend dist to deploy location
echo "[2/4] Copying frontend build..."
sudo mkdir -p /opt/terraform-platform/frontend
sudo cp -r "$APP_DIR/packages/frontend/dist/"* /opt/terraform-platform/frontend/
echo "✓ Frontend copied"

# 3. Update nginx to serve from correct path
echo "[3/4] Building and starting containers..."
cd "$DEPLOY_DIR"

# Update docker-compose to mount the frontend dist
cat > docker-compose.override.yml << EOF
version: "3.8"
services:
  frontend:
    volumes:
      - /opt/terraform-platform/frontend:/usr/share/nginx/html:ro
      - ./nginx.conf:/etc/nginx/conf.d/default.conf:ro
EOF

# Build and start
docker compose -f docker-compose.prod.yml -f docker-compose.override.yml build api
docker compose -f docker-compose.prod.yml -f docker-compose.override.yml up -d

echo "✓ Containers started"

# 4. Wait for health check
echo "[4/4] Waiting for services to be ready..."
sleep 10

for i in {1..30}; do
    if curl -sf http://localhost:5000/api/v1/health > /dev/null 2>&1; then
        echo "✓ API is healthy"
        break
    fi
    echo "  Waiting... ($i/30)"
    sleep 2
done

echo ""
echo "=== Deployment Complete ==="
echo ""
echo "Services:"
echo "  Frontend: http://$(curl -s http://169.254.169.254/latest/meta-data/public-ipv4 2>/dev/null || echo 'YOUR_IP'):80"
echo "  API:      http://localhost:5000 (proxied through Nginx)"
echo "  Database: localhost:5432 (internal only)"
echo "  Redis:    localhost:6379 (internal only)"
echo ""
echo "Logs:  docker compose -f docker-compose.prod.yml logs -f"
echo "Stop:  docker compose -f docker-compose.prod.yml down"
echo "Start: docker compose -f docker-compose.prod.yml up -d"
