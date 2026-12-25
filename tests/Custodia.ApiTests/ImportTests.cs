using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using ClosedXML.Excel;
using Custodia.Contracts;
using Custodia.Infrastructure.Importing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class ImportTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private readonly string _p = "Q" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(); // keeps tags unique per test. No tag holds a Q elsewhere, so a search never finds another test's
    public async ValueTask InitializeAsync() => _admin = await api.As("System Administrator");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<HttpResponseMessage> TryUpload(byte[] content, string name = "assets.csv", HttpClient? client = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", name } };
        return await (client ?? _admin).PostAsync("/api/imports", form, Ct);
    }

    private async Task<ImportUpload> Upload(byte[] content)
    {
        var response = await TryUpload(content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ImportUpload>(Ct))!;
    }

    private Task<ImportUpload> Upload(string csv) => Upload(Encoding.UTF8.GetBytes(csv.Replace("{p}", _p)));

    private async Task<ImportResult> Run(ImportUpload upload, string step, ImportOptions options)
    {
        var response = await _admin.PostAsJsonAsync($"/api/imports/{upload.Id}/{step}", options, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ImportResult>(Ct))!;
    }

    private static ImportOptions Suggested(ImportUpload upload) => new(upload.SuggestedMapping, CreateMissing: true);
    private async Task<int> Count() => (await _admin.GetFromJsonAsync<Page<AssetSummary>>($"/api/assets?search={_p}", Ct))!.Total;
    private async Task<AssetDetail> Get(string tag) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/by-tag/{_p}{tag}", Ct))!;

    [Fact]
    public async Task An_import_started_several_times_at_once_happens_once()
    {
        var upload = await Upload("Asset Tag,Name,Category\n{p}1,Laptop,Same\n{p}2,Desk,Same\n");
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _admin.PostAsJsonAsync($"/api/imports/{upload.Id}/commit", Suggested(upload), Ct)));
        // One that comes after the first has finished is told what the first did.
        var succeeded = results.Where(r => r.IsSuccessStatusCode).ToList();
        Assert.NotEmpty(succeeded);
        foreach (var response in succeeded) Assert.Equal(2, (await response.Content.ReadFromJsonAsync<ImportResult>(Ct))!.Created);
        Assert.All(results.Where(r => !r.IsSuccessStatusCode), r => Assert.True((int)r.StatusCode is 409 or 422, r.StatusCode.ToString()));
        Assert.Equal(2, await Count());
        await using var db = api.Database.Open();
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.RecordId == upload.Id && e.Action == "imported", Ct));
    }

    [Fact]
    public async Task Preview_changes_nothing_and_commit_does_what_it_showed()
    {
        var upload = await Upload("Asset Tag,Name,Category,Location,Assigned To,Cost,Currency\n{p}1,Laptop,IT > Laptop,Adelaide > Level 1,Sam Lee,\"$1,250.50\",AUD\n{p}2,Desk,Furniture,Adelaide,,,\n");
        Assert.Equal("custodian", upload.SuggestedMapping["Assigned To"]);
        var preview = await Run(upload, "preview", Suggested(upload));
        Assert.Equal((2, 0, 0), (preview.Created, preview.Updated, preview.Invalid));
        Assert.Contains("Location: Adelaide > Level 1", preview.WillCreate);
        Assert.Equal(0, await Count());
        await using (var db = api.Database.Open())
            Assert.False(await db.Locations.AnyAsync(l => l.Name == "Level 1", Ct));

        var result = await Run(upload, "commit", Suggested(upload));
        Assert.Equal((2, "Committed"), (result.Created, result.Status));
        var laptop = await Get("1");
        Assert.Equal((1250.50m, "Level 1", "Sam Lee", "Laptop"), (laptop.PurchasePrice, laptop.Summary.Location, laptop.Summary.Custodian, laptop.Summary.Category));
    }

    [Fact]
    public async Task A_lost_spreadsheet_is_not_blamed_on_somebody_else()
    {
        var upload = await Upload("Tag,Name,Category\n{p}1,A,Things\n");
        await using (var db = api.Database.Open())
        {
            var key = (await db.ImportJobs.SingleAsync(j => j.Id == upload.Id, Ct)).StorageKey;
            File.Delete(Assert.Single(Directory.GetFiles(api.Files, Path.GetFileName(key), SearchOption.AllDirectories)));
        }
        var response = await _admin.PostAsJsonAsync($"/api/imports/{upload.Id}/commit", Suggested(upload), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Upload it again", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Committing_twice_imports_once()
    {
        var upload = await Upload("Tag,Name,Category\n{p}1,A,Things\n");
        await Run(upload, "commit", Suggested(upload));
        Assert.Equal(1, (await Run(upload, "commit", Suggested(upload))).Created);
        Assert.Equal(1, await Count());
    }

    [Fact]
    public async Task Every_bad_row_is_reported_with_its_spreadsheet_row_and_good_rows_are_kept_whole()
    {
        var csv = "Tag,Name,Category,Status,Purchase Date\n{p}1,Good,Things,,\n{p}1,Repeat,Things,,\n,No tag,Things,,\n{p}2,,Things,,\n{p}3,Bad status,Things,Exploded,\n{p}4,Bad date,Things,,31/12/2026\n{p}5,Also good,Things,,2026-12-31\n";
        var upload = await Upload(csv);
        var preview = await Run(upload, "preview", Suggested(upload));
        Assert.Equal([3, 4, 5, 6, 7], preview.Errors.Select(e => e.Row));
        Assert.Contains("also on row 2", preview.Errors[0].Message);

        var refused = await _admin.PostAsJsonAsync($"/api/imports/{upload.Id}/commit", Suggested(upload), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(0, await Count());

        var result = await Run(upload, "commit", Suggested(upload) with { SkipInvalidRows = true });
        Assert.Equal((2, 5), (result.Created, result.Invalid));
        Assert.Equal("Good", (await Get("1")).Summary.Name);
        Assert.Equal(2, await Count());
    }

    [Fact]
    public async Task Update_changes_only_filled_cells()
    {
        var first = await Upload("Tag,Name,Category,Model,Notes\n{p}1,Laptop,Things,X1,Keep me\n");
        await Run(first, "commit", Suggested(first));
        var second = await Upload("Tag,Model,Notes\n{p}1,X2,\n");
        var result = await Run(second, "commit", Suggested(second) with { Mode = "Update" });
        Assert.Equal((0, 1), (result.Created, result.Updated));
        var asset = await Get("1");
        Assert.Equal(("X2", "Keep me", "Laptop"), (asset.Summary.Model, asset.Notes, asset.Summary.Name));
        var again = await Upload("Tag,Model\n{p}1,X2\n");
        Assert.Equal(1, (await Run(again, "preview", Suggested(again))).Unchanged);
    }

    [Fact]
    public async Task Modes_refuse_the_wrong_kind_of_row()
    {
        var upload = await Upload("Tag,Name,Category\n{p}1,A,Things\n");
        Assert.Contains("No asset", (await Run(upload, "preview", Suggested(upload) with { Mode = "Update" })).Errors[0].Message);
        await Run(upload, "commit", Suggested(upload));
        var again = await Upload("Tag,Name,Category\n{p}1,A,Things\n");
        Assert.Contains("already", (await Run(again, "preview", Suggested(again) with { Mode = "Create" })).Errors[0].Message);
    }

    [Fact]
    public async Task Without_create_missing_unknown_names_are_errors()
    {
        var upload = await Upload("Tag,Name,Category\n{p}1,A,Nonexistent{p}\n");
        Assert.Contains("no category named", (await Run(upload, "preview", Suggested(upload) with { CreateMissing = false })).Errors[0].Message);
    }

    [Fact]
    public async Task Custom_fields_import_with_dates_and_unique_values()
    {
        var expiry = await (await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"Tested {_p}", "Date"), Ct)).Content.ReadFromJsonAsync<CustomFieldDto>(Ct);
        await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"Rego {_p}", "Text", IsUnique: true), Ct);
        var upload = await Upload("Tag,Name,Category,Tested {p},Rego {p}\n{p}1,Van,Things,03/04/2026,ABC\n{p}2,Van,Things,,abc\n");
        Assert.Equal($"field:{expiry!.Id}", upload.SuggestedMapping[$"Tested {_p}"]);
        var result = await Run(upload, "commit", Suggested(upload) with { DateFormat = "dd/MM/yyyy", SkipInvalidRows = true });
        Assert.Contains("already used", Assert.Single(result.Errors).Message);
        Assert.Contains((await Get("1")).Fields, f => f.Value == "2026-04-03");
    }

    [Fact]
    public async Task Xlsx_dates_and_numbers_are_read_as_typed()
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet();
        sheet.Cell(1, 1).InsertData(new[] { new[] { "Tag", "Name", "Category", "Warranty Expiry", "Price", "Currency" } });
        sheet.Cell(2, 1).Value = _p + "1"; sheet.Cell(2, 2).Value = "Drill"; sheet.Cell(2, 3).Value = "Things";
        sheet.Cell(2, 4).Value = new DateTime(2028, 3, 4); sheet.Cell(2, 5).Value = 99.9; sheet.Cell(2, 6).Value = "AUD";
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        var upload = await Upload(stream.ToArray());
        await Run(upload, "commit", Suggested(upload) with { DateFormat = "MM/dd/yyyy" });
        var asset = await Get("1");
        Assert.Equal((new DateOnly(2028, 3, 4), 99.9m), (asset.Summary.WarrantyExpiry, asset.PurchasePrice));
    }

    [Fact]
    public async Task Undo_archives_new_assets_but_not_after_someone_edits_them()
    {
        var upload = await Upload("Tag,Name,Category\n{p}1,A,Things\n{p}2,B,Things\n");
        await Run(upload, "commit", Suggested(upload));
        Assert.Equal(HttpStatusCode.OK, (await _admin.PostAsync($"/api/imports/{upload.Id}/undo", null, Ct)).StatusCode);
        Assert.Equal(0, await Count());

        var second = await Upload("Tag,Name,Category\n{p}3,C,Things\n");
        await Run(second, "commit", Suggested(second));
        var edit = await Upload("Tag,Name\n{p}3,Changed\n");
        await Run(edit, "commit", Suggested(edit));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsync($"/api/imports/{second.Id}/undo", null, Ct)).StatusCode);
    }

    private async Task<ImportUndoResult> Undo(ImportUpload upload, bool check = false)
    {
        var response = await _admin.PostAsync($"/api/imports/{upload.Id}/undo{(check ? "?check=true" : "")}", null, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ImportUndoResult>(Ct))!;
    }

    [Fact]
    public async Task Undo_puts_every_changed_value_back_and_leaves_later_edits_alone()
    {
        var field = (await (await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"Bay {_p}", "Text"), Ct)).Content.ReadFromJsonAsync<CustomFieldDto>(Ct))!;
        var first = await Upload("Tag,Name,Category,Location,Status,Condition,Cost,Currency,Purchase Date,Assigned To,Bay {p},Notes\n{p}1,Laptop,Things,Depot {p},Available,Good,10.50,AUD,2026-01-02,Sam {p},A1,Old\n{p}2,Desk,Things,,,,,,,,,\n");
        await Run(first, "commit", Suggested(first));
        var before = await Get("1");

        var second = await Upload("Tag,Name,Category,Location,Status,Condition,Cost,Currency,Purchase Date,Assigned To,Bay {p},Notes,Model\n{p}1,Renamed,Other {p},Site {p},Retired,Poor,99,USD,2026-02-03,Lee {p},B2,New,X\n{p}2,Table,,,,,,,,,C3,,\n{p}3,New one,Things,,,,,,,,,,\n");
        Assert.Equal((1, 2), ((await Run(second, "commit", Suggested(second))) is var r ? (r.Created, r.Updated) : default));
        var edit = await Upload("Tag,Notes\n{p}2,Edited later\n");
        await Run(edit, "commit", Suggested(edit));

        var check = await Undo(second, check: true);
        Assert.Equal((1, 1, 1), (check.Restored, check.Archived, check.Skipped));
        Assert.Equal("Renamed", (await Get("1")).Summary.Name);

        var undone = await Undo(second);
        Assert.Equal((1, 1, 1), (undone.Restored, undone.Archived, undone.Skipped));
        Assert.Equal(_p + "2", Assert.Single(undone.Problems).Tag);
        var after = await Get("1");
        Assert.Equal(before.Summary with { Version = 0, UpdatedAt = default }, after.Summary with { Version = 0, UpdatedAt = default });
        Assert.Equal((before.PurchasePrice, before.Currency, before.PurchaseDate, before.Notes), (after.PurchasePrice, after.Currency, after.PurchaseDate, after.Notes));
        Assert.Equal("A1", after.Fields.Single(f => f.FieldId == field.Id).Value);
        var kept = await Get("2");
        Assert.Equal(("Table", "Edited later"), (kept.Summary.Name, kept.Notes));
        Assert.True((await Get("3")).Summary.IsArchived);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsync($"/api/imports/{second.Id}/undo", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Undo_handles_a_field_that_only_the_new_category_has()
    {
        var first = await Upload("Tag,Name,Category\n{p}1,Van,Things {p}\n{p}2,Car,Vehicles {p}\n");
        await Run(first, "commit", Suggested(first));
        await using (var db = api.Database.Open())
        {
            var vehicles = await db.AssetCategories.SingleAsync(c => c.Name == $"Vehicles {_p}", Ct);
            await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"Plate {_p}", "Text", vehicles.Id, IsUnique: true), Ct);
        }
        var second = await Upload("Tag,Category,Plate {p}\n{p}1,Vehicles {p},ABC\n");
        await Run(second, "commit", Suggested(second));
        Assert.Equal(1, (await Undo(second)).Restored);
        var van = await Get("1");
        Assert.Equal(($"Things {_p}", 0), (van.Summary.Category, van.Fields.Count(f => f.Value == "ABC")));
        // The number plate is free again.
        var third = await Upload("Tag,Plate {p}\n{p}2,ABC\n");
        Assert.Equal(1, (await Run(third, "commit", Suggested(third))).Updated);
    }

    [Fact]
    public async Task Undo_compares_unique_values_as_they_are_written_today()
    {
        var input = new CustomFieldInput($"Zones {_p}", "MultiSelect", Options: ["A", "B", "C"], IsUnique: true);
        var field = (await (await _admin.PostAsJsonAsync("/api/custom-fields", input, Ct)).Content.ReadFromJsonAsync<CustomFieldDto>(Ct))!;
        var first = await Upload("Tag,Name,Category,Zones {p}\n{p}1,Gate,Things,A; B\n{p}2,Door,Things,\n{p}3,Lock,Things,\n");
        await Run(first, "commit", Suggested(first));
        var second = await Upload("Tag,Zones {p},Notes\n{p}1,C,\n{p}3,,New\n");
        await Run(second, "commit", Suggested(second));
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/custom-fields/{field.Id}") { Content = JsonContent.Create(input with { Options = ["B", "A", "C"] }) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{field.Version}\"");
        (await _admin.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        var third = await Upload("Tag,Zones {p}\n{p}2,A; B\n"); // now saved as "B; A"
        await Run(third, "commit", Suggested(third));

        var undone = await Undo(second);
        Assert.Equal((1, 1), (undone.Restored, undone.Skipped));
        Assert.Contains("used by another asset", Assert.Single(undone.Problems).Message);
    }

    [Fact]
    public async Task Undo_does_not_empty_a_field_that_has_become_required()
    {
        var input = new CustomFieldInput($"Owner {_p}", "Text");
        var field = (await (await _admin.PostAsJsonAsync("/api/custom-fields", input, Ct)).Content.ReadFromJsonAsync<CustomFieldDto>(Ct))!;
        var first = await Upload("Tag,Name,Category\n{p}1,Van,Things\n");
        await Run(first, "commit", Suggested(first));
        var second = await Upload("Tag,Owner {p}\n{p}1,Sam\n");
        await Run(second, "commit", Suggested(second));
        async Task Require(bool required, int version)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/custom-fields/{field.Id}") { Content = JsonContent.Create(input with { IsRequired = required }) };
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            (await _admin.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        await Require(true, field.Version);
        var refused = await _admin.PostAsync($"/api/imports/{second.Id}/undo", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("is required", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Contains((await Get("1")).Fields, f => f.Value == "Sam");
        await Require(false, field.Version + 1); // other tests share this register
        Assert.Equal(1, (await Undo(second)).Restored);
    }

    [Fact]
    public async Task Undo_does_not_take_back_a_unique_value_that_another_asset_now_has()
    {
        await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput($"Rego {_p}", "Text", IsUnique: true), Ct);
        var first = await Upload("Tag,Name,Category,Rego {p}\n{p}1,Van,Things,ABC\n{p}2,Car,Things,\n");
        await Run(first, "commit", Suggested(first));
        var second = await Upload("Tag,Rego {p}\n{p}1,DEF\n");
        await Run(second, "commit", Suggested(second));
        var third = await Upload("Tag,Rego {p}\n{p}2,ABC\n");
        await Run(third, "commit", Suggested(third));
        var refused = await _admin.PostAsync($"/api/imports/{second.Id}/undo", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains((await Get("1")).Fields, f => f.Value == "DEF");
        await Undo(third);
        Assert.Equal(1, (await Undo(second)).Restored);
        Assert.Contains((await Get("1")).Fields, f => f.Value == "ABC");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Tag,Name\n")]
    [InlineData("Tag,Tag\n1,2\n")]
    [InlineData("PK not really a workbook")]
    public async Task Unusable_files_are_refused_politely(string content) =>
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await TryUpload(Encoding.UTF8.GetBytes(content))).StatusCode);

    [Fact]
    public async Task Import_needs_permission_and_presets_round_trip()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await TryUpload("Tag\n1\n"u8.ToArray(), client: await api.As("Standard User"))).StatusCode);
        await _admin.PostAsJsonAsync("/api/import-presets", new ImportPresetInput(_p, new(new Dictionary<string, string> { ["No."] = "tag" }, DateFormat: "dd/MM/yyyy")), Ct);
        var preset = (await _admin.GetFromJsonAsync<List<ImportPresetDto>>("/api/import-presets", Ct))!.Single(p => p.Name == _p);
        Assert.Equal(("tag", "dd/MM/yyyy"), (preset.Options.Mapping["No."], preset.Options.DateFormat));
    }

    [Fact]
    public async Task A_preset_can_be_replaced_but_not_over_a_change_nobody_saw()
    {
        ImportOptions Options(string column) => new(new Dictionary<string, string> { [column] = "tag" });
        var created = await _admin.PostAsJsonAsync("/api/import-presets", new ImportPresetInput(_p, Options("Old")), Ct);
        var preset = (await created.Content.ReadFromJsonAsync<ImportPresetDto>(Ct))!;
        async Task<HttpResponseMessage> Replace(ImportPresetInput input, int version, HttpClient? client = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/import-presets/{preset.Id}") { Content = JsonContent.Create(input) };
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            return await (client ?? _admin).SendAsync(request, Ct);
        }

        var replaced = (await (await Replace(new(_p, Options("New")), preset.Version)).Content.ReadFromJsonAsync<ImportPresetDto>(Ct))!;
        Assert.Equal((preset.Version + 1, "tag"), (replaced.Version, replaced.Options.Mapping["New"]));
        Assert.Equal(HttpStatusCode.Conflict, (await Replace(new(_p, Options("Late")), preset.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Replace(new(_p, Options("No")), replaced.Version, await api.As("Standard User"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Replace(new(_p, null!), replaced.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsJsonAsync("/api/import-presets", new ImportPresetInput(_p + "x", new(null!)), Ct)).StatusCode);
    }

    [Fact]
    public async Task Ten_thousand_rows_import_in_reasonable_time()
    {
        var csv = new StringBuilder("Tag,Name,Category,Location,Serial\n");
        for (var i = 0; i < 10_000; i++) csv.Append($"{_p}{i:00000},Laptop {i},Bulk,Site {i % 20},SN{i}\n");
        var upload = await Upload(csv.ToString());
        var clock = Stopwatch.StartNew();
        var preview = await Run(upload, "preview", Suggested(upload));
        var previewTime = clock.Elapsed;
        clock.Restart();
        Assert.Equal(10_000, (await Run(upload, "commit", Suggested(upload))).Created);
        Assert.Equal((10_000, 0), (preview.Created, preview.Invalid));
        Assert.Equal(10_000, await Count());
        TestContext.Current.TestOutputHelper!.WriteLine($"preview {previewTime.TotalSeconds:0.0}s commit {clock.Elapsed.TotalSeconds:0.0}s");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60) && previewTime < TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("-12.5", "-12.5")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("plain", "plain")]
    public void Exported_text_cannot_run_as_a_formula(string value, string expected) => Assert.Equal(expected, SpreadsheetSafety.Csv(value));
}
