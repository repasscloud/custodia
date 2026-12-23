# ADR 0002: Concurrent seats

Status: accepted, 2026-12-23. The owner chose one seat per person and delegated the detail.

- A seat belongs to a **person**, shared across all their devices.
- A seat is held while the person is using Custodia. Being signed in is separate and lasts longer.
- Clients send a heartbeat every minute, stating whether the user has been active.
- No heartbeat for **5 minutes** (closed app, crash, lost network): the seat is free.
- No user activity for **30 minutes**: the seat is free. The person stays signed in and takes a seat again on their next action.
- Signing out on the last active device frees the seat at once.
- When all seats are held, a new person gets a distinct "all seats in use" error. Existing holders are never displaced.
- A System Administrator can always reach user, session and licence administration without a seat. Asset work still needs one.
- Administrators can list seat holders and release a seat.
- Both time limits are configurable within bounds. Each person may have 5 signed-in devices by default.
- Seats are database rows, allocated in a transaction that locks one row per organisation, so the limit holds across restarts and multiple API servers. Database time is used, never server clocks.
