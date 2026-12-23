using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Custodia.Contracts;
using Custodia.Infrastructure.Labels;
using Xunit;
using ZXing;
using ZXing.Common;

namespace Custodia.ApiTests;

public sealed partial class LabelTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private Guid _category, _status;

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        _category = (await Post<NodeDto>("/api/categories", new NodeInput("C" + Guid.NewGuid().ToString("N")))).Id;
        _status = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.Single(s => s.Name == "Available").Id;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> Post<T>(string url, object body)
    {
        var response = await _admin.PostAsJsonAsync(url, body, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task<(Guid Id, string Tag)> Asset(string? serial = null, string name = "Laptop", Guid? department = null)
    {
        var tag = "T-" + Guid.NewGuid().ToString("N")[..8];
        return ((await Post<RecordVersion>("/api/assets", new AssetInput(tag, name, _category, _status, SerialNumber: serial, DepartmentId: department))).Id, tag);
    }

    /// <summary>
    /// Draws the modules as pixels and reads them with an unrelated decoder. QR uses its clean-image mode, because
    /// its search for a code within a photo misses about 1% of perfectly valid ones.
    /// </summary>
    private static string? Decode(bool[][] rows, BarcodeFormat format)
    {
        const int scale = 4;
        var tall = rows.Length == 1 ? 40 : scale;
        int width = rows[0].Length * scale, height = rows.Length * tall;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) pixels[y * width + x] = rows[y / tall][x / scale] ? (byte)0 : (byte)255;
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [format], PureBarcode = format == BarcodeFormat.QR_CODE } };
        return reader.Decode(new RGBLuminanceSource(pixels, width, height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
    }

    [Fact]
    public void Codes_can_be_read_by_an_independent_decoder()
    {
        var all = new string([.. Enumerable.Range(32, 95).Select(i => (char)i)]);
        foreach (var text in new[] { "A", "ASSET-000123", "abc xyz/9", all[..48], all[48..] }) Assert.Equal(text, Decode([Barcodes.Code128(text)], BarcodeFormat.CODE_128));
        for (var i = 0; i < 200; i++)
        {
            var link = LabelLinks.For(Guid.NewGuid(), i % 2 == 0 ? "https://assets.example.com" : null);
            Assert.Equal(link, Decode(Barcodes.Qr(link), BarcodeFormat.QR_CODE));
        }
    }

    [Fact]
    public void Label_links_survive_a_change_of_address_and_ignore_other_codes()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, LabelLinks.Read(LabelLinks.For(id, null)));
        Assert.Equal(id, LabelLinks.Read(LabelLinks.For(id, "https://old.example.com/custodia/")));
        foreach (var other in new[] { "https://example.com/", "https://example.com/a/123", "ASSET-1", "javascript:/a/" + id.ToString("N"), "custodia:x" }) Assert.Null(LabelLinks.Read(other));
    }

    [Fact]
    public async Task Scanning_finds_labels_tags_and_serial_numbers()
    {
        var serial = "SN" + Guid.NewGuid().ToString("N")[..8];
        var (id, tag) = await Asset(serial);
        await Asset(serial);
        async Task<ScanResult> Scan(string code) => await Post<ScanResult>("/api/assets/scan", new ScanRequest(code));
        foreach (var (code, by) in new[] { (LabelLinks.For(id, null), "Label"), ($"https://x.example/a/{id:N}", "Label"), ($" {tag.ToLowerInvariant()} ", "Tag") })
        {
            var found = await Scan(code);
            Assert.Equal((by, id), (found.MatchedBy, Assert.Single(found.Assets).Id));
        }
        var serials = await Scan(serial.ToLowerInvariant());
        Assert.Equal(("SerialNumber", 2), (serials.MatchedBy, serials.Assets.Count));
        var nothing = await Scan("nope");
        Assert.Null(nothing.MatchedBy);
        Assert.Empty(nothing.Assets);
    }

    [Fact]
    public async Task Scanning_hides_other_departments()
    {
        var (id, _) = await Asset();
        var manager = await api.As("Department Manager", (await Post<NodeDto>("/api/departments", new NodeInput("Mine"))).Id);
        var response = await manager.PostAsJsonAsync("/api/assets/scan", new ScanRequest(LabelLinks.For(id, null)), Ct);
        Assert.Empty((await response.Content.ReadFromJsonAsync<ScanResult>(Ct))!.Assets);
    }

    [Fact]
    public async Task Sheet_labels_land_in_the_right_place_and_continue_on_a_second_page()
    {
        var template = await Post<LabelTemplateDto>("/api/labels/templates", new LabelTemplateInput("Sheet", "Both", "A4", 70, 37, 3, 8, 0, 0.5m, 0, 0, "Property of <Us>", ["Name", "SerialNumber"]));
        var assets = new List<Guid>();
        for (var i = 0; i < 3; i++) assets.Add((await Asset("S1", "<b>Bold</b>")).Id);
        var html = await Html(new PrintLabelsRequest(template.Id, assets, Skip: 22));
        Assert.Equal(["left:70mm;top:259.5mm", "left:140mm;top:259.5mm", "left:0mm;top:0.5mm"], Position().Matches(html).Select(m => m.Value));
        Assert.Equal(2, html.Split("<div class=\"page\">").Length - 1);
        Assert.Equal(6, html.Split("<svg").Length - 1);
        Assert.Contains("Property of &lt;Us&gt;", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("size: 210mm 297mm", html);
    }

    [GeneratedRegex("left:[\\d.]+mm;top:[\\d.]+mm")]
    private static partial Regex Position();

    private async Task<string> Html(PrintLabelsRequest request)
    {
        var response = await _admin.PostAsJsonAsync("/api/labels/print", request, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, html);
        return html;
    }

    [Fact]
    public async Task Ready_made_templates_print_and_bad_layouts_are_refused()
    {
        var (id, tag) = await Asset();
        var templates = await _admin.GetFromJsonAsync<List<LabelTemplateDto>>("/api/labels/templates", Ct);
        Assert.True(templates!.Count >= 3);
        foreach (var t in templates) Assert.Contains(tag, await Html(new PrintLabelsRequest(t.Id, [id])));
        foreach (var bad in new[]
                 {
                     new LabelTemplateInput("Too wide", Paper: "A4", Width: 80, Columns: 3), new LabelTemplateInput("Tiny", Width: 2),
                     new LabelTemplateInput("Code", Code: "Aztec"), new LabelTemplateInput("Line", Lines: ["Password"]), new LabelTemplateInput(""),
                 })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsJsonAsync("/api/labels/templates", bad, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsJsonAsync("/api/labels/print", new PrintLabelsRequest(templates[0].Id, [Guid.NewGuid()]), Ct)).StatusCode);
        Assert.Equal(501, (int)(await _admin.PostAsJsonAsync("/api/labels/print", new PrintLabelsRequest(templates[0].Id, [id], Format: "pdf"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("Read-only User")).PostAsJsonAsync("/api/labels/print", new PrintLabelsRequest(templates[0].Id, [id]), Ct)).StatusCode);
    }
}
