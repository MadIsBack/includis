using System.Collections;
using System.Reflection;
using Includis.Core.Domain;
using Includis.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Includis.Data;

/// <summary>
/// Eine Liste in einem Datensatz, die als eigene Tabelle gespeichert wird (z. B. Mitglieder einer Gruppe).
/// Einfache Listen (Guid, Text): Schlüssel = Besitzer + Wert. Listen von Datensätzen: Schlüssel = Besitzer + Position,
/// je Feld eine Spalte.
/// </summary>
public sealed record ChildTable(Type Owner, string Property, string Table, string OwnerColumn, Type Element)
{
    /// <summary>Spalte des Werts bei einfachen Listen.</summary>
    public string? ValueColumn { get; init; }

    /// <summary>Fremdschlüssel aus Spalten auf andere Tabellen.</summary>
    public IReadOnlyDictionary<string, Type> References { get; init; } = new Dictionary<string, Type>();

    public bool IsScalar => Element == typeof(Guid) || Element == typeof(string);

    public PropertyInfo OwnerProperty => Owner.GetProperty(Property)!;

    /// <summary>Spalten (außer Besitzer) mit ihren Typen.</summary>
    public IReadOnlyList<(string Name, Type Type)> Columns =>
        IsScalar ? [(ValueColumn!, Element)] : [.. Element.GetProperties().Select(p => (p.Name, p.PropertyType))];
}

/// <summary>Alle Listen, die als Tabellen gespeichert werden.</summary>
public static class ChildTables
{
    public static IReadOnlyList<ChildTable> All { get; } =
    [
        new(typeof(MachineGroup), nameof(MachineGroup.MachineIds), "MachineGroupMember", "GroupId", typeof(Guid))
            { ValueColumn = "MachineId", References = new Dictionary<string, Type> { ["MachineId"] = typeof(Machine) } },
        new(typeof(DowntimeReason), nameof(DowntimeReason.MachineIds), "DowntimeReasonMachine", "ReasonId", typeof(Guid))
            { ValueColumn = "MachineId", References = new Dictionary<string, Type> { ["MachineId"] = typeof(Machine) } },
        new(typeof(DowntimeReason), nameof(DowntimeReason.GroupIds), "DowntimeReasonGroup", "ReasonId", typeof(Guid))
            { ValueColumn = "GroupId", References = new Dictionary<string, Type> { ["GroupId"] = typeof(MachineGroup) } },
        new(typeof(ScrapReason), nameof(ScrapReason.MachineIds), "ScrapReasonMachine", "ReasonId", typeof(Guid))
            { ValueColumn = "MachineId", References = new Dictionary<string, Type> { ["MachineId"] = typeof(Machine) } },
        new(typeof(ScrapReason), nameof(ScrapReason.GroupIds), "ScrapReasonGroup", "ReasonId", typeof(Guid))
            { ValueColumn = "GroupId", References = new Dictionary<string, Type> { ["GroupId"] = typeof(MachineGroup) } },
        new(typeof(Role), nameof(Role.Activities), "RoleActivity", "RoleId", typeof(string)) { ValueColumn = "Activity" },
        new(typeof(RoleAssignment), nameof(RoleAssignment.PlantIds), "RoleAssignmentPlant", "AssignmentId", typeof(Guid))
            { ValueColumn = "PlantId", References = new Dictionary<string, Type> { ["PlantId"] = typeof(Plant) } },
        new(typeof(ProductionSpec), nameof(ProductionSpec.ProcessLimits), "SpecProcessLimit", "SpecId", typeof(ProcessLimit)),
        new(typeof(MaterialState), nameof(MaterialState.Lots), "MaterialStateLot", "StateId", typeof(MaterialStateLot))
            { References = new Dictionary<string, Type> { [nameof(MaterialStateLot.LotId)] = typeof(MaterialLot) } },
        new(typeof(Container), nameof(Container.Shots), "ContainerShot", "ContainerId", typeof(ShotRange))
            { References = new Dictionary<string, Type> { [nameof(ShotRange.MachineId)] = typeof(Machine) } },
        new(typeof(Tool), nameof(Tool.Cavities), "ToolCavity", "ToolId", typeof(ToolCavity))
            { References = new Dictionary<string, Type> { [nameof(ToolCavity.ArticleId)] = typeof(Article) } },
        new(typeof(Article), nameof(Article.Materials), "ArticleMaterial", "ArticleId", typeof(MaterialLine))
            { References = new Dictionary<string, Type> { [nameof(MaterialLine.MaterialId)] = typeof(Material) } },
        new(typeof(Article), nameof(Article.Operations), "ArticleOperation", "ArticleId", typeof(ArticleOperation))
            { References = new Dictionary<string, Type> { [nameof(ArticleOperation.MachineId)] = typeof(Machine) } },
        new(typeof(ProductionOrder), nameof(ProductionOrder.Materials), "OrderMaterial", "OrderId", typeof(MaterialLine))
            { References = new Dictionary<string, Type> { [nameof(MaterialLine.MaterialId)] = typeof(Material) } },
        new(typeof(ProductionOrder), nameof(ProductionOrder.ExtraToolIds), "OrderTool", "OrderId", typeof(Guid))
            { ValueColumn = "ToolId", References = new Dictionary<string, Type> { ["ToolId"] = typeof(Tool) } },
        new(typeof(MachineSetup), nameof(MachineSetup.ToolIds), "SetupTool", "SetupId", typeof(Guid))
            { ValueColumn = "ToolId", References = new Dictionary<string, Type> { ["ToolId"] = typeof(Tool) } },
        new(typeof(MachineSetup), nameof(MachineSetup.Outputs), "SetupOutput", "SetupId", typeof(SetupOutput))
            {
                References = new Dictionary<string, Type>
                {
                    [nameof(SetupOutput.OrderId)] = typeof(ProductionOrder),
                    [nameof(SetupOutput.ToolId)] = typeof(Tool),
                },
            },
    ];

    public static IEnumerable<ChildTable> Of(Type owner) => All.Where(c => c.Owner == owner);

    public static void Configure(ModelBuilder model)
    {
        foreach (var c in All)
        {
            model.SharedTypeEntity<Dictionary<string, object>>(c.Table, b =>
            {
                b.ToTable(c.Table);
                b.IndexerProperty<Guid>(c.OwnerColumn);
                foreach (var (name, type) in c.Columns)
                {
                    var p = b.IndexerProperty(type, name);
                    if (type == typeof(string))
                    {
                        p.HasMaxLength(200);
                    }
                    else if (type == typeof(decimal))
                    {
                        p.HasPrecision(18, 6);
                    }
                }

                if (c.IsScalar)
                {
                    b.HasKey(c.OwnerColumn, c.ValueColumn!);
                }
                else
                {
                    b.IndexerProperty<int>("Position");
                    b.HasKey(c.OwnerColumn, "Position");
                }

                b.HasOne(c.Owner).WithMany().HasForeignKey(c.OwnerColumn).OnDelete(DeleteBehavior.Cascade);
                foreach (var (column, target) in c.References)
                {
                    // Gruppen und Maschinen: Zuordnung verschwindet mit dem Ziel; alles andere bleibt geschützt.
                    var cascade = c.IsScalar && target != typeof(Plant) && target != typeof(Tool);
                    b.HasOne(target).WithMany().HasForeignKey(column).OnDelete(cascade ? DeleteBehavior.Cascade : DeleteBehavior.Restrict);
                }
            });
        }
    }

    /// <summary>Listen aus den Kindtabellen in geladene Datensätze eintragen.</summary>
    public static void Fill<T>(DbContext db, IReadOnlyCollection<T> owners)
        where T : class, IEntity
    {
        if (owners.Count == 0)
        {
            return;
        }

        foreach (var c in Of(typeof(T)))
        {
            var ids = owners.Select(o => o.Id).ToList();
            var query = db.Set<Dictionary<string, object>>(c.Table).AsNoTracking();
            var rows = (owners.Count > 200 ? query : query.Where(d => ids.Contains(EF.Property<Guid>(d, c.OwnerColumn)))).ToList();
            var byOwner = rows.GroupBy(r => (Guid)r[c.OwnerColumn]).ToDictionary(g => g.Key, g => c.IsScalar ? g.ToList() : [.. g.OrderBy(r => (int)r["Position"])]);
            foreach (var owner in owners)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(c.Element))!;
                foreach (var row in byOwner.GetValueOrDefault(owner.Id) ?? [])
                {
                    list.Add(c.IsScalar ? row[c.ValueColumn!] : Build(c.Element, row));
                }

                c.OwnerProperty.SetValue(owner, list);
            }
        }
    }

    /// <summary>Kindzeilen eines Datensatzes ersetzen (im selben DbContext, vor SaveChanges).</summary>
    public static void Replace<T>(DbContext db, T owner, bool isNew)
        where T : class, IEntity
    {
        foreach (var c in Of(typeof(T)))
        {
            var set = db.Set<Dictionary<string, object>>(c.Table);
            if (!isNew)
            {
                set.Where(d => EF.Property<Guid>(d, c.OwnerColumn) == owner.Id).ExecuteDelete();
            }

            var position = 0;
            foreach (var item in (IEnumerable?)c.OwnerProperty.GetValue(owner) ?? Array.Empty<object>())
            {
                var row = new Dictionary<string, object> { [c.OwnerColumn] = owner.Id };
                if (c.IsScalar)
                {
                    row[c.ValueColumn!] = item;
                }
                else
                {
                    row["Position"] = position++;
                    foreach (var p in c.Element.GetProperties())
                    {
                        row[p.Name] = p.GetValue(item)!;
                    }
                }

                set.Add(row);
            }
        }
    }

    private static object Build(Type element, Dictionary<string, object> row)
    {
        var ctor = element.GetConstructors().OrderByDescending(k => k.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => Value(row.GetValueOrDefault(p.Name!), p.ParameterType)).ToArray();
        var item = ctor.Invoke(args);
        foreach (var p in element.GetProperties().Where(p => p.CanWrite && ctor.GetParameters().All(a => a.Name != p.Name)))
        {
            p.SetValue(item, Value(row.GetValueOrDefault(p.Name), p.PropertyType));
        }

        return item;
    }

    private static object? Value(object? value, Type type) =>
        value is null or DBNull ? null : type.IsEnum ? Enum.Parse(type, value.ToString()!) : value;
}
