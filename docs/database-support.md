# Database support
| Database | State |
| --- | --- |
| PostgreSQL | Supported. Every change is tested on it |
| Microsoft SQL Server | Supported. Every change is tested on it |
| SQLite | Standalone desktop app only |
| MySQL 8.4 | Supported. Every change is tested on it |
| MariaDB 11.8 | Supported. Every change is tested on it |
| Oracle, IBM Db2 | Not supported. Not recommended for now |

A database counts as supported only when it has its own migrations, the whole server test suite passes on it, and backup and restore are documented and tested.

**Versions.** Custodia refuses MySQL before 8.4 and MariaDB before 11.8. It starts on newer ones, with a warning in the migrator's log, because they are not tested. Services that imitate MySQL, such as Amazon Aurora, are not tested either.

## What was tested on MySQL and MariaDB
Each by itself, on every change:

- The whole server test suite, with a separate owner and API account. It includes people racing for seats, roles, main photos, tags and the same import.
- The finished image: install, run the migrator again, `status`, a database from a newer release, the API account's limits, and a 10,000-row import.
- Backup, loss of the server, and restore into a new one: 10,250 assets compared, and the checksums of 200 photos. MySQL with S3, MariaDB with a network share.
- A first migration that stops halfway, and restoring the backup into an empty database after it.
- The [install guide](deployment.md) with the example files.

**Not tested:** an upgrade between two of their migrations, because so far there is one. A test already starts from it with data in place, and will cover each later one. Nor replication, clusters, or servers on Windows.

## Changing to another database
Choose one database when you install, and keep it. Custodia upgrades the tables on that one. **Changing `Database__Provider` later does not move anything:** Custodia would start with an empty database, or refuse the server.

Moving to another kind of database is your own project: a separate installation, and your own export, transfer, import and checks, including attachments and history. Custodia has no tool for it. Its spreadsheet exports leave out history, photos and settings, and a database backup can be restored only to the same kind of database.

## Evaluation, 25 December 2026
Custodia uses .NET 10 and Entity Framework (EF) Core 10, so a provider must support EF Core 10.

| Provider | For | Newest for EF Core 10 | Licence |
| --- | --- | --- | --- |
| [MySql.EntityFrameworkCore](https://www.nuget.org/packages/MySql.EntityFrameworkCore), by Oracle | MySQL | 10.0.12 | GPL 2 with an open source exception, or a paid licence |
| [Pomelo](https://www.nuget.org/packages/Pomelo.EntityFrameworkCore.MySql) | MySQL, MariaDB | None. 9.0.0 is for EF Core 9 | MIT |
| [Microting](https://www.nuget.org/packages/Microting.EntityFrameworkCore.MySql) | MySQL, MariaDB | 10.0.16 | MIT |
| [Oracle.EntityFrameworkCore](https://www.nuget.org/packages/Oracle.EntityFrameworkCore) | Oracle | 10.23.26400 | Oracle's own terms |
| [IBM.EntityFrameworkCore](https://www.nuget.org/packages/IBM.EntityFrameworkCore) | Db2 | 10.0.0.200, separate packages for Windows and Linux | IBM's own terms |

### Tried on 25 and 26 December 2026
Custodia's real tables with two providers, each on MySQL 8.4 and MariaDB 11.8. The two databases gave the same results:

| Step | Oracle's provider, 10.0.12 | Microting, 10.0.16 |
| --- | --- | --- |
| Create every table, fill in the defaults, add an administrator, read and update users | Works | Works |
| Times | **Loses everything below a second** | Exact to a microsecond, the same as PostgreSQL |
| Picking rows in random order, used to clean up old uploads | **Fails inside the provider** | Runs, but **always gives the same order**, because `UUID()` follows the clock |

None of these is a limit of the databases. The clean-up no longer asks the database for a random order, so it works the same everywhere, and one file that cannot be deleted never holds up the others.

### Decision
MySQL and MariaDB use **Microting's provider**:
- It supports EF Core 10 and names both databases. Pomelo, which it is a copy of, has no release for EF Core 10.
- It and the driver it uses, MySqlConnector, have the MIT licence, which allows them in a commercial Docker image. Oracle's provider is GPL or paid, so Custodia does not ship it.
- **Risk:** one company maintains it. If it stops, the choices are Pomelo, if it catches up, or Oracle's paid licence. Custodia stays on version 10, with .NET 10.

### Differences that Custodia handles
| Difference | What Custodia does |
| --- | --- |
| The usual text rules treat "Zoe" and "Zoë" as one | Every text column has the rule `utf8mb4_bin`, which tells them apart, as PostgreSQL does. Tags, user names and searches ignore case, as everywhere |
| A transaction sees old data until it ends | Reads see what others have saved, as on PostgreSQL and SQL Server |
| A right that was given widely cannot be denied | The migrator refuses an API account with rights on the whole database or server, or with a role |
| Both speak the same protocol, so the wrong setting would connect | The migrator and `/health/ready` ask the server what it is, and refuse the wrong one, an older version, or unsafe settings: `sql_mode` without strict tables, or a default engine other than InnoDB. A newer version gets a warning |
| Changes to tables cannot be undone when an upgrade fails | You [restore the backup](backup.md#if-an-upgrade-stops-halfway) |

Both databases get the same tables from one set of migrations. The first is a baseline.

Oracle and Db2 stay unsupported. They need all the same work, and differ more: Oracle treats empty text as missing, both have size limits on indexes, and their test images are large and have licence terms. Look again if a customer will pay for the work and a test system.
