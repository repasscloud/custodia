using Custodia.Domain.Assets;
using Custodia.Domain.Common;

namespace Custodia.Domain.Stocktakes;

public enum StocktakeStatus { InProgress, Review, Completed, Cancelled }

/// <summary>A physical count. The expected list is fixed when it starts, so later edits cannot hide a missing asset.</summary>
public sealed class Stocktake : MutableEntity
{
    private Stocktake() { }

    public Stocktake(Guid organisationId, string name, Guid? locationId, Guid? departmentId, Guid? categoryId, Guid? createdBy)
    {
        (OrganisationId, LocationId, DepartmentId, CategoryId, CreatedBy) = (organisationId, locationId, departmentId, categoryId, createdBy);
        Name = Guard.Required(name, "Name", 200);
    }

    public string Name { get; private set; } = "";
    public StocktakeStatus Status { get; private set; }
    public Guid? LocationId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? CategoryId { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public void RequireCounting()
    {
        if (Status != StocktakeStatus.InProgress) throw new DomainException("This stocktake is not open for counting.");
    }

    public void SubmitForReview()
    {
        RequireCounting();
        Status = StocktakeStatus.Review;
    }

    public void Reopen()
    {
        if (Status != StocktakeStatus.Review) throw new DomainException("Only a stocktake in review can be reopened.");
        Status = StocktakeStatus.InProgress;
    }

    public void Complete(Guid? by, DateTimeOffset now)
    {
        if (Status != StocktakeStatus.Review) throw new DomainException("Submit the stocktake for review first.");
        (Status, CompletedBy, CompletedAt) = (StocktakeStatus.Completed, by, now);
    }

    public void Cancel()
    {
        if (Status is StocktakeStatus.Completed or StocktakeStatus.Cancelled) throw new DomainException("This stocktake is already closed.");
        Status = StocktakeStatus.Cancelled;
    }
}

public enum StocktakeOutcome
{
    /// <summary>Expected and not seen yet. After review, this means missing.</summary>
    Pending,
    Verified,
    /// <summary>Expected, but found somewhere else.</summary>
    WrongLocation,
    /// <summary>A known asset that was not on the expected list.</summary>
    Unexpected,
    /// <summary>A code that matches no asset.</summary>
    Unknown,
}

public enum StocktakeResolution { None, Updated, MarkedMissing, LeftAlone, ChangedSince }

public sealed class StocktakeItem : Entity
{
    private StocktakeItem() { }

    public static StocktakeItem Expected(Guid stocktakeId, Guid assetId, Guid? locationId, AssetCondition condition) =>
        new() { StocktakeId = stocktakeId, AssetId = assetId, IsExpected = true, ExpectedLocationId = locationId, ExpectedCondition = condition };

    public static StocktakeItem Extra(Guid stocktakeId, Guid assetId, Guid? locationId, AssetCondition condition) =>
        new() { StocktakeId = stocktakeId, AssetId = assetId, ExpectedLocationId = locationId, ExpectedCondition = condition, Outcome = StocktakeOutcome.Unexpected };

    public static StocktakeItem UnknownCode(Guid stocktakeId, string code) =>
        new() { StocktakeId = stocktakeId, Code = Guard.Required(code, "Code", 200), Outcome = StocktakeOutcome.Unknown };

    public Guid StocktakeId { get; private set; }
    public Guid? AssetId { get; private set; }
    public string? Code { get; private set; }
    public bool IsExpected { get; private set; }
    /// <summary>Where the register said it was. Also used to notice moves made while the count was running.</summary>
    public Guid? ExpectedLocationId { get; private set; }
    public AssetCondition? ExpectedCondition { get; private set; }
    public StocktakeOutcome Outcome { get; private set; }
    public Guid? FoundLocationId { get; private set; }
    public AssetCondition? FoundCondition { get; private set; }
    public string? Note { get; private set; }
    public Guid? CountedBy { get; private set; }
    public DateTimeOffset? CountedAt { get; private set; }
    public StocktakeResolution Resolution { get; private set; }

    /// <summary>Counting the same asset again replaces the earlier count.</summary>
    public void Count(Guid? locationId, AssetCondition? condition, string? note, Guid? by, DateTimeOffset at)
    {
        (FoundLocationId, FoundCondition, CountedBy, CountedAt) = (locationId, condition, by, at);
        Note = Guard.Optional(note, "Note", 500);
        // No location given means the counter did not record one, which is not a discrepancy.
        if (IsExpected) Outcome = locationId is null || locationId == ExpectedLocationId ? StocktakeOutcome.Verified : StocktakeOutcome.WrongLocation;
    }

    public void Uncount()
    {
        (FoundLocationId, FoundCondition, Note, CountedBy, CountedAt, Outcome) = (null, null, null, null, null, StocktakeOutcome.Pending);
    }

    public void Resolve(StocktakeResolution resolution) => Resolution = resolution;
}
