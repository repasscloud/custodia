using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Custody;

/// <summary>
/// The only way assets change hands. Direct assignment, loans and checklists all come through here, so they
/// cannot disagree about who has an asset. Changes are tracked but not saved: the caller owns the transaction.
/// </summary>
public sealed class CustodyService(CustodiaDbContext db, IActor actor, TimeProvider clock, OrganisationCalendar calendar)
{
    /// <summary>Holds the asset's row until the transaction ends, so two people cannot book the same dates.</summary>
    public Task<int> LockAsync(Guid assetId, CancellationToken ct) =>
        db.Assets.Where(a => a.Id == assetId).ExecuteUpdateAsync(a => a.SetProperty(x => x.Version, x => x.Version), ct);

    public async Task<AssetStatus> StatusAsync(StatusKind kind, CancellationToken ct) =>
        await db.AssetStatuses.Where(s => s.Kind == kind && s.IsActive).OrderBy(s => s.SortOrder).FirstOrDefaultAsync(ct)
        ?? throw new DomainException($"No active status of kind {kind} is set up.");

    public async Task RequirePersonAsync(Guid personId, CancellationToken ct)
    {
        if (!await db.People.AnyAsync(p => p.Id == personId && p.IsActive, ct))
            throw new DomainException("The person does not exist or is inactive.", "PersonId");
    }

    public Task<Loan?> CurrentLoanAsync(Guid assetId, CancellationToken ct) =>
        db.Loans.SingleOrDefaultAsync(l => l.AssetId == assetId && l.Status == LoanStatus.OnLoan, ct);

    /// <summary>For edits that bypass a return: the loan must be closed first, or it would never end.</summary>
    public static async Task RequireNotOnLoanAsync(CustodiaDbContext db, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        if (await db.Loans.AnyAsync(l => l.Status == LoanStatus.OnLoan && assetIds.Contains(l.AssetId), ct))
            throw new DomainException("This asset is on loan. Return it before changing who holds it.", "CustodianId");
    }

    public async Task AssignAsync(Asset asset, Guid personId, string? reason, CancellationToken ct)
    {
        await RequirePersonAsync(personId, ct);
        await RequireNotOnLoanAsync(db, [asset.Id], ct);
        var kind = await KindAsync(asset, ct);
        if (asset.ArchivedAt is not null || kind is StatusKind.Retired or StatusKind.Lost or StatusKind.OutOfService)
            throw new DomainException("This asset cannot be assigned while it is archived, retired, lost or out of service.");
        await HandOverAsync(asset, personId, StatusKind.Assigned, reason, ct);
    }

    public async Task LendAsync(Loan loan, Asset asset, CancellationToken ct)
    {
        await RequirePersonAsync(loan.PersonId, ct);
        if (asset.ArchivedAt is not null || asset.CustodianId is not null || await KindAsync(asset, ct) is not (StatusKind.Available or StatusKind.Reserved))
            throw new DomainException("This asset is not available to lend right now.");
        loan.Lend(calendar.Today, clock.GetUtcNow());
        await RequireFreeAsync(loan, ct);
        await HandOverAsync(asset, loan.PersonId, StatusKind.OnLoan, $"Loan until {loan.Due:yyyy-MM-dd}", ct);
    }

    public async Task ReturnAsync(Asset asset, Guid? locationId, AssetCondition? condition, string? reason, CancellationToken ct)
    {
        if (asset.CustodianId is null) throw new DomainException("This asset is not assigned to anyone.");
        if (locationId is { } location && !await db.Locations.AnyAsync(l => l.Id == location, ct))
            throw new DomainException("The location does not exist.", "LocationId");
        (await CurrentLoanAsync(asset.Id, ct))?.Return(clock.GetUtcNow());
        asset.CustodianId = null;
        asset.LocationId = locationId ?? asset.LocationId;
        asset.Condition = condition ?? asset.Condition;
        asset.ChangeStatus((await StatusAsync(StatusKind.Available, ct)).Id, actor.Id, reason, clock.GetUtcNow());
    }

    /// <summary>Refuses dates that overlap another reservation or loan. An overdue loan blocks until it comes back.</summary>
    public async Task RequireFreeAsync(Loan loan, CancellationToken ct)
    {
        var today = calendar.Today;
        var clash = await db.Loans.Where(l => l.AssetId == loan.AssetId && l.Id != loan.Id && l.From <= loan.Due
            && ((l.Status == LoanStatus.Reserved && l.Due >= loan.From) || (l.Status == LoanStatus.OnLoan && (l.Due >= loan.From || today >= loan.From))))
            .OrderBy(l => l.From).FirstOrDefaultAsync(ct);
        if (clash is not null) throw new DomainException($"Already booked from {clash.From:yyyy-MM-dd} to {clash.Due:yyyy-MM-dd}.", "Due");
    }

    private Task<StatusKind> KindAsync(Asset asset, CancellationToken ct) =>
        db.AssetStatuses.Where(s => s.Id == asset.StatusId).Select(s => s.Kind).SingleAsync(ct);

    private async Task HandOverAsync(Asset asset, Guid personId, StatusKind kind, string? reason, CancellationToken ct)
    {
        asset.CustodianId = personId;
        asset.ChangeStatus((await StatusAsync(kind, ct)).Id, actor.Id, reason, clock.GetUtcNow());
    }
}
