# Übernahme aus INCLUDIS 8.5

## Was heute schon geht

Stammdaten lassen sich über **Weitere Stammdaten → Import** als CSV übernehmen (Semikolon, erste Zeile Spaltenköpfe). Vorhandene Einträge werden über die Nummer erkannt und aktualisiert, ein Import kann also mehrfach laufen.

| Art | Spalten |
| --- | --- |
| Maschinen | `Nummer;Name;Gruppe;Kurzstillstand_s` |
| Werkzeuge | `Nummer;Name;Multiplikator;Standmenge` |
| Artikel | `Nummer;Name;Solltakt_s` |
| Stillstandsgründe | `Kuerzel;Name;Geplant;Kategorie` |
| Benutzer | `Login;Name;Personalnummer;RFID;Rolle` (nur mit Recht „Benutzer verwalten“) |

Offene Aufträge kommen wie aus dem ERP über den Auftragsimport.

## Was noch fehlt: Historie

Für die Übernahme der Historie (Laufzeiten, Stillstände mit Gründen, Mengen, Ausschuss, Aufträge) wird das Datenbankschema von INCLUDIS 8.5 gebraucht. Geplantes Vorgehen:

1. **Bestandsaufnahme**: Tabellen und Felder von 8.5 zu Maschinenzuständen, Stillstandsbuchungen, Auftragsereignissen, Zählerständen und Ausschuss; Zeitzone und Auflösung der Zeitstempel.
2. **Zuordnung**: 8.5-Zustände auf Signale (`Running`, `Stroke`, `CycleTime`) bzw. direkt auf Laufintervalle; Stillstandsbuchungen auf `DowntimeAssignment`; Auftragsereignisse auf `OrderEvent`.
3. **Übernahme-Werkzeug**: Kommandozeile, die direkt aus der 8.5-Datenbank liest, Schritt für Schritt je Maschine und Monat, wiederholbar.
4. **Abgleich**: Kennzahlen für einige Monate in 8.5 und 10.1 nebeneinander; Abweichungen erklären (z. B. geänderte Rechenwege für Kurzstillstände).

Die Kennzahlen werden in 10.1 immer aus den Rohdaten berechnet. Übernommene Historie wird deshalb nach den Regeln von 10.1 ausgewertet, auch rückwirkend.
