using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Custodia.ApiTests;

public sealed class WebAppTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("custodia-web-").FullName;
    private readonly WebApplicationFactory<Program> _factory;

    public WebAppTests()
    {
        File.WriteAllText(Path.Combine(_root, "index.html"), "<title>Custodia</title>");
        Directory.CreateDirectory(Path.Combine(_root, "assets"));
        File.WriteAllText(Path.Combine(_root, "assets", "app-1.js"), "1");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseWebRoot(_root));
    }

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private Task<HttpResponseMessage> Get(string path) => _factory.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("/")]
    [InlineData("/a/0198c0de000070008000000000000001")]
    [InlineData("/account")]
    [InlineData("/import")]
    [InlineData("/maintenance")]
    [InlineData("/maintenance/plans")]
    [InlineData("/people")]
    [InlineData("/users")]
    [InlineData("/places/locations")]
    [InlineData("/reports")]
    [InlineData("/reports/asset-register")]
    public async Task Page_is_served_with_a_strict_policy(string path)
    {
        var response = await Get(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Custodia", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.Equal("no-cache", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Built_files_are_cached_for_good() =>
        Assert.Contains("immutable", (await Get("/assets/app-1.js")).Headers.CacheControl!.ToString());

    [Theory]
    [InlineData("/api/assets")]
    [InlineData("/something-else")]
    [InlineData("/reports/../appsettings.json")]
    public async Task Other_addresses_never_get_the_page(string path)
    {
        var response = await Get(path);
        Assert.False(response.IsSuccessStatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
