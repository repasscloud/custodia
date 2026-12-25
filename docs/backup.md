# Back up and restore a server
For the [Docker deployment](deployment.md). Standalone desktop users have a [Backup page](standalone.md) instead.

Custodia does not back up by itself. Schedule this, keep copies on another machine, and **practise a restore** before you need one.

## What to keep

| What | Where | If you lose it |
| --- | --- | --- |
| Database | Your database server | Everything is lost |
| Files and reports | `data/files` and `data/reports`, a network share, or a bucket | Photos and documents are lost |
| Encryption key | `data/keys` | Enter saved passwords again: email, S3, single sign-on and people import. With S3, photos do not open until you do |
| Settings | `.env`, `compose.yaml` and `config` | Set the server up again, and get a new copy of your licence |

**Keep the key and settings apart from the database backup.** Someone with both can read the saved passwords. Encrypt all of it: it holds personal information and password hashes.

## Back up
Run these in the folder with your `compose.yaml`. Stopping the API first keeps the database and files in step. People cannot use Custodia until the last command.

```sh
docker compose stop api
docker compose exec -T db pg_dump -U custodia -Fc custodia > custodia.dump
docker compose run --rm -T --no-deps --entrypoint tar api -cf - -C /data files reports > files.tar
docker compose run --rm -T --no-deps --entrypoint tar api -cf - -C /data keys > keys.tar
docker compose start api
```

Check that no command failed and that the files are not empty.

- **MySQL and MariaDB:** in place of `pg_dump`, run one of these. The last line of the file must say `Dump completed`.
  ```sh
  # MySQL
  docker compose exec -T db sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD mysqldump -u root --single-transaction --no-tablespaces custodia' > custodia.sql
  ```
  ```sh
  # MariaDB
  docker compose exec -T db sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD mariadb-dump -u root --single-transaction --no-tablespaces custodia' > custodia.sql
  ```
- **SQL Server:** in place of `pg_dump`, run `BACKUP DATABASE custodia TO DISK = '<path>' WITH INIT, CHECKSUM`, or use your usual backup tool.
- **A network share** is included in `files.tar`. If the share has its own backup, take it while the API is stopped.
- **S3:** files in a bucket are not in `files.tar`. Turn on versioning, or copy the bucket. Files saved before you changed to S3 are still in `data/files`.

## Restore
Use the same Custodia release that made the backup, and upgrade afterwards. Start with an **empty** database and the settings from your backup.

```sh
mkdir -p data/files data/reports data/keys && sudo chown 1654 data/files data/reports data/keys
docker compose up -d --wait db
docker compose exec -T db pg_restore -U custodia -d custodia --exit-on-error < custodia.dump
docker compose run --rm -T --no-deps --entrypoint tar api -xf - -C /data < files.tar
docker compose run --rm -T --no-deps --entrypoint tar api -xf - -C /data < keys.tar
docker compose run --rm migrate migrator/Custodia.Migrator.dll status
docker compose run --rm --no-deps api api/Custodia.Api.dll check-files
docker compose up -d --wait api
```

- Do not run `migrate` or `create-admin` before restoring: the database must be empty.
- **MySQL and MariaDB:** in place of `pg_restore`, run one of these. Then run `docker compose run --rm migrate` once: the backup does not hold the API account's rights, and this gives them again.
  ```sh
  # MySQL
  docker compose exec -T db sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD mysql -u root custodia' < custodia.sql
  ```
  ```sh
  # MariaDB
  docker compose exec -T db sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD mariadb -u root custodia' < custodia.sql
  ```
- **SQL Server:** in place of `pg_restore`, run `RESTORE DATABASE custodia FROM DISK = '<path>' WITH CHECKSUM`. On another server, first `CREATE LOGIN custodia_app` again. After restoring, run `migrate` once, which connects the database user to it.
- `status` must list no pending migrations and finish with [exit code](deployment.md#migrator-implemented) 0. Anything else means that the restore is incomplete or this is a different release.
- `check-files` reads every photo and document, on a server, a share or S3, and names each one that is missing or has changed. It changes nothing, and finishes with exit code 0 only when all are right. You can run it at any time.

Then sign in, open an asset with a photo, and send a test email from **Server settings**. Anything done after the backup is gone, so count assets that moved since then.

## If an upgrade stops halfway
Keep the API stopped, and read the migrator's log first.

- **PostgreSQL and SQL Server** undo the step that failed. Correct the cause and run `migrate` again.
- **MySQL and MariaDB** cannot undo changes to tables, so the database may be part old and part new. Running `migrate` again usually fails on what is already there. **Do not repair it by hand.** Drop the database, make an empty one with the same name, restore the backup from before the upgrade, correct the cause, and run `migrate` again:
  ```sh
  docker compose exec -T db sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD $(command -v mariadb || command -v mysql) -u root -e "DROP DATABASE custodia; CREATE DATABASE custodia"'
  ```

## What is tested
Every change to the image runs this in containers with 10,250 assets: back up, carry on working, destroy the server, restore, and compare every asset. It covers PostgreSQL and MariaDB with a network share, and SQL Server and MySQL with S3. On MySQL and MariaDB it also stops the first migration halfway, and restores the backup in place of the broken database. There is only one migration for them so far, so an interrupted upgrade between two is not tested. It also checks what happens without the key. See [the script](../tests/deployment/check.py). By hand on 25 December 2026, with PostgreSQL: 100,250 assets and 300 photos (12 MB and 70 MB) were backed up in 9 seconds, restored in 13, and matched. Larger ones and restoring a bucket are not tested.
