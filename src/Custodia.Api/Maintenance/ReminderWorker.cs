using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reminders;
using Custodia.Infrastructure.Settings;

namespace Custodia.Api.Maintenance;

/// <summary>Sends the daily reminder email from the chosen hour onwards. See <see cref="ReminderRetries"/> for what happens after a failure.</summary>
public sealed class ReminderWorker(IServiceScopeFactory scopes, OrganisationCalendar calendar, TimeProvider clock, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        var retries = new ReminderRetries();
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                // Read each time, because an administrator can change them while the server runs.
                var settings = await scope.ServiceProvider.GetRequiredService<SettingsStore>().EmailAsync(stoppingToken);
                if (calendar.Now.Hour >= settings.Hour && retries.MayTry(calendar.Today, settings, clock.GetUtcNow()))
                    await scope.ServiceProvider.GetRequiredService<ReminderDigest>().SendAsync(settings, stoppingToken);
            }
            catch (IntegrationException e)
            {
                retries.Failed(e, clock.GetUtcNow());
                log.LogWarning(e, "{Outcome}", e.Failure switch
                {
                    Failure.Temporary => $"The reminder email could not be sent. It is tried at most {ReminderRetries.Most} times a day.",
                    Failure.Unknown => "The reminder email may have been sent. It is not tried again today, so that nobody gets it twice.",
                    _ => "The reminder email was refused. It is not tried again today unless the email settings change.",
                });
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The reminder email could not be prepared or sent."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
