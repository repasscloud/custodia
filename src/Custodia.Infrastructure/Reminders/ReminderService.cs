using System.Globalization;
using System.Text;
using Custodia.Contracts;
using Custodia.Domain.Custody;
using Custodia.Domain.Maintenance;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MimeKit;

namespace Custodia.Infrastructure.Reminders;

public sealed class ReminderService(CustodiaDbContext db, OrganisationCalendar calendar)
{
    private const int MaxPerType = 500;

    /// <summary>Everything overdue or due within the given days, most urgent first.</summary>
    public async Task<List<ReminderDto>> DueAsync(AssetScope scope, int days, CancellationToken ct)
    {
        var today = calendar.Today;
        var until = today.AddDays(days);
        var assets = scope.Apply(db.Assets.AsNoTracking()).Where(a => a.ArchivedAt == null);
        var found = new List<ReminderDto>();
        found.AddRange(await (from p in db.MaintenancePlans join a in assets on p.AssetId equals a.Id where p.IsActive && p.NextDue <= until orderby p.NextDue
                              select new ReminderDto("Maintenance", p.Id, a.Id, a.Tag, p.Name + ": " + a.Name, p.NextDue, p.NextDue < today)).Take(MaxPerType).ToListAsync(ct));
        // A warranty that has ended needs no action, so only upcoming ones are listed.
        found.AddRange(await assets.Where(a => a.WarrantyExpiry >= today && a.WarrantyExpiry <= until).OrderBy(a => a.WarrantyExpiry)
            .Select(a => new ReminderDto("Warranty", a.Id, a.Id, a.Tag, "Warranty ends: " + a.Name, a.WarrantyExpiry!.Value, false)).Take(MaxPerType).ToListAsync(ct));
        found.AddRange(await (from l in db.Loans join a in assets on l.AssetId equals a.Id join p in db.People on l.PersonId equals p.Id
                              where l.Status == LoanStatus.OnLoan && l.Due <= until orderby l.Due
                              select new ReminderDto("Loan", l.Id, a.Id, a.Tag, "Due back from " + p.Name + ": " + a.Name, l.Due, l.Due < today)).Take(MaxPerType).ToListAsync(ct));
        var people = scope.DepartmentIds is { } ids ? db.People.Where(p => p.DepartmentId != null && ids.Contains(p.DepartmentId.Value)) : db.People;
        found.AddRange(await (from c in db.Checklists join p in people on c.PersonId equals p.Id
                              where c.Status == ChecklistStatus.Open && c.Due != null && c.Due <= until orderby c.Due
                              select new ReminderDto("Checklist", c.Id, null, null, c.Title, c.Due!.Value, c.Due < today)).Take(MaxPerType).ToListAsync(ct));
        return [.. found.OrderBy(r => r.Due).ThenBy(r => r.Title, StringComparer.Ordinal)];
    }
}

public sealed record SmtpSettings
{
    public string? Host { get; init; }
    public int Port { get; init; } = 587;
    /// <summary>StartTls (default), SslOnConnect, or None for a trusted relay on the same network.</summary>
    public SecureSocketOptions Security { get; init; } = SecureSocketOptions.StartTls;
    public string? UserName { get; init; }
    public string? Password { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public int Hour { get; init; } = 7;
    public int Days { get; init; } = 14;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To);
    public static SmtpSettings Read(IConfiguration configuration)
    {
        var c = configuration.GetSection("Reminders");
        int Number(string key, int fallback, int max) => c[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= max ? n : throw new InvalidOperationException($"Reminders:{key} must be a number from 0 to {max}.");
        return new()
        {
            Host = c["Host"], From = c["From"], To = c["To"], UserName = c["UserName"], Password = c["Password"],
            Port = Number("Port", 587, 65535), Hour = Number("Hour", 7, 23), Days = Number("Days", 14, 366),
            Security = c["Security"] is { Length: > 0 } text ? Enum.Parse<SecureSocketOptions>(text, ignoreCase: true) : SecureSocketOptions.StartTls,
        };
    }
}

public interface IEmailSender { Task SendAsync(string subject, string text, CancellationToken ct); }

/// <summary>Uses only the customer's own mail server.</summary>
public sealed class SmtpEmailSender(SmtpSettings settings) : IEmailSender
{
    public async Task SendAsync(string subject, string text, CancellationToken ct)
    {
        var message = new MimeMessage { Subject = subject, Body = new TextPart("plain") { Text = text } };
        message.From.Add(MailboxAddress.Parse(settings.From!));
        message.To.AddRange(InternetAddressList.Parse(settings.To!));
        using var client = new SmtpClient { Timeout = 30_000 };
        await client.ConnectAsync(settings.Host!, settings.Port, settings.Security, ct);
        if (!string.IsNullOrEmpty(settings.UserName)) await client.AuthenticateAsync(settings.UserName, settings.Password ?? "", ct);
        await client.SendAsync(new SmtpSendRequest(message), ct);
        await client.DisconnectAsync(true, ct);
    }
}

public sealed class ReminderDigest(CustodiaDbContext db, ReminderService reminders, OrganisationCalendar calendar, IEmailSender sender, SmtpSettings settings, TimeProvider clock)
{
    /// <summary>Sends today's email once, however many servers run. Returns false if there was nothing to do.</summary>
    public async Task<bool> SendAsync(CancellationToken ct)
    {
        var organisation = await db.Organisations.AsNoTracking().FirstOrDefaultAsync(ct);
        if (organisation is null || await db.ReminderEmails.AnyAsync(r => r.OrganisationId == organisation.Id && r.Day == calendar.Today, ct)) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Add(new ReminderEmail(organisation.Id, calendar.Today, clock.GetUtcNow()));
        // The unique index makes a second server wait here, then fail. If sending fails, the rollback lets the next try send it.
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return false; }
        var due = await reminders.DueAsync(new AssetScope(organisation.Id, null), settings.Days, ct);
        if (due.Count > 0) await sender.SendAsync($"Custodia: {due.Count(d => d.IsOverdue)} overdue, {due.Count(d => !d.IsOverdue)} coming up", Text(organisation.Name, due), ct);
        await transaction.CommitAsync(ct);
        return due.Count > 0;
    }

    private static string Text(string organisation, List<ReminderDto> due)
    {
        const int shown = 100;
        var text = new StringBuilder($"{organisation}\n\n");
        foreach (var item in due.Take(shown))
            text.Append(CultureInfo.InvariantCulture, $"{(item.IsOverdue ? "OVERDUE " : "")}{item.Due:yyyy-MM-dd}  {item.AssetTag}  {item.Title}\n");
        if (due.Count > shown) text.Append(CultureInfo.InvariantCulture, $"\n...and {due.Count - shown} more. Open Custodia to see them all.\n");
        return text.ToString();
    }
}
