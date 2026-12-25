# Database support
| Database | State |
| --- | --- |
| PostgreSQL | Supported. Every change is tested on it |
| Microsoft SQL Server | Supported. Every change is tested on it |
| SQLite | Standalone desktop app only |
| MySQL 8.4, MariaDB 11.8 | Being added. Every change is tested on both. Not supported until deployment, backup and restore are tested too |
| Oracle, IBM Db2 | Not supported. Not recommended for now |

A database counts as supported only when it has its own migrations, the whole server test suite passes on it, and backup and restore are documented and tested.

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
MySQL and MariaDB are [being added](https://github.com/repasscloud/custodia/issues/32) with **Microting's provider**:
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
| Changes to tables cannot be undone when an upgrade fails | Restore the backup |

Both databases get the same tables from one set of migrations. The first is a baseline, so an upgrade between two of their migrations can be tested only when there is a second.

Oracle and Db2 stay unsupported. They need all the same work, and differ more: Oracle treats empty text as missing, both have size limits on indexes, and their test images are large and have licence terms. Look again if a customer will pay for the work and a test system.
