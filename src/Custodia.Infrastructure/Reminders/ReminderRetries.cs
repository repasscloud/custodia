using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;

namespace Custodia.Infrastructure.Reminders;

/// <summary>When today's reminder email may be tried again after a failure that is certain not to have sent it.</summary>
public sealed class ReminderRetries
{
    public const int Most = 6;
    private (DateOnly Day, EmailSettings? Settings) _for;
    private int _tries;
    private DateTimeOffset _next;
    /// <summary>The service asked not to be called before this.</summary>
    private DateTimeOffset _asked;

    /// <summary>A new day, or new settings, start afresh. Only another account ends the wait that a service asked for.</summary>
    public bool MayTry(DateOnly day, EmailSettings settings, DateTimeOffset now)
    {
        if (_for.Settings is { } before && !settings.SameAccount(before)) _asked = default;
        if (_for != (day, settings)) (_for, _tries, _next) = ((day, settings), 0, now);
        return _tries < Most && now >= _next && now >= _asked;
    }

    /// <summary>Waits 10 minutes, then twice as long each time, and at least as long as the service asked.</summary>
    public void Failed(IntegrationException error, DateTimeOffset now)
    {
        // Trying a wrong password again and again can lock the account.
        if (error.Failure != Failure.Temporary) { _tries = Most; return; }
        _next = now + TimeSpan.FromMinutes(10 * (1 << _tries++));
        if (error.RetryAfter is { } wait) _asked = wait < DateTimeOffset.MaxValue - now ? now + wait : DateTimeOffset.MaxValue;
    }
}
