using System.Globalization;
using System.Text;
using Custodia.Contracts;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Domain.Maintenance;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
        found.AddRange(await (from a in assets join p in db.People on a.CustodianId equals p.Id where !p.IsActive orderby p.Name, a.Tag
                              select new ReminderDto("Leaver", a.Id, a.Id, a.Tag, "Still held by " + p.Name + ", who is inactive: " + a.Name, today, true)).Take(MaxPerType).ToListAsync(ct));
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
        // Leavers have no due date of their own, so they come first rather than below everything already overdue.
        return [.. found.OrderByDescending(r => r.Type == "Leaver").ThenBy(r => r.Due).ThenBy(r => r.Title, StringComparer.Ordinal)];
    }
}

public sealed class ReminderDigest(CustodiaDbContext db, ReminderService reminders, OrganisationCalendar calendar, IEmailSender sender, TimeProvider clock)
{
    /// <summary>
    /// Sends today's email at most once, however many servers run. Returns false if there was nothing to do.
    /// The day is marked as sent first, and the mark is only taken away when it is certain that nothing was sent. So a lost answer or a crash can cost one email, but never repeats one.
    /// </summary>
    public async Task<bool> SendAsync(EmailSettings settings, CancellationToken ct)
    {
        if (!settings.SendsReminders) return false;
        var organisation = await db.Organisations.AsNoTracking().FirstOrDefaultAsync(ct);
        if (organisation is null || await db.ReminderEmails.AnyAsync(r => r.OrganisationId == organisation.Id && r.Day == calendar.Today, ct)) return false;
        var due = await reminders.DueAsync(new AssetScope(organisation.Id, null), settings.Days, ct);
        var mark = new ReminderEmail(organisation.Id, calendar.Today, clock.GetUtcNow());
        db.Add(mark);
        // The unique index lets only one server past here.
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return false; }
        if (due.Count == 0) return false;
        try
        {
            // Not stopped halfway when the server shuts down, because then nobody would know whether it was sent.
            await sender.SendAsync(settings, new(settings.To!, $"Custodia: {due.Count(d => d.IsOverdue)} overdue, {due.Count(d => !d.IsOverdue)} coming up", Text(organisation.Name, due)), CancellationToken.None);
        }
        catch (IntegrationException e) when (e.Failure != Failure.Unknown)
        {
            db.Remove(mark);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        return true;
    }

    private static string Text(string organisation, List<ReminderDto> due)
    {
        const int shown = 100;
        var text = new StringBuilder($"{organisation}\n\n");
        foreach (var item in due.Take(shown))
            text.Append(CultureInfo.InvariantCulture, $"{(item.Type == "Leaver" ? "LEFT " : item.IsOverdue ? "OVERDUE " : "")}{item.Due:yyyy-MM-dd}  {item.AssetTag}  {item.Title}\n");
        if (due.Count > shown) text.Append(CultureInfo.InvariantCulture, $"\n...and {due.Count - shown} more. Open Custodia to see them all.\n");
        return text.ToString();
    }
}
