#if CUSTODIA_DEMO
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Migrator;

/// <summary>A made-up organisation for evaluation. All names are fictional.</summary>
internal static class DemoData
{
    /// <returns>The generated password for every demo account, or null if the data already existed.</returns>
    public static async Task<string?> SeedAsync(CustodiaDbContext db)
    {
        if (await db.Assets.AnyAsync()) return null;
        var org = (await db.Organisations.SingleAsync()).Id;
        var random = new Random(42); // the same data every time
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var status = await db.AssetStatuses.ToDictionaryAsync(s => s.Name, s => s.Id);
        var roles = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id);

        T Add<T>(T record) where T : class { db.Add(record); return record; }
        Location Place(string name, LocationKind kind, Location? parent = null) => Add(new Location(org, name, kind, parent?.Id));

        var adelaide = Place("Adelaide", LocationKind.Site);
        var office = Place("Head Office", LocationKind.Building, adelaide);
        var level1 = Place("Level 1", LocationKind.Floor, office);
        var level2 = Place("Level 2", LocationKind.Floor, office);
        Location[] rooms =
        [
            Place("Reception", LocationKind.Room, level1), Place("Meeting Room 101", LocationKind.Room, level1),
            Place("IT Equipment Room", LocationKind.Room, level1), Place("Open Plan", LocationKind.Room, level2),
            Place("Warehouse", LocationKind.Building, adelaide), Place("Melbourne", LocationKind.Site), Place("Sydney", LocationKind.Site),
        ];
        var departments = new[] { "IT", "Finance", "Operations", "People and Culture", "Facilities" }.Select(n => Add(new Department(org, n))).ToArray();
        var suppliers = new[] { "Northwind Technology", "Southern Office Supply", "Harbour Tools" }.Select(n => Add(new Supplier(org, n))).ToArray();
        string[] first = ["Alex", "Sam", "Priya", "Jordan", "Mei", "Taylor", "Noah", "Amira", "Chris", "Robin"];
        string[] last = ["Nguyen", "Smith", "Patel", "Brown", "Rossi", "Kaur"];
        var people = Enumerable.Range(0, 40).Select(i =>
        {
            var person = Add(new Person(org, $"{first[i % first.Length]} {last[i % last.Length]}"));
            person.Update(person.Name, $"person{i + 1}@example.com", $"E{1000 + i}", departments[i % departments.Length].Id);
            return person;
        }).ToArray();

        var it = Add(new AssetCategory(org, "IT equipment"));
        var laptop = Add(new AssetCategory(org, "Laptop", it.Id));
        var monitor = Add(new AssetCategory(org, "Monitor", it.Id));
        var furniture = Add(new AssetCategory(org, "Furniture"));
        var vehicle = Add(new AssetCategory(org, "Vehicle"));
        var tool = Add(new AssetCategory(org, "Power tool"));
        var ram = Add(new CustomFieldDefinition(org, laptop.Id, "RAM (GB)", CustomFieldType.Integer) { SortOrder = 1 });
        var os = Add(new CustomFieldDefinition(org, laptop.Id, "Operating system", CustomFieldType.Select, ["Windows 11", "macOS", "Linux"]) { SortOrder = 2 });
        var rego = Add(new CustomFieldDefinition(org, vehicle.Id, "Registration", CustomFieldType.Text) { IsUnique = true });
        var tested = Add(new CustomFieldDefinition(org, tool.Id, "Test and tag expiry", CustomFieldType.Date));

        (string Prefix, AssetCategory Category, int Count, decimal Price, (string Maker, string Model)[] Models)[] kinds =
        [
            ("LT", laptop, 90, 2200, [("Contoso", "ProBook 14"), ("Fabrikam", "AirLite 13"), ("Contoso", "Studio 16")]),
            ("MN", monitor, 80, 450, [("Fabrikam", "View 27"), ("Litware", "Wide 34")]),
            ("FN", furniture, 40, 600, [("Litware", "Sit-stand desk"), ("Litware", "Task chair")]),
            ("VH", vehicle, 10, 48000, [("Adventure Works", "Cargo van"), ("Adventure Works", "Utility")]),
            ("PT", tool, 30, 320, [("Proseware", "Cordless drill"), ("Proseware", "Angle grinder")]),
        ];
        string[] other = ["Under repair", "In transit", "Missing", "Retired", "Ordered"];
        foreach (var kind in kinds)
            for (var i = 1; i <= kind.Count; i++)
            {
                var (maker, model) = kind.Models[random.Next(kind.Models.Length)];
                var holder = random.NextDouble() < 0.55 ? people[random.Next(people.Length)] : null;
                var state = holder is not null ? "Assigned" : random.NextDouble() < 0.7 ? "Available" : other[random.Next(other.Length)];
                var asset = Add(new Asset(org, $"{kind.Prefix}-{i:0000}", $"{maker} {model}", kind.Category.Id, status[state], now));
                asset.Describe(maker, model, $"{kind.Prefix}{random.Next(100000, 999999)}", null, null);
                var bought = today.AddDays(-random.Next(30, 1400));
                asset.SetPurchase(bought, Math.Round(kind.Price * (0.85m + (decimal)random.NextDouble() * 0.3m), 2), "AUD", suppliers[random.Next(suppliers.Length)].Id);
                asset.WarrantyExpiry = bought.AddYears(3);
                asset.LocationId = rooms[random.Next(rooms.Length)].Id;
                asset.DepartmentId = holder?.DepartmentId ?? departments[random.Next(departments.Length)].Id;
                asset.CustodianId = holder?.Id;
                asset.Condition = (AssetCondition)random.Next(0, 4);
                if (kind.Category == laptop)
                {
                    Add(new CustomFieldValue(asset.Id, ram, new[] { "16", "32", "64" }[random.Next(3)]));
                    Add(new CustomFieldValue(asset.Id, os, os.Options[random.Next(3)]));
                }
                if (kind.Category == vehicle) Add(new CustomFieldValue(asset.Id, rego, $"S{100 + i}DEM"));
                if (kind.Category == tool) Add(new CustomFieldValue(asset.Id, tested, today.AddDays(random.Next(-30, 180)).ToString("yyyy-MM-dd")));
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
