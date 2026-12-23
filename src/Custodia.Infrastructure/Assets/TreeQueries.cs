using Custodia.Domain.Common;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Assets;

/// <summary>
/// Trees are walked in memory. They hold at most a few thousand rows, and recursive SQL differs per database.
/// </summary>
public static class TreeQueries
{
    public static async Task<Dictionary<Guid, Guid?>> ParentsAsync<T>(this CustodiaDbContext db, CancellationToken ct) where T : NamedNode =>
        await db.Set<T>().AsNoTracking().Select(n => new { n.Id, n.ParentId }).ToDictionaryAsync(n => n.Id, n => n.ParentId, ct);

    public static async Task<List<Guid>> SelfAndDescendantsAsync<T>(this CustodiaDbContext db, Guid root, CancellationToken ct)
        where T : NamedNode => SelfAndDescendants(await db.ParentsAsync<T>(ct), root);

    public static List<Guid> SelfAndDescendants(Dictionary<Guid, Guid?> parents, Guid root)
    {
        var children = parents.Where(p => p.Value is not null).ToLookup(p => p.Value!.Value, p => p.Key);
        var found = new List<Guid> { root };
        var seen = new HashSet<Guid> { root };
        for (var i = 0; i < found.Count; i++) found.AddRange(children[found[i]].Where(seen.Add));
        return found;
    }

    public static IEnumerable<Guid> SelfAndAncestors(Dictionary<Guid, Guid?> parents, Guid start)
    {
        var seen = new HashSet<Guid>();
        for (Guid? id = start; id is { } current && seen.Add(current); id = parents.GetValueOrDefault(current)) yield return current;
    }

    public static async Task CheckParentAsync<T>(this CustodiaDbContext db, Guid id, Guid? parentId, CancellationToken ct) where T : NamedNode
    {
        if (parentId is null) return;
        var parents = await db.ParentsAsync<T>(ct);
        if (!parents.ContainsKey(parentId.Value)) throw new DomainException("The parent does not exist.", "ParentId");
        if (Hierarchy.WouldCreateCycle(id, parentId, p => parents.GetValueOrDefault(p)))
            throw new DomainException("A record cannot be placed inside itself.", "ParentId");
    }
}
