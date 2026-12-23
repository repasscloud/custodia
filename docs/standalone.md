# Standalone mode

One person's asset register on one Windows or macOS computer, with no server. At first start, choose **Use on this computer only, without a server**.

## What it includes
Assets with statuses, custom fields, photos, PDFs and history; categories, locations, departments, suppliers and people; assigning and returning; search, bulk changes and scanning by a handheld scanner or typing; the home page; warranty reminders on the home page.

It does not include loans, checklists, maintenance, stocktakes, reports, spreadsheet import, label printing, user accounts or email. Those need a [server](deployment.md).

## Where the data is
Everything, photos included, is in one SQLite file named `custodia.db`. The Backup page shows its folder.

- The file is not encrypted by Custodia, and anyone who can use your computer account can open it. Turn on FileVault or BitLocker.
- Do not put it on a network share or in a syncing folder. SQLite needs a local disk, and sharing one register needs a server.
- **Close register** returns to the first screen. The file stays, and opens again when you choose standalone mode.

## Backup, restore and export
- **Save a backup** writes one `.custodia` file with everything in it. It is safe while the app is open, and is checked before it is saved. Custodia does not back up by itself, so do this regularly and keep copies on another drive.
- **Choose a backup** checks the file first and refuses damaged files, other files, and files from a newer Custodia. The register it replaces is kept beside it as `custodia.db.before-<time>`.
- **Save as CSV** exports current assets. Text starting with `=`, `+`, `-` or `@` gets a leading `'` so a spreadsheet cannot run it.

## Moving to a server
Save as CSV, then import that file on the server (see [bulk import](import.md)). Column headings are recognised. Create custom fields on the server first. Photos, history, archived assets and links between assets do not move, so keep a final backup.

## Updates
A newer app upgrades the file when it opens it, in a single step that either completes or changes nothing. An older app refuses a file from a newer one. Save a backup before updating.

## Licence
Standalone licences are not implemented. The app does not ask for one yet, so do not sell or publicly distribute it until that is decided ([licensing](licensing.md)).
