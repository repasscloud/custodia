using System.Linq.Expressions;
using Custodia.Api.Access;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Structure;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Structure;

/// <summary>Reference records: locations, departments, categories, suppliers, people, statuses and custom fields.</summary>
public static class StructureEndpoints
{
    public static void MapStructure(this IEndpointRouteBuilder app)
    {
        Nodes<Location>(app, "locations", (org, i) => new Location(org, i.Name, Kind(i), i.ParentId), (l, i) => l.Kind = Kind(i), l => l.Kind.ToString());
        Nodes<Department>(app, "departments", (org, i) => new Department(org, i.Name, i.ParentId));
        Nodes<AssetCategory>(app, "categories", (org, i) => new AssetCategory(org, i.Name, i.ParentId));
        Nodes<Supplier>(app, "suppliers", (org, i) => i.ParentId is null ? new Supplier(org, i.Name)
            : throw new DomainException("Suppliers have no parent.", "ParentId"));

        Records<AssetStatus, StatusDto, StatusInput>(app, "statuses", Permissions.FieldsWrite,
            q => q.OrderBy(s => s.SortOrder).ThenBy(s => s.Name),
            s => new StatusDto(s.Id, s.Version, s.Name, s.Kind.ToString(), s.SortOrder, s.IsActive),
            (org, i) => new AssetStatus(org, i.Name, AssetWriter.ParseEnum<StatusKind>(i.Kind, "Kind"), i.SortOrder),
            (s, i, _, _) =>
            {
                s.Rename(i.Name);
                (s.Kind, s.SortOrder, s.IsActive) = (AssetWriter.ParseEnum<StatusKind>(i.Kind, "Kind"), i.SortOrder, i.IsActive);
                return Task.CompletedTask;
            });

        Records<CustomFieldDefinition, CustomFieldDto, CustomFieldInput>(app, "custom-fields", Permissions.FieldsWrite,
            q => q.OrderBy(f => f.SortOrder).ThenBy(f => f.Name),
            f => new CustomFieldDto(f.Id, f.Version, f.Name, f.Type.ToString(), f.CategoryId, f.Options, f.IsRequired, f.IsUnique,
                f.IsSearchable, f.IsFilterable, f.IsActive, f.SortOrder),
            (org, i) => new CustomFieldDefinition(org, i.CategoryId, i.Name, AssetWriter.ParseEnum<CustomFieldType>(i.Type, "Type"), i.Options),
            UpdateField);

        MapPeople(app);
        MapFieldSets(app);
    }

    private static void MapFieldSets(IEndpointRouteBuilder app)
    {
        var sets = app.MapGroup("/api/field-sets").WithTags("Structure").Requires(Permissions.StructureWrite).Requires(Permissions.FieldsWrite);
        sets.MapGet("/", async (CustodiaDbContext db, CurrentUserContext current, CancellationToken ct) =>
        {
            var result = new List<FieldSetDto>();
            foreach (var set in FieldSets.All)
                result.Add(new(set.Id, set.Name, set.Description, (await FieldSets.PlanAsync(db, current.OrganisationId, set, add: false, ct))
                    .Select(c => new FieldSetCategoryDto(c.Name, c.IsNew, c.Fields.Select(f => new FieldSetFieldDto(f.Field.Name, f.Field.Type.ToString(), f.IsNew)).ToList())).ToList()));
            return result;
        });
        sets.MapPost("/{id}", async (string id, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct) =>
        {
            var set = FieldSets.All.FirstOrDefault(s => s.Id == id) ?? throw ApiException.NotFound("Field set");
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Holds the organisation's row, so two people adding sets at once cannot both create the same category.
            await db.Organisations.Where(o => o.Id == current.OrganisationId).ExecuteUpdateAsync(o => o.SetProperty(x => x.Name, x => x.Name), ct);
            var added = await FieldSets.PlanAsync(db, current.OrganisationId, set, add: true, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new FieldSetResult(added.Count(c => c.IsNew), added.Sum(c => c.Fields.Count(f => f.IsNew)));
        });
    }

    private static LocationKind Kind(NodeInput input) => AssetWriter.ParseEnum<LocationKind>(input.Kind ?? nameof(LocationKind.Other), "Kind");

    private static async Task UpdateField(CustomFieldDefinition field, CustomFieldInput input, CustodiaDbContext db, CancellationToken ct)
    {
        var isNew = db.Entry(field).State == EntityState.Added;
        if (AssetWriter.ParseEnum<CustomFieldType>(input.Type, "Type") != field.Type)
            throw new DomainException("The type of a field cannot be changed.", "Type");
        if (input.CategoryId != field.CategoryId) throw new DomainException("The category of a field cannot be changed.", "CategoryId");
        if (!isNew && input.IsUnique && !field.IsUnique && await db.CustomFieldValues.AnyAsync(v => v.FieldId == field.Id, ct))
            throw new DomainException("A field that already has values cannot be made unique.", "IsUnique");
        if (!isNew && !input.IsUnique && field.IsUnique)
            await db.CustomFieldValues.Where(v => v.FieldId == field.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.UniqueKey, (string?)null), ct);
        field.Rename(input.Name);
        field.SetOptions(input.Options ?? []);
        (field.IsRequired, field.IsUnique, field.IsSearchable, field.IsFilterable, field.IsActive, field.SortOrder) =
            (input.IsRequired, input.IsUnique, input.IsSearchable, input.IsFilterable, input.IsActive, input.SortOrder);
    }

    private static void Nodes<T>(IEndpointRouteBuilder app, string route, Func<Guid, NodeInput, T> create,
        Action<T, NodeInput>? update = null, Func<T, string>? kind = null) where T : NamedNode =>
        Records<T, NodeDto, NodeInput>(app, route, Permissions.StructureWrite, q => q.OrderBy(n => n.Name),
            n => new NodeDto(n.Id, n.Version, n.Name, n.ParentId, n.IsActive, kind?.Invoke(n)), create,
            async (n, i, db, ct) =>
            {
                await db.CheckParentAsync<T>(n.Id, i.ParentId, ct);
                n.Rename(i.Name);
                (n.ParentId, n.IsActive) = (i.ParentId, i.IsActive);
                update?.Invoke(n, i);
            });

    private static void Records<T, TDto, TInput>(IEndpointRouteBuilder app, string route, string writePermission,
        Func<IQueryable<T>, IOrderedQueryable<T>> order, Func<T, TDto> map, Func<Guid, TInput, T> create,
        Func<T, TInput, CustodiaDbContext, CancellationToken, Task> update) where T : MutableEntity where TInput : class
    {
        var group = app.MapGroup($"/api/{route}").WithTags("Structure");
        group.MapGet("/", async (CustodiaDbContext db, CancellationToken ct) =>
            (await order(db.Set<T>().AsNoTracking()).ToListAsync(ct)).Select(map)).Requires(Permissions.StructureRead);
        group.MapPost("/", async (TInput input, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct) =>
        {
            var record = create(current.OrganisationId, input);
            db.Add(record);
            await update(record, input, db, ct);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/{route}/{record.Id}", map(record));
        }).Requires(writePermission);
        group.MapPut("/{id:guid}", async (Guid id, TInput input, HttpRequest http, CustodiaDbContext db, CancellationToken ct) =>
        {
            // The transaction also covers bulk statements that an update may run beside SaveChanges.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var record = await Find<T>(db, id, ct);
            http.RequireMatch(record);
            await update(record, input, db, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(map(record));
        }).Requires(writePermission);
        // Fails with "in_use" while anything refers to the record; mark it inactive instead.
        group.MapDelete("/{id:guid}", async (Guid id, HttpRequest http, CustodiaDbContext db, CancellationToken ct) =>
        {
            var record = await Find<T>(db, id, ct);
            http.RequireMatch(record);
            db.Remove(record);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Requires(writePermission);
    }

    private static async Task<T> Find<T>(CustodiaDbContext db, Guid id, CancellationToken ct) where T : MutableEntity =>
        await db.Set<T>().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw ApiException.NotFound("Record");

    private static void MapPeople(IEndpointRouteBuilder app)
    {
        Expression<Func<Person, PersonDto>> map = p => new PersonDto(p.Id, p.Version, p.Name, p.Email, p.ExternalId, p.DepartmentId, p.IsActive, p.DirectoryId != null);
        var people = app.MapGroup("/api/people").WithTags("People");

        // Paged, because a university may have tens of thousands of people.
        people.MapGet("/", async (CustodiaDbContext db, CancellationToken ct, string? search = null, bool includeInactive = false, int page = 1, int pageSize = 50) =>
        {
            (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, AssetReader.MaxPageSize));
            var query = db.People.AsNoTracking().Where(p => includeInactive || p.IsActive);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToUpperInvariant();
                query = query.Where(p => p.Name.ToUpper().Contains(s) || (p.Email != null && p.Email.ToUpper().Contains(s)) ||
                    (p.ExternalId != null && p.ExternalId.ToUpper().Contains(s)));
            }
            return new Page<PersonDto>(await query.OrderBy(p => p.Name).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize)
                .Select(map).ToListAsync(ct), await query.CountAsync(ct), page, pageSize);
        }).Requires(Permissions.StructureRead);

        people.MapPost("/", async (PersonInput input, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct) =>
        {
            var person = new Person(current.OrganisationId, input.Name) { IsActive = input.IsActive };
            person.Update(input.Name, input.Email, input.ExternalId, input.DepartmentId);
            db.Add(person);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/people/{person.Id}", map.Compile()(person));
        }).Requires(Permissions.StructureWrite);

        people.MapPut("/{id:guid}", async (Guid id, PersonInput input, HttpRequest http, CustodiaDbContext db, CancellationToken ct) =>
        {
            var person = await Find<Person>(db, id, ct);
            http.RequireMatch(person);
            person.Update(input.Name, input.Email, input.ExternalId, input.DepartmentId);
            person.IsActive = input.IsActive;
            await db.SaveChangesAsync(ct);
            return Results.Ok(map.Compile()(person));
        }).Requires(Permissions.StructureWrite);
    }
}
