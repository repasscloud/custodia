namespace Custodia.Contracts;

/// <param name="LendNow">True hands it over today; false makes a reservation.</param>
public sealed record LoanInput(Guid AssetId, Guid PersonId, DateOnly Due, DateOnly? From = null, bool LendNow = false, string? Note = null);
public sealed record LoanDto(Guid Id, int Version, string Status, bool IsOverdue, Guid AssetId, string AssetTag, string AssetName, Guid PersonId, string Person,
    DateOnly From, DateOnly Due, string? Note, DateTimeOffset? LentAt, DateTimeOffset? ConfirmedAt, DateTimeOffset? ReturnedAt);
public sealed record ExtendLoanRequest(DateOnly Due);
public sealed record ReturnLoanRequest(Guid? LocationId = null, string? Condition = null, string? Note = null);

public sealed record KitItemDto(string Description, Guid? CategoryId = null);
public sealed record KitInput(string Name, IReadOnlyList<KitItemDto> Items);
public sealed record KitDto(Guid Id, int Version, string Name, IReadOnlyList<KitItemDto> Items);

/// <summary>Kind Onboarding needs a kit. Kind Return lists everything the person holds.</summary>
public sealed record ChecklistInput(string Kind, Guid PersonId, Guid? KitId = null, DateOnly? Due = null, string? Title = null);
public sealed record ChecklistItemDto(Guid Id, int Position, string Description, Guid? CategoryId, Guid? AssetId, string? AssetTag, string? AssetName, bool IsDone,
    string? SkipReason, DateTimeOffset? DoneAt, string? DoneBy);
public sealed record ChecklistDto(Guid Id, int Version, string Kind, string Status, Guid PersonId, string Person, string Title, DateOnly? Due, int Done, int Total,
    IReadOnlyList<ChecklistItemDto> Items);
/// <summary>A checklist without its items, for lists.</summary>
public sealed record ChecklistSummary(Guid Id, int Version, string Kind, string Status, Guid PersonId, string Person, string Title, DateOnly? Due, bool IsOverdue, int Done, int Total,
    DateTimeOffset CreatedAt);
/// <summary>Onboarding: AssetId is what was handed over. Return: LocationId and Condition describe what came back.</summary>
public sealed record CompleteItemRequest(Guid? AssetId = null, Guid? LocationId = null, string? Condition = null);
public sealed record SkipItemRequest(string Reason);
