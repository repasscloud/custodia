using Custodia.Api.Access;
using Custodia.Api.Http;
using Custodia.Api.Licensing;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Infrastructure.People;
using Custodia.Infrastructure.Microsoft365;
using Custodia.Infrastructure.Settings;

namespace Custodia.Api.Settings;

public static class DirectoryEndpoints
{
    private const int MostShown = 200;

    public static void MapDirectory(this IEndpointRouteBuilder app)
    {
        var directory = app.MapGroup("/api/directory").WithTags("Directory import").Requires(Permissions.SystemManage).WithoutSeat();
        directory.MapGet("/groups", async (string? search, SettingsStore store, MicrosoftGraph graph, CancellationToken ct) =>
            (await graph.GroupsAsync((await Settings(store, ct)).App(), search, ct)).Select(g => new DirectoryGroupDto(g.Id, g.Name)));
        directory.MapPost("/preview", async (SettingsStore store, DirectoryImport import, CurrentUserContext current, CancellationToken ct) =>
        {
            RequireWholeOrganisation(current);
            return Describe(await import.PlanAsync(await Settings(store, ct), ct));
        });
        directory.MapPost("/import", async (DirectoryImportRequest request, SettingsStore store, DirectoryImport import, CurrentUserContext current, CancellationToken ct) =>
        {
            RequireWholeOrganisation(current);
            var plan = await import.PlanAsync(await Settings(store, ct), ct);
            if (plan.Token != request.Token) throw new ApiException(409, "directory_changed", "The directory or the people in Custodia changed since the preview. Preview it again.");
            return Describe(await import.ApplyAsync(current.OrganisationId, plan, null, ct));
        });
    }

    /// <summary>The import covers every department, so someone limited to one may not run it.</summary>
    internal static void RequireWholeOrganisation(CurrentUserContext current)
    {
        if (current.Required.DepartmentScopeId is not null) throw ApiException.Forbidden();
    }

    private static async Task<DirectorySettings> Settings(SettingsStore store, CancellationToken ct) =>
        (await store.SavedDirectoryAsync(ct)).Value ?? throw new ApiException(422, "not_set_up", "Enter the Entra ID details first.");

    internal static DirectoryRunDto Describe(Domain.Organisation.DirectorySync run) => new(run.StartedAt, run.Day is not null, run.Added, run.Updated, run.Left, run.Problem);

    private static DirectoryPreviewDto Describe(DirectoryPlan plan)
    {
        int Count(DirectoryAction action) => plan.Changes.Count(c => c.Action == action);
        // Those who left while holding assets come first, because they need something done.
        var shown = plan.Changes.OrderByDescending(c => c.AssetsHeld).ThenByDescending(c => c.Action == DirectoryAction.Leave).Take(MostShown)
            .Select(c => new DirectoryChangeDto(c.Action.ToString(), c.From?.Name ?? c.Person!.Name, c.From?.Email ?? c.Person?.Email, c.AssetsHeld));
        return new(plan.Token, plan.Found, Count(DirectoryAction.Add), Count(DirectoryAction.Link), Count(DirectoryAction.Update), Count(DirectoryAction.Return), Count(DirectoryAction.Leave),
            plan.Changes.Count(c => c.AssetsHeld > 0), [.. shown], [.. plan.Unclear.Take(MostShown)], [.. plan.UnknownDepartments.Take(MostShown)]);
    }
}

/// <summary>Runs the daily import from two in the morning, in the organisation's time zone.</summary>
public sealed class DirectoryWorker(IServiceScopeFactory scopes, ILogger<DirectoryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                (services.GetRequiredService<CurrentUserContext>().ActsAs, services.GetRequiredService<CurrentUserContext>().Source) = ("Directory import", "directory");
                var run = await services.GetRequiredService<DailyDirectorySync>().RunAsync((await services.GetRequiredService<SettingsStore>().SavedDirectoryAsync(stoppingToken)).Value, stoppingToken);
                if (run?.Problem is not null) log.LogWarning("The daily directory import changed nothing: {Problem}", run.Problem);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The daily directory import failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
