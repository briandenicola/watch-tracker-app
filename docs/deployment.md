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

### AI generation behind a proxy

The collection review, candidate search and Collection Advisor replies can take
minutes on a local Ollama model. They run on the server in the background: the
request that starts one returns `202 Accepted` at once, and the page polls for
the result. A proxy read timeout or a phone dropping its connection therefore
no longer cancels the generation, and its result is saved either way.

Status is held in memory, so restarting the container abandons any generation
in progress. Polling requests are short, so no proxy timeout needs raising for
them.

## Backup and rollback

Back up both named volumes before deployment. To roll back application code,
deploy the previous image only after confirming its EF Core model can read the
current schema. Recent migrations are additive, but restoring a database backup
is the safe rollback for a destructive future migration.

If a migration fails, stop the new container, preserve the volumes for
investigation, restore both the database and uploads from the same backup when
needed, then start the known-good image.
