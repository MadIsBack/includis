using Includis.Application;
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
                builder.UseSqlServer(connectionString, o => o.EnableRetryOnFailure());
                break;
            case DatabaseProvider.PostgreSql:
                builder.UseNpgsql(connectionString);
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

    /// <summary>Legt fehlende Tabellen an. Später ersetzt durch Migrationen je Datenbank.</summary>
    public static void EnsureCreated(IDbContextFactory<IncludisDbContext> contexts)
    {
        using var db = contexts.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public static IncludisData Data(IDbContextFactory<IncludisDbContext> contexts, TimeProvider time) =>
        new(new EfRepositoryFactory(contexts, time), new EfSignalStore(contexts));

    private sealed class ContextFactory(DbContextOptions<IncludisDbContext> options, DatabaseProvider provider) : IDbContextFactory<IncludisDbContext>
    {
        public IncludisDbContext CreateDbContext() => new(options, provider);
    }
}
