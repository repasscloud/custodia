<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/branding/custodia-logo-dark.svg">
    <img alt="Custodia" src="assets/branding/custodia-logo.svg" width="360">
  </picture>
</h1>

**Your assets. Your infrastructure. Your control.**

Custodia is a privacy-first, commercial asset and equipment management platform developed by RePass Cloud Pty Ltd for offices, universities, construction, government, schools and other organisations.

> **Early development, not yet for sale.** Built and tested against a [demo](docs/deployment.md): the API on PostgreSQL, SQL Server, MySQL and MariaDB, the desktop and mobile app, the web app, and [standalone mode](docs/standalone.md). Still missing: production licences, signed installers, and testing on real phones. See [status](docs/status.md) for what works, what was tested and what is missing.

## Product components

| Component | Platform | Use |
| --- | --- | --- |
| Flutter desktop | Windows and macOS | Bulk asset management and administration |
| Flutter mobile | Android and iOS | **Companion to a customer-deployed Custodia instance**: scan QR/barcodes with camera, view/update assets, take photos directly into asset records, stocktakes |
| ASP.NET Core API | Customer-managed .NET 10 / Docker | Authoritative multi-user backend and licensing enforcement |
| Webapp | Browser interface served by the API (React/Vite) | Assets, bulk changes, people and places, maintenance, import, reports, users and roles |
| Standalone mode | Flutter desktop + SQLite | Single-user local assets and attachments |
| Shared mode | Flutter desktop/mobile/web -> REST API -> customer database and storage | Multi-user use with concurrent sessions |

The **self-hosted API owns the shared-deployment licence**, not each client. Registered asset custodians are not automatically licensed users. All shared clients go through the API. Mobile is a camera-enabled extension of the organisation's instance, **not** a RePass Cloud SaaS.

## Functional scope

Asset register with categories/custom fields and relationships; people and custody; organisation/location/department hierarchy; employee equipment onboarding/offboarding; QR and barcodes; direct mobile photo upload; bulk CSV/XLSX import/export/edit with validation; maintenance and warranties; stocktakes; lifecycle and audit history; configurable reports and dashboards; permissions.

**Not in scope:** depreciation/accounting ledger, payroll, ERP procurement, CRM, network device management, vendor hosting of customer data.

## Stack and policies

- Flutter/Dart on Windows, macOS, Android and iOS.
- ASP.NET Core API (.NET 10 LTS), EF Core, multiple database providers, customer-selected provider at API startup.
- Webapp: React + TypeScript + Vite.
- Local mode SQLite; shared PostgreSQL, Microsoft SQL Server, MySQL and MariaDB. Oracle and IBM Db2 [are not supported](docs/database-support.md).
- Immutable Docker images, customer-provided TLS/ingress and file storage, controlled per-provider migrations.
- Dated API contracts such as `X-API-Version: 2026-12`, separate from API/client builds.
- Customer can retain a working purchased deployment without upgrading. New API builds may enforce minimum compatible client builds.
- Existing [RePass Cloud licence server](https://github.com/repasscloud/license-server-app) is the central issuer. It will be **extended separately** for Custodia's organisation-based, concurrent API session model. Do not treat existing v1 device activations as concurrent users or modify the v1 contract.
- Customer holds signed licence file in their deployed API installation; API verifies locally and meters concurrent sessions. Standalone licensing is separate.
- RePass Cloud never hosts customer business data.

## Start here

- [Status and demo](docs/status.md)
- [Changelog](CHANGELOG.md)
- [Product requirements](docs/product-requirements.md)
- [Architecture](docs/architecture.md)
- [Licensing integration](docs/licensing.md)
- [Proposed licence contract](docs/licensing-contract.md)
- [Data model](docs/data-model.md)
- [API contract and compatibility](docs/api-contract.md)
- [Bulk import](docs/import.md)
- [Writing your own reports](docs/reports.md)
- [Install and run a server](docs/deployment.md)
- [Put the app on an iPhone or Mac, and use Tailscale](docs/run-on-devices.md)
- [Administrator guide](docs/administrator.md)
- [Database support](docs/database-support.md)
- [Back up and restore a server](docs/backup.md)
- [Standalone mode](docs/standalone.md)
- [Security and privacy](docs/security.md)
- [Roadmap](docs/roadmap.md)
- [Commercial model](docs/commercial.md)
- [Decisions and questions](docs/decisions.md)
- [Architecture decision records](docs/adr)
- [Development guidance](CLAUDE.md)

Clone: `git clone https://github.com/repasscloud/custodia.git`

© RePass Cloud Pty Ltd. All rights reserved. The source is public to read, but no open-source licence is granted.
