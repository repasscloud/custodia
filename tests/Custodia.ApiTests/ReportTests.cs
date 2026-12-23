using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Custodia.Contracts;
using Xunit;

namespace Custodia.ApiTests;

public sealed class ReportTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private Guid _category, _available, _missing;
    private readonly string _p = "r" + Guid.NewGuid().ToString("N")[..7];

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        var statuses = await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses");
        (_available, _missing) = (statuses!.Single(s => s.Name == "Available").Id, statuses!.Single(s => s.Name == "Missing").Id);
        _category = await Node("categories", _p);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Guid> Node(string route, string name) =>
        (await (await _admin.PostAsJsonAsync($"/api/{route}", new NodeInput(name), Ct)).Content.ReadFromJsonAsync<NodeDto>(Ct))!.Id;

    private async Task Asset(string tag, string name = "Laptop", Func<AssetInput, AssetInput>? change = null)
    {
        var input = new AssetInput($"{_p}-{tag}", name, _category, _available);
        var response = await _admin.PostAsJsonAsync("/api/assets", change?.Invoke(input) ?? input, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private string Yaml(string rest = "") => $"name: Test\ndataset: assets\ncolumns:\n  - field: tag\n  - field: name\nfilters:\n  - field: category\n    op: eq\n    value: {_p}\n{rest}";

    private async Task<HttpResponseMessage> TryUpload(string yaml, string? template = null, string? slug = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(slug ?? _p), "slug" }, { new ByteArrayContent(Encoding.UTF8.GetBytes(yaml)), "definition", "report.yaml" } };
        if (template is not null) form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(template)), "template", "template.liquid");
        return await _admin.PostAsync("/api/reports", form, Ct);
    }

    private async Task<ReportDto> Managed(string? slug = null) =>
        (await _admin.GetFromJsonAsync<List<ReportDto>>("/api/reports/manage", Ct))!.Single(r => r.Slug == (slug ?? _p));

    private async Task Install(string yaml, string? template = null)
    {
        var response = await TryUpload(yaml, template);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var enabled = await _admin.PutAsJsonAsync($"/api/reports/{_p}/enabled", new EnableReportRequest(true, (await Managed()).ContentHash), Ct);
        Assert.Equal(HttpStatusCode.NoContent, enabled.StatusCode);
    }

    private Task<HttpResponseMessage> Run(string format = "json", object? parameters = null, HttpClient? client = null, string? slug = null) =>
        (client ?? _admin).PostAsJsonAsync($"/api/reports/{slug ?? _p}/run", new { format, parameters }, Ct);

    private async Task<ReportData> Data(object? parameters = null, HttpClient? client = null, string? slug = null)
    {
        var response = await Run("json", parameters, client, slug);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ReportData>(Ct))!;
    }

    private static async Task AssertError(HttpResponseMessage response, int status, string contains)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == (int)response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Contains(contains, JsonDocument.Parse(body).RootElement.ToString());
    }

    [Fact]
    public async Task Every_built_in_report_is_valid_and_runs_in_every_format()
    {
        var reports = (await _admin.GetFromJsonAsync<List<ReportDto>>("/api/reports/manage", Ct))!.Where(r => r.IsBuiltIn).ToList();
        Assert.Equal(7, reports.Count);
        Assert.All(reports, r => Assert.True(r.IsEnabled, string.Join(" ", r.Problems)));
        foreach (var report in reports)
            foreach (var format in new[] { "json", "html", "csv", "xlsx" })
            {
                var response = await Run(format, slug: report.Slug);
                Assert.True(response.IsSuccessStatusCode, $"{report.Slug} {format}: {await response.Content.ReadAsStringAsync(Ct)}");
            }
        await AssertError(await Run("pdf", slug: "asset-register"), 501, "pdf_not_configured");
    }

    [Fact]
    public async Task Customer_report_runs_only_after_approval_and_stops_when_its_file_changes()
    {
        await Asset("1");
        await TryUpload(Yaml());
        await AssertError(await Run(), 404, "not_found");
        await Install(Yaml());
        Assert.Equal($"{_p}-1", Assert.Single((await Data()).Rows)[0]);

        // Someone edits the file in the mounted folder.
        await File.WriteAllTextAsync(Path.Combine(api.Reports, _p, "report.yaml"), Yaml().Replace("name: Test", "name: Changed"), Ct);
        await AssertError(await Run(), 404, "not_found");
        Assert.True((await Managed()).NeedsApproval);
        await AssertError(await _admin.PutAsJsonAsync($"/api/reports/{_p}/enabled", new EnableReportRequest(true, "old"), Ct), 409, "conflict");
    }

    [Fact]
    public async Task A_folder_dropped_on_disk_is_found_and_its_mistakes_explained()
    {
        Directory.CreateDirectory(Path.Combine(api.Reports, _p));
        await File.WriteAllTextAsync(Path.Combine(api.Reports, _p, "report.yaml"), "name: X\ndataset: assets\ncolumns:\n  - field: password\n", Ct);
        var report = await Managed();
        Assert.False(report.IsEnabled);
        Assert.Contains("no field 'password'", Assert.Single(report.Problems));
    }

    [Theory]
    [InlineData("name: X\ndataset: users\ncolumns: [{field: tag}]", "dataset must be one of")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: tag}]\nfilter: []", "report.yaml line")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: id}]", "no field 'id'")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: tag}]\nfilters: [{field: tag, op: like, value: a}]", "op must be one of")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: tag}]\nfilters: [{field: warrantyExpiry, op: lt, value: soon}]", "needs a date")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: tag}]\nfilters: [{field: tag, parameter: nope}]", "no parameter named")]
    [InlineData("name: X\ndataset: assets\ncolumns: [{field: tag}]\nfilters: [{field: tag, op: eq}]", "exactly one of")]
    [InlineData(": : :", "report.yaml")]
    public async Task Invalid_definitions_are_refused_with_a_reason(string yaml, string reason) => await AssertError(await TryUpload(yaml), 422, reason);

    [Theory]
    [InlineData("../escape")]
    [InlineData("/etc")]
    [InlineData("Upper")]
    [InlineData("")]
    [InlineData("asset-register")]
    public async Task Bad_or_reserved_ids_are_refused(string slug) => await AssertError(await TryUpload(Yaml(), slug: slug), 422, "report");

    [Fact]
    public async Task Sql_text_in_a_parameter_is_only_ever_text()
    {
        await Asset("1", "O'Brien laptop");
        await Install(Yaml("  - field: name\n    op: contains\n    parameter: q\nparameters:\n  - name: q\n"));
        Assert.Single((await Data(new { q = "o'brien" })).Rows);
        Assert.Empty((await Data(new { q = "' OR 1=1 --" })).Rows);
        Assert.Single((await Data()).Rows); // blank optional parameter skips the filter
        await AssertError(await Run(parameters: new { nope = "1" }), 422, "no parameter named");
    }

    [Fact]
    public async Task Asset_names_cannot_inject_html_or_formulas()
    {
        await Asset("1", "<script>alert(1)</script>");
        await Asset("2", "=HYPERLINK(\"http://x\")");
        await Install(Yaml(), "{% for row in rows %}<p>{{ row.name }}</p>{% endfor %}");
        var response = await Run("html");
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("\"'=HYPERLINK", await (await Run("csv")).Content.ReadAsStringAsync(Ct));
        using var book = new XLWorkbook(await (await Run("xlsx")).Content.ReadAsStreamAsync(Ct));
        Assert.False(book.Worksheet(1).Cell(3, 2).HasFormula);
    }

    [Fact]
    public async Task Runaway_and_broken_templates_are_stopped()
    {
        await AssertError(await TryUpload(Yaml(), "{% for x in %}"), 422, "template.liquid");
        await Install(Yaml(), "{% for a in (1..100000) %}{% for b in (1..100000) %}x{% endfor %}{% endfor %}");
        await AssertError(await Run("html"), 422, "too much work");
    }

    [Fact]
    public async Task Templates_cannot_read_files()
    {
        await Asset("1");
        var response = await TryUpload(Yaml(), "{% include '/etc/passwd' %}");
        if (!response.IsSuccessStatusCode) return;
        await Install(Yaml(), "{% include '/etc/passwd' %}");
        Assert.DoesNotContain("root:", await (await Run("html")).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Department_users_only_see_their_rows_and_never_the_audit_trail()
    {
        var mine = await Node("departments", "Mine");
        await Asset("mine", change: a => a with { DepartmentId = mine });
        await Asset("other");
        await Install(Yaml());
        var manager = await api.As("Department Manager", mine);
        Assert.Equal($"{_p}-mine", Assert.Single((await Data(client: manager)).Rows)[0]);
        Assert.Equal(2, (await Data()).Rows.Count);
        await AssertError(await Run(client: manager, slug: "audit-trail"), 422, "permission");
        await AssertError(await Run(client: await api.As("Asset Administrator", mine), slug: "audit-trail"), 422, "whole organisation");
        await AssertError(await manager.GetAsync("/api/reports/manage", Ct), 403, "forbidden");
    }

    [Fact]
    public async Task Filters_grouping_custom_fields_and_dates_work()
    {
        var field = await (await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"RAM {_p}", "Integer", _category), Ct)).Content.ReadFromJsonAsync<CustomFieldDto>(Ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await Asset("a", change: a => a with { WarrantyExpiry = today.AddDays(10), Fields = new Dictionary<Guid, string?> { [field!.Id] = "32" } });
        await Asset("b", change: a => a with { WarrantyExpiry = today.AddDays(200), StatusId = _missing });
        await Asset("c");
        var yaml = $"name: T\ndataset: assets\ngroupBy: status\ncolumns: [{{field: tag}}, {{field: 'custom:ram {_p}'}}, {{field: condition}}]\nfilters:\n  - {{field: category, value: {_p}}}\n";

        await Install(yaml + "  - {field: warrantyExpiry, op: lte, value: today+90}\n");
        Assert.Equal([$"{_p}-a", "32", "Good"], Assert.Single((await Data()).Rows));
        await Install(yaml + $"  - {{field: 'custom:RAM {_p}', op: empty}}\n  - {{field: condition, op: in, values: [good, new]}}\n");
        Assert.Equal([$"{_p}-c", $"{_p}-b"], (await Data()).Rows.Select(r => r[0]));
        await Install(yaml + "  - {field: status, op: ne, value: missing}\n");
        Assert.Contains("Available (2)", await (await Run("html")).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Deleting_a_report_leaves_other_files_alone()
    {
        await Install(Yaml());
        var note = Path.Combine(api.Reports, _p, "notes.txt");
        await File.WriteAllTextAsync(note, "keep", Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/reports/{_p}", Ct)).StatusCode);
        Assert.True(File.Exists(note));
        await AssertError(await _admin.DeleteAsync("/api/reports/asset-register", Ct), 422, "Only customer reports");
    }

    [Fact]
    public async Task Dashboard_counts_only_what_the_viewer_may_see()
    {
        var mine = await Node("departments", "Dash");
        await Asset("1", change: a => a with { DepartmentId = mine, StatusId = _missing });
        await Asset("2");
        var board = await (await api.As("Department Manager", mine)).GetFromJsonAsync<DashboardDto>("/api/dashboard", Ct);
        Assert.Equal((1, 1), (board!.TotalAssets, board.Missing));
        Assert.Equal(("Missing", 1), (board.ByStatus.Single().Name, board.ByStatus.Single().Count));
    }
}
