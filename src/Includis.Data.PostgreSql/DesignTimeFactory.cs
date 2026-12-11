using Microsoft.EntityFrameworkCore.Design;

namespace Includis.Data.PostgreSql;

/// <summary>Für „dotnet ef“: Kontext mit PostgreSql ohne laufenden Server.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<IncludisDbContext>
{
    public IncludisDbContext CreateDbContext(string[] args) =>
        new(IncludisDatabase.Options(DatabaseProvider.PostgreSql, Environment.GetEnvironmentVariable("INCLUDIS_DESIGN_CONNECTION") ?? "Host=localhost;Database=includis"), DatabaseProvider.PostgreSql);
}
