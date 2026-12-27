# Administrator guide
For the person who looks after Custodia in an organisation. To install the server, see [deployment](deployment.md).

## First day
1. **Sign in** in the desktop app or a browser, with the account made during [installation](deployment.md#install).
2. **Check the licence** under **Users and seats**. It shows who it is for and how many seats it has.
3. **Set up your lists** under **Setup**: locations, departments, categories, suppliers and custom fields. Ready-made sets for offices, universities and construction are under **Custom fields**.
4. **Bring in your assets:** [import a spreadsheet](import.md), or [move a standalone register](standalone.md#moving-to-a-server).
5. **Add people.** Those who only hold assets are **people**. They need no account and use no seat.
6. **Add users,** the ones who sign in, or turn on [single sign-on](deployment.md#single-sign-on-optional).
7. **Schedule [backups](backup.md)** and practise a restore.
8. Optional: [email](deployment.md#email-optional), [file storage](deployment.md#file-storage) and [people from Entra ID](deployment.md#people-from-entra-id-optional), under **Server settings**.

Keep at least two System Administrators with a Custodia password, so that one can help the other.

## Users and roles
Under **Users and seats**. Each user has one role, and can be limited to one department and those below it.

| Role | For |
| --- | --- |
| System Administrator | Everything, including users and server settings |
| Asset Administrator | Everything except users and server settings |
| Asset Manager | Adding, changing, importing and handing out assets, maintenance and stocktakes |
| Department Manager | Changing and handing out assets. Limit it to a department |
| Maintenance Officer | Maintenance plans and repairs |
| Stocktake Officer | Running stocktakes |
| Standard User | Looking up assets and handing them out |
| Read-only User | Looking |

- **Your own roles:** choose exactly what a role may do. Nobody can give a user or a role more than they have themselves.
- **When someone leaves,** turn their account off. That ends their access at once and keeps their history. Accounts are not deleted. Take back their assets under **Checklists**.
- **A forgotten password:** set a new one for them. They are signed out everywhere, and can change it afterwards.
- **A locked account:** five wrong passwords lock it for 15 minutes. Setting a new password unlocks it.
- **A lost phone or laptop:** set a new password for its user, which signs out every device. With single sign-on, turn the account off here until the provider has ended their access.
- **No administrator can sign in:** see [resetting a password on the server](deployment.md#migrator-implemented).

## Licence and seats
The licence is one file on your server, `config/licence.json`. Custodia checks it there and never contacts RePass Cloud. To install or replace it, copy the new file over the old one. No restart is needed.

- **A seat is used only while someone is active.** Accounts, people and assets are not limited.
- One person on a phone and a computer uses one seat.
- A seat is free again when they sign out, after 30 minutes without work, or 5 minutes after the app loses contact. [Both can be changed](deployment.md#docker-implemented).
- **When every seat is in use,** those working carry on, and the next person is asked to try later. An administrator can release a seat under **Users and seats**.
- **Without a valid licence,** nobody can open assets. Nothing is deleted. An administrator can still sign in, manage users and see what is wrong.

- **A trial** ends on the date in its file. Install a bought licence the same way and work continues where it stopped.

Licences are not on sale until version 1.0.0 is released. See [status](status.md).

## Phones and computers
Everyone uses the same server address, such as `https://assets.example.com`.

- **Phones:** install the app, enter the address and sign in. The app then scans labels, takes photos and runs stocktakes. Photos go straight to your server.
- **Computers:** the desktop app has every feature. The web app at the same address needs no installation, and does [most of them](status.md#not-built).
- **Labels:** with `PublicUrl` set on the server, an ordinary phone camera also opens a scanned QR label.
- The phone needs to reach the server. If it is only on your internal network, use your Wi-Fi or VPN.
- If the app says that the versions differ, update the app or the server, whichever is older.

The apps are not in the stores yet, and the address cannot be set by device management.

## Every week or month
- **Home** shows what needs attention: overdue loans, due maintenance, ending warranties, and people who left but still hold assets.
- Look at **Users and seats** for accounts that nobody uses.
- Check that the last backup exists and is not empty. Restore one now and then on another machine.
- Check for a new Custodia version in the [changelog](../CHANGELOG.md). You choose when to upgrade.

## What is recorded
Every change to an asset, person, user, role or setting is kept with who did it, when, and the old and new values. Wrong passwords for an existing account are recorded too. An asset's history is on its page, and the **Audit** report covers everything. History cannot be edited in Custodia.

## What is kept, and for how long
- **Assets, their history, photos and the audit history** stay until you delete them or the server. Assets are archived, not deleted. Deleting a photo removes its files.
- **Uploaded spreadsheets** are deleted once imported, or [after 7 days](import.md#what-is-kept).
- **Sign-ins** end after 30 days, or 12 hours with single sign-on.
- **Backups** still hold what you have deleted since, so delete old backups too.

## Privacy
All data stays on your server and the storage you choose. Custodia sends nothing to RePass Cloud. It contacts other services only when you set them up: email, single sign-on, Entra ID or S3. The location hidden inside photos is removed when they are uploaded.

## Getting help
Say what you did, what you expected and what happened, and include:
- the server's version, from `https://your-server/api/system/capabilities`
- the message on screen and the time
- the server's log around then: `docker compose logs --since 1h api`

Read the log before you share it, because it can name people and assets. **Never send** `.env`, the `data/keys` folder, a database backup or a password.
