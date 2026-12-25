namespace Custodia.Contracts;

/// <summary>Target is an asset field such as "tag", or "field:{id}" for a custom field.</summary>
public sealed record ImportTarget(string Target, string Label, bool Required);
public sealed record ImportUpload(Guid Id, string FileName, int Rows, IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Sample, IReadOnlyDictionary<string, string> SuggestedMapping, IReadOnlyList<ImportTarget> Targets);

/// <param name="Mapping">Column name to target. Columns left out are ignored.</param>
/// <param name="Mode">Create, Update or Upsert. Rows are matched by asset tag.</param>
/// <param name="CreateMissing">Adds categories, locations, departments, suppliers and people that do not exist yet.</param>
/// <param name="DateFormat">How text dates are written. Never guessed, because 03/04 is ambiguous.</param>
public sealed record ImportOptions(IReadOnlyDictionary<string, string> Mapping, string Mode = "Upsert", bool CreateMissing = false,
    string DateFormat = "yyyy-MM-dd", Guid? DefaultCategoryId = null, Guid? DefaultStatusId = null, bool SkipInvalidRows = false);

public sealed record ImportRowError(int Row, string? Tag, string? Column, string Message);
public sealed record ImportPreviewRow(int Row, string Tag, string Name, string Action);
public sealed record ImportResult(Guid Id, string Status, int Created, int Updated, int Unchanged, int Invalid,
    IReadOnlyList<ImportRowError> Errors, IReadOnlyList<ImportPreviewRow> Sample, IReadOnlyList<string> WillCreate);
/// <summary>Restored had their earlier values put back. Skipped were left as they are.</summary>
public sealed record ImportUndoResult(int Restored, int Archived, int Skipped, IReadOnlyList<ImportUndoProblem> Problems);
/// <param name="Tag">Null for an asset the user may not see.</param>
public sealed record ImportUndoProblem(string? Tag, string Message);
public sealed record ImportJobDto(Guid Id, string FileName, string CreatedBy, DateTimeOffset CreatedAt, string Status, int Created,
    int Updated, int Skipped, DateTimeOffset? CommittedAt);
public sealed record ImportPresetDto(Guid Id, int Version, string Name, ImportOptions Options);
public sealed record ImportPresetInput(string Name, ImportOptions Options);

/// <summary>A whole standalone register, without its photos. Every ID is the register's own; assets keep theirs.</summary>
/// <param name="LeaveOutProblems">Moves the assets that can be moved, instead of refusing when some cannot.</param>
public sealed record RegisterMove(IReadOnlyList<MovedNode>? Locations, IReadOnlyList<MovedNode>? Departments, IReadOnlyList<MovedNode>? Categories,
    IReadOnlyList<MovedNode>? Suppliers, IReadOnlyList<MovedNode>? Statuses, IReadOnlyList<MovedPerson>? People, IReadOnlyList<MovedField>? Fields,
    IReadOnlyList<MovedAsset>? Assets, bool LeaveOutProblems = false);
/// <param name="Kind">For a location or a status.</param>
public sealed record MovedNode(Guid Id, string Name, Guid? ParentId = null, bool IsActive = true, string? Kind = null);
public sealed record MovedPerson(Guid Id, string Name, string? Email = null, string? ExternalId = null, Guid? DepartmentId = null, bool IsActive = true);
public sealed record MovedField(Guid Id, string Name, string Type, Guid? CategoryId = null, IReadOnlyList<string>? Options = null, bool IsRequired = false,
    bool IsUnique = false, bool IsSearchable = true, bool IsFilterable = true, bool IsActive = true, int SortOrder = 100);
public sealed record MovedAsset(Guid Id, AssetInput Asset, bool IsArchived = false);

/// <param name="ImportId">For undo. Null for a check, or when nothing was moved.</param>
/// <param name="AlreadyHere">Assets that an earlier move brought. They are left as they are.</param>
public sealed record RegisterMoveResult(Guid? ImportId, int Moved, int AlreadyHere, IReadOnlyList<RegisterMoveProblem> Problems, IReadOnlyList<string> WillCreate);
public sealed record RegisterMoveProblem(Guid Id, string Tag, string Message);
