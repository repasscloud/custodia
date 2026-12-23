using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Custody;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Custody;

public static class LoanEndpoints
{
    public static void MapLoans(this IEndpointRouteBuilder app)
    {
        var loans = app.MapGroup("/api/loans").WithTags("Loans");
        loans.MapGet("/", List).Requires(Permissions.AssetsRead);
        loans.MapGet("/{id:guid}", async (Guid id, HttpResponse response, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            await Show(await LoadAsync(id, x, ct), response, calendar, x, ct)).Requires(Permissions.AssetsRead);
        loans.MapPost("/", Create).Requires(Permissions.AssetsAssign);
        loans.MapPost("/{id:guid}/lend", (Guid id, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            Change(id, http, response, custody, calendar, x, (loan, asset) => custody.LendAsync(loan, asset, ct), ct)).Requires(Permissions.AssetsAssign);
        loans.MapPost("/{id:guid}/confirm", (Guid id, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            Change(id, http, response, custody, calendar, x, (loan, _) => { loan.Confirm(x.Now); return Task.CompletedTask; }, ct)).Requires(Permissions.AssetsAssign);
        loans.MapPost("/{id:guid}/cancel", (Guid id, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            Change(id, http, response, custody, calendar, x, (loan, _) => { loan.Cancel(); return Task.CompletedTask; }, ct)).Requires(Permissions.AssetsAssign);
        loans.MapPost("/{id:guid}/extend", (Guid id, ExtendLoanRequest request, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            Change(id, http, response, custody, calendar, x, (loan, _) => { loan.SetDue(request.Due); return custody.RequireFreeAsync(loan, ct); }, ct)).Requires(Permissions.AssetsAssign);
        loans.MapPost("/{id:guid}/return", (Guid id, ReturnLoanRequest request, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct) =>
            Change(id, http, response, custody, calendar, x, (loan, asset) =>
            {
                if (loan.Status != LoanStatus.OnLoan) throw new DomainException("This asset is not on loan.");
                return custody.ReturnAsync(asset, request.LocationId, Condition(request.Condition), request.Note, ct);
            }, ct)).Requires(Permissions.AssetsAssign);
    }

    public static AssetCondition? Condition(string? text) => text is null ? null : AssetWriter.ParseEnum<AssetCondition>(text, "Condition");

    private static async Task<IQueryable<Loan>> VisibleAsync(AssetContext x, CancellationToken ct)
    {
        var assets = (await x.ScopeAsync(ct)).Apply(x.Db.Assets);
        return x.Db.Loans.Where(l => assets.Any(a => a.Id == l.AssetId));
    }

    private static async Task<Loan> LoadAsync(Guid id, AssetContext x, CancellationToken ct) =>
        await (await VisibleAsync(x, ct)).SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Loan");

    private sealed class Row { public required Loan Loan { get; init; } public required Asset Asset { get; init; } public required Person Person { get; init; } }

    private static IQueryable<Row> Rows(AssetContext x, IQueryable<Loan> loans) =>
        from l in loans join a in x.Db.Assets on l.AssetId equals a.Id join p in x.Db.People on l.PersonId equals p.Id
        select new Row { Loan = l, Asset = a, Person = p };

    private static IQueryable<LoanDto> Project(IQueryable<Row> rows, DateOnly today) => rows.Select(r => new LoanDto(
        r.Loan.Id, r.Loan.Version, r.Loan.Status.ToString(), r.Loan.Status == LoanStatus.OnLoan && r.Loan.Due < today, r.Asset.Id, r.Asset.Tag, r.Asset.Name, r.Person.Id, r.Person.Name,
        r.Loan.From, r.Loan.Due, r.Loan.Note, r.Loan.LentAt, r.Loan.ConfirmedAt, r.Loan.ReturnedAt));

    private static IQueryable<Row> Sort(IQueryable<Row> rows, string sort, bool descending) => (sort.ToLowerInvariant() switch
    {
        "due" => rows.By(r => r.Loan.Due, descending),
        "from" => rows.By(r => r.Loan.From, descending),
        "tag" => rows.By(r => r.Asset.NormalisedTag, descending),
        "name" => rows.By(r => r.Asset.Name, descending),
        "person" => rows.By(r => r.Person.Name, descending),
        _ => throw new DomainException("Loans cannot be sorted by that column.", "sort"),
    }).ThenBy(r => r.Loan.Id);

    /// <param name="show">open (default: reserved or on loan), onloan, overdue, duesoon (the next 7 days), reserved, returned or all.</param>
    /// <param name="search">Every word must match the asset's tag, serial number or name, or the person's name, email or employee number.</param>
    private static async Task<Page<LoanDto>> List(AssetContext x, OrganisationCalendar calendar, CancellationToken ct, string show = "open", string? search = null, Guid? assetId = null,
        Guid? personId = null, string sort = "due", bool descending = false, int page = 1, int pageSize = 50)
    {
        var (loans, today) = (await VisibleAsync(x, ct), calendar.Today);
        var week = today.AddDays(7);
        loans = show.ToLowerInvariant() switch
        {
            "open" => loans.Where(l => l.Status == LoanStatus.Reserved || l.Status == LoanStatus.OnLoan),
            "onloan" => loans.Where(l => l.Status == LoanStatus.OnLoan),
            "overdue" => loans.Where(l => l.Status == LoanStatus.OnLoan && l.Due < today),
            "duesoon" => loans.Where(l => l.Status == LoanStatus.OnLoan && l.Due >= today && l.Due <= week),
            "reserved" => loans.Where(l => l.Status == LoanStatus.Reserved),
            "returned" => loans.Where(l => l.Status == LoanStatus.Returned),
            "all" => loans,
            _ => throw new DomainException("Show must be open, onloan, overdue, duesoon, reserved, returned or all.", "show"),
        };
        if (assetId is { } asset) loans = loans.Where(l => l.AssetId == asset);
        if (personId is { } person) loans = loans.Where(l => l.PersonId == person);
        var rows = Rows(x, loans.AsNoTracking());
        foreach (var w in SearchWords.Of(search))
            rows = rows.Where(r =>
                r.Asset.NormalisedTag.Contains(w) || r.Asset.Name.ToUpper().Contains(w) || (r.Asset.SerialNumber != null && r.Asset.SerialNumber.ToUpper().Contains(w)) ||
                r.Person.Name.ToUpper().Contains(w) || (r.Person.Email != null && r.Person.Email.ToUpper().Contains(w)) ||
                (r.Person.ExternalId != null && r.Person.ExternalId.ToUpper().Contains(w)));
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        return new(await Project(Sort(rows, sort, descending).Skip((page - 1) * pageSize).Take(pageSize), today).ToListAsync(ct), await rows.CountAsync(ct), page, pageSize);
    }

    private static async Task<IResult> Show(Loan loan, HttpResponse response, OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        response.Headers.ETag = ETags.For(loan.Version);
        return Results.Ok(await Project(Rows(x, x.Db.Loans.AsNoTracking().Where(l => l.Id == loan.Id)), calendar.Today).SingleAsync(ct));
    }

    private static async Task<IResult> Create(LoanInput input, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        await custody.LockAsync(input.AssetId, ct);
        var asset = await x.LoadAsync(input.AssetId, ct);
        await custody.RequirePersonAsync(input.PersonId, ct);
        if (asset.ArchivedAt is not null) throw new DomainException("This asset is archived.");
        var from = input.LendNow ? calendar.Today : input.From ?? calendar.Today;
        if (from < calendar.Today) throw new DomainException("The start date cannot be in the past.", "From");
        var loan = new Loan(x.Current.OrganisationId, asset.Id, input.PersonId, from, input.Due, input.Note);
        if (input.LendNow) await custody.LendAsync(loan, asset, ct);
        else await custody.RequireFreeAsync(loan, ct);
        x.Db.Add(loan);
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await Show(loan, response, calendar, x, ct);
    }

    private static async Task<IResult> Change(Guid id, HttpRequest http, HttpResponse response, CustodyService custody, OrganisationCalendar calendar, AssetContext x,
        Func<Loan, Asset, Task> change, CancellationToken ct)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        var assetId = await x.Db.Loans.Where(l => l.Id == id).Select(l => (Guid?)l.AssetId).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Loan");
        await custody.LockAsync(assetId, ct);
        var loan = await LoadAsync(id, x, ct);
        http.RequireMatch(loan);
        await change(loan, await x.LoadAsync(assetId, ct));
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await Show(loan, response, calendar, x, ct);
    }
}
