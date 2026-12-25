using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Organisation;
using Custodia.Domain.Stocktakes;
using Custodia.Infrastructure.Assets;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Stocktakes;

public static class StocktakeEndpoints
{
    /// <summary>Not expected on a shelf, so never reported as missing.</summary>
    private static readonly StatusKind[] NotCounted = [StatusKind.Incoming, StatusKind.Lost, StatusKind.Retired];

    public static void MapStocktakes(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stocktakes").WithTags("Stocktakes").Requires(Permissions.StocktakeRun);
        group.MapGet("/", List);
        group.MapGet("/{id:guid}", async (Guid id, HttpResponse response, AssetContext x, CancellationToken ct) => await Show(await LoadAsync(id, x, ct), response, x, ct));
        group.MapGet("/{id:guid}/items", Items);
        group.MapPost("/", Start);
        group.MapPost("/{id:guid}/counts", Count);
        group.MapDelete("/{id:guid}/items/{itemId:guid}/count", Uncount);
        group.MapPost("/{id:guid}/review", (Guid id, HttpRequest http, HttpResponse response, AssetContext x, CancellationToken ct) => Change(id, http, response, x, s => s.SubmitForReview(), ct));
        group.MapPost("/{id:guid}/reopen", (Guid id, HttpRequest http, HttpResponse response, AssetContext x, CancellationToken ct) => Change(id, http, response, x, s => s.Reopen(), ct));
        group.MapPost("/{id:guid}/cancel", (Guid id, HttpRequest http, HttpResponse response, AssetContext x, CancellationToken ct) => Change(id, http, response, x, s => s.Cancel(), ct));
        // Someone other than the counter normally approves changes to the register.
        group.MapPost("/{id:guid}/complete", Complete).Requires(Permissions.StocktakeApprove);
    }

    private static async Task<IQueryable<Stocktake>> VisibleAsync(AssetContext x, CancellationToken ct)
    {
        var scope = await x.ScopeAsync(ct);
        var all = x.Db.Stocktakes.Where(s => s.OrganisationId == scope.OrganisationId);
        return scope.DepartmentIds is { } ids ? all.Where(s => s.DepartmentId != null && ids.Contains(s.DepartmentId.Value)) : all;
    }

    private static async Task<Stocktake> LoadAsync(Guid id, AssetContext x, CancellationToken ct) =>
        await (await VisibleAsync(x, ct)).SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw ApiException.NotFound("Stocktake");

    private static async Task<Dictionary<Guid, StocktakeProgress>> ProgressAsync(AssetContext x, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var counts = await x.Db.StocktakeItems.Where(i => ids.Contains(i.StocktakeId))
            .GroupBy(i => new { i.StocktakeId, i.Outcome, Changed = i.FoundCondition != null && i.FoundCondition != i.ExpectedCondition && i.AssetId != null })
            .Select(g => new { g.Key.StocktakeId, g.Key.Outcome, g.Key.Changed, Count = g.Count() }).ToListAsync(ct);
        return ids.ToDictionary(id => id, id =>
        {
            var mine = counts.Where(c => c.StocktakeId == id).ToList();
            int Of(StocktakeOutcome outcome) => mine.Where(c => c.Outcome == outcome).Sum(c => c.Count);
            int remaining = Of(StocktakeOutcome.Pending), moved = Of(StocktakeOutcome.WrongLocation), verified = Of(StocktakeOutcome.Verified) + moved;
            var expected = verified + remaining;
            // Rounded down, so 100% only ever means everything was counted.
            return new StocktakeProgress(expected, verified, remaining, moved, mine.Where(c => c.Changed).Sum(c => c.Count), Of(StocktakeOutcome.Unexpected),
                Of(StocktakeOutcome.Unknown), expected == 0 ? 100 : Math.Floor(1000m * verified / expected) / 10);
        });
    }

    private static async Task<List<StocktakeDto>> DtosAsync(AssetContext x, IQueryable<Stocktake> stocktakes, CancellationToken ct)
    {
        var rows = await stocktakes.AsNoTracking().Select(s => new
        {
            S = s,
            Location = x.Db.Locations.Where(l => l.Id == s.LocationId).Select(l => l.Name).FirstOrDefault(),
            Department = x.Db.Departments.Where(d => d.Id == s.DepartmentId).Select(d => d.Name).FirstOrDefault(),
            Category = x.Db.AssetCategories.Where(c => c.Id == s.CategoryId).Select(c => c.Name).FirstOrDefault(),
            By = x.Db.Users.Where(u => u.Id == s.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(),
        }).ToListAsync(ct);
        var progress = await ProgressAsync(x, rows.ConvertAll(r => r.S.Id), ct);
        return rows.ConvertAll(r => new StocktakeDto(r.S.Id, r.S.Version, r.S.Name, r.S.Status.ToString(), r.S.LocationId, r.Location, r.S.DepartmentId, r.Department,
            r.S.CategoryId, r.Category, r.By, r.S.CreatedAt, r.S.CompletedAt, progress[r.S.Id]));
    }

    private static async Task<List<StocktakeDto>> List(AssetContext x, CancellationToken ct, bool closed = false)
    {
        var visible = await VisibleAsync(x, ct);
        visible = closed ? visible.Where(s => s.Status == StocktakeStatus.Completed || s.Status == StocktakeStatus.Cancelled)
            : visible.Where(s => s.Status == StocktakeStatus.InProgress || s.Status == StocktakeStatus.Review);
        return await DtosAsync(x, visible.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Take(200), ct);
    }

    private static async Task<IResult> Show(Stocktake stocktake, HttpResponse response, AssetContext x, CancellationToken ct)
    {
        response.Headers.ETag = ETags.For(stocktake.Version);
        return Results.Ok((await DtosAsync(x, x.Db.Stocktakes.Where(s => s.Id == stocktake.Id), ct))[0]);
    }

    private static IQueryable<StocktakeItemDto> Project(AssetContext x, IQueryable<StocktakeItem> items) => items.Select(i => new StocktakeItemDto(
        i.Id, i.AssetId, x.Db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.Tag).FirstOrDefault(),
        x.Db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.Name).FirstOrDefault(), i.Code, i.IsExpected, i.Outcome.ToString(),
        i.ExpectedLocationId, x.Db.Locations.Where(l => l.Id == i.ExpectedLocationId).Select(l => l.Name).FirstOrDefault(),
        i.FoundLocationId, x.Db.Locations.Where(l => l.Id == i.FoundLocationId).Select(l => l.Name).FirstOrDefault(),
        i.ExpectedCondition == null ? null : i.ExpectedCondition.Value.ToString(), i.FoundCondition == null ? null : i.FoundCondition.Value.ToString(),
        i.Note, x.Db.Users.Where(u => u.Id == i.CountedBy).Select(u => u.DisplayName).FirstOrDefault(), i.CountedAt, i.Resolution.ToString()));

    /// <param name="show">Blank for all, "discrepancies" for everything needing review, or one outcome such as Pending.</param>
    private static async Task<Page<StocktakeItemDto>> Items(Guid id, AssetContext x, CancellationToken ct, string? show = null, int page = 1, int pageSize = 100)
    {
        await LoadAsync(id, x, ct);
        var items = x.Db.StocktakeItems.AsNoTracking().Where(i => i.StocktakeId == id);
        if (string.Equals(show, "discrepancies", StringComparison.OrdinalIgnoreCase))
            items = items.Where(i => i.Outcome != StocktakeOutcome.Verified || (i.FoundCondition != null && i.FoundCondition != i.ExpectedCondition));
        else if (!string.IsNullOrEmpty(show))
        {
            var outcome = AssetWriter.ParseEnum<StocktakeOutcome>(show, "show");
            items = items.Where(i => i.Outcome == outcome);
        }
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 500));
        var ordered = items.OrderBy(i => x.Db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.NormalisedTag).FirstOrDefault()).ThenBy(i => i.Id);
        return new(await Project(x, ordered.Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct), await items.CountAsync(ct), page, pageSize);
    }

    private static async Task<IResult> Start(StocktakeInput input, HttpResponse response, AssetContext x, CancellationToken ct)
    {
        var scope = await x.ScopeAsync(ct);
        scope.CheckDepartment(input.DepartmentId);
        await Exists<Location>(input.LocationId, "LocationId");
        await Exists<Department>(input.DepartmentId, "DepartmentId");
        await Exists<AssetCategory>(input.CategoryId, "CategoryId");

        var query = new AssetQuery(LocationId: input.LocationId, DepartmentId: input.DepartmentId, CategoryId: input.CategoryId);
        var expected = await (await x.Reader.FilterAsync(query, scope, ct))
            .Where(a => !x.Db.AssetStatuses.Any(s => s.Id == a.StatusId && NotCounted.Contains(s.Kind)))
            .Select(a => new { a.Id, a.LocationId, a.Condition }).ToListAsync(ct);
        if (expected.Count == 0) throw new DomainException("No assets match, so there is nothing to count.");
        var stocktake = new Stocktake(x.Current.OrganisationId, input.Name, input.LocationId, input.DepartmentId, input.CategoryId, x.Current.Id);
        x.Db.Add(stocktake);
        x.Db.AddRange(expected.Select(a => StocktakeItem.Expected(stocktake.Id, a.Id, a.LocationId, a.Condition)));
        await x.Db.SaveChangesAsync(ct);
        response.Headers.ETag = ETags.For(stocktake.Version);
        return Results.Created($"/api/stocktakes/{stocktake.Id}", (await DtosAsync(x, x.Db.Stocktakes.Where(s => s.Id == stocktake.Id), ct))[0]);

        async Task Exists<T>(Guid? id, string field) where T : MutableEntity
        {
            if (id is { } key && !await x.Db.Set<T>().AnyAsync(e => e.Id == key, ct)) throw new DomainException("The chosen record does not exist.", field);
        }
    }

    private static async Task<IResult> Count(Guid id, CountRequest request, ScanLookup lookup, AssetContext x, CancellationToken ct)
    {
        var condition = request.Condition is null ? (AssetCondition?)null : AssetWriter.ParseEnum<AssetCondition>(request.Condition, "Condition");
        if (request.LocationId is { } location && !await x.Db.Locations.AnyAsync(l => l.Id == location, ct))
            throw new DomainException("The location does not exist.", "LocationId");
        if (request.AssetId is null == string.IsNullOrWhiteSpace(request.Code)) throw new DomainException("Send either a code or an asset.", "Code");
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
            // Reading the status through a write-locked row stops a count slipping in while someone submits or completes.
            await LockAsync(id, x, ct);
            (await LoadAsync(id, x, ct)).RequireCounting();
            var visible = (await x.ScopeAsync(ct)).Apply(x.Db.Assets.AsNoTracking());
            var matches = request.AssetId is { } chosen ? await x.Reader.Summaries(visible.Where(a => a.Id == chosen)).ToListAsync(ct)
                : (await lookup.FindAsync(request.Code!, visible, ct)).Assets;
            if (request.AssetId is not null && matches.Count == 0) throw ApiException.NotFound("Asset");
            if (matches.Count > 1)
            {
                // Two assets share this serial number: the only one still waiting is the likely one, otherwise ask.
                var ids = matches.ConvertAll(m => m.Id);
                var waiting = await x.Db.StocktakeItems.Where(i => i.StocktakeId == id && i.Outcome == StocktakeOutcome.Pending && ids.Contains(i.AssetId!.Value)).Select(i => i.AssetId!.Value).ToListAsync(ct);
                if (waiting.Count != 1) return Results.Ok(new CountResult(null, false, matches, (await ProgressAsync(x, [id], ct))[id]));
                matches.RemoveAll(m => m.Id != waiting[0]);
            }

            StocktakeItem? item;
            if (matches.Count == 1)
            {
                var asset = matches[0];
                item = await x.Db.StocktakeItems.SingleOrDefaultAsync(i => i.StocktakeId == id && i.AssetId == asset.Id, ct);
                if (item is null) x.Db.Add(item = StocktakeItem.Extra(id, asset.Id, asset.LocationId, Enum.Parse<AssetCondition>(asset.Condition)));
            }
            else
            {
                var code = Guard.Required(request.Code, "Code", 200);
                item = await x.Db.StocktakeItems.SingleOrDefaultAsync(i => i.StocktakeId == id && i.Code == code, ct);
                if (item is null) x.Db.Add(item = StocktakeItem.UnknownCode(id, code));
            }
            var before = item.CountedAt is not null;
            item.Count(request.LocationId, condition, request.Note, x.Current.Id, x.Now);
            try { await x.Db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (attempt < 3)
            {
                await transaction.RollbackAsync(ct);
                x.Db.ChangeTracker.Clear();
                continue;
            }
            await transaction.CommitAsync(ct);
            return Results.Ok(new CountResult(await Project(x, x.Db.StocktakeItems.Where(i => i.Id == item.Id)).SingleAsync(ct), before, [], (await ProgressAsync(x, [id], ct))[id]));
        }
    }

    /// <summary>Serialises counting, submitting and completing one stocktake. Other stocktakes are unaffected.</summary>
    private static Task<int> LockAsync(Guid id, AssetContext x, CancellationToken ct) =>
        x.Db.Stocktakes.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, t => t.Status), ct);

    private static async Task<IResult> Uncount(Guid id, Guid itemId, AssetContext x, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        await LockAsync(id, x, ct);
        (await LoadAsync(id, x, ct)).RequireCounting();
        var item = await x.Db.StocktakeItems.SingleOrDefaultAsync(i => i.Id == itemId && i.StocktakeId == id, ct) ?? throw ApiException.NotFound("Item");
        // An expected asset goes back to waiting; anything else only existed because of the scan.
        if (item.IsExpected) item.Uncount();
        else x.Db.Remove(item);
        x.Db.Audit(x.Current.OrganisationId, "count_removed", "Stocktake", id, new { item.AssetId, item.Code });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Change(Guid id, HttpRequest http, HttpResponse response, AssetContext x, Action<Stocktake> change, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        await LockAsync(id, x, ct);
        var stocktake = await LoadAsync(id, x, ct);
        http.RequireMatch(stocktake);
        change(stocktake);
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await Show(stocktake, response, x, ct);
    }

    private static async Task<IResult> Complete(Guid id, CompleteStocktakeRequest request, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        await LockAsync(id, x, ct);
        var stocktake = await LoadAsync(id, x, ct);
        http.RequireMatch(stocktake);
        stocktake.Complete(x.Current.Id, x.Now);

        var leaveAlone = (request.LeaveAlone ?? []).ToHashSet();
        var visible = (await x.ScopeAsync(ct)).Apply(x.Db.Assets);
        var work = await (from i in x.Db.StocktakeItems where i.StocktakeId == id && i.AssetId != null
                          join a in visible on i.AssetId equals a.Id join s in x.Db.AssetStatuses on a.StatusId equals s.Id
                          where i.Outcome != StocktakeOutcome.Verified || (i.FoundCondition != null && i.FoundCondition != a.Condition) || s.Kind == StatusKind.Lost
                          select new { Item = i, Asset = a, s.Kind }).ToListAsync(ct);
        AssetStatus missing = await x.Db.AssetStatuses.Where(s => s.Kind == StatusKind.Lost && s.IsActive).OrderBy(s => s.SortOrder).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("No active status means lost or missing. Add one first."), available = await x.StatusAsync(StatusKind.Available, ct);
        var reason = $"Stocktake: {stocktake.Name}";
        int locations = 0, conditions = 0, lost = 0, stale = 0;
        foreach (var w in work)
        {
            var (item, asset) = (w.Item, w.Asset);
            if (leaveAlone.Contains(item.Id)) { item.Resolve(StocktakeResolution.LeftAlone); continue; }
            // Someone moved, retired or archived it after the list was made, so the count no longer describes it.
            if (asset.ArchivedAt is not null || asset.LocationId != item.ExpectedLocationId || (item.Outcome == StocktakeOutcome.Pending && NotCounted.Contains(w.Kind)))
            {
                item.Resolve(StocktakeResolution.ChangedSince);
                stale++;
                continue;
            }
            var changed = false;
            if (item.Outcome == StocktakeOutcome.Pending)
            {
                if (request.MarkMissing) { asset.ChangeStatus(missing.Id, x.Current.Id, reason, x.Now); lost++; }
                item.Resolve(request.MarkMissing ? StocktakeResolution.MarkedMissing : StocktakeResolution.LeftAlone);
                continue;
            }
            if (request.UpdateLocations && item.FoundLocationId is { } found && found != asset.LocationId) { asset.LocationId = found; locations++; changed = true; }
            if (request.UpdateConditions && item.FoundCondition is { } condition && condition != asset.Condition) { asset.Condition = condition; conditions++; changed = true; }
            // It was listed as missing and someone just held it.
            if (w.Kind == StatusKind.Lost && request.UpdateLocations) { asset.ChangeStatus(available.Id, x.Current.Id, reason + " (found)", x.Now); changed = true; }
            item.Resolve(changed ? StocktakeResolution.Updated : StocktakeResolution.LeftAlone);
        }
        x.Db.Audit(stocktake.OrganisationId, "stocktake_completed", "Stocktake", id, new { locations, conditions, lost, stale });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new CompleteStocktakeResult(locations, conditions, lost, stale));
    }
}
