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
- `GET /api/assets` filters by status, category, location, department, custodian, condition, warranty date and custom fields (`?field.{id}=value`). Location, department and category filters include everything below them. `search` needs every word to match.
- Users limited to a department see other assets as 404, exactly as if they did not exist.
- `POST /api/assets/bulk` changes up to 1,000 assets and succeeds or fails as a whole.
- On an asset update, leaving out `fields` keeps custom values; sending a blank value clears one.
- Deleting a record that is in use returns 409 `in_use`. Mark it inactive instead.

## Scanning, labels, attachments and stocktakes
- `POST /api/assets/scan` takes whatever a scanner read (a Custodia label, asset tag or serial number) and returns the matching assets the user may see. The address inside a scanned label is never opened.
- `POST /api/labels/print` returns printable HTML, or PDF when a converter is configured. Set `PublicUrl` to your web address to make labels open the web app from an ordinary phone camera; without it, labels hold only an ID.
- `POST /api/assets/{id}/attachments` accepts JPEG, PNG and WebP photos and PDF documents up to 20 MB. Photos are re-encoded as JPEG, which removes GPS and other hidden metadata, and reduced to 4096 pixels. Send a new `uploadId` per photo and reuse it when retrying, so a photo is never added twice. HEIC is refused: convert it on the phone first.
- Each asset in a list or detail reply has a `photoId`: its main photo, or null. This is the first photo added until `POST /api/attachments/{id}/main` chooses another. With `?unlessChosen=true`, a photo that somebody already chose stays. Load the small copy from `/api/attachments/{photoId}/thumbnail`.
- Stocktakes go `InProgress`, `Review`, `Completed`. The expected list is fixed at the start. Nothing in the register changes until someone with approval permission completes it, and assets moved since the count are skipped and reported.

## Loans, checklists and maintenance
- `POST /api/loans` reserves an asset, or lends it at once with `lendNow`. Overlapping dates are refused. While an asset is on loan, its holder can only change through a return, and returning it anywhere closes the loan.
- `GET /api/loans` takes `search` (tag, serial number, asset name, person, email or employee ID), `show` (`open`, `onloan`, `overdue`, `duesoon`, `reserved`, `returned` or `all`), `sort` (`due`, `from`, `tag`, `name` or `person`) and `descending`.
- `POST /api/checklists` starts an onboarding list from a kit, or a return list of everything a person holds. Completing an item moves the asset too. A checklist closes only when every item is done or skipped with a reason.
- `GET /api/checklists/search` lists checklists in pages, without their items. It takes `search`, `show` (`open`, `overdue`, `finished` or `all`), `kind`, `sort` and `descending`.
- `POST /api/assets/{id}/maintenance-plans` sets up recurring work; `/api/maintenance/jobs` records it. A job can take the asset out of service and puts it back when finished, unless the outcome is `Failed`.
- `GET /api/maintenance/plans` and `/api/maintenance/jobs` take `search`, `kind`, `supplierId`, `sort` and `descending`. Plans also take `overdue`, and jobs `status`.
- `GET /api/reminders?days=30` lists maintenance, warranties, loans and checklists that are overdue or coming up, and assets still held by someone inactive (`Leaver`).
- `/api/roles` lists, adds, changes and deletes roles, for people who manage users. Roles that come with Custodia cannot be changed. A role in use, or given by a single sign-on group, cannot be deleted (409 `in_use`).
- Nobody can give more than they have. A role with a permission you lack cannot be added, changed or given by you, nor can you change its users or their passwords (403 `exceeds_own_rights`). If you are limited to a department, so are the users you manage.
- `GET /api/auth/options` says whether single sign-on is offered. The browser opens `/sign-in/start?return=...&challenge=...`, where `challenge` is the SHA-256 (hex) of a secret the client keeps, and `return` is `web`, `app` or a port on the same computer. It comes back with a one-time code, and `POST /api/auth/sso/finish` swaps the code and the secret for a normal session.
- `/api/settings` reads and changes email and file storage, for system administrators. Passwords are never returned: `hasSecret` says one is saved. Leaving it out keeps it only while the server and account stay the same. For email, leaving out `replyTo` keeps the saved address, and an empty one clears it.
- `POST /api/settings/email/test` with `to` answers 200 with `delivery` (`Accepted`) and the service's `messageId`, if it gave one. A failure is 422 `integration_failed`, with `delivery` as `Rejected` or, if the email may still have been sent, `Unknown`. More than five a minute answer 429.
- `POST /api/imports/register` moves a standalone register, with each asset keeping its ID. `?check=true` changes nothing. Assets already moved are counted and skipped, so it can be sent again. Any problem stops the move with `422` unless `leaveOutProblems` is true. Files follow through `/api/assets/{id}/attachments`. It needs the import and structure permissions, for the whole organisation.
- `POST /api/directory/preview` compares the chosen Entra ID groups with Custodia and changes nothing. `POST /api/directory/import` takes the preview's `token` and makes exactly those changes, or answers `409 directory_changed`. Both need a system administrator who is not limited to a department.
- Dates follow `Organisation__TimeZone`, for example `Australia/Adelaide` (UTC if not set).
