# Deployment Guide — AWS Lightsail ($20/month)

## Prerequisites
- AWS account
- Domain name (optional, can use IP)
- Git repository with this codebase

## Quick Start

### 1. Create Lightsail Instance
- Go to [AWS Lightsail Console](https://lightsail.aws.amazon.com/)
- Click **Create instance**
- Choose: **Linux/Unix** → **Ubuntu 22.04 LTS**
- Plan: **$20/month** (4GB RAM, 2 vCPU, 80GB SSD)
- Name: `terraform-platform`
- Click **Create**

### 2. Attach Static IP
- Go to **Networking** tab → **Create static IP** → Attach to instance
- Note the IP address

### 3. Open Ports
- Go to **Networking** tab → **Firewall**
- Add rules: HTTP (80), HTTPS (443), Custom (22 for SSH)

### 4. SSH into Instance
```bash
ssh -i ~/.ssh/your-key.pem ubuntu@YOUR_STATIC_IP
```

### 5. Run Setup Script
```bash
git clone https://github.com/YOUR_REPO.git /opt/terraform-platform/app
cd /opt/terraform-platform/app/deploy
chmod +x setup.sh deploy.sh postgres-init/*.sh
./setup.sh
```

`setup.sh` installs Docker and Node.js, pulls the Terraform runner image, and creates
`/opt/terraform-platform/.env` with generated passwords and a JWT signing key. It never
overwrites an existing `.env`.

### 6. Configure
```bash
nano /opt/terraform-platform/.env
```

| Setting | Meaning |
|---|---|
| `DB_PASSWORD`, `DB_APP_PASSWORD`, `REDIS_PASSWORD`, `JWT_SECRET` | Generated. The API refuses to start without `JWT_SECRET`. |
| `DB_APP_USER` | Database role the API uses. `platform` by default. Set it to `platform_app` (and `DB_APP_PASSWORD` to `PLATFORM_APP_PASSWORD`) to have PostgreSQL enforce tenant isolation with row-level security as well. |
| `DOCKER_GID` | Group id of the Docker socket, so the API can start Terraform runner containers. |
| `ALLOW_REAL_AWS_APPLY` | `false` by default: the platform only plans against real AWS, and apply/destroy requests are refused and recorded as security alerts. Set to `true` only if this platform may change real infrastructure. |
| `CORS_ORIGIN` | Public URL of the UI, for example `https://your-domain.com`. |
| `OPENAI_API_KEY` / `ANTHROPIC_API_KEY` | Optional, for the AI assistant and the infrastructure agent. |
| `AGENT_PROVIDER` / `AGENT_API_KEY` / `AGENT_MODEL` / `AGENT_BASE_URL` | Optional: a separate model for the infrastructure agent (see `docs/ai-agent.md`). |

**Terraform environments.** Runs need the `dev`/`qa`/`staging`/`prod` environments (AWS account
id, IAM role to assume, state bucket and lock table). Put them in
`deploy/appsettings.Production.json` and mount it into the `api` container, using the
`Platform:Environments` and `Platform:AwsAccounts` sections from
`src/TerraformValidation.Api/appsettings.Development.json` as the template. Without them every run
is rejected with "unknown environment".

**Static analysis.** TFLint and Checkov are not in the API image. When they are missing, runs
continue and the report says the scan was skipped (it is never shown as clean). Install them in the
image, or set `Platform__StaticAnalysis__RequireTools=true` to fail runs instead.

### 7. Deploy
```bash
# Log out and back in (for docker group), then:
cd /opt/terraform-platform/app/deploy
./deploy.sh
```

On first start the API applies the database migrations (tables, indexes, row-level-security
policies). Set `Platform__ApplyMigrationsOnStartup=false` if you run migrations separately.

### 8. Access
Open `http://YOUR_STATIC_IP` in your browser.

---

## SSL/HTTPS (recommended)

The bundled Nginx container listens on port 80 only. Terminate HTTPS in front of it, for example
with a host-level Nginx or Caddy and a Let's Encrypt certificate, or a Lightsail load balancer.
With certbot on the host:

```bash
sudo apt-get install -y certbot python3-certbot-nginx
sudo certbot --nginx -d your-domain.com
```

---

## Architecture on Lightsail

```
┌──────────────────────────────────────────────────────┐
│               Lightsail Instance ($20/mo)            │
│               Ubuntu 22.04, 4GB RAM                  │
│                                                      │
│  ┌─────────┐  ┌──────────┐  ┌────────────┐           │
│  │  Nginx  │  │ .NET API │  │ PostgreSQL │           │
│  │  :80    │→ │  :5000   │  │  :5432     │           │
│  │         │  │ +Workers │  │            │           │
│  └─────────┘  └────┬─────┘  └────────────┘           │
│                    │ Docker socket                   │
│  ┌───────────────┐ │ ┌─────────────────────────────┐ │
│  │  Redis :6379  │ └→│ Terraform runner containers │ │
│  │ (queue+locks) │   │ /opt/terraform-platform/work│ │
│  └───────────────┘   └─────────────────────────────┘ │
└──────────────────────────────────────────────────────┘
```

The API needs the Docker socket to start runner containers. Access to the socket is equivalent to
root on the host, so keep the server dedicated to the platform.

---

## Maintenance

### View logs
```bash
cd /opt/terraform-platform/app/deploy
docker compose -f docker-compose.prod.yml logs -f api
docker compose -f docker-compose.prod.yml logs -f postgres
```

### Restart
```bash
docker compose -f docker-compose.prod.yml restart api
```

### Update
```bash
cd /opt/terraform-platform/app
git pull
cd deploy
./deploy.sh
```

### Backup database
```bash
docker exec $(docker ps -qf "name=postgres") pg_dump -U platform platformdb > backup_$(date +%Y%m%d).sql
```

---

## Cost Breakdown

| What | Monthly |
|------|---------|
| Lightsail 4GB instance | $20 |
| Static IP (attached) | $0 |
| 3TB data transfer | $0 (included) |
| Snapshots (backups) | $2 |
| **Total** | **$22/month** |

Lightsail prices change; check the current price list before relying on these figures.
