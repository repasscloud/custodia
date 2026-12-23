namespace Custodia.Contracts;

/// <summary>What to count. Places and categories include everything below them.</summary>
public sealed record StocktakeInput(string Name, Guid? LocationId = null, Guid? DepartmentId = null, Guid? CategoryId = null);
public sealed record StocktakeProgress(int Expected, int Verified, int Remaining, int LocationDiscrepancies, int ConditionChanges, int Unexpected,
    int Unknown, decimal PercentComplete);
public sealed record StocktakeDto(Guid Id, int Version, string Name, string Status, Guid? LocationId, string? Location, Guid? DepartmentId, string? Department,
    Guid? CategoryId, string? Category, string? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, StocktakeProgress Progress);

/// <summary>Send AssetId when the user picked an asset, or Code for a scan.</summary>
/// <param name="LocationId">Where the counter is standing.</param>
public sealed record CountRequest(string? Code = null, Guid? AssetId = null, Guid? LocationId = null, string? Condition = null, string? Note = null);
/// <param name="Choices">Filled when a serial number matches several assets. Send the chosen AssetId next.</param>
/// <param name="CountedBefore">True when this replaced an earlier count.</param>
public sealed record CountResult(StocktakeItemDto? Item, bool CountedBefore, IReadOnlyList<AssetSummary> Choices, StocktakeProgress Progress);

public sealed record StocktakeItemDto(Guid Id, Guid? AssetId, string? Tag, string? Name, string? Code, bool IsExpected, string Outcome,
    Guid? ExpectedLocationId, string? ExpectedLocation, Guid? FoundLocationId, string? FoundLocation, string? ExpectedCondition, string? FoundCondition,
    string? Note, string? CountedBy, DateTimeOffset? CountedAt, string Resolution);

/// <summary>What to write back to the register. Items listed in LeaveAlone are recorded but not changed.</summary>
public sealed record CompleteStocktakeRequest(bool UpdateLocations = true, bool UpdateConditions = true, bool MarkMissing = true,
    IReadOnlyList<Guid>? LeaveAlone = null);
public sealed record CompleteStocktakeResult(int LocationsUpdated, int ConditionsUpdated, int MarkedMissing, int ChangedSinceCount);
