using Custodia.Api.Access;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Assets;

/// <summary>What every asset endpoint needs: the caller, their department scope, and the data.</summary>
public sealed class AssetContext(CustodiaDbContext db, CurrentUserContext current, AssetWriter writer, AssetReader reader, TimeProvider clock)
{
    public CustodiaDbContext Db => db;
    public CurrentUserContext Current => current;
    public AssetWriter Writer => writer;
    public AssetReader Reader => reader;
    public DateTimeOffset Now => clock.GetUtcNow();

    public Task<AssetScope> ScopeAsync(CancellationToken ct) =>
        AssetScope.ForAsync(db, current.OrganisationId, current.Required.DepartmentScopeId, ct);

    /// <summary>Assets outside the caller's scope look exactly like assets that do not exist.</summary>
    public async Task<Asset> LoadAsync(Guid id, CancellationToken ct) =>
        await (await ScopeAsync(ct)).Apply(db.Assets).SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiException.NotFound("Asset");

    public async Task<AssetStatus> StatusAsync(StatusKind kind, CancellationToken ct) =>
        await db.AssetStatuses.Where(s => s.Kind == kind && s.IsActive).OrderBy(s => s.SortOrder).FirstOrDefaultAsync(ct)
        ?? throw new DomainException($"No active status of kind {kind} is set up.");
}

public static class AssetEndpoints
{
    private const int MaxBulk = 1000;

    public static void MapAssets(this IEndpointRouteBuilder app)
    {
        var assets = app.MapGroup("/api/assets").WithTags("Assets");
        assets.MapGet("/", Search).Requires(Permissions.AssetsRead);
        assets.MapGet("/{id:guid}", Get).Requires(Permissions.AssetsRead);
        assets.MapGet("/by-tag/{tag}", GetByTag).Requires(Permissions.AssetsRead);
        assets.MapGet("/{id:guid}/history", History).Requires(Permissions.AssetsRead);
        assets.MapPost("/", Create).Requires(Permissions.AssetsWrite);
        assets.MapPut("/{id:guid}", Update).Requires(Permissions.AssetsWrite);
        assets.MapPost("/{id:guid}/status", ChangeStatus).Requires(Permissions.AssetsWrite);
        assets.MapPost("/{id:guid}/assign", Assign).Requires(Permissions.AssetsAssign);
        assets.MapPost("/{id:guid}/return", Return).Requires(Permissions.AssetsAssign);
        assets.MapPost("/{id:guid}/archive", (Guid id, HttpRequest http, AssetContext x, CancellationToken ct) =>
            Change(id, http, x, a => a.Archive(x.Now), ct)).Requires(Permissions.AssetsArchive);
        assets.MapPost("/{id:guid}/restore", (Guid id, HttpRequest http, AssetContext x, CancellationToken ct) =>
            Change(id, http, x, a => a.Restore(), ct)).Requires(Permissions.AssetsArchive);
        assets.MapPost("/bulk", Bulk).Requires(Permissions.AssetsWrite);
    }

    private static async Task<Page<AssetSummary>> Search(HttpRequest http, AssetContext x, CancellationToken ct, string? search = null,
        Guid? statusId = null, Guid? categoryId = null, Guid? locationId = null, Guid? departmentId = null, Guid? custodianId = null,
        string? condition = null, bool archived = false, DateOnly? warrantyBefore = null, string sort = "tag", bool descending = false,
        int page = 1, int pageSize = 50)
    {
        // Custom field filters look like ?field.{id}=value.
        var fields = new Dictionary<Guid, string>();
        foreach (var (key, value) in http.Query)
            if (key.StartsWith("field.", StringComparison.OrdinalIgnoreCase))
                fields[Guid.TryParse(key.AsSpan(6), out var id) ? id : throw new DomainException("Unknown custom field filter.", key)] = value.ToString();
        return await x.Reader.SearchAsync(new AssetQuery(search, statusId, categoryId, locationId, departmentId, custodianId, condition,
            archived, warrantyBefore, fields, sort, descending, page, pageSize), await x.ScopeAsync(ct), ct);
    }

    private static async Task<IResult> Get(Guid id, HttpResponse response, AssetContext x, CancellationToken ct)
    {
        var detail = await x.Reader.FindAsync(id, await x.ScopeAsync(ct), ct) ?? throw ApiException.NotFound("Asset");
        response.Headers.ETag = ETags.For(detail.Summary.Version);
        return Results.Ok(detail);
    }

    private static async Task<IResult> GetByTag(string tag, HttpResponse response, AssetContext x, CancellationToken ct)
    {
        var normalised = Guard.Normalise(tag);
        var id = await (await x.ScopeAsync(ct)).Apply(x.Db.Assets).Where(a => a.NormalisedTag == normalised).Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Asset");
        return await Get(id, response, x, ct);
    }

    private static async Task<List<HistoryEntry>> History(Guid id, AssetContext x, CancellationToken ct)
    {
        await x.LoadAsync(id, ct);
        return await x.Db.AuditEvents.Where(e => e.RecordId == id).OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(500)
            .Select(e => new HistoryEntry(e.Id, e.At, e.ActorName, e.Action, e.ChangesJson, e.Source)).ToListAsync(ct);
    }

    private static async Task<IResult> Create(AssetInput input, AssetContext x, CancellationToken ct)
    {
        var asset = await x.Writer.CreateAsync(input, await x.ScopeAsync(ct), ct);
        await x.Db.SaveChangesAsync(ct);
        return Results.Created($"/api/assets/{asset.Id}", new RecordVersion(asset.Id, asset.Version));
    }

    private static async Task<IResult> Update(Guid id, AssetInput input, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var asset = await x.LoadAsync(id, ct);
        http.RequireMatch(asset);
        await x.Writer.UpdateAsync(asset, input, await x.ScopeAsync(ct), ct);
        await x.Db.SaveChangesAsync(ct);
        return Results.Ok(new RecordVersion(asset.Id, asset.Version));
    }

    private static async Task<IResult> Change(Guid id, HttpRequest http, AssetContext x, Action<Asset> change, CancellationToken ct)
    {
        var asset = await x.LoadAsync(id, ct);
        http.RequireMatch(asset);
        change(asset);
        await x.Db.SaveChangesAsync(ct);
        return Results.Ok(new RecordVersion(asset.Id, asset.Version));
    }

    private static async Task<IResult> ChangeStatus(Guid id, ChangeStatusRequest request, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        if (!await x.Db.AssetStatuses.AnyAsync(s => s.Id == request.StatusId && s.IsActive, ct))
            throw new DomainException("The status does not exist.", "StatusId");
        return await Change(id, http, x, a => a.ChangeStatus(request.StatusId, x.Current.Id, request.Reason, x.Now), ct);
    }

    private static async Task<IResult> Assign(Guid id, AssignRequest request, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        if (!await x.Db.People.AnyAsync(p => p.Id == request.CustodianId && p.IsActive, ct))
            throw new DomainException("The person does not exist or is inactive.", "CustodianId");
        var asset = await x.LoadAsync(id, ct);
        var kind = await x.Db.AssetStatuses.Where(s => s.Id == asset.StatusId).Select(s => s.Kind).SingleAsync(ct);
        if (asset.ArchivedAt is not null || kind is StatusKind.Retired or StatusKind.Lost or StatusKind.OutOfService)
            throw new DomainException("This asset cannot be assigned while it is archived, retired, lost or out of service.");
        var assigned = await x.StatusAsync(StatusKind.Assigned, ct);
        return await Change(id, http, x, a =>
        {
            a.CustodianId = request.CustodianId;
            a.ChangeStatus(assigned.Id, x.Current.Id, request.Reason, x.Now);
        }, ct);
    }

    private static async Task<IResult> Return(Guid id, ReturnRequest request, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var asset = await x.LoadAsync(id, ct);
        if (asset.CustodianId is null) throw new DomainException("This asset is not assigned to anyone.");
        if (request.LocationId is { } location && !await x.Db.Locations.AnyAsync(l => l.Id == location, ct))
            throw new DomainException("The location does not exist.", "LocationId");
        var available = await x.StatusAsync(StatusKind.Available, ct);
        return await Change(id, http, x, a =>
        {
            a.CustodianId = null;
            a.LocationId = request.LocationId ?? a.LocationId;
            a.ChangeStatus(available.Id, x.Current.Id, request.Reason, x.Now);
        }, ct);
    }

    private static async Task<IResult> Bulk(BulkEditRequest request, AssetContext x, CancellationToken ct)
    {
        if (request.Assets is not { Count: > 0 and <= MaxBulk }) throw new DomainException($"Choose between 1 and {MaxBulk} assets.", "Assets");
        if (request.CustodianId is not null && !x.Current.Can(Permissions.AssetsAssign)) throw ApiException.Forbidden();
        if (request.Archived is not null && !x.Current.Can(Permissions.AssetsArchive)) throw ApiException.Forbidden();
        await Exists<AssetStatus>(x, request.StatusId, "StatusId", ct);
        await Exists<AssetCategory>(x, request.CategoryId, "CategoryId", ct);
        await Exists<Location>(x, request.LocationId, "LocationId", ct);
        await Exists<Department>(x, request.DepartmentId, "DepartmentId", ct);
        await Exists<Person>(x, request.CustodianId, "CustodianId", ct);

        var scope = await x.ScopeAsync(ct);
        if (request.DepartmentId is not null) scope.CheckDepartment(request.DepartmentId);
        var versions = request.Assets.DistinctBy(a => a.Id).ToDictionary(a => a.Id, a => a.Version);
        var ids = versions.Keys.ToList();
        var assets = await scope.Apply(x.Db.Assets).Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (assets.Count != ids.Count) throw ApiException.NotFound("One of the assets");
        if (assets.Exists(a => a.Version != versions[a.Id])) throw ApiException.Conflict();

        foreach (var asset in assets)
        {
            asset.CategoryId = request.CategoryId ?? asset.CategoryId;
            asset.LocationId = request.LocationId ?? asset.LocationId;
            asset.DepartmentId = request.DepartmentId ?? asset.DepartmentId;
            asset.CustodianId = request.CustodianId ?? asset.CustodianId;
            if (request.StatusId is { } status) asset.ChangeStatus(status, x.Current.Id, request.Reason, x.Now);
            if (request.Archived == true) asset.Archive(x.Now);
            if (request.Archived == false) asset.Restore();
        }
        await x.Db.SaveChangesAsync(ct); // one transaction
        return Results.Ok(assets.Select(a => new RecordVersion(a.Id, a.Version)));
    }

    private static async Task Exists<T>(AssetContext x, Guid? id, string field, CancellationToken ct) where T : MutableEntity
    {
        if (id is { } key && !await x.Db.Set<T>().AnyAsync(e => e.Id == key, ct))
            throw new DomainException("The chosen record does not exist.", field);
    }
}
