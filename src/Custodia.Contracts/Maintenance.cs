namespace Custodia.Contracts;

/// <summary>Kind: Service, Inspection, Calibration or Certification. A blank interval means once.</summary>
public sealed record MaintenancePlanInput(string Kind, string Name, DateOnly NextDue, int? IntervalMonths = null, Guid? SupplierId = null, bool IsActive = true);
public sealed record MaintenancePlanDto(Guid Id, int Version, Guid AssetId, string AssetTag, string AssetName, string Kind, string Name, DateOnly NextDue, bool IsOverdue,
    int? IntervalMonths, Guid? SupplierId, string? Supplier, bool IsActive);
/// <param name="PlanId">When set, the kind and title come from the plan unless given.</param>
public sealed record OpenJobRequest(Guid AssetId, Guid? PlanId = null, string? Kind = null, string? Title = null, Guid? SupplierId = null, string? Notes = null, bool OutOfService = false);
public sealed record CompleteJobRequest(DateOnly CompletedOn, string Outcome = "Passed", decimal? Cost = null, string? Currency = null, string? Reference = null,
    DateOnly? ValidUntil = null, string? Notes = null);
public sealed record MaintenanceJobDto(Guid Id, int Version, Guid AssetId, string AssetTag, string AssetName, Guid? PlanId, string Kind, string Status, string Title,
    string? Supplier, string? Notes, DateTimeOffset OpenedAt, DateOnly? CompletedOn, string? Outcome, decimal? Cost, string? Currency, string? Reference, DateOnly? ValidUntil);

/// <param name="Type">Maintenance, Warranty, Loan, Checklist or Leaver (someone inactive who still holds the asset).</param>
public sealed record ReminderDto(string Type, Guid RecordId, Guid? AssetId, string? AssetTag, string Title, DateOnly Due, bool IsOverdue);
