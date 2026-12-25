using System.Globalization;
using System.Text.RegularExpressions;
using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Importing;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Importing;

/// <summary>
/// Turns spreadsheet rows into assets. Preview and commit run exactly the same code: preview rolls its
/// transaction back, so it cannot promise something the commit would do differently.
/// </summary>
public sealed partial class AssetImporter(CustodiaDbContext db, AssetWriter writer)
{
    private const int ChunkSize = 500, MaxReportedErrors = 1000;

    private static readonly (string Target, string Label, string[] Aliases)[] Standard =
    [
        ("tag", "Asset tag", ["assettag", "tag", "assetno", "assetnumber", "assetid", "barcode"]),
        ("name", "Name", ["name", "assetname", "item", "title"]),
        ("category", "Category", ["category", "type", "assettype", "subcategory"]),
        ("status", "Status", ["status", "state"]),
        ("condition", "Condition", ["condition"]),
        ("manufacturer", "Manufacturer", ["manufacturer", "make", "brand"]),
        ("model", "Model", ["model", "modelnumber", "modelname"]),
        ("serialNumber", "Serial number", ["serialnumber", "serial", "serialno", "sn"]),
        ("description", "Description", ["description", "details"]),
        ("notes", "Notes", ["notes", "comments", "comment"]),
        ("location", "Location", ["location", "site", "room", "building"]),
        ("department", "Department", ["department", "dept"]),
        ("custodian", "Custodian", ["custodian", "assignedto", "assignedperson", "employee", "user", "owner"]),
        ("parent", "Parent asset tag", ["parent", "parenttag", "parentasset"]),
        ("purchaseDate", "Purchase date", ["purchasedate", "purchased", "acquired", "acquisitiondate"]),
        ("purchasePrice", "Purchase price", ["purchaseprice", "price", "cost", "value"]),
        ("currency", "Currency", ["currency"]),
        ("supplier", "Supplier", ["supplier", "vendor"]),
        ("warrantyExpiry", "Warranty expiry", ["warrantyexpiry", "warranty", "warrantyexpires", "warrantyend"]),
    ];

    public static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy"];

    private enum Mode { Create, Update, Upsert }
    private sealed record Existing(Guid Id, bool Visible);
    private sealed class RowError(string? column, string message) : Exception(message) { public string? Column { get; } = column; }

    public async Task<(IReadOnlyList<ImportTarget> Targets, IReadOnlyDictionary<string, string> Suggested)> SuggestAsync(Sheet sheet, CancellationToken ct)
    {
        var fields = await db.CustomFields.AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.SortOrder).ThenBy(f => f.Name).ToListAsync(ct);
        var targets = Standard.Select(s => new ImportTarget(s.Target, s.Label, s.Target == "tag"))
            .Concat(fields.Select(f => new ImportTarget($"field:{f.Id}", f.Name, false))).ToList();
        var suggested = new Dictionary<string, string>();
        foreach (var column in sheet.Columns)
        {
            var key = Simplify(column);
            // An exact custom field name wins over a loose alias, e.g. a custom field called "Type".
            var target = fields.Find(f => Simplify(f.Name) == key) is { } field ? $"field:{field.Id}"
                : Standard.FirstOrDefault(s => s.Aliases.Contains(key)).Target;
            if (target is not null && !suggested.ContainsValue(target)) suggested[column] = target;
        }
        return (targets, suggested);
    }

    private static string Simplify(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>The caller supplies the transaction and decides whether to keep it.</summary>
    public async Task<ImportResult> RunAsync(ImportJob job, Sheet sheet, ImportOptions options, AssetScope scope, bool canCreateMissing, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Import needs a transaction.");
        if (options.CreateMissing && !canCreateMissing) throw new DomainException("You do not have permission to create missing records.", "CreateMissing");
        if (!DateFormats.Contains(options.DateFormat)) throw new DomainException($"Date format must be one of: {string.Join(", ", DateFormats)}.", "DateFormat");
        var mode = AssetWriter.ParseEnum<Mode>(options.Mode, "Mode");
        var columns = await MapColumns(sheet, options, ct);
        var lookups = await Lookups.LoadAsync(db, scope.OrganisationId, options.CreateMissing, writer.ForgetCategories, ct);
        var fields = await db.CustomFields.AsNoTracking().Where(f => f.IsActive).ToDictionaryAsync(f => f.Id, ct);

        var defaultStatus = options.DefaultStatusId ?? await db.AssetStatuses.Where(s => s.Kind == StatusKind.Available && s.IsActive)
            .OrderBy(s => s.SortOrder).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var visible = (await scope.Apply(db.Assets).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var register = (await db.Assets.Where(a => a.OrganisationId == scope.OrganisationId).Select(a => new { a.NormalisedTag, a.Id }).ToListAsync(ct))
            .ToDictionary(a => a.NormalisedTag, a => new Existing(a.Id, visible.Contains(a.Id)));

        var errors = new List<ImportRowError>();
        var sample = new List<ImportPreviewRow>();
        var firstRowForTag = new Dictionary<string, int>();
        // Unique custom values are checked here so the user sees which row is wrong instead of a database error.
        var uniqueOwners = await UniqueOwnersAsync(ct);
        int created = 0, updated = 0, unchanged = 0, invalid = 0;

        foreach (var chunk in sheet.Rows.Chunk(ChunkSize))
        {
            var ids = chunk.Select(r => register.GetValueOrDefault(Guard.Normalise(Cell(r, columns, "tag") ?? ""))?.Id).OfType<Guid>().ToList();
            var assets = await db.Assets.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            var values = (await db.CustomFieldValues.Where(v => ids.Contains(v.AssetId)).ToListAsync(ct)).ToLookup(v => v.AssetId);

            var finished = new HashSet<Guid>();

            foreach (var row in chunk)
            {
                var tag = Cell(row, columns, "tag");
                Guid? updating = null;
                try
                {
                    if (tag is null) throw new RowError("tag", "Asset tag is required.");
                    var key = Guard.Normalise(tag);
                    if (!firstRowForTag.TryAdd(key, row.Number)) throw new RowError("tag", $"This tag is also on row {firstRowForTag[key]}.");
                    var match = register.GetValueOrDefault(key);
                    if (match is { Visible: false }) throw new RowError("tag", "This tag belongs to an asset you cannot edit.");
                    if (match is null && mode == Mode.Update) throw new RowError("tag", "No asset has this tag.");
                    if (match is not null && mode == Mode.Create) throw new RowError("tag", "An asset already has this tag.");

                    var asset = match is null ? null : assets[match.Id];
                    var input = Build(row, columns, asset, options, lookups, register, fields, defaultStatus);
                    CheckUnique(input, asset?.Id, fields, uniqueOwners);
                    if (asset is null)
                    {
                        asset = await writer.CreateAsync(input, scope, ct);
                        created++;
                        if (sample.Count < 20) sample.Add(new(row.Number, tag, asset.Name, "Create"));
                    }
                    else
                    {
                        updating = asset.Id;
                        await writer.UpdateAsync(asset, input, scope, ct, values[asset.Id].ToList());
                        var changed = HasChanges(asset);
                        if (changed) updated++; else unchanged++;
                        if (sample.Count < 20) sample.Add(new(row.Number, tag, asset.Name, changed ? "Update" : "No change"));
                    }
                    finished.Add(asset.Id);
                    foreach (var (field, text) in input.Fields ?? new Dictionary<Guid, string?>())
                        if (UniqueKey(fields, field, text) is { } unique) uniqueOwners[(field, unique)] = asset.Id;
                }
                catch (Exception e) when (e is RowError or DomainException)
                {
                    invalid++;
                    DiscardRow(updating, finished);
                    if (errors.Count < MaxReportedErrors)
                        errors.Add(new(row.Number, tag, e is RowError r ? r.Column : (e as DomainException)?.Field, e.Message));
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return new(job.Id, job.Status.ToString(), created, updated, unchanged, invalid, errors, sample, lookups.Created);
    }

    /// <summary>A row can fail halfway through being applied. Nothing from it may be saved, and no other row may be touched.</summary>
    private void DiscardRow(Guid? updating, HashSet<Guid> finished)
    {
        var failed = db.ChangeTracker.Entries<Asset>()
            .Where(a => a.Entity.Id == updating || (a.State == EntityState.Added && !finished.Contains(a.Entity.Id))).ToList();
        foreach (var asset in failed)
        {
            foreach (var child in db.ChangeTracker.Entries().Where(c =>
                         (c.Entity is CustomFieldValue v && v.AssetId == asset.Entity.Id) ||
                         (c.Entity is AssetStatusChange h && h.AssetId == asset.Entity.Id)).ToList())
                child.State = EntityState.Detached;
            asset.State = EntityState.Detached;
        }
    }

    private bool HasChanges(Asset asset)
    {
        var entry = db.Entry(asset);
        entry.DetectChanges();
        return entry.State == EntityState.Modified ||
            db.ChangeTracker.Entries<CustomFieldValue>().Any(v => v.Entity.AssetId == asset.Id && v.State != EntityState.Unchanged);
    }

    private async Task<Dictionary<string, int>> MapColumns(Sheet sheet, ImportOptions options, CancellationToken ct)
    {
        var allowed = (await SuggestAsync(sheet, ct)).Targets.Select(t => t.Target).ToHashSet();
        var map = new Dictionary<string, int>();
        foreach (var (column, target) in options.Mapping ?? new Dictionary<string, string>())
        {
            var index = Array.FindIndex(sheet.Columns, c => string.Equals(c, column, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new DomainException($"The file has no column named '{column}'.", "Mapping");
            if (!allowed.Contains(target)) throw new DomainException($"'{target}' is not an asset field.", "Mapping");
            if (!map.TryAdd(target, index)) throw new DomainException($"Two columns are mapped to '{target}'.", "Mapping");
        }
        return map.ContainsKey("tag") ? map : throw new DomainException("Map a column to the asset tag.", "Mapping");
    }

    private static string? Cell(SheetRow row, Dictionary<string, int> columns, string target) =>
        columns.TryGetValue(target, out var index) && row.Cells[index] is { Length: > 0 } text ? text : null;

    /// <summary>A blank cell leaves the existing value alone, so a partial spreadsheet cannot wipe data.</summary>
    private static AssetInput Build(SheetRow row, Dictionary<string, int> columns, Asset? a, ImportOptions options, Lookups lookups,
        Dictionary<string, Existing> register, Dictionary<Guid, CustomFieldDefinition> definitions, Guid? defaultStatus)
    {
        string? Text(string target) => Cell(row, columns, target);
        Guid? Find(string target, Func<string, Guid> find, Guid? current)
        {
            if (Text(target) is not { } text) return current;
            try { return find(text); }
            catch (DomainException e) { throw new RowError(target, e.Message); }
        }
        DateOnly? Date(string target, DateOnly? current)
        {
            if (Text(target) is not { } text) return current;
            return DateOnly.TryParseExact(text, [options.DateFormat, "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date : throw new RowError(target, $"'{text}' is not a date in the form {options.DateFormat}.");
        }

        Guid? parent = a?.ParentId;
        if (Text("parent") is { } parentTag)
            parent = register.GetValueOrDefault(Guard.Normalise(parentTag)) is { Visible: true } p ? p.Id
                : throw new RowError("parent", $"No existing asset has the tag '{parentTag}'. Import parent assets first.");

        var price = a?.PurchasePrice;
        if (Text("purchasePrice") is { } money)
            price = MoneyPattern().IsMatch(money)
                ? decimal.Parse(money.Replace("$", "").Replace(",", ""), CultureInfo.InvariantCulture)
                : throw new RowError("purchasePrice", $"'{money}' is not an amount such as 1234.50.");

        var fields = columns.Where(c => c.Key.StartsWith("field:", StringComparison.Ordinal))
            .Select(c => (Id: Guid.Parse(c.Key.AsSpan(6)), Text: Text(c.Key))).Where(f => f.Text is not null)
            .ToDictionary(f => f.Id, f => definitions.GetValueOrDefault(f.Id)?.Type == CustomFieldType.Date
                ? Date($"field:{f.Id}", null)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : f.Text);

        return new AssetInput(
            Text("tag")!, Text("name") ?? a?.Name ?? throw new RowError("name", "Name is required for a new asset."),
            Find("category", lookups.Category, a?.CategoryId ?? options.DefaultCategoryId) ?? throw new RowError("category", "Category is required for a new asset."),
            Find("status", lookups.Status, a?.StatusId ?? defaultStatus) ?? throw new RowError("status", "Status is required."),
            Text("condition") ?? a?.Condition.ToString(), Text("manufacturer") ?? a?.Manufacturer, Text("model") ?? a?.Model,
            Text("serialNumber") ?? a?.SerialNumber, Text("description") ?? a?.Description, Text("notes") ?? a?.Notes,
            Find("location", lookups.Location, a?.LocationId), Find("department", lookups.Department, a?.DepartmentId),
            Find("custodian", lookups.Person, a?.CustodianId), parent, Date("purchaseDate", a?.PurchaseDate), price,
            Text("currency") ?? a?.Currency, Find("supplier", lookups.Supplier, a?.SupplierId), Date("warrantyExpiry", a?.WarrantyExpiry),
            // No custom columns on an update means "leave them alone"; a new asset is still checked for required fields.
            fields.Count == 0 ? null : fields, "Spreadsheet import");
    }

    /// <summary>Only finds the key. Whether the value is allowed is for the writer to say.</summary>
    private static string? UniqueKey(Dictionary<Guid, CustomFieldDefinition> fields, Guid id, string? text) =>
        text is not null && fields.GetValueOrDefault(id) is { IsUnique: true } field ? Guard.Normalise(field.Parse(text, kept: true).Display) : null;

    private async Task<Dictionary<(Guid, string), Guid>> UniqueOwnersAsync(CancellationToken ct) =>
        (await (from v in db.CustomFieldValues where v.UniqueKey != null select new { v.FieldId, v.UniqueKey, v.AssetId }).ToListAsync(ct))
            .ToDictionary(v => (v.FieldId, v.UniqueKey!), v => v.AssetId);

    private static void CheckUnique(AssetInput input, Guid? assetId, Dictionary<Guid, CustomFieldDefinition> fields,
        Dictionary<(Guid, string), Guid> owners)
    {
        foreach (var (id, text) in input.Fields ?? new Dictionary<Guid, string?>())
            if (UniqueKey(fields, id, text) is { } key && owners.TryGetValue((id, key), out var owner) && owner != assetId)
                throw new RowError($"field:{id}", $"{fields[id].Name} '{text}' is already used by another asset.");
    }

    [GeneratedRegex(@"^\$?(\d{1,15}|\d{1,3}(,\d{3}){1,4})(\.\d{1,4})?$")]
    private static partial Regex MoneyPattern();

    /// <summary>Finds records by the names people type, optionally creating the ones that are missing.</summary>
    private sealed class Lookups
    {
        private readonly CustodiaDbContext _db;
        private readonly Guid _organisation;
        private readonly bool _create;
        private readonly Action _onCreated;
        private readonly Dictionary<Type, Dictionary<string, List<Guid>>> _byName = [];
        private readonly Dictionary<string, List<Guid>> _people = [];
        public List<string> Created { get; } = [];

        private Lookups(CustodiaDbContext db, Guid organisation, bool create, Action onCreated) =>
            (_db, _organisation, _create, _onCreated) = (db, organisation, create, onCreated);

        public static async Task<Lookups> LoadAsync(CustodiaDbContext db, Guid organisation, bool create, Action onCreated, CancellationToken ct)
        {
            var lookups = new Lookups(db, organisation, create, onCreated);
            await lookups.LoadTree<AssetCategory>(ct);
            await lookups.LoadTree<Location>(ct);
            await lookups.LoadTree<Department>(ct);
            await lookups.LoadTree<Supplier>(ct);
            lookups._byName[typeof(AssetStatus)] = (await db.AssetStatuses.Where(s => s.IsActive).Select(s => new { s.NormalisedName, s.Id }).ToListAsync(ct))
                .ToDictionary(s => s.NormalisedName, s => new List<Guid> { s.Id });
            foreach (var p in await db.People.Where(p => p.IsActive).Select(p => new { p.Id, p.Name, p.Email, p.ExternalId }).ToListAsync(ct))
                foreach (var key in new[] { p.Name, p.Email, p.ExternalId }.OfType<string>().Select(Guard.Normalise).Distinct())
                    Append(lookups._people, key, p.Id);
            return lookups;
        }

        private async Task LoadTree<T>(CancellationToken ct) where T : NamedNode
        {
            var nodes = await _db.Set<T>().AsNoTracking().Where(n => n.IsActive).Select(n => new { n.Id, n.Name, n.ParentId }).ToDictionaryAsync(n => n.Id, ct);
            var index = _byName[typeof(T)] = [];
            var parents = nodes.ToDictionary(n => n.Key, n => n.Value.ParentId);
            foreach (var node in nodes.Values)
            {
                // Each record answers to its own name and to its full path, "Adelaide > Head Office > Level 1".
                Append(index, Guard.Normalise(node.Name), node.Id);
                var path = TreeQueries.SelfAndAncestors(parents, node.Id).Where(nodes.ContainsKey).Select(id => Guard.Normalise(nodes[id].Name)).Reverse().ToList();
                if (path.Count > 1) Append(index, string.Join(">", path), node.Id);
            }
        }

        private static void Append(Dictionary<string, List<Guid>> index, string key, Guid id)
        {
            if (!index.TryGetValue(key, out var ids)) index[key] = ids = [];
            if (!ids.Contains(id)) ids.Add(id);
        }

        public Guid Status(string text) => _byName[typeof(AssetStatus)].GetValueOrDefault(Guard.Normalise(text))?[0]
            ?? throw new DomainException($"There is no status named '{text}'.");
        public Guid Category(string text) => Node(text, "category", (name, parent) => new AssetCategory(_organisation, name, parent));
        public Guid Location(string text) => Node(text, "location", (name, parent) => new Location(_organisation, name, LocationKind.Other, parent));
        public Guid Department(string text) => Node(text, "department", (name, parent) => new Department(_organisation, name, parent));
        public Guid Supplier(string text) => Node(text, "supplier", (name, parent) =>
            parent is null ? new Supplier(_organisation, name) : throw new DomainException("Suppliers have no parent."));

        public Guid Person(string text)
        {
            if (_people.GetValueOrDefault(Guard.Normalise(text)) is { } ids)
                return ids.Count == 1 ? ids[0] : throw new DomainException($"More than one person matches '{text}'. Use their email or external ID.");
            if (!_create) throw new DomainException($"There is no person matching '{text}'.");
            var person = new Person(_organisation, text);
            if (text.Contains('@')) person.Update(text, text, null, null);
            Append(_people, Guard.Normalise(text), person.Id);
            Remember(person, $"Person: {text}");
            return person.Id;
        }

        private Guid Node<T>(string text, string label, Func<string, Guid?, T> make) where T : NamedNode
        {
            var parts = text.Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) throw new DomainException($"There is no {label} named '{text}'.");
            var index = _byName[typeof(T)];
            var key = string.Join(">", parts.Select(Guard.Normalise));
            if (index.GetValueOrDefault(key) is { } ids)
                return ids.Count == 1 ? ids[0] : throw new DomainException($"More than one {label} is named '{text}'. Write the full path, such as 'Site > Building > Room'.");
            if (!_create) throw new DomainException($"There is no {label} named '{text}'.");
            Guid? parent = parts.Length == 1 ? null : Node(string.Join(" > ", parts[..^1]), label, make);
            var node = make(parts[^1], parent);
            Append(index, Guard.Normalise(node.Name), node.Id);
            if (parts.Length > 1) Append(index, key, node.Id);
            Remember(node, $"{char.ToUpperInvariant(label[0])}{label[1..]}: {string.Join(" > ", parts)}");
            return node.Id;
        }

        private void Remember(object record, string description)
        {
            // Added straight away so AssetWriter's existence check, which reads the database, sees it.
            _db.Add(record);
            _db.SaveChanges();
            _onCreated();
            Created.Add(description);
        }
    }
}
