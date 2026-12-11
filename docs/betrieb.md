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
| `ServicePassword` | Kennwort des Anbieter-Benutzers `service` (Rolle „Anbieter“, Recht „Einrichtung (Anbieter)“): Arbeitsplätze anlegen, Signalquellen, Messkanäle, Datenimport. Leer = kein Anbieter-Zugang. Kundenrollen, auch „Administrator“, bekommen dieses Recht nie; Rolle und Benutzer sind für Kunden unsichtbar. |
| `DemoData` | Beispieldaten anlegen. |
| `ApiKeys` | Schlüssel für Edge-Collector, ERP und KI-Assistenten. Lange Zufallswerte verwenden. |
| `Smtp` | Mailserver für Alarme. |

### Datenbank

INCLUDIS speichert in SQL Server / Azure SQL (Standard) oder PostgreSQL. Ohne Angabe nutzt es übergangsweise die JSON-Dateiablage im `DataDirectory`.

```json
"Includis": {
  "Database": {
    "Provider": "SqlServer",
    "ConnectionString": "Server=sql01;Database=Includis;Integrated Security=True;TrustServerCertificate=True"
  }
}
```

`Provider`: `SqlServer`, `PostgreSql` oder `Files`. Beim Start bringt INCLUDIS die Datenbank über Migrationen auf den Stand des Programms (Projekte `Includis.Data.SqlServer` und `Includis.Data.PostgreSql`). Jede Tabelle hat echte Spalten mit Fremdschlüsseln; Zuordnungen (Maschine in Gruppe, Grund für Maschine, Rolle mit Tätigkeiten, Chargen eines Materialstands, Schüsse eines Gebindes) stehen in eigenen Zuordnungstabellen.

**Rüstzustand:** `MachineSetup` hält je Maschine von–bis, welche Werkzeuge montiert sind (`SetupTool`) und was je Hub für welchen Auftrag herausfällt (`SetupOutput`: Auftrag, Werkzeug, aktive Kavitäten). Jede Änderung beendet den Zustand und beginnt einen neuen. Was zusammen läuft, entscheidet die Planung: Aufträge mit gleichem **Fertigungsverbund** (`ProductionOrder.RunGroup`, Feld „Fertigungsverbund“ in der Auftragsverwaltung, CSV-Spalte `Verbund`) laufen an derselben Maschine aus einem Rüstzustand; Rüsten, Starten und Unterbrechen gelten für alle. Mehrere Werkzeuge für einen Auftrag stehen in „Weitere Werkzeuge“ (`ExtraToolIds`). Am Terminal wählt der Werker nur, auf welchen Auftrag er bucht. Regeln: aktive Kavitäten ≤ physikalisch mögliche (`Tool.MaxMultiplier` bzw. `ToolCavity` je Artikel); ein Werkzeug läuft gleichzeitig nur auf so vielen Maschinen, wie `Tool.MaxParallelUse` erlaubt (Standard 1). Kavitäten ändern am Terminal über den Knopf „Kavitäten“. API: `GET/PUT /api/machines/{nummer}/setup`, `GET /api/machines/{nummer}/setups?from=&to=`.

**Betriebsarten:** Rüsten mit wählbarem Grund (Gründe mit Betriebsart „Rüsten“, z. B. Rüsten Farbwechsel, Rüsten Werkzeugwechsel), Abrüsten nach dem Produzieren (Status `Teardown`, danach „Beenden“), Optimieren während der Fertigung und Mustern mit oder ohne Auftrag (`MachineMode`). Stillstände in einer Betriebsart werden automatisch mit deren Grund gebucht. Optimierteile zählen zum Auftrag und werden zusätzlich ausgewiesen; Musterteile zählen nie als Produktion. Ob Musterzeit negativ in die OEE eingeht, stellt der Kunde unter Einstellungen ein (`SamplingInOee`; aus = Musterzeit aus Plankapazität und Laufzeit herausgerechnet). API: `GET/POST/DELETE /api/machines/{nummer}/mode`.

**Rohdaten (Ebene 1):** `Shot` (ein Schuss/Takt mit Arbeitsplatz, laufender Nummer, Zeit, Taktzeit, Hüben, Rüstzustand, Materialstand), `ProcessValue` (Prozesswerte, beim Schuss mit dessen Kennung), `MachineState` (läuft/steht) und `EnergyReading` (Zählerstände). Jedes montierte Werkzeug zählt jeden Hub für seine Standmenge.

**Verdichtung (Ebene 2):** `ProductionSummary` je Arbeitsplatz, Auftrag, Rüstzustand und Art (`Production`, `Setup`, `Interrupted`, `Teardown`, `Optimization`, `Sampling`, `NoOrder`) mit `PeriodStart`/`PeriodEnd`: Hübe, Teile (Hübe × Kavitäten des Auftrags), Kavitäten, Taktzeit Mittel/Min/Max. Ein Abschnitt endet an jeder Viertelstunde, jedem Auftragsereignis, Rüst- oder Betriebsartwechsel und an jeder Schichtgrenze des Kalenders, auch wenn die Schichten nicht im Viertelstundenraster liegen. Kein Abschnitt reicht also über einen Auftragswechsel oder eine Schichtgrenze. Gebildet beim Eintreffen der Signale, neu gerechnet nach nachträglichen Ereignissen.

Teile je Auftrag in einer Schicht per SQL:

```sql
SELECT o.Number, p.MachineId, p.Kind, SUM(p.Parts) AS Teile, SUM(p.Strokes) AS Huebe
FROM ProductionSummary p JOIN ProductionOrder o ON o.Id = p.OrderId
WHERE p.PeriodStart >= @schichtbeginn AND p.PeriodEnd <= @schichtende
GROUP BY o.Number, p.MachineId, p.Kind;
```

Produziert = Arten `Production` + `Optimization`; `Setup` = Anfahrteile, `Sampling` = Musterteile.

Neue Migration nach einer Änderung am Datenmodell (für beide Datenbanken):

```bash
dotnet ef migrations add <Name> --project src/Includis.Data.SqlServer --startup-project src/Includis.Data.SqlServer -o Migrations
dotnet ef migrations add <Name> --project src/Includis.Data.PostgreSql --startup-project src/Includis.Data.PostgreSql -o Migrations
```

**Schichtkennzahlen (Ebene 3):** Kennzahlen über längere Zeiträume werden an den Schichtgrenzen geteilt; abgeschlossene Abschnitte (älter als 15 Minuten) stehen in der Tabelle `ShiftKpi` (Kennzahlen als Spalten, Zeiten in Sekunden) und werden nicht neu gerechnet. Nachträgliche Buchungen, Auftragsereignisse, spät übertragene Signale und Änderungen an Kalender, Gründen, Maschinen oder Einstellungen verwerfen die betroffenen Abschnitte automatisch.

**Hinweis:** Datenbanken aus Versionen vor dem Zielschema (Tabelle `Signal`) neu anlegen und die Daten erneut übernehmen.

Bestehende JSON-Ablage (Entwicklung, Pilot, Vorführdaten) einmalig übernehmen, in eine leere Datenbank:

```bash
dotnet Includis.Web.dll import-files <Ordner der JSON-Ablage>
```

Die Datenbank-Einstellungen kommen dabei aus `appsettings.json` bzw. Umgebungsvariablen (`Includis__Database__Provider`, `Includis__Database__ConnectionString`). Gemessen: 3,6 Mio. Signale (1,6 Mio. Schüsse) in rund 2 Minuten (PostgreSQL), 464 MB statt 850 MB im alten Schema.

Tests gegen eine echte Datenbank: `INCLUDIS_TEST_DB=postgres` (Verbindung in `INCLUDIS_TEST_PG`), `sqlserver` (`INCLUDIS_TEST_SQLSERVER`) oder `sqlite`, dann `dotnet test tests/Includis.Application.Tests`. Die CI macht das für alle drei.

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

Die Anmeldung ist zentral geregelt (Einstellungen → „Anmeldung am Werkstatt-Terminal“). Es gilt **eine** Art für alle Terminals; der Bediener wählt nicht.

| Art | Hinweis |
| --- | --- |
| Personalnummer (Voreinstellung) | Eingabe über Ziffernfeld; schützt gegen Versehen, nicht gegen Missbrauch. |
| Ausweis (RFID) | Der Leser liefert einen Code per Tastatur-Emulation, der beim Benutzer hinterlegt ist. |
| Benutzername und Kennwort | Wie im Büro. |
| Ohne Anmeldung | Alle Werkstatt-Tätigkeiten sind für jeden möglich; Buchungen tragen keinen Namen. |

Die API nimmt bei Terminal-Buchungen `rfid` oder `personnelNumber` an.

## Gruppen, Fertigungsdaten, Handarbeitsplätze

- **Gruppen** (Stammdaten → Gruppen): beliebig viele, mit Obergruppe. Eine Maschine kann in mehreren Gruppen sein. Auswertungen, Gründe und Benachrichtigungen können auf Gruppen zeigen; Untergruppen zählen mit.
- **Fertigungsdaten**: Vorgaben je Kombination aus Artikel, Werkzeug, Maschine oder Gruppe. Je Wert gewinnt die spezifischste Vorgabe (Artikel 8, Werkzeug 4, Maschine 2, Gruppe 1 Punkte), sonst der Wert am Artikel. Neue Aufträge übernehmen Soll-Takt, Kavität und Rüstzeit, wenn sie leer sind; Prozessgrenzen gelten für den laufenden Auftrag.
- **Handarbeitsplätze** (Art „Handarbeitsplatz“): keine Signale; Laufzeit ist die Zeit in „Produktion“, Menge kommt aus gemeldeten Gutteilen. Ein Auftrag kann zusätzlich an weiteren Handarbeitsplätzen gestartet werden („Mitfertigen“); er endet, wenn der letzte Platz beendet.

## Benachrichtigungen

Unter Benachrichtigungen → Versandwege werden die Kanäle eingerichtet, unter Regeln wer bei welchem Anlass für welche Maschinen benachrichtigt wird. Jeder Anlass wird je Maschine einmal gemeldet; jeder Versand steht im Protokoll. „Test senden“ prüft einen Weg.

| Weg | Einrichtung |
| --- | --- |
| E-Mail | SMTP in `appsettings.json` unter `Includis:Smtp` (Host, Port, Benutzer, Kennwort, Absender). |
| SMS | Twilio (Account-SID als Absender-Konto, Token), sipgate (Token-ID:Token) oder ein beliebiges SMS-Gateway per URL-Vorlage mit `{to}`, `{text}`, `{from}`. |
| WhatsApp | Meta WhatsApp Cloud API: Telefonnummern-ID, Zugriffstoken. Außerhalb eines 24-Stunden-Fensters verlangt Meta eine genehmigte Vorlage; deren Name wird als „Absender/Vorlage“ eingetragen. |
| Microsoft Teams | Workflow „Bei Empfang einer Webhookanforderung“ in Teams anlegen, URL eintragen (Adaptive Card). |
| Telegram | Bot bei @BotFather anlegen, Token eintragen; Empfänger ist die Chat-ID. |
| Push (ntfy) | ntfy-Server (eigener oder ntfy.sh), Empfänger ist das Thema; App auf Handy oder Smartwatch. |
| Webhook | JSON an eine beliebige URL, z. B. für Andon-Leuchte, Hallenanzeige, Ticketsystem. |

Weitere denkbare Wege: Slack, Signal, Sprachanruf, DECT/ESPA-Personenruf, Andon-Ampel, Hallenmonitor, Wartungsticket. Die meisten sind über Webhook anbindbar.

## Berichte per E-Mail

Unter „Berichte per E-Mail“ Abos anlegen: Inhalt (OEE, Stillstände, Aufträge, Ausschuss, Energie), Zeitraum, Zeitplan (nach Schicht, täglich, wöchentlich, monatlich), Arbeitsplätze, Empfänger. Die Mail enthält Tabellen und auf Wunsch CSV-Anhänge für Excel. Die Prüfung läuft im Hintergrund jede Minute; „Jetzt senden“ verschickt sofort.

## Edge-Collector

`appsettings.json` des Edge-Collectors:

| Einstellung | Bedeutung |
| --- | --- |
| `Sources` | `Simulator`, `Modbus`. OPC UA und Siemens S7 folgen mit den Bibliotheken aus NuGet. |
| `Sink` | `Backend` sendet an den Server, `Log` schreibt nur ins Protokoll. |
| `Backend:Url`, `Backend:ApiKey` | Server-Adresse und API-Schlüssel. |
| `Backend:BufferDirectory` | Puffer bei Netzausfall; wird beim nächsten Kontakt in Reihenfolge nachgeliefert. |
| `Modbus:Machines` | Je Maschine: `Number` (wie im Server), `Host`, `Port`, `UnitId`, `RunningInput`, `StrokeInput`, optional `CycleTimeRegister` (Zehntelsekunden). |
| `Modbus:Machines[].Channels` | Prozesswerte und Energiezähler aus Eingangsregistern: `Name` (wie der Messkanal im Server), `Register`, `ThirtyTwoBit`, `Scale`, `Offset`, `IntervalSeconds`. |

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
| POST | `/api/orders/{id}/transition` | Rüsten, Starten, Unterbrechen, Beenden (`status`, `rfid`, `reasonId`, `machine` für weiteren Handarbeitsplatz) |
| POST | `/api/orders/{id}/quantity` | Gutteile an einem Handarbeitsplatz melden (`machine`, `quantity`, `rfid`) |
| POST | `/api/orders/{id}/scrap` | Ausschuss buchen |
| POST | `/api/orders/import` | CSV-Import aus dem ERP (Body: CSV-Text) |
| GET | `/api/export/kpi.csv` | Kennzahlen als CSV für Excel |
| GET | `/api/machines/{nr}/process?channel&from&to` | Prozesswerte |
| GET | `/api/energy?machines|group&granularity&from&to` | Energieverbrauch |
| GET | `/api/machines/{nr}/schedule` | Plantafel einer Maschine |
| POST | `/api/orders/{id}/move` | Auftrag umplanen (`machine`, `position`) |
| GET/POST | `/api/tasks`, `/api/tasks/{id}/complete` | Aufgaben lesen, anlegen, erledigen |
| GET | `/api/maintenance` | Wartungsstand |
| GET | `/api/insights?machines|group&from&to` | Ursachenhinweise |

## API für alle Oberflächen (Token)

Web-Frontend, spätere App und Fremdsysteme arbeiten über dieselbe API. Datenobjekte stehen in `src/Includis.Contracts`, ein fertiger C#-Client in `src/Includis.Client`.

Anmeldung mit Token:

```http
POST /api/auth/login        { "login": "admin", "password": "…" }
→ { "tokenType": "Bearer", "accessToken": "…", "expiresIn": 3600, "refreshToken": "…" }
```

Danach jeder Aufruf mit `Authorization: Bearer <accessToken>`. Das Token gilt 1 Stunde; `POST /api/auth/refresh { "refreshToken": "…" }` liefert ein neues (14 Tage lang möglich). Terminals melden sich mit `POST /api/auth/terminal { "identifier": "1001" }` nach der zentral eingestellten Art an. Fremdsysteme ohne Benutzer nutzen weiter den API-Schlüssel (`X-Api-Key`).

| Methode | Pfad | Zweck |
| --- | --- | --- |
| GET | `/api/auth/me` | angemeldeter Benutzer und seine Tätigkeiten |
| GET | `/api/auth/terminal-info` | eingestellte Anmeldeart am Terminal (ohne Anmeldung abrufbar) |
| GET | `/api/selection` | Gruppen und Arbeitsplätze für Auswahllisten |
| GET | `/api/overview?selection=*` | Maschinenübersicht (`*`, `group:{id}` oder Arbeitsplatznummer) |
| GET | `/api/runtime?selection=*&window=Last24Hours` | Laufzeiten (`Shift`, `Today`, `Last24Hours`, `Yesterday`) |
| GET | `/api/downtime-reasons/common?machines=id,id` | Stillstandsgründe, die an allen genannten Arbeitsplätzen gelten |
| POST | `/api/stops/book` | mehrere Stillstände mit einem Grund buchen |
| POST | `/api/material/deliveries` | Materiallieferung melden (siehe unten) |
| GET | `/api/material/deliveries?from&to` | Lieferungen |
| GET | `/api/material/lots?material&status` | Chargen (`Blocked`, `Released`, `Consumed`) |
| POST | `/api/material/lots/{charge}/status` | Charge sperren oder freigeben `{ "status": "Released" }` |

Fehler kommen als `{ "error": "Meldung" }` mit 400 (fachlich), 401 (nicht angemeldet) oder 403 (Berechtigung fehlt).

## Materiallieferungen von außen

Lieferungen werden heute meist per Hand erfasst. Fremdsysteme (ERP, Lagerverwaltung) oder ein kundenspezifischer Übersetzer (z. B. SAP-IDoc → INCLUDIS) melden sie über die API, mit API-Schlüssel oder Benutzer mit der Tätigkeit „Materiallieferungen buchen“:

```http
POST /api/material/deliveries
X-Api-Key: …
{
  "supplier": "Covestro",
  "externalId": "SAP-5000012345",
  "deliveryNote": "LS-998877",
  "source": "SAP",
  "plant": "W1",
  "items": [
    { "material": "PC-2805", "materialName": "Makrolon 2805", "unit": "kg", "quantity": 1250,
      "supplierLot": "L240311-07", "location": "Silo 2" },
    { "material": "MB-RAL9005", "quantity": 25, "status": "Released" }
  ]
}
```

- Jede Position wird eine Charge. Ohne `lot` vergibt INCLUDIS die Nummer (`CH-JJMMTT-0001`).
- Neue Chargen sind gesperrt (`Blocked`), bis sie freigegeben werden, außer `status` sagt anderes.
- Unbekanntes Material wird angelegt, wenn `materialName` mitkommt; sonst Fehler 400.
- `externalId` macht die Meldung wiederholbar: Dieselbe Kennung legt nichts doppelt an, die Antwort ist 200 mit `"created": false` statt 201.
- Ist eine Position fehlerhaft, wird nichts gespeichert; die Meldung nennt die Position.
- `plant` ist nur nötig, wenn es mehrere Werke gibt.

## KI-Assistenten (MCP)

Der Server stellt unter `/mcp` einen MCP-Server bereit (Transport „Streamable HTTP“).

Lesende Werkzeuge: `list_machines`, `machine_status`, `kpi`, `kpi_by_shift`, `downtimes`, `orders`, `order_kpi`, `tool_life`, `insights`, `process_data`, `energy`, `schedule`, `tasks`, `maintenance`.

Schreibende Werkzeuge: `assign_downtime_reason`, `book_scrap`, `create_task`, `complete_task`. Sie erscheinen nur, wenn beides gilt:

1. Der Schlüssel steht in `Includis:WriteApiKeys` (nicht in `ApiKeys`).
2. In den Einstellungen ist „KI-Agenten dürfen buchen“ eingeschaltet.

Jeder schreibende Aufruf braucht zusätzlich `confirm: true`; ohne das antwortet der Server mit der Bitte, die Änderung dem Menschen vorzulegen.

Einrichtung in Claude, ChatGPT, Copilot oder ähnlichen Assistenten: als benutzerdefinierten Konnektor die Adresse `https://<server>/mcp` eintragen und den API-Schlüssel als Header `Authorization: Bearer <Schlüssel>` hinterlegen. Der Server muss dafür vom Assistenten aus erreichbar sein.

Beispielfragen: „Warum war die OEE an M01 gestern niedrig?“, „Welche Stillstandsgründe kosten diese Woche am meisten Zeit?“, „Welche Werkzeuge erreichen bald ihre Standmenge?“

## KI-Chat in der Oberfläche

Seite „KI-Assistent“. Einrichtung in `appsettings.json`:

```json
"Includis": {
  "Ai": { "ApiKey": "<Schlüssel der Claude-API>", "Model": "claude-sonnet-5-5", "MaxTokens": 2000 }
}
```

Der Server braucht Zugang zu `api.anthropic.com`. Der Chat nutzt nur die lesenden Werkzeuge; Daten verlassen das Werk nur als Antworten auf die gestellten Fragen.

## Rückmeldung an das ERP

Einstellungen → „Rückmeldung an das ERP“. Bei Auftragsende entsteht eine JSON-Meldung mit Auftrag, Arbeitsgang, Artikel, Maschine, Mengen (gut, Ausschuss, produziert), Beginn, Ende, Lauf-, Rüst- und Unterbrechungsstunden.

- **Datei**: `rueckmeldung_<Auftrag>_<Zeit>.json` im angegebenen Verzeichnis, zum Abholen durch Infor, SAP, proALPHA oder eine Middleware.
- **HTTP**: POST an die angegebene URL.

Fehlgeschlagene Meldungen werden jede Minute erneut versucht.

## Etiketten und Zeichnungen

Weitere Stammdaten → Etiketten: Vorlagen in ZPL mit Platzhaltern (`{Auftrag}`, `{Artikel}`, `{Menge}`, `{Behaelter}` …), Drucker mit Adresse und Port (meist 9100). Am Terminal wählt der Werker Vorlage, Drucker, Menge je Behälter und Anzahl.

Weitere Stammdaten → Zeichnungen: PDF und Bilder je Artikel. Sie liegen unter `<DataDirectory>/documents` und erscheinen am Terminal beim laufenden Auftrag. Links für das Terminal gelten 8 Stunden.
