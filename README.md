# INCLUDIS 10.1

Webbasiertes Manufacturing Execution System (MES) in C# / .NET 10. Nachfolger von INCLUDIS 8.5.

## Aufbau

| Projekt | Inhalt |
| --- | --- |
| `src/Includis.Core` | Zeitintervalle, Domänenmodell (Werk, Maschine, Werkzeug, Artikel, Gründe, Auftrag, Buchungen), Benutzer, Rollen, Tätigkeiten, Kennwort-Hashing |
| `src/Includis.Calendar` | Schichtmodelle, Werkskalender, Produktionstag, Plankapazität (inkl. Sommer-/Winterzeit), speicherbare Kalenderdefinition |
| `src/Includis.Kpi` | Kennzahlen nach INCLUDIS-Definition: Verfügbarkeit, Leistung, Qualität, OEE, Auslastung, Mengen, Taktzeit; reines C# ohne Datenbank |
| `src/Includis.Application` | Fachlogik: Aufträge und Terminal-Buchungen, CSV-Import, Stillstände und Gründe, Kennzahlen je Schicht/Tag/Woche/Monat/Auftrag, Live-Status, Werkzeugstandzeiten, Alarme, Anmeldung |
| `src/Includis.Infrastructure` | Datenablage (übergangsweise JSON-Dateien, später EF Core), Signalablage je Maschine und Tag, E-Mail-Versand |
| `src/Includis.Web` | Blazor-Oberfläche, REST-API, MCP-Server für KI-Assistenten, Anmeldung, Alarmprüfung |
| `src/Includis.EdgeCollector` | Maschinendatenerfassung: Simulator, Modbus TCP (E/A-Gateways), Übertragung an den Server mit Puffer |
| `tests/` | Tests für Kennzahlen, Kalender, Fachlogik, Ablage und Berechtigungen |

Kennzahlen: [docs/kennzahlen.md](docs/kennzahlen.md). Betrieb, API und MCP: [docs/betrieb.md](docs/betrieb.md).

## Bauen und starten

Voraussetzung: .NET 10 SDK.

```bash
dotnet build Includis.slnx
dotnet test Includis.slnx
dotnet run --project src/Includis.Web
dotnet run --project src/Includis.EdgeCollector -- --Sink=Backend --Backend:ApiKey=dev-key-bitte-aendern --Simulator:TimeFactor=10
```

Im Entwicklungsmodus: Anmeldung `admin` / `admin`, Werkstatt-Terminal mit RFID-Code `0001` oder Personalnummer `1001`.

## Stand der Meilensteine M1 und M2

| Bereich | Stand |
| --- | --- |
| Stammdaten: Werke, Maschinen, Werkzeuge, Artikel, Stillstands- und Ausschussgründe | fertig |
| Kalender mit Schichten, Pausen, Arbeitstagen, Ausnahmen | fertig |
| Benutzer, Rollen, Tätigkeiten, Werke; Terminal-Anmeldung per Ausweis, Kennwort, Personalnummer oder ohne Anmeldung (einstellbar) | fertig |
| Leitstand mit Live-Status, Schicht-OEE, Taktzeittoleranz, Werkzeugwarnung | fertig |
| Werkstatt-Terminal: Rüsten, Starten, Unterbrechen, Beenden, Gründe, Ausschuss, Gutmenge, Anfahrteile | fertig |
| Aufträge: anlegen, CSV-Import aus dem ERP | fertig |
| Auswertungen je Schicht, Tag, Woche, Monat; Maschine, Gruppe, Auftrag; Stillstandsgründe nach Dauer; CSV-Export | fertig |
| Werkzeugstandzeiten mit E-Mail-Alarm; Alarm bei langem ungebuchtem Stillstand | fertig |
| REST-API und MCP-Server (lesend) | fertig |
| Edge-Collector: Simulator, Modbus TCP, Puffer bei Netzausfall | fertig |
| Oberflächentexte Terminal in 6 Sprachen (pl, cs, sv, zh maschinell übersetzt, zu prüfen) | fertig |
| Datenbank mit EF Core (SQL Server, Oracle, PostgreSQL) | offen, braucht NuGet |
| OPC UA und Siemens S7 im Edge-Collector | offen, braucht NuGet |
| SAP-Anbindung, Excel (.xlsx) und PDF-Export | offen, braucht NuGet |
| Büro-Oberfläche mehrsprachig | offen |
| Windows-Dienst für den Edge-Collector | offen, braucht NuGet |
