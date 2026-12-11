using Includis.Core.Time;
using Includis.Data;
using Includis.Infrastructure;

namespace Includis.Web.Setup;

/// <summary>Übernimmt die JSON-Dateiablage (Entwicklung, Pilot, Vorführdaten) in die eingestellte Datenbank.</summary>
public static class DataImport
{
    public static void Run(IConfiguration configuration, string directory)
    {
        var options = configuration.GetSection("Includis:Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (!options.UsesDatabase || options.ConnectionString is null)
        {
            throw new InvalidOperationException("Bitte Includis:Database:Provider und ConnectionString setzen.");
        }

        var source = IncludisDataFactory.Files(directory);
        var target = IncludisDatabase.Factory(options.Kind, options.ConnectionString);
        var now = DateTimeOffset.UtcNow;
        Console.WriteLine($"Übernehme {directory} nach {options.Kind} …");
        DataTransfer.Copy(source, target, new TimeInterval(now.AddYears(-3), now.AddDays(1)), Console.WriteLine);
        Console.WriteLine("Fertig.");
    }
}
