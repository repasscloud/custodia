using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using Custodia.Domain.Common;

namespace Custodia.Infrastructure.Importing;

/// <summary>Row numbers match what the user sees in their spreadsheet, where the header is row 1.</summary>
public sealed record SheetRow(int Number, string[] Cells);
public sealed record Sheet(string[] Columns, List<SheetRow> Rows);

public static class SpreadsheetReader
{
    public const int MaxRows = 20_000, MaxColumns = 200, MaxFileBytes = 20 * 1024 * 1024;
    private const long MaxExpandedBytes = 300L * 1024 * 1024;

    public static Sheet Read(byte[] content)
    {
        if (content.Length == 0) throw new DomainException("The file is empty.");
        if (content.Length > MaxFileBytes) throw new DomainException($"The file is larger than {MaxFileBytes / 1024 / 1024} MB.");
        try
        {
            // Decided by content, not by extension: XLSX files are ZIP archives and start with "PK".
            var sheet = content.AsSpan().StartsWith("PK"u8) ? ReadXlsx(content) : ReadCsv(content);
            if (sheet.Rows.Count == 0) throw new DomainException("The file has no rows below its header.");
            return sheet;
        }
        catch (Exception e) when (e is not DomainException and not OutOfMemoryException)
        {
            throw new DomainException("The file could not be read. Save it as CSV (UTF-8) or XLSX and try again.");
        }
    }

    private static Sheet ReadCsv(byte[] content)
    {
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content).TrimStart('\uFEFF'); }
        // Older Excel exports are not UTF-8. Latin-1 keeps accented names readable.
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(content); }

        using var csv = new CsvReader(new StringReader(text), new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            DetectDelimiter = true, DetectDelimiterValues = [",", ";", "\t"], BadDataFound = null, IgnoreBlankLines = true,
        });
        if (!csv.Read()) throw new DomainException("The file is empty.");
        var columns = Header(csv.Parser.Record ?? []);
        var rows = new List<SheetRow>();
        while (csv.Read()) Add(rows, csv.Parser.Row, csv.Parser.Record ?? [], columns.Length);
        return new(columns, rows);
    }

    private static Sheet ReadXlsx(byte[] content)
    {
        // Refuses "zip bombs": small files that expand to fill memory.
        using (var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read))
            if (zip.Entries.Sum(e => e.Length) > MaxExpandedBytes) throw new DomainException("The workbook is too large.");

        using var book = new XLWorkbook(new MemoryStream(content));
        var used = book.Worksheets.First().RangeUsed() ?? throw new DomainException("The first sheet is empty.");
        if (used.ColumnCount() > MaxColumns) throw new DomainException($"The file has more than {MaxColumns} columns.");
        if (used.RowCount() > MaxRows + 1) throw TooManyRows();
        var columns = Header(used.FirstRow().Cells().Select(Text).ToArray());
        var rows = new List<SheetRow>();
        foreach (var row in used.Rows().Skip(1)) Add(rows, row.RowNumber(), row.Cells().Select(Text).ToArray(), columns.Length);
        return new(columns, rows);
    }

    private static string Text(IXLCell cell)
    {
        // The saved result is used; formulas are never recalculated on the server.
        var value = cell.HasFormula ? cell.CachedValue : cell.Value;
        return value.Type switch
        {
            // Real spreadsheet dates are unambiguous, so they become ISO whatever format the user picked for text.
            XLDataType.DateTime => value.GetDateTime() is var d && d.TimeOfDay == TimeSpan.Zero
                ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            XLDataType.Number => ((decimal)value.GetNumber()).ToString("0.##########", CultureInfo.InvariantCulture),
            XLDataType.Boolean => value.GetBoolean() ? "true" : "false",
            XLDataType.Text => value.GetText(),
            _ => "",
        };
    }

    private static string[] Header(string[] cells)
    {
        if (cells.Length > MaxColumns) throw new DomainException($"The file has more than {MaxColumns} columns.");
        var columns = cells.Select((c, i) => string.IsNullOrWhiteSpace(c) ? $"Column {i + 1}" : c.Trim()).ToArray();
        if (columns.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } repeated)
            throw new DomainException($"Two columns are both named '{repeated.Key}'. Rename one and try again.");
        return columns;
    }

    private static void Add(List<SheetRow> rows, int number, string[] cells, int width)
    {
        if (cells.All(string.IsNullOrWhiteSpace)) return;
        if (rows.Count >= MaxRows) throw TooManyRows();
        Array.Resize(ref cells, width);
        rows.Add(new(number, cells.Select(c => c?.Trim() ?? "").ToArray()));
    }

    private static DomainException TooManyRows() => new($"The file has more than {MaxRows:N0} rows. Split it and import each part.");
}

public static class SpreadsheetSafety
{
    /// <summary>
    /// Stops text such as "=HYPERLINK(...)" from running as a formula when an exported CSV is opened. Plain
    /// negative numbers are left alone.
    /// </summary>
    public static string Csv(string? value) =>
        value is { Length: > 0 } && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' &&
        !decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)
            ? "'" + value : value ?? "";
}
