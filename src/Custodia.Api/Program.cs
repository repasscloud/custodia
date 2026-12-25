using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Attachments;
using Custodia.Api.Custody;
using Custodia.Api.Http;
using Custodia.Api.Importing;
using Custodia.Api.Labels;
using Custodia.Api.Licensing;
using Custodia.Api.Maintenance;
using Custodia.Api.Reporting;
using Custodia.Api.Settings;
using Custodia.Api.Stocktakes;
using Custodia.Api.Structure;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Custody;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Importing;
using Custodia.Infrastructure.Microsoft365;
using Custodia.Infrastructure.People;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reminders;
using Custodia.Infrastructure.Settings;
using Custodia.Infrastructure.Storage;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddCustodiaAccess();
builder.Services.AddCustodiaDatabase(builder.Configuration);
builder.Services.AddCustodiaLicensing(builder.Configuration);
builder.Services.AddCustodiaReports(builder.Configuration);
builder.Services.AddScoped<AssetWriter>().AddScoped<AssetReader>().AddScoped<ScanLookup>().AddScoped<CustodyService>().AddScoped<AssetContext>().AddScoped<AssetImporter>();
builder.Services.AddSingleton(StorageSettings.Read(builder.Configuration)).AddSingleton<S3Clients>().AddScoped<FileStorage>().AddScoped<FileCheck>();
builder.Services.AddSingleton(s => OrganisationCalendar.From(s.GetRequiredService<TimeProvider>(), builder.Configuration));
builder.Services.AddSingleton(EmailSettings.Read(builder.Configuration)).AddTransient<IEmailSender, EmailSender>().AddSingleton<Custodia.Api.Settings.TestEmailLimit>();
// Never follows a redirect, which could carry an API key to another address.
builder.Services.AddHttpClient<EmailApis>(c => c.Timeout = TimeSpan.FromSeconds(30)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<MicrosoftGraph>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<ISecretProtector, SecretProtector>().AddScoped<SettingsStore>();
builder.Services.AddScoped<ReminderService>().AddScoped<ReminderDigest>().AddHostedService<ReminderWorker>();
builder.Services.AddScoped<DirectoryImport>().AddScoped<DailyDirectorySync>().AddHostedService<DirectoryWorker>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddRateLimiter(o =>
{
    // Per address, on top of the per-account lock, to slow down guessing across many accounts.
    o.AddPolicy("sign-in", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = context.RequestServices.GetRequiredService<IConfiguration>().GetValue("Sessions:SignInsPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
        }));
    o.OnRejected = (context, ct) => new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(
        ApiExceptionHandler.Problem(429, "rate_limited", "Too many attempts. Wait a minute and try again."), options: null,
        contentType: "application/problem+json", cancellationToken: ct));
    o.RejectionStatusCode = 429;
});

var app = builder.Build();

// Usage: Custodia.Api check-files. It is here and not in the migrator because only the API has the files and the key.
if (args is ["check-files"])
{
    await using var scope = app.Services.CreateAsyncScope();
    var result = await scope.ServiceProvider.GetRequiredService<FileCheck>().RunAsync(default);
    foreach (var problem in result.Problems) Console.WriteLine(problem);
    foreach (var (place, count) in result.Unreachable) Console.WriteLine($"{place} Not checked: {count}.");
    Console.WriteLine($"Photos and documents checked: {result.Checked}. {(result.IsComplete ? "All are there and unchanged." : "Problems were found.")}");
    Environment.ExitCode = result.IsComplete ? 0 : 1;
    return;
}

app.UseExceptionHandler();
// Gives empty error responses (404, 405...) a problem+json body.
app.UseStatusCodePages();
app.UseWebApp();
app.UseApiVersioning();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseSeats();

app.MapOpenApi().AllowAnonymous();
// Liveness deliberately runs no dependency checks: a database outage must not restart the container.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();
app.MapCapabilities();
app.MapAccess();
app.MapSingleSignOn();
app.MapLicensing();
app.MapStructure();
app.MapAssets();
app.MapAttachments();
app.MapImports();
app.MapLabels();
app.MapLoans();
app.MapChecklists();
app.MapMaintenance();
app.MapReports();
app.MapStocktakes();
app.MapSettings();
app.MapDirectory();
app.MapWebApp();

app.Run();

public partial class Program;
