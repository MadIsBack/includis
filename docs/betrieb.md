# Betrieb und Einrichtung

## Bestandteile

| Teil | Aufgabe | Läuft auf |
| --- | --- | --- |
| `Includis.Web` | Server: Oberfläche, REST-API, MCP-Server, Kennzahlen, Alarme | Windows (IIS oder Kestrel), Azure App Service, Linux |
| `Includis.EdgeCollector` | Maschinendaten erfassen und an den Server senden, mit Puffer | je Halle ein Rechner nahe den Maschinen |

## Server starten

```bash
dotnet run --project src/Includis.Web
```

Im Entwicklungsmodus (`appsettings.Development.json`) gilt: Anmeldung `admin` / `admin`, Beispieldaten mit Maschinen M01 und M02, Werker mit RFID-Code `0001`, API-Schlüssel `dev-key-bitte-aendern`.

Im Betrieb (`appsettings.json`, Abschnitt `Includis`):

| Einstellung | Bedeutung |
| --- | --- |
| `DataDirectory` | Ordner der Datenablage. Übergangsweise JSON-Dateien; wird durch SQL Server / Oracle / PostgreSQL (EF Core) ersetzt. |
| `AdminPassword` | Startkennwort für `admin` beim ersten Start. Leer: zufälliges Kennwort, steht einmalig im Log. |
| `DemoData` | Beispieldaten anlegen. |
| `ApiKeys` | Schlüssel für Edge-Collector, ERP und KI-Assistenten. Lange Zufallswerte verwenden. |
| `Smtp` | Mailserver für Alarme. |

### Windows mit IIS

1. Hosting Bundle für .NET 10 installieren.
2. `dotnet publish src/Includis.Web -c Release -o C:\INCLUDIS\web`
3. In IIS eine Website auf diesen Ordner anlegen, Anwendungspool „Kein verwalteter Code“.
4. Dem Anwendungspool Schreibrechte auf `DataDirectory` geben.

### Azure

`dotnet publish` und als Azure App Service (Windows oder Linux) bereitstellen. `DataDirectory` auf einen persistenten Pfad legen (`/home/data` bzw. `D:\home\data`). Mit EF Core wird daraus Azure SQL.

### Linux (Prüfung)

`dotnet publish -c Release -r linux-x64 --self-contained false` und als systemd-Dienst starten (`Type=simple`, `ExecStart=/usr/bin/dotnet /opt/includis/Includis.Web.dll`). Die Pipeline baut und testet bereits unter Linux.

## Anmeldung am Werkstatt-Terminal

Unter Einstellungen → „Anmeldung am Werkstatt-Terminal“ legt der Kunde fest, welche Arten erlaubt sind:

| Art | Hinweis |
| --- | --- |
| Ausweis | Der RFID-Leser liefert einen Code (Tastatur-Emulation), der beim Benutzer hinterlegt ist. |
| Benutzername und Kennwort | Wie im Büro. |
| Personalnummer | Ohne Kennwort; schützt nur gegen Versehen, nicht gegen Missbrauch. |
| Ohne Anmeldung | Alle Werkstatt-Tätigkeiten sind für jeden am Terminal möglich; Buchungen tragen keinen Namen. Wer sich trotzdem anmeldet, bucht mit Namen. |

Die API nimmt bei Terminal-Buchungen `rfid` oder `personnelNumber` an.

## Edge-Collector

`appsettings.json` des Edge-Collectors:

| Einstellung | Bedeutung |
| --- | --- |
| `Sources` | `Simulator`, `Modbus`. OPC UA und Siemens S7 folgen mit den Bibliotheken aus NuGet. |
| `Sink` | `Backend` sendet an den Server, `Log` schreibt nur ins Protokoll. |
| `Backend:Url`, `Backend:ApiKey` | Server-Adresse und API-Schlüssel. |
| `Backend:BufferDirectory` | Puffer bei Netzausfall; wird beim nächsten Kontakt in Reihenfolge nachgeliefert. |
| `Modbus:Machines` | Je Maschine: `Number` (wie im Server), `Host`, `Port`, `UnitId`, `RunningInput`, `StrokeInput`, optional `CycleTimeRegister` (Zehntelsekunden). |

Den Zustand „Maschine läuft“ entscheidet die Datenerfassung aus dem Eingang (1/0). Ohne Taktzeit-Register misst der Collector die Taktzeit als Abstand zwischen zwei Hüben.

## REST-API

Alle Aufrufe mit Header `X-Api-Key: <Schlüssel>` oder angemeldetem Benutzer.

| Methode | Pfad | Zweck |
| --- | --- | --- |
| GET | `/api/status` | Live-Status aller Maschinen |
| POST | `/api/signals` | Signale vom Edge-Collector: `{ "machine": "M01", "signals": [{ "timestamp", "kind": "Running/CycleTime/Stroke", "value" }] }` |
| GET | `/api/machines/{nr}/kpi?from&to` | Kennzahlen einer Maschine |
| GET | `/api/machines/{nr}/kpi/shifts` | Kennzahlen je Schicht |
| GET | `/api/kpi?machines|group&granularity=Day/Week/Month&from&to` | Kennzahlen je Zeitraum |
| GET | `/api/machines/{nr}/stops` | Stillstände mit Gründen |
| POST | `/api/machines/{nr}/stops` | Grund zuordnen (`start`, `end`, `reasonId`, `rfid`) |
| GET/POST | `/api/orders` | Aufträge lesen und anlegen |
| POST | `/api/orders/{id}/transition` | Rüsten, Starten, Unterbrechen, Beenden (`status`, `rfid`, `reasonId`) |
| POST | `/api/orders/{id}/scrap` | Ausschuss buchen |
| POST | `/api/orders/import` | CSV-Import aus dem ERP (Body: CSV-Text) |
| GET | `/api/export/kpi.csv` | Kennzahlen als CSV für Excel |

## KI-Assistenten (MCP)

Der Server stellt unter `/mcp` einen MCP-Server bereit (Transport „Streamable HTTP“), nur lesend. Werkzeuge: `list_machines`, `machine_status`, `kpi`, `kpi_by_shift`, `downtimes`, `orders`, `order_kpi`, `tool_life`.

Einrichtung in Claude, ChatGPT, Copilot oder ähnlichen Assistenten: als benutzerdefinierten Konnektor die Adresse `https://<server>/mcp` eintragen und den API-Schlüssel als Header `Authorization: Bearer <Schlüssel>` hinterlegen. Der Server muss dafür vom Assistenten aus erreichbar sein.

Beispielfragen: „Warum war die OEE an M01 gestern niedrig?“, „Welche Stillstandsgründe kosten diese Woche am meisten Zeit?“, „Welche Werkzeuge erreichen bald ihre Standmenge?“
