# Custodia licensing integration

## Explicitly agreed design
- Existing licence issuer and commerce platform: [repasscloud/license-server-app](https://github.com/repasscloud/license-server-app) (TypeScript Cloudflare Worker, PostgreSQL, Stripe, signed licences).
- That licence server issues Custodia licences in the `repass-seats-v1` format, described in the [licence contract](licensing-contract.md). Changes to it are made there, never as part of Custodia work.
- **Shared mode licence sits on the customer's deployed Custodia API**. Desktop, mobile and browser clients are authenticated users of that API; they are not independently licensed.
- Perpetual entitlement; paid for once. A customer can retain an older working client/API deployment without upgrade. New major versions and maintenance/update terms must be specified.
- Concurrent *active* API user sessions, not the number of records, custodians, employees or devices. Session leases must expire on abandoned connections and release on logout.
- Proposed editions/caps: Standalone 1 local user; Small Business 5; Business 25; Professional 100; Enterprise unlimited. No per-asset limits, industry versions or database-based pricing.
- API must locally verify trusted signature, product, major version, edition, organisation/installation binding, policy/session cap and validity; private issuer keys never leave central licence server. No constant phone-home. Offline self-hosted deployments remain operational.
- Multi-node APIs must count seats atomically; concurrency isn't process-local memory in a horizontally scaled deployment. Define source of truth, lease TTL, refresh and stale reclaim.

## What the existing licence server actually supports
The [server documentation](https://github.com/repasscloud/license-server-app/blob/main/docs/product-onboarding.md) describes a multi-product catalogue, signed `repass-v1` licences, entitlement snapshots, activation/renew/deactivate and perpetual editions. **Current v1 Business maxActivations counts devices**, not active API sessions. Education and Enterprise v1 do not use device activations. Do **not** reinterpret `maxActivations` as concurrent users or silently alter the existing wire contract, whose current clients rely on it.

## Integration work
**Done:** the shared-server licence, on both sides (1 to 3, 5, 6 and 8 below). Activation (4) is not needed: the customer copies one file. **Still to do:** Standalone (7), and releasing 1.0.0 before any licence is sold. The list below is the original scope.

1. Design Custodia organisation-scoped installation identity and concurrent seat claims; decided as a separate format, `repass-seats-v1`.
2. Update central licence server product catalogue, major-version/edition policy, offer, all supported currencies/prices, signing key trust, grant, issuance and purchase workflow, customer portal/downloads. Avoid disturbing existing products.
3. Define signed licence payload/claims, audience/product ID `custodia`, signature algorithms/key rotation, maximum concurrent seats, organisation identity, permitted deployments, unlimited seats, offline mode, grace/update rights.
4. Define one-time API activation/provisioning if needed plus air-gapped file-based activation; no mandatory recurring online validation.
5. API implementation of signed licence verification, startup failure/missing/expired/revoked UI state, key rotation and operator diagnostics.
6. Transactional server-side session lease enforcement: atomically allocate max active sessions; heartbeat, logout, grace, network loss, duplicate login rules, browsers/tabs, API restarts and multi-replica consistency. Test concurrent races.
7. Standalone SQLite mode needs local signed licence handling with separate entitlement; not the same as a shared API licence.
8. Contract/conformance tests between central signer and .NET verifier, including tampering, wrong product/major, malformed claims, signing algorithm rotation, expired entitlements, and offline use.
9. No calls to central server with asset records, customer employees, photos, location/serial or user session activity.
10. Track central service modification in **license-server-app** through separate work only; Custodia repository stores requirements/consumer tests, not copies of signing private keys.

## Important open policy
Standalone licensing, and what annual maintenance would cover. How seats are counted and freed is settled in [ADR 0002](adr/0002-concurrent-seats.md): one person uses one seat on all their devices.

## References
- [Licence server onboarding](https://github.com/repasscloud/license-server-app/blob/main/docs/product-onboarding.md)
- [Licence server wire contract](https://github.com/repasscloud/license-server-app/blob/main/docs/requirements/upstream/LICENSING-SERVER-BRIEF.md)
- [Licence server architecture](https://github.com/repasscloud/license-server-app/blob/main/docs/architecture.md)
