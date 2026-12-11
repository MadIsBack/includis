using System.Reflection;
using System.Text.Json;
using Includis.Application;
using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Includis.Data;

/// <summary>Unterstützte Datenbanken.</summary>
public enum DatabaseProvider
{
    SqlServer,
    PostgreSql,
    Sqlite,
}

/// <summary>
/// Datenbank von INCLUDIS (Zielschema). Jeder Speicher aus <see cref="IncludisData"/> ist eine Tabelle.
/// Listen, die man auswerten will (Gruppenmitglieder, Gültigkeit von Gründen, Rechte, Prozessgrenzen, Chargen
/// eines Materialstands, Schüsse eines Gebindes), stehen in eigenen Tabellen (<see cref="ChildTables"/>); nur
/// Einstellungs-Dokumente (Schichtmodell, Empfänger, Berichtsabos) bleiben JSON. Alle Beziehungen haben
/// Fremdschlüssel. Zeitspannen stehen als Sekunden in Spalten mit Endung „Sec“.
/// Rohdaten liegen in <c>Shot</c>, <c>ProcessValue</c>, <c>MachineState</c>, <c>EnergyReading</c>.
/// </summary>
public sealed class IncludisDbContext(DbContextOptions<IncludisDbContext> options, DatabaseProvider provider) : DbContext(options)
{
    /// <summary>Alle Entitätstypen: jede Eigenschaft <c>IRepository&lt;T&gt;</c> von <see cref="IncludisData"/> und die Systemeinstellungen.</summary>
    public static IReadOnlyList<Type> EntityTypes { get; } =
    [
        typeof(SystemSettings),
        .. typeof(IncludisData).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(IRepository<>))
            .Select(p => p.PropertyType.GetGenericArguments()[0])
            .Distinct(),
    ];

    public DbSet<ShotRow> Shots => Set<ShotRow>();

    public DbSet<ProductionSummaryRow> ProductionSummaries => Set<ProductionSummaryRow>();

    public DbSet<ProcessValueRow> ProcessValues => Set<ProcessValueRow>();

    public DbSet<MachineStateRow> MachineStates => Set<MachineStateRow>();

    public DbSet<EnergyReadingRow> EnergyReadings => Set<EnergyReadingRow>();

    public DatabaseProvider Provider { get; } = provider;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Aufzählungen als Text: lesbar in SQL-Auswertungen, robust gegen Umsortieren.
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);

        // Zeitspannen als Sekunden (SQL Server „time“ reicht nur bis 24 h).
        configurationBuilder.Properties<TimeSpan>().HaveConversion<SecondsConverter>();

        switch (Provider)
        {
            case DatabaseProvider.PostgreSql:
                // PostgreSQL speichert Zeitpunkte nur in UTC.
                configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
                break;
            case DatabaseProvider.Sqlite:
                // SQLite kann DateTimeOffset nicht vergleichen; für Tests als UTC-Ticks.
                configurationBuilder.Properties<DateTimeOffset>().HaveConversion<TicksConverter>();
                configurationBuilder.Properties<decimal>().HaveConversion<double>();
                break;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var type in EntityTypes)
        {
            var entity = modelBuilder.Entity(type);
            entity.ToTable(type == typeof(KpiSlice) ? "ShiftKpi" : type.Name);
            entity.HasKey(nameof(IEntity.Id));
            entity.Property(nameof(IEntity.Id)).ValueGeneratedNever();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.Name != nameof(IEntity.Id)))
            {
                if (ChildTables.Of(type).Any(c => c.Property == property.Name))
                {
                    entity.Ignore(property.Name);
                }
                else if (type == typeof(KpiSlice) && property.Name == nameof(KpiSlice.Result))
                {
                    continue;
                }
                else if (!IsScalar(property.PropertyType))
                {
                    Json(entity, property);
                }
                else if (property.PropertyType == typeof(string) && Length(property.Name) is > 0 and var length)
                {
                    entity.Property(property.Name).HasMaxLength(length);
                }
            }
        }

        // Kennzahlen je Schicht als echte Spalten (Ebene 3), auswertbar mit SQL, Excel, Power BI.
        modelBuilder.Entity<KpiSlice>().ComplexProperty(k => k.Result, c =>
        {
            foreach (var p in typeof(Kpi.MachineKpiResult).GetProperties())
            {
                c.Property(p.Name).HasColumnName(p.PropertyType == typeof(TimeSpan) ? p.Name + "Sec" : p.Name);
            }
        });

        ForeignKeys(modelBuilder);
        Indexes(modelBuilder);
        ChildTables.Configure(modelBuilder);
        RawData(modelBuilder);

        // Spalten für Zeitspannen heißen …Sec.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var p in entityType.GetProperties().Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(TimeSpan)))
            {
                p.SetColumnName(p.Name + "Sec");
            }
        }
    }

    private static int Length(string name) => name switch
    {
        "Number" or "Code" or "PersonnelNumber" or "Unit" or "Language" or "TimeZoneId" => 50,
        "Name" or "Login" or "DisplayName" or "RfidCode" or "Supplier" or "SupplierLot" or "Location" or "Category" or "Operation" or "Channel" => 200,
        "ExternalId" or "DeliveryNote" or "Source" or "SourceKey" or "Email" or "Phone" => 200,
        _ => 0,
    };

    private static void ForeignKeys(ModelBuilder m)
    {
        void Fk<TChild, TParent>(string column, bool cascade = false)
            where TChild : class
            where TParent : class =>
            m.Entity<TChild>().HasOne<TParent>().WithMany().HasForeignKey(column).OnDelete(cascade ? DeleteBehavior.Cascade : DeleteBehavior.Restrict);

        Fk<Machine, Plant>(nameof(Machine.PlantId));
        Fk<Machine, CalendarDefinition>(nameof(Machine.CalendarId));
        Fk<CalendarDefinition, Plant>(nameof(CalendarDefinition.PlantId));
        Fk<MachineGroup, Plant>(nameof(MachineGroup.PlantId));
        Fk<MachineGroup, MachineGroup>(nameof(MachineGroup.ParentId));
        Fk<Tool, Plant>(nameof(Tool.PlantId));
        Fk<Article, Plant>(nameof(Article.PlantId));
        Fk<ProductionOrder, Plant>(nameof(ProductionOrder.PlantId));
        Fk<ProductionOrder, Article>(nameof(ProductionOrder.ArticleId));
        Fk<ProductionOrder, Machine>(nameof(ProductionOrder.MachineId));
        Fk<ProductionOrder, Tool>(nameof(ProductionOrder.ToolId));
        Fk<OrderEvent, ProductionOrder>(nameof(OrderEvent.OrderId));
        Fk<OrderEvent, Machine>(nameof(OrderEvent.MachineId));
        Fk<OrderEvent, User>(nameof(OrderEvent.UserId));
        Fk<ScrapBooking, ProductionOrder>(nameof(ScrapBooking.OrderId));
        Fk<ScrapBooking, Machine>(nameof(ScrapBooking.MachineId));
        Fk<ScrapBooking, ScrapReason>(nameof(ScrapBooking.ReasonId));
        Fk<ScrapBooking, User>(nameof(ScrapBooking.UserId));
        Fk<ProductionBooking, ProductionOrder>(nameof(ProductionBooking.OrderId));
        Fk<ProductionBooking, Machine>(nameof(ProductionBooking.MachineId));
        Fk<ProductionBooking, User>(nameof(ProductionBooking.UserId));
        Fk<DowntimeAssignment, Machine>(nameof(DowntimeAssignment.MachineId));
        Fk<DowntimeAssignment, DowntimeReason>(nameof(DowntimeAssignment.ReasonId));
        Fk<DowntimeAssignment, User>(nameof(DowntimeAssignment.UserId));
        Fk<ProcessChannel, Machine>(nameof(ProcessChannel.MachineId), cascade: true);
        Fk<ShopfloorTask, Machine>(nameof(ShopfloorTask.MachineId));
        Fk<MaintenancePlan, Machine>(nameof(MaintenancePlan.MachineId), cascade: true);
        Fk<ProductionSpec, Article>(nameof(ProductionSpec.ArticleId));
        Fk<ProductionSpec, Tool>(nameof(ProductionSpec.ToolId));
        Fk<ProductionSpec, Machine>(nameof(ProductionSpec.MachineId));
        Fk<ProductionSpec, MachineGroup>(nameof(ProductionSpec.GroupId));
        Fk<RoleAssignment, User>(nameof(RoleAssignment.UserId), cascade: true);
        Fk<RoleAssignment, Role>(nameof(RoleAssignment.RoleId), cascade: true);
        Fk<ErpFeedback, ProductionOrder>(nameof(ErpFeedback.OrderId), cascade: true);
        Fk<WorkDocument, Article>(nameof(WorkDocument.ArticleId));
        Fk<MaterialDelivery, Plant>(nameof(MaterialDelivery.PlantId));
        Fk<MaterialLot, Material>(nameof(MaterialLot.MaterialId));
        Fk<MaterialLot, MaterialDelivery>(nameof(MaterialLot.DeliveryId));
        Fk<MaterialLot, Plant>(nameof(MaterialLot.PlantId));
        Fk<FeedPoint, Plant>(nameof(FeedPoint.PlantId));
        Fk<FeedPoint, FeedPoint>(nameof(FeedPoint.FeedsId));
        Fk<FeedPoint, Machine>(nameof(FeedPoint.MachineId));
        Fk<LotFilling, MaterialLot>(nameof(LotFilling.LotId));
        Fk<LotFilling, FeedPoint>(nameof(LotFilling.FeedPointId));
        Fk<MaterialState, Machine>(nameof(MaterialState.MachineId));
        Fk<MachineSetup, Machine>(nameof(MachineSetup.MachineId));
        Fk<ToolReset, Tool>(nameof(ToolReset.ToolId));
        Fk<MachineMode, Machine>(nameof(MachineMode.MachineId));
        Fk<MachineMode, ProductionOrder>(nameof(MachineMode.OrderId));
        Fk<MachineMode, DowntimeReason>(nameof(MachineMode.ReasonId));
        Fk<Container, ProductionOrder>(nameof(Container.OrderId));
        Fk<Container, Article>(nameof(Container.ArticleId));
        Fk<KpiSlice, Machine>(nameof(KpiSlice.MachineId), cascade: true);
        Fk<KpiSlice, ProductionOrder>(nameof(KpiSlice.OrderId));
    }

    private static void Indexes(ModelBuilder m)
    {
        m.Entity<Plant>().HasIndex(e => e.Code).IsUnique();
        m.Entity<Machine>().HasIndex(e => new { e.PlantId, e.Number }).IsUnique();
        m.Entity<Article>().HasIndex(e => new { e.PlantId, e.Number }).IsUnique();
        m.Entity<Tool>().HasIndex(e => new { e.PlantId, e.Number }).IsUnique();
        m.Entity<User>().HasIndex(e => e.Login).IsUnique();
        m.Entity<User>().HasIndex(e => e.PersonnelNumber);
        m.Entity<User>().HasIndex(e => e.RfidCode);
        m.Entity<Material>().HasIndex(e => e.Number).IsUnique();
        m.Entity<OrderEvent>().HasIndex(e => new { e.MachineId, e.Timestamp });
        m.Entity<DowntimeAssignment>().HasIndex(e => new { e.MachineId, e.Start });
        m.Entity<ScrapBooking>().HasIndex(e => new { e.MachineId, e.Timestamp });
        m.Entity<ProductionBooking>().HasIndex(e => new { e.MachineId, e.Timestamp });
        m.Entity<ProductionOrder>().HasIndex(e => new { e.PlantId, e.Number });
        m.Entity<MaterialLot>().HasIndex(e => new { e.PlantId, e.Number }).IsUnique();
        m.Entity<MaterialDelivery>().HasIndex(e => new { e.PlantId, e.ExternalId });
        m.Entity<NotificationLogEntry>().HasIndex(e => e.Timestamp);
        m.Entity<KpiSlice>().HasIndex(e => new { e.MachineId, e.OrderId, e.Start });
        m.Entity<MaterialState>().HasIndex(e => new { e.MachineId, e.ValidFrom });
        m.Entity<Container>().HasIndex(e => e.Number).IsUnique();
        m.Entity<LotFilling>().HasIndex(e => new { e.FeedPointId, e.Timestamp });
        m.Entity<MachineSetup>().HasIndex(e => new { e.MachineId, e.ValidFrom });
        m.Entity<MachineMode>().HasIndex(e => new { e.MachineId, e.From });
    }

    /// <summary>Ebene 1: Rohdaten je Schuss, Zustand, Prozess- und Energiewerte.</summary>
    private static void RawData(ModelBuilder m)
    {
        var shot = m.Entity<ShotRow>();
        shot.ToTable("Shot");
        shot.HasKey(s => s.Id);
        shot.HasIndex(s => new { s.MachineId, s.Timestamp });
        shot.HasIndex(s => s.SetupId);
        shot.HasOne<Machine>().WithMany().HasForeignKey(s => s.MachineId).OnDelete(DeleteBehavior.Restrict);
        shot.HasOne<MachineSetup>().WithMany().HasForeignKey(s => s.SetupId).OnDelete(DeleteBehavior.Restrict);
        shot.HasOne<MaterialState>().WithMany().HasForeignKey(s => s.MaterialStateId).OnDelete(DeleteBehavior.Restrict);

        var summary = m.Entity<ProductionSummaryRow>();
        summary.ToTable("ProductionSummary");
        summary.HasKey(x => x.Id);
        summary.HasIndex(x => new { x.MachineId, x.PeriodStart });
        summary.HasIndex(x => new { x.OrderId, x.PeriodStart });
        summary.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineId).OnDelete(DeleteBehavior.Restrict);
        summary.HasOne<ProductionOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        summary.HasOne<MachineSetup>().WithMany().HasForeignKey(x => x.SetupId).OnDelete(DeleteBehavior.Restrict);

        var process = m.Entity<ProcessValueRow>();
        process.ToTable("ProcessValue");
        process.HasKey(p => p.Id);
        process.Property(p => p.Channel).HasMaxLength(200);
        process.HasIndex(p => new { p.MachineId, p.Timestamp });
        process.HasIndex(p => p.ShotId);
        process.HasOne<Machine>().WithMany().HasForeignKey(p => p.MachineId).OnDelete(DeleteBehavior.Restrict);
        process.HasOne<ShotRow>().WithMany().HasForeignKey(p => p.ShotId).OnDelete(DeleteBehavior.Restrict);

        var state = m.Entity<MachineStateRow>();
        state.ToTable("MachineState");
        state.HasKey(s => s.Id);
        state.HasIndex(s => new { s.MachineId, s.Timestamp });
        state.HasOne<Machine>().WithMany().HasForeignKey(s => s.MachineId).OnDelete(DeleteBehavior.Restrict);

        var energy = m.Entity<EnergyReadingRow>();
        energy.ToTable("EnergyReading");
        energy.HasKey(e => e.Id);
        energy.Property(e => e.Channel).HasMaxLength(200);
        energy.HasIndex(e => new { e.MachineId, e.Timestamp });
        energy.HasOne<Machine>().WithMany().HasForeignKey(e => e.MachineId).OnDelete(DeleteBehavior.Restrict);
    }

    private static bool IsScalar(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid)
            || t == typeof(DateTimeOffset) || t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan)
            || t == typeof(byte[]);
    }

    private static readonly MethodInfo JsonMethod = typeof(IncludisDbContext).GetMethod(nameof(JsonTyped), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static void Json(EntityTypeBuilder entity, PropertyInfo property) =>
        JsonMethod.MakeGenericMethod(property.PropertyType).Invoke(null, [entity, property.Name]);

    private static void JsonTyped<T>(EntityTypeBuilder entity, string name)
    {
        var converter = new ValueConverter<T, string>(
            v => JsonSerializer.Serialize(v, StorageJsonOptions.Options),
            s => JsonSerializer.Deserialize<T>(s, StorageJsonOptions.Options)!);
        var comparer = new ValueComparer<T>(
            (a, b) => JsonSerializer.Serialize(a, StorageJsonOptions.Options) == JsonSerializer.Serialize(b, StorageJsonOptions.Options),
            v => v == null ? 0 : JsonSerializer.Serialize(v, StorageJsonOptions.Options).GetHashCode(),
            v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, StorageJsonOptions.Options), StorageJsonOptions.Options)!);
        entity.Property<T>(name).HasConversion(converter, comparer);
    }

    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(v => v.ToUniversalTime(), v => v);

    private sealed class TicksConverter() : ValueConverter<DateTimeOffset, long>(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));

    private sealed class SecondsConverter() : ValueConverter<TimeSpan, double>(v => v.TotalSeconds, v => TimeSpan.FromSeconds(v));
}

/// <summary>JSON für Spalten mit Einstellungs-Dokumenten.</summary>
public static class StorageJsonOptions
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}

/// <summary>Schuss (Takt) mit Auftrag, Werkzeug, Materialstand und laufender Nummer je Arbeitsplatz.</summary>
public sealed class ShotRow
{
    public long Id { get; set; }

    public Guid MachineId { get; set; }

    /// <summary>Rüstzustand beim Schuss: Werkzeuge und je Auftrag die Kavitäten. <c>null</c> = nichts gerüstet bzw. Altdaten.</summary>
    public Guid? SetupId { get; set; }

    public Guid? MaterialStateId { get; set; }

    public long ShotNumber { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public double? CycleTimeSec { get; set; }

    public int Strokes { get; set; }
}

/// <summary>Art eines Verdichtungsabschnitts: Auftragsstatus bzw. Betriebsart.</summary>
public enum SummaryKind
{
    Production,
    Setup,
    Interrupted,
    Teardown,
    Optimization,
    Sampling,
    NoOrder,
}

/// <summary>
/// Ebene 2: verdichtete Produktion je Arbeitsplatz, Auftrag, Rüstzustand, Auftragsstatus und Viertelstunde. Auswertungen
/// lesen hier statt in den einzelnen Schüssen.
/// </summary>
public sealed class ProductionSummaryRow
{
    public long Id { get; set; }

    public Guid MachineId { get; set; }

    /// <summary>Auftrag; <c>null</c> beim Mustern ohne Auftrag und bei Hüben ohne Auftrag.</summary>
    public Guid? OrderId { get; set; }

    public Guid? SetupId { get; set; }

    public SummaryKind Kind { get; set; }

    /// <summary>Beginn des Abschnitts (UTC). Abschnitte enden an Viertelstunden, Auftrags-, Rüst- und Schichtwechseln.</summary>
    public DateTimeOffset PeriodStart { get; set; }

    public DateTimeOffset PeriodEnd { get; set; }

    public long Strokes { get; set; }

    /// <summary>Teile = Σ Hübe × Kavitäten des Auftrags.</summary>
    public long Parts { get; set; }

    public int Cavities { get; set; }

    public double? CycleTimeAvgSec { get; set; }

    public double? CycleTimeMinSec { get; set; }

    public double? CycleTimeMaxSec { get; set; }

    /// <summary>Anzahl Schüsse mit Taktzeit (für den Mittelwert).</summary>
    public int CycleCount { get; set; }
}

/// <summary>Prozesswert eines Kanals, wenn möglich einem Schuss zugeordnet.</summary>
public sealed class ProcessValueRow
{
    public long Id { get; set; }

    public long? ShotId { get; set; }

    public Guid MachineId { get; set; }

    public string Channel { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }

    public double Value { get; set; }
}

/// <summary>Wechsel des Signals „Maschine läuft“.</summary>
public sealed class MachineStateRow
{
    public long Id { get; set; }

    public Guid MachineId { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public bool Running { get; set; }
}

/// <summary>Zählerstand eines Energiekanals.</summary>
public sealed class EnergyReadingRow
{
    public long Id { get; set; }

    public Guid MachineId { get; set; }

    public string Channel { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }

    public double Value { get; set; }
}
