using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Custodia.Infrastructure.Storage;

/// <summary>
/// A bucket on Amazon S3 or a compatible service. Without an endpoint it is Amazon, in <paramref name="Region"/>. Without
/// keys, the server uses the identity its host gives it, such as an instance role.
/// </summary>
public sealed record S3Settings(string Bucket, string? Region = null, string? Endpoint = null, string? Prefix = null,
    string? AccessKey = null, string? SecretKey = null, bool PathStyle = true, bool AllowHttp = false)
{
    /// <summary>Where files are, without credentials: keys can be replaced and old files still open.</summary>
    public string Location => $"s3:{(Endpoint ?? $"https://s3.{Region}.amazonaws.com").TrimEnd('/').ToLowerInvariant()}/{Bucket}/{Folder}";
    public string Folder => Prefix?.Trim('/') is { Length: > 0 } prefix ? prefix + "/" : "";

    /// <summary>Returns this when usable, otherwise throws with what to fix.</summary>
    public S3Settings Checked()
    {
        if (string.IsNullOrWhiteSpace(Bucket)) throw new StorageException("S3 storage needs a bucket name.");
        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            if (string.IsNullOrWhiteSpace(Region)) throw new StorageException("S3 storage needs a region, or the address of an S3-compatible service.");
        }
        else if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http") || address.UserInfo.Length > 0)
            throw new StorageException("The S3 address must look like https://storage.example.com.");
        else if (address.Scheme == "http" && !AllowHttp)
            throw new StorageException("The S3 address must use https. Allow http only for storage on a private network.");
        if (string.IsNullOrEmpty(AccessKey) != string.IsNullOrEmpty(SecretKey)) throw new StorageException("Give both the S3 access key and the secret key, or neither.");
        if (Location.Length > 500) throw new StorageException("The S3 address, bucket and prefix are too long.");
        return this;
    }

    public override string ToString() => Location; // never the keys, even in a log
}

public sealed class S3Store : IFileStore, IDisposable
{
    private readonly S3Settings _settings;
    private readonly AmazonS3Client _client;

    /// <param name="http">For tests. Null uses Amazon's own connections.</param>
    public S3Store(S3Settings settings, HttpClientFactory? http = null)
    {
        _settings = settings.Checked();
        var config = new AmazonS3Config
        {
            Timeout = TimeSpan.FromSeconds(60), ConnectTimeout = TimeSpan.FromSeconds(5), MaxErrorRetry = 2,
            // Only Custodia's settings choose the address. AWS_ENDPOINT_URL or an AWS profile may be meant for other tools.
            IgnoreConfiguredEndpointUrls = true,
            // Many compatible services do not know Amazon's newer checksums.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (http is not null) config.HttpClientFactory = http;
        if (string.IsNullOrWhiteSpace(settings.Endpoint)) config.RegionEndpoint = RegionEndpoint.GetBySystemName(settings.Region);
        else
        {
            config.ServiceURL = settings.Endpoint;
            config.ForcePathStyle = settings.PathStyle;
            config.AuthenticationRegion = settings.Region ?? "us-east-1";
        }
        _client = string.IsNullOrEmpty(settings.AccessKey) ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(settings.AccessKey, settings.SecretKey), config);
    }

    public string Location => _settings.Location;

    public Task SaveAsync(string key, Stream content, CancellationToken ct) => Try(() => _client.PutObjectAsync(
        new PutObjectRequest { BucketName = _settings.Bucket, Key = _settings.Folder + key, InputStream = content, ContentType = "application/octet-stream" }, ct));

    public async Task<Stream> OpenAsync(string key, CancellationToken ct) =>
        (await Try(() => _client.GetObjectAsync(_settings.Bucket, _settings.Folder + key, ct))).ResponseStream;

    public Task DeleteAsync(string key, CancellationToken ct) => Try(() => _client.DeleteObjectAsync(_settings.Bucket, _settings.Folder + key, ct));

    private async Task<T> Try<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchKey") { throw new FileNotFoundException("The stored file does not exist.", e); }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket") { throw new StorageException($"The bucket {_settings.Bucket} does not exist.", e); }
        catch (AmazonS3Exception e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        { throw new StorageException("The file storage refused the server's access. Check its keys and permissions.", e); }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or TimeoutException)
        { throw new StorageException("The file storage could not be reached. Try again shortly.", e); }
    }

    public void Dispose() => _client.Dispose();
}
