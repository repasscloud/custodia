# Decision log

## Agreed
- Name: Custodia; publisher RePass Cloud Pty Ltd.
- Flutter Windows/macOS desktop and Android/iOS mobile. Webapp and .NET API included.
- Privacy-first: **customer-operated shared backend and files**, never vendor asset-data hosting.
- Standalone SQLite or shared customer API. Clients do not connect directly to external databases.
- API instance retains/validates organisation licence; clients log in and consume concurrent seats.
- Existing central licence server to be updated for Custodia; it remains the commercial authority.
- Perpetual licence and customer-controlled upgrades; no requirement to upgrade old self-hosted versions.
- Dated API contracts separate from API/server build numbers; supported minimum client build is enforced.
- No mandatory SignalR. Standard REST/polling is acceptable.
- Database provider selectable at API startup, per-provider migrations; Docker deployment.
- Asset/media binaries in customer-managed file/object storage, metadata in relational database.
- Bulk upload/edit, scanning, direct camera photos, custodian/location tracking, maintenance, audits.
- No depreciation or general-ledger accounting in initial release.

## Proposed / open
- Web stack: React/Vite TypeScript (versus alternative).
- Initial DB support PG and SQL Server; MySQL/MariaDB/Oracle/Db2 after tested.
- Flutter single app with adaptive desktop/mobile features or separate Dart packages.
- Webapp serving model and whether mobile outside VPN requires customer-provided public ingress.
- Standalone licensing experience, optional offline mode for mobile companion and conflict resolution.
- Whether same person on desktop+mobile counts as one seat or two concurrent sessions.
- Horizontal multi-node API seat lease source of truth.
- SSO provider support, organisation/scoping model, custom field search representation.
- Final naming, major-version rights, maintenance eligibility, final AUD prices.
- Exact licence server protocol extension: must not break existing repass-v1 customers.
