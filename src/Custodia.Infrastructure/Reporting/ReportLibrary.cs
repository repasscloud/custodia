using Custodia.Domain.Common;

namespace Custodia.Infrastructure.Reporting;

/// <summary>Finds reports in the folder shipped with the product and in the customer's mounted folder.</summary>
public sealed class ReportLibrary(string builtInRoot, string customerRoot, IEnumerable<ReportDataset> datasets)
{
    private const string DefinitionFile = "report.yaml", TemplateFile = "template.liquid";
    private const int MaxReports = 500;
    public IReadOnlyList<ReportDataset> Datasets { get; } = datasets.ToList();

    public List<ReportSource> List()
    {
        var builtIn = Folders(builtInRoot).Select(f => Read(f, builtIn: true)).ToList();
        // A customer report cannot replace a built-in one by using its name.
        var names = builtIn.Select(r => r.Slug).ToHashSet();
        return [.. builtIn, .. Folders(customerRoot).Where(f => !names.Contains(Path.GetFileName(f))).Select(f => Read(f, builtIn: false))];
    }

    public ReportSource? Find(string slug)
    {
        if (!ReportParser.IsSlug(slug)) return null;
        foreach (var (root, builtIn) in new[] { (builtInRoot, true), (customerRoot, false) })
            if (Folders(root).FirstOrDefault(f => Path.GetFileName(f) == slug) is { } folder) return Read(folder, builtIn);
        return null;
    }

    public ReportSource Save(string slug, string yaml, string? template)
    {
        if (!ReportParser.IsSlug(slug)) throw new DomainException("Use lower-case letters, numbers and hyphens for the report ID.", "Slug");
        if (Find(slug) is { IsBuiltIn: true }) throw new DomainException("A built-in report already uses this ID.", "Slug");
        var parsed = ReportParser.Parse(slug, false, yaml, template, Datasets);
        if (parsed.Definition is null) throw new DomainException(string.Join(" ", parsed.Problems), "Definition");
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(customerRoot, slug)).FullName;
            File.WriteAllText(Path.Combine(folder, DefinitionFile), yaml);
            if (template is null) File.Delete(Path.Combine(folder, TemplateFile));
            else File.WriteAllText(Path.Combine(folder, TemplateFile), template);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DomainException("The reports folder is not writable. Copy the files there yourself, or change its permissions.");
        }
        return parsed;
    }

    /// <summary>Removes only the two files Custodia knows about, so nothing else a customer keeps there is lost.</summary>
    public void Delete(string slug)
    {
        if (Find(slug) is not { IsBuiltIn: false }) throw new DomainException("Only customer reports can be deleted.");
        var folder = Path.Combine(customerRoot, slug);
        File.Delete(Path.Combine(folder, DefinitionFile));
        File.Delete(Path.Combine(folder, TemplateFile));
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static IEnumerable<string> Folders(string root) => !Directory.Exists(root) ? [] : new DirectoryInfo(root).EnumerateDirectories()
        // Links are skipped so a report cannot point outside the mounted folder.
        .Where(d => d.LinkTarget is null && ReportParser.IsSlug(d.Name) && File.Exists(Path.Combine(d.FullName, DefinitionFile)))
        .OrderBy(d => d.Name, StringComparer.Ordinal).Take(MaxReports).Select(d => d.FullName);

    private ReportSource Read(string folder, bool builtIn)
    {
        var slug = Path.GetFileName(folder);
        try
        {
            var template = new FileInfo(Path.Combine(folder, TemplateFile));
            return ReportParser.Parse(slug, builtIn, Text(new(Path.Combine(folder, DefinitionFile)), ReportParser.MaxDefinitionBytes),
                template.Exists ? Text(template, ReportParser.MaxTemplateBytes) : null, Datasets);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DomainException)
        {
            return new(slug, builtIn, "", null, null, [e is DomainException ? e.Message : "The report files could not be read."]);
        }
    }

    private static string Text(FileInfo file, int max) =>
        file.LinkTarget is not null ? throw new DomainException($"{file.Name} is a link, which is not allowed.")
        : file.Length > max ? throw new DomainException($"{file.Name} is larger than {max / 1024} KB.")
        : File.ReadAllText(file.FullName);
}
