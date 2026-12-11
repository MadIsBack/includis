using Includis.Data;

namespace Includis.Application.Tests;

/// <summary>
/// Lässt alle Fachtests wahlweise gegen eine echte Datenbank laufen: Umgebungsvariable
/// INCLUDIS_TEST_DB = "sqlite" (Datei je Test) oder "postgres" (eigene Datenbank je Test, Verbindung aus
/// INCLUDIS_TEST_PG, Standard Host=localhost;Port=5433;Username=postgres). Ohne Variable: Arbeitsspeicher.
/// </summary>
public static class TestDatabase
{
    public static IncludisData? Create(TimeProvider time)
    {
        var kind = Environment.GetEnvironmentVariable("INCLUDIS_TEST_DB");
        if (string.IsNullOrEmpty(kind))
        {
            return null;
        }

        var (provider, connection) = kind.ToLowerInvariant() switch
        {
            "sqlite" => (DatabaseProvider.Sqlite, $"Data Source={Path.Combine(Path.GetTempPath(), $"includis-test-{Guid.NewGuid():N}.db")}"),
            "postgres" => (DatabaseProvider.PostgreSql,
                $"{Environment.GetEnvironmentVariable("INCLUDIS_TEST_PG") ?? "Host=localhost;Port=5433;Username=postgres"};Database=includis_test_{Guid.NewGuid():N}"),
            "sqlserver" => (DatabaseProvider.SqlServer,
                $"{Environment.GetEnvironmentVariable("INCLUDIS_TEST_SQLSERVER")};Database=includis_test_{Guid.NewGuid():N}"),
            _ => throw new InvalidOperationException($"INCLUDIS_TEST_DB={kind} unbekannt"),
        };
        var contexts = IncludisDatabase.Factory(provider, connection);
        IncludisDatabase.EnsureCreated(contexts);
        return IncludisDatabase.Data(contexts, time);
    }
}
