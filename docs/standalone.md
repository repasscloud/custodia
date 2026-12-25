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
1. Save a backup here. Skip this if you will sign in to the server on this same computer.
2. Connect the desktop app to the server and sign in. You need the rights to import and to change places and categories, for the whole organisation. Adding custom fields needs that right too.
3. Open **Import**, choose **Move a register**, then choose the backup or the register on this computer.
4. Read the check. It lists what will be added and every asset that cannot move, such as one whose tag is already used on the server. Nothing is saved yet.
5. Choose **Move**. The assets are saved together or not at all, then photos and documents follow one at a time. If that stops, choose the same register again: only what is missing is sent.

**What moves:** current and archived assets with their custom fields, links between assets, categories, places, departments, suppliers, people, photos and documents. Printed QR labels keep working, because assets keep their IDs.

**What does not:** history, and settings. The register here is not changed, so keep a final backup, and stop using it once the move is done.

**When something is already on the server:** categories, places and the like are matched by name, and people by external ID, then email, then a name that only one person has. What is on the server is kept as it is. A custom field that does not suit the values is added beside it, with "(moved)" after its name. Names of statuses and custom fields longer than 100 characters are shortened. A Reference field becomes a Text field.

**To undo:** Import, Earlier imports, "Standalone register". This archives the assets that the move added. Categories, places and people stay.

The limit is 20 MB without photos. For a larger register, save as CSV and [import](import.md) it in parts.

## Updates
A newer app upgrades the file when it opens it, in a single step that either completes or changes nothing. An older app refuses a file from a newer one. Save a backup before updating.

## Licence
Standalone licences are not implemented. The app does not ask for one yet, so do not sell or publicly distribute it until that is decided ([licensing](licensing.md)).
