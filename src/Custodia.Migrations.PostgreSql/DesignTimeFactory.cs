using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Custodia.Migrations.PostgreSql;

/// <summary>Used only by "dotnet ef migrations add". It never opens a connection.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<CustodiaDbContext>
{
    public CustodiaDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CustodiaDbContext>();
        DatabaseSetup.Use(options, DatabaseSetup.PostgreSql, "Server=design-time-only");
        return new CustodiaDbContext(options.Options, new SystemActor(), TimeProvider.System);
    }
}
