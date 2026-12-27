# Changelog

What changed for people who use or run Custodia. Every pull request that adds, changes or fixes something adds a line under **Unreleased**. The layout follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## Unreleased

## 1.0.0 - not released yet
The first version: the server, with its web app. The desktop and mobile apps are not published yet. The apps described below are part of the same source.

### Added
- **Assets:** a register with custom fields, categories, locations and departments, photos and documents, search and filters. (#46, #50, #74)
- **Import** from CSV and Excel, with a preview and undo. (#48)
- **Ready-made categories and fields** for offices, universities and schools, and construction, added from Setup, Custom fields. (#8)
- **Saved import layouts:** keep the column choices and options for files that arrive in the same layout every time. (#27)
- **Undo imports that updated assets:** earlier values are put back, and assets that have changed since are left alone and listed. (#27)
- **Loans,** reservations, kits, and onboarding and return checklists. (#53, #72)
- **Maintenance** plans and repair jobs, with reminders and a daily email. (#54, #73)
- **Stocktakes,** scanning, and printable QR and barcode labels. (#51, #52)
- **Reports** that customers can write themselves, and a dashboard. (#49)
- **Apps:** desktop and mobile, a web app for searching, editing and reports, and a standalone register on one computer with backup. (#56, #57, #58, #59)
- **Access:** roles and permissions, concurrent seats with an offline licence check, single sign-on with groups mapped to roles, and importing people from Entra ID. (#45, #47, #77, #78)
- **Server settings** for email and storage in the app, each with a test and encrypted passwords. (#76)
- **File storage** in a server folder, a mounted network share, or S3 and compatible services. (#75)
- **Email** through Mailgun, SendGrid, Amazon SES, Postmark, Resend, SMTP2GO, Brevo, SparkPost, Mailjet, Microsoft 365, Google Workspace or another mail server. (#90, #93 to #96, #99 to #101, #104)
- **Docker** deployment on PostgreSQL, SQL Server, MySQL or MariaDB, and a guide to backing up and restoring a server. (#47, #103)
- **Guides** for installing a server with HTTPS and for looking after it, with a tested Caddy example. (#38)
- **Sample organisations:** the demo can also be a university or a construction company. (#39)
- **A way back in** when no administrator can sign in: `Custodia.Migrator reset-password`, run on the server. (#18)
- **Check the files after a restore:** `check-files` names each photo or document that is missing or has changed. (#33)
- **Web app:** search, add and change people, locations, departments, categories and suppliers, and see what someone holds. (#31)
- **Move a standalone register to a server** from the desktop app, with its people, places and photos. It is checked first and can be undone. (#35)
- **Web app:** change up to 1,000 assets at once: status, place, department, category, holder or archive. (#31)
- **Web app:** lend, reserve, hand over, extend and return assets, from the list of loans or the asset. (#143)
- **Web app:** onboarding and return checklists, and the kits they start from. (#144)
- **Web app:** start, count, review and approve a stocktake. A USB scanner can count as fast as you scan. (#145)
- **Web app:** add and change custom fields, and add the ready-made sets. (#146)
- **Web app:** plan maintenance, report repairs, and record finished work. (#31)
- **Web app:** import a spreadsheet with a check before anything is saved, use saved layouts, and undo an import. (#31)
- **Web app:** manage users, roles and seats, and change your own password. Signing out returns to the start page. (#31)
- **Your own roles:** choose exactly what a role may do, under Users and seats. (#34)
- **A separate database account for the API,** which can read and change data but not the tables or the history. The migrator sets its rights after every upgrade. [How to set it up](docs/deployment.md#database-accounts). (#12)
- **MySQL 8.4 and MariaDB 11.8** as databases for a server, with example files, and guides to backing up, restoring and recovering from an upgrade that stops halfway. [What is tested](docs/database-support.md). (#32)
- **Web app:** add photos and PDFs to an asset, caption them, choose the main photo, and delete them. (#142)
- **Guide** for putting the app on an iPhone or Mac with `frk`, and reaching a server with Tailscale. [How to](docs/run-on-devices.md)
- **Licences from the RePass Cloud licence server** are accepted. Copy `licence.json` to the server; no activation, internet connection or restart is needed. (#156)
- **A published server image,** `ghcr.io/repasscloud/custodia`, for x64 and Arm. (#156)

### Changed
- **The Custodia logo** is on the sign-in page and in the navigation of the apps and the web app, and on the start screen of the iPhone and Android apps.
- Uploaded spreadsheets are deleted once imported, or after 7 days if they never were. They used to be kept. Those left from earlier imports are deleted too. (#33)
- `POST /api/settings/email/test` answers 200 with the result and message ID, instead of an empty 204. (#105)
- A daily email is tried again only when it certainly was not sent. (#105)
- An email password is refused if the connection is not encrypted, and `Reminders__Security` no longer accepts `Auto` or `StartTlsWhenAvailable`. (#94)
- **The Docker image is about a quarter of the size:** 0.5 GB instead of 2 GB. (#5)
- Nobody can give a user or role more than they have themselves, or reset the password of someone who can do more. (#34)
- At least one active user with a password must be a System Administrator for the whole organisation. Before, managing users was enough. (#34)
- The example deployment limits the number of processes, and its database container cannot gain privileges. (#34)

### Fixed
- **iPhone Duo, typing:** the side bar shrinks to the Menu button while the keyboard is open, and no longer slides up behind the clock. Menu closes the keyboard and lists every page. (#153)
- **iPhone Duo, an open asset:** Edit, Actions and Close are large icons in the side bar. Actions pops out the rest, such as Return and Change status. Loans, checklists and maintenance have Close there too. (#152)
- **Collecting equipment** from someone already marked inactive: they can now be found. (#144)
- **Web app:** after someone else changed the same record, cancelling and opening it again showed the old one, so saving failed until the page was reloaded. It is now read again. (#142)
- **Phone and tablet keyboard:** a tap outside a text field closes it. (#137)
- **Choosing from a list or a calendar** no longer jumps back to the last text field and opens the keyboard again. (#138)
- **Sign-in limit behind a reverse proxy:** it counted everyone together, so 20 sign-ins a minute could shut out the rest. The example deployment now counts each address. In your own Compose file, add `ASPNETCORE_FORWARDEDHEADERS_ENABLED: 'true'`, [if only the proxy can reach Custodia](docs/deployment.md#https). (#38)
- The Docker container stops when the server crashes, instead of hanging at full CPU. (#109)
- Files for Amazon S3 always go to Amazon, even if the server has `AWS_ENDPOINT_URL` or an `endpoint_url` in its AWS profile. [Check this before upgrading](docs/deployment.md#file-storage). (#107)
- The app no longer shows or returns the Postmark token. (#99)
- Lists sorted by time keep the same order when two records have the same time. (#32)
- **iPhone Duo:** the pages are in the free strip beside the content, under the clock, folded and open. Its menu has them all, and its labels no longer break across lines. (#136)
- **Phones and tablets with a wide screen:** the search box has a row to itself, away from the filter buttons. (#136)
