# Customer-hosted deployment and operations

## Supported patterns
1. Standalone: Flutter desktop + SQLite + local attachment folder, backups managed by local user, no API required.
2. Shared quick start: Docker Compose running Custodia API, PostgreSQL, customer-owned files volume and controlled migration job.
3. Shared enterprise: Docker Custodia API with customer-hosted SQL Server or another tested provider, and mounted network storage or S3-compatible object store.
4. Browser webapp: shipped as a separately deployable customer-hosted static app or reverse-proxied via the Custodia API, same TLS domain recommended.
5. Mobile app: points at customer's HTTPS API via configured instance URL or managed enrolment; no vendor proxy of customer data.

## Config (illustrative, no deployed implementation)
```json
{
  "Database": { "Provider": "PostgreSQL", "ConnectionString": "<injected-secret>" },
  "Storage": { "Provider": "FileSystem", "RootPath": "/data/files" },
  "Licence": { "FilePath": "/config/custodia.lic" },
  "Api": { "MinimumClientBuild": 13 }
}
```

## Deployment rules
- Immutable versioned images, explicit release tags and checksums; never patch a running container.
- Secrets by external secret store/environment/mount, TLS terminated by customer's ingress; document firewall, health checks and secure default settings.
- Database migrations via dedicated command/job, run once with backups, verification, provider-specific migration packages. API runtime should not require DDL privileges.
- Preserve `/data` and `/config` through image upgrades; coordinated restore of DB, files and config.
- Customer decides when to upgrade. Publish compatibility matrix and migration/rollback notes. Schema rollback may require restore, not downgrading.
- Docker Linux images target supported CPU architectures; document rootless and filesystem permission considerations.
- Provide silent/unattended deployment and service/monitoring documentation for enterprise environments.
- No RePass Cloud customer-data service, monitoring telemetry or mandatory licence phone-home.

## Migrator (implemented)
`Custodia.Migrator` applies migrations and seeds the default statuses and roles. `Custodia.Migrator status` reports without changing anything.

Settings: `Database__Provider` (`PostgreSQL` or `SqlServer`), `Database__ConnectionString`, `Organisation__Name` (first run only).

Exit codes: 0 up to date, 1 failed, 2 database is newer than this release, 3 migrations pending (`status` only). Take a backup first.

First administrator (there are no default credentials): set `CUSTODIA_ADMIN_PASSWORD`, then run `Custodia.Migrator create-admin <user name>`. It works only while no System Administrator exists.

## Docker (implemented)
- **Try it:** `docker compose -f deploy/demo/compose.yaml up --build --wait`, then use `http://localhost:8080`. Accounts: `admin`, `manager`, `stocktake` and `viewer`. Their password is generated on first start: `docker compose -f deploy/demo/compose.yaml logs seed`. Demo builds only.
- **Deploy it:** `deploy/examples` has a Compose file and settings template. It keeps the database, files, reports and configuration in folders you own, and runs migrations only when you ask.
- **Upgrade:** back up `data` and `config`, change `CUSTODIA_IMAGE`, run the `migrate` service, then `docker compose up -d`. To go back, restore the backup and the previous image tag.
- **SQL Server or an existing database:** remove the `db` service and set `Database__Provider` and `Database__ConnectionString`.
- **Seats:** `Seats__HeartbeatTimeoutMinutes` (5, allowed 2 to 30) and `Seats__IdleTimeoutMinutes` (30, allowed 5 to 240).

No release image has been published yet.

## Reminder email (optional)
Custodia can send one plain-text email a day through your own mail server. Set `Reminders__Host`, `Reminders__From` and `Reminders__To` (comma separated). Optional: `Reminders__Port` (587), `Reminders__Security` (`StartTls`, `SslOnConnect` or `None`), `Reminders__UserName`, `Reminders__Password`, `Reminders__Hour` (7, in your time zone) and `Reminders__Days` (14). With several API servers, only one email is sent. Without these settings nothing is sent, and reminders still appear in the apps.

## Time zone
Set `Organisation__TimeZone` to your own zone, such as `Australia/Adelaide`. Due dates, reminders and report times use it. The default is UTC. An unknown name stops the server at startup.

## Web app

The API image also serves the web app at `/`, through the same reverse proxy and HTTPS address. There is nothing else to deploy. Give Custodia its own host name, because it does not run under a sub-path. With `PublicUrl` set, printed QR labels open the asset's page in the web app when scanned with an ordinary phone camera; people must still sign in.
