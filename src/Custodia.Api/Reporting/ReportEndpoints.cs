using System.Text;
using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Reporting;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Reporting;

public static class ReportEndpoints
{
    public static IServiceCollection AddCustodiaReports(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ReportDataset, AssetDataset>().AddSingleton<ReportDataset, AuditDataset>().AddSingleton<ReportDataset, StocktakeDataset>()
            .AddSingleton<ReportDataset, LoanDataset>().AddSingleton<ReportDataset, MaintenanceDataset>();
        services.AddSingleton(s => new ReportLibrary(Path.Combine(AppContext.BaseDirectory, "reports"),
            configuration["Reports:RootPath"] ?? Path.Combine(AppContext.BaseDirectory, "data", "reports"), s.GetServices<ReportDataset>()));
        services.AddSingleton(new ReportLimits(Math.Clamp(configuration.GetValue("Reports:MaxRows", 10_000), 1, 50_000),
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Reports:TimeoutSeconds", 30), 5, 300))));
        services.AddHttpClient<PdfConverter>(c => c.Timeout = TimeSpan.FromSeconds(60));
        return services.AddScoped<ReportRunner>();
    }

    public static void MapReports(this IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/api/reports").WithTags("Reports");
        reports.MapGet("/", async (ReportLibrary library, AssetContext x, CancellationToken ct) =>
            (await ListAsync(library, x, ct)).Where(r => r.IsEnabled)).Requires(Permissions.ReportsRun);
        reports.MapPost("/{slug}/run", Run).Requires(Permissions.ReportsRun);

        reports.MapGet("/manage", ListAsync).Requires(Permissions.ReportsManage);
        reports.MapGet("/datasets", (ReportLibrary library) => library.Datasets.Select(d => new DatasetDto(d.Name,
            d.Fields.Select(f => new ReportColumnDto(f.Name, f.Name, f.Type.ToString())).ToList()))).Requires(Permissions.ReportsManage);
        reports.MapPost("/", Upload).DisableAntiforgery().Requires(Permissions.ReportsManage);
        reports.MapPut("/{slug}/enabled", Enable).Requires(Permissions.ReportsManage);
        reports.MapDelete("/{slug}", Delete).Requires(Permissions.ReportsManage);

        app.MapGet("/api/dashboard", Dashboard).WithTags("Reports").Requires(Permissions.AssetsRead);
    }

    /// <summary>Built-in reports are on unless switched off. Customer reports are off until this exact content is approved.</summary>
    private static bool IsEnabled(ReportSource report, ReportSetting? setting) => report.Definition is not null &&
        (report.IsBuiltIn ? setting?.IsEnabled ?? true : setting is { IsEnabled: true } && setting.ContentHash == report.ContentHash);

    private static async Task<IEnumerable<ReportDto>> ListAsync(ReportLibrary library, AssetContext x, CancellationToken ct)
    {
        var settings = await x.Db.ReportSettings.AsNoTracking().ToDictionaryAsync(s => s.Slug, ct);
        return library.List().Select(r =>
        {
            var setting = settings.GetValueOrDefault(r.Slug);
            return new ReportDto(r.Slug, r.Definition?.Name ?? r.Slug, r.Definition?.Description, r.Definition?.Dataset, r.IsBuiltIn, IsEnabled(r, setting),
                !r.IsBuiltIn && r.Definition is not null && setting?.ContentHash != r.ContentHash, r.ContentHash,
                r.Definition?.Parameters.ConvertAll(p => new ReportParameterDto(p.Name, p.Label ?? p.Name, p.Type, p.Default, p.Required)) ?? [], r.Problems);
        });
    }

    private static async Task<IResult> Run(string slug, RunReportRequest request, HttpResponse response, ReportLibrary library, ReportRunner runner,
        PdfConverter pdf, ReportLimits limits, AssetContext x, CancellationToken ct)
    {
        var report = library.Find(slug);
        var setting = await x.Db.ReportSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Slug == slug, ct);
        if (report is null || !IsEnabled(report, setting)) throw ApiException.NotFound("Report");
        var format = request.Format.ToLowerInvariant();
        if (format is not ("json" or "html" or "csv" or "xlsx" or "pdf")) throw new DomainException("Format must be json, html, csv, xlsx or pdf.", "Format");
        if (format == "pdf") pdf.RequireConfigured();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limits.Timeout);
        try
        {
            var viewer = new ReportViewer(await x.ScopeAsync(ct), x.Current.Role!.Permissions);
            var output = await runner.RunAsync(report.Definition!, request.Parameters ?? new Dictionary<string, string?>(), viewer, timeout.Token);
            x.Db.Audit(x.Current.OrganisationId, "report_run", "Report", Guid.Empty, new { slug, format, rows = output.Rows.Count });
            await x.Db.SaveChangesAsync(ct);
            switch (format)
            {
                case "json": return Results.Ok(ReportRenderer.Json(output));
                case "csv": return Results.File(ReportRenderer.Csv(output), "text/csv", $"{slug}.csv");
                case "xlsx": return Results.File(ReportRenderer.Xlsx(output), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{slug}.xlsx");
            }
            var html = await ReportRenderer.HtmlAsync(output, report.Template, timeout.Token);
            if (format == "pdf") return Results.File(await pdf.ConvertAsync(html, timeout.Token), "application/pdf", $"{slug}.pdf");
            // A template is customer-written HTML. The sandbox stops scripts and outside requests when it is opened.
            response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:";
            return Results.Content(html, "text/html", Encoding.UTF8);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(422, "report_too_slow", "The report took too long and was stopped. Add filters to make it smaller.");
        }
    }

    private static async Task<IResult> Upload(IFormFile definition, HttpRequest http, ReportLibrary library, AssetContext x, CancellationToken ct)
    {
        var form = await http.ReadFormAsync(ct);
        var template = form.Files["template"];
        if (definition.Length > ReportParser.MaxDefinitionBytes || template?.Length > ReportParser.MaxTemplateBytes)
            throw new DomainException($"The definition must be under {ReportParser.MaxDefinitionBytes / 1024} KB and the template under {ReportParser.MaxTemplateBytes / 1024} KB.");
        var slug = form["slug"].ToString();
        var saved = library.Save(slug, await Read(definition), template is null ? null : await Read(template));
        x.Db.Audit(x.Current.OrganisationId, "report_uploaded", "Report", Guid.Empty, new { slug, saved.ContentHash });
        await x.Db.SaveChangesAsync(ct);
        return Results.Created($"/api/reports/{slug}", new { slug, saved.ContentHash });

        async Task<string> Read(IFormFile file)
        {
            using var reader = new StreamReader(file.OpenReadStream());
            return await reader.ReadToEndAsync(ct);
        }
    }

    private static async Task<IResult> Enable(string slug, EnableReportRequest request, ReportLibrary library, AssetContext x, CancellationToken ct)
    {
        var report = library.Find(slug) ?? throw ApiException.NotFound("Report");
        if (request.Enabled && report.Definition is null) throw new DomainException(string.Join(" ", report.Problems));
        if (request.Enabled && report.ContentHash != request.ContentHash) throw ApiException.Conflict();
        var setting = await x.Db.ReportSettings.SingleOrDefaultAsync(s => s.Slug == slug, ct);
        if (setting is null) x.Db.Add(setting = new ReportSetting(x.Current.OrganisationId, slug));
        setting.Set(request.Enabled, report.ContentHash);
        await x.Db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Delete(string slug, ReportLibrary library, AssetContext x, CancellationToken ct)
    {
        library.Delete(slug);
        x.Db.RemoveRange(await x.Db.ReportSettings.Where(s => s.Slug == slug).ToListAsync(ct));
        x.Db.Audit(x.Current.OrganisationId, "report_deleted", "Report", Guid.Empty, new { slug });
        await x.Db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<DashboardDto> Dashboard(OrganisationCalendar calendar, AssetContext x, CancellationToken ct)
    {
        var assets = (await x.ScopeAsync(ct)).Apply(x.Db.Assets.AsNoTracking()).Where(a => a.ArchivedAt == null);
        var statuses = await x.Db.AssetStatuses.AsNoTracking().OrderBy(s => s.SortOrder).ToListAsync(ct);
        var byStatus = await assets.GroupBy(a => a.StatusId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        int Of(params StatusKind[] kinds) => statuses.Where(s => kinds.Contains(s.Kind)).Sum(s => byStatus.GetValueOrDefault(s.Id));

        var categories = await x.Db.AssetCategories.ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var locations = await x.Db.Locations.ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var byCategory = await assets.GroupBy(a => a.CategoryId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byLocation = await assets.GroupBy(a => a.LocationId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byCondition = await assets.GroupBy(a => a.Condition).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var today = calendar.Today;
        var soon = today.AddDays(90);
        return new(byStatus.Values.Sum(), Of(StatusKind.Assigned, StatusKind.OnLoan), Of(StatusKind.OutOfService), Of(StatusKind.Lost),
            await assets.CountAsync(a => a.WarrantyExpiry >= today && a.WarrantyExpiry <= soon, ct),
            statuses.Where(s => byStatus.ContainsKey(s.Id)).Select(s => new CountItem(s.Name, byStatus[s.Id], s.Id)).ToList(),
            byCategory.OrderByDescending(c => c.Count).Select(c => new CountItem(categories[c.Key], c.Count, c.Key)).ToList(),
            byLocation.OrderByDescending(l => l.Count).Select(l => new CountItem(l.Key is { } id ? locations[id] : "No location", l.Count, l.Key)).ToList(),
            byCondition.OrderBy(c => c.Key).Select(c => new CountItem(c.Key.ToString(), c.Count)).ToList());
    }
}

/// <summary>Sends finished HTML to an optional Gotenberg container run by the customer beside the API.</summary>
public sealed class PdfConverter(HttpClient http, IConfiguration configuration)
{
    private readonly string? _url = configuration["Reports:PdfConverterUrl"];
    public void RequireConfigured()
    {
        if (string.IsNullOrWhiteSpace(_url)) throw new ApiException(501, "pdf_not_configured", "PDF output is not set up on this server. Print the HTML version instead.");
    }

    public async Task<byte[]> ConvertAsync(string html, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(html, Encoding.UTF8, "text/html"), "files", "index.html" },
            { new StringContent("true"), "preferCssPageSize" }, { new StringContent("true"), "printBackground" },
        };
        try
        {
            using var response = await http.PostAsync($"{_url!.TrimEnd('/')}/forms/chromium/convert/html", form, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException) { throw new ApiException(502, "pdf_failed", "The PDF converter did not respond. Try the HTML version."); }
    }
}
