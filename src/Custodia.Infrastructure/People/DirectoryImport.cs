using System.Security.Cryptography;
using System.Text;
using Custodia.Domain.Common;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Microsoft365;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.People;

public sealed record DirectoryGroup(string Id, string Name);

/// <summary>Which people to bring in from Entra ID. They can hold assets; they do not get a login.</summary>
public sealed record DirectorySettings
{
    public string TenantId { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string? Secret { get; init; }
    public bool Daily { get; init; }
    public IReadOnlyList<DirectoryGroup> Groups { get; init; } = [];

    // A method, so that saving the settings does not try to store it.
    public MicrosoftApp App() => new(TenantId, ClientId, Secret ?? throw new IntegrationException("The saved client secret cannot be read, because the server's encryption key has changed. Enter it again."));

    /// <summary>Returns this when usable, otherwise throws with the field to fix.</summary>
    public DirectorySettings Checked()
    {
        if (!MicrosoftApp.IsDirectoryId(TenantId)) throw new DomainException("Enter the directory (tenant) ID from Entra ID.", "TenantId");
        if (!Guid.TryParse(ClientId, out _)) throw new DomainException("Enter the application (client) ID from Entra ID.", "ClientId");
        if (string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the client secret.", "Secret");
        if (Groups.Count > 50 || Groups.Any(g => !Guid.TryParse(g.Id, out _) || g.Name.Length is 0 or > 300)) throw new DomainException("Choose up to 50 groups from the directory.", "Groups");
        return this;
    }

    public override string ToString() => TenantId; // never the secret
}

public enum DirectoryAction { Add, Link, Update, Return, Leave }

/// <param name="Person">Null for someone new.</param>
/// <param name="From">What the directory says. Null for someone who is no longer in the groups at all.</param>
public sealed record DirectoryChange(DirectoryAction Action, Person? Person, DirectoryUser? From, Guid? DepartmentId, int AssetsHeld);

/// <param name="Token">Identifies exactly these changes, so an import does what was previewed or nothing.</param>
/// <param name="Unclear">People who match more than one person in Custodia, so nothing is done.</param>
/// <param name="UnknownDepartments">Department names in the directory that do not exist in Custodia.</param>
public sealed record DirectoryPlan(string Token, int Found, IReadOnlyList<DirectoryChange> Changes, IReadOnlyList<string> Unclear, IReadOnlyList<string> UnknownDepartments);

public sealed class DirectoryImport(CustodiaDbContext db, MicrosoftGraph graph, TimeProvider clock)
{
    /// <summary>Compares the directory with Custodia. Changes nothing. Any doubt about the directory's answer stops it, because a short answer would look like people leaving.</summary>
    public async Task<DirectoryPlan> PlanAsync(DirectorySettings settings, CancellationToken ct)
    {
        if (settings.Groups.Count == 0) throw new DomainException("Choose at least one group first.", "Groups");
        var users = new Dictionary<string, DirectoryUser>();
        foreach (var user in await graph.MembersAsync(settings.App(), settings.Groups.Select(g => g.Id), ct)) users[user.Id] = user;
        if (users.Count == 0) throw new IntegrationException("Microsoft returned nobody in the chosen groups, so nothing was changed.");

        var people = await db.People.ToListAsync(ct);
        var linked = people.Where(p => p.DirectoryId is not null).ToDictionary(p => p.DirectoryId!);
        var others = people.Where(p => p.DirectoryId is null).ToList();
        var byNumber = others.Where(p => p.ExternalId is not null).ToLookup(p => p.ExternalId!, StringComparer.OrdinalIgnoreCase);
        var byEmail = others.Where(p => p.Email is not null).ToLookup(p => p.Email!, StringComparer.OrdinalIgnoreCase);
        var departments = (await db.Departments.AsNoTracking().Where(d => d.IsActive).ToListAsync(ct)).ToLookup(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var held = await db.Assets.Where(a => a.CustodianId != null && a.ArchivedAt == null).GroupBy(a => a.CustodianId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        // Someone typed in earlier is linked rather than added twice. An employee number is better evidence than an email address.
        var matches = users.Values.Where(u => u.IsEnabled && !linked.ContainsKey(u.Id)).ToDictionary(u => u.Id, u =>
            u.EmployeeId is not null && byNumber.Contains(u.EmployeeId) ? byNumber[u.EmployeeId].ToList() : u.Email is null ? [] : byEmail[u.Email].ToList());
        var wantedTwice = matches.Values.SelectMany(m => m).GroupBy(p => p.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var (changes, unclear, unknown) = (new List<DirectoryChange>(), new List<string>(), new SortedSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var user in users.Values.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Id, StringComparer.Ordinal))
        {
            // Two departments with the same name, or none, leaves the person's department alone.
            var named = user.Department is null ? [] : departments[user.Department].ToList();
            if (user.Department is not null && named.Count != 1) unknown.Add(user.Department);
            var department = named.Count == 1 ? named[0].Id : (Guid?)null;
            if (linked.TryGetValue(user.Id, out var person))
            {
                if (!user.IsEnabled) { if (person.IsActive) changes.Add(Leaver(person, user)); }
                else if (!person.IsActive) changes.Add(new(DirectoryAction.Return, person, user, department, 0));
                else if (Differs(person, user, department)) changes.Add(new(DirectoryAction.Update, person, user, department, 0));
                continue;
            }
            if (!user.IsEnabled) continue;
            var match = matches[user.Id];
            if (match.Count > 1 || match.Any(p => wantedTwice.Contains(p.Id))) unclear.Add(user.Email is null ? user.Name : $"{user.Name} ({user.Email})");
            else changes.Add(new(match.Count == 1 ? DirectoryAction.Link : DirectoryAction.Add, match.FirstOrDefault(), user, department, 0));
        }
        changes.AddRange(linked.Values.Where(p => p.IsActive && !users.ContainsKey(p.DirectoryId!)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => Leaver(p, null)));

        DirectoryChange Leaver(Person person, DirectoryUser? user) => new(DirectoryAction.Leave, person, user, null, held.GetValueOrDefault(person.Id));
        return new(TokenFor(changes), users.Count, changes, unclear, [.. unknown]);
    }

    private static bool Differs(Person person, DirectoryUser user, Guid? department) =>
        (person.Name, person.Email, person.ExternalId, person.DepartmentId) != (user.Name, user.Email ?? person.Email, user.EmployeeId ?? person.ExternalId, department ?? person.DepartmentId);

    private static string TokenFor(IEnumerable<DirectoryChange> changes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var c in changes) hash.AppendData(Encoding.UTF8.GetBytes($"{c.Action}\0{c.Person?.Id}\0{c.Person?.Version}\0{c.From}\0{c.DepartmentId}\0{c.AssetsHeld}\n"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Makes the planned changes, all or none. People are never deleted.</summary>
    public async Task<DirectorySync> ApplyAsync(Guid organisationId, DirectoryPlan plan, DirectorySync? run, CancellationToken ct)
    {
        foreach (var c in plan.Changes)
        {
            if (c.Action == DirectoryAction.Leave) { c.Person!.IsActive = false; continue; }
            var (user, person) = (c.From!, c.Person);
            if (person is null) db.Add(person = new Person(organisationId, user.Name));
            person.LinkToDirectory(user.Id);
            // A blank in the directory does not erase what someone entered here.
            person.Update(user.Name, user.Email ?? person.Email, user.EmployeeId ?? person.ExternalId, c.DepartmentId ?? person.DepartmentId);
            if (c.Action != DirectoryAction.Update) person.IsActive = true;
        }
        if (run is null) db.Add(run = new DirectorySync(organisationId, clock.GetUtcNow(), null));
        int Count(params DirectoryAction[] actions) => plan.Changes.Count(c => actions.Contains(c.Action));
        run.Succeeded(Count(DirectoryAction.Add), Count(DirectoryAction.Link, DirectoryAction.Update, DirectoryAction.Return), Count(DirectoryAction.Leave));
        await db.SaveChangesAsync(ct);
        return run;
    }
}

/// <summary>The unattended import. It is more careful than a person looking at a preview.</summary>
public sealed class DailyDirectorySync(CustodiaDbContext db, DirectoryImport import, OrganisationCalendar calendar, TimeProvider clock)
{
    public const int Hour = 2;

    /// <summary>Runs once a day, however many servers there are. Returns null if it already ran or is not wanted.</summary>
    public async Task<DirectorySync?> RunAsync(DirectorySettings? settings, CancellationToken ct)
    {
        if (settings is not { Daily: true, Groups.Count: > 0 } || calendar.Now.Hour < Hour) return null;
        var organisation = await db.Organisations.AsNoTracking().Select(o => o.Id).SingleAsync(ct);
        if (await db.DirectorySyncs.AnyAsync(s => s.OrganisationId == organisation && s.Day == calendar.Today, ct)) return null;
        var run = new DirectorySync(organisation, clock.GetUtcNow(), calendar.Today);
        run.Failed("The import did not finish."); // stands if the server stops part way
        db.Add(run);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return null; } // another server has it
        string problem;
        try
        {
            var plan = await import.PlanAsync(settings, ct);
            var (leaving, active) = (plan.Changes.Count(c => c.Action == DirectoryAction.Leave), await db.People.CountAsync(p => p.DirectoryId != null && p.IsActive, ct));
            if (leaving <= 3 || leaving * 5 <= active) return await import.ApplyAsync(organisation, plan, run, ct);
            problem = $"{leaving} of {active} people would become inactive, which is unusual. Nothing was changed. Preview the import and confirm it if this is right.";
        }
        catch (Exception e) when (e is IntegrationException or DomainException) { problem = e.Message; }
        catch (DbUpdateException) { problem = "Someone was changing the same people at the time. Nothing was changed."; }
        db.ChangeTracker.Clear();
        run = await db.DirectorySyncs.SingleAsync(s => s.Id == run.Id, ct);
        run.Failed(problem);
        await db.SaveChangesAsync(ct);
        return run;
    }
}
