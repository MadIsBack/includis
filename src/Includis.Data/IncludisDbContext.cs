using System.Reflection;
using System.Text.Json;
using Includis.Application;
using Includis.Core.Domain;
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

/// <summary>Rohsignal als Tabellenzeile (Ebene 1 der Datenhaltung).</summary>
public sealed class SignalRow
{
    public long Id { get; set; }

    public Guid MachineId { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public SignalKind Kind { get; set; }

    public double Value { get; set; }

    public string? Channel { get; set; }
}

/// <summary>
/// Datenbank von INCLUDIS. Jeder Speicher aus <see cref="IncludisData"/> wird eine Tabelle (Name = Typname).
/// Einfache Eigenschaften werden Spalten; Listen und verschachtelte Werte (z. B. Prozessgrenzen, Empfänger)
/// werden als JSON in einer Textspalte gespeichert. Große Tabellen bekommen Indizes für die üblichen Abfragen.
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

    public DbSet<SignalRow> Signals => Set<SignalRow>();

    public DatabaseProvider Provider { get; } = provider;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Aufzählungen als Text: lesbar in SQL-Auswertungen, robust gegen Umsortieren.
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);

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
            entity.ToTable(type.Name);
            entity.HasKey(nameof(IEntity.Id));
            entity.Property(nameof(IEntity.Id)).ValueGeneratedNever();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.Name != nameof(IEntity.Id)))
            {
                if (!IsScalar(property.PropertyType))
                {
                    Json(entity, property);
                }
            }
        }

        // Indizes für die großen Tabellen (Abfragen immer nach Auftrag oder Arbeitsplatz + Zeitraum).
        modelBuilder.Entity<OrderEvent>().HasIndex(e => e.OrderId);
        modelBuilder.Entity<OrderEvent>().HasIndex(e => new { e.MachineId, e.Timestamp });
        modelBuilder.Entity<DowntimeAssignment>().HasIndex(e => new { e.MachineId, e.Start });
        modelBuilder.Entity<ScrapBooking>().HasIndex(e => e.OrderId);
        modelBuilder.Entity<ScrapBooking>().HasIndex(e => new { e.MachineId, e.Timestamp });
        modelBuilder.Entity<ProductionBooking>().HasIndex(e => e.OrderId);
        modelBuilder.Entity<ProductionBooking>().HasIndex(e => new { e.MachineId, e.Timestamp });
        modelBuilder.Entity<ProductionOrder>().Property(e => e.Number).HasMaxLength(100);
        modelBuilder.Entity<ProductionOrder>().HasIndex(e => e.Number);
        modelBuilder.Entity<MaterialLot>().Property(e => e.Number).HasMaxLength(100);
        modelBuilder.Entity<MaterialLot>().HasIndex(e => new { e.PlantId, e.Number }).IsUnique();
        modelBuilder.Entity<MaterialDelivery>().Property(e => e.ExternalId).HasMaxLength(200);
        modelBuilder.Entity<MaterialDelivery>().HasIndex(e => new { e.PlantId, e.ExternalId });
        modelBuilder.Entity<NotificationLogEntry>().HasIndex(e => e.Timestamp);
        modelBuilder.Entity<KpiSlice>().HasIndex(e => new { e.MachineId, e.OrderId, e.Start });

        var signals = modelBuilder.Entity<SignalRow>();
        signals.ToTable("Signal");
        signals.HasKey(s => s.Id);
        signals.Property(s => s.Channel).HasMaxLength(100);
        signals.HasIndex(s => new { s.MachineId, s.Timestamp });
        signals.HasIndex(s => new { s.MachineId, s.Kind, s.Timestamp });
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
}

/// <summary>JSON für Spalten mit Listen und verschachtelten Werten.</summary>
public static class StorageJsonOptions
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
