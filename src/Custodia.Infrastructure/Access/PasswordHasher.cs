using System.Security.Cryptography;
using Custodia.Domain.Common;

namespace Custodia.Infrastructure.Access;

/// <summary>PBKDF2-SHA512. The iteration count is stored with each hash so it can be raised later.</summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000, SaltBytes = 16, HashBytes = 32;
    public const int MinimumLength = 12, MaximumLength = 256;

    /// <summary>Verified when a user name is unknown, so timing does not reveal which names exist.</summary>
    public static readonly string Decoy = HashUnchecked(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

    public static string Hash(string? password)
    {
        if (password is null || password.Length < MinimumLength)
            throw new DomainException($"Password must be at least {MinimumLength} characters.", "Password");
        if (password.Length > MaximumLength)
            throw new DomainException($"Password must be {MaximumLength} characters or fewer.", "Password");
        return HashUnchecked(password);
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts is not ["pbkdf2-sha512", var count, var salt, var hash] || password.Length > MaximumLength) return false;
        var expected = Convert.FromBase64String(hash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), int.Parse(count),
            HashAlgorithmName.SHA512, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static string HashUnchecked(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA512, HashBytes);
        return $"pbkdf2-sha512${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
}

public static class SessionToken
{
    public static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>A plain hash is enough: the token is 256 random bits, so it cannot be guessed offline.</summary>
    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
}
