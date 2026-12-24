namespace Custodia.Contracts;

public sealed record NodeDto(Guid Id, int Version, string Name, Guid? ParentId, bool IsActive, string? Kind = null);
public sealed record NodeInput(string Name, Guid? ParentId = null, bool IsActive = true, string? Kind = null);
public sealed record StatusDto(Guid Id, int Version, string Name, string Kind, int SortOrder, bool IsActive);
public sealed record StatusInput(string Name, string Kind, int SortOrder = 100, bool IsActive = true);
public sealed record PersonDto(Guid Id, int Version, string Name, string? Email, string? ExternalId, Guid? DepartmentId, bool IsActive, bool FromDirectory);
public sealed record PersonInput(string Name, string? Email = null, string? ExternalId = null, Guid? DepartmentId = null, bool IsActive = true);
public sealed record CustomFieldDto(Guid Id, int Version, string Name, string Type, Guid? CategoryId, IReadOnlyList<string> Options,
    bool IsRequired, bool IsUnique, bool IsSearchable, bool IsFilterable, bool IsActive, int SortOrder);
public sealed record CustomFieldInput(string Name, string Type, Guid? CategoryId = null, IReadOnlyList<string>? Options = null,
    bool IsRequired = false, bool IsUnique = false, bool IsSearchable = true, bool IsFilterable = true, bool IsActive = true,
    int SortOrder = 100);
/// <summary>Ready-made categories and fields. IsNew marks what adding the set would create; the rest is already there and stays as it is.</summary>
public sealed record FieldSetDto(string Id, string Name, string Description, IReadOnlyList<FieldSetCategoryDto> Categories);
public sealed record FieldSetCategoryDto(string Name, bool IsNew, IReadOnlyList<FieldSetFieldDto> Fields);
public sealed record FieldSetFieldDto(string Name, string Type, bool IsNew);
public sealed record FieldSetResult(int Categories, int Fields);
