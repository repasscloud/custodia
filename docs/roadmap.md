# Delivery roadmap

Milestones here are **release targets** (not delivery dates). GitHub issues are authoritative work items.

| Milestone | Scope |
| --- | --- |
| M0 — Foundation and contracts | Repo, Flutter scaffold, .NET solution, web scaffold, ADRs, CI, core model, test strategy |
| M1 — Core assets and standalone | SQLite, asset register, categories/custom fields, locations, people, lifecycle, local attachments |
| M2 — Shared API and licensing | REST API, PostgreSQL/SQL Server, auth, concurrency, Docker/migrations, central licensing extension integration |
| M3 — Mobile and physical inventory | Android/iOS companion, scanning, camera-to-asset upload, labels, transfers, stocktakes |
| M4 — Operations and bulk workflow | CSV/XLSX imports/edits, loans, onboarding/offboarding, maintenance/warranty, alerts, reports |
| M5 — Webapp and enterprise readiness | Browser UX, permissions/OIDC, extra DB providers, security, backup/restore, packaging |
| M6 — Commercial release | QA, documentation, installers, signed builds, support model, perpetual licence offers, sales demo |

## Definition of done per feature
- Functional implementation and automated tests (including negative/security tests); documentation and migration policy.
- Shared API enforces scopes, asset data isolation, optimistic concurrency and audit where applicable.
- Mobile and browser functionality never silently bypass the API.
- Cross-platform and database-provider support claimed only when tested.
- No RePass Cloud-hosted customer data; telemetry opt-in (if eventually offered).
- No claims of completed features without verified builds/tests.

## Scope and risks
Start with PostgreSQL/SQL Server, then add provider adapters when tested. Offline mobile mutations need a separate ADR. Standalone-to-shared migration needs a guarded workflow. Existing licence-server protocol must be expanded before production Custodia concurrent-user sales.
