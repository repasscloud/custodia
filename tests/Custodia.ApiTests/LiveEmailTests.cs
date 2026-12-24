using System.Text.Json;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Microsoft365;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>Sends one real email through each account in a file that you keep outside this repository. See docs/email-testing.md. Never runs in CI.</summary>
public sealed class LiveEmailTests(ITestOutputHelper output)
{
    private sealed record Plan(string Recipient, List<EmailSettings> Accounts);
    private static string? File => Environment.GetEnvironmentVariable("CUSTODIA_LIVE_EMAIL");
    public static bool Wanted => !string.IsNullOrEmpty(File) && Environment.GetEnvironmentVariable("CI") is null;

    [Fact(Skip = "Needs real accounts. See docs/email-testing.md.", SkipUnless = nameof(Wanted))]
    public async Task Real_accounts_accept_an_email()
    {
        var plan = JsonSerializer.Deserialize<Plan>(await System.IO.File.ReadAllTextAsync(File!, TestContext.Current.CancellationToken), JsonSerializerOptions.Web)!;
        using var http = new HttpClient();
        var sender = new EmailSender(new MicrosoftGraph(http, new ConfigurationBuilder().AddEnvironmentVariables().Build()), new EmailApis(http));
        var failed = 0;
        foreach (var account in plan.Accounts)
        {
            var name = $"{account.Provider} {account.Method} {account.Region}".TrimEnd();
            try
            {
                var message = new EmailMessage(plan.Recipient, $"Custodia live test: {name}", "Plain text: naïve café ✓", Html: "<p>HTML: naïve café ✓</p>", Attachments: [new("list.csv", "text/csv", "tag,name"u8.ToArray())]);
                output.WriteLine($"{name}: accepted {DateTime.UtcNow:yyyy-MM-dd}, ID {await sender.SendAsync(account.Checked(), message, TestContext.Current.CancellationToken) ?? "none"}");
            }
            // The account's settings hold secrets, so only the message is shown.
            catch (Exception e) { failed++; output.WriteLine($"{name}: failed. {e.Message}"); }
        }
        Assert.True(plan.Accounts.Count > 0 && failed == 0, $"{failed} of {plan.Accounts.Count} accounts failed.");
    }
}
