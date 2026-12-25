using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Importing;

public sealed partial class AssetImporter
{
    /// <summary>
    /// Brings in a standalone register. Assets keep their IDs, so moving twice adds nothing twice and photos can follow later. Places,
    /// people and fields that match what is here are used; the rest are added. The caller supplies the transaction and decides whether to keep it.
    /// </summary>
    public async Task<RegisterMoveResult> MoveAsync(RegisterMove from, AssetScope scope, bool canAddFields, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A move needs a transaction.");
        var assets = from.Assets ?? [];
        if (assets.Count > SpreadsheetReader.MaxRows) throw new DomainException($"A register can have at most {SpreadsheetReader.MaxRows} assets.");
        if (assets.Any(a => a?.Asset is null)) throw new DomainException("The register has an asset without details.");
        if (assets.DistinctBy(a => a.Id).Count() != assets.Count) throw new DomainException("Two assets have the same ID.");
        var added = new List<string>();
        var organisation = scope.OrganisationId;

        var locations = await MoveTreeAsync(from.Locations, "Location", n => new Location(organisation, n.Name, AssetWriter.ParseEnum<LocationKind>(n.Kind ?? "Other", "Kind")), added, ct);
        var departments = await MoveTreeAsync(from.Departments, "Department", n => new Department(organisation, n.Name), added, ct);
        var categories = await MoveTreeAsync(UsedCategories(from), "Category", n => new AssetCategory(organisation, n.Name), added, ct);
        var suppliers = await MoveTreeAsync(from.Suppliers, "Supplier", n => new Supplier(organisation, n.Name), added, ct);
        var statuses = await MoveStatusesAsync(from, organisation, added, ct);
        var people = await MovePeopleAsync(from.People ?? [], organisation, departments, added, ct);
        var (fields, required) = await MoveFieldsAsync(from, organisation, categories, canAddFields, added, ct);
        writer.ForgetCategories();

        var problems = new List<RegisterMoveProblem>();
        var ids = assets.Select(a => a.Id).ToHashSet();
        var here = (await db.Assets.Select(a => new { a.Id, a.OrganisationId, a.NormalisedTag, a.ArchivedAt }).ToListAsync(ct));
        var known = here.Where(a => ids.Contains(a.Id)).ToDictionary(a => a.Id);
        var tags = here.Where(a => a.OrganisationId == organisation).Select(a => a.NormalisedTag).ToHashSet();
        var definitions = await db.CustomFields.AsNoTracking().ToDictionaryAsync(f => f.Id, ct);
        var owners = await UniqueOwnersAsync(ct);
        int moved = 0, already = 0;

        // Parents are saved first, because the writer looks them up.
        foreach (var level in Levels(assets, a => a.Id, a => a.Asset.ParentId))
        foreach (var chunk in level.Chunk(ChunkSize))
        {
            var finished = new HashSet<Guid>();
            foreach (var item in chunk)
            {
                var a = item.Asset;
                if (known.TryGetValue(item.Id, out var existing))
                {
                    if (existing.OrganisationId == organisation && (existing.ArchivedAt is null || item.IsArchived)) already++;
                    else problems.Add(new(item.Id, a.Tag, "It was moved here before and is archived now. Bring it back from the archive instead."));
                    continue;
                }
                try
                {
                    var tag = Guard.Normalise(Guard.Required(a.Tag, "Asset tag", 64));
                    if (tags.Contains(tag)) throw new DomainException("Another asset already has this tag.");
                    var input = a with
                    {
                        CategoryId = Mapped(categories, a.CategoryId, "category")!.Value, StatusId = Mapped(statuses, a.StatusId, "status")!.Value,
                        LocationId = Mapped(locations, a.LocationId, "location"), DepartmentId = Mapped(departments, a.DepartmentId, "department"),
                        CustodianId = Mapped(people, a.CustodianId, "person"), SupplierId = Mapped(suppliers, a.SupplierId, "supplier"),
                        Fields = (a.Fields ?? new Dictionary<Guid, string?>()).ToDictionary(f => Mapped(fields, f.Key, "custom field")!.Value, f => f.Value),
                        StatusReason = null,
                    };
                    CheckUnique(input, item.Id, definitions, owners);
                    var asset = await writer.CreateAsync(input, scope, ct, item.Id);
                    if (item.IsArchived) asset.Archive(writer.Now);
                    finished.Add(item.Id);
                    tags.Add(tag);
                    foreach (var (field, text) in input.Fields)
                        if (UniqueKey(definitions, field, text) is { } unique) owners[(field, unique)] = item.Id;
                    moved++;
                }
                catch (Exception e) when (e is RowError or DomainException)
                {
                    problems.Add(new(item.Id, a.Tag, e.Message));
                    DiscardRow(null, finished);
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        // Only now, because older assets may lack a value that became required later.
        foreach (var field in await db.CustomFields.Where(f => required.Contains(f.Id)).ToListAsync(ct)) field.IsRequired = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return new(null, moved, already, problems, added);
    }

    private static Guid? Mapped(Dictionary<Guid, Guid> map, Guid? id, string label) =>
        id is not { } from ? null : map.TryGetValue(from, out var to) ? to : throw new DomainException($"Its {label} is missing from the register.");

    /// <summary>The standalone app allows longer names for statuses and fields than the 100 characters here. A shortened name gets a number if it is taken.</summary>
    private static string FreeName(string name, Func<string, bool> taken, string end = "")
    {
        string Cut(string tail)
        {
            var text = name.Trim();
            var keep = Math.Min(text.Length, 100 - tail.Length);
            if (keep < text.Length && char.IsHighSurrogate(text[keep - 1])) keep--; // never half an emoji
            return text[..keep].TrimEnd() + tail;
        }
        var free = Cut(end is "" ? "" : $" ({end})");
        for (var n = 2; taken(Guard.Normalise(free)); n++) free = Cut($" ({$"{end} {n}".Trim()})");
        return free;
    }

    /// <summary>Parents before children. A parent that is not in the list is left for the writer to refuse.</summary>
    private static List<List<T>> Levels<T>(IReadOnlyList<T> items, Func<T, Guid> id, Func<T, Guid?> parent)
    {
        var waiting = items.ToList();
        var levels = new List<List<T>>();
        while (waiting.Count > 0)
        {
            var later = waiting.Select(id).ToHashSet();
            var now = waiting.Where(i => parent(i) is not { } p || !later.Contains(p)).ToList();
            if (now.Count == 0) throw new DomainException("The register has records inside each other in a loop.");
            levels.Add(now);
            var done = now.Select(id).ToHashSet();
            waiting.RemoveAll(i => done.Contains(id(i)));
        }
        return levels;
    }

    /// <summary>A new standalone register starts with categories that may never have been used. Those stay behind.</summary>
    private static List<MovedNode> UsedCategories(RegisterMove from)
    {
        var all = (from.Categories ?? []).DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var used = new HashSet<Guid>();
        foreach (var start in (from.Assets ?? []).Select(a => (Guid?)a.Asset.CategoryId).Concat((from.Fields ?? []).Select(f => f.CategoryId)))
            for (var id = start; id is { } c && all.TryGetValue(c, out var node) && used.Add(c); id = node.ParentId) { }
        return all.Values.Where(c => used.Contains(c.Id)).ToList();
    }

    /// <summary>Matches by ID, from an earlier move, or else by name inside the same parent.</summary>
    private async Task<Dictionary<Guid, Guid>> MoveTreeAsync<T>(IReadOnlyList<MovedNode>? nodes, string label, Func<MovedNode, T> make, List<string> added, CancellationToken ct) where T : NamedNode
    {
        var map = new Dictionary<Guid, Guid>();
        var paths = new Dictionary<Guid, string>();
        var here = await db.Set<T>().AsNoTracking().Select(n => new { n.Id, n.ParentId, n.Name, n.IsActive }).ToListAsync(ct);
        var ids = here.Select(n => n.Id).ToHashSet();
        // One in use comes before one that is not.
        var byName = here.OrderBy(n => n.IsActive).GroupBy(n => (n.ParentId, Guard.Normalise(n.Name))).ToDictionary(g => g.Key, g => g.Last().Id);
        foreach (var node in Levels(nodes ?? [], n => n.Id, n => n.ParentId).SelectMany(l => l))
        {
            var parent = Mapped(map, node.ParentId, "parent");
            var key = (parent, Guard.Normalise(Guard.Required(node.Name, "Name", 200)));
            paths[node.Id] = node.ParentId is { } p ? $"{paths[p]} > {node.Name}" : node.Name;
            if (ids.Contains(node.Id)) map[node.Id] = node.Id;
            else if (byName.TryGetValue(key, out var match)) map[node.Id] = match;
            else
            {
                var made = make(node);
                made.KeepId(node.Id);
                (made.ParentId, made.IsActive) = (parent, node.IsActive);
                db.Add(made);
                map[node.Id] = byName[key] = node.Id;
                added.Add($"{label}: {paths[node.Id]}");
            }
        }
        await db.SaveChangesAsync(ct);
        return map;
    }

    private async Task<Dictionary<Guid, Guid>> MoveStatusesAsync(RegisterMove from, Guid organisation, List<string> added, CancellationToken ct)
    {
        var used = (from.Assets ?? []).Select(a => a.Asset.StatusId).ToHashSet();
        var here = await db.AssetStatuses.AsNoTracking().ToListAsync(ct);
        var map = new Dictionary<Guid, Guid>();
        foreach (var status in (from.Statuses ?? []).Where(s => used.Contains(s.Id)))
        {
            if ((here.Find(s => s.Id == status.Id) ?? here.Find(s => s.NormalisedName == Guard.Normalise(status.Name ?? ""))) is { } match) { map[status.Id] = match.Id; continue; }
            var name = FreeName(Guard.Required(status.Name, "Status name", 200), n => here.Exists(s => s.NormalisedName == n));
            var made = new AssetStatus(organisation, name, AssetWriter.ParseEnum<StatusKind>(status.Kind, "Kind"), 100) { IsActive = status.IsActive };
            made.KeepId(status.Id);
            db.Add(made);
            here.Add(made);
            map[status.Id] = made.Id;
            added.Add($"Status: {made.Name}");
        }
        await db.SaveChangesAsync(ct);
        return map;
    }

    /// <summary>Matches by number, then email, then name. A name alone counts only when it can mean just one person, so two people never become one.</summary>
    private async Task<Dictionary<Guid, Guid>> MovePeopleAsync(IReadOnlyList<MovedPerson> people, Guid organisation, Dictionary<Guid, Guid> departments, List<string> added, CancellationToken ct)
    {
        static string? Key(string? text) => string.IsNullOrWhiteSpace(text) ? null : Guard.Normalise(text);
        var here = await db.People.AsNoTracking().ToListAsync(ct);
        var ids = here.Select(p => p.Id).ToHashSet();
        var byNumber = here.Where(p => Key(p.ExternalId) is not null).ToLookup(p => Key(p.ExternalId)!);
        var byEmail = here.Where(p => Key(p.Email) is not null).ToLookup(p => Key(p.Email)!);
        var byName = here.ToLookup(p => Guard.Normalise(p.Name));
        var sameName = people.GroupBy(p => Key(p.Name)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var map = new Dictionary<Guid, Guid>();
        foreach (var person in people)
        {
            var (number, email, name) = (Key(person.ExternalId), Key(person.Email), Key(person.Name));
            bool Differs(Person p) => (number is not null && Key(p.ExternalId) is { } n && n != number) || (email is not null && Key(p.Email) is { } e && e != email);
            Person? Only(IEnumerable<Person>? found) => found?.Where(p => !Differs(p)).Take(2).ToList() is [var one] ? one : null;
            var match = (number is null ? null : Only(byNumber[number])) ?? (email is null ? null : Only(byEmail[email]))
                ?? (name is null || sameName.Contains(name) || byName[name].Count() != 1 ? null : Only(byName[name]));
            if (ids.Contains(person.Id)) map[person.Id] = person.Id;
            else if (match is not null) map[person.Id] = match.Id;
            else
            {
                var made = new Person(organisation, person.Name) { IsActive = person.IsActive };
                made.KeepId(person.Id);
                made.Update(person.Name, person.Email, person.ExternalId, Mapped(departments, person.DepartmentId, "department"));
                db.Add(made);
                map[person.Id] = made.Id;
                added.Add($"Person: {made.Name}");
            }
        }
        await db.SaveChangesAsync(ct);
        return map;
    }

    /// <summary>A field here is used only if it accepts every value the register's own field could hold. Otherwise the register's field is added beside it.</summary>
    /// <returns>The fields, and those to make required once the values are saved.</returns>
    private async Task<(Dictionary<Guid, Guid> Map, List<Guid> Required)> MoveFieldsAsync(RegisterMove from, Guid organisation, Dictionary<Guid, Guid> categories, bool canAdd, List<string> added, CancellationToken ct)
    {
        var used = (from.Assets ?? []).SelectMany(a => a.Asset.Fields?.Keys ?? []).ToHashSet();
        var here = await db.CustomFields.AsNoTracking().ToListAsync(ct);
        var parents = await db.AssetCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.ParentId, ct);
        var (map, required) = (new Dictionary<Guid, Guid>(), new List<Guid>());
        var moving = (from.Fields ?? []).DistinctBy(f => f.Id).Where(f => f.IsActive || used.Contains(f.Id)).ToList();
        // An asset can have two fields with the same name, one of them from a category above. Each needs its own field here, or a value would be lost.
        var taken = here.Select(f => f.Id).Intersect(moving.Select(f => f.Id)).ToHashSet();
        foreach (var field in moving)
        {
            var category = Mapped(categories, field.CategoryId, "category");
            var type = AssetWriter.ParseEnum<CustomFieldType>(field.Type, "Type");
            if (type is CustomFieldType.Reference) type = CustomFieldType.Text; // here it must be a record ID, but standalone accepts any text
            var name = Guard.Normalise(Guard.Required(field.Name, "Field name", 200));
            bool Covers(CustomFieldDefinition f) => !taken.Contains(f.Id) && f.IsActive && f.Type == type && Guard.Normalise(f.Name) == name && (field.IsUnique || !f.IsUnique)
                && (f.CategoryId is not { } limit || (category is { } c && TreeQueries.SelfAndAncestors(parents, c).Contains(limit)))
                && (field.Options ?? []).All(o => f.Options.Contains(o, StringComparer.OrdinalIgnoreCase));
            if ((here.Find(f => f.Id == field.Id) ?? here.Find(f => f.CategoryId == category && Covers(f)) ?? here.Find(Covers)) is { } match) { taken.Add(map[field.Id] = match.Id); continue; }

            if (!canAdd) throw new DomainException($"The custom field '{field.Name}' is not here, and your role cannot add it. Ask someone who can change custom fields.", "Fields");
            bool Taken(string text) => here.Exists(f => Guard.Normalise(f.Name) == text);
            var made = new CustomFieldDefinition(organisation, category, FreeName(field.Name, Taken, Taken(name) ? "moved" : ""), type,
                field.Options?.DistinctBy(o => o?.Trim(), StringComparer.OrdinalIgnoreCase)) // standalone allows "Red" beside "red"
            {
                IsUnique = field.IsUnique, IsSearchable = field.IsSearchable, IsFilterable = field.IsFilterable, IsActive = field.IsActive, SortOrder = field.SortOrder,
            };
            made.KeepId(field.Id);
            db.Add(made);
            here.Add(made);
            taken.Add(map[field.Id] = made.Id);
            if (field.IsRequired) required.Add(made.Id);
            added.Add($"Custom field: {made.Name}");
        }
        await db.SaveChangesAsync(ct);
        return (map, required);
    }
}
