# Privacy and security requirements

- RePass Cloud hosts **no asset, employee/custodian, location, image, document, import, activity or audit datasets**.
- Customer-managed API, database and files; no third-party data transfer unless customer configures an integration.
- TLS/HTTPS required for shared clients, particularly mobile outside the local network; support VPN/private ingress and customer OIDC identity provider.
- Role-based scopes: platform admin, asset admin, manager/department-scoped manager, maintenance officer, stocktake officer, standard and read-only; configurable custom permissions.
- User account != person/custodian != active concurrent session. Enforce security/entitlements on API, never Flutter UI alone.
- Use secure per-instance tokens on mobile (platform secure store); allow remote sign-out and credential revocation. Prevent mixing data between instances.
- Media upload type validation, size limits, malware scanning strategy, photo EXIF GPS strip/explicit policy, privacy-aware thumbnail pipeline, hash verification, access controlled downloads.
- Operational audit includes actor, asset ID, field deltas, timestamp, reason, origin/import job; protect audit history from ordinary modification.
- Optimistic concurrency conflicts, DB transactions, idempotent API mutations, rate limiting and bounded jobs.
- Trust central signed licences using embedded public keys, protect local licence file and diagnostics; never embed central signing private keys in customer containers.
- No hidden telemetry. Explicit configurable diagnostic export with secret redaction.
- Document backup encryption, data retention, secure disposal and security update policy.
