using Custodia.Domain.Common;

namespace Custodia.Domain.Importing;

public enum ImportStatus { Uploaded, Committed, Undone }

/// <summary>One uploaded spreadsheet. Status is a concurrency token, so a job can only ever be committed once.</summary>
public sealed class ImportJob : Entity
{
    private ImportJob() { }

    public ImportJob(Guid organisationId, string fileName, Guid createdBy, DateTimeOffset now, string? storedIn)
    {
        OrganisationId = organisationId;
        FileName = Guard.Required(Path.GetFileName(fileName), "File name", 200);
        CreatedBy = createdBy;
        CreatedAt = now;
        (StoredIn, HasFile) = (storedIn ?? "", storedIn is not null);
    }

    public Guid OrganisationId { get; private set; }
    public string FileName { get; private set; } = "";
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public ImportStatus Status { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }
    public int Created { get; private set; }
    public int Updated { get; private set; }
    public int Skipped { get; private set; }

    /// <summary>The storage that holds the spreadsheet. Empty is the server's folder.</summary>
    public string StoredIn { get; private set; } = "";
    /// <summary>The spreadsheet has not been deleted yet. A moved standalone register never has one.</summary>
    public bool HasFile { get; private set; }
    public string StorageKey => $"imports/{Id:N}";
    public string AuditSource => $"import:{Id}";

    public void Commit(int created, int updated, int skipped, DateTimeOffset now)
    {
        if (Status != ImportStatus.Uploaded) throw new DomainException("This import has already been completed.");
        (Status, Created, Updated, Skipped, CommittedAt) = (ImportStatus.Committed, created, updated, skipped, now);
    }

    public void Undo()
    {
        if (Status != ImportStatus.Committed) throw new DomainException("Only a completed import can be undone.");
        Status = ImportStatus.Undone;
    }
}

/// <summary>A saved column mapping, for files that arrive in the same layout every time.</summary>
public sealed class ImportPreset : MutableEntity
{
    private ImportPreset() { }
    public ImportPreset(Guid organisationId, string name, string optionsJson)
    {
        OrganisationId = organisationId;
        Update(name, optionsJson);
    }
    public string Name { get; private set; } = "";
    public string OptionsJson { get; private set; } = "";
    public void Update(string name, string optionsJson) => (Name, OptionsJson) = (Guard.Required(name, "Name", 100), optionsJson);
}
