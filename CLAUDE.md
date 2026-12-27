# Custodia — AI implementation guidance

Read `README.md`, `docs/product-requirements.md`, `docs/architecture.md`, `docs/licensing.md`, `docs/decisions.md`, and milestone/issue acceptance criteria first.

## Non-negotiable
- Custodia is **not yet implemented**. Do not pretend files are running code or tick unfinished issues.
- Flutter desktop Windows/macOS; Flutter mobile Android/iOS; ASP.NET Core .NET 10 API; customer-hosted webapp.
- **Mobile is a companion to the customer's deployed API.** Scan barcode/QR via camera; take photos and upload directly to asset records. No vendor cloud storage, no standalone phone licence in shared mode.
- Shared licence belongs in deployed API. Concurrent seats checked by API, asset custodians are not seats. The licence server issues `repass-seats-v1` files, checked offline against `TrustedKeys` (`docs/licensing-contract.md`); it is changed **separately**. Never trust the test key `vector-p256`. The licence server's separate `repass-v1` Business activation limit counts devices, not users; preserve its existing wire contract and follow `docs/licensing.md`.
- Standalone desktop SQLite; shared clients use API (never direct DB). No RePass Cloud-hosted asset data.
- API abstracts DB providers; maintain provider-specific migrations. Dated compatibility contracts distinct from build numbers; customer controls upgrades.
- Secure by default: HTTPS, RBAC, optimistic concurrency, durable auditing and tested upload permissions.
- No finance ledger, depreciation, payroll, ERP, CRM or MDM scope creep.
- Keep changes small, tested, documented and issue-driven. Do not commit credentials, private signing keys or customer data.
- Prefer concise C# and Dart with comments for non-obvious rules. Do not use Startup.cs (.NET 10 minimal hosting/Program.cs).

## Workflow
Implement one issue with acceptance tests at a time, update docs and references, run appropriate platform tests. Publish passing results and limitations explicitly. Do not modify the other repo as part of Custodia tasks unless an issue explicitly calls for changes there.
