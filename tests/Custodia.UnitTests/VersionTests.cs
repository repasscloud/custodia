using System.Text.RegularExpressions;
using Xunit;

namespace Custodia.UnitTests;

public sealed partial class VersionTests
{
    [Fact]
    public void The_server_the_app_and_the_example_have_the_same_version()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Custodia.slnx"))) root = root.Parent ?? throw new InvalidOperationException("The repository was not found.");
        var server = ServerVersion().Match(File.ReadAllText(Path.Combine(root.FullName, "Directory.Build.props"))).Groups[1].Value;
        var app = AppVersion().Match(File.ReadAllText(Path.Combine(root.FullName, "app", "pubspec.yaml"))).Groups[1].Value;
        Assert.NotEmpty(server);
        Assert.Equal(server, app);
        Assert.Contains($"\nCUSTODIA_IMAGE=ghcr.io/repasscloud/custodia:{server}\n", File.ReadAllText(Path.Combine(root.FullName, "deploy", "examples", ".env.example")));
    }

    [GeneratedRegex("<Version>(.+?)</Version>")]
    private static partial Regex ServerVersion();
    [GeneratedRegex(@"^version: (.+?)\+\d+\s*$", RegexOptions.Multiline)]
    private static partial Regex AppVersion();
}
