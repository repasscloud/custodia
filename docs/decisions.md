# Decision log

## Agreed
- Name: Custodia; publisher RePass Cloud Pty Ltd.
- Flutter Windows/macOS desktop and Android/iOS mobile. Webapp and .NET API included.
- Privacy-first: **customer-operated shared backend and files**, never vendor asset-data hosting.
- Standalone SQLite or shared customer API. Clients do not connect directly to external databases.
- API instance retains/validates organisation licence; clients log in and consume concurrent seats.
- The existing central licence server issues Custodia licences and remains the commercial authority.
- Shared-server licences use the `repass-seats-v1` format ([contract](licensing-contract.md)). They name an organisation, not one installation, and are checked offline. The `repass-v1` format is unchanged.
- Perpetual licence and customer-controlled upgrades; no requirement to upgrade old self-hosted versions.
- Dated API contracts separate from API/server build numbers; supported minimum client build is enforced.
- No mandatory SignalR. Standard REST/polling is acceptable.
- Database provider selectable at API startup, per-provider migrations; Docker deployment.
- Asset/media binaries in customer-managed file/object storage, metadata in relational database.
- Bulk upload/edit, scanning, direct camera photos, custodian/location tracking, maintenance, audits.
- No depreciation or general-ledger accounting in initial release.

- Settled in [ADR 0001](adr/0001-foundation-decisions.md), [0002 seats](adr/0002-concurrent-seats.md) and [0003 reports](adr/0003-custom-reports.md): API built first, one seat per person, React/Vite webapp, customer-authored reports without raw SQL.
- The API image contains the web app and serves it at `/` from the same address, with a strict content security policy. A web sign-in lasts for one browser tab.
- Single sign-on uses OpenID Connect only. Access comes from the provider's groups, accounts link by the provider's permanent ID and never by email, and one administrator with a password must always remain.
- Importing people from Entra ID creates people who can hold assets, never logins. Leavers become inactive and are never deleted. A doubtful answer from Microsoft changes nothing.

## Proposed / open
- DB support: PG, SQL Server, MySQL and MariaDB. Oracle/Db2 deferred. One engine per installation; no conversion between engines.
- Flutter single app with adaptive desktop/mobile features or separate Dart packages.
- Whether mobile outside VPN requires customer-provided public ingress.
- Standalone licensing experience.
- Offline phone edits: not in the first release ([ADR 0004](adr/0004-offline-mobile.md)).
- Organisation/scoping model, custom field search representation.
- Final naming, major-version rights, maintenance eligibility, final AUD prices.
