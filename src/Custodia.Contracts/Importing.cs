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
