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
