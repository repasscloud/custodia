# API versioning and client compatibility

- Base resource URL `/api/assets`, `/api/people`, etc.; use `X-API-Version: YYYY-MM` header for a dated *contract*, not a release/build timestamp.
- Example `X-API-Version: 2026-12`; contract dates are examples, not a production release declaration.
- Internal SQL/query optimization, bugfixes and additive compatible behavior should retain the same contract date.
- Publish a new dated contract for breaking request/response/auth/behavior changes. Existing dated versions may be withdrawn from **new API builds** after documented support; old self-hosted API versions continue running.
- Server exposes `GET /api/system/capabilities` with server build, supported dated contracts, minimum desktop/mobile/web client builds and feature flags. Provide an actionable 426/409-style incompatibility response.
- Use OpenAPI, request validators, structured errors, pagination/filter/sort conventions, idempotency for mutations and ETags/concurrency versions.
- All shared assets, attachments, images and bulk import operations use auth/role checks and customer data isolation. Mobile camera uploads should be resumable or safely retried.
- The licence belongs to the customer-hosted API instance in shared mode; clients authenticate with it and do not send central commercial licence keys on each request.
- Shared database migrations happen in dedicated deployment/migrator command, not desktop/mobile clients; versions must be compatible across schema upgrades.

## Implemented behaviour
- `X-API-Version` is required on every `/api` request except `GET /api/system/capabilities`. Missing: 400 `api_version_required`. Unsupported: 409 `api_version_unsupported`.
- Apps send `X-Client-Build`. Below `Api:MinimumClientBuild`: 426 `client_too_old`.
- Errors are `application/problem+json` with a stable `code`. Match on `code`, never on the text.
- Updates send `If-Match: "<version>"`. Missing: 428 `version_required`. Out of date: 409 `conflict`.
- Sign-in returns a random bearer token. Only its hash is stored, and it can be revoked at any time.
