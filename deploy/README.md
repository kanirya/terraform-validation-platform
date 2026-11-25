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
curl -sSL https://raw.githubusercontent.com/YOUR_REPO/main/deploy/setup.sh | bash
```
Or manually:
```bash
git clone https://github.com/YOUR_REPO.git /opt/terraform-platform/app
cd /opt/terraform-platform/app/deploy
chmod +x setup.sh deploy.sh
./setup.sh
```

### 6. Configure
```bash
nano /opt/terraform-platform/.env
```
Set:
- `DB_PASSWORD` — strong random password
- `OPENAI_API_KEY` — your OpenAI key (optional, for AI features)

### 7. Deploy
```bash
# Log out and back in (for docker group), then:
cd /opt/terraform-platform/app/deploy
./deploy.sh
```

### 8. Access
Open `http://YOUR_STATIC_IP` in your browser.

---

## SSL/HTTPS (Optional but recommended)

After deployment, add free SSL with Let's Encrypt:

```bash
sudo apt-get install -y certbot python3-certbot-nginx
sudo certbot --nginx -d your-domain.com
```

---

## Architecture on Lightsail

```
┌──────────────────────────────────────────────┐
│          Lightsail Instance ($20/mo)          │
│          Ubuntu 22.04, 4GB RAM               │
│                                              │
│  ┌─────────┐  ┌──────────┐  ┌────────────┐ │
│  │  Nginx  │  │ .NET API │  │ PostgreSQL │ │
│  │  :80    │→ │  :5000   │  │  :5432     │ │
│  │  :443   │  │ +Workers │  │            │ │
│  └─────────┘  └──────────┘  └────────────┘ │
│                                              │
│  ┌───────────────┐  ┌─────────────────────┐ │
│  │  Redis :6379  │  │  /data/workspaces   │ │
│  │  (cache+queue)│  │  (terraform state)  │ │
│  └───────────────┘  └─────────────────────┘ │
└──────────────────────────────────────────────┘
```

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

Compare to Terraform Cloud: **$1,750/month** for 50 users.
**You save $1,728/month ($20,736/year)**.
