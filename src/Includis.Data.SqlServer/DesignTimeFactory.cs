using Microsoft.EntityFrameworkCore.Design;

namespace Includis.Data.SqlServer;

/// <summary>Für „dotnet ef“: Kontext mit SqlServer ohne laufenden Server.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<IncludisDbContext>
{
    public IncludisDbContext CreateDbContext(string[] args) =>
        new(IncludisDatabase.Options(DatabaseProvider.SqlServer, Environment.GetEnvironmentVariable("INCLUDIS_DESIGN_CONNECTION") ?? "Server=localhost;Database=Includis;TrustServerCertificate=True"), DatabaseProvider.SqlServer);
}
