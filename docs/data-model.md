# Data model and portability

## Core entities
Organisation, Site, Location (self-hierarchy), Department, Person/Custodian, UserIdentity, Role, Permission, Asset, AssetCategory, AssetCustomFieldDefinition, AssetCustomFieldValue, AssetTag, AssetRelationship, Assignment, Reservation, Loan, Movement, MaintenancePlan, MaintenanceEvent, Warranty, Certification, Supplier, AssetAttachment, Stocktake, StocktakeItem, ImportJob, ImportRowResult, LabelTemplate, AuditEvent, SessionLease.

## Key invariants
- Stable opaque IDs (UUID/ULID decision); organisation/tenant scope on mutable records; asset tags explicitly scoped and unique, serial number not assumed globally unique.
- People/custodians are not necessarily login identities. A bulk importer must not create paid user seats for 10,000 student custodians.
- Asset status/condition separate; current location and custodian are projections of persisted historical movements/assignments.
- Hard deletes restricted for historical records; retirement/disposal workflow with preservation and retention rules.
- UTC timestamps, explicit timezone at display, currencies stored as integer minor units or decimal with currency code (ADR required); international format/locale.
- Configurable custom field schemas with indexes/search strategy and provider-portable constraints.
- Optimistic concurrency tokens/version (portable, not SQL Server-only `rowversion`).
- Audit append-only and provenance of imports, uploads, transfers, custody, maintenance.
- Binary photos/PDFs in filesystem/object store; DB holds storage key, MIME, bytes, checksum, uploader, source and access scope. Customer controls file storage.
- Migration projects and integration tests per provider; never execute raw vendor-specific SQL indiscriminately.
- Standalone schema may have fewer identity/session entities but preserve transferable domain semantics.

## Initial storage engines
Standalone SQLite. Shared PostgreSQL and SQL Server first. MySQL and MariaDB next; Oracle subject to provider compatibility/cost; IBM Db2 future evaluation. EF Core abstraction is not proof of schema portability. Test generated SQL, migrations, indexing, data types, decimals, case handling, concurrency and transactions on each engine.

## Files and backups
Atomic metadata transition only after successful authorised upload; staged/temp uploads cleaned; checksum validation; quota/size limits and malware scanning policy for shared uploads. Backup/restore must cover both database and file store together.
