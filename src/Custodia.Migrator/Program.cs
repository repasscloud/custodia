using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Usage: Custodia.Migrator [status]
// Run once per upgrade, after a backup. The API itself never changes the schema.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddCustodiaDatabase(builder.Configuration);
using var host = builder.Build();
var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Custodia.Migrator");

try
{
    using var scope = host.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CustodiaDbContext>();

    // A database from a newer release must not be touched by an older migrator.
    var known = db.Database.GetMigrations().ToHashSet();
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
    if (applied.Where(m => !known.Contains(m)).ToList() is { Count: > 0 } newer)
    {
        log.LogError("The database is newer than this release. Unknown migrations: {Migrations}", string.Join(", ", newer));
        return 2;
    }

    var pending = known.Except(applied).Order(StringComparer.Ordinal).ToList();
    log.LogInformation("{Applied} migrations applied, {Pending} pending: {Names}",
        applied.Count, pending.Count, string.Join(", ", pending));
    if (args.Contains("status")) return pending.Count == 0 ? 0 : 3;

    await db.Database.MigrateAsync();
    await Seeder.SeedAsync(db, builder.Configuration["Organisation:Name"] ?? "My organisation", default);
    log.LogInformation("Database is up to date.");
    return 0;
}
catch (Exception error)
{
    log.LogError(error, "Migration failed. Restore the backup if the schema was partly changed.");
    return 1;
}
