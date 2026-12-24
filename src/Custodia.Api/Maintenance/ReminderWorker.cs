using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reminders;
using Custodia.Infrastructure.Settings;

namespace Custodia.Api.Maintenance;

/// <summary>Sends the daily reminder email from the chosen hour onwards, retrying every ten minutes until it works.</summary>
public sealed class ReminderWorker(IServiceScopeFactory scopes, OrganisationCalendar calendar, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                // Read each time, because an administrator can change them while the server runs.
                var settings = await scope.ServiceProvider.GetRequiredService<SettingsStore>().EmailAsync(stoppingToken);
                if (calendar.Now.Hour >= settings.Hour) await scope.ServiceProvider.GetRequiredService<ReminderDigest>().SendAsync(settings, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The reminder email could not be sent. It will be tried again."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
