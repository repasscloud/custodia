using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Custodia.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Custodia.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Xunit;

namespace Custodia.ApiTests;

public sealed class AttachmentTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private Guid _asset;

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        _asset = await NewAsset(null);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Guid> NewAsset(Guid? department)
    {
        var category = await Post<NodeDto>("/api/categories", new NodeInput("C" + Guid.NewGuid().ToString("N")));
        var status = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.Single(s => s.Name == "Available").Id;
        return (await Post<RecordVersion>("/api/assets", new AssetInput(Guid.NewGuid().ToString("N"), "Camera", category.Id, status, DepartmentId: department))).Id;
    }

    private async Task<T> Post<T>(string url, object body) => (await (await _admin.PostAsJsonAsync(url, body, Ct)).Content.ReadFromJsonAsync<T>(Ct))!;

    private static byte[] Photo(int width = 60, int height = 30, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Blue);
        // Red marks the left edge, so rotation can be checked.
        using (var canvas = new SKCanvas(bitmap)) canvas.DrawRect(0, 0, width / 3f, height, new SKPaint { Color = SKColors.Red });
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    /// <summary>Adds an EXIF block with an orientation and a recognisable text, as a phone would add a location.</summary>
    private static byte[] WithExif(byte[] jpeg, byte orientation)
    {
        byte[] secret = [.. "GPS-SECRET-LOCATION\0"u8];
        byte[] tiff = [.. "MM\0*"u8, 0, 0, 0, 8, 0, 2,
            0x01, 0x0E, 0, 2, 0, 0, 0, (byte)secret.Length, 0, 0, 0, 38, // description at offset 38
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0,
            0, 0, 0, 0, .. secret];
        byte[] body = [.. "Exif\0\0"u8, .. tiff];
        var length = body.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body, .. jpeg[2..]];
    }

    private async Task<HttpResponseMessage> Upload(byte[] bytes, string kind = "Photo", string name = "photo.jpg", Guid? uploadId = null, HttpClient? client = null, Guid? asset = null)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var form = new MultipartFormDataContent { { file, "file", name }, { new StringContent(kind), "kind" }, { new StringContent("Front"), "caption" } };
        if (uploadId is { } id) form.Add(new StringContent(id.ToString()), "uploadId");
        return await (client ?? _admin).PostAsync($"/api/assets/{asset ?? _asset}/attachments", form, Ct);
    }

    private async Task<AttachmentDto> Uploaded(byte[] bytes, string kind = "Photo", string name = "photo.jpg", Guid? uploadId = null)
    {
        var response = await Upload(bytes, kind, name, uploadId);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>(Ct))!;
    }

    private Task<byte[]> Download(Guid id, string what = "content") => _admin.GetByteArrayAsync($"/api/attachments/{id}/{what}", Ct);

    [Fact]
    public async Task Photo_loses_its_hidden_location_but_keeps_its_rotation()
    {
        var original = WithExif(Photo(), orientation: 6); // 6 = turn a quarter clockwise
        Assert.Contains("GPS-SECRET", Encoding.Latin1.GetString(original));
        var saved = await Uploaded(original);
        var bytes = await Download(saved.Id);
        Assert.DoesNotContain("GPS-SECRET", Encoding.Latin1.GetString(bytes));
        using var image = SKBitmap.Decode(bytes);
        Assert.Equal((30, 60), (image.Width, image.Height));
        Assert.True(image.GetPixel(15, 5).Red > 200); // the left edge is now the top
        Assert.True(image.GetPixel(15, 55).Blue > 200);
        Assert.Equal(("Photo", "Front", "photo.jpg", "image/jpeg", (long)bytes.Length), (saved.Kind, saved.Caption, saved.FileName, saved.ContentType, saved.Size));
    }

    [Theory]
    [InlineData(1, 60, 30, true, true)]
    [InlineData(2, 60, 30, false, true)]
    [InlineData(3, 60, 30, false, true)]
    [InlineData(4, 60, 30, true, true)]
    [InlineData(5, 30, 60, true, false)]
    [InlineData(6, 30, 60, true, false)]
    [InlineData(7, 30, 60, false, false)]
    [InlineData(8, 30, 60, false, false)]
    public async Task Every_camera_rotation_is_applied(byte orientation, int width, int height, bool redFirst, bool horizontal)
    {
        using var image = SKBitmap.Decode(await Download((await Uploaded(WithExif(Photo(), orientation))).Id));
        Assert.Equal((width, height), (image.Width, image.Height));
        var first = horizontal ? image.GetPixel(4, 15) : image.GetPixel(15, 4);
        var last = horizontal ? image.GetPixel(55, 15) : image.GetPixel(15, 55);
        Assert.True((redFirst ? first : last).Red > 200 && (redFirst ? last : first).Blue > 200);
    }

    [Fact]
    public async Task Large_photos_are_reduced_and_get_a_thumbnail()
    {
        var saved = await Uploaded(Photo(5000, 2500, SKEncodedImageFormat.Png), name: "big.png");
        Assert.Equal("big.jpg", saved.FileName);
        using var full = SKBitmap.Decode(await Download(saved.Id));
        using var small = SKBitmap.Decode(await Download(saved.Id, "thumbnail"));
        Assert.Equal((4096, 2048, 320, 160), (full.Width, full.Height, small.Width, small.Height));
    }

    [Theory]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("MZ this is a program")]
    [InlineData("")]
    public async Task Files_that_are_not_photos_or_pdfs_are_refused(string content) =>
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Upload(Encoding.UTF8.GetBytes(content))).StatusCode);

    [Fact]
    public async Task Damaged_photos_and_wrong_kinds_are_refused()
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Upload([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Upload(Photo(), kind: "Document")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Upload(Photo(), kind: "Nonsense")).StatusCode);
        Assert.Empty((await _admin.GetFromJsonAsync<List<AttachmentDto>>($"/api/assets/{_asset}/attachments", Ct))!);
    }

    [Fact]
    public async Task Oversized_files_are_refused()
    {
        var response = await Upload([.. "%PDF-"u8, .. new byte[20 * 1024 * 1024]], "Document", "big.pdf");
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.UnprocessableEntity, HttpStatusCode.RequestEntityTooLarge });
    }

    [Fact]
    public async Task Pdf_is_kept_exactly_and_served_as_a_download()
    {
        byte[] pdf = [.. "%PDF-1.7 test"u8];
        var saved = await Uploaded(pdf, "Document", "../../evil/warranty.pdf");
        Assert.Equal("warranty.pdf", saved.FileName);
        var response = await _admin.GetAsync($"/api/attachments/{saved.Id}/content", Ct);
        Assert.Equal(pdf, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"/api/attachments/{saved.Id}/thumbnail", Ct)).StatusCode);
    }

    [Fact]
    public async Task Retrying_an_upload_keeps_one_photo()
    {
        var uploadId = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Uploaded(Photo(), uploadId: uploadId)));
        Assert.Single(results.Select(r => r.Id).Distinct());
        Assert.Single((await _admin.GetFromJsonAsync<List<AttachmentDto>>($"/api/assets/{_asset}/attachments", Ct))!);
        // The losing uploads clean up after themselves: one photo and its thumbnail remain.
        Assert.Equal(2, Directory.GetFiles(Path.Combine(api.Files, "attachments"), $"{results[0].Id:N}*").Length);
    }

    [Fact]
    public async Task Permissions_and_departments_are_enforced()
    {
        var mine = (await Post<NodeDto>("/api/departments", new NodeInput("Mine"))).Id;
        var saved = await Uploaded(Photo());
        var manager = await api.As("Department Manager", mine);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/attachments/{saved.Id}/content", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(Photo(), client: manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Upload(Photo(), client: manager, asset: await NewAsset(mine))).StatusCode);
        var viewer = await api.As("Read-only User");
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/attachments/{saved.Id}/content", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(Photo(), client: viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Upload(Photo(), "Damage", client: await api.As("Stocktake Officer"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync($"/api/attachments/{saved.Id}/content", Ct)).StatusCode);
    }

    [Fact]
    public async Task Caption_edit_and_delete_check_versions_and_leave_history()
    {
        var saved = await Uploaded(Photo());
        async Task<HttpResponseMessage> Send(HttpMethod method, string? version)
        {
            var request = new HttpRequestMessage(method, $"/api/attachments/{saved.Id}") { Content = JsonContent.Create(new AttachmentInput("Damage", "Cracked")) };
            if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
            return await _admin.SendAsync(request, Ct);
        }
        Assert.Equal(428, (int)(await Send(HttpMethod.Put, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, "\"1\"")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Delete, "\"1\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "\"2\"")).StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(api.Files, "attachments"), $"{saved.Id:N}*"));
        var history = await _admin.GetFromJsonAsync<List<HistoryEntry>>($"/api/assets/{_asset}/history", Ct);
        Assert.Equal(["attachment_deleted", "attachment_added", "created"], history!.Select(h => h.Action));
    }

    private async Task<Guid?> MainPhoto()
    {
        var row = (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{_asset}", Ct))!.Summary;
        var listed = (await _admin.GetFromJsonAsync<Page<AssetSummary>>($"/api/assets?search={row.Tag}", Ct))!.Items.Single();
        Assert.Equal(row.PhotoId, listed.PhotoId);
        return row.PhotoId;
    }

    private static async Task<HttpStatusCode> MakeMain(HttpClient client, Guid id, int version, string query = "")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/attachments/{id}/main{query}");
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return (await client.SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task A_check_finds_every_file_that_is_missing_or_changed()
    {
        async Task<FileCheckResult> Check()
        {
            await using var scope = api.Scope();
            return await scope.ServiceProvider.GetRequiredService<FileCheck>().RunAsync(Ct);
        }
        AttachmentDto gone = await Uploaded(Photo(), name: "gone.jpg"), changed = await Uploaded(Photo(), name: "changed.jpg"), small = await Uploaded(Photo(), name: "small.jpg");
        var before = await Check();
        Assert.True(before.IsComplete, string.Join("\n", before.Problems));
        Assert.True(before.Checked >= 3);

        string At(AttachmentDto file) => Path.Combine(api.Files, "attachments", $"{file.Id:N}");
        var (first, second, third) = (await File.ReadAllBytesAsync(At(gone), Ct), await File.ReadAllBytesAsync(At(changed), Ct), await File.ReadAllBytesAsync(At(small) + "-thumbnail", Ct));
        File.Delete(At(gone));
        await File.WriteAllBytesAsync(At(changed), [.. second[..^1], (byte)~second[^1]], Ct); // the same size
        File.Delete(At(small) + "-thumbnail");
        try
        {
            var after = await Check();
            Assert.Equal(["gone.jpg is missing.", "changed.jpg has changed since it was added.", "the small copy of small.jpg is missing."], after.Problems.Select(p => p[(p.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
            Assert.Equal(before.Checked, after.Checked);

            if (!OperatingSystem.IsWindows())
            {
                // One file that cannot be read is a problem with that file. A whole folder, such as a share that is offline, is not.
                var folder = Path.Combine(api.Files, "attachments");
                var mode = File.GetUnixFileMode(At(small));
                File.SetUnixFileMode(At(small), UnixFileMode.None);
                try { Assert.Contains((await Check()).Problems, p => p.EndsWith("small.jpg cannot be read.", StringComparison.Ordinal)); }
                finally { File.SetUnixFileMode(At(small), mode); }
                mode = File.GetUnixFileMode(folder);
                File.SetUnixFileMode(folder, UnixFileMode.None);
                try
                {
                    var offline = await Check();
                    Assert.Empty(offline.Problems);
                    Assert.Equal((0, before.Checked), (offline.Checked, Assert.Single(offline.Unreachable).Value));
                }
                finally { File.SetUnixFileMode(folder, mode); }
            }
        }
        finally
        {
            foreach (var (path, bytes) in new[] { (At(gone), first), (At(changed), second), (At(small) + "-thumbnail", third) }) await File.WriteAllBytesAsync(path, bytes, Ct);
        }
        Assert.True((await Check()).IsComplete);
    }

    [Fact]
    public async Task First_photo_is_the_main_one_until_another_is_chosen()
    {
        var document = await Uploaded([.. "%PDF-1.7 test"u8], "Document", "a.pdf");
        Assert.Null(await MainPhoto());
        AttachmentDto first = await Uploaded(Photo()), second = await Uploaded(Photo()), third = await Uploaded(Photo());
        Assert.Equal(first.Id, await MainPhoto());

        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, second.Id, 1));
        Assert.Equal(second.Id, await MainPhoto());
        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, third.Id, 1));
        Assert.Equal(third.Id, await MainPhoto());
        Assert.Equal(HttpStatusCode.Conflict, await MakeMain(_admin, second.Id, 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await MakeMain(_admin, document.Id, 1));

        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/attachments/{third.Id}");
        delete.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete, Ct)).StatusCode);
        Assert.Equal(first.Id, await MainPhoto());
        var history = await _admin.GetFromJsonAsync<List<HistoryEntry>>($"/api/assets/{_asset}/history", Ct);
        Assert.Equal(2, history!.Count(h => h.Action == "main_photo_chosen"));
    }

    [Fact]
    public async Task A_moved_main_photo_never_replaces_one_that_somebody_chose()
    {
        _asset = await NewAsset(null);
        AttachmentDto first = await Uploaded(Photo()), moved = await Uploaded(Photo()), chosen = await Uploaded(Photo());
        Assert.Equal(first.Id, await MainPhoto());
        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, moved.Id, 1, "?unlessChosen=true"));
        Assert.Equal(moved.Id, await MainPhoto()); // being first is not a choice

        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, chosen.Id, 1));
        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, first.Id, 1, "?unlessChosen=true"));
        Assert.Equal(chosen.Id, await MainPhoto());
    }

    [Fact]
    public async Task People_choosing_main_photos_at_once_leave_exactly_one()
    {
        for (var round = 0; round < 5; round++)
        {
            _asset = await NewAsset(null);
            var photos = new List<AttachmentDto>();
            for (var i = 0; i < 4; i++) photos.Add(await Uploaded(Photo()));
            Assert.All(await Task.WhenAll(photos.Select(p => MakeMain(_admin, p.Id, 1))), s => Assert.Equal(HttpStatusCode.OK, s));
            await using var db = api.Database.Open();
            Assert.Equal(await MainPhoto(), (await db.Attachments.SingleAsync(a => a.AssetId == _asset && a.IsMain, Ct)).Id);
        }
    }

    [Fact]
    public async Task Choosing_the_current_main_photo_again_cannot_undo_a_choice_made_meanwhile()
    {
        _asset = await NewAsset(null);
        var (chosen, current) = (await Uploaded(Photo()), await Uploaded(Photo()));
        Assert.Equal(HttpStatusCode.OK, await MakeMain(_admin, current.Id, 1));

        // Someone else is part-way through choosing the other photo, so this request has to wait for them.
        await using var db = api.Database.Open();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Assets.Where(a => a.Id == _asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), Ct);
        var again = MakeMain(_admin, current.Id, 2);
        await Task.Delay(1500, Ct);
        Assert.False(again.IsCompleted);
        foreach (var photo in await db.Attachments.Where(a => a.AssetId == _asset).ToListAsync(Ct)) photo.SetMain(photo.Id == chosen.Id);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Conflict, await again);
        Assert.Equal(chosen.Id, (await db.Attachments.AsNoTracking().SingleAsync(a => a.AssetId == _asset && a.IsMain, Ct)).Id);
    }

    [Fact]
    public async Task Choosing_the_main_photo_needs_permission_and_the_department()
    {
        var saved = await Uploaded(Photo());
        Assert.Equal(HttpStatusCode.Forbidden, await MakeMain(await api.As("Read-only User"), saved.Id, 1));
        var other = (await Post<NodeDto>("/api/departments", new NodeInput(Guid.NewGuid().ToString("N")))).Id;
        Assert.Equal(HttpStatusCode.NotFound, await MakeMain(await api.As("Department Manager", other), saved.Id, 1));
    }
}
