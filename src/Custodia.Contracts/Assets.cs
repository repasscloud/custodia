namespace Custodia.Contracts;

public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);

/// <summary>Everything a user can edit on an asset. Custom field keys are field IDs; null or blank clears a value.</summary>
public sealed record AssetInput(
    string Tag, string Name, Guid CategoryId, Guid StatusId, string? Condition = null, string? Manufacturer = null,
    string? Model = null, string? SerialNumber = null, string? Description = null, string? Notes = null,
    Guid? LocationId = null, Guid? DepartmentId = null, Guid? CustodianId = null, Guid? ParentId = null,
    DateOnly? PurchaseDate = null, decimal? PurchasePrice = null, string? Currency = null, Guid? SupplierId = null,
    DateOnly? WarrantyExpiry = null, IReadOnlyDictionary<Guid, string?>? Fields = null, string? StatusReason = null);

public sealed record AssetSummary(
    Guid Id, int Version, string Tag, string Name, Guid CategoryId, string Category, Guid StatusId, string Status,
    string StatusKind, string Condition, string? Manufacturer, string? Model, string? SerialNumber, Guid? LocationId,
    string? Location, Guid? DepartmentId, string? Department, Guid? CustodianId, string? Custodian,
    DateOnly? WarrantyExpiry, DateTimeOffset UpdatedAt, bool IsArchived, Guid? PhotoId);

public sealed record AssetFieldValue(Guid FieldId, string Name, string Type, string Value);
public sealed record AssetDetail(
    AssetSummary Summary, string? Description, string? Notes, Guid? ParentId, DateOnly? PurchaseDate,
    decimal? PurchasePrice, string? Currency, Guid? SupplierId, string? Supplier, DateTimeOffset CreatedAt,
    IReadOnlyList<AssetFieldValue> Fields, IReadOnlyList<AssetSummary> Children);

public sealed record ChangeStatusRequest(Guid StatusId, string? Reason);
public sealed record AssignRequest(Guid CustodianId, string? Reason);
public sealed record ReturnRequest(Guid? LocationId, string? Reason);

/// <summary>Only the values supplied are changed. The whole batch succeeds or nothing does.</summary>
public sealed record BulkEditRequest(IReadOnlyList<RecordVersion> Assets, Guid? StatusId = null, Guid? CategoryId = null,
    Guid? LocationId = null, Guid? DepartmentId = null, Guid? CustodianId = null, bool? Archived = null, string? Reason = null);
public sealed record RecordVersion(Guid Id, int Version);

public sealed record HistoryEntry(Guid Id, DateTimeOffset At, string Actor, string Action, string? Changes, string? Source);
