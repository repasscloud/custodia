using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reminders;

namespace Custodia.Api.Maintenance;

/// <summary>Sends the daily reminder email from the chosen hour onwards, retrying every ten minutes until it works.</summary>
public sealed class ReminderWorker(IServiceScopeFactory scopes, SmtpSettings settings, OrganisationCalendar calendar, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.IsConfigured) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            if (calendar.Now.Hour < settings.Hour) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReminderDigest>().SendAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The reminder email could not be sent. It will be tried again."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
