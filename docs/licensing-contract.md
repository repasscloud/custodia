# Shared-server licence contract

Status: **agreed, and implemented by both sides.** The central licence server issues this format and Custodia verifies it. No Custodia licence is sold until version 1.0.0, the first release that trusts the production key, has shipped. Existing `repass-license-v1` behaviour is unchanged.

## Why a new format
`repass-license-v1` rejects unknown fields and its `maxActivations` counts devices. A concurrent-user limit therefore needs its own document type rather than a reinterpretation.

## Envelope
Same shape and rules as `repass-license-v1` (base64url without padding, 1 to 8 signatures, at most 64 KiB, no unknown fields) with `"format": "repass-seats-v1"`.

Signed bytes: `UTF8("repass-seats-v1") || 0x0A || payload bytes`.

Custodia verifies `ECDSA-P256-SHA256` (64-byte IEEE P1363). It is one of the central server's three algorithms and is built into .NET on every platform; Ed25519 is not. Signatures with unknown keys or algorithms are skipped.

## Claims
- `schemaVersion`: `1`
- `licenseId`, `customerId`, `organisation`: required text. No email addresses.
- `productId`: `custodia`. `majorVersion`: `1`.
- `edition`: `small-business`, `business`, `professional`, `enterprise` or `trial`
- `maxConcurrentUsers`: 1 or more, required for every edition except `enterprise`, where it must be absent and means unlimited
- `issuedAt`: RFC 3339
- `perpetual`: when true, `expiresAt` must be absent. When false, `expiresAt` is required.

## Trusted keys
- A normal build trusts one key, `custodia-p256-2026`. Its public half is in `TrustedKeys` in [`Licence.cs`](../src/Custodia.Infrastructure/Licensing/Licence.cs). The private half never leaves the licence server.
- **To replace a key,** add the new one beside the old one and release that first. Removing a key stops every perpetual licence signed with it.
- Demo builds also trust the key of the sample licence. They are never published.
- Never trust `vector-p256`, the key of the test files: its private half is public.

## Test files
[`seats-test-vectors.json`](../tests/Custodia.UnitTests/seats-test-vectors.json) is an unchanged copy of the [licence server's file](https://github.com/repasscloud/license-server-app/blob/main/tests/fixtures/seats-test-vectors.json). The unit tests check that each of its 22 licences is accepted or refused as it says. Copy it again if the licence server changes it.

## Behaviour
- The customer downloads `licence.json` from the licence server's portal. There is no activation key, device registration or renewal.
- The file is `/config/licence.json` (`Licence__FilePath`). Changes are picked up without a restart. Nothing is sent to RePass Cloud.
- With no valid licence, administrators can still sign in and manage users and the licence. Asset work returns 402 `licence_required`. No data is changed or hidden permanently.

- An upgrade, a higher limit or a corrected name is a new file, which replaces the old one.
- A trial ends on the date in its file, even while the server is running. An installed file cannot be switched off remotely.

## Scope
- A licence names an organisation. It is not tied to one installation, so a copy on a second server is not detected.
- `majorVersion` covers Custodia 1 only.
- Standalone desktop has no licence format yet.
