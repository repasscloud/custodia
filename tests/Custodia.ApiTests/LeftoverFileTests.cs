using Custodia.Domain.Importing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class LeftoverFileTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Files_that_cannot_be_deleted_do_not_hold_up_the_other_old_ones()
    {
        var admin = await api.As("System Administrator");
        async Task Upload()
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent("Asset tag,Name\nX-1,Camera\n"u8.ToArray()), "file", "a.csv" } };
            Assert.True((await admin.PostAsync("/api/imports", form, Ct)).IsSuccessStatusCode);
        }
        await Upload();
        await using var db = api.Database.Open();
        var first = await db.ImportJobs.AsNoTracking().FirstAsync(j => j.StoredIn == "", Ct);
        var old = Enumerable.Range(0, 30).Select(i => new ImportJob(first.OrganisationId, "old.csv", first.CreatedBy, DateTimeOffset.UtcNow.AddDays(-30 + i / 2), "")).ToList();
        db.AddRange(old);
        await db.SaveChangesAsync(Ct);
        // A folder where the file should be cannot be deleted as a file. The oldest and newest are the worst places for one.
        var stubborn = new[] { old[0], old[^1] };
        foreach (var job in stubborn)
        {
            var folder = Directory.CreateDirectory(Path.Combine(api.Files, job.StorageKey)).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "x"), "x", Ct);
        }
        var ids = old.Select(j => j.Id).ToList();
        for (var i = 0; i < 80 && await db.ImportJobs.CountAsync(j => ids.Contains(j.Id), Ct) > stubborn.Length; i++) await Upload();
        Assert.Equal(stubborn.Select(j => j.Id).Order(), (await db.ImportJobs.Where(j => ids.Contains(j.Id)).Select(j => j.Id).ToListAsync(Ct)).Order());
    }
}
