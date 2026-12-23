using Custodia.Domain.Common;

namespace Custodia.Domain.Access;

/// <summary>
/// One trip to the sign-in provider and back. It lasts minutes and is used once. Secrets are kept as hashes, except
/// <see cref="CodeVerifier"/>, which the provider must be shown and which is useless without the provider's code.
/// </summary>
public sealed class SignInAttempt : Entity
{
    private SignInAttempt() { }

    public SignInAttempt(string stateHash, string nonce, string codeVerifier, string challenge, string returnTo, DateTimeOffset expiresAt) =>
        (StateHash, Nonce, CodeVerifier, Challenge, ReturnTo, ExpiresAt) = (stateHash, nonce, codeVerifier, challenge, returnTo, expiresAt);

    public string StateHash { get; private set; } = "";
    public string Nonce { get; private set; } = "";
    public string CodeVerifier { get; private set; } = "";
    /// <summary>Hash of a secret that only the app or page that started this knows.</summary>
    public string Challenge { get; private set; } = "";
    public string ReturnTo { get; private set; } = "";
    public DateTimeOffset ExpiresAt { get; private set; }
    public bool IsClaimed { get; private set; }
    public string? CodeHash { get; private set; }
    public Guid? UserId { get; private set; }
    public string? Error { get; private set; }
}
