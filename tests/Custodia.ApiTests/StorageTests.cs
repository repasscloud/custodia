using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Custodia.Contracts;
using Custodia.Domain.Importing;
using Custodia.Infrastructure.Storage;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>A real S3-compatible server that checks keys and signatures.</summary>
public sealed class S3Server : IAsyncLifetime
{
    public const string Key = "custodia-test", Secret = "custodia-test-secret";
    private readonly IContainer _container = new ContainerBuilder("rustfs/rustfs:1.1.0")
        .WithEnvironment("RUSTFS_ACCESS_KEY", Key).WithEnvironment("RUSTFS_SECRET_KEY", Secret).WithPortBinding(9000, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilExternalTcpPortIsAvailable(9000)).Build();
    public string Address => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(9000)}";
    public AmazonS3Client Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        Client = new AmazonS3Client(new BasicAWSCredentials(Key, Secret), new AmazonS3Config { ServiceURL = Address, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        for (var i = 0; ; i++)
            try { await Client.ListBucketsAsync(); return; }
            catch (Exception) when (i < 60) { await Task.Delay(500); }
    }

    public async Task<string> NewBucket()
    {
        var name = "b" + Guid.NewGuid().ToString("N");
        await Client.PutBucketAsync(new Amazon.S3.Model.PutBucketRequest { BucketName = name, UseClientRegion = false });
        return name;
    }

    public async Task<string[]> Files(string bucket) =>
        ((await Client.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []).Select(o => o.Key).ToArray();

    public Dictionary<string, string> Settings(string bucket, string provider = "S3", string secret = Secret) => new()
    {
        ["Storage:Provider"] = provider, ["Storage:S3:Endpoint"] = Address, ["Storage:S3:AllowHttp"] = "true", ["Storage:S3:Bucket"] = bucket,
        ["Storage:S3:Prefix"] = "custodia", ["Storage:S3:AccessKey"] = Key, ["Storage:S3:SecretKey"] = secret,
    };

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await _container.DisposeAsync();
    }
}

public sealed class StorageTests(ApiFixture api, S3Server s3) : IClassFixture<ApiFixture>, IClassFixture<S3Server>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Pdf = [.. "%PDF-1.7 stored"u8];

    internal static async Task<Guid> NewAsset(HttpClient admin)
    {
        var category = await (await admin.PostAsJsonAsync("/api/categories", new NodeInput("C" + Guid.NewGuid().ToString("N")), Ct)).Content.ReadFromJsonAsync<NodeDto>(Ct);
        var status = (await admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.Single(s => s.Name == "Available").Id;
        var saved = await admin.PostAsJsonAsync("/api/assets", new AssetInput(Guid.NewGuid().ToString("N"), "Camera", category!.Id, status), Ct);
        return (await saved.Content.ReadFromJsonAsync<RecordVersion>(Ct))!.Id;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, Guid asset) => client.PostAsync($"/api/assets/{asset}/attachments",
        new MultipartFormDataContent { { new ByteArrayContent(Pdf), "file", "a.pdf" }, { new StringContent("Document"), "kind" } }, Ct);

    internal static async Task<Guid> Upload(HttpClient client, Guid asset)
    {
        var response = await Send(client, asset);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>(Ct))!.Id;
    }

    internal static Task<HttpResponseMessage> Get(HttpClient client, Guid id) => client.GetAsync($"/api/attachments/{id}/content", Ct);

    private static async Task Refused(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("storage_unavailable", body);
        Assert.DoesNotContain(S3Server.Key, body);
    }

    [Fact]
    public async Task Changing_storage_only_affects_new_files()
    {
        var (first, second) = (await s3.NewBucket(), await s3.NewBucket());
        await api.RestartAsync([]);
        // The check below covers every file, so what other tests left in buckets that are gone must not count. Tests run in any order.
        await using (var db = api.Database.Open()) await db.Attachments.ExecuteDeleteAsync(Ct);
        var admin = await api.As("System Administrator");
        var asset = await NewAsset(admin);
        var inFolder = await Upload(admin, asset);

        await api.RestartAsync(s3.Settings(first));
        admin = await api.As("System Administrator");
        var inFirst = await Upload(admin, asset);
        Assert.Equal([$"custodia/attachments/{inFirst:N}"], await s3.Files(first));
        Assert.Empty(Directory.GetFiles(Path.Combine(api.Files, "attachments"), $"{inFirst:N}*"));

        // A second bucket, with the first kept as older storage.
        var settings = s3.Settings(second);
        foreach (var (key, value) in s3.Settings(first)) if (key.StartsWith("Storage:S3:")) settings[key.Replace(":S3:", ":Older:0:")] = value;
        await api.RestartAsync(settings);
        admin = await api.As("System Administrator");
        var inSecond = await Upload(admin, asset);
        await Upload(admin, asset);
        Assert.True((await Check()).IsComplete);
        foreach (var id in new[] { inFolder, inFirst, inSecond })
            Assert.Equal(Pdf, await (await Get(admin, id)).Content.ReadAsByteArrayAsync(Ct));

        // Deleting reaches the storage that holds the file.
        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/attachments/{inFirst}");
        delete.Headers.IfMatch.Add(new EntityTagHeaderValue("\"1\""));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(delete, Ct)).StatusCode);
        Assert.Empty(await s3.Files(first));

        // Back to the folder: the bucket stays readable while its settings remain, and says so when they are gone.
        await api.RestartAsync(s3.Settings(second, "FileSystem"));
        admin = await api.As("System Administrator");
        Assert.Equal(HttpStatusCode.OK, (await Get(admin, inSecond)).StatusCode);
        await Upload(admin, asset);
        Assert.Equal(2, (await s3.Files(second)).Length);
        await api.RestartAsync([]);
        admin = await api.As("System Administrator");
        await Refused(await Get(admin, inSecond));
        Assert.Equal(HttpStatusCode.OK, (await Get(admin, inFolder)).StatusCode);
        // What cannot be reached is never reported as lost, or as checked.
        var check = await Check();
        Assert.Empty(check.Problems);
        Assert.Equal((2, false), (Assert.Single(check.Unreachable).Value, check.IsComplete));
        Assert.True(check.Checked >= 2);
    }

    private async Task<FileCheckResult> Check()
    {
        await using var scope = api.Scope();
        return await scope.ServiceProvider.GetRequiredService<FileCheck>().RunAsync(Ct);
    }

    [Fact]
    public async Task Missing_files_and_refused_keys_are_reported_and_keep_no_record()
    {
        var bucket = await s3.NewBucket();
        await api.RestartAsync(s3.Settings(bucket));
        var admin = await api.As("System Administrator");
        var asset = await NewAsset(admin);
        var lost = await Upload(admin, asset);
        await s3.Client.DeleteObjectAsync(bucket, $"custodia/attachments/{lost:N}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(admin, lost)).StatusCode);

        foreach (var settings in new[] { s3.Settings(bucket, secret: "wrong"), s3.Settings("no-such-bucket") })
        {
            await api.RestartAsync(settings);
            admin = await api.As("System Administrator");
            await Refused(await Send(admin, asset));
            Assert.Single((await admin.GetFromJsonAsync<List<AttachmentDto>>($"/api/assets/{asset}/attachments", Ct))!);
        }
    }

    [Fact]
    public async Task Server_configuration_never_borrows_keys_saved_in_the_app()
    {
        var bucket = await s3.NewBucket();
        await api.RestartAsync([]);
        var admin = await api.As("System Administrator");
        await SaveInApp(admin, new("S3", bucket, Endpoint: s3.Address, Prefix: "custodia", AccessKey: S3Server.Key, SecretKey: S3Server.Secret, AllowHttp: true));
        var asset = await NewAsset(admin);
        await Upload(admin, asset);

        // The same bucket, with keys that do not work: refused, although working keys are saved.
        await api.RestartAsync(s3.Settings(bucket, secret: "wrong"));
        admin = await api.As("System Administrator");
        await Refused(await Send(admin, asset));
        Assert.Single(await s3.Files(bucket));

        await api.RestartAsync([]); // the other tests start with the folder
        await SaveInApp(await api.As("System Administrator"), new("Folder"));
    }

    private static async Task SaveInApp(HttpClient admin, StorageSettingsInput input)
    {
        var version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.Storage.Version;
        var save = new HttpRequestMessage(HttpMethod.Put, "/api/settings/storage") { Content = JsonContent.Create(input) };
        save.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(save, Ct)).StatusCode);
    }

    [Fact]
    public async Task Imports_are_in_the_bucket_until_they_are_finished()
    {
        var bucket = await s3.NewBucket();
        await api.RestartAsync(s3.Settings(bucket));
        var admin = await api.As("System Administrator");
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("Asset tag,Name,Category\nS3-1,Camera,Cameras\n")), "file", "a.csv" } };
        var upload = (await (await admin.PostAsync("/api/imports", form, Ct)).Content.ReadFromJsonAsync<ImportUpload>(Ct))!;
        Assert.Equal([$"custodia/imports/{upload.Id:N}"], await s3.Files(bucket));
        var preview = await admin.PostAsJsonAsync($"/api/imports/{upload.Id}/preview", new ImportOptions(upload.SuggestedMapping, CreateMissing: true), Ct);
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync(Ct));
        for (var i = 0; i < 2; i++) // a repeat, as after a lost connection, does not need the file
        {
            var commit = await admin.PostAsJsonAsync($"/api/imports/{upload.Id}/commit", new ImportOptions(upload.SuggestedMapping, CreateMissing: true), Ct);
            Assert.Equal(1, (await commit.Content.ReadFromJsonAsync<ImportResult>(Ct))!.Created);
            Assert.Empty(await s3.Files(bucket));
        }
    }

    [Fact]
    public async Task Spreadsheets_that_nobody_imported_are_removed_after_a_week()
    {
        var bucket = await s3.NewBucket();
        await api.RestartAsync(s3.Settings(bucket));
        var admin = await api.As("System Administrator");
        async Task<Guid> Upload(string tag)
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes($"Asset tag,Name\n{tag},Camera\n")), "file", "a.csv" } };
            return (await (await admin.PostAsync("/api/imports", form, Ct)).Content.ReadFromJsonAsync<ImportUpload>(Ct))!.Id;
        }
        var (old, recent) = (await Upload("OLD-1"), await Upload("NEW-1"));
        await using (var db = api.Database.Open())
        {
            // Older ones in a bucket that is no longer set up must not hold it up.
            var owner = await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == old, Ct);
            for (var i = 0; i < 25; i++) db.Add(new ImportJob(owner.OrganisationId, "gone.csv", owner.CreatedBy, DateTimeOffset.UtcNow.AddDays(-30), "s3://gone"));
            await db.SaveChangesAsync(Ct);
            await db.ImportJobs.Where(j => j.Id == old).ExecuteUpdateAsync(s => s.SetProperty(j => j.CreatedAt, DateTimeOffset.UtcNow.AddDays(-8)), Ct);
            await db.ImportJobs.Where(j => j.Id == recent).ExecuteUpdateAsync(s => s.SetProperty(j => j.CreatedAt, DateTimeOffset.UtcNow.AddDays(-6)), Ct);
        }
        var last = await Upload("NEW-2");
        Assert.Equal(new[] { recent, last }.Select(id => $"custodia/imports/{id:N}").Order(), (await s3.Files(bucket)).Order());
        await using (var db = api.Database.Open())
        {
            Assert.False(await db.ImportJobs.AnyAsync(j => j.Id == old, Ct));
            Assert.Equal(25, await db.ImportJobs.CountAsync(j => j.StoredIn == "s3://gone", Ct));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/imports/{old}/preview", new ImportOptions(new Dictionary<string, string>()), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_spreadsheet_that_could_not_be_deleted_after_its_import_goes_later()
    {
        var bucket = await s3.NewBucket();
        await api.RestartAsync(s3.Settings(bucket));
        var admin = await api.As("System Administrator");
        async Task<ImportUpload> Upload(string tag)
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes($"Asset tag,Name,Category\n{tag},Camera,Cameras\n")), "file", "a.csv" } };
            return (await (await admin.PostAsync("/api/imports", form, Ct)).Content.ReadFromJsonAsync<ImportUpload>(Ct))!;
        }
        var done = await Upload("LEFT-1");
        var commit = await admin.PostAsJsonAsync($"/api/imports/{done.Id}/commit", new ImportOptions(done.SuggestedMapping, CreateMissing: true), Ct);
        Assert.True(commit.IsSuccessStatusCode, await commit.Content.ReadAsStringAsync(Ct));
        await using var db = api.Database.Open();
        Assert.False((await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == done.Id, Ct)).HasFile);

        // As if storage had refused the deletion: the file is still there, and the record says so.
        var waiting = await Upload("LEFT-2");
        await db.ImportJobs.Where(j => j.Id == waiting.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ImportStatus.Committed), Ct);
        var last = await Upload("LEFT-3");
        Assert.Equal([$"custodia/imports/{last.Id:N}"], await s3.Files(bucket));
        var kept = await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == waiting.Id, Ct);
        Assert.Equal((ImportStatus.Committed, false), (kept.Status, kept.HasFile)); // the history stays
    }

    [Theory]
    [InlineData("must use https", "Endpoint=http://storage.local")]
    [InlineData("must look like", "Endpoint=storage.local")]
    [InlineData("must look like", "Endpoint=https://key:secret@storage.local")]
    [InlineData("needs a region")]
    [InlineData("neither", "Region=ap-southeast-2", "AccessKey=only-half")]
    public void Unsafe_or_incomplete_settings_stop_the_server(string problem, params string[] settings)
    {
        var values = settings.Select(s => s.Split('=', 2)).ToDictionary(s => $"Storage:S3:{s[0]}", s => (string?)s[1]);
        values["Storage:S3:Bucket"] = "files";
        values["Storage:Provider"] = "S3";
        var e = Assert.Throws<StorageException>(() => StorageSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()));
        Assert.Contains(problem, e.Message);
        Assert.DoesNotContain("only-half", e.Message);
    }
}
