namespace Custodia.Contracts;

public sealed record ReportParameterDto(string Name, string Label, string Type, string? Default, bool Required);
public sealed record ReportDto(string Slug, string Name, string? Description, string? Dataset, bool IsBuiltIn, bool IsEnabled,
    bool NeedsApproval, string ContentHash, IReadOnlyList<ReportParameterDto> Parameters, IReadOnlyList<string> Problems);
/// <param name="Format">json, html, csv, xlsx or pdf.</param>
public sealed record RunReportRequest(string Format = "json", IReadOnlyDictionary<string, string?>? Parameters = null);
/// <param name="ContentHash">The version that was reviewed. Refused if the files have changed since.</param>
public sealed record EnableReportRequest(bool Enabled, string ContentHash);
public sealed record ReportColumnDto(string Field, string Label, string Type);
public sealed record ReportData(string Name, DateTimeOffset GeneratedAt, IReadOnlyList<ReportColumnDto> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows, bool Truncated);
public sealed record DatasetDto(string Name, IReadOnlyList<ReportColumnDto> Fields);

public sealed record CountItem(string Name, int Count, Guid? Id = null);
public sealed record DashboardDto(int TotalAssets, int Assigned, int OutOfService, int Missing, int WarrantyExpiring90Days,
    IReadOnlyList<CountItem> ByStatus, IReadOnlyList<CountItem> ByCategory, IReadOnlyList<CountItem> ByLocation, IReadOnlyList<CountItem> ByCondition);
