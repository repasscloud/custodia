using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Maintenance;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Maintenance;

public static class MaintenanceEndpoints
{
    public static void MapMaintenance(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/reminders", async (ReminderService reminders, AssetContext x, CancellationToken ct, int days = 30) =>
            await reminders.DueAsync(await x.ScopeAsync(ct), Math.Clamp(days, 0, 366), ct)).WithTags("Maintenance").Requires(Permissions.AssetsRead);

        var plans = app.MapGroup("/api/maintenance/plans").WithTags("Maintenance");
        plans.MapGet("/", ListPlans).Requires(Permissions.AssetsRead);
        plans.MapGet("/{id:guid}", async (Guid id, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            await Project(Rows(x, x.Db.MaintenancePlans.AsNoTracking().Where(p => p.Id == id), await AssetsAsync(x, ct)), calendar.Today).SingleOrDefaultAsync(ct)
                ?? throw ApiException.NotFound("Maintenance plan")).Requires(Permissions.AssetsRead);
        app.MapPost("/api/assets/{assetId:guid}/maintenance-plans", CreatePlan).WithTags("Maintenance").Requires(Permissions.MaintenanceWrite);
        plans.MapPut("/{id:guid}", UpdatePlan).Requires(Permissions.MaintenanceWrite);

        var jobs = app.MapGroup("/api/maintenance/jobs").WithTags("Maintenance");
        jobs.MapGet("/", ListJobs).Requires(Permissions.AssetsRead);
        jobs.MapGet("/{id:guid}", async (Guid id, AssetContext x, CancellationToken ct) =>
            await Project(Rows(x, x.Db.MaintenanceJobs.AsNoTracking().Where(j => j.Id == id), await AssetsAsync(x, ct))).SingleOrDefaultAsync(ct)
                ?? throw ApiException.NotFound("Maintenance job")).Requires(Permissions.AssetsRead);
        jobs.MapPost("/", OpenJob).Requires(Permissions.MaintenanceWrite);
        jobs.MapPost("/{id:guid}/complete", CompleteJob).Requires(Permissions.MaintenanceWrite);
        jobs.MapPost("/{id:guid}/cancel", CancelJob).Requires(Permissions.MaintenanceWrite);
    }

    private static async Task<IQueryable<Asset>> AssetsAsync(AssetContext x, CancellationToken ct) => (await x.ScopeAsync(ct)).Apply(x.Db.Assets);

    private sealed class PlanRow { public required MaintenancePlan Plan { get; init; } public required Asset Asset { get; init; } public string? Supplier { get; init; } }
    private sealed class JobRow { public required MaintenanceJob Job { get; init; } public required Asset Asset { get; init; } public string? Supplier { get; init; } }

    private static IQueryable<PlanRow> Rows(AssetContext x, IQueryable<MaintenancePlan> plans, IQueryable<Asset> assets) =>
        from p in plans join a in assets on p.AssetId equals a.Id
        select new PlanRow { Plan = p, Asset = a, Supplier = x.Db.Suppliers.Where(s => s.Id == p.SupplierId).Select(s => s.Name).FirstOrDefault() };

    private static IQueryable<JobRow> Rows(AssetContext x, IQueryable<MaintenanceJob> jobs, IQueryable<Asset> assets) =>
        from j in jobs join a in assets on j.AssetId equals a.Id
        select new JobRow { Job = j, Asset = a, Supplier = x.Db.Suppliers.Where(s => s.Id == j.SupplierId).Select(s => s.Name).FirstOrDefault() };

    private static IQueryable<MaintenancePlanDto> Project(IQueryable<PlanRow> rows, DateOnly today) => rows.Select(r => new MaintenancePlanDto(
        r.Plan.Id, r.Plan.Version, r.Asset.Id, r.Asset.Tag, r.Asset.Name, r.Plan.Kind.ToString(), r.Plan.Name, r.Plan.NextDue, r.Plan.IsActive && r.Plan.NextDue < today, r.Plan.IntervalMonths,
        r.Plan.SupplierId, r.Supplier, r.Plan.IsActive));

    private static IQueryable<MaintenanceJobDto> Project(IQueryable<JobRow> rows) => rows.Select(r => new MaintenanceJobDto(
        r.Job.Id, r.Job.Version, r.Asset.Id, r.Asset.Tag, r.Asset.Name, r.Job.PlanId, r.Job.Kind.ToString(), r.Job.Status.ToString(), r.Job.Title, r.Supplier, r.Job.Notes, r.Job.CreatedAt,
        r.Job.CompletedOn, r.Job.Outcome == null ? null : r.Job.Outcome.Value.ToString(), r.Job.Cost, r.Job.Currency, r.Job.Reference, r.Job.ValidUntil));

    /// <param name="search">Every word must match the asset's tag, serial number or name, the plan's name or the supplier.</param>
    private static async Task<Page<MaintenancePlanDto>> ListPlans(OrganisationCalendar calendar, AssetContext x, CancellationToken ct, Guid? assetId = null, bool includeInactive = false,
        string? search = null, string? kind = null, Guid? supplierId = null, bool overdue = false, string sort = "due", bool descending = false, int page = 1, int pageSize = 50)
    {
        var (today, wanted) = (calendar.Today, Kind(kind));
        var rows = Rows(x, x.Db.MaintenancePlans.AsNoTracking().Where(p => (assetId == null || p.AssetId == assetId) && (includeInactive || p.IsActive) && (wanted == null || p.Kind == wanted) &&
            (supplierId == null || p.SupplierId == supplierId) && (!overdue || (p.IsActive && p.NextDue < today))), await AssetsAsync(x, ct));
        foreach (var w in SearchWords.Of(search))
            rows = rows.Where(r => r.Asset.NormalisedTag.Contains(w) || r.Asset.Name.ToUpper().Contains(w) || (r.Asset.SerialNumber != null && r.Asset.SerialNumber.ToUpper().Contains(w)) ||
                r.Plan.Name.ToUpper().Contains(w) || (r.Supplier != null && r.Supplier.ToUpper().Contains(w)));
        var ordered = sort.ToLowerInvariant() switch
        {
            "due" => rows.By(r => r.Plan.NextDue, descending),
            "tag" => rows.By(r => r.Asset.NormalisedTag, descending),
            "asset" => rows.By(r => r.Asset.Name, descending),
            "name" => rows.By(r => r.Plan.Name, descending),
            "supplier" => rows.By(r => r.Supplier, descending),
            _ => throw new DomainException("Plans cannot be sorted by that column.", "sort"),
        };
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        return new(await Project(ordered.ThenBy(r => r.Plan.Id).Skip((page - 1) * pageSize).Take(pageSize), today).ToListAsync(ct), await rows.CountAsync(ct), page, pageSize);
    }

    /// <param name="search">Every word must match the asset's tag, serial number or name, the work's title or reference, or the supplier.</param>
    private static async Task<Page<MaintenanceJobDto>> ListJobs(AssetContext x, CancellationToken ct, Guid? assetId = null, string? status = null, string? search = null, string? kind = null,
        Guid? supplierId = null, string sort = "opened", bool descending = true, int page = 1, int pageSize = 50)
    {
        var (state, wanted) = (status is null ? (JobStatus?)null : AssetWriter.ParseEnum<JobStatus>(status, "status"), Kind(kind));
        var rows = Rows(x, x.Db.MaintenanceJobs.AsNoTracking().Where(j => (assetId == null || j.AssetId == assetId) && (state == null || j.Status == state) && (wanted == null || j.Kind == wanted) &&
            (supplierId == null || j.SupplierId == supplierId)), await AssetsAsync(x, ct));
        foreach (var w in SearchWords.Of(search))
            rows = rows.Where(r => r.Asset.NormalisedTag.Contains(w) || r.Asset.Name.ToUpper().Contains(w) || (r.Asset.SerialNumber != null && r.Asset.SerialNumber.ToUpper().Contains(w)) ||
                r.Job.Title.ToUpper().Contains(w) || (r.Job.Reference != null && r.Job.Reference.ToUpper().Contains(w)) || (r.Supplier != null && r.Supplier.ToUpper().Contains(w)));
        var ordered = sort.ToLowerInvariant() switch
        {
            "opened" => rows.By(r => r.Job.CreatedAt, descending),
            "completed" => rows.By(r => r.Job.CompletedOn, descending),
            "tag" => rows.By(r => r.Asset.NormalisedTag, descending),
            "asset" => rows.By(r => r.Asset.Name, descending),
            "title" => rows.By(r => r.Job.Title, descending),
            "supplier" => rows.By(r => r.Supplier, descending),
            _ => throw new DomainException("Work cannot be sorted by that column.", "sort"),
        };
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        return new(await Project(ordered.ThenBy(r => r.Job.Id).Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct), await rows.CountAsync(ct), page, pageSize);
    }

    private static MaintenanceKind? Kind(string? text) => text is null ? null : AssetWriter.ParseEnum<MaintenanceKind>(text, "kind");

    private static async Task CheckSupplier(Guid? id, AssetContext x, CancellationToken ct)
    {
        if (id is { } supplier && !await x.Db.Suppliers.AnyAsync(s => s.Id == supplier, ct)) throw new DomainException("The supplier does not exist.", "SupplierId");
    }

    private static async Task<MaintenancePlanDto> SavePlan(MaintenancePlan plan, MaintenancePlanInput input, OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        await CheckSupplier(input.SupplierId, x, ct);
        plan.Update(AssetWriter.ParseEnum<MaintenanceKind>(input.Kind, "Kind"), input.Name, input.IntervalMonths, input.NextDue, input.SupplierId, input.IsActive);
        if (x.Db.Entry(plan).State == EntityState.Detached) x.Db.Add(plan);
        await x.Db.SaveChangesAsync(ct);
        return await Project(Rows(x, x.Db.MaintenancePlans.Where(p => p.Id == plan.Id), x.Db.Assets), calendar.Today).SingleAsync(ct);
    }

    private static async Task<MaintenancePlanDto> CreatePlan(Guid assetId, MaintenancePlanInput input, OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        var asset = await x.LoadAsync(assetId, ct);
        return await SavePlan(new MaintenancePlan(asset.OrganisationId, asset.Id), input, calendar, x, ct);
    }

    private static async Task<MaintenancePlanDto> UpdatePlan(Guid id, MaintenancePlanInput input, HttpRequest http, OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        var assets = await AssetsAsync(x, ct);
        var plan = await x.Db.MaintenancePlans.SingleOrDefaultAsync(p => p.Id == id && assets.Any(a => a.Id == p.AssetId), ct) ?? throw ApiException.NotFound("Maintenance plan");
        http.RequireMatch(plan);
        return await SavePlan(plan, input, calendar, x, ct);
    }

    private static async Task<MaintenanceJobDto> OpenJob(OpenJobRequest request, AssetContext x, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        await x.Custody.LockAsync(request.AssetId, ct);
        var asset = await x.LoadAsync(request.AssetId, ct);
        if (asset.ArchivedAt is not null) throw new DomainException("This asset is archived.");
        await CheckSupplier(request.SupplierId, x, ct);
        MaintenancePlan? plan = null;
        if (request.PlanId is { } planId)
        {
            plan = await x.Db.MaintenancePlans.SingleOrDefaultAsync(p => p.Id == planId && p.AssetId == asset.Id, ct) ?? throw new DomainException("The plan does not belong to this asset.", "PlanId");
            if (await x.Db.MaintenanceJobs.AnyAsync(j => j.PlanId == planId && j.Status == JobStatus.Open, ct)) throw new DomainException("This plan already has an open job.", "PlanId");
        }
        var kind = request.Kind is null && plan is not null ? plan.Kind : AssetWriter.ParseEnum<MaintenanceKind>(request.Kind, "Kind");
        var job = new MaintenanceJob(asset.OrganisationId, asset.Id, plan?.Id, kind, request.Title ?? plan?.Name ?? "", request.SupplierId ?? plan?.SupplierId, request.Notes,
            request.OutOfService ? asset.StatusId : null);
        if (request.OutOfService) asset.ChangeStatus((await x.StatusAsync(StatusKind.OutOfService, ct)).Id, x.Current.Id, job.Title, x.Now);
        x.Db.Add(job);
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await Show(job, x, ct);
    }

    private static async Task<MaintenanceJobDto> Show(MaintenanceJob job, AssetContext x, CancellationToken ct) =>
        await Project(Rows(x, x.Db.MaintenanceJobs.Where(j => j.Id == job.Id), x.Db.Assets)).SingleAsync(ct);

    private static Task<MaintenanceJobDto> CompleteJob(Guid id, CompleteJobRequest request, HttpRequest http, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) => Close(id, http, x, async job =>
    {
        var outcome = AssetWriter.ParseEnum<JobOutcome>(request.Outcome, "Outcome");
        job.Complete(request.CompletedOn, calendar.Today, outcome, request.Cost, request.Currency, request.Reference, request.ValidUntil, request.Notes);
        // Failed work is still due, and a failed asset stays out of service.
        if (outcome == JobOutcome.Failed) return false;
        if (job.PlanId is { } planId) (await x.Db.MaintenancePlans.SingleAsync(p => p.Id == planId, ct)).Advance(request.CompletedOn, request.ValidUntil);
        return true;
    }, ct);

    private static Task<MaintenanceJobDto> CancelJob(Guid id, HttpRequest http, AssetContext x, CancellationToken ct) =>
        Close(id, http, x, job => { job.Cancel(); return Task.FromResult(true); }, ct);

    private static async Task<MaintenanceJobDto> Close(Guid id, HttpRequest http, AssetContext x, Func<MaintenanceJob, Task<bool>> close, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        var assetId = await x.Db.MaintenanceJobs.Where(j => j.Id == id).Select(j => (Guid?)j.AssetId).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Maintenance job");
        await x.Custody.LockAsync(assetId, ct);
        var assets = await AssetsAsync(x, ct);
        var job = await x.Db.MaintenanceJobs.SingleOrDefaultAsync(j => j.Id == id && assets.Any(a => a.Id == j.AssetId), ct) ?? throw ApiException.NotFound("Maintenance job");
        http.RequireMatch(job);
        if (await close(job) && job.StatusBeforeId is not null) await PutBackInService(job, await x.LoadAsync(assetId, ct), x, ct);
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await Show(job, x, ct);
    }

    private static async Task PutBackInService(MaintenanceJob job, Asset asset, AssetContext x, CancellationToken ct)
    {
        var kinds = await x.Db.AssetStatuses.ToDictionaryAsync(s => s.Id, s => s.Kind, ct);
        // Someone may have marked it missing or retired meanwhile, or another job may still need it.
        if (kinds[asset.StatusId] != StatusKind.OutOfService) return;
        if (await x.Db.MaintenanceJobs.AnyAsync(j => j.AssetId == asset.Id && j.Id != job.Id && j.Status == JobStatus.Open && j.StatusBeforeId != null, ct)) return;
        var before = job.StatusBeforeId!.Value;
        var holderExpected = kinds[before] is StatusKind.Assigned or StatusKind.OnLoan;
        // The old status only makes sense if it matches who has the asset now.
        if (kinds[before] == StatusKind.OutOfService || holderExpected != asset.CustodianId is not null)
            before = (await x.StatusAsync(asset.CustodianId is null ? StatusKind.Available : StatusKind.Assigned, ct)).Id;
        asset.ChangeStatus(before, x.Current.Id, $"Finished: {job.Title}", x.Now);
    }
}
