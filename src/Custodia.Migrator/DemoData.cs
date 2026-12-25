#if CUSTODIA_DEMO
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Maintenance;
using Custodia.Domain.Organisation;
using Custodia.Domain.Stocktakes;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Structure;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Migrator;

/// <summary>Made-up organisations for evaluation. All names are fictional.</summary>
internal static class DemoData
{
    /// <param name="Months">How often it is serviced or inspected. 0 for never.</param>
    private sealed record Kind(string Prefix, string Category, int Count, decimal Price, int Months, params (string Maker, string Model)[] Models);

    /// <param name="Places">Each with its kind and the place it is in. Assets are kept in those marked true.</param>
    /// <param name="Kit">What someone new receives. A category's name asks for an asset of that category.</param>
    private sealed record Sample(FieldSet Fields, (string Name, LocationKind Kind, string? In, bool Holds)[] Places, string[] Departments, string[] Suppliers, Kind[] Kinds, string KitName, string[] Kit);

    private static readonly Dictionary<string, Sample> Samples = new()
    {
        ["office"] = new(
            new("demo", "", "", new("IT equipment", null),
                new("Laptop", "IT equipment", new("RAM (GB)", CustomFieldType.Integer), new("Operating system", CustomFieldType.Select, ["Windows 11", "macOS", "Linux"])),
                new("Monitor", "IT equipment"), new("Furniture", null), new("Vehicle", null, new SetField("Registration", CustomFieldType.Text, Unique: true)),
                new("Power tool", null, new SetField("Test and tag expiry", CustomFieldType.Date))),
            [
                ("Adelaide", LocationKind.Site, null, false), ("Head Office", LocationKind.Building, "Adelaide", false), ("Level 1", LocationKind.Floor, "Head Office", false),
                ("Level 2", LocationKind.Floor, "Head Office", false), ("Reception", LocationKind.Room, "Level 1", true), ("Meeting Room 101", LocationKind.Room, "Level 1", true),
                ("IT Equipment Room", LocationKind.Room, "Level 1", true), ("Open Plan", LocationKind.Room, "Level 2", true), ("Warehouse", LocationKind.Building, "Adelaide", true),
                ("Melbourne", LocationKind.Site, null, true), ("Sydney", LocationKind.Site, null, true),
            ],
            ["IT", "Finance", "Operations", "People and Culture", "Facilities"], ["Northwind Technology", "Southern Office Supply", "Harbour Tools"],
            [
                new("LT", "Laptop", 90, 2200, 0, ("Contoso", "ProBook 14"), ("Fabrikam", "AirLite 13"), ("Contoso", "Studio 16")),
                new("MN", "Monitor", 80, 450, 0, ("Fabrikam", "View 27"), ("Litware", "Wide 34")),
                new("FN", "Furniture", 40, 600, 0, ("Litware", "Sit-stand desk"), ("Litware", "Task chair")),
                new("VH", "Vehicle", 10, 48000, 6, ("Adventure Works", "Cargo van"), ("Adventure Works", "Utility")),
                new("PT", "Power tool", 30, 320, 12, ("Proseware", "Cordless drill"), ("Proseware", "Angle grinder")),
            ],
            "New office employee", ["Laptop", "Monitor", "Furniture"]),
        ["university"] = new(
            FieldSets.All.Single(s => s.Id == "university"),
            [
                ("City Campus", LocationKind.Site, null, false), ("Science Building", LocationKind.Building, "City Campus", false), ("Library", LocationKind.Building, "City Campus", true),
                ("Physics Laboratory", LocationKind.Room, "Science Building", true), ("Chemistry Laboratory", LocationKind.Room, "Science Building", true),
                ("Lecture Theatre 1", LocationKind.Room, "Science Building", true), ("Music Studio", LocationKind.Building, "City Campus", true), ("Hills Campus", LocationKind.Site, null, true),
            ],
            ["School of Science", "School of Music", "Library", "IT Services", "Facilities"], ["Northwind Technology", "Proseware Scientific", "Wide World Music"],
            [
                new("PC", "Computers", 90, 1800, 0, ("Contoso", "ProBook 14"), ("Fabrikam", "Tower 5")),
                new("AV", "Audio visual", 40, 1500, 0, ("Litware", "Projector 4K"), ("Litware", "Document camera")),
                new("LB", "Laboratory equipment", 50, 7500, 12, ("Proseware", "Microscope"), ("Proseware", "Centrifuge"), ("Proseware", "Oscilloscope")),
                new("TE", "Teaching equipment", 40, 250, 0, ("Fabrikam", "Robotics kit"), ("Fabrikam", "Anatomy model")),
                new("MU", "Musical instruments", 30, 2400, 6, ("Wide World", "Digital piano"), ("Wide World", "Cello")),
            ],
            "New lecturer", ["Computers", "Audio visual"]),
        ["construction"] = new(
            FieldSets.All.Single(s => s.Id == "construction"),
            [
                ("Main Depot", LocationKind.Site, null, false), ("Tool Store", LocationKind.Building, "Main Depot", true), ("Workshop", LocationKind.Building, "Main Depot", true),
                ("Yard", LocationKind.Other, "Main Depot", true), ("Riverside Apartments", LocationKind.Site, null, true), ("Northern Road Upgrade", LocationKind.Site, null, true),
            ],
            ["Site Crew A", "Site Crew B", "Plant and Workshop", "Safety", "Office"], ["Harbour Tools", "Adventure Works Plant", "Southern Safety"],
            [
                new("PL", "Plant", 20, 65000, 3, ("Adventure Works", "Mini excavator"), ("Adventure Works", "Telehandler")),
                new("PT", "Power tools", 90, 380, 3, ("Proseware", "Cordless drill"), ("Proseware", "Angle grinder"), ("Proseware", "Rotary hammer")),
                new("LD", "Ladders and access", 30, 420, 6, ("Litware", "Extension ladder"), ("Litware", "Platform ladder")),
                new("SG", "Safety gear", 70, 180, 6, ("Southern", "Harness"), ("Southern", "Gas detector")),
                new("ME", "Measuring equipment", 25, 2900, 12, ("Fabrikam", "Laser level"), ("Fabrikam", "Total station")),
                new("VH", "Vehicles", 15, 52000, 6, ("Adventure Works", "Utility"), ("Adventure Works", "Tipper")),
            ],
            "New site worker", ["Power tools", "Safety gear"]),
    };

    public static string Names => string.Join(", ", Samples.Keys);

    /// <returns>The generated password for every demo account, or null if the data already existed.</returns>
    public static async Task<string?> SeedAsync(CustodiaDbContext db, string sampleName)
    {
        if (!Samples.TryGetValue(sampleName, out var sample)) throw new DomainException($"There is no '{sampleName}' sample. Choose one of: {Names}.");
        if (await db.Assets.AnyAsync()) return null;
        var org = (await db.Organisations.SingleAsync()).Id;
        var random = new Random(42); // the same data every time
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var status = await db.AssetStatuses.ToDictionaryAsync(s => s.Name, s => s.Id);
        var roles = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id);

        T Add<T>(T record) where T : class { db.Add(record); return record; }

        // The same sets that customers can add. Saved first, so a run that was cut short can be repeated.
        await FieldSets.PlanAsync(db, org, sample.Fields, add: true, default);
        await db.SaveChangesAsync();
        var categories = await db.AssetCategories.ToDictionaryAsync(c => c.Name, c => c.Id);
        var fields = (await db.CustomFields.ToListAsync()).ToLookup(f => f.CategoryId);

        var places = new Dictionary<string, Location>();
        foreach (var (name, kind, inside, _) in sample.Places) places[name] = Add(new Location(org, name, kind, inside is null ? null : places[inside].Id));
        var rooms = sample.Places.Where(p => p.Holds).Select(p => places[p.Name]).ToArray();
        var departments = sample.Departments.Select(n => Add(new Department(org, n))).ToArray();
        var suppliers = sample.Suppliers.Select(n => Add(new Supplier(org, n))).ToArray();
        string[] first = ["Alex", "Sam", "Priya", "Jordan", "Mei", "Taylor", "Noah", "Amira", "Chris", "Robin"];
        string[] last = ["Nguyen", "Smith", "Patel", "Brown", "Rossi", "Kaur"];
        var people = Enumerable.Range(0, 40).Select(i =>
        {
            var person = Add(new Person(org, $"{first[i % first.Length]} {last[i % last.Length]}"));
            person.Update(person.Name, $"person{i + 1}@example.com", $"E{1000 + i}", departments[i % departments.Length].Id);
            return person;
        }).ToArray();

        // Null leaves the field empty, as people do.
        string? Example(CustomFieldDefinition field, string prefix, int i) => (field.Name, field.Type) switch
        {
            ("RAM (GB)" or "Memory (GB)", _) => new[] { "16", "32", "64" }[random.Next(3)],
            ("Storage (GB)", _) => new[] { "256", "512", "1024" }[random.Next(3)],
            ("Registration", _) => $"S{100 + i}DEM",
            ("Processor", _) => new[] { "8 cores", "12 cores" }[random.Next(2)],
            ("Computer name" or "Calibration certificate" or "Research grant" or "Tool set" or "VIN", _) => $"{prefix}{10000 + i}",
            ("Operator licence needed", _) => "High risk work",
            ("Load rating" or "Lifting capacity", _) => $"{random.Next(2, 30) * 50} kg",
            ("Size", _) => new[] { "S", "M", "L" }[random.Next(3)],
            (_, CustomFieldType.Integer) => random.Next(1000, 90000).ToString(),
            (_, CustomFieldType.Decimal) => (random.Next(10, 9000) / 10m).ToString(System.Globalization.CultureInfo.InvariantCulture),
            (_, CustomFieldType.Date) => today.AddDays(random.Next(-30, 180)).ToString("yyyy-MM-dd"),
            (_, CustomFieldType.Checkbox) => random.Next(2) == 0 ? "true" : "false",
            (_, CustomFieldType.Select) => field.Options[random.Next(field.Options.Count)],
            _ => null,
        };

        var made = new List<(Asset Asset, string State, Kind Kind)>();
        string[] other = ["Under repair", "In transit", "Missing", "Retired", "Ordered"];
        foreach (var kind in sample.Kinds)
            for (var i = 1; i <= kind.Count; i++)
            {
                var (maker, model) = kind.Models[random.Next(kind.Models.Length)];
                var holder = random.NextDouble() < 0.55 ? people[random.Next(people.Length)] : null;
                var state = holder is not null ? "Assigned" : random.NextDouble() < 0.7 ? "Available" : other[random.Next(other.Length)];
                var asset = Add(new Asset(org, $"{kind.Prefix}-{i:0000}", $"{maker} {model}", categories[kind.Category], status[state], now));
                asset.Describe(maker, model, $"{kind.Prefix}{random.Next(100000, 999999)}", null, null);
                var bought = today.AddDays(-random.Next(30, 1400));
                asset.SetPurchase(bought, Math.Round(kind.Price * (0.85m + (decimal)random.NextDouble() * 0.3m), 2), "AUD", suppliers[random.Next(suppliers.Length)].Id);
                asset.WarrantyExpiry = bought.AddYears(3);
                asset.LocationId = rooms[random.Next(rooms.Length)].Id;
                asset.DepartmentId = holder?.DepartmentId ?? departments[random.Next(departments.Length)].Id;
                asset.CustodianId = holder?.Id;
                asset.Condition = (AssetCondition)random.Next(0, 4);
                made.Add((asset, state, kind));
                foreach (var field in fields[categories[kind.Category]])
                    if (Example(field, kind.Prefix, i) is { } value) Add(new CustomFieldValue(asset.Id, field, value));
            }

        Add(new Kit(org)).Update(sample.KitName, [.. sample.Kit.Select(c => new KitItem(c, categories[c])),
            .. new[] { "Building access card", "Email account", "Phone number", "Payroll details", "Welcome tour" }.Select(n => new KitItem(n, null))]);
        var starting = Add(new Checklist(org, ChecklistKind.Onboarding, people[7].Id, $"Onboarding: {people[7].Name}", today.AddDays(4)));
        foreach (var item in new[] { "Building access card", "Email account", "Phone number", "Payroll details", "Welcome tour", "Desk key", "Parking permit", "Locker" }) starting.Add(item, null, null);
        foreach (var item in starting.Items.Take(4)) item.Done(null, null, now);

        var free = made.Where(m => m.State == "Available").Select(m => m.Asset).ToList();
        for (var i = 0; i < 8; i++)
        {
            // Two overdue, four current, two reserved.
            var (asset, person) = (free[i * 3], people[i * 4]);
            var from = i < 6 ? today.AddDays(-10) : today.AddDays(7);
            var loan = Add(new Loan(org, asset.Id, person.Id, from, i < 2 ? today.AddDays(-2 - i) : from.AddDays(20), null));
            if (i >= 6) continue;
            loan.Lend(from, now.AddDays(-10));
            asset.CustodianId = person.Id;
            asset.ChangeStatus(status["On loan"], null, "Loan", now);
        }
        foreach (var (asset, _, kind) in made.Where(m => m.Kind.Months > 0))
            Add(new MaintenancePlan(org, asset.Id)).Update(kind.Price > 20000 ? MaintenanceKind.Service : MaintenanceKind.Inspection,
                kind.Price > 20000 ? "Scheduled service" : "Safety inspection", kind.Months, today.AddDays(random.Next(-20, 200)), suppliers[2].Id, true);

        var count = Add(new Stocktake(org, "Quarterly count", null, null, null, null));
        var expected = made.Where(m => m.State is not ("Missing" or "Retired" or "Ordered")).Select(m => m.Asset).ToList();
        for (var i = 0; i < expected.Count; i++)
        {
            var item = Add(StocktakeItem.Expected(count.Id, expected[i].Id, expected[i].LocationId, expected[i].Condition));
            if (i < expected.Count * 0.784) item.Count(i % 17 == 0 ? rooms[4].Id : expected[i].LocationId, expected[i].Condition, null, null, now);
        }

        // Different for every installation, so there is no well-known demo password.
        var password = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        var hash = PasswordHasher.Hash(password);
        foreach (var (name, display, role) in new[]
                 { ("admin", "Demo Administrator", "System Administrator"), ("manager", "Demo Asset Manager", "Asset Manager"),
                   ("stocktake", "Demo Stocktake Officer", "Stocktake Officer"), ("viewer", "Demo Viewer", "Read-only User") })
            Add(new User(org, name, display, hash) { RoleId = roles[role] });
        await db.SaveChangesAsync();
        return password;
    }
}
#endif
