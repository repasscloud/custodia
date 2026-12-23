using Custodia.Domain.Common;

namespace Custodia.Api.Http;

public static class ETags
{
    public static string For(int version) => $"\"{version}\"";

    /// <summary>Updates must say which version they are based on, so nobody overwrites a change they have not seen.</summary>
    public static void RequireMatch(this HttpRequest request, MutableEntity record) => request.RequireMatch(record.Version);

    public static void RequireMatch(this HttpRequest request, int version)
    {
        var sent = request.Headers.IfMatch.ToString();
        if (sent.Length == 0)
            throw new ApiException(428, "version_required", "Send the If-Match header with the version you are changing.");
        if (sent != For(version)) throw ApiException.Conflict();
    }
}
