using System.Text.Json;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Attachments;
using Custodia.Domain.Audit;
using Custodia.Domain.Common;
using Custodia.Domain.Custody;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Importing;
using Custodia.Domain.Labels;
using Custodia.Domain.Licensing;
using Custodia.Domain.Maintenance;
using Custodia.Domain.Organisation;
using Custodia.Domain.Reporting;
using Custodia.Domain.Settings;
using Custodia.Domain.Stocktakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Custodia.Infrastructure.Persistence;

/// <summary>Who is making the current change. Recorded on every audit event.</summary>
public interface IActor
{
    Guid? Id { get; }
    string Name { get; }
    /// <summary>For example "api" or "import:{jobId}".</summary>
    string Source { get; }
}

public sealed record SystemActor(string Name = "System", string Source = "system") : IActor
{
    public Guid? Id => null;
}

public sealed class CustodiaDbContext(DbContextOptions<CustodiaDbContext> options, IActor actor, TimeProvider clock)
    : DbContext(options)
{
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetStatus> AssetStatuses => Set<AssetStatus>();
    public DbSet<AssetStatusChange> AssetStatusChanges => Set<AssetStatusChange>();
    public DbSet<AssetCategory> AssetCategories => Set<AssetCategory>();
    public DbSet<CustomFieldDefinition> CustomFields => Set<CustomFieldDefinition>();
    public DbSet<CustomFieldValue> CustomFieldValues => Set<CustomFieldValue>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SignInAttempt> SignInAttempts => Set<SignInAttempt>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<ImportPreset> ImportPresets => Set<ImportPreset>();
    public DbSet<ReportSetting> ReportSettings => Set<ReportSetting>();
    public DbSet<LabelTemplate> LabelTemplates => Set<LabelTemplate>();
    public DbSet<Stocktake> Stocktakes => Set<Stocktake>();
    public DbSet<StocktakeItem> StocktakeItems => Set<StocktakeItem>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<Kit> Kits => Set<Kit>();
    public DbSet<Checklist> Checklists => Set<Checklist>();
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<MaintenanceJob> MaintenanceJobs => Set<MaintenanceJob>();
    public DbSet<ReminderEmail> ReminderEmails => Set<ReminderEmail>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<DirectorySync> DirectorySyncs => Set<DirectorySync>();
    public DbSet<ServerSetting> ServerSettings => Set<ServerSetting>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // Enums are stored by name so rows stay readable and reordering an enum cannot change meaning.
        builder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
        builder.Properties<decimal>().HavePrecision(19, 4);
        // Npgsql only accepts UTC offsets, so normalise once here for every provider.
        builder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        // Text differs by case and accents, as it does on PostgreSQL. The usual MySQL and MariaDB rules would treat "Zoe" and "Zoë" as one.
        if (Database.IsMySql()) model.HasCharSet("utf8mb4", DelegationModes.ApplyToAll).UseCollation("utf8mb4_bin", DelegationModes.ApplyToAll);

        foreach (var type in model.Model.GetEntityTypes().Where(t => typeof(Entity).IsAssignableFrom(t.ClrType)))
            model.Entity(type.ClrType).Property(nameof(Entity.Id)).ValueGeneratedNever();
        foreach (var type in model.Model.GetEntityTypes().Where(t => typeof(MutableEntity).IsAssignableFrom(t.ClrType)))
        {
            model.Entity(type.ClrType).Property(nameof(MutableEntity.Version)).IsConcurrencyToken();
            model.Entity(type.ClrType).HasOne(typeof(Organisation)).WithMany()
                .HasForeignKey(nameof(MutableEntity.OrganisationId)).OnDelete(DeleteBehavior.Restrict);
        }

        model.Entity<Organisation>().Property(o => o.Name).HasMaxLength(200);

        model.Entity<Asset>(e =>
        {
            e.Property(a => a.Tag).HasMaxLength(64);
            e.Property(a => a.NormalisedTag).HasMaxLength(64);
            e.Property(a => a.Name).HasMaxLength(200);
            e.Property(a => a.Manufacturer).HasMaxLength(200);
            e.Property(a => a.Model).HasMaxLength(200);
            e.Property(a => a.SerialNumber).HasMaxLength(200);
            e.Property(a => a.Description).HasMaxLength(2000);
            e.Property(a => a.Notes).HasMaxLength(4000);
            e.Property(a => a.Currency).HasMaxLength(3);
            e.HasIndex(a => new { a.OrganisationId, a.NormalisedTag }).IsUnique();
            // Serial numbers are not assumed to be unique: manufacturers reuse them.
            e.HasIndex(a => new { a.OrganisationId, a.SerialNumber });
            Reference<Asset, AssetCategory>(e, nameof(Asset.CategoryId));
            Reference<Asset, AssetStatus>(e, nameof(Asset.StatusId));
            Reference<Asset, Location>(e, nameof(Asset.LocationId));
            Reference<Asset, Department>(e, nameof(Asset.DepartmentId));
            Reference<Asset, Person>(e, nameof(Asset.CustodianId));
            Reference<Asset, Supplier>(e, nameof(Asset.SupplierId));
            Reference<Asset, Asset>(e, nameof(Asset.ParentId));
            e.HasMany(a => a.StatusHistory).WithOne().HasForeignKey(h => h.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(a => a.StatusHistory).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        model.Entity<AssetStatusChange>(e =>
        {
            e.Property(h => h.Reason).HasMaxLength(500);
            e.HasIndex(h => new { h.AssetId, h.At });
        });
        model.Entity<AssetStatus>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(100);
            e.Property(s => s.NormalisedName).HasMaxLength(100);
            e.HasIndex(s => new { s.OrganisationId, s.NormalisedName }).IsUnique();
        });

        Tree<Location>(model);
        Tree<Department>(model);
        Tree<AssetCategory>(model);
        Tree<Supplier>(model);

        model.Entity<Person>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(200);
            e.Property(p => p.Email).HasMaxLength(320);
            e.Property(p => p.ExternalId).HasMaxLength(100);
            e.Property(p => p.DirectoryId).HasMaxLength(100);
            e.HasIndex(p => new { p.OrganisationId, p.DirectoryId }).IsUnique();
            e.HasIndex(p => new { p.OrganisationId, p.Name });
            e.HasIndex(p => new { p.OrganisationId, p.ExternalId });
            Reference<Person, Department>(e, nameof(Person.DepartmentId));
        });

        model.Entity<CustomFieldDefinition>(e =>
        {
            e.Property(f => f.Name).HasMaxLength(100);
            JsonList(e.Property(f => f.Options));
            Reference<CustomFieldDefinition, AssetCategory>(e, nameof(CustomFieldDefinition.CategoryId));
        });
        model.Entity<CustomFieldValue>(e =>
        {
            e.Property(v => v.Display).HasMaxLength(2000);
            e.Property(v => v.UniqueKey).HasMaxLength(200);
            e.HasOne<Asset>().WithMany().HasForeignKey(v => v.AssetId).OnDelete(DeleteBehavior.Restrict);
            Reference<CustomFieldValue, CustomFieldDefinition>(e, nameof(CustomFieldValue.FieldId));
            e.HasIndex(v => new { v.AssetId, v.FieldId }).IsUnique();
            // EF adds a "not null" filter on SQL Server; PostgreSQL already treats nulls as distinct.
            e.HasIndex(v => new { v.FieldId, v.UniqueKey }).IsUnique();
            e.HasIndex(v => new { v.FieldId, v.Number });
            e.HasIndex(v => new { v.FieldId, v.Date });
        });

        model.Entity<Role>(e =>
        {
            e.Property(r => r.Name).HasMaxLength(100);
            e.HasIndex(r => new { r.OrganisationId, r.Name }).IsUnique();
            JsonList(e.Property(r => r.Permissions));
        });
        model.Entity<User>(e =>
        {
            e.Property(u => u.UserName).HasMaxLength(100);
            e.Property(u => u.NormalisedUserName).HasMaxLength(100);
            e.Property(u => u.DisplayName).HasMaxLength(200);
            e.Property(u => u.PasswordHash).HasMaxLength(500);
            e.HasIndex(u => new { u.OrganisationId, u.NormalisedUserName }).IsUnique();
            e.Property(u => u.ExternalIssuer).HasMaxLength(250);
            e.Property(u => u.ExternalId).HasMaxLength(255); // the longest that OpenID Connect allows
            // The provider's IDs differ by case alone, and most SQL Server databases ignore case. PostgreSQL never does.
            if (Database.IsSqlServer())
                foreach (var name in new[] { nameof(User.ExternalIssuer), nameof(User.ExternalId) }) e.Property(name).UseCollation("Latin1_General_100_BIN2");
            e.HasIndex(u => new { u.ExternalIssuer, u.ExternalId }).IsUnique();
            Reference<User, Role>(e, nameof(User.RoleId));
            Reference<User, Department>(e, nameof(User.DepartmentScopeId));
        });
        model.Entity<SignInAttempt>(e =>
        {
            foreach (var name in new[] { nameof(SignInAttempt.StateHash), nameof(SignInAttempt.Nonce), nameof(SignInAttempt.CodeVerifier), nameof(SignInAttempt.Challenge), nameof(SignInAttempt.CodeHash) })
                e.Property(name).HasMaxLength(64);
            e.Property(a => a.ReturnTo).HasMaxLength(10);
            e.Property(a => a.Error).HasMaxLength(500);
            e.HasIndex(a => a.StateHash).IsUnique();
            e.HasIndex(a => a.CodeHash);
        });
        model.Entity<UserSession>(e =>
        {
            e.Property(s => s.TokenHash).HasMaxLength(64);
            e.Property(s => s.DeviceName).HasMaxLength(200);
            e.HasIndex(s => s.TokenHash).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<Attachment>(e =>
        {
            e.Property(a => a.FileName).HasMaxLength(200);
            e.Property(a => a.ContentType).HasMaxLength(100);
            e.Property(a => a.Caption).HasMaxLength(500);
            e.Property(a => a.Sha256).HasMaxLength(64);
            e.Property(a => a.StoredIn).HasMaxLength(500).HasDefaultValue("");
            e.Ignore(a => a.StorageKey).Ignore(a => a.ThumbnailKey);
            e.HasIndex(a => new { a.AssetId, a.UploadId }).IsUnique();
            Reference<Attachment, Asset>(e, nameof(Attachment.AssetId));
            Reference<Attachment, User>(e, nameof(Attachment.AddedBy));
        });
        model.Entity<ImportJob>(e =>
        {
            e.Property(j => j.FileName).HasMaxLength(200);
            e.Property(j => j.Status).IsConcurrencyToken();
            e.Property(j => j.StoredIn).HasMaxLength(500).HasDefaultValue("");
            e.Ignore(j => j.StorageKey).Ignore(j => j.AuditSource);
            e.HasIndex(j => new { j.OrganisationId, j.CreatedAt });
            Reference<ImportJob, User>(e, nameof(ImportJob.CreatedBy));
        });
        model.Entity<ImportPreset>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(100);
            e.HasIndex(p => new { p.OrganisationId, p.Name }).IsUnique();
        });
        model.Entity<ReportSetting>(e =>
        {
            e.Property(r => r.Slug).HasMaxLength(60);
            e.Property(r => r.ContentHash).HasMaxLength(64);
            e.HasIndex(r => new { r.OrganisationId, r.Slug }).IsUnique();
        });
        model.Entity<LabelTemplate>(e =>
        {
            e.Property(t => t.Name).HasMaxLength(100);
            e.Property(t => t.Heading).HasMaxLength(100);
            e.HasIndex(t => new { t.OrganisationId, t.Name }).IsUnique();
            e.Ignore(t => t.PageSize).Ignore(t => t.PerPage);
            JsonList(e.Property(t => t.Lines));
        });
        model.Entity<Stocktake>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(200);
            e.HasIndex(s => new { s.OrganisationId, s.Status });
            Reference<Stocktake, Location>(e, nameof(Stocktake.LocationId));
            Reference<Stocktake, Department>(e, nameof(Stocktake.DepartmentId));
            Reference<Stocktake, AssetCategory>(e, nameof(Stocktake.CategoryId));
            Reference<Stocktake, User>(e, nameof(Stocktake.CreatedBy));
            Reference<Stocktake, User>(e, nameof(Stocktake.CompletedBy));
        });
        model.Entity<StocktakeItem>(e =>
        {
            e.Property(i => i.Code).HasMaxLength(200);
            e.Property(i => i.Note).HasMaxLength(500);
            // Each asset and each unknown code appears once, however many people scan it.
            e.HasIndex(i => new { i.StocktakeId, i.AssetId }).IsUnique();
            e.HasIndex(i => new { i.StocktakeId, i.Code }).IsUnique();
            Reference<StocktakeItem, Stocktake>(e, nameof(StocktakeItem.StocktakeId));
            Reference<StocktakeItem, Asset>(e, nameof(StocktakeItem.AssetId));
            Reference<StocktakeItem, Location>(e, nameof(StocktakeItem.ExpectedLocationId));
            Reference<StocktakeItem, Location>(e, nameof(StocktakeItem.FoundLocationId));
            Reference<StocktakeItem, User>(e, nameof(StocktakeItem.CountedBy));
        });
        model.Entity<Loan>(e =>
        {
            e.Property(l => l.Note).HasMaxLength(1000);
            e.HasIndex(l => new { l.AssetId, l.Status });
            e.HasIndex(l => new { l.PersonId, l.Status });
            e.HasIndex(l => new { l.OrganisationId, l.Status, l.Due });
            Reference<Loan, Asset>(e, nameof(Loan.AssetId));
            Reference<Loan, Person>(e, nameof(Loan.PersonId));
        });
        model.Entity<Kit>(e =>
        {
            e.Property(k => k.Name).HasMaxLength(200);
            e.HasIndex(k => new { k.OrganisationId, k.Name }).IsUnique();
            JsonList(e.Property(k => k.Items));
        });
        model.Entity<Checklist>(e =>
        {
            e.Property(c => c.Title).HasMaxLength(200);
            e.HasIndex(c => new { c.OrganisationId, c.Status });
            Reference<Checklist, Person>(e, nameof(Checklist.PersonId));
            e.HasMany(c => c.Items).WithOne().HasForeignKey(i => i.ChecklistId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(c => c.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        model.Entity<ChecklistItem>(e =>
        {
            e.Property(i => i.Description).HasMaxLength(200);
            e.Property(i => i.SkipReason).HasMaxLength(500);
            Reference<ChecklistItem, Asset>(e, nameof(ChecklistItem.AssetId));
            Reference<ChecklistItem, AssetCategory>(e, nameof(ChecklistItem.CategoryId));
            Reference<ChecklistItem, User>(e, nameof(ChecklistItem.DoneBy));
        });
        model.Entity<MaintenancePlan>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(200);
            e.HasIndex(p => new { p.OrganisationId, p.IsActive, p.NextDue });
            Reference<MaintenancePlan, Asset>(e, nameof(MaintenancePlan.AssetId));
            Reference<MaintenancePlan, Supplier>(e, nameof(MaintenancePlan.SupplierId));
        });
        model.Entity<MaintenanceJob>(e =>
        {
            e.Property(j => j.Title).HasMaxLength(200);
            e.Property(j => j.Notes).HasMaxLength(4000);
            e.Property(j => j.Currency).HasMaxLength(3);
            e.Property(j => j.Reference).HasMaxLength(200);
            e.HasIndex(j => new { j.AssetId, j.Status });
            Reference<MaintenanceJob, Asset>(e, nameof(MaintenanceJob.AssetId));
            Reference<MaintenanceJob, MaintenancePlan>(e, nameof(MaintenanceJob.PlanId));
            Reference<MaintenanceJob, Supplier>(e, nameof(MaintenanceJob.SupplierId));
            Reference<MaintenanceJob, AssetStatus>(e, nameof(MaintenanceJob.StatusBeforeId));
        });
        model.Entity<ReminderEmail>(e =>
        {
            e.HasIndex(r => new { r.OrganisationId, r.Day }).IsUnique();
            Reference<ReminderEmail, Organisation>(e, nameof(ReminderEmail.OrganisationId));
        });
        model.Entity<DirectorySync>(e =>
        {
            e.Property(s => s.Problem).HasMaxLength(500);
            e.HasIndex(s => new { s.OrganisationId, s.Day }).IsUnique();
            e.HasIndex(s => s.StartedAt);
            Reference<DirectorySync, Organisation>(e, nameof(DirectorySync.OrganisationId));
        });
        model.Entity<ServerSetting>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(60);
            e.HasIndex(s => new { s.OrganisationId, s.Name }).IsUnique();
            Reference<ServerSetting, Organisation>(e, nameof(ServerSetting.OrganisationId));
        });
        model.Entity<Seat>(e =>
        {
            e.HasKey(s => s.UserId);
            e.HasOne<User>().WithOne().HasForeignKey<Seat>(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.OrganisationId);
        });
        model.Entity<AuditEvent>(e =>
        {
            e.Property(a => a.ActorName).HasMaxLength(200);
            e.Property(a => a.Action).HasMaxLength(60);
            e.Property(a => a.RecordType).HasMaxLength(60);
            e.Property(a => a.Source).HasMaxLength(100);
            e.HasIndex(a => new { a.OrganisationId, a.At });
            e.HasIndex(a => new { a.RecordId, a.At });
            e.HasIndex(a => a.Source);
        });
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RecordChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RecordChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <summary>Adds an event for something that is not a record edit, such as a sign-in.</summary>
    public void Audit(Guid organisationId, string action, string recordType, Guid recordId, object? detail = null) =>
        AuditEvents.Add(new AuditEvent(organisationId, clock.GetUtcNow(), actor.Id, actor.Name, action, recordType, recordId,
            detail is null ? null : JsonSerializer.Serialize(detail), actor.Source));

    /// <summary>
    /// Bumps versions and writes audit events in the same transaction as the change, so neither can be
    /// forgotten by a feature or saved without the other.
    /// </summary>
    private void RecordChanges()
    {
        ChangeTracker.DetectChanges();
        var entries = ChangeTracker.Entries().ToList();
        if (entries.Any(e => e.Entity is AuditEvent or AssetStatusChange && e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("History is append-only.");

        var now = clock.GetUtcNow();
        // Custom field values belong to their asset: editing one is a new version of the asset.
        var assetsWithFieldChanges = entries
            .Where(e => e.Entity is CustomFieldValue && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToLookup(e => ((CustomFieldValue)e.Entity).AssetId);

        foreach (var entry in entries)
        {
            if (entry.Entity is not MutableEntity record) continue;
            var fieldChanges = record is Asset ? assetsWithFieldChanges[record.Id].ToList() : [];
            if (entry.State == EntityState.Unchanged && fieldChanges.Count > 0) entry.State = EntityState.Modified;
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            var isNew = entry.State == EntityState.Added;
            var changes = Describe(entry, isNew);
            foreach (var field in fieldChanges) DescribeField(field, changes);
            if (entry.State == EntityState.Modified && changes.Count == 0) continue;

            record.Touch(now, isNew);
            var action = entry.State switch
            {
                EntityState.Added => "created", EntityState.Deleted => "deleted", _ => "updated",
            };
            AuditEvents.Add(new AuditEvent(record.OrganisationId, now, actor.Id, actor.Name, action,
                entry.Metadata.ClrType.Name, record.Id, JsonSerializer.Serialize(changes), actor.Source));
        }
    }

    private static readonly HashSet<string> NotAudited =
    [
        nameof(Entity.Id), nameof(MutableEntity.OrganisationId), nameof(MutableEntity.Version),
        nameof(MutableEntity.CreatedAt), nameof(MutableEntity.UpdatedAt), nameof(Asset.NormalisedTag),
        nameof(User.NormalisedUserName), nameof(User.FailedSignIns),
    ];

    private static Dictionary<string, object?[]> Describe(EntityEntry entry, bool isNew)
    {
        var changes = new Dictionary<string, object?[]>();
        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (NotAudited.Contains(name)) continue;
            var (before, after) = (isNew ? null : property.OriginalValue, property.CurrentValue);
            // Compared by value because setting a whole entity to Modified flags every property.
            if (property.Metadata.GetValueComparer().Equals(before, after)) continue;
            // The history shows that a password changed, never the hash or the encrypted secret.
            changes[name] = name is nameof(User.PasswordHash) or nameof(ServerSetting.Secret) ? ["(hidden)", "(hidden)"] : [Text(before), Text(after)];
        }
        return changes;
    }

    private static void DescribeField(EntityEntry entry, Dictionary<string, object?[]> changes)
    {
        var display = entry.Property(nameof(CustomFieldValue.Display));
        var before = entry.State == EntityState.Added ? null : display.OriginalValue;
        var after = entry.State == EntityState.Deleted ? null : display.CurrentValue;
        if (!Equals(before, after)) changes[$"field:{((CustomFieldValue)entry.Entity).FieldId}"] = [before, after];
    }

    private static object? Text(object? value) => value is Enum ? value.ToString() : value;

    private static void Reference<TEntity, TTarget>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> entity, string key)
        where TEntity : class where TTarget : class =>
        // Restrict everywhere: deleting a referenced record must fail, and SQL Server rejects multiple cascade paths.
        entity.HasOne(typeof(TTarget)).WithMany().HasForeignKey(key).OnDelete(DeleteBehavior.Restrict);

    private static void Tree<T>(ModelBuilder model) where T : NamedNode => model.Entity<T>(e =>
    {
        e.Property(n => n.Name).HasMaxLength(200);
        e.HasIndex(n => new { n.OrganisationId, n.ParentId, n.Name });
        Reference<T, T>(e, nameof(NamedNode.ParentId));
    });

    /// <summary>Short lists are JSON text, because array columns are not portable.</summary>
    private static void JsonList<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<List<T>> property) =>
        property.HasConversion(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
            v => JsonSerializer.Deserialize<List<T>>(v, JsonSerializerOptions.Default) ?? new List<T>(),
            new ValueComparer<List<T>>(
                (a, b) => (a ?? new List<T>()).SequenceEqual(b ?? new List<T>()),
                v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)),
                v => v.ToList()));

    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(
        v => v.ToUniversalTime(), v => v.ToUniversalTime());
}
