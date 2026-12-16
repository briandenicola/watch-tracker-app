# Deployment and recovery

The container persists its SQLite database in `/app/data` and uploaded images
in `/app/uploads`. Back up both volumes before deploying any version that
contains an EF Core migration.

## Upload layout

Uploads are stored per owner in `/app/uploads/{userId}/`, and the database
records that path (`{userId}/{fileName}`) for watch images and profile images.
On startup the API moves any file still sitting directly in `/app/uploads` into
its owner's subdirectory and rewrites the stored name, so the first start after
upgrading rearranges the volume. Back up the uploads volume before that start:
rolling back to an image that predates the per-user layout leaves the moved
files unreachable, because the older code only looks in the uploads root. A
file the migration cannot find on disk is logged and left alone.

## Deploying

1. Set `JWT_KEY` to a random value of at least 32 bytes.
2. Set `ALLOWED_ORIGINS` to the public application URL.
3. If requests pass through a proxy, set `TRUSTED_PROXY_NETWORKS` to its
   semicolon-separated IP/CIDR range. Leave it empty for direct access.
4. Run `docker compose pull` followed by `docker compose up -d`.
5. Confirm `http://localhost:8080/health/ready` responds successfully.

Migrations run when the API starts. A failed migration prevents readiness, so
do not route traffic until the readiness check succeeds.

### AI work behind a proxy

Every AI call that can be slow runs as a background job on the server: the
collection review, candidate search, Collection Advisor and style agent replies,
watch analysis, wish list extraction from a URL, outfit recommendations, and
resale value refreshes. The request that starts one returns `202 Accepted` at
once with the job, and the job carries on however long the model takes. A proxy
read timeout or a phone dropping its connection no longer cancels the work.

The page hears about the job over a SignalR hub at `/hubs/jobs`, which uses
WebSockets where it can:

- **nginx proxy manager:** turn on **Websockets Support** for the proxy host.
  Without it the upgrade fails and SignalR falls back to slower transports.
- **Plain nginx:** pass the upgrade headers for `/hubs/`:
  `proxy_http_version 1.1; proxy_set_header Upgrade $http_upgrade; proxy_set_header Connection "upgrade";`
- The server pings every 5 seconds, so an idle-connection timeout of 10 seconds
  or more will not close the socket.

If the hub cannot connect at all, the page falls back to reading
`GET /api/jobs/{id}` every few seconds, and it rereads whenever the socket
reconnects or the tab becomes visible again, so a missed push is caught.

The hub never receives the session token. Browsers cannot set headers on a
WebSocket, so SignalR puts its token in the URL, and request logs record URLs.
The page instead asks `POST /api/jobs/hub-ticket` for a one-minute ticket that
opens only the hub.

Jobs have no time limit by default: nobody waits on the request, so a slow
local model only costs time. An admin can set `AiTimeLimitMinutes` (under
**Admin → Settings → Ollama Configuration**, up to 60) to stop jobs sooner.
Separately, any single call to Ollama that runs past 61 minutes is dropped,
since a call that long means the model is stuck rather than slow; without
that, a hung job would hold its slot (one reply per conversation, one review
per user) until a restart. The log records how long every job took
(`Background collection-review job finished after 150.3 s`), which is what to
size a limit from.

Jobs are held in memory for an hour after they finish. Restarting the container
abandons any job in progress; the page then reports that it is no longer
available.

## Backup and rollback

Back up both named volumes before deployment. To roll back application code,
deploy the previous image only after confirming its EF Core model can read the
current schema. Recent migrations are additive, but restoring a database backup
is the safe rollback for a destructive future migration.

If a migration fails, stop the new container, preserve the volumes for
investigation, restore both the database and uploads from the same backup when
needed, then start the known-good image.
