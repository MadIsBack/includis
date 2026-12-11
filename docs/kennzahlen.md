# Kennzahlen und Formeln

Verbindliche Definitionen für INCLUDIS 10.1, übernommen aus INCLUDIS 8.5.
Umgesetzt in `src/Includis.Kpi`, geprüft durch `tests/Includis.Kpi.Tests`.

## O.E.E. – Gesamtanlageneffektivität

```
O.E.E. [%] = Verfügbarkeit [%] × Leistung [%] × Qualität [%]
```

| Faktor | Formel | Erklärung |
| --- | --- | --- |
| Verfügbarkeit (Nutzungsgrad) | Ist-Laufzeit / Soll-Laufzeit × 100 | Soll-Laufzeit = Plankapazität (Werkskalender) − geplante Stillstände |
| Leistung | Produziert × Soll-Takt / Ist-Multiplikator / Ist-Laufzeit × 100 | Verhältnis aus theoretisch benötigter und tatsächlicher Laufzeit |
| Qualität | Gut / Produziert × 100 | Gut = Produziert − Ausschuss |

Stillstände beeinflussen nie die Leistung, nur die Verfügbarkeit.

Wechseln die Kavitäten im Auftrag (z. B. 8 → 7), zählt jeder Abschnitt mit seinen Kavitäten: Produziert = Σ Hübe × jeweilige Kavitäten. Laufen mehrere Aufträge parallel aus einem Rüstzustand, teilen sie sich die Hübe: Die theoretische Laufzeit zählt jeden Hub einmal, je Auftrag mit seinem Anteil an den Kavitäten (Soll-Takt × Hübe × Kavitäten des Auftrags / Kavitäten gesamt). So bleibt die Leistung je Maschine richtig.

## Verfügbarkeit: zwei Sichten

| Kennzahl | Formel | Aussage |
| --- | --- | --- |
| Maschinenverfügbarkeit | Ist-Laufzeit / Gesamtzeit | reine elektrische Laufleistung, geplante Zeiten bleiben unberücksichtigt |
| Effektive Verfügbarkeit | Ist-Laufzeit / (Gesamtzeit − geplante Stillstände) | berücksichtigt Werkskalender und Gründe mit Status „geplant“ |

Beispiel: Schicht 8 h, Laufzeit 4 h, Stillstand 4 h (davon 2 h geplantes Rüsten, 2 h ungeplant):

```
Maschinenverfügbarkeit = 4 h / 8 h       = 50 %
Effektive Verfügbarkeit = 4 h / (8 h − 2 h) = 67 %
```

## Stillstände

- Ob ein Stillstandsgrund „geplant“ ist (aus der Soll-Laufzeit herausgerechnet) oder negativ in die Verfügbarkeit eingeht, stellt der Kunde je Grund ein. Die Einstellung gilt für alle Maschinen.
- Ungebuchter Stillstand: per Einstellung entweder ein eigener Standardgrund oder ganz ohne Grund. Die Zeit geht immer negativ in die Verfügbarkeit ein. Ein Standardgrund kann nachträglich durch den richtigen Grund ersetzt werden; die Kennzahlen werden aus den Rohdaten neu berechnet.
- Kurzstillstand: Stillstand unter der Schwelle der Maschine (Standard 60 s, je Maschine einstellbar).

## Auslastung

```
Auslastung [%] = (Plankapazität − Auftragsmangel) / Plankapazität × 100
```

Voraussetzung: Ein Stillstandsgrund mit der Kennung „Auftragsmangel“ ist angelegt.

## Mengenbegriffe

| Begriff | Definition |
| --- | --- |
| Multiplikator (Kavität) | Teile je Produktionszyklus. Zählerstand der Steuerung × Multiplikator = Stückzahl. |
| Produziert | Über die Steuerung erfasste Menge (Σ Takte × Auftragsmultiplikator). |
| Ausschuss | Manuell gebuchte Ausschussmenge – oder berechnet als Produziert − gemeldete Gutmenge (je nach Systemeinstellung). |
| Anfahrausschuss | Stückzahl, die im Zustand „Rüsten“ gezählt wurde. Gilt als Materialverbrauch und gehört nicht zur Produktion. Gute Anfahrteile können in die Produktion übernommen werden; sie zählen dann zu Produziert und Gut. |
| Gut | Gemeldete Gutmenge (automatisch, manuell oder aus dem ERP) bzw. Produziert − Ausschuss − Umlauf. |
| Umlauf(bestand) | Produzierte Menge, die noch nicht als Gut oder Ausschuss verbucht ist. |
| Restmenge | Soll − Gut bzw. noch zu produzierende Menge. |
| Ausschussquote | Ausschuss / Produziert × 100. |

## Taktzeit

| Begriff | Bedeutung |
| --- | --- |
| Soll-Takt [s] | Vorgabe aus Auftrag/Artikel |
| Ist-Takt [s] | zuletzt gemessene Taktzeit der Steuerung |
| Ø Takt | arithmetisches Mittel der gemessenen Takte (über Auftrag bzw. Zeitraum) |
| Soll-/Ist-Takt [Hub/min] | Takte pro Minute (= 60 / Takt [s]) |
| Soll-/Ist-Ausstoß [Teile/h] | 3600 / Takt [s] × Multiplikator |
| Taktzeittoleranz − / + [%] | Toleranzband je Maschine; außerhalb wird der Ist-Takt rot markiert und ggf. ein BDA-Job erzeugt |

```
Solllaufzeit [min] = Sollmenge × Soll-Takt [s] / Multiplikator / 60
```

## Schichtmodell und Produktionstag

Standard (je Kunde anpassbar): Ein Produktionstag dauert von 06:00 bis 06:00 Uhr des Folgetags.

| Schicht | Zeit |
| --- | --- |
| Schicht 1 (Früh) | 06:00 – 14:00 |
| Schicht 2 (Spät) | 14:00 – 22:00 |
| Schicht 3 (Nacht) | 22:00 – 06:00 (Folgetag) |

## Laufzeit außerhalb der Schichtzeit

Läuft die Maschine außerhalb der Schichtzeit (z. B. Überstunde ohne Kalendereintrag), erweitert diese Laufzeit automatisch die Plankapazität. Sie zählt damit in Verfügbarkeit, Leistung und Auslastung mit.
