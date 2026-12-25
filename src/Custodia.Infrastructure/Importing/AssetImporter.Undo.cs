using System.Text.Json;
using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Importing;
using Custodia.Infrastructure.Assets;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Importing;

public sealed partial class AssetImporter
{
    private const string FieldPrefix = "field:";

    /// <summary>
    /// Archives the assets an import added and puts back the values it changed, which the history holds. An asset that
    /// anything else has changed since is left alone. The caller supplies the transaction and decides whether to keep it.
    /// </summary>
    public async Task<ImportUndoResult> UndoAsync(ImportJob job, AssetScope scope, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Undo needs a transaction.");
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.Source == job.AuditSource && e.RecordType == nameof(Asset))
            .Select(e => new { e.RecordId, e.Action, e.At, e.ChangesJson }).ToListAsync(ct);
        var definitions = await db.CustomFields.AsNoTracking().Where(f => f.IsActive).ToDictionaryAsync(f => f.Id, ct);
        int restored = 0, archived = 0, skipped = 0;
        var problems = new List<ImportUndoProblem>();
        void Skip(string? tag, string message)
        {
            skipped++;
            if (problems.Count < MaxReportedErrors) problems.Add(new(tag, message));
        }

        foreach (var chunk in events.Chunk(ChunkSize))
        {
            var ids = chunk.Select(e => e.RecordId).ToList();
            var assets = await scope.Apply(db.Assets).Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            var values = (await db.CustomFieldValues.Where(v => ids.Contains(v.AssetId)).ToListAsync(ct)).ToLookup(v => v.AssetId);
            var others = (await db.AuditEvents.Where(e => ids.Contains(e.RecordId) && e.RecordType == nameof(Asset) && e.Source != job.AuditSource)
                .GroupBy(e => e.RecordId).Select(g => new { g.Key, Last = g.Max(e => e.At) }).ToListAsync(ct)).ToDictionary(g => g.Key, g => g.Last);
            var finished = new HashSet<Guid>();

            foreach (var change in chunk)
            {
                if (!assets.TryGetValue(change.RecordId, out var asset))
                {
                    Skip(null, "You cannot edit this asset.");
                    continue;
                }
                if (change.Action == "created" ? asset.Version != 1 : others.GetValueOrDefault(asset.Id) >= change.At)
                {
                    Skip(asset.Tag, "Changed since the import.");
                    continue;
                }
                if (change.Action == "created")
                {
                    asset.Archive(writer.Now);
                    archived++;
                    finished.Add(asset.Id);
                    continue;
                }
                var tag = asset.Tag;
                try
                {
                    await PutBackAsync(asset, change.ChangesJson!, values[asset.Id].ToList(), definitions, scope, ct);
                    restored++;
                    finished.Add(asset.Id);
                }
                catch (DomainException e)
                {
                    // For example, its old location has been deleted.
                    Skip(tag, e.Message);
                    DiscardRow(asset.Id, finished);
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return new(restored, archived, skipped, problems);
    }

    private async Task PutBackAsync(Asset a, string changesJson, List<CustomFieldValue> values,
        Dictionary<Guid, CustomFieldDefinition> definitions, AssetScope scope, CancellationToken ct)
    {
        var before = JsonSerializer.Deserialize<Dictionary<string, JsonElement[]>>(changesJson)!.ToDictionary(c => c.Key, c => c.Value[0]);
        T Old<T>(string name, T current) => before.TryGetValue(name, out var value) ? value.Deserialize<T>()! : current;

        var fields = new Dictionary<Guid, string?>();
        foreach (var (name, value) in before.Where(c => c.Key.StartsWith(FieldPrefix, StringComparison.Ordinal)))
        {
            var id = Guid.Parse(name.AsSpan(FieldPrefix.Length));
            if (value.GetString() is { } text) fields[id] = text;
            // Removed here because the old category may not have this field, and the writer refuses fields that do not apply.
            else if (values.Find(v => v.FieldId == id) is { } added)
            {
                db.Remove(added);
                values.Remove(added);
            }
        }
        foreach (var (id, text) in fields)
        {
            // Written as it would be saved today: the choices of a field may have been put in another order since.
            if (!definitions.TryGetValue(id, out var field) || UniqueKey(definitions, id, text) is not { } key) continue;
            if (await db.CustomFieldValues.AnyAsync(v => v.FieldId == id && v.UniqueKey == key && v.AssetId != a.Id, ct))
                throw new DomainException($"{field.Name} '{text}' is now used by another asset.");
        }

        await writer.UpdateAsync(a, new AssetInput(
            Old(nameof(a.Tag), a.Tag), Old(nameof(a.Name), a.Name), Old(nameof(a.CategoryId), a.CategoryId), Old(nameof(a.StatusId), a.StatusId),
            Old(nameof(a.Condition), a.Condition.ToString()), Old(nameof(a.Manufacturer), a.Manufacturer), Old(nameof(a.Model), a.Model),
            Old(nameof(a.SerialNumber), a.SerialNumber), Old(nameof(a.Description), a.Description), Old(nameof(a.Notes), a.Notes),
            Old(nameof(a.LocationId), a.LocationId), Old(nameof(a.DepartmentId), a.DepartmentId), Old(nameof(a.CustodianId), a.CustodianId),
            Old(nameof(a.ParentId), a.ParentId), Old(nameof(a.PurchaseDate), a.PurchaseDate), Old(nameof(a.PurchasePrice), a.PurchasePrice),
            Old(nameof(a.Currency), a.Currency), Old(nameof(a.SupplierId), a.SupplierId), Old(nameof(a.WarrantyExpiry), a.WarrantyExpiry),
            // Null would skip the check for required fields, which removing a value above can break.
            before.Keys.Any(k => k.StartsWith(FieldPrefix, StringComparison.Ordinal)) ? fields : null, "Import undone"), scope, ct, values);
    }
}
