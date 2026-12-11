# UI-Richtlinien INCLUDIS 10.1

Zwei Bereiche, zwei Regelwerke:

| Bereich | Seiten | Grundlage |
| --- | --- | --- |
| Überwachen und Bedienen | Leitstand, Werkstatt-Terminal | ISA-101 (High-Performance HMI) |
| Planen, Auswerten, Verwalten | alle übrigen Seiten | Microsoft Fluent 2 |

Beide nutzen dieselben Grundwerte (Schrift, Abstände, Ecken), damit sich das System wie eines anfühlt. Umgesetzt in `src/Includis.Web/wwwroot/app.css`.

## Grundwerte (Fluent 2)

- **Schrift**: Segoe UI (Windows), sonst Systemschrift. Grundgröße 14/20 px. Stufen: 12 (Hinweis), 14 (Text), 16 (Zwischentitel), 20 (Abschnitt), 28 (Seitentitel).
- **Abstände**: Raster 4 px; übliche Abstände 8, 12, 16, 24, 32.
- **Ecken**: 4 px für Bedienelemente, 8 px für Flächen.
- **Flächen**: Seite #FAFAFA, Karten weiß mit dünnem Rand #E0E0E0 und flachem Schatten.
- **Text**: #242424 (Haupttext), #616161 (Nebentext). Kontrast mindestens 4,5 : 1.
- **Akzent**: ein Blau (#0F6CBD) nur für Bedienung: primäre Schaltfläche, Links, Auswahl, Fokus. Je Seite höchstens eine primäre Schaltfläche.

## Seitenaufbau

1. **Seitenkopf**: Titel, eine Zeile Erklärung, rechts die Aktionen der Seite.
2. **Filterleiste**: alle Filter in einer Zeile, Ergebnis aktualisiert sich ohne extra Klick, wo möglich.
3. **Kennzahlkacheln**: höchstens 6, Wert groß, Bezeichnung klein, Vergleich darunter.
4. **Inhalt**: Tabellen und Diagramme in Karten mit Überschrift.

Navigation links, nach Aufgaben gruppiert: Produktion, Planung, Analyse, Stammdaten, Verwaltung.

## Tabellen

- Zahlen rechtsbündig, Text linksbündig, Einheiten im Spaltenkopf statt in jeder Zelle.
- Kopfzeile fixiert, Zeilenhöhe 36 px, keine Zebrastreifen, Trennlinie zwischen Zeilen.
- Zeilenaktionen rechts, als Textschaltflächen.

## Diagramme

- Achsen beschriftet, Einheit an der Achse, Zielwert als gestrichelte Linie mit Beschriftung.
- Eine Farbe für die Daten (Akzent), Rot/Orange nur für Werte außerhalb der Grenzen.

## ISA-101: Leitstand und Terminal

- **Grau als Grundfläche**: Hintergrund #E6E6E6, Elemente in Weiß und Grautönen. Der Normalzustand sieht ruhig aus.
- **Farbe nur bei Abweichung**, immer zusätzlich mit Form und Text (nie Farbe allein):

| Stufe | Bedeutung | Darstellung |
| --- | --- | --- |
| Normal | läuft, im Takt | grün, ● „Läuft“ (Festlegung 11.12.: Läuft ist immer grün, auch in Laufzeitbalken) |
| Hinweis | geplanter Zustand: Rüsten, Wartung, kein Auftrag | grau umrandet, ○ mit Text |
| Warnung | steht ungeplant, Takt außerhalb Toleranz, Werkzeug bald fällig, offene Aufgabe | gelb #FFD24D, ▲ |
| Alarm | ungebuchter Stillstand über Alarmgrenze, Werkzeug überschritten, Prozessgrenze | rot #C50F1F, ◆ |

- **Analoge Anzeigen statt nackter Zahlen**: Verfügbarkeit, Leistung, Qualität und OEE als Balken mit Zielmarke; die Zahl steht daneben.
- **Feste Positionen**: Maschinen behalten ihren Platz (Gruppe, Nummer), damit man sie wiederfindet.
- **Terminal**: eigenes Layout ohne Büronavigation, Bedienflächen mindestens 56 px hoch, Schrift ab 16 px, Aktionen neutral (nicht rot/gelb/grün), nicht mögliche Aktionen ausgeblendet statt nur ausgegraut, Stillstandsgründe als große Kacheln.

## Werkstatt-Terminal (Full HD, Touch)

- Ausgelegt auf 1920 × 1080 ohne Scrollen, kein Seitenmenü. Kopfzeile: Arbeitsplatz-Auswahl (große Kachelliste), Uhr, angemeldeter Werker, Sprache.
- Links der Zustand (ISA-101), rechts Reiter: Auftrag, Stillstände ohne Grund (mit Anzahl), Mengen buchen, Aufgaben, Zeichnungen.
- Anmeldung nach zentraler Einstellung: Ziffernfeld für Personalnummer, Ausweisfeld mit Fokus, oder Kennwort.
- Zahlen über eigenes Ziffernfeld, Mengen zusätzlich per +1/+5/+10/+25.
- Handarbeitsplätze zeigen „Gutteile melden“ und „Mitfertigen“ statt Stillstandsbuchung.

## Laufzeiten und Maschinenübersicht

- Laufzeiten: eine Zeile je Arbeitsplatz, Zeitachse über Schicht/24 h/Tage. Grau = läuft, schraffiert = außerhalb Plan, gelb = Stillstand ohne Grund, hell = gebucht. Stillstände per Klick auswählen, mehrere gleichzeitig buchen.
- Maschinenübersicht: eine Zeile je Arbeitsplatz, sortierbar, Filter „Mit Hinweis“ und „Stehen“.
