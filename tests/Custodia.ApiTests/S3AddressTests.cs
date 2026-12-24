using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.S3;
using Custodia.Infrastructure.Storage;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>These change the environment of the whole process, so nothing else may run beside them.</summary>
[CollectionDefinition(nameof(S3AddressTests), DisableParallelization = true)]
public sealed class S3AddressCollection;

/// <summary>Where files are sent, and with whose keys, on a server that also has settings for other AWS tools.</summary>
[Collection(nameof(S3AddressTests))]
public sealed class S3AddressTests : IDisposable
{
    private static readonly string[] Names = ["AWS_ENDPOINT_URL", "AWS_ENDPOINT_URL_S3", "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS",
        "AWS_PROFILE", "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN"];
    private const string AmazonHost = "files.s3.ap-southeast-2.amazonaws.com";
    private readonly Dictionary<string, string?> _before = Names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
    private readonly string? _profiles = AWSConfigs.AWSProfilesLocation;
    private readonly string _folder = Directory.CreateTempSubdirectory("custodia-aws").FullName;

    public S3AddressTests()
    {
        foreach (var name in Names) Environment.SetEnvironmentVariable(name, null);
        // Never the real file of whoever runs the tests.
        AWSConfigs.AWSProfilesLocation = Path.Combine(_folder, "credentials");
    }

    public void Dispose()
    {
        foreach (var (name, value) in _before) Environment.SetEnvironmentVariable(name, value);
        AWSConfigs.AWSProfilesLocation = _profiles;
        FallbackInternalConfigurationFactory.Reset();
        Directory.Delete(_folder, recursive: true);
    }

    private static readonly S3Settings Settings = new("files", "ap-southeast-2", AccessKey: "custodia-key", SecretKey: "made-up");

    private void Server(string kind)
    {
        var profile = "[default]\naws_access_key_id = profile-key\naws_secret_access_key = made-up\n";
        if (kind == "profile") profile += "endpoint_url = https://elsewhere.invalid\n";
        else if (kind.Length > 0) Environment.SetEnvironmentVariable(kind, "https://elsewhere.invalid");
        File.WriteAllText(Path.Combine(_folder, "credentials"), profile);
        FallbackInternalConfigurationFactory.Reset(); // Amazon's library reads these once and keeps them
    }

    [Theory]
    [InlineData("AWS_ENDPOINT_URL")]
    [InlineData("AWS_ENDPOINT_URL_S3")]
    [InlineData("profile")]
    public async Task Only_Custodia_chooses_the_address(string kind)
    {
        Server(kind);
        // Without our setting the library does go elsewhere, so this test can fail.
        var library = new Service();
        using (var plain = new AmazonS3Client(new BasicAWSCredentials("a", "b"), new AmazonS3Config { RegionEndpoint = RegionEndpoint.APSoutheast2, HttpClientFactory = library }))
            await plain.PutObjectAsync(new() { BucketName = "files", Key = "a", ContentBody = "a" }, TestContext.Current.CancellationToken);
        Assert.Contains("elsewhere.invalid", library.Requests.Single().Host);

        foreach (var keys in new[] { Settings, Settings with { AccessKey = null, SecretKey = null } })
            Assert.Equal(AmazonHost, (await Save(keys, new())).Single().Host);
        Assert.Equal("storage.example.com", (await Save(Settings with { Endpoint = "https://storage.example.com" }, new())).Single().Host);
    }

    [Fact]
    public async Task Blank_keys_come_from_the_usual_AWS_places()
    {
        var blank = Settings with { AccessKey = null, SecretKey = null };
        Server("");
        Assert.Equal("profile-key", (await Save(blank, new())).Single().Key);
        Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", "environment-key");
        Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", "made-up");
        Assert.Equal("environment-key", (await Save(blank, new())).Single().Key);
        Assert.Equal("custodia-key", (await Save(Settings, new())).Single().Key);
    }

    [Fact]
    public async Task Refused_keys_are_never_swapped_for_others()
    {
        Server("");
        Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", "environment-key");
        Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", "made-up");
        var service = new Service(HttpStatusCode.Forbidden);
        Assert.Contains("refused", (await Assert.ThrowsAsync<StorageException>(() => Save(Settings, service))).Message);
        Assert.NotEmpty(service.Requests);
        Assert.All(service.Requests, r => Assert.Equal((AmazonHost, "custodia-key"), r));
    }

    private static async Task<List<(string Host, string Key)>> Save(S3Settings settings, Service service)
    {
        using var store = new S3Store(settings, service);
        await store.SaveAsync("a", new MemoryStream([1]), TestContext.Current.CancellationToken);
        return service.Requests;
    }

    /// <summary>Answers in place of the storage, so nothing leaves the computer, and notes who was asked with which key.</summary>
    private sealed class Service(HttpStatusCode status = HttpStatusCode.OK) : Amazon.Runtime.HttpClientFactory
    {
        public List<(string Host, string Key)> Requests { get; } = [];
        public override HttpClient CreateHttpClient(IClientConfig config) => new(new Handler(this, status));
        public override bool UseSDKHttpClientCaching(IClientConfig config) => false;

        private sealed class Handler(Service service, HttpStatusCode status) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var signed = request.Headers.GetValues("Authorization").Single();
                service.Requests.Add((request.RequestUri!.Host, signed.Split("Credential=")[1].Split('/')[0]));
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("") });
            }
        }
    }
}
