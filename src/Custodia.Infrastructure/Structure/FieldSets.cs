using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Structure;

public sealed record SetField(string Name, CustomFieldType Type, string[]? Options = null, bool Unique = false);
/// <param name="Parent">The name of an earlier category in the same set.</param>
public sealed record SetCategory(string Name, string? Parent, params SetField[] Fields);
public sealed record FieldSet(string Id, string Name, string Description, params SetCategory[] Categories);

public sealed record PlannedField(SetField Field, bool IsNew);
public sealed record PlannedCategory(string Name, bool IsNew, IReadOnlyList<PlannedField> Fields);

/// <summary>
/// Ready-made categories and custom fields for a kind of organisation. They are only a starting point: nothing refers
/// to a set afterwards, and every record can be changed or removed like any other.
/// </summary>
public static class FieldSets
{
    private static SetField Text(string name, bool unique = false) => new(name, CustomFieldType.Text, Unique: unique);
    private static SetField Whole(string name) => new(name, CustomFieldType.Integer);
    private static SetField Number(string name) => new(name, CustomFieldType.Decimal);
    private static SetField Date(string name) => new(name, CustomFieldType.Date);
    private static SetField Tick(string name) => new(name, CustomFieldType.Checkbox);
    private static SetField Pick(string name, params string[] options) => new(name, CustomFieldType.Select, options);

    private static readonly SetCategory[] Computers =
    [
        new("IT equipment", null),
        new("Computers", "IT equipment", Text("Processor"), Whole("Memory (GB)"), Whole("Storage (GB)"),
            Pick("Operating system", "Windows", "macOS", "Linux", "ChromeOS", "Other"), Text("Computer name"), Tick("Disk encrypted")),
    ];
    private static readonly SetCategory Vehicles = new("Vehicles", null, Text("Registration", unique: true), Date("Registration expiry"), Text("VIN"),
        Pick("Fuel", "Petrol", "Diesel", "Hybrid", "Electric", "Other"), Whole("Odometer (km)"));

    public static readonly IReadOnlyList<FieldSet> All =
    [
        new("office", "Office", "Computers, phones, furniture and vehicles.",
        [
            .. Computers,
            new("Monitors", "IT equipment", Number("Screen size (inches)")),
            new("Mobile phones", "IT equipment", Text("IMEI", unique: true), Text("Phone number"), Text("Mobile carrier")),
            new("Printers", "IT equipment", Text("Network address"), Text("Toner or ink")),
            new("Network equipment", "IT equipment", Text("Network address"), Text("MAC address"), Text("Firmware")),
            new("Furniture", null, Text("Material"), Text("Dimensions")),
            Vehicles,
        ]),
        new("university", "University or school", "Teaching, laboratory and library equipment.",
        [
            .. Computers,
            new("Audio visual", null, Pick("Fixed or portable", "Fixed", "Portable"), Number("Lamp hours")),
            new("Laboratory equipment", null, Date("Calibration due"), Text("Calibration certificate"), Tick("Training needed"),
                Pick("Hazard", "None", "Biological", "Chemical", "Electrical", "Laser", "Radiation", "Other"), Text("Research grant")),
            new("Teaching equipment", null, Text("Course or subject"), Tick("Students may borrow")),
            new("Library items", null, Text("Author"), Text("ISBN"), Text("Call number")),
            new("Musical instruments", null, Date("Last serviced"), Tick("Students may borrow")),
        ]),
        new("construction", "Construction and trades", "Plant, tools, safety gear and vehicles.",
        [
            new("Plant", null, Number("Engine hours"), Text("Operator licence needed"), Date("Next inspection"), Text("Lifting capacity")),
            new("Power tools", null, Pick("Power source", "Battery", "Mains", "Petrol", "Air"), Date("Test and tag expiry"), Text("Voltage")),
            new("Hand tools", null, Text("Tool set")),
            new("Ladders and access", null, Text("Load rating"), Number("Working height (m)"), Date("Next inspection")),
            new("Safety gear", null, Text("Size"), Text("Safety standard"), Date("Expiry"), Date("Next inspection")),
            new("Measuring equipment", null, Date("Calibration due"), Text("Calibration certificate")),
            Vehicles,
        ]),
    ];

    /// <summary>
    /// Works out what a set would add, and adds it to the context when asked. A category counts as present when one has the
    /// same name, wherever it is in the tree. A field does when one with its name already applies to that category or to one
    /// inside it, so no asset ever gets two fields with the same name.
    /// Existing records are never changed. The caller saves.
    /// </summary>
    public static async Task<IReadOnlyList<PlannedCategory>> PlanAsync(CustodiaDbContext db, Guid organisationId, FieldSet set, bool add, CancellationToken ct)
    {
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.OrganisationId == organisationId).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.ParentId, c.IsActive }).ToListAsync(ct);
        // One in use is preferred to one that is not.
        var byName = categories.OrderByDescending(c => c.IsActive).GroupBy(c => Guard.Normalise(c.Name)).ToDictionary(g => g.Key, g => g.First().Id);
        var parents = categories.ToDictionary(c => c.Id, c => c.ParentId);
        var fields = (await db.CustomFields.AsNoTracking().Where(f => f.OrganisationId == organisationId).Select(f => new { f.Name, f.CategoryId }).ToListAsync(ct))
            .GroupBy(f => Guard.Normalise(f.Name)).ToDictionary(g => g.Key, g => g.Select(f => f.CategoryId).ToList());

        var planned = new List<PlannedCategory>();
        foreach (var wanted in set.Categories)
        {
            var isNew = !byName.TryGetValue(Guard.Normalise(wanted.Name), out var id);
            if (isNew)
            {
                var category = new AssetCategory(organisationId, wanted.Name, wanted.Parent is null ? null : byName[Guard.Normalise(wanted.Parent)]);
                byName[Guard.Normalise(wanted.Name)] = id = category.Id;
                parents[id] = category.ParentId;
                if (add) db.Add(category);
            }
            var above = TreeQueries.SelfAndAncestors(parents, id).ToHashSet();
            bool Related(Guid? other) => other is not { } o || above.Contains(o) || TreeQueries.SelfAndAncestors(parents, o).Contains(id);
            planned.Add(new(wanted.Name, isNew, wanted.Fields.Select((field, i) =>
            {
                var name = Guard.Normalise(field.Name);
                if (!fields.TryGetValue(name, out var used)) fields[name] = used = [];
                var missing = !used.Exists(Related);
                if (missing) used.Add(id);
                if (missing && add)
                    db.Add(new CustomFieldDefinition(organisationId, id, field.Name, field.Type, field.Options) { IsUnique = field.Unique, SortOrder = 100 + i });
                return new PlannedField(field, missing);
            }).ToList()));
        }
        return planned;
    }
}
