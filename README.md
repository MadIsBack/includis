# INCLUDIS 10.1

Webbasiertes Manufacturing Execution System (MES) in C# / .NET 10. Nachfolger von INCLUDIS 8.5.

## Aufbau

| Projekt | Inhalt |
| --- | --- |
| `src/Includis.Core` | Zeitintervalle, Domänenmodell (Werk, Maschine, Werkzeug, Artikel, Gründe, Auftrag, Buchungen), Benutzer, Rollen, Tätigkeiten, Kennwort-Hashing |
| `src/Includis.Calendar` | Schichtmodelle, Werkskalender, Produktionstag, Plankapazität (inkl. Sommer-/Winterzeit), speicherbare Kalenderdefinition |
| `src/Includis.Kpi` | Kennzahlen nach INCLUDIS-Definition: Verfügbarkeit, Leistung, Qualität, OEE, Auslastung, Mengen, Taktzeit; reines C# ohne Datenbank |
| `src/Includis.Application` | Fachlogik: Aufträge und Terminal-Buchungen, CSV-Import, Stillstände und Gründe, Kennzahlen je Schicht/Tag/Woche/Monat/Auftrag, Live-Status, Werkzeugstandzeiten, Alarme, Anmeldung; Prozessdaten, Aufgaben (BDA-Jobs), Wartung, Energie, Plantafel, ERP-Rückmeldung, Etiketten, Zeichnungen, Stammdaten-Import, Ursachenhinweise |
| `src/Includis.Data` | Datenbank über EF Core: SQL Server / Azure SQL, PostgreSQL (SQLite für Tests); Übernahme der JSON-Ablage |
| `src/Includis.Infrastructure` | Übergangs-Dateiablage (JSON), E-Mail-Versand, Versandwege, Etikettendruck |
| `src/Includis.Contracts` | Datenobjekte und Schnittstellen zwischen Backend und allen Oberflächen (Web, App, Fremdsysteme) |
| `src/Includis.Client` | API-Client in C# mit Token-Erneuerung, für Web-Frontend, App und Werkzeuge |
| `src/Includis.Web.Client` | Web-Frontend in Blazor WebAssembly: läuft im Browser, spricht nur über die API (bisher Maschinenübersicht und Laufzeiten) |
| `src/Includis.Web` | Backend: Web-API, Anmeldung (Cookie und Token), MCP-Server, KI-Chat, Hintergrunddienste; liefert das Web-Frontend aus. Noch nicht umgestellte Seiten laufen übergangsweise als Blazor Server |
| `src/Includis.EdgeCollector` | Maschinendatenerfassung: Simulator, Modbus TCP (E/A-Gateways), Übertragung an den Server mit Puffer |
| `src/Includis.Simulator` | INCLSim: Demosystem, simuliert Maschinen und Werker eines Servers über die REST-API (Signale, Prozessdaten, Rüsten/Starten/Beenden, SIM-Aufträge, Gründe nachbuchen); siehe [docs/simulator.md](docs/simulator.md) |
| `tests/` | Tests für Kennzahlen, Kalender, Fachlogik, Ablage, Berechtigungen, MCP und KI-Assistent |

Kennzahlen: [docs/kennzahlen.md](docs/kennzahlen.md). Oberflächen: [docs/ui-richtlinien.md](docs/ui-richtlinien.md) (ISA-101 für Leitstand und Terminal, Fluent 2 für Büroseiten). Betrieb, API und MCP: [docs/betrieb.md](docs/betrieb.md).

## Bauen und starten

Voraussetzung: .NET 10 SDK.

```bash
dotnet build Includis.slnx
dotnet test Includis.slnx
dotnet run --project src/Includis.Web
dotnet run --project src/Includis.EdgeCollector -- --Sink=Backend --Backend:ApiKey=dev-key-bitte-aendern --Simulator:TimeFactor=10
dotnet run --project src/Includis.Simulator -- pruefen                      # INCLSim, nur lesend
dotnet run --project src/Includis.Simulator                                 # INCLSim, Demosystem
```

Vorführdaten (fünf Wochen, vier Maschinen): Server einmal mit leerem Datenverzeichnis starten und beenden, dann `python tools/demodaten.py <Datenverzeichnis>` ausführen.

Im Entwicklungsmodus: Anmeldung `admin` / `admin`, Werkstatt-Terminal mit RFID-Code `0001` oder Personalnummer `1001`.

## Stand der Meilensteine M1 bis M4

| Bereich | Stand |
| --- | --- |
| Stammdaten: Werke, Maschinen, Werkzeuge, Artikel, Stillstands- und Ausschussgründe | fertig |
| Kalender mit Schichten, Pausen, Arbeitstagen, Ausnahmen | fertig |
| Benutzer, Rollen, Tätigkeiten, Werke; Terminal-Anmeldung zentral eingestellt: Personalnummer, Ausweis (RFID), Kennwort oder ohne | fertig |
| Leitstand mit Live-Status, Schicht-OEE, Taktzeittoleranz, Werkzeugwarnung | fertig |
| Werkstatt-Terminal für Full-HD-Touch ohne Seitenmenü: Rüsten, Starten, Unterbrechen, Beenden, Gründe, Ausschuss, Gutmenge, Anfahrteile | fertig |
| Maschinengruppen beliebig zusammenstellbar, mit Hierarchie (Werk › Halle › Bereich) und freien Gruppen | fertig |
| Fertigungsdaten je Kombination Artikel/Werkzeug/Maschine/Gruppe: Soll-Takt, Kavität, Rüstzeit, Prozessgrenzen | fertig |
| Stillstands- und Ausschussgründe je Maschine oder Gruppe | fertig |
| Handarbeitsplätze: Mengen melden, ein Auftrag an mehreren Plätzen zugleich | fertig |
| Laufzeiten aller Maschinen grafisch, Stillstände dort buchen (auch mehrere zugleich) | fertig |
| Maschinenübersicht als Tabelle mit Auftrag, Zustand, Fortschritt, Kennzahlen | fertig |
| Benachrichtigungen per E-Mail, SMS, WhatsApp, Teams, Telegram, Push (ntfy), Webhook; Regeln je Anlass und Maschine; Protokoll | fertig, ohne Live-Test bei den Anbietern |
| Berichte per E-Mail (OEE, Stillstände, Aufträge, Ausschuss, Energie) nach Zeitplan mit CSV-Anhang | fertig, ohne Live-Test |
| Demodaten: 8 Maschinen, 2 Handarbeitsplätze, 35 Tage | fertig |
| Aufträge: anlegen, CSV-Import aus dem ERP | fertig |
| Auswertungen je Schicht, Tag, Woche, Monat; Maschine, Gruppe, Auftrag; Stillstandsgründe nach Dauer; CSV-Export | fertig |
| Werkzeugstandzeiten mit E-Mail-Alarm; Alarm bei langem ungebuchtem Stillstand | fertig |
| REST-API und MCP-Server (lesend) | fertig |
| M3: Prozessdaten je Kanal mit Grenzen, Verlauf und Grenzverletzungen | fertig |
| M3: Aufgaben (BDA-Jobs) bei Taktzeit außerhalb Toleranz, Prozessgrenzen, Wartung; am Terminal und im Büro erledigen | fertig |
| M3: Wartungspläne nach Laufstunden, Hüben oder Tagen mit Alarm | fertig |
| M3: Energie aus Zählerständen: Produktion, Stillstand, kWh je Gutteil | fertig |
| M3: Plantafel mit Reihenfolge, Terminen aus Werkskalender, Verspätung, Verschieben zwischen Maschinen | fertig |
| M3: ERP-Rückmeldung bei Auftragsende (Datei oder HTTP), mit Wiederholung | fertig |
| M3: Etikettendruck (ZPL, TCP 9100), Zeichnungen je Artikel am Terminal, Stammdaten-Import aus CSV | fertig |
| M4: Ursachenhinweise (Vergleich mit Vorzeiträumen) in Auswertungen und über MCP | fertig |
| M4: KI-Chat in der Oberfläche (Claude-API, nur lesend) | fertig, ohne Live-Test |
| M4: MCP schreibend (Stillstandsgrund, Ausschuss, Aufgaben) mit Schreibschlüssel, Freigabe und Bestätigung | fertig |
| Edge-Collector: Simulator, Modbus TCP, Puffer bei Netzausfall | fertig |
| INCLSim als Demosystem (aus dem 8.5-Testsimulator übernommen): Lebenszyklus, Stillstände aus Statistik, SIM-Aufträge, Gründe nachbuchen, Prozessdaten | fertig, gegen einen Server mit Vorführdaten geprüft |
| Oberflächentexte Terminal in 6 Sprachen (pl, cs, sv, zh maschinell übersetzt, zu prüfen) | fertig |
| Datenbank mit EF Core: SQL Server, PostgreSQL; alle Fachtests laufen gegen PostgreSQL und SQLite grün | fertig (Stufe 1: Tabellen + Signale); Ebenen 2/3 (Abschnitte, Schichtkennzahlen), Migrationen, Partitionierung offen; Oracle offen |
| OPC UA und Siemens S7 im Edge-Collector | offen, braucht NuGet |
| SAP-Anbindung, Excel (.xlsx) und PDF-Export | offen, braucht NuGet |
| Büro-Oberfläche mehrsprachig | offen |
| Windows-Dienst für den Edge-Collector | offen, braucht NuGet |
| Migration der Daten aus INCLUDIS 8.5 | offen, braucht das Datenbankschema von 8.5 ([docs/migration.md](docs/migration.md)) |
| Mehrere Aufträge gleichzeitig je Maschine | offen, späterer Meilenstein |
