using Custodia.Domain.Common;

namespace Custodia.Domain.Maintenance;

public enum MaintenanceKind { Service, Inspection, Calibration, Certification, Repair }

/// <summary>Work that falls due, once or on a repeating interval.</summary>
public sealed class MaintenancePlan : MutableEntity
{
    private MaintenancePlan() { }
    public MaintenancePlan(Guid organisationId, Guid assetId) => (OrganisationId, AssetId) = (organisationId, assetId);

    public Guid AssetId { get; private set; }
    public MaintenanceKind Kind { get; private set; }
    public string Name { get; private set; } = "";
    /// <summary>Blank means it happens once.</summary>
    public int? IntervalMonths { get; private set; }
    public DateOnly NextDue { get; private set; }
    public Guid? SupplierId { get; private set; }
    public bool IsActive { get; private set; } = true;

    public void Update(MaintenanceKind kind, string name, int? intervalMonths, DateOnly nextDue, Guid? supplierId, bool isActive)
    {
        if (kind == MaintenanceKind.Repair) throw new DomainException("A repair is a job, not a plan.", "Kind");
        if (intervalMonths is < 1 or > 240) throw new DomainException("The interval must be between 1 and 240 months.", "IntervalMonths");
        Name = Guard.Required(name, "Name", 200);
        (Kind, IntervalMonths, NextDue, SupplierId, IsActive) = (kind, intervalMonths, nextDue, supplierId, isActive);
    }

    /// <summary>Counts from the day the work was done, unless a certificate says when it expires.</summary>
    public void Advance(DateOnly completedOn, DateOnly? validUntil)
    {
        if (validUntil is null && IntervalMonths is null) IsActive = false;
        else NextDue = validUntil ?? completedOn.AddMonths(IntervalMonths!.Value);
    }
}

public enum JobStatus { Open, Completed, Cancelled }
public enum JobOutcome { Passed, Failed }

/// <summary>One piece of work on an asset. Costs are descriptive only: Custodia keeps no ledger.</summary>
public sealed class MaintenanceJob : MutableEntity
{
    private MaintenanceJob() { }

    public MaintenanceJob(Guid organisationId, Guid assetId, Guid? planId, MaintenanceKind kind, string title, Guid? supplierId, string? notes, Guid? statusBefore)
    {
        (OrganisationId, AssetId, PlanId, Kind, SupplierId, StatusBeforeId) = (organisationId, assetId, planId, kind, supplierId, statusBefore);
        Title = Guard.Required(title, "Title", 200);
        Notes = Guard.Optional(notes, "Notes", 4000);
    }

    public Guid AssetId { get; private set; }
    public Guid? PlanId { get; private set; }
    public MaintenanceKind Kind { get; private set; }
    public JobStatus Status { get; private set; }
    public string Title { get; private set; } = "";
    public Guid? SupplierId { get; private set; }
    public string? Notes { get; private set; }
    /// <summary>Set when the job took the asset out of service, so the earlier status can be put back.</summary>
    public Guid? StatusBeforeId { get; private set; }
    public DateOnly? CompletedOn { get; private set; }
    public JobOutcome? Outcome { get; private set; }
    public decimal? Cost { get; private set; }
    public string? Currency { get; private set; }
    /// <summary>A certificate or invoice number.</summary>
    public string? Reference { get; private set; }
    public DateOnly? ValidUntil { get; private set; }

    public void Complete(DateOnly on, DateOnly today, JobOutcome outcome, decimal? cost, string? currency, string? reference, DateOnly? validUntil, string? notes)
    {
        RequireOpen();
        if (on > today) throw new DomainException("The completion date cannot be in the future.", "CompletedOn");
        if (cost < 0) throw new DomainException("Cost cannot be negative.", "Cost");
        if (validUntil <= on) throw new DomainException("The expiry must be after the completion date.", "ValidUntil");
        Currency = cost is null ? null : Guard.Currency(currency, "Currency");
        Reference = Guard.Optional(reference, "Reference", 200);
        Notes = Guard.Optional(notes, "Notes", 4000) ?? Notes;
        (Status, CompletedOn, Outcome, Cost, ValidUntil) = (JobStatus.Completed, on, outcome, cost, validUntil);
    }

    public void Cancel()
    {
        RequireOpen();
        Status = JobStatus.Cancelled;
    }

    private void RequireOpen()
    {
        if (Status != JobStatus.Open) throw new DomainException("This job is already closed.");
    }
}

/// <summary>Marks that a day's reminder email was sent, so several servers do not each send one.</summary>
public sealed class ReminderEmail : Entity
{
    private ReminderEmail() { }
    public ReminderEmail(Guid organisationId, DateOnly day, DateTimeOffset sentAt) => (OrganisationId, Day, SentAt) = (organisationId, day, sentAt);
    public Guid OrganisationId { get; private set; }
    public DateOnly Day { get; private set; }
    public DateTimeOffset SentAt { get; private set; }
}
