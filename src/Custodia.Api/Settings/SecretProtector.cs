using System.Security.Cryptography;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Settings;
using Microsoft.AspNetCore.DataProtection;

namespace Custodia.Api.Settings;

/// <summary>Uses ASP.NET Core data protection with its keys in a folder the customer keeps and backs up (Secrets__KeyPath).</summary>
public sealed class SecretProtector : ISecretProtector
{
    private readonly IDataProtector? _protector;

    public SecretProtector(IConfiguration configuration, ILogger<SecretProtector> log)
    {
        if (configuration["Secrets:KeyPath"] is not { Length: > 0 } path) return;
        try
        {
            var protector = DataProtectionProvider.Create(Directory.CreateDirectory(path), b => b.SetApplicationName("Custodia")).CreateProtector("ServerSettings.v1");
            protector.Protect("test"); // makes the first key now, which proves that the folder can be written to
            _protector = protector;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            log.LogError(e, "The encryption key folder cannot be used, so passwords cannot be saved in the app");
        }
    }

    public bool IsAvailable => _protector is not null;

    public string Protect(string secret) => (_protector
        ?? throw new DomainException("This server cannot keep passwords yet. Give it a folder for its encryption key (Secrets__KeyPath), then restart it.")).Protect(secret);

    public string? Unprotect(string encrypted)
    {
        try { return _protector?.Unprotect(encrypted); }
        catch (CryptographicException) { return null; }
    }
}
