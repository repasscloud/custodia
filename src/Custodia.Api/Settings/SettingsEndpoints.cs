using Custodia.Api.Access;
using Custodia.Api.Http;
using Custodia.Api.Licensing;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Microsoft365;
using Custodia.Infrastructure.People;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Settings;
using Custodia.Infrastructure.Storage;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace Custodia.Api.Settings;

public static class SettingsEndpoints
{
    public static void MapSettings(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/api/settings").WithTags("Server settings").Requires(Permissions.SystemManage).WithoutSeat();
        settings.MapGet("/", Get);
        settings.MapPut("/email", SaveEmail);
        settings.MapPost("/email/test", TestEmail);
        settings.MapPut("/storage", SaveStorage);
        // It decides who gets which role, so it needs the right to manage users as well.
        settings.MapPut("/sso", SaveSso).Requires(Permissions.UsersManage);
        settings.MapPut("/directory", SaveDirectory);
        settings.MapPost("/storage/test", async (FileStorage storage, CancellationToken ct) =>
        {
            await FileStorage.TestAsync(await storage.CurrentAsync(ct), ct);
            return Results.NoContent();
        });
    }

    private static async Task<ServerSettingsDto> Get(SettingsStore store, StorageSettings server, ISecretProtector secrets, CustodiaDbContext db, MicrosoftGraph microsoft, CancellationToken ct)
    {
        // Read once, so the version always belongs to the values shown with it.
        var savedEmail = await store.SavedEmailAsync(ct);
        var email = store.InUse(savedEmail);
        var saved = await store.SavedStorageAsync(ct);
        var bucket = server.IsManaged ? server.S3 : saved.Value?.Current;
        var sso = await store.SavedSsoAsync(ct);
        var (people, last) = (await store.SavedDirectoryAsync(ct), await db.DirectorySyncs.AsNoTracking().OrderByDescending(s => s.StartedAt).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct));
        var on = sso.Value ?? new SsoSettings();
        var older = server.Older.Concat(saved.Value?.Older ?? []).Where(b => b.Location != bucket?.Location).Select(b => b.Bucket).Distinct().ToList();
        return new(secrets.IsAvailable,
            new(savedEmail.Version, store.EmailIsManaged, email.Method.ToString(), email.Host, email.Port, email.Security.ToString(), email.UserName, email.TenantId,
                email.ClientId, email.Secret is not null, email.From, email.To, email.Hour, email.Days, email.UsedProvider?.ToString(), email.Region, email.Domain, email.Stream, email.ConfigurationSet, email.UseCertificate, email.ReplyTo),
            new(saved.Version, server.IsManaged, bucket is null ? "Folder" : "S3", bucket?.Bucket, bucket?.Region, bucket?.Endpoint, bucket?.Prefix,
                bucket?.AccessKey, bucket?.SecretKey is not null, bucket?.PathStyle ?? true, bucket?.AllowHttp ?? false, older),
            new(sso.Version, on.Enabled, Text(on.Name), Text(on.Authority), Text(on.ClientId), on.Secret is not null, on.Scopes, on.GroupsClaim, Text(on.PublicUrl),
                sso.Value is null ? null : on.RedirectUrl, on.SessionHours, [.. on.Groups.Select(g => new SsoGroupDto(g.Group, g.Name, g.RoleId, g.DepartmentId))]),
            new(people.Version, people.Value?.TenantId, people.Value?.ClientId, people.Value?.Secret is not null, people.Value?.Daily ?? false,
                [.. (people.Value?.Groups ?? []).Select(g => new DirectoryGroupDto(g.Id, g.Name))], last is null ? null : DirectoryEndpoints.Describe(last)),
            [.. EmailProviders.Routes.GroupBy(r => r.Provider).Select(g => new EmailProviderDto(g.Key.ToString(), [.. g.Select(r => new EmailMethodDto(r.Method.ToString(), r.Required, r.Optional, r.Host,
                [.. (r.Ports ?? []).Select(p => new EmailPortDto(p.Port, p.Security.ToString()))],
                [.. (r.Regions ?? []).Select(p => new EmailRegionDto(p.Region, p.Host))]))]))], microsoft.HasCertificate);
    }

    private static async Task<IResult> SaveEmail(EmailSettingsInput input, HttpRequest http, SettingsStore store, CurrentUserContext current, MicrosoftGraph microsoft, CancellationToken ct)
    {
        if (store.EmailIsManaged) throw Managed("Email");
        var old = await store.SavedEmailAsync(ct);
        http.RequireMatch(old.Version);
        if (Text(input.SessionToken) is { } session)
            input = string.IsNullOrEmpty(input.Secret) ? throw new DomainException("Enter the secret access key together with its session token.", "Secret") : input with { Secret = EmailSettings.WithSession(input.Secret, session) };
        var settings = new EmailSettings
        {
            Method = AssetWriter.ParseEnum<EmailMethod>(input.Method, "Method"),
            Provider = Text(input.Provider) is { } provider ? AssetWriter.ParseEnum<EmailProvider>(provider, "Provider") : null, Host = Text(input.Host), Port = input.Port ?? 587,
            Security = input.Security switch
            {
                null or "" or "StartTls" => SecureSocketOptions.StartTls, "SslOnConnect" => SecureSocketOptions.SslOnConnect, "None" => SecureSocketOptions.None,
                _ => throw new DomainException("Encryption must be StartTls, SslOnConnect or None.", "Security"),
            },
            UserName = Text(input.UserName), TenantId = Text(input.TenantId), ClientId = Text(input.ClientId),
            Secret = string.IsNullOrEmpty(input.Secret) ? null : input.Secret, From = Text(input.From), ReplyTo = input.ReplyTo is null ? old.Value?.ReplyTo : Text(input.ReplyTo), To = Text(input.To), Hour = input.Hour ?? 7, Days = input.Days ?? 14, Region = Text(input.Region), Domain = Text(input.Domain)?.ToLowerInvariant(), Stream = Text(input.Stream), ConfigurationSet = Text(input.ConfigurationSet), UseCertificate = input.UseCertificate,
        }.WithHost();
        settings = Kept(settings, old.Value);
        if (settings.UseCertificate && !microsoft.HasCertificate)
            throw new DomainException("This server has no Microsoft certificate. Its administrator sets Microsoft__CertificatePath, or you can use a client secret.", "UseCertificate");
        if (settings.Secret is null && old.Value is { Secret: not null } before)
        {
            // Older apps insist on a user name, so Postmark's saved token may be typed there with the password left blank.
            var kept = (settings with { Secret = before.Secret }).WithoutTokenAsUser();
            if (kept.SameAccount(before)) settings = kept;
            else if (settings.UsesServerIdentity || settings.UseCertificate) { } // these need none
            else if (settings.UserName is not null || settings.UsedProvider == EmailProvider.Postmark || settings.Method is EmailMethod.Api or EmailMethod.Microsoft365)
                throw new DomainException("Enter the password or secret again, because the server or account changed.", "Secret");
        }
        // Again, because the user name may only match now.
        await store.SaveAsync(current.OrganisationId, Kept(settings, old.Value).Checked(), old.Version, ct);
        return Results.NoContent();
    }

    /// <summary>Apps that do not know about providers leave some settings out. That must not change how email is sent.</summary>
    private static EmailSettings Kept(EmailSettings settings, EmailSettings? saved) =>
        settings.Provider is not null || saved is not { Provider: not null } || settings.Method != saved.Method || settings.UserName != saved.UserName
            || !string.Equals(settings.Host, saved.Host, StringComparison.OrdinalIgnoreCase) ? settings
        : (settings with
        {
            Provider = saved.Provider, Region = saved.Region, Domain = saved.Domain, Stream = saved.Stream, TenantId = settings.TenantId ?? saved.TenantId, ClientId = settings.ClientId ?? saved.ClientId,
            UseCertificate = saved.UseCertificate && settings.Secret is null,
        }).WithHost();

    private static async Task<IResult> TestEmail(EmailTestRequest request, SettingsStore store, IEmailSender sender, TestEmailLimit limit, ILogger<TestEmailLimit> log, CancellationToken ct)
    {
        if (!MailboxAddress.TryParse(request.To ?? "", out var to)) throw new DomainException("Enter an email address.", "To");
        limit.Take();
        try
        {
            var id = await sender.SendAsync(await store.EmailAsync(ct), new(to.Address, "Custodia test email", "Email from Custodia works. This message was sent from the server settings page."), ct);
            return Results.Ok(new EmailTestResult("Accepted", id));
        }
        catch (IntegrationException e)
        {
            log.LogWarning(e, "A test email was not accepted");
            var problem = ApiExceptionHandler.Problem(422, "integration_failed", e.Message);
            problem.Extensions["delivery"] = e.Failure == Failure.Unknown ? "Unknown" : "Rejected";
            return Results.Problem(problem);
        }
    }

    private static async Task<IResult> SaveStorage(StorageSettingsInput input, HttpRequest http, SettingsStore store, StorageSettings server, FileStorage storage,
        CurrentUserContext current, CancellationToken ct)
    {
        if (server.IsManaged) throw Managed("File storage");
        var old = await store.SavedStorageAsync(ct);
        http.RequireMatch(old.Version);
        var known = (old.Value?.Older ?? []).Concat(old.Value?.Current is { } was ? [was] : []).ToList();
        S3Settings? bucket = null;
        if (input.Kind == "S3")
        {
            bucket = new(Text(input.Bucket) ?? "", Text(input.Region), Text(input.Endpoint), Text(input.Prefix), Text(input.AccessKey), Text(input.SecretKey), input.PathStyle, input.AllowHttp);
            if (bucket is { AccessKey: not null, SecretKey: null })
                bucket = bucket with { SecretKey = known.FirstOrDefault(k => k.Location == bucket.Location && k.AccessKey == bucket.AccessKey)?.SecretKey
                    ?? throw new DomainException("Enter the secret key.", "SecretKey") };
            try { bucket.Checked(); }
            catch (StorageException e) { throw new DomainException(e.Message); }
        }
        else if (input.Kind != "Folder") throw new DomainException("Storage must be Folder or S3.", "Kind");
        // Tried first: saving storage that does not work would stop every upload.
        await FileStorage.TestAsync(storage.Open(bucket), ct);
        await store.SaveAsync(current.OrganisationId, new SavedStorage(bucket, [.. known.Where(k => k.Location != bucket?.Location)]), old.Version, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveSso(SsoSettingsInput input, HttpRequest http, SettingsStore store, OpenIdProvider provider, CustodiaDbContext db,
        CurrentUserContext current, CancellationToken ct)
    {
        var old = await store.SavedSsoAsync(ct);
        http.RequireMatch(old.Version);
        var defaults = new SsoSettings();
        var settings = new SsoSettings
        {
            Enabled = input.Enabled, Name = Text(input.Name) ?? "", Authority = Text(input.Authority)?.TrimEnd('/') ?? "", ClientId = Text(input.ClientId) ?? "",
            Secret = Text(input.Secret), Scopes = Text(input.Scopes) ?? defaults.Scopes, GroupsClaim = Text(input.GroupsClaim) ?? defaults.GroupsClaim,
            PublicUrl = Text(input.PublicUrl)?.TrimEnd('/') ?? "", SessionHours = input.SessionHours ?? defaults.SessionHours,
            Groups = [.. (input.Groups ?? []).Select(g => new SsoGroup(Text(g.Group) ?? "", Text(g.Name), g.RoleId, g.DepartmentId))],
        };
        if (settings.Secret is null && old.Value is { Secret: not null } before)
            settings = settings with { Secret = (before.Authority, before.ClientId) == (settings.Authority, settings.ClientId) ? before.Secret
                : throw new DomainException("Enter the client secret again, because the provider or client ID changed.", "Secret") };
        settings.Checked();
        // Turning it off must work even while the provider is down.
        if (settings.Enabled) await provider.DiscoverAsync(settings, ct, again: true);
        // Serializable, so a role cannot be deleted between this check and the save.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        // All groups, before and after, not only changed ones: another provider, claim or order also changes who gets each role.
        current.RequireWholeOrganisation();
        var given = settings.Groups.Concat(old.Value?.Groups ?? []).Select(g => g.RoleId).Distinct().ToList();
        current.RequireHeld((await db.Roles.AsNoTracking().Where(r => given.Contains(r.Id)).ToListAsync(ct)).SelectMany(r => r.Permissions));
        var (roles, departments) = (await db.Roles.Select(r => r.Id).ToListAsync(ct), await db.Departments.Select(d => d.Id).ToListAsync(ct));
        if (settings.Groups.Any(g => !roles.Contains(g.RoleId) || g.DepartmentId is { } d && !departments.Contains(d)))
            throw new DomainException("A group has a role or department that no longer exists.", "Groups");
        await store.SaveAsync(current.OrganisationId, settings, old.Version, ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveDirectory(DirectorySettingsInput input, HttpRequest http, SettingsStore store, MicrosoftGraph graph, CurrentUserContext current, CancellationToken ct)
    {
        current.RequireWholeOrganisation();
        var old = await store.SavedDirectoryAsync(ct);
        http.RequireMatch(old.Version);
        var settings = new DirectorySettings
        {
            TenantId = Text(input.TenantId) ?? "", ClientId = Text(input.ClientId) ?? "", Secret = Text(input.Secret), Daily = input.Daily,
            Groups = [.. (input.Groups ?? []).DistinctBy(g => g.Id).Select(g => new DirectoryGroup(g.Id ?? "", Text(g.Name) ?? ""))],
        };
        var typed = settings.Secret is not null;
        if (!typed && old.Value is { Secret: not null } before)
            settings = settings with { Secret = (before.TenantId, before.ClientId) == (settings.TenantId, settings.ClientId) ? before.Secret
                : throw new DomainException("Enter the client secret again, because the directory or application changed.", "Secret") };
        settings.Checked();
        if (typed) await graph.GroupsAsync(settings.App(), null, ct); // proves the details and the permission before they are saved
        await store.SaveAsync(current.OrganisationId, settings, old.Version, ct);
        return Results.NoContent();
    }

    private static DomainException Managed(string what) => new($"{what} is set in the server's own configuration. Change it there.");
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
