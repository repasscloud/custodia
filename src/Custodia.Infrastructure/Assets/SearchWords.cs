namespace Custodia.Infrastructure.Assets;

public static class SearchWords
{
    /// <summary>Each word must match somewhere, so "dell adelaide" narrows rather than widens. Upper case, because queries compare with ToUpper on every database.</summary>
    public static IEnumerable<string> Of(string? search) =>
        (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8).Select(w => w.ToUpperInvariant());
}
