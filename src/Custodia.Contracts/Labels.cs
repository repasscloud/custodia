namespace Custodia.Contracts;

/// <summary>Sizes are in millimetres. Paper: Roll, A4 or Letter. Code: Qr, Code128 or Both.</summary>
public sealed record LabelTemplateInput(string Name, string Code = "Qr", string Paper = "Roll", decimal Width = 50, decimal Height = 25,
    int Columns = 1, int Rows = 1, decimal MarginLeft = 0, decimal MarginTop = 0, decimal GapX = 0, decimal GapY = 0,
    string? Heading = null, IReadOnlyList<string>? Lines = null);
public sealed record LabelTemplateDto(Guid Id, int Version, LabelTemplateInput Template);
/// <param name="Skip">Labels already used on the first sheet.</param>
/// <param name="Format">html or pdf.</param>
public sealed record PrintLabelsRequest(Guid TemplateId, IReadOnlyList<Guid> AssetIds, int Skip = 0, string Format = "html");

public sealed record ScanRequest(string Code);
/// <param name="MatchedBy">Label, Tag or SerialNumber. Serial numbers can match more than one asset.</param>
public sealed record ScanResult(string? MatchedBy, IReadOnlyList<AssetSummary> Assets);
