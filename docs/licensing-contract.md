# Shared-server licence contract (proposal)

Status: **proposed and implemented in the Custodia API only.** The central licence server does not issue this format yet, so no production key is trusted and a normal build accepts no licence. Existing `repass-license-v1` behaviour is unchanged.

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

## Behaviour
- The file is `/config/licence.json` (`Licence__FilePath`). Changes are picked up without a restart. Nothing is sent to RePass Cloud.
- With no valid licence, administrators can still sign in and manage users and the licence. Asset work returns 402 `licence_required`. No data is changed or hidden permanently.

## Owner decisions still needed
1. Approve the format name and claims, then schedule the central server work.
2. Generate the production key there and give Custodia its public half for `TrustedKeys.cs`.
3. Decide whether a licence should also be bound to one installation. This proposal binds it to an organisation name only.
4. Standalone desktop licensing.
