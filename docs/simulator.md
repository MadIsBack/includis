# INCLSim für INCLUDIS 10.1

Stand: 14.12.2026. Übernahme des Testsimulators „InclSim“ aus INCLUDIS 8.5 auf 10.1. Projekt: `src/Includis.Simulator` (Programm `inclsim`), Tests: `tests/Includis.Simulator.Tests`.

Der einfache Signal-Simulator im Edge-Collector (`Sources: Simulator`) bleibt für Vorführungen. INCLSim ist der Testsimulator für lange, realistische Läufe und für den Vergleich zweier Installationen.

## 1. Zweck

INCLSim ersetzt Maschinen und Werker. Er erzeugt die Signale „läuft“, „Stückzahl“ und „Taktzeit“, führt Auftragswechsel aus (rüsten, starten, beenden) und bucht Stillstandsgründe nach, so wie es Maschinen und Werker im Betrieb tun.

Er schreibt in ein oder mehrere **Ziele** (INCLUDIS-Server). Mit zwei Zielen wird verglichen, ob beide aus denselben Eingaben dasselbe berechnen, z. B. SQL Server gegen PostgreSQL, alte gegen neue Version (Regressionstest) oder zwei Konfigurationen.

Grundregel wie in 8.5: Jede Entscheidung wird genau einmal getroffen („M12 steht jetzt“, „dieser Zyklus dauerte 31,4 s“) und mit demselben Zeitstempel an alle Ziele gesendet. Das erste Ziel ist führend: Stammdaten, Statistik und Auftragsauswahl kommen von dort.

INCLSim rechnet nichts aus, was INCLUDIS rechnen soll (keine Stillstandserkennung, keine Kennzahlen). Er liefert nur Rohdaten und Werkerbuchungen.

## 2. Unterschiede zu InclSim 8.5

| Thema | 8.5 | 10.1 |
| --- | --- | --- |
| Schreibweg | direkt in die Datenbank (SIGNAL_MASCHINE, PDE, TPM_STILLOG) | nur über die REST-API mit API-Schlüssel, wie Edge-Collector, Terminal und ERP |
| Auftragslogik | Bibliothek „CoWorkorder“, je Datenbank ein Hilfsprozess | Statuswechsel der API (`POST /api/orders/{id}/transition`) = dieselbe Logik wie am Terminal; Werkzeug-Sperre prüft der Server |
| Zuordnung A/B | gleiche Datenbank-Kopie, gleiche laufende Nummern | eigene Ids je Ziel; zugeordnet über Nummern (Maschine, Auftrag + Arbeitsgang, Werkzeug, Artikel) und Codes (Gründe) |
| Stückzahl | Zähler, relativ zum Datenbankwert, beim Rüsten/Start auf 0 | Impuls je Hub (`Stroke`, Wert = Anzahl); kein Zähler, kein Zurücksetzen nötig |
| COMMDATE / LASTCHANGE | alle 10 s bzw. bei jedem Wechsel | entfällt; jedes Signal hat seinen Zeitstempel |
| Stillstandserkennung | Dienst fragt im Rechenzyklus ab (30–90 s), daher 120 s Mindestdauer | Server rechnet exakt aus den Zeitstempeln. 120 s bleibt Standard, damit die Läufe vergleichbar bleiben; kürzere Werte sind möglich |
| TERMINIERT, Blockauftrag | wurden gefiltert | gibt es nicht; Aufträge im Fertigungsverbund werden ausgelassen (wie Kombi-Aufträge) |
| Auftragsarchiv (AARCHIV) | Artikel und Vorlagen der Maschine | Rüstzustände der letzten 90 Tage (`/api/machines/{nr}/setups`) und beendete Aufträge der Maschine |
| „nicht gebucht“ (Art 1) | Stillstandsart 1 | Stillstand ohne Grund oder mit dem Standardgrund für ungebuchte Stillstände |
| Nachträgliche Stillstände | optional (seit 05.11. aus) | nicht übernommen |
| Prozessdaten | – | optional Temperatur und Energiezähler (`ProcessData`) |

## 3. Vorbereitung

1. Ziele bereitstellen. Für A/B: dieselben Stammdaten in beiden Installationen (z. B. Datenbank sichern und als B wiederherstellen, oder Import aus derselben Quelle). Ids dürfen verschieden sein, Nummern und Codes müssen gleich sein.
2. In jedem Ziel einen API-Schlüssel eintragen (`Includis:ApiKeys`). Mit API-Schlüssel ohne Benutzer sind alle Aktionen erlaubt; mit `PersonnelNumber` wird als dieser Werker gebucht (braucht die Tätigkeiten).
3. Keine echte Datenerfassung auf den simulierten Maschinen. Maschinen mit eingetragener Signalquelle (außer `sim…`) werden standardmäßig ausgelassen.
4. `inclsim pruefen` (nur lesend): Verbindungen, Stammdaten je Ziel und Abgleich, welche Maschinen simuliert würden, Stillstandsstatistik je Maschine, doppelte Werkzeugnummern, Gewichtung der Gründe.
5. Probelauf mit `DryRun: true` (Standard in appsettings.json): alles wird entschieden und protokolliert, nichts gesendet. Dann `--Simulator:DryRun=false`.
6. Optional `StartAt`: bis dahin wartet der Simulator.

```bash
dotnet run --project src/Includis.Simulator -- pruefen
dotnet run --project src/Includis.Simulator -- --Simulator:DryRun=false
```

Zwei Ziele in `appsettings.json`:

```json
"Targets": [
  { "Name": "A", "Url": "https://mes-a.firma.local", "ApiKey": "…" },
  { "Name": "B", "Url": "https://mes-b.firma.local", "ApiKey": "…" }
]
```

## 4. Welche Maschinen

Alle Arbeitsplätze der Art „Maschine“ (keine Handarbeitsplätze), die in allen Zielen existieren, ohne echte Signalquelle; optional feste Liste `Machines`.

## 5. Takt und Zufall

- Takt 1 s. Je Maschine wird geprüft, was fällig ist. Lauf/Stillstand und Takte werden ereignisgenau gerechnet: jedes Signal hat den exakten Zeitpunkt, auch wenn der Simulator hinterherhängt (dann wird nachgezogen, mit richtigen Zeitstempeln; über 1000 fällige Hübe werden zu einem Signal zusammengefasst).
- Zufall mit festem Seed (20261102). Verteilungen: gleichverteilt, exponential (Laufzeiten), log-normal (Stillstandsdauern), normal (Taktstreuung), gewichtet (Gründe). Raten „x pro Tag“ werden je Takt mit x / 86 400 ausgelöst.

## 6. Lebenszyklus einer Maschine

```
Kein Auftrag ──► Rüsten ──► Produktion ──► Pause ──► Rüsten ──► …
     ▲                                         │
     └──────── (kein Auftrag gefunden) ◄───────┘
```

**Programmstart:** Aktiver Auftrag aus dem Live-Status von A (Vergleich mit den anderen Zielen, Unterschied → Abweichung).
- Produktion: Maschine läuft zunächst. Geplantes Ende = Start + 2…3 Tage (Start aus der Zustandsdatei, sonst Beginn des Rüstzustands). Liegt es in weniger als 30 min: Ende in 30…240 min. Bisherige Hübe aus den Auftragskennzahlen.
- Rüsten oder Unterbrochen: Rüstdauer neu (oder aus der Zustandsdatei), danach Starten.
- Abrüsten: wird gleich beendet.
- Kein Auftrag: Suche gestaffelt 10…120 s nach dem Start.

**Nächsten Auftrag wählen:** geplante Aufträge der Maschine (Status „angelegt“), die in allen Zielen existieren, nicht im Fertigungsverbund sind und deren Werkzeuge auf keiner anderen Maschine stecken (in keinem Ziel und nicht in der Simulation). Auswahl: kleinste Reihenfolge der Plantafel, dann kleinste Nummer; wahlweise zufällig. Scheitert das Rüsten (z. B. Folge-Arbeitsgang noch nicht freigegeben), wird der Auftrag in diesem Lauf nicht mehr gewählt. Die Auswahl läuft für alle Maschinen nacheinander, damit nie zwei Maschinen dasselbe freie Werkzeug nehmen.

**SIM-Auftrag anlegen**, wenn kein geplanter Auftrag da ist:
- Vorlage: letzter Auftrag der Maschine laut Rüstzuständen, sonst letzter Auftrag der Maschine, sonst irgendein Auftrag des Werks.
- Artikel: zufällig aus den Artikeln, die auf der Maschine schon liefen, möglichst ein anderer als in der Vorlage. Sollmenge, Solltakt, Kavitäten, Werkzeug, Rüstzeit vom letzten Auftrag mit diesem Artikel.
- Nummer `SIM` + JJMMTTHHMM + `-` + Maschine, z. B. `SIM2612141105-M03`; dieselbe Id in allen Zielen.
- Werkzeug belegt: freies Werkzeug mit eindeutiger Nummer, das es in allen Zielen gibt und das den Artikel kann (bevorzugt eines, das ihn schon hatte). Sonst kein Auftrag. Ein vorhandener SIM-Auftrag mit belegtem Werkzeug bekommt vor dem Rüsten ein freies.
- Gibt es keinen Auftrag: neue Suche in 15 min.

**Rüsten:** Statuswechsel „Rüsten“ in allen Zielen gleichzeitig (optional mit Rüstgrund `SetupReasonCode`). Maschine steht. Rüstdauer = Sollrüstzeit × 0,8…1,5, ohne Sollrüstzeit 30 min. Scheitert es in A: ohne Auftrag, neue Suche in 15 min.

**Starten:** Statuswechsel „Produktion“. Stückzahl gilt bis zum ersten Hub als unbekannt. Anlauf-Stillstand 120…280 s. Geplantes Ende: Start + 2…3 Tage. Scheitert es: neuer Versuch in 5 min.

**Beenden**, wenn das geplante Ende erreicht ist oder Hübe × Kavitäten ≥ Sollmenge × 1,1 (frühestens 30 min nach dem Start): „steht“ senden, ausstehende Signale senden, Statuswechsel „Beendet“, Pause 1…15 min. Scheitert es: neuer Versuch in 15 min.

Nicht simuliert: Unterbrechen, Fertigungsverbund, Optimieren, Mustern, Ausschuss- und Gutmengenbuchungen.

Geplante Enden und Rüstzeiten stehen in der Zustandsdatei (`inclsim-state.json`) und gelten nach einem Neustart weiter, solange derselbe Auftrag läuft.

## 7. Lauf und Stillstand

**Statistik je Maschine** (einmal beim Start, aus A): Stillstände der letzten 30 Tage ohne Rüsten und Betriebsarten, ohne Stillstände über 8 h, nur beendete. Stillstände pro Tag = Anzahl / 30, typische Dauer = Median. Unter 3 Stillständen: 12 je Tag, Median 8 min. Danach Häufigkeit je Maschine einmalig ±15 % (normalverteilt, mindestens 30 %).

- Laufzeit bis zum nächsten Stillstand: exponentialverteilt, Mittelwert = 24 h / Stillstände pro Tag − mittlere Stillstandsdauer (mindestens 4 min); mindestens 120 s.
- Stillstandsdauer: log-normal um den Median, σ = 0,8; 120 s … 240 min.
- Beispiel: Median 5 min, 12 je Tag → mittlere Stillstandsdauer 6,9 min, mittlere Laufzeit 113 min.

INCLSim legt keine Stillstände an. Sie entstehen nur, weil INCLUDIS das Signal „läuft“ auswertet.

## 8. Takte

Solltakt des Auftrags (sonst 30 s). Jeder Zyklus: Solltakt × (1 + Abweichung), normalverteilt 3 %, höchstens ±10 %, mindestens 0,5 s. Am Ende eines Zyklus: Signal „Taktzeit“ (Sekunden) und „Stückzahl“ (1 Hub). Nur im Lauf; beginnt ein Stillstand mitten im Zyklus, ist der Zyklus verloren. Die Kavitäten stecken nicht im Signal, INCLUDIS rechnet Teile = Hübe × Kavitäten aus dem Rüstzustand.

Ist ein Ziel nicht erreichbar, bleiben seine Signale in einer Warteschlange und werden in Reihenfolge nachgeliefert.

## 9. Gründe nachbuchen

- Rate: x je Maschine und Tag (Programmstandard 1, Vorlage 5).
- Gewählt wird ein beendeter Stillstand (kein Kurzstillstand) ohne Grund oder mit dem Standardgrund, dessen Beginn im Zeitfenster liegt (Standard 0…3 Tage, Vorlage 0…0,5 Tage), gleichverteilt.
- Grund gewichtet nach der Häufigkeit in den letzten 90 Tagen; nie: Standardgrund, Rüsten und Betriebsarten, `ExcludedCodes`. Ohne Buchungen in der Vergangenheit gleichverteilt.
- Die Zeile wird in jedem Ziel getrennt gesucht (gleiche Maschine, Beginn ± 120 s, nächstliegende). Fehlt sie in einem Ziel, wird in keinem gebucht → Abweichung.

## 10. Vergleich

Mit der Zusammenfassung alle 30 min, nur lesend, je simulierter Maschine:

| Tabelle | Zeilen | Zeitraum |
| --- | --- | --- |
| Schicht | Kennzahlen je Schicht (`/kpi/shifts`), Schlüssel Schicht + Beginn | ab Tag des Simulationsbeginns |
| Stillstand | Beginn; Ende, Kurzstillstand, Grund | ab Simulationsbeginn |
| Auftrag | vom Simulator angefasste Aufträge: Status, Soll, Takt, Kavitäten und alle Auftragskennzahlen | aktuell |
| Maschine | Live-Status | aktuell |

Regeln: Id-Felder werden ignoriert; nur stabile Werte (in allen Zielen seit dem letzten Durchlauf unverändert); fehlende Zeilen erst beim zweiten Mal; Zeitpunkte und Dauern bis 120 s gleich (jeder Server stempelt Auftragswechsel mit seiner Uhr); Zahlen bis 0,01 % gleich; jede Abweichung einmal im Log (höchstens 40 neue je Durchlauf), die aktuelle Liste in `logs/inclsim-abweichungen.csv`.

## 11. Protokoll

Tageslog `logs/inclsim-JJJJMMTT.log` mit den Bereichen Start, Auftrag, Abweichung, Signal, Stillstand, Vergleich, Zusammenfassung. Die Zusammenfassung zählt Hübe, Läuft-Wechsel, gerüstet, gestartet, beendet, angelegt, Gründe, Abweichungen und Phasen; je Ziel laufende Maschinen, Maschinen mit Auftrag und Stillstände seit Simulationsbeginn.

## 12. Parameter

Alle Werte in `appsettings.json`, Abschnitt `Simulator`, oder auf der Kommandozeile (`--Simulator:Orders:PauseMaxMinutes=5`). Standardwerte siehe `SimOptions.cs`; sie entsprechen denen von InclSim 8.5 (Abschnitt 13 dort), außer: Taktzeit in Sekunden (kein Faktor), Zahlentoleranz 0,01 %, kein Kommunikationszeitstempel.

## 13. Erfahrungen aus dem ersten Lauf (14.12.2026)

Zwei Instanzen mit Vorführdaten (A, B, verschiedene Ids), 8 Maschinen, beschleunigte Parameter: SIM-Aufträge, Rüsten, Starten, Beenden und Gründe liefen in beiden Zielen gleich. Stillstände waren auf die Sekunde gleich. Die einzigen Unterschiede lagen im Millisekundenbereich bei geplanten Stillstandszeiten (Rüsten) und daraus abgeleiteten Kennzahlen, weil jeder Server den Statuswechsel mit seiner eigenen Uhr stempelt. Daher die Toleranzen in Abschnitt 10. Neustart mit laufenden Aufträgen: alle übernommen, keine Abweichung.

## 14. Ausblick: Vergleich mit 8.5

Für die Abnahme „Kennzahlen stimmen mit 8.5 überein“ (Gate M1) kann ein zweites Ziel vom Typ „INCLUDIS 8.5“ ergänzt werden (`ITarget`): Signale in SIGNAL_MASCHINE, Auftragswechsel über CoWorkorder, Gründe in TPM_STILLOG. Dafür wird das 8.5-Datenbankschema gebraucht.
