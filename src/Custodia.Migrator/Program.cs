using Custodia.Domain.Common;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Usage: Custodia.Migrator [status | create-admin <user name>]
// create-admin reads the password from CUSTODIA_ADMIN_PASSWORD so it never appears in the process list.
// Run once per upgrade, after a backup. The API itself never changes the schema.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddCustodiaDatabase(builder.Configuration);
using var host = builder.Build();
var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Custodia.Migrator");

try
{
    using var scope = host.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CustodiaDbContext>();

    if (await DatabaseEngine.CheckAsync(db, builder.Configuration["Database:Provider"], default) is { } untested) log.LogWarning("{Message}", untested);

    if (args is ["create-admin", var userName])
    {
        await FirstAdministrator.CreateAsync(db, userName, Environment.GetEnvironmentVariable("CUSTODIA_ADMIN_PASSWORD"), default);
        log.LogInformation("Administrator {UserName} created.", userName);
        return 0;
    }

    if (args is ["reset-password", var administrator])
    {
        await FirstAdministrator.ResetPasswordAsync(db, administrator, Environment.GetEnvironmentVariable("CUSTODIA_ADMIN_PASSWORD"), default);
        log.LogInformation("The password of {UserName} was changed, and they were signed out everywhere.", administrator);
        return 0;
    }

#if CUSTODIA_DEMO
    // Exists only in demo builds, so sample accounts can never reach a customer's database.
    if (args is ["seed-demo", ..])
    {
        if (await Custodia.Migrator.DemoData.SeedAsync(db, args.ElementAtOrDefault(1) ?? "office") is { } password)
            Console.WriteLine($"DEMO READY. Sign in as admin, manager, stocktake or viewer with password: {password}");
        return 0;
    }
#endif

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
    if (builder.Configuration["Database:AppAccount"] is { Length: > 0 } account)
    {
        await AppAccount.GrantAsync(db, account, default);
        log.LogInformation("The API's account {Account} can read and change data, but not the schema or the history.", account);
    }
    log.LogInformation("Database is up to date.");
    return 0;
}
catch (DomainException error)
{
    log.LogError("{Message}", error.Message);
    return 1;
}
catch (Exception error)
{
    log.LogError(error, "Migration failed. Restore the backup if the schema was partly changed.");
    return 1;
}
