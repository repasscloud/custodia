# Custodia product requirements

## Product boundaries
Operational asset management: what is owned, where, who holds it, condition, maintenance and lifecycle. Not general ledger/depreciation, payroll, CRM, ERP, financial tax reporting or device management. Purchase value and maintenance cost are descriptive metadata and reports only.

## Target organisations
Office, universities/schools, construction and trades, government, contact centres, healthcare, hospitality, warehouses and SMEs. Industry presets seed categories and custom fields; they never form separate codebases or dictate licence edition.

## Asset register
- Unique internal ID and configurable asset tag; name, categories/subcategories, manufacturer, model, serial, tags, description.
- Condition, status, purchase/supplier/value/currency, warranties and certifications, photo/attachments, notes.
- Location hierarchy and separate department; person/custodian and owner.
- Parent/child kits and asset relationships; audit history.
- Default states: ordered, received, available, reserved, assigned, loaned, in transit, maintenance, repair, damaged, missing, stolen, retired, disposed, sold.
- Configurable custom field types: text, integer, decimal, date, datetime, currency, checkbox, select, multi-select, URL, reference; required/unique/searchable rules.

## Operational workflows
- Assignment to employees/students/contractors; permanent/temporary loans, reservations, transfers, returns, acknowledgements, full custody history. People in asset records are **not** automatically user accounts or licensed seats.
- Starter packs for joining staff; return checklist on leaving, including missing/unreturned assets.
- Organisation/site/building/floor/room/storage/transit hierarchies; departments separate.
- QR and Code 128 printable tags with templates and organisation branding; camera and USB scanner support, existing asset tags, no PII in QR payload.
- Maintenance schedules, repairs, inspection/test-and-tag/calibration, supplier/service provider, costs as metadata, warranties/certificates expiry, local/customer-supplied email reminders.
- Physical stocktake by scope with scanned verification, discrepancy and missing reports, approval before updating authoritative records.
- Acquisition, deployment, repair, transfer, retirement, disposal/sale with immutable operational audit events.
- Dashboards by condition/status/location/department/category, due maintenance/warranty, overdue loans, stocktake progress.
- CSV/XLSX/PDF reports and branded printable views; saved filters and fast global search.

## Bulk management is a flagship feature
CSV/XLSX import, auto/manual column mapping, saved mapping presets, import preview, duplicate detection, required-field validation, dry-run, create/update/upsert modes, downloadable row errors, chunked processing, idempotency, audit, safe rollback when technically possible. Bulk edits, assignment, location/status changes, category changes, tag/label printing and archival.

## Mobile companion — Android and iOS
- Connect to **customer's deployed API instance** with secure URL and identity; no vendor-hosted asset service.
- Use camera to scan QR codes and barcodes; look up asset, condition, location and custodian immediately.
- Capture **photos of an asset directly into Custodia**: permission-aware camera capture, optional annotations/captions, upload progress, server-assigned attachment ID, thumbnails, photo types (general, serial label, condition, damage).
- Record authorised condition changes, location transfers, custody transfers/returns, maintenance inspections and stocktake scans on site.
- Multiple instance profiles without accidental cross-instance data leakage.
- Explicit retry/failure states; no assumption of offline write queues or offline shared edits until conflicts/security/asset image storage are designed. Mobile is not a standalone independent cloud product.
- The shared API enforces user permissions and concurrent-user licensing; no per-phone purchased licence.

## Users and reports
Role-based admin, asset management, maintenance officer, stocktake officer, department manager, standard and read-only roles, optionally custom. Audit log for modifications, imports, assignments, asset/photo deletion, maintenance, permissions.
