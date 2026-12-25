# Database support
| Database | State |
| --- | --- |
| PostgreSQL | Supported. Every change is tested on it |
| Microsoft SQL Server | Supported. Every change is tested on it |
| SQLite | Standalone desktop app only |
| MySQL, MariaDB | Not supported. Possible, see below |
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

### Tried
Custodia's real tables with Oracle's MySQL provider, on MySQL 8.4 and MariaDB 11.8. The results were the same on both:

| Step | Result |
| --- | --- |
| Create every table, fill in the defaults, add an administrator, read and update users | Works |
| Times | **Lose everything below a second.** History could show changes in the wrong order. Every time column needs its precision set |
| Picking rows in random order, used to clean up old uploads | **Fails inside the provider.** That query needs another form |

Not tried: the test suite, migrations, many people at once, the other providers, Oracle and Db2.

### What it would take
- **MySQL and MariaDB:** a third set of migrations, exact times, text that ignores case in the same places as now, and a check of locking where Custodia relies on it: seats, roles, main photos and imports. Then the whole test suite, deployment test and backup guide for each. Every later database change needs a third migration.
- **Oracle and Db2:** the same, and more differences: Oracle treats empty text as missing, both have size limits on indexes, and their test images are large and have licence terms.

### Recommendation
1. **Wait for a customer who needs it.** PostgreSQL is free, comes with the example deployment and needs little care.
2. **Then start with MySQL and MariaDB.** Choose the provider first. Oracle's needs a paid licence, or legal advice, for a product that is not open source. Microting's has a suitable licence, but check who maintains it and for how long.
3. **Do not promise Oracle or Db2.** Look again if a customer will pay for the work and a test system.
