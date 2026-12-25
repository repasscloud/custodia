using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Custody;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Custody;

public static class ChecklistEndpoints
{
    public static void MapChecklists(this IEndpointRouteBuilder app)
    {
        var kits = app.MapGroup("/api/kits").WithTags("Checklists");
        kits.MapGet("/", async (AssetContext x, CancellationToken ct) => (await x.Db.Kits.AsNoTracking().OrderBy(k => k.Name).ToListAsync(ct)).Select(Dto)).Requires(Permissions.StructureRead);
        kits.MapPost("/", async (KitInput input, AssetContext x, CancellationToken ct) => await SaveKit(new Kit(x.Current.OrganisationId), input, x, ct)).Requires(Permissions.StructureWrite);
        kits.MapPut("/{id:guid}", async (Guid id, KitInput input, HttpRequest http, AssetContext x, CancellationToken ct) =>
        {
            var kit = await LoadKit(id, x, ct);
            http.RequireMatch(kit);
            return await SaveKit(kit, input, x, ct);
        }).Requires(Permissions.StructureWrite);
        kits.MapDelete("/{id:guid}", async (Guid id, HttpRequest http, AssetContext x, CancellationToken ct) =>
        {
            var kit = await LoadKit(id, x, ct);
            http.RequireMatch(kit);
            x.Db.Remove(kit);
            await x.Db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Requires(Permissions.StructureWrite);

        var lists = app.MapGroup("/api/checklists").WithTags("Checklists").Requires(Permissions.AssetsAssign);
        lists.MapGet("/", List);
        lists.MapGet("/search", Search);
        lists.MapGet("/{id:guid}", async (Guid id, AssetContext x, CancellationToken ct) => await ShowAsync((await LoadAsync(id, x, ct)).Id, x, ct));
        lists.MapPost("/", Create);
        lists.MapPost("/{id:guid}/items/{itemId:guid}/complete", CompleteItem);
        lists.MapPost("/{id:guid}/items/{itemId:guid}/skip", (Guid id, Guid itemId, SkipItemRequest request, AssetContext x, CancellationToken ct) =>
            Change(id, x, (list, _) => { list.RequireOpen(); Item(list, itemId).Skip(request.Reason, x.Current.Id); return Task.CompletedTask; }, "checklist_item_skipped", itemId, ct));
        lists.MapPost("/{id:guid}/refresh", (Guid id, AssetContext x, CancellationToken ct) => Change(id, x, async (list, _) =>
        {
            foreach (var a in await NotListedAsync(list, x, ct)) list.Add(a.Name, a.CategoryId, a.Id);
        }, "checklist_refreshed", null, ct));
        lists.MapPost("/{id:guid}/complete", (Guid id, AssetContext x, CancellationToken ct) => Change(id, x, async (list, _) =>
        {
            if ((await NotListedAsync(list, x, ct)).Count is > 0 and var extra)
                throw new DomainException($"This person now holds {extra} more asset(s) that are not on the list. Refresh the list first.");
            list.Complete(x.Now);
        }, null, null, ct));
        lists.MapPost("/{id:guid}/cancel", (Guid id, AssetContext x, CancellationToken ct) => Change(id, x, (list, _) => { list.Cancel(x.Now); return Task.CompletedTask; }, null, null, ct));
    }

    private static KitDto Dto(Kit kit) => new(kit.Id, kit.Version, kit.Name, kit.Items.ConvertAll(i => new KitItemDto(i.Description, i.CategoryId)));
    private static async Task<Kit> LoadKit(Guid id, AssetContext x, CancellationToken ct) => await x.Db.Kits.SingleOrDefaultAsync(k => k.Id == id, ct) ?? throw ApiException.NotFound("Kit");

    private static async Task<KitDto> SaveKit(Kit kit, KitInput input, AssetContext x, CancellationToken ct)
    {
        kit.Update(input.Name, (input.Items ?? []).Select(i => new KitItem(i.Description, i.CategoryId)));
        var categories = kit.Items.Where(i => i.CategoryId is not null).Select(i => i.CategoryId!.Value).Distinct().ToList();
        if (await x.Db.AssetCategories.CountAsync(c => categories.Contains(c.Id), ct) != categories.Count) throw new DomainException("The category does not exist.", "Items");
        if (x.Db.Entry(kit).State == EntityState.Detached) x.Db.Add(kit);
        await x.Db.SaveChangesAsync(ct);
        return Dto(kit);
    }

    private static async Task<IQueryable<Person>> PeopleAsync(AssetContext x, CancellationToken ct) =>
        (await x.ScopeAsync(ct)).DepartmentIds is { } ids ? x.Db.People.Where(p => p.DepartmentId != null && ids.Contains(p.DepartmentId.Value)) : x.Db.People;

    private static async Task<Checklist> LoadAsync(Guid id, AssetContext x, CancellationToken ct)
    {
        var people = await PeopleAsync(x, ct);
        return await x.Db.Checklists.Include(c => c.Items).SingleOrDefaultAsync(c => c.Id == id && people.Any(p => p.Id == c.PersonId), ct) ?? throw ApiException.NotFound("Checklist");
    }

    private static ChecklistItem Item(Checklist list, Guid id) => list.Items.FirstOrDefault(i => i.Id == id) ?? throw ApiException.NotFound("Item");

    private static async Task<List<(Guid Id, string Name, Guid CategoryId)>> NotListedAsync(Checklist list, AssetContext x, CancellationToken ct)
    {
        if (list.Kind != ChecklistKind.Return) return [];
        var held = await (await x.ScopeAsync(ct)).Apply(x.Db.Assets).Where(a => a.CustodianId == list.PersonId && a.ArchivedAt == null).OrderBy(a => a.NormalisedTag)
            .Select(a => new { a.Id, a.Name, a.CategoryId }).ToListAsync(ct);
        return held.Where(a => list.Items.All(i => i.AssetId != a.Id)).Select(a => (a.Id, a.Name, a.CategoryId)).ToList();
    }

    private static async Task<List<ChecklistDto>> DtosAsync(IQueryable<Checklist> lists, AssetContext x, CancellationToken ct)
    {
        var rows = await lists.AsNoTracking().Include(c => c.Items).ToListAsync(ct);
        var people = rows.Select(c => c.PersonId).ToHashSet();
        var assetIds = rows.SelectMany(c => c.Items).Where(i => i.AssetId is not null).Select(i => i.AssetId!.Value).ToHashSet();
        var users = rows.SelectMany(c => c.Items).Where(i => i.DoneBy is not null).Select(i => i.DoneBy!.Value).ToHashSet();
        var names = await x.Db.People.Where(p => people.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var assets = await x.Db.Assets.Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Tag, a.Name }).ToDictionaryAsync(a => a.Id, ct);
        var by = await x.Db.Users.Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return rows.ConvertAll(c => new ChecklistDto(c.Id, c.Version, c.Kind.ToString(), c.Status.ToString(), c.PersonId, names[c.PersonId], c.Title, c.Due,
            c.Items.Count(i => i.IsClosed), c.Items.Count, c.Items.OrderBy(i => i.Position).Select(i =>
            {
                var asset = i.AssetId is { } id ? assets.GetValueOrDefault(id) : null;
                return new ChecklistItemDto(i.Id, i.Position, i.Description, i.CategoryId, i.AssetId, asset?.Tag, asset?.Name, i.DoneAt is not null, i.SkipReason, i.DoneAt,
                    i.DoneBy is { } user ? by.GetValueOrDefault(user) : null);
            }).ToList()));
    }

    private static async Task<ChecklistDto> ShowAsync(Guid id, AssetContext x, CancellationToken ct) => (await DtosAsync(x.Db.Checklists.Where(c => c.Id == id), x, ct))[0];

    private static async Task<List<ChecklistDto>> List(AssetContext x, CancellationToken ct, bool closed = false, Guid? personId = null)
    {
        var people = await PeopleAsync(x, ct);
        var lists = x.Db.Checklists.Where(c => c.Status == ChecklistStatus.Open != closed && people.Any(p => p.Id == c.PersonId));
        if (personId is { } person) lists = lists.Where(c => c.PersonId == person);
        return await DtosAsync(lists.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(200), x, ct);
    }

    private sealed class Row { public required Checklist List { get; init; } public required Person Person { get; init; } }

    /// <param name="show">open (default), overdue, finished (completed or cancelled) or all.</param>
    /// <param name="kind">Onboarding or Return.</param>
    /// <param name="search">Every word must match the title, or the person's name, email or employee number.</param>
    private static async Task<Page<ChecklistSummary>> Search(AssetContext x, OrganisationCalendar calendar, CancellationToken ct, string show = "open", string? kind = null, string? search = null,
        string sort = "due", bool descending = false, int page = 1, int pageSize = 50)
    {
        var today = calendar.Today;
        var rows = from c in x.Db.Checklists.AsNoTracking() join p in await PeopleAsync(x, ct) on c.PersonId equals p.Id select new Row { List = c, Person = p };
        rows = show.ToLowerInvariant() switch
        {
            "open" => rows.Where(r => r.List.Status == ChecklistStatus.Open),
            "overdue" => rows.Where(r => r.List.Status == ChecklistStatus.Open && r.List.Due < today),
            "finished" => rows.Where(r => r.List.Status != ChecklistStatus.Open),
            "all" => rows,
            _ => throw new DomainException("Show must be open, overdue, finished or all.", "show"),
        };
        if (kind is not null)
        {
            var wanted = AssetWriter.ParseEnum<ChecklistKind>(kind, "kind");
            rows = rows.Where(r => r.List.Kind == wanted);
        }
        foreach (var w in SearchWords.Of(search))
            rows = rows.Where(r => r.List.Title.ToUpper().Contains(w) || r.Person.Name.ToUpper().Contains(w) || (r.Person.Email != null && r.Person.Email.ToUpper().Contains(w)) ||
                (r.Person.ExternalId != null && r.Person.ExternalId.ToUpper().Contains(w)));
        var ordered = sort.ToLowerInvariant() switch
        {
            // Checklists without a date go last either way. Databases disagree about where nulls belong.
            "due" => descending ? rows.OrderBy(r => r.List.Due == null).ThenByDescending(r => r.List.Due) : rows.OrderBy(r => r.List.Due == null).ThenBy(r => r.List.Due),
            "person" => rows.By(r => r.Person.Name, descending),
            "title" => rows.By(r => r.List.Title, descending),
            "started" => rows.By(r => r.List.CreatedAt, descending),
            _ => throw new DomainException("Checklists cannot be sorted by that column.", "sort"),
        };
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        var found = await ordered.ThenBy(r => r.List.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new ChecklistSummary(r.List.Id, r.List.Version, r.List.Kind.ToString(), r.List.Status.ToString(), r.Person.Id, r.Person.Name, r.List.Title, r.List.Due,
                r.List.Status == ChecklistStatus.Open && r.List.Due < today, r.List.Items.Count(i => i.DoneAt != null || i.SkipReason != null), r.List.Items.Count, r.List.CreatedAt)).ToListAsync(ct);
        return new(found, await rows.CountAsync(ct), page, pageSize);
    }

    private static async Task<IResult> Create(ChecklistInput input, AssetContext x, CancellationToken ct)
    {
        var person = await (await PeopleAsync(x, ct)).SingleOrDefaultAsync(p => p.Id == input.PersonId, ct) ?? throw new DomainException("The person does not exist.", "PersonId");
        var kind = AssetWriter.ParseEnum<ChecklistKind>(input.Kind, "Kind");
        var list = new Checklist(x.Current.OrganisationId, kind, person.Id, input.Title ?? $"{(kind == ChecklistKind.Onboarding ? "Onboarding" : "Return")}: {person.Name}", input.Due);
        if (kind == ChecklistKind.Onboarding)
        {
            if (!person.IsActive) throw new DomainException("This person is inactive.", "PersonId");
            foreach (var item in (await LoadKit(input.KitId ?? throw new DomainException("Choose a kit.", "KitId"), x, ct)).Items) list.Add(item.Description, item.CategoryId, null);
        }
        else
        {
            foreach (var a in await NotListedAsync(list, x, ct)) list.Add(a.Name, a.CategoryId, a.Id);
            if (list.Items.Count == 0) throw new DomainException("This person holds no assets, so there is nothing to return.");
        }
        x.Db.Add(list);
        await x.Db.SaveChangesAsync(ct);
        return Results.Created($"/api/checklists/{list.Id}", await ShowAsync(list.Id, x, ct));
    }

    private static Task<ChecklistDto> CompleteItem(Guid id, Guid itemId, CompleteItemRequest request, AssetContext x, CancellationToken ct) => Change(id, x, async (list, custody) =>
    {
        list.RequireOpen();
        var item = Item(list, itemId);
        if (item.IsClosed) throw new DomainException("This item is already closed.");
        if (list.Kind == ChecklistKind.Onboarding && request.AssetId is { } given)
        {
            await custody.LockAsync(given, ct);
            var asset = await x.LoadAsync(given, ct);
            if (item.CategoryId is { } category && !(await x.Db.SelfAndDescendantsAsync<AssetCategory>(category, ct)).Contains(asset.CategoryId))
                throw new DomainException($"{asset.Tag} is not the kind of asset this item needs.", "AssetId");
            // Handing over something another person holds must be a deliberate transfer, not a checklist tick.
            if (asset.CustodianId is { } holder && holder != list.PersonId) throw new DomainException($"{asset.Tag} is already with someone else.", "AssetId");
            if (asset.CustodianId is null) await custody.AssignAsync(asset, list.PersonId, list.Title, ct);
        }
        else if (list.Kind == ChecklistKind.Onboarding && item.CategoryId is not null) throw new DomainException("Choose the asset that was handed over.", "AssetId");
        else if (list.Kind == ChecklistKind.Return && item.AssetId is { } due)
        {
            await custody.LockAsync(due, ct);
            var asset = await x.LoadAsync(due, ct);
            // Already returned some other way: tick it off without touching whoever has it now.
            if (asset.CustodianId == list.PersonId) await custody.ReturnAsync(asset, request.LocationId, LoanEndpoints.Condition(request.Condition), list.Title, ct);
        }
        item.Done(list.Kind == ChecklistKind.Onboarding ? request.AssetId : null, x.Current.Id, x.Now);
    }, "checklist_item_done", itemId, ct);

    private static async Task<ChecklistDto> Change(Guid id, AssetContext x, Func<Checklist, CustodyService, Task> change, string? audit, Guid? itemId, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        // Two people ticking items at once take turns, so an asset cannot be handed over twice.
        await x.Db.Checklists.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(l => l.Version, l => l.Version), ct);
        var list = await LoadAsync(id, x, ct);
        await change(list, x.Custody);
        if (audit is not null) x.Db.Audit(list.OrganisationId, audit, "Checklist", id, new { itemId });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await ShowAsync(id, x, ct);
    }
}
