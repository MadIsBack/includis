using Includis.Application;
using Includis.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Includis.Data;

/// <summary>Einstellungen der Datenbank (appsettings: Includis:Database).</summary>
public sealed class DatabaseOptions
{
    /// <summary>„Files“ (Übergang, JSON-Dateien), „SqlServer“, „PostgreSql“ oder „Sqlite“.</summary>
    public string Provider { get; set; } = "Files";

    public string? ConnectionString { get; set; }

    public bool UsesDatabase => !string.Equals(Provider, "Files", StringComparison.OrdinalIgnoreCase);

    public DatabaseProvider Kind => Enum.Parse<DatabaseProvider>(Provider, ignoreCase: true);
}

/// <summary>Erzeugt Datenbankzugang und <see cref="IncludisData"/> auf der Datenbank.</summary>
public static class IncludisDatabase
{
    public static DbContextOptions<IncludisDbContext> Options(DatabaseProvider provider, string connectionString)
    {
        var builder = new DbContextOptionsBuilder<IncludisDbContext>();
        switch (provider)
        {
            case DatabaseProvider.SqlServer:
                // Kompatibilitätsgrad 120 (SQL Server 2014): keine OPENJSON-Abfragen, damit auch gewachsene Kundendatenbanken
                // mit niedrigem Kompatibilitätsgrad funktionieren.
                builder.UseSqlServer(connectionString, o => o.EnableRetryOnFailure().MigrationsAssembly("Includis.Data.SqlServer").UseCompatibilityLevel(120));
                break;
            case DatabaseProvider.PostgreSql:
                builder.UseNpgsql(connectionString, o => o.MigrationsAssembly("Includis.Data.PostgreSql"));
                break;
            case DatabaseProvider.Sqlite:
                builder.UseSqlite(connectionString);
                break;
        }

        // Das EF-Modell hängt von der Datenbank ab (Zeitstempel-Umwandlung); je Datenbank ein eigenes Modell.
        builder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, ProviderModelKey>();
        return builder.Options;
    }

    private sealed class ProviderModelKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), ((IncludisDbContext)context).Provider, designTime);
    }

    public static IDbContextFactory<IncludisDbContext> Factory(DatabaseProvider provider, string connectionString) =>
        new ContextFactory(Options(provider, connectionString), provider);

    /// <summary>Bringt die Datenbank auf den Stand des Programms (Migrationen); SQLite (Tests) wird direkt angelegt.</summary>
    public static void Migrate(IDbContextFactory<IncludisDbContext> contexts)
    {
        using var db = contexts.CreateDbContext();
        if (db.Provider == DatabaseProvider.Sqlite)
        {
            db.Database.EnsureCreated();
        }
        else
        {
            db.Database.Migrate();
        }
    }

    /// <summary>Wie <see cref="Migrate"/>; alter Name.</summary>
    public static void EnsureCreated(IDbContextFactory<IncludisDbContext> contexts) => Migrate(contexts);

    public static IncludisData Data(IDbContextFactory<IncludisDbContext> contexts, TimeProvider time)
    {
        var signals = new EfSignalStore(contexts);
        var data = new IncludisData(new EfRepositoryFactory(contexts, time), signals);

        // Später gebuchte Auftragsereignisse: Schüsse ab diesem Zeitpunkt dem richtigen Auftrag zuordnen.
        data.Changes.Changed += e =>
        {
            switch (e)
            {
                case OrderEvent ev:
                    signals.Relink(ev.MachineId, ev.Timestamp);
                    break;
                case MachineSetup su:
                    signals.Relink(su.MachineId, su.ValidTo ?? su.ValidFrom);
                    break;
                case MaterialState ms:
                    signals.RelinkMaterial(ms.MachineId, ms.ValidFrom);
                    break;
                case MachineMode mo:
                    signals.Relink(mo.MachineId, mo.To ?? mo.From);
                    break;
            }
        };
        return data;
    }

    private sealed class ContextFactory(DbContextOptions<IncludisDbContext> options, DatabaseProvider provider) : IDbContextFactory<IncludisDbContext>
    {
        public IncludisDbContext CreateDbContext() => new(options, provider);
    }
}
