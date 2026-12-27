# Status

As of 2026-12-27, on the `dev` branch. Not ready for sale: see [Before the first customer](#before-the-first-customer).

## Try it
Needs only Docker.

```sh
docker compose -f deploy/demo/compose.yaml up --build --wait
docker compose -f deploy/demo/compose.yaml logs seed   # shows the user names and password
```

The sample is an office. For a university or a construction company, put `CUSTODIA_SAMPLE=university` or `CUSTODIA_SAMPLE=construction` before the first command.

Open <http://localhost:8080>, or run the desktop app and connect to `http://localhost:8080`. The app is in `app/`: `flutter run -d macos`.

## What works

| Area | State |
| --- | --- |
| Asset register, statuses, custom fields, history, bulk edit | API, desktop, mobile and web |
| People, locations, departments, categories and suppliers | API, apps and web |
| Sign-in, built-in and custom roles, department limits, concurrent seats | API, desktop app and web |
| CSV and Excel import with preview, errors and undo | API, app and web |
| Customer-written reports, 9 included; Excel, CSV, PDF | API, app and web |
| Photos with a main photo per asset, PDFs | API, app and web |
| Scanning, QR and barcode labels | API and app |
| Stocktakes | API, app and web |
| Reminders, daily email | API and app |
| Loans and reservations as a searchable, filtered table | API, app and web |
| Onboarding and return checklists, and kits | API, app and web |
| Maintenance plans and work | API, apps and web |
| Single sign-on with OpenID Connect, with groups mapped to roles | API, desktop, mobile and web |
| People imported from Entra ID groups, with a preview and an optional nightly run | API and app |
| Email through Mailgun, SendGrid, Amazon SES, Postmark, Resend, SMTP2GO, Brevo, SparkPost, Mailjet, Microsoft 365, Google Workspace or another mail server | API and app |
| Email and storage set up in the app, with encrypted passwords | API and app |
| Files in a server folder, a mounted network share, or S3-compatible storage | API |
| [Standalone register](standalone.md) with backup | Windows and macOS app |
| Docker deployment, separate database upgrades | PostgreSQL, SQL Server, MySQL and MariaDB |

## How it was tested

| Check | Where |
| --- | --- |
| Server tests | Every change, on real PostgreSQL, SQL Server, MySQL and MariaDB |
| Known security problems in the container image and packages | Every change to them |
| 22 sample licences made by the licence server, each accepted or refused as expected | Every change to the server |
| App tests | Every change on Linux; standalone file tests also on Windows |
| Every app screen used against the demo server | macOS, iPhone simulator, Android emulator |
| Standalone: add, photo, backup, restore, move to a server | macOS |
| Web app: sign in, search, edit, report, people and places, bulk changes, maintenance, import, users and roles, phone width | Chrome |
| Demo from a clean clone, 27 checks | Docker on macOS |
| The same checks on the office, university and construction samples | Every change to the image, on all four databases |
| A 10,000-row import, many people changing one asset or adding one tag at once, and 20 people racing for the last 5 seats | Every change to the server, on all four databases |
| The finished image beside real services: an encrypted SMB share, S3 storage, a mail server that insists on encryption, a restart, and [backup and restore](backup.md) of 10,250 assets ([script](../tests/deployment/run.sh)) | Every change, on all four databases. The share with PostgreSQL and MariaDB; S3, and a storage outage, with SQL Server and MySQL |

## Not tested
- A licence signed with the production key. Only the licence server can make one. Install a trial from the store after 1.0.0 is released.
- An upgrade between two releases on MySQL or MariaDB: there is only [one migration](database-support.md) for them so far.
- The Windows app is built on every change, but nobody has used it.
- Camera scanning and taking photos on a real phone. Simulators have no usable camera.
- Labels on a real printer. A barcode reader read them from the PDF.
- Single sign-on with a real Entra ID or Okta account. It was tested with Dex, a real OpenID Connect provider, on macOS, Android and the web. On iPhone the code builds, but the sign-in sheet has not been used. On Windows it is covered by unit tests only.
- Importing people from a real Entra ID directory. It was tested with an imitation of Microsoft's service, with 340 people.
- Email through a real Mailgun, SendGrid, Amazon SES, Postmark, Resend, SMTP2GO, Brevo, SparkPost, Mailjet, Microsoft 365 or Google Workspace account. Every way of sending was tested with local servers or imitated answers only. [How to test and record it](email-testing.md).
- Files on Amazon S3 itself, or a share on a Windows server. Tests use RustFS, a compatible S3 server, and Samba.
- Safari, Firefox and screen readers.
- Long-running load, and a server backup with more than 100,000 assets or many gigabytes of photos.

## Before the first customer
1. **Licences.** The licence server issues Custodia licences, and the server trusts its production key ([contract](licensing-contract.md)). Version 1.0.0 must ship with that key before any licence is sold. Standalone has no licence check.
2. **Release 1.0.0,** the server and web app ([how](releasing.md)). Signed apps for Windows, macOS, App Store and Google Play follow later. They need your accounts and certificates.
3. **A pilot** covering the untested items above.
4. **Prices and editions** ([commercial model](commercial.md)).

## Not built
Languages other than English; Importing people from Okta; [Oracle and Db2](database-support.md); offline phone edits; moving history from standalone to a server; server settings on the web.
