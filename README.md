# INCLUDIS 10.1

Webbasiertes Manufacturing Execution System (MES) in C# / .NET 10. Nachfolger von INCLUDIS 8.5.

## Aufbau

| Projekt | Inhalt |
| --- | --- |
| `src/Includis.Core` | Zeitintervalle, Domänenmodell (Werk, Maschine, Werkzeug, Artikel, Stillstandsgrund, Auftrag), Tätigkeits-Berechtigungen |
| `src/Includis.Calendar` | Schichtmodelle, Werkskalender, Produktionstag, Plankapazität (inkl. Sommer-/Winterzeit) |
| `src/Includis.Kpi` | Kennzahlen nach INCLUDIS-Definition: Verfügbarkeit, Leistung, Qualität, OEE, Auslastung, Mengen, Taktzeit. Reines C#, keine Datenbank |
| `src/Includis.EdgeCollector` | Dienst zur Maschinendatenerfassung, vorerst mit Simulator für die Signale „Maschine läuft“, „Taktzeit“, „Stückzahl“ |
| `src/Includis.Web` | Blazor-Oberfläche (Grundgerüst): Kennzahlen-Beispiel, Entwurf Werkstatt-Terminal |
| `tests/Includis.Kpi.Tests` | Tests für Kennzahlen, Mengen, Takt, Signale und Kalender |

Die Formeln stehen in [docs/kennzahlen.md](docs/kennzahlen.md).

## Bauen und testen

Voraussetzung: .NET 10 SDK.

```bash
dotnet build Includis.slnx
dotnet test Includis.slnx
```

Web-Oberfläche starten:

```bash
dotnet run --project src/Includis.Web
```

Simulator starten (zehnfacher Zeitraffer):

```bash
dotnet run --project src/Includis.EdgeCollector -- --Simulator:TimeFactor=10
```

## Betrieb

Zielplattformen: Windows (IIS oder Windows-Dienst) und Azure. Linux wird geprüft; die CI baut und testet bereits unter Windows und Linux.

## Nächste Schritte

1. Datenbank mit EF Core: SQL Server / Azure SQL, Oracle und PostgreSQL über Provider
2. Stammdaten- und Kalenderpflege in der Oberfläche
3. Anmeldung (OpenID Connect, RFID-Code am Terminal) und Tätigkeits-Berechtigungen
4. Signalübertragung Edge → Backend mit lokalem Puffer; Anbindung OPC UA, Siemens S7, digitale E/A
5. Auftragsverwaltung, Werkstatt-Terminal mit Stillstands- und Ausschussgründen
6. Mehrsprachigkeit (de, en, pl, cs, sv, zh)
7. Migration aus INCLUDIS 8.5
