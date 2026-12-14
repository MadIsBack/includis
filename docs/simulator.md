# INCLSim: Demosystem für INCLUDIS 10.1

Stand: 14.12.2026. Übernahme des Testsimulators „InclSim“ aus INCLUDIS 8.5, umgebaut zum Demosystem. Projekt: `src/Includis.Simulator` (Programm `inclsim`), Tests: `tests/Includis.Simulator.Tests`.

## 1. Zweck

INCLSim hält eine INCLUDIS-Installation ohne echte Maschinen am Leben, z. B. für Vorführungen, Messen, Schulungen oder ein Demosystem im Internet. Er ersetzt Maschinen und Werker eines einzigen Servers:

- Signale „läuft“, „Stückzahl“, „Taktzeit“ sowie optional Temperatur und Energiezähler,
- Auftragswechsel wie am Terminal (rüsten, starten, beenden),
- neue Aufträge, wenn die Planung leer ist,
- nachträgliche Stillstandsgründe wie ein Werker.

So zeigen Leitstand, Laufzeiten, Kennzahlen, Plantafel, Werkzeugstandzeiten, Energie und Stillstandsauswertungen jederzeit lebendige, plausible Daten. INCLSim rechnet nichts aus, was INCLUDIS rechnen soll (keine Stillstandserkennung, keine Kennzahlen); er liefert nur Rohdaten und Buchungen.

Der einfache Signal-Simulator im Edge-Collector (`Sources: Simulator`) erzeugt nur Signale ohne Aufträge; für ein Demosystem ist INCLSim gedacht.

## 2. Unterschiede zu InclSim 8.5

| Thema | 8.5 | 10.1 |
| --- | --- | --- |
| Zweck | Vergleich alter/neuer Dienst auf zwei Datenbanken | Demosystem, genau ein Server |
| Schreibweg | direkt in die Datenbank | nur über die REST-API mit API-Schlüssel; Auftragswechsel mit derselben Logik wie am Terminal |
| Stückzahl | Zähler, relativ zum Datenbankwert, beim Rüsten/Start auf 0 | Impuls je Hub; kein Zurücksetzen nötig |
| COMMDATE / LASTCHANGE | alle 10 s bzw. bei jedem Wechsel | entfällt; jedes Signal hat seinen Zeitstempel |
| Mindestdauern Lauf/Stillstand | 120 s / 120 s (wegen Rechenzyklus der Dienste) | 60 s / 20 s: INCLUDIS rechnet exakt, kurze Stillstände erscheinen als Kurzstillstände |
| Prozessdaten | – | Temperatur und Energiezähler je Maschine (Standard an) |
| Vergleich, Abweichungen | ja | entfällt |
| TERMINIERT, Blockauftrag | gefiltert | gibt es nicht; Aufträge im Fertigungsverbund werden ausgelassen |
| Auftragsarchiv | AARCHIV | Rüstzustände der letzten 90 Tage und beendete Aufträge der Maschine |
| Nachträgliche Stillstände | optional (seit 05.11. aus) | nicht übernommen |

## 3. Einrichten

1. INCLUDIS-Server mit Stammdaten (Maschinen, Werkzeuge, Artikel, Stillstandsgründe, Kalender). Je mehr Vergangenheit, desto realistischer: Stillstandshäufigkeit, Artikelwechsel und Gründe werden aus den letzten 30 bzw. 90 Tagen abgeleitet; ohne Vergangenheit gelten Standardwerte.
2. API-Schlüssel im Server eintragen (`Includis:ApiKeys`) und in `appsettings.json` des Simulators unter `Simulator:Server`.
3. Keine echte Datenerfassung auf den simulierten Maschinen. Maschinen mit eingetragener Signalquelle (außer `sim…`) werden ausgelassen.
4. `inclsim pruefen` (nur lesend): Verbindung, Stammdaten, welche Maschinen simuliert würden, Stillstandsstatistik je Maschine, doppelte Werkzeugnummern, Gewichtung der Gründe.
5. Starten: `inclsim`. Mit `--Simulator:DryRun=true` wird nur protokolliert, nichts gesendet.
6. Optional `StartAt`: bis dahin wartet der Simulator.

```bash
dotnet run --project src/Includis.Simulator -- pruefen
dotnet run --project src/Includis.Simulator
```

```json
"Simulator": {
  "Server": { "Url": "https://demo.includis.com", "ApiKey": "…" }
}
```

Für ein dauerhaftes Demosystem den Simulator neben dem Server laufen lassen (Konsole, Aufgabenplanung oder systemd). Nach einem Neustart übernimmt er die laufenden Aufträge; geplante Enden und Rüstzeiten stehen in `inclsim-state.json`.

## 4. Welche Maschinen

Alle Arbeitsplätze der Art „Maschine“ (keine Handarbeitsplätze) ohne echte Signalquelle; optional feste Liste `Machines`.

## 5. Takt und Zufall

- Takt 1 s. Lauf/Stillstand und Takte werden ereignisgenau gerechnet: jedes Signal hat den exakten Zeitpunkt, auch wenn der Simulator hinterherhängt (über 1000 fällige Hübe werden zu einem Signal zusammengefasst).
- Zufall mit festem Seed (20261102). Verteilungen: gleichverteilt, exponential (Laufzeiten), log-normal (Stillstandsdauern), normal (Taktstreuung), gewichtet (Gründe). Raten „x pro Tag“ werden je Takt mit x / 86 400 ausgelöst.
- Ist der Server nicht erreichbar, werden die Signale gepuffert und in Reihenfolge nachgeliefert.

## 6. Lebenszyklus einer Maschine

```
Kein Auftrag ──► Rüsten ──► Produktion ──► Pause ──► Rüsten ──► …
     ▲                                         │
     └──────── (kein Auftrag gefunden) ◄───────┘
```

**Programmstart:** aktiver Auftrag aus dem Live-Status.
- Produktion: Maschine läuft zunächst. Geplantes Ende = Start + 2…3 Tage (Start aus der Zustandsdatei, sonst Beginn des Rüstzustands). Liegt es in weniger als 30 min: Ende in 30…240 min. Bisherige Hübe aus den Auftragskennzahlen.
- Rüsten oder Unterbrochen: Rüstdauer, danach Starten. Abrüsten: wird gleich beendet.
- Kein Auftrag: Suche gestaffelt 10…120 s nach dem Start.

**Nächsten Auftrag wählen:** geplante Aufträge der Maschine, nicht im Fertigungsverbund, deren Werkzeuge auf keiner anderen Maschine stecken. Auswahl: Reihenfolge der Plantafel, dann kleinste Nummer; wahlweise zufällig. Scheitert das Rüsten (z. B. Folge-Arbeitsgang noch nicht freigegeben), wird der Auftrag in diesem Lauf nicht mehr gewählt. Die Auswahl läuft für alle Maschinen nacheinander, damit nie zwei Maschinen dasselbe freie Werkzeug nehmen.

**SIM-Auftrag anlegen**, wenn kein geplanter Auftrag da ist:
- Vorlage: letzter Auftrag der Maschine laut Rüstzuständen, sonst letzter Auftrag der Maschine, sonst irgendein Auftrag des Werks.
- Artikel: zufällig aus den Artikeln, die auf der Maschine schon liefen, möglichst ein anderer als in der Vorlage. Sollmenge, Solltakt, Kavitäten, Werkzeug und Rüstzeit vom letzten Auftrag mit diesem Artikel.
- Nummer `SIM` + JJMMTTHHMM + `-` + Maschine, z. B. `SIM2612141105-M03`.
- Werkzeug belegt: freies Werkzeug mit eindeutiger Nummer, das den Artikel kann (bevorzugt eines, das ihn schon hatte). Sonst kein Auftrag, neue Suche in 15 min.

**Rüsten:** Statuswechsel „Rüsten“ (optional mit Rüstgrund `SetupReasonCode`). Maschine steht. Rüstdauer = Sollrüstzeit × 0,8…1,5, ohne Sollrüstzeit 30 min.

**Starten:** Statuswechsel „Produktion“. Anlauf-Stillstand 120…280 s. Geplantes Ende: Start + 2…3 Tage. Scheitert es: neuer Versuch in 5 min.

**Beenden**, wenn das geplante Ende erreicht ist oder Hübe × Kavitäten ≥ Sollmenge × 1,1 (frühestens 30 min nach dem Start). Danach Pause 1…15 min. Scheitert es: neuer Versuch in 15 min.

Nicht simuliert: Unterbrechen, Fertigungsverbund, Optimieren, Mustern, Ausschuss- und Gutmengenbuchungen, Handarbeitsplätze.

## 7. Lauf und Stillstand

**Statistik je Maschine** (einmal beim Start): Stillstände der letzten 30 Tage ohne Rüsten und Betriebsarten, ohne Stillstände über 8 h, nur beendete. Stillstände pro Tag = Anzahl / 30, typische Dauer = Median. Unter 3 Stillständen: 12 je Tag, Median 8 min. Danach Häufigkeit je Maschine einmalig ±15 %.

- Laufzeit bis zum nächsten Stillstand: exponentialverteilt, Mittelwert = 24 h / Stillstände pro Tag − mittlere Stillstandsdauer (mindestens 4 min); mindestens 60 s.
- Stillstandsdauer: log-normal um den Median, σ = 0,8; 20 s … 240 min.
- Beispiel: Median 5 min, 12 je Tag → mittlere Stillstandsdauer 6,9 min, mittlere Laufzeit 113 min.

## 8. Takte und Prozessdaten

Solltakt des Auftrags (sonst 30 s). Jeder Zyklus: Solltakt × (1 + Abweichung), normalverteilt 3 %, höchstens ±10 %, mindestens 0,5 s. Am Ende eines Zyklus: „Taktzeit“ (Sekunden) und „Stückzahl“ (1 Hub). Nur im Lauf; beginnt ein Stillstand mitten im Zyklus, ist der Zyklus verloren.

Prozessdaten alle 10 s: Kanal „Temperatur“ (steigt im Lauf, fällt im Stillstand, 150…240) und Kanal „Energie“ (Zählerstand kWh, im Lauf schneller). Abschalten mit `ProcessData: false`.

## 9. Gründe nachbuchen

- Im Schnitt 5 Buchungen je Maschine und Tag (Vorlage).
- Gewählt wird ein beendeter Stillstand (kein Kurzstillstand) ohne Grund oder mit dem Standardgrund, Beginn in den letzten 12 h, gleichverteilt.
- Grund gewichtet nach der Häufigkeit in den letzten 90 Tagen; nie: Standardgrund, Rüsten und Betriebsarten, `ExcludedCodes`. Ohne Vergangenheit gleichverteilt.
- Gebucht wird als API-Schlüssel ohne Benutzer oder mit `PersonnelNumber` als Werker.

## 10. Protokoll

Tageslog `logs/inclsim-JJJJMMTT.log` mit den Bereichen Start, Auftrag, Signal, Stillstand, Warnung, Zusammenfassung. Die Zusammenfassung (alle 30 min) zählt Hübe, Läuft-Wechsel, gerüstet, gestartet, beendet, angelegt, Gründe, Warnungen und Phasen sowie laufende Maschinen, Maschinen mit Auftrag und Stillstände laut Server.

## 11. Parameter

Alle Werte in `appsettings.json`, Abschnitt `Simulator`, oder auf der Kommandozeile (`--Simulator:Orders:PauseMaxMinutes=5`). Beschreibung und Standardwerte in `SimOptions.cs`.

## 12. Erprobt (14.12.2026)

Gegen einen Server mit Vorführdaten (8 Maschinen): SIM-Aufträge, Rüsten, Starten, Beenden, Gründe und Prozessdaten kommen an; Neustart übernimmt laufende Aufträge.
