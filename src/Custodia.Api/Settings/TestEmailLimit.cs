using System.Threading.RateLimiting;
using Custodia.Api.Http;

namespace Custodia.Api.Settings;

/// <summary>So that the test button cannot be used to flood someone. For the whole server, and counted only for people who may use it.</summary>
public sealed class TestEmailLimit(IConfiguration configuration) : IDisposable
{
    private readonly FixedWindowRateLimiter _limiter = new(new() { PermitLimit = configuration.GetValue("Limits:TestEmailsPerMinute", 5), Window = TimeSpan.FromMinutes(1) });

    public void Take()
    {
        using var lease = _limiter.AttemptAcquire();
        if (!lease.IsAcquired) throw new ApiException(429, "rate_limited", "Too many test emails. Wait a minute and try again.");
    }

    public void Dispose() => _limiter.Dispose();
}
