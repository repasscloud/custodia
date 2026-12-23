using Custodia.Domain.Common;

namespace Custodia.Domain.Custody;

public enum LoanStatus { Reserved, OnLoan, Returned, Cancelled }

/// <summary>A reservation that can become a loan. Dates are whole days in the customer's own calendar.</summary>
public sealed class Loan : MutableEntity
{
    private Loan() { }

    public Loan(Guid organisationId, Guid assetId, Guid personId, DateOnly from, DateOnly due, string? note)
    {
        (OrganisationId, AssetId, PersonId, From) = (organisationId, assetId, personId, from);
        SetDue(due);
        Note = Guard.Optional(note, "Note", 1000);
    }

    public Guid AssetId { get; private set; }
    public Guid PersonId { get; private set; }
    public LoanStatus Status { get; private set; }
    public DateOnly From { get; private set; }
    public DateOnly Due { get; private set; }
    public string? Note { get; private set; }
    public DateTimeOffset? LentAt { get; private set; }
    /// <summary>When staff recorded that the borrower acknowledged receiving it.</summary>
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? ReturnedAt { get; private set; }

    public void SetDue(DateOnly due)
    {
        if (Status is LoanStatus.Returned or LoanStatus.Cancelled) throw new DomainException("This loan is closed.");
        if (due < From) throw new DomainException("The due date cannot be before the start date.", "Due");
        Due = due;
    }

    public void Lend(DateOnly today, DateTimeOffset now)
    {
        if (Status != LoanStatus.Reserved) throw new DomainException("Only a reservation can be lent out.");
        if (today > Due) throw new DomainException("This reservation has already ended.");
        (Status, From, LentAt) = (LoanStatus.OnLoan, today, now);
    }

    public void Confirm(DateTimeOffset now)
    {
        if (Status != LoanStatus.OnLoan) throw new DomainException("Only a current loan can be confirmed.");
        ConfirmedAt ??= now;
    }

    public void Return(DateTimeOffset now)
    {
        if (Status != LoanStatus.OnLoan) throw new DomainException("This asset is not on loan.");
        (Status, ReturnedAt) = (LoanStatus.Returned, now);
    }

    public void Cancel()
    {
        if (Status != LoanStatus.Reserved) throw new DomainException("Only a reservation can be cancelled.");
        Status = LoanStatus.Cancelled;
    }
}
