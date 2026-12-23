using System.Text;
using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Api.Reporting;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Domain.Labels;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Labels;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Labels;

public static class LabelEndpoints
{
    private const int MaxLabels = 1000;

    public static void MapLabels(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/assets/scan", Scan).WithTags("Assets").Requires(Permissions.AssetsRead);
        var labels = app.MapGroup("/api/labels").WithTags("Labels");
        labels.MapGet("/templates", async (AssetContext x, CancellationToken ct) =>
            (await x.Db.LabelTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(Dto)).Requires(Permissions.AssetsRead);
        labels.MapPost("/templates", Create).Requires(Permissions.StructureWrite);
        labels.MapPut("/templates/{id:guid}", Update).Requires(Permissions.StructureWrite);
        labels.MapDelete("/templates/{id:guid}", Delete).Requires(Permissions.StructureWrite);
        labels.MapPost("/print", Print).Requires(Permissions.AssetsWrite);
    }

    private static async Task<ScanResult> Scan(ScanRequest request, ScanLookup lookup, AssetContext x, CancellationToken ct)
    {
        var (by, assets) = await lookup.FindAsync(request.Code, (await x.ScopeAsync(ct)).Apply(x.Db.Assets.AsNoTracking()), ct);
        return new(by, assets);
    }

    private static LabelTemplateDto Dto(LabelTemplate t) => new(t.Id, t.Version, new(t.Name, t.Code.ToString(), t.Paper.ToString(), t.Width, t.Height,
        t.Columns, t.Rows, t.MarginLeft, t.MarginTop, t.GapX, t.GapY, t.Heading, t.Lines));

    private static void Apply(LabelTemplate t, LabelTemplateInput i)
    {
        t.Update(i.Name, AssetWriter.ParseEnum<LabelCode>(i.Code, "Code"), i.Heading, (i.Lines ?? []).Select(l => AssetWriter.ParseEnum<LabelLine>(l, "Lines")));
        t.Layout(AssetWriter.ParseEnum<LabelPaper>(i.Paper, "Paper"), i.Width, i.Height, i.Columns, i.Rows, i.MarginLeft, i.MarginTop, i.GapX, i.GapY);
    }

    private static async Task<LabelTemplate> LoadAsync(Guid id, AssetContext x, CancellationToken ct) =>
        await x.Db.LabelTemplates.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound("Label template");

    private static async Task<IResult> Create(LabelTemplateInput input, AssetContext x, CancellationToken ct)
    {
        var template = new LabelTemplate(x.Current.OrganisationId, input.Name);
        Apply(template, input);
        x.Db.Add(template);
        await x.Db.SaveChangesAsync(ct);
        return Results.Created($"/api/labels/templates/{template.Id}", Dto(template));
    }

    private static async Task<LabelTemplateDto> Update(Guid id, LabelTemplateInput input, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var template = await LoadAsync(id, x, ct);
        http.RequireMatch(template);
        Apply(template, input);
        await x.Db.SaveChangesAsync(ct);
        return Dto(template);
    }

    private static async Task<IResult> Delete(Guid id, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var template = await LoadAsync(id, x, ct);
        http.RequireMatch(template);
        x.Db.Remove(template);
        await x.Db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Print(PrintLabelsRequest request, HttpResponse response, PdfConverter pdf, IConfiguration configuration, AssetContext x, CancellationToken ct)
    {
        var ids = request.AssetIds?.Distinct().ToList() ?? [];
        if (ids.Count is 0 or > MaxLabels) throw new DomainException($"Choose between 1 and {MaxLabels} assets.", "AssetIds");
        if (request.Format is not ("html" or "pdf")) throw new DomainException("Format must be html or pdf.", "Format");
        if (request.Format == "pdf") pdf.RequireConfigured();
        var template = await LoadAsync(request.TemplateId, x, ct);
        if (request.Skip < 0 || request.Skip >= template.PerPage) throw new DomainException("Skip must be less than the number of labels on a sheet.", "Skip");

        var assets = await x.Reader.Summaries((await x.ScopeAsync(ct)).Apply(x.Db.Assets.AsNoTracking()).Where(a => ids.Contains(a.Id))).ToDictionaryAsync(a => a.Id, ct);
        if (assets.Count != ids.Count) throw ApiException.NotFound("One of the assets");
        var html = LabelPrinter.Html(template, ids.ConvertAll(id => assets[id]), request.Skip, configuration["PublicUrl"]);
        x.Db.Audit(x.Current.OrganisationId, "labels_printed", "LabelTemplate", template.Id, new { count = ids.Count });
        await x.Db.SaveChangesAsync(ct);
        if (request.Format == "pdf") return Results.File(await pdf.ConvertAsync(html, ct), "application/pdf", "labels.pdf");
        response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
        return Results.Content(html, "text/html", Encoding.UTF8);
    }
}
