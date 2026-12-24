namespace Custodia.Domain.Common;

/// <summary>A service the customer set up, such as a mail server, refused or could not be reached. The message is safe to show.</summary>
public sealed class IntegrationException(string message, Exception? inner = null, Failure failure = Failure.Refused, TimeSpan? retryAfter = null) : Exception(message, inner)
{
    public Failure Failure { get; } = failure;
    /// <summary>How long the service asked to be left alone.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>What is known about a request that failed.</summary>
public enum Failure
{
    /// <summary>It was not done, and trying again will not help until something is corrected.</summary>
    Refused,
    /// <summary>It was not done, so it is safe to try again later.</summary>
    Temporary,
    /// <summary>It may have been done. Trying again could do it twice.</summary>
    Unknown,
}
