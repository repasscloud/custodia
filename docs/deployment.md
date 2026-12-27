# Install and run a server
Custodia runs on your own server. For one person on one computer, use [standalone mode](standalone.md) instead. Day-to-day work is in the [administrator guide](administrator.md).

> Version 1.0.0 is not published yet, so its image cannot be downloaded, and licences are not on sale. Until then, use the [demo](#docker-implemented). See [status](status.md).

## What you need
- **A Linux server with Docker** and the Compose plugin. The image is tested on x64 and Arm.
- **A name and HTTPS,** such as `https://assets.example.com`. Without HTTPS, others on the network could read passwords.
- **A database:** the PostgreSQL in the example, or MariaDB, MySQL or SQL Server. [Supported versions](database-support.md). Choose now: [changing later](database-support.md#changing-to-another-database) is not a setting.
- **1 GB of free memory** for Custodia with PostgreSQL. In a test that imported 100,000 assets, backed them up and restored them, the two together used at most 750 MB. MySQL needs more, and so does [SQL Server](https://learn.microsoft.com/sql/linux/sql-server-linux-setup).
- **Space** for photos and backups.

## Install
1. **Copy** the `deploy/examples` folder to the server, and `.env.example` to `.env`. It already names the version to install. Fill in the rest, and let only administrators read it: `chmod 600 .env`.
2. **Make the data folders.** Custodia runs as user 1654 and must be able to write to them.
   ```sh
   mkdir -p config data/files data/reports data/keys && sudo chown 1654 data/files data/reports data/keys
   ```
3. **Install the licence:** download `licence.json` from the customer portal and save it as `config/licence.json`.
4. **For MariaDB or MySQL** in place of PostgreSQL, add `mariadb.yaml` or `mysql.yaml` to `COMPOSE_FILE` in `.env`, as the example shows. Do this before the first start. If the database is then reported as unhealthy, read `docker compose logs db`: most often a password has a character that `.env.example` does not allow. Correct it, delete the new `data/database-mariadb` or `data/database-mysql` folder, and start again. **Delete that folder only while it is new:** later it holds all your data.
5. **Prepare the database** and make the first administrator. There is no default password. Type yours when asked; at least 12 characters.
   ```sh
   docker compose run --rm migrate
   read -rs CUSTODIA_ADMIN_PASSWORD && export CUSTODIA_ADMIN_PASSWORD
   docker compose run --rm -e CUSTODIA_ADMIN_PASSWORD migrate migrator/Custodia.Migrator.dll create-admin <user name>
   unset CUSTODIA_ADMIN_PASSWORD
   ```
6. **Turn on [HTTPS](#https),** then start: `docker compose up -d --wait`.
7. **Check:** `https://your-server/health/ready` says `Healthy`. Sign in, and follow [the first day](administrator.md#first-day).

## HTTPS
Custodia itself listens only on the server's own address, `127.0.0.1:8080`. A reverse proxy in front adds HTTPS.

**With Caddy (included).** In `.env`, set `CUSTODIA_HOST` and `COMPOSE_FILE` as the example shows. Caddy gets a free public certificate and renews it, if the name points to this server and ports 80 and 443 can be reached from the internet. For an internal server, use your own certificate with `CUSTODIA_TLS`. Phones and computers must trust its authority.

**With your own proxy.** Send everything to `http://127.0.0.1:8080`, and set these. Only Caddy was tested.

| Setting | Why |
| --- | --- |
| Allow requests of 25 MB | Photos and spreadsheets can be 20 MB. Nginx allows only 1 MB unless you set `client_max_body_size` |
| Wait up to 10 minutes for an answer | A large import or move takes time. In nginx, `proxy_read_timeout` |
| Send `X-Forwarded-For` with the person's address | Without it, everyone shares one limit of 20 sign-ins a minute |
| A host name of its own | Custodia does not work under a path such as `/custodia` |

Custodia believes `X-Forwarded-For` because of `ASPNETCORE_FORWARDEDHEADERS_ENABLED` in the Compose file. Remove that setting if anyone can reach Custodia without going through the proxy.

**Firewall.** Let people in on 443, and 80 for Caddy's certificates. Never open 8080 or the database port. Going out, Custodia needs only the services you set up: email, S3, or your sign-in provider.

## Watch it
- `/health/ready` answers 200 when Custodia and its database work. `/health/live` answers 200 while the program runs. Neither needs a sign-in.
- The log is `docker compose logs api`. Docker keeps it all unless you [limit it](https://docs.docker.com/engine/logging/configure/).
- Watch the disk space for photos, the database and backups.

## Migrator (implemented)
`Custodia.Migrator` applies migrations and seeds the default statuses and roles. `Custodia.Migrator status` reports without changing anything.

Settings: `Database__Provider` (`PostgreSQL`, `SqlServer`, `MySql` or `MariaDb`), `Database__ConnectionString`, `Organisation__Name` (first run only), and `Database__AppAccount`, the [API's own account](#database-accounts).

Exit codes: 0 up to date, 1 failed, 2 database is newer than this release, 3 migrations pending (`status` only). Take a backup first.

On MySQL and MariaDB the migrator first asks the server what it is. It stops, and changes nothing, if that is not what `Database__Provider` says, or the version is too old.

First administrator (there are no default credentials): set `CUSTODIA_ADMIN_PASSWORD`, then run `Custodia.Migrator create-admin <user name>`. It works only while no System Administrator exists.

**If no administrator can sign in,** set `CUSTODIA_ADMIN_PASSWORD` to a new password and run `Custodia.Migrator reset-password <user name>`. It works only for a System Administrator who has a Custodia password. It signs them out everywhere, clears a lock, and is in the audit history.

## Database accounts
Use two accounts. The one that **owns the database** is for the migrator only. The **API's account** can read and change data, but cannot change tables. It can add to the history and never change or delete it, so a stolen API password cannot rewrite what happened.

Set `Database__AppAccount` for the migrator. After every upgrade it gives that account exactly the rights that release needs. It stops if the account is missing, or is an owner or administrator. `deploy/examples` does all of this for you. With your own database, create the account first:

- **PostgreSQL:** `CREATE ROLE custodia_app LOGIN PASSWORD '...';`
- **SQL Server:** `CREATE LOGIN custodia_app WITH PASSWORD = '...';` The migrator adds it to the database. Do not give it any database role.

- **MySQL and MariaDB:** the owner needs two more rights, to give the API's account its own and to check that nothing gives it more. Put each password in the connection strings.
  ```sql
  CREATE DATABASE custodia;
  CREATE USER custodia IDENTIFIED BY '...';
  CREATE USER custodia_app IDENTIFIED BY '...';
  GRANT ALL ON custodia.* TO custodia WITH GRANT OPTION;
  GRANT SELECT ON mysql.* TO custodia;
  ```
  Give `custodia_app` nothing yourself. These databases cannot deny a right that was given on the whole database or through a role, so the migrator refuses such an account. If the account is limited to one address, set `Database__AppAccount` to `custodia_app@10.0.0.5`.

Then use the owner in the migrator's connection string, and `custodia_app` in the API's. Without `Database__AppAccount` nothing changes, and one account can do both jobs. PostgreSQL databases made before version 15 let every account create tables, and the migrator refuses that: run `REVOKE CREATE ON SCHEMA public FROM PUBLIC;` first.

## Docker (implemented)
- **Try it:** `docker compose -f deploy/demo/compose.yaml up --build --wait`, then use `http://localhost:8080`. Accounts: `admin`, `manager`, `stocktake` and `viewer`. Their password is generated on first start: `docker compose -f deploy/demo/compose.yaml logs seed`. Demo builds only.
- **Deploy it:** `deploy/examples` has a Compose file and settings template. It keeps the database, files, reports and configuration in folders you own, and runs migrations only when you ask.
- **Back up and restore:** follow [these steps](backup.md).
- **Upgrade:** [back up](backup.md) first, change `CUSTODIA_IMAGE`, run the `migrate` service, then `docker compose up -d`. To go back, restore the backup with the previous image tag.
- **SQL Server or an existing database:** remove the `db` service, set `Database__Provider`, and set `Database__ConnectionString` for the [two accounts](#database-accounts). For MySQL and MariaDB that is `Server=...;Database=custodia;User ID=...;Password=...`. On another machine, add `SslMode=VerifyFull`, so that the connection is encrypted and the server's certificate is checked.
- **If the server cannot start,** for example because of a wrong setting, the container stops with an error code and `docker compose logs api` gives the reason. With `restart: unless-stopped`, Docker keeps trying.
- **Seats:** `Seats__HeartbeatTimeoutMinutes` (5, allowed 2 to 30) and `Seats__IdleTimeoutMinutes` (30, allowed 5 to 240).

## File storage
Photos, PDFs and uploaded spreadsheets go to one of these. Choose in the app under **Server settings**, or with the settings below. Changing it affects **new files only**: each file remembers where it is, so older ones keep opening while their storage is still set up.

**Server folder (default).** Files go to `Storage__RootPath`, which is `/data/files` in the container. Include it in your backups.

**Network share (SMB or NFS).** Mount the share on the server and use folder storage. Custodia does not sign in to shares itself. With Docker on Linux, replace the `./data/files` volume with one like this, and keep the password out of the Compose file:

```yaml
services:
  api:
    volumes: ['files:/data/files']
volumes:
  files:
    driver: local
    driver_opts:
      type: cifs
      device: //fileserver/custodia
      o: username=${SMB_USER},password=${SMB_PASSWORD},uid=1654,gid=1654,file_mode=0600,dir_mode=0700,vers=3.1.1,seal
```

The container runs as user 1654, so the share must be writable by that user ID. Copy existing files to the share before switching, because folder storage is one place. Docker keeps these options, password included, where administrators of the server can read them. Give that account access to this share only.

**S3 or a compatible service.** Create a private bucket first. Custodia needs `s3:GetObject`, `s3:PutObject` and `s3:DeleteObject` on it, and nothing else.

| Setting | Meaning |
| --- | --- |
| `Storage__Provider` | `S3`. Leave out, or use `FileSystem`, for the folder |
| `Storage__S3__Bucket` | Bucket name |
| `Storage__S3__Region` | Needed for Amazon, for example `ap-southeast-2` |
| `Storage__S3__Endpoint` | Address of a compatible service. Leave out for Amazon. Address settings for other AWS tools, such as `AWS_ENDPOINT_URL`, are ignored |
| `Storage__S3__AccessKey`, `Storage__S3__SecretKey` | Leave both out to use AWS's usual places, described below |
| `Storage__S3__Prefix` | Optional folder inside the bucket |
| `Storage__S3__PathStyle` | `false` if a compatible service needs the bucket in the host name |
| `Storage__S3__AllowHttp` | `true` allows an address without HTTPS. Private networks only |

**Which settings are used.** The first of these that sets up storage is used whole. Nothing is mixed in from the next.
1. **The server's configuration:** the `Storage__` settings above, or the same names in `appsettings.json` beside the server's program (`/app/api` in the container), as `{"Storage": {"Provider": "S3", "S3": {"Bucket": "..."}}}`. An environment setting wins over the same one in the file.
2. **What an administrator saved in the app.** The secret key is encrypted.
3. **The server folder.**

If a bucket has no keys, they come from the AWS environment variables, then the AWS credentials file, then the server's AWS role. Keys that you set are the only ones used. If they are refused, Custodia says so and does not try others.

- Keep the `/data/files` volume after switching. Older files are still there.
- To change buckets with environment settings, move the old values to `Storage__Older__0__Bucket`, `Storage__Older__0__Region` and so on. To go back to the folder, set the provider to `FileSystem` and leave the `Storage__S3__` values.
- **Upgrading from a build before 26 December 2026:** if storage was Amazon S3 with no address, and the server had `AWS_ENDPOINT_URL`, `AWS_ENDPOINT_URL_S3` or an `endpoint_url` in its AWS profile, files went to that address instead of Amazon. Check this before upgrading. Copy those files to the Amazon bucket under the same names, because Custodia recorded them as being there. Entering the other address in Custodia does not bring them back.
- Back up the bucket and the database together. Turning on versioning in the bucket protects against accidental deletion.
- If storage cannot be reached, photos fail with a clear message and the rest of Custodia keeps working.

## Settings in the app
System administrators can set up email and file storage in the desktop or mobile app, under **Server settings**. Each has a test button. Changes apply at once, without a restart, and are in the audit history.

- **Environment settings win.** If email or storage is set in the server's environment, the app shows it but cannot change it.
- **Passwords are encrypted** and never shown again. The key is in the folder set by `Secrets__KeyPath`, which is `/data/keys` in the container.
- **Mount that folder** and let only the container's user (1654) read it. Without a mount, the key is lost when the container is replaced. With several API servers, share it between them.
- **Back it up separately from the database.** Someone with both can read the passwords. If the key is lost, enter the passwords again; nothing else is affected.
- An administrator can point storage and email at any address the server can reach, so give the **System Administrator** role only to people you trust with the server.

## Email (optional)
Custodia can send one plain-text email a day about overdue and upcoming work, through your own mail service. With several API servers, only one email is sent. Without email, reminders still appear in the apps.

**Mail services.** In the app, open **Server settings**, then **Email**, and choose Mailgun, SendGrid, Amazon SES, Postmark, Resend, SMTP2GO, Brevo, SparkPost, Mailjet, Microsoft 365, Google Workspace or another mail server. The app recommends a way to send and asks only for what it needs. Then use **Send a test**. Verify your sending domain with the service first.

**When an email fails,** Custodia looks at whether it could have been sent. It never switches to another way of sending.

| What happened | Daily reminder email |
| --- | --- |
| Not sent, for a passing reason: the service is busy or cannot be reached | Tried again after 10 minutes, then after longer each time, or as long as the service asks. At most six tries a day for each server. |
| Refused, such as for a wrong password | Not tried again that day, unless the email settings change or the server restarts. |
| Nobody can tell, because the connection was lost or the answer never came | Not tried again that day, so that nobody gets it twice. |

- The server's log says which of these it was. If the server is stopped in the middle of sending, that day's email may be missed.
- **Send a test** says the same, and shows the service's message ID if it gives one. Accepted means that the service took the email, not that it reached the inbox.
- Each server allows five test emails a minute. Change that with `Limits__TestEmailsPerMinute`.
- **Replies** go to the sender, unless you enter another address for them.

**Changing a password or key.** Do this on a schedule, and at once if one may have leaked.
1. Create the new one at the service, and keep the old one for now.
2. In Custodia, choose **Change**, keep the same service, enter the new one and save. If email is set in the server's environment, change it there and restart.
3. Send a test, then delete the old one at the service.

Microsoft client secrets and temporary AWS keys end by themselves, so note the date. If Custodia's own encryption key may have leaked together with the database, replace every saved password this way.

**If email does not arrive:**

| What you see | What to check |
| --- | --- |
| The test was accepted, but nothing came | The junk folder, then the message ID in the service's own log |
| "could not be reached" | The server needs outgoing access: port 443 for APIs and Microsoft Graph, or the SMTP port. Many hosts block port 25. |
| "A secure connection ... could not be made" | The port and encryption must match the table below. A private authority needs `SSL_CERT_FILE`. |
| The user name, password, key or token was refused | It must be the kind described below, for the same region |
| The sender was refused | Verify the address or domain at the service, in the same region or account |
| "Enter it again" beside the password | The encryption key folder was lost or replaced |
| The test works, but no daily email comes | Someone must be listed under **Daily reminders**, and something must be due. The hour uses your [time zone](#time-zone). |
| "may still have been sent" | Look in the inbox or the service's log before you try again |

The API lists every provider it supports, how it can send through each, and which settings are needed (`emailProviders` in `GET /api/settings`). It refuses any other combination. Settings saved by an earlier version keep working unchanged: the provider shown is worked out from the mail server. Changing the provider, method, server or account always needs the password or secret again.

**Mailgun's API.** Recommended over SMTP. In Mailgun, add and verify your sending domain, then create a **domain sending key**, which can only send from that domain. Custodia needs the region (US, EU or AU), the domain and the key. The region must be the one the domain was created in. Mailgun's SMTP user name and password are different and do not work here.

**SendGrid's API.** Recommended over SMTP. Verify a sender address or domain in SendGrid, then create an API key with **Restricted Access** and only **Mail Send** turned on. Choose `EU` only for a SendGrid EU subuser, and `Global` otherwise. The same key works for SMTP, and Custodia fills in the user name.

**Postmark's API.** Recommended over SMTP. Verify a sender address or domain in Postmark, then copy the **server API token** (not the account token). Email goes through the `outbound` stream unless you enter another transactional stream's ID. Over SMTP, enter the same token once, or a stream's own access key and secret key. Reminders are never sent through a broadcast stream.

**Resend's API.** Recommended over SMTP. Verify your sending domain in Resend, then create an API key with **Sending access** only. The same key works for SMTP, and Custodia fills in the server and user name. You choose the region when you add the domain in Resend. It decides where email is sent from: Resend keeps account data in the United States.

**SMTP2GO's API.** Recommended over SMTP. Verify your sending domain or address in SMTP2GO, then create an API key with only the `/email/send` permission. `Global` uses the nearest of its US, EU and Australian servers. Choose `AU`, `EU` or `US` to stay with one, or `EU2` for servers only inside the European Economic Area. SMTP needs an SMTP user from SMTP2GO instead of the key.

**Brevo's API.** Recommended over SMTP. Verify your sending domain or address in Brevo, then create an API key. If Brevo blocks unknown addresses, add your server's public address under **Authorized IPs**. SMTP needs the login and the separate SMTP key from Brevo's **SMTP and API** page. Sender and recipient names are cut to 70 characters, which is Brevo's limit.

**SparkPost** works over SMTP only. Its API treats `{{ }}` in a message as template code, so it could change what an email says. Verify your sending domain, then create an API key with only **Send via SMTP**. Custodia fills in the server and user name. Choose `EU` if your account is with SparkPost EU: US and EU accounts are separate.

**Mailjet's API.** Recommended over SMTP. Verify your sending domain or address in Mailjet, then copy the **API key** and **secret key**. The same pair works for SMTP. Mailjet saves everyone you email as a contact in your Mailjet account.

**Google Workspace** works over SMTP, in one of two ways:
- **SMTP relay**, which Google recommends. In the Google Admin console, turn on the SMTP relay service, require TLS, and add your server's public address. Leave the account and password blank. If you require SMTP authentication there, fill them in.
- **Gmail, with one account.** Enter the account's full address and an [app password](https://support.google.com/accounts/answer/185833), which needs 2-Step Verification. Changing the account's password cancels it. Google limits this to 2,000 messages a day.

**Azure Communication Services** is not offered, because Microsoft is [retiring its email service](https://learn.microsoft.com/azure/communication-services/whats-new) on 30 September 2028, and anything created since 23 October 2026 cannot use it.

**Amazon SES's API.** Recommended over SMTP. Choose the AWS region where you verified the sender: identities, limits and SMTP passwords all belong to one region. While your account is in the SES sandbox, every recipient must be verified too.
- **On AWS,** leave the access key blank and give the server a role. Custodia uses the identity its host provides.
- **Elsewhere,** enter an access key ID and secret. For temporary keys, enter the session token as well. Email stops when they expire, so a role is better.
- **Permission:** allow only `ses:SendEmail` on your verified identity, and on the configuration set if you enter one.
- **SMTP:** make SMTP credentials in the SES console for the same region. AWS secret access keys do not work and are refused. Some regions, such as Melbourne, have the API only.

**SMTP ports and encryption.** Use port 587 with STARTTLS unless your network blocks it. Custodia stops if the server offers no encryption or its certificate is not valid, and that check cannot be turned off.

| Service | STARTTLS | TLS from the start | Other server names |
| --- | --- | --- | --- |
| Mailgun | 587, 2525, 25 | 465 | Set by the region: US, EU or AU |
| SendGrid | 587, 2525, 25 | 465 | Set by the region: Global or EU |
| Amazon SES | 587, 2587, 25 | 465, 2465 | Set by the AWS region |
| Postmark | 587, 2525, 25 | Not offered | Set by the kind of stream |
| Resend | 587, 2587, 25 | 465, 2465 | Always `smtp.resend.com` |
| SMTP2GO | 587, 2525, 8025, 25, 80 | 465, 8465, 443 | Set by the region: Global, AU, EU, EU2 or US |
| Brevo | 587, 2525 | 465 | Always `smtp-relay.brevo.com` |
| SparkPost | 587, 2525 | None | Set by the region: US or EU |
| Mailjet | 587, 588, 2525, 25, 80 | 465 | Always `in-v3.mailjet.com` |
| Google Workspace | 587, 25 | 465 | Set by the choice: SMTP relay or Gmail |
| Microsoft 365 | 587 | Not offered | Always `smtp.office365.com` |

- **A mail server with a certificate from your own authority:** mount the authority's certificate in the container and set `SSL_CERT_FILE` to its path. Public certificates keep working.
- With a named service, only its own servers and these ports are accepted, so its password cannot go elsewhere.
- Email without encryption is only for a mail server on a private network that needs no password.
- Settings saved by an earlier version, or set in the environment, keep their server and port. A password without encryption is now refused everywhere, and so are the `Auto` and `StartTlsWhenAvailable` values of `Reminders__Security`. **Check these before upgrading.**

**Microsoft 365.** There are two ways. Both use an app that you register in Entra ID, and neither uses a person's password. Set up only the one you need.

*Microsoft Graph (recommended).* It needs no mail protocol turned on, and the app can be limited to sending.
1. In Entra ID, register an app. Create a client secret and note its expiry date, because email stops when it expires. Or use a certificate, as described below.
2. Let it send from one mailbox only, with [app roles in Exchange Online](https://learn.microsoft.com/exchange/permissions-exo/application-rbac): the role is `Application Mail.Send`. Changes can take up to two hours.
3. In Custodia, enter the directory ID, application ID, secret and mailbox.

Do not also grant `Mail.Send` as an application permission in Entra ID. It lets the app send as anyone in your organisation, and the wider permission wins.

*SMTP with OAuth.* Only for organisations that must use SMTP. Custodia connects to `smtp.office365.com` on port 587, always encrypted, with a new token for each email.
1. Register an app as above. Give it the application permission `SMTP.SendAsApp` under **Office 365 Exchange Online**, and approve it. It does not need `Mail.Send`.
2. In Exchange Online PowerShell, register the app and give it the one mailbox. Use the object ID from **Enterprise applications**, not from App registrations:
   ```powershell
   New-ServicePrincipal -AppId <application ID> -ObjectId <object ID>
   $app = Get-ServicePrincipal | Where-Object AppId -eq '<application ID>'
   Add-MailboxPermission -Identity custodia@example.com -User $app.Identity -AccessRights FullAccess
   ```
   Full access includes reading, so use a mailbox that is only for Custodia.
3. If Custodia says authenticated SMTP is turned off, an Exchange administrator can turn it on for that one mailbox: `Set-CASMailbox -Identity custodia@example.com -SmtpClientAuthenticationDisabled $false`. Custodia never changes your organisation's settings. Microsoft's security defaults also block it, which is a good reason to use Graph instead.

*A certificate instead of a secret.* It works with both ways. Mount a certificate with its RSA private key where only the container's user (1654) can read it, and set `Microsoft__CertificatePath`. Use a `.pem` file holding both, or a `.pfx` with `Microsoft__CertificatePassword`. Upload only the public part to the app in Entra ID, then choose the certificate in Custodia. A renewed file is used without a restart.

For Microsoft's national clouds, use Graph and set `Microsoft__LoginUrl` and `Microsoft__GraphUrl`.

**From the environment.** SMTP only: `Reminders__Host`, `Reminders__From` and `Reminders__To` (comma separated). Optional: `Reminders__Port` (587), `Reminders__Security` (`StartTls`, `SslOnConnect` or `None`), `Reminders__ReplyTo`, `Reminders__UserName`, `Reminders__Password`, `Reminders__Hour` (7, in your time zone) and `Reminders__Days` (14).

## Single sign-on (optional)
People can sign in to the desktop, mobile and web apps with their work account from Entra ID (Azure AD), Okta or another OpenID Connect provider. Set it up in the app under **Server settings**. It needs the encryption key folder described above, and an `https` address for your server.

**Who gets in.** You list groups, each with a role and, if you like, one department. Anyone in a listed group can sign in, and their account is created the first time. Nobody else gets in.
- If someone is in several groups, the first in your list decides their role.
- Groups are checked at each sign-in. People sign in again after 12 hours, which you can change. To end access sooner, turn off the account under **Users and seats**.
- Accounts are not limited and do not use a licence. A seat is used only while someone is active, exactly as with a password.
- Accounts follow the provider's permanent ID. An existing Custodia account with the same name or email stays separate, so turn off the old one when it is no longer needed.
- At least one administrator with a Custodia password must remain, in case the provider is unavailable.

**Entra ID.**
1. Register an app for this directory only. Add the redirect address `https://your-server/sign-in/callback` as type **Web**.
2. Create a client secret and note its expiry date. Single sign-on stops when it expires.
3. Under **Token configuration**, add a groups claim. Choose **Groups assigned to the application**, then assign your groups to the enterprise application. Without this, Microsoft leaves out the groups of people who are in more than 200.
4. In Custodia, enter the directory ID, application ID and secret. Then add each group by its **object ID**.

**Okta.**
1. Create an OIDC **Web Application** with the authorization code grant and the same redirect address.
2. Add a `groups` claim that sends the groups you want, and assign the app to people.
3. In Custodia, enter your Okta address, client ID and secret. Then add each group by its **name**.

If someone is refused, the audit history has an `sso_refused` entry that shows which groups the provider sent.

## People from Entra ID (optional)
Brings in the people who hold assets, so nobody has to type them. It does not create logins or use seats. Set it up in the app under **Server settings**, as an administrator who is not limited to one department.

1. In Entra ID, register an app for this directory only. You can also use the one for sign-in or email.
2. Under **API permissions**, add these **application** permissions for Microsoft Graph, then grant admin consent. All only read.
   - `User.Read.All`, for names, email, employee numbers, departments and whether an account is on.
   - `GroupMember.Read.All`, for the list of groups and who is in them.
3. Create a client secret and note its expiry date.
4. In Custodia, enter the directory ID, application ID and secret, then choose groups. People in groups inside those groups are included.
5. Choose **Preview import**, check the changes, then import. If anything changes in between, Custodia asks you to preview again.

**What it does.**
- Someone already in Custodia is linked by employee number, or else by email. If that matches more than one person, they are skipped and listed.
- After that, Entra ID decides their name, email, employee number, department and whether they are active. A blank in Entra ID does not erase what Custodia has.
- Departments match by name. Custodia does not create missing ones; the preview lists them.
- People who leave the groups, or whose account is turned off, become inactive. They are never deleted. If they still hold assets, those stay with them and show under **Needs attention** and in the daily email until someone returns them.
- People you typed in yourself, and who are not in the groups, are left alone.

**Every night.** Turn on **Import every night** to run it from 02:00 in the server's [time zone](#time-zone). It changes nothing if Microsoft's answer is incomplete, or if more than three people and more than a fifth of the imported people would become inactive. The reason shows under **Server settings**, where you can preview the import and confirm it.

## Time zone
Set `Organisation__TimeZone` to your own zone, such as `Australia/Adelaide`. Due dates, reminders and report times use it. The default is UTC. An unknown name stops the server at startup.

## Web app

The API image also serves the web app at `/`, through the same reverse proxy and HTTPS address. There is nothing else to deploy. Give Custodia its own host name, because it does not run under a sub-path. With `PublicUrl` set, printed QR labels open the asset's page in the web app when scanned with an ordinary phone camera; people must still sign in.
