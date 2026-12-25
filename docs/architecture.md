# System architecture

## Runtime topology

```text
Windows/macOS Flutter desktop ---+
Android/iOS Flutter companion ---+--- HTTPS REST ---> ASP.NET Core API (customer hosted)
Browser webapp ------------------+                         |   |   |
                                                       auth  |   +-- licences (server-local verified file)
                                                     database+---- customer DB provider (EF Core)
                                                         file store (mounted disk or S3 compatible)

Standalone Flutter desktop --> one local SQLite file, photos included (no remote API)
```

One domain contract with local SQLite and remote HTTP repository adapters. No client-to-remote-DB traffic. Webapp must use customer-hosted API; not a RePass Cloud-hosted service. React+Vite is proposed webapp stack, subject to an ADR, while Flutter remains mandated for desktop/mobile.

## Proposed repository layout
```text
custodia/
  apps/
    custodia_flutter/           # Flutter desktop and mobile targets; platform-specific capabilities
    custodia_web/               # browser webapp, customer-hosted
  src/
    Custodia.Api/               # ASP.NET Core .NET 10
    Custodia.Application/       # use cases, validation and policies
    Custodia.Domain/            # entities, events, interfaces
    Custodia.Infrastructure/    # EF Core, files, auth and licence adapters
    Custodia.Contracts/         # API DTOs and dated schemas
  tests/
    api/
    integration/
    flutter/
    web/
  deploy/
    docker/
    examples/
  docs/
    adr/
```

This layout is **proposed**, not generated. Keep one API image with provider configuration determined at startup. Provider-specific migrations are separately maintained and tested. PostgreSQL, SQL Server, MySQL and MariaDB are [supported](database-support.md); MySQL and MariaDB share one set. Others only after the same validation.

## Deployment and lifecycle
Docker Compose option for API+PostgreSQL, or API-only when customer has another supported DB. Data files, secrets, configuration and licence file live in mounted volumes; images immutable. Dedicated migration CLI or job controls upgrades. Clients check server capabilities and minimum supported client build. Customer may continue running older purchased server/client pair indefinitely.

## Concurrency
Transactions on API, optimistic concurrency tokens for asset mutation with explicit 409 conflict flows, durable audit and request idempotency for batch/transfer endpoints. Polling/refresh is sufficient for MVP; SignalR not required.

## Data
Photo/PDF/manual binaries in customer-controlled storage; DB records path/key, ownership, content type, size, hash, access rights and timestamps. Consistent database-plus-files backups.

## Design decisions still requiring ADR
Webapp SPA framework, client domain-sharing strategy, standalone data migration to shared, mobile offline capability, user-auth patterns, database provider migration approach, server installation and load balancer/session lease consistency.
