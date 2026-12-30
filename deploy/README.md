# Deploying webhookrouter

QA runs the published DLLs under systemd on office-server (below). Prod runs as a Docker container: see [Prod (Docker)](#prod-docker).

The app runs as root under systemd, listens on `127.0.0.1:5180`, and sits behind nginx. It needs a reachable Redis, which Hangfire uses for job storage under the `webhookrouter:hangfire:` key prefix.

## First install

```bash
# 1. Publish and copy the build.
dotnet publish WebhookRouter -c Release -o out
sudo mkdir -p /var/dotnet/webhook-router
sudo cp -r out/* /var/dotnet/webhook-router/

# 2. Secrets (the webhook secret and Redis). Routes live in appsettings.json.
sudo mkdir -p /etc/webhookrouter
sudo cp deploy/webhookrouter.env.example /etc/webhookrouter/webhookrouter.env
sudo nano /etc/webhookrouter/webhookrouter.env
sudo chmod 600 /etc/webhookrouter/webhookrouter.env

# 3. Install the service.
sudo cp deploy/webhookrouter.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now webhookrouter
sudo systemctl status webhookrouter
curl http://127.0.0.1:5180/v1/api/health

# 4. nginx.
sudo cp deploy/webhook-router /etc/nginx/sites-available/webhook-router
sudo ln -s /etc/nginx/sites-available/webhook-router /etc/nginx/sites-enabled/
sudo nginx -t && sudo systemctl reload nginx
sudo certbot --nginx -d webhookroute.hostinger.bitscollision.net
```

On a distribution without `sites-available`, copy the nginx file to `/etc/nginx/conf.d/webhook-router.conf` instead.

`HyperPay:WebhookSecretEnabled` in appsettings.json is `false` for now, so every webhook goes unread to `Routing:DefaultUrl`. Once you have the secret, put it in the env file and set `HyperPay__WebhookSecretEnabled=true` there, or set the flag in appsettings. While it is `true`, the app refuses to start if `HyperPay__WebhookSecret` is not a 64-character hex key. It also refuses to start if `Routing:DefaultUrl` is not an absolute URL, or if a `Routing:Services` entry is missing its identifier or URL. Check `journalctl -u webhookrouter` for the exact message.

Register `https://webhookroute.hostinger.bitscollision.net/v1/api/webhooks/hyperpay` as the webhook URL in the HyperPay dashboard.

## Updates

```bash
dotnet publish WebhookRouter -c Release -o out
sudo cp -r out/* /var/dotnet/webhook-router/
sudo systemctl restart webhookrouter
```

Jobs that are queued or scheduled for retry stay in Redis across restarts.

## Hangfire dashboard

The dashboard is off unless `Hangfire__DashboardEnabled=true`. Who can open it depends on the credentials in `/etc/webhookrouter/webhookrouter.env`:

- **With `Hangfire__DashboardUsername` and `Hangfire__DashboardPassword` set**, it is served at `https://webhookroute.hostinger.bitscollision.net/hangfire` behind a browser login (HTTP Basic auth). Use a long random password, for example from `openssl rand -base64 24`. Only use it over HTTPS.
- **With both left empty**, only requests from the server itself are allowed. Open an SSH tunnel with `ssh -L 5180:127.0.0.1:5180 <server>`, then go to `http://localhost:5180/hangfire`.

Setting only one of the two stops the app at startup. Restart the service after changing them. Anyone who logs in can also retry and delete jobs.

## Prod (Docker)

Prod runs the image `registry.bitscollision.net/webhook-router-prod:latest` with Docker Compose under a systemd unit, the same way manami and leadcrm run. The files are in `deploy/prod/`. The Shazam Deployer target `webhook-router / prod` does steps 1 and 4.

```bash
# 1. On your PC: build and push the image.
docker build -t registry.bitscollision.net/webhook-router-prod:latest WebhookRouter
docker push registry.bitscollision.net/webhook-router-prod:latest

# 2. First install, on the prod server.
mkdir -p /var/dotnet/webhook-router && cd /var/dotnet/webhook-router
#    copy in: deploy/prod/docker-compose.yaml, deploy/prod/env.example as .env,
#    and an appsettings.json with the prod routes and HyperPay secret (start from WebhookRouter/appsettings.json)
chmod 600 .env
chown 1654:1654 appsettings.json && chmod 400 appsettings.json   # the container runs as uid 1654; the file holds the secret
cp /path/to/deploy/prod/webhookrouter-prod.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now webhookrouter-prod
curl http://127.0.0.1:5180/v1/api/health

# 3. nginx: as above, using deploy/webhook-router with the prod domain.

# 4. Updates: push a new image (step 1), then on the server
systemctl restart webhookrouter-prod      # pulls :latest before starting
```

- **Settings:** the server's `appsettings.json` is mounted over the one in the image, so routes and the secret live only on the server and a new image never overwrites them. `.env` values override it.
- **Network:** the container uses the host network, so `localhost` in routes and in the Redis connection string means the server itself.
- **Container:** read-only filesystem, runs as the non-root `app` user (uid 1654), 512 MB memory limit, logs capped at 3 × 10 MB. Logs: `journalctl -u webhookrouter-prod` or `docker compose logs -f`.
