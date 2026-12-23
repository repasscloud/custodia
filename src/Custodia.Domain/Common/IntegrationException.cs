namespace Custodia.Domain.Common;

/// <summary>A service the customer set up, such as a mail server, refused or could not be reached. The message is safe to show.</summary>
public sealed class IntegrationException(string message, Exception? inner = null) : Exception(message, inner);
