# ADR 0004: Mobile offline behaviour

Status: accepted for the first release, 2026-12-23. Implementation choice; the product owner can revisit it.

## Decision
The phone app needs a connection to the customer's API. It keeps no asset data on the phone and queues no changes.

- **Failed saves** keep what was typed on screen and say why, so the user can try again.
- **Photo retry:** each photo gets an `uploadId` before sending. Sending it again with the same ID returns the first upload, so a lost reply never makes a duplicate. An unsent photo lives only in memory and is lost if the app closes.
- **On the phone** there is only the server address, the sign-in token and saved views, in the Keychain or Android Keystore. Android backup is off.
- **An ended session** returns to sign-in and removes the token.

## Why
Queued edits would need rules for conflicts, revoked access, seats and lost phones. Guessing at them risks overwriting newer data, which the API's version check exists to prevent.

## Before offline work is added
Decide each of these in a new ADR:

1. Which data may be cached, for how long, and how it is encrypted and separated per server and per user.
2. How cached data is removed when access is revoked or a phone is lost.
3. What happens when a queued change meets a newer version. It must never overwrite silently.
4. Whether offline work holds a seat.

Likely first step: a stocktake count queue, because counts add records and do not edit assets.
