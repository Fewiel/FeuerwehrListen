# Führungshilfen

Unterlagen für die Einsatzleitung im Mitgliederbereich (`/fuehrungshilfen`, Kachel unter „Mein Bereich“):
Alarmstichworte, Nachalarmierung, Telefonnummern, Merkregeln, Merkblätter, Websites.

**Im Quellcode stehen keine Einsatzunterlagen.** Jede Feuerwehr spielt ihre eigenen Inhalte als Paket ein.
Texte aus Taschenkarten, Merkblättern und Führungskarten sind oft urheberrechtlich geschützt, Telefonnummern
vertraulich – beides gehört nur in das Paket, nicht in dieses öffentliche Repository.

## Einrichten

1. *Verwaltung → Einstellungen → Führungshilfen*: „Mit Beispiel starten“ oder ein eigenes Paket einspielen.
2. Den Bereich **Führungshilfen** je Mitglied, Benutzer oder Gerätekonto unter „Bereiche“ freigeben.
3. Zum Ändern: „Paket herunterladen“, `inhalt.json` bearbeiten, wieder einspielen. Ein Paket ersetzt immer
   alles. Bei einem Fehler nennt die Meldung die Stelle, und die alten Inhalte bleiben stehen.

Ohne Paket ist der Bereich ausgeschaltet. Die Dateien liegen im Datenverzeichnis unter `fuehrungshilfen/`
und überstehen Updates. Sie sind nur mit dem Modulrecht `commandaid` abrufbar.

## Paket

ZIP mit `inhalt.json` und den Dateien, die darin genannt sind (`.pdf`, `.png`, `.jpg`, `.webp`, `.bin` für die Karte; Namen ohne
Umlaute und Leerzeichen). Höchstens 60 MB, entpackt 120 MB. Enthält das Paket keine Dateien, genügt die
`inhalt.json` allein. Ein Reverse-Proxy davor muss Uploads dieser Größe zulassen (nginx: `client_max_body_size`).

```json
{
  "format": 1,
  "title": "Führungshilfen",
  "status": "Stand 12/2026",
  "start": ["alarm"],
  "pages": [
    { "id": "alarm", "title": "Alarm und Kräfte", "entries": ["telefon", "merkblatt"] },
    { "id": "telefon", "title": "Telefonnummern", "source": "Quelle: …",
      "blocks": [ { "type": "phones", "rows": [ { "label": "Leitstelle", "text": "112" } ] } ] },
    { "id": "merkblatt", "title": "Merkblatt", "info": "Herausgeber, Stand", "file": "merkblatt.pdf", "images": ["merkblatt-1.webp"] }
  ]
}
```

`start` nennt die Seiten im Hauptmenü. Eine Seite ist entweder

* ein **Menü** (`entries`: Ids der Unterseiten),
* ein **Dokument** (`file`: PDF, `images`: die Seiten als Bilder – Handys zeigen PDF in installierten Apps
  unzuverlässig, darum beides angeben),
* ein **Einsatzwerkzeug** (`tool`, siehe unten) oder
* eine **Übersicht** (`blocks`: Bausteine von oben nach unten).

| `type` | Felder | Darstellung |
|---|---|---|
| `heading`, `paragraph` | `text` | Zwischenüberschrift, Absatz |
| `bullets` | `items` | Aufzählung |
| `facts` | `rows` (`label`, `text`) | Bezeichnung und Angabe |
| `letters` | `rows` (`label`, `text`) | Merkregel mit großen Anfangsbuchstaben |
| `phones` | `rows` (`label`, `text` = Nummer) | Antippen öffnet das Telefon |
| `websites` | `rows` (`label`, `text`, `url`) | Link nach außen |
| `picture` | `file`, `text` (Beschreibung) | Bild, vergrößerbar |
| `keywords` | `keywords` (`name`, `group`, `forces`, `others`) | Alarmstichworte |
| `keywordSearch` | – | Nachalarmierung |
| `link` | `page` | Schaltfläche zu einer Seite |
| `checklist` | `list` (siehe unten) | Checkliste |
| `timer` | `id`, `text` | Uhr mit Start und Ende, z. B. Menschenrettung; freiwillig `number` (`id`, `text`, `max`): Zahl in der Uhr, z. B. Kräfteansatz in Gruppen |
| `deadline` | `id`, `text`, `minutes`, `items` (Hinweise) | Frist mit Restzeit, z. B. eine Meldefrist |
| `number` | `id`, `text`, `max` | Auswahl einer Zahl als eigener Kasten |
| `search` | `text` (Beschriftung), `entries` (`label`, `keys`, `rows`) | Suchfeld über viele Einträge, z. B. Kurzwahlen je Kreis; findet Kürzel aus `keys` und Text aus `label` |
| `fireIndex` | – | Graslandfeuerindex: Karten des Deutschen Wetterdienstes für heute und die vier Folgetage. Der Server holt sie von `www.wettergefahren.de`; eine Stufe je Ort gibt es dort nicht. Die Quelle bitte unter `source` der Seite nennen |
| `gauges` | `rows` (`label` = Name, `text` = Stationsnummer) | Pegelstände aus dem [Hochwasserportal NRW](https://hochwasserportal.nrw), Wert und Messzeit; ist das Portal nicht erreichbar, erscheint ein Hinweis statt alter Werte |

### Checklisten

```json
{ "type": "checklist", "list": {
    "id": "einsatz", "canSkip": true,
    "points": [
      { "text": "Erster Punkt", "detail": "Erläuterung" },
      { "text": "Mit Unterpunkten", "sub": { "id": "einsatz_unter", "title": "Unterpunkte", "points": [ { "text": "A" } ] } },
      { "text": "Mit eigener Seite", "heading": "Zwischenüberschrift", "page": "meldung" }
    ] } }
```

`canSkip`: zweites Antippen setzt ein rotes X für „nicht erforderlich“. `oneOf`: es gilt immer nur ein Punkt.
`report: "checked"` zeigt in der Lageübersicht nur die angekreuzten Punkte (für Meldegründe).
`numbered`, `note` (Hinweis darüber) und `freeText` (Beschriftung eines Textfelds) sind freiwillig. Unterpunkte
klappen auf, sobald der Punkt abgehakt ist. Jede Liste braucht eine eigene `id`: unter ihr und dem Text des
Punkts sind die Haken gespeichert.

### Einsatzwerkzeuge

| `tool` | Werkzeug |
|---|---|
| `persons` | Patientenübersicht: Personen je Einsatzabschnitt und Sichtungskategorien, Summen rechnet die App |
| `building` | Gebäudekontrolle: Haus aus Geschossen und Nutzungseinheiten, Antippen wechselt durchsucht / Brand / verraucht / offen |
| `planning` | Einsatzplanung: Tabelle Priorität, Gefahr / Problem, Taktik, Umsetzung, Nachforderung |
| `report` | Lageübersicht zur Seite in `topic`, z. B. `{ "id": "lage_brand", "title": "Lageübersicht", "tool": "report", "topic": "brand" }` |
| `supply` | Versorgungsrechner: Getränke, Verpflegung, Ablösung und Fläche aus Einsatzdauer, Kräften und Fahrzeugen, siehe unten |
| `waterRelay` | Wasserförderung über lange Wegstrecke: Schläuche, Pumpen und Druck auf der Karte geplant, siehe unten |
| `shuttle` | Pendelverkehr: Fahrtroute für Löschfahrzeuge, Umlaufzeit und gelieferte Wassermenge, siehe unten |
| `map` | Karte mit Orten, Räumen, Gefahrstoffausbreitung und Lagedarstellung, siehe unten |

Jedes Werkzeug gibt es einmal: Alle Seiten, die darauf verweisen, zeigen dieselben Eingaben.

Die **Lageübersicht** gibt nur wieder, was eingetragen ist, mit Uhrzeit; alles andere steht als „offen“ da.
Sie folgt den Bausteinen der Seite: Checklisten, Uhr, Frist, Zahl und verlinkte Werkzeuge. Gedruckt oder als
PDF gesichert wird sie über den Druckdialog des Geräts. Jede Seite mit Eingaben lässt sich auch einzeln drucken.

### Versorgungsrechner

```json
"supply": {
  "liters": 1, "litersHours": 1, "coldAfter": 3, "warmAfter": 5, "reliefAfter": 5, "areaFrom": 25, "areaTo": 50,
  "units": [ { "people": 50, "name": "Eigene Verpflegungseinheit" } ]
}
```

Der Abschnitt steht neben `pages`. Die Zahlen oben sind **nur Platzhalter**; die Richtwerte legt jede Feuerwehr selbst
fest (Quelle in `source` der Seite nennen). `liters` gilt je Person für `litersHours` Stunden und wird für längere
Einsätze je angefangenem Abschnitt fortgeschrieben. `coldAfter`, `warmAfter`, `reliefAfter`: Stunden bis Kalt- und
Warmverpflegung und bis zur Ablösung. `areaFrom`/`areaTo`: m² je Fahrzeug, ohne sie entfällt die Fläche. Aus `units`
nennt der Rechner die kleinste ausreichende Einheit.

### Karte

```json
"map": {
  "file": "karte.bin", "name": "Musterstadt", "lat": 51.95, "lon": 7.35, "weatherStation": "10315",
  "source": "Karte: © OpenStreetMap-Mitwirkende (ODbL), Overture Maps, Microsoft, Esri",
  "kinds":   [ { "id": "schule", "title": "Schulen", "letter": "S", "color": "#7A4B00", "critical": true } ],
  "places":  [ { "kind": "schule", "name": "Grundschule", "info": "Schulweg 1", "lat": 51.951, "lon": 7.352 } ],
  "criticalPlaces": [ { "kind": "schule", "name": "Musikschule", "info": "Schulweg 5", "notes": [ "Schlüssel im Rathaus" ], "lat": 51.954, "lon": 7.351 } ],
  "staging": [ { "name": "Festplatz", "info": "ca. 2.000 m²", "lat": 51.953, "lon": 7.349 } ],
  "care":    [ { "name": "Sporthalle", "info": "Schulweg 3", "lat": 51.952, "lon": 7.351 } ],
  "vehicles": [ { "name": "Musterstadt 01 HLF20 01", "sign": "FW_HLF20", "info": "Löschzug Mitte" } ]
}
```

Der Abschnitt steht neben `pages`. Die Kartendatei baut [`tools/karte/karte_bauen.py`](tools/karte/karte_bauen.py)
aus freien Kartendaten; `lat`/`lon` sind dieselben Werte wie beim Bauen. Die Karte braucht keinen Kartendienst im
Internet und bleibt nach dem ersten Öffnen im Speicher, bis die App geschlossen wird.

* **Orte**: Ein angetippter Ort oder jede andere Stelle der Karte zeigt mögliche Bereitstellungsräume (`staging`) und Betreuungsräume (`care`) im
  Umkreis von 300, 500 oder 1000 m, die Entfernung in Luftlinie. Es sind nur die eingetragenen Vorschläge.
* **Ortsarten** lassen sich über der Karte einzeln und darunter alle zusammen ausblenden. Das gilt für alle Karten bis zum nächsten
  „Neuen Einsatz“. Die Listen der betroffenen Orte bleiben vollständig. Die Taste „Kritische Infrastruktur“ hat für ihre Arten eine eigene Auswahl.
* **Kritische Infrastruktur**: Eine Taste blendet in den Karten (Orte, Gefahrstoff, Lagedarstellung,
  Starkregen; nicht in den Planern für Wasserförderung und Pendelverkehr) alle Orte der Arten mit `"critical": true` ein, dazu die aus `criticalPlaces`, die sonst nicht
  gezeigt werden. Antippen nennt Name, `info` und `notes`, in der Starkregenkarte auch die größte berechnete
  Wassertiefe direkt am Gebäude. Ohne solche Orte fehlt die Taste. Schutzbedürftige Anschriften wie Unterkünfte
  gehören nur in das eigene Inhaltspaket, nie ins Repository.
* **Gefahrstoffausbreitung**: Antippen setzt die Einsatzstelle. Gezeichnet werden der Gefahrenbereich (Vorgabe
  50 m nach FwDV 500) und windabwärts eine Keule, so lang und an der breitesten Stelle so breit wie der
  Schutzabstand. Verfahren: Emergency Response Guidebook 2024. Die App enthält **keine Stoffdaten**: Den
  Schutzabstand trägt die Einsatzleitung aus ihrer Stofftabelle ein, die App nennt nur die passende Spalte.
  Das ist eine grobe Abschätzung und ersetzt keine Messung.
* **Wind**: Vorhersage MOSMIX des Deutschen Wetterdienstes für `weatherStation` (Kennung aus dem
  [Stationskatalog](https://www.dwd.de/DE/leistungen/met_verfahren_mosmix/mosmix_stationskatalog.cfg)). Der Server
  holt sie von `opendata.dwd.de`; ohne Station oder Verbindung wird die Windrichtung von Hand eingestellt.

**Lizenzen:** OpenStreetMap-Daten stehen unter der [ODbL](https://www.openstreetmap.org/copyright), die
Quellenangabe in `source` ist deshalb Pflicht und steht immer in der Karte. Overture führt je nach Gebiet weitere
Quellen ([Übersicht](https://docs.overturemaps.org/attribution/)), die dazugehören. Daten des Deutschen
Wetterdienstes sind frei nutzbar, solange die Quelle genannt wird. Im Quellcode liegen keine Kartendaten.

### Starkregenkarte

```json
"heavyRain": {
  "steps":    [ { "label": "0 mm", "title": "Kein Starkregen" }, { "id": "selten", "label": "50 mm", "title": "Seltener Regen", "info": "50 mm in einer Stunde" } ],
  "depths":   [ { "color": "#CCECFF", "text": "10 bis 30 cm" }, { "color": "#0033CC", "text": "über 30 cm" } ],
  "detail":   { "prefix": "regen-nah", "edge": 2048, "tiles": [ [0, 0], [0, 1] ] },
  "overview": { "prefix": "regen-weit", "edge": 8192, "tiles": [ [0, 0] ] },
  "note": "Berechnung ohne Kanalnetz und Versickerung.",
  "links": [ { "label": "Quelle", "url": "https://example.org" } ]
}
```

Der Abschnitt steht neben `pages`, die Seite dazu hat `"tool": "heavyRain"` und nennt die Quelle in `source`; die Karte
selbst kommt aus `map`. Der Regler rastet nur auf den Stufen in `steps` ein, Zwischenwerte werden nicht geschätzt.

* Kacheln sind quadratische WebP-Bilder mit durchsichtigem Grund, Dateiname `prefix-id_i_j.webp`. Kachel `[i, j]`
  beginnt `i * edge` Meter östlich und `j * edge` Meter südlich vom Nullpunkt der Karte.
* `area` (freiwillig) ist das berechnete Gebiet als Vieleck aus `[x, y]` in Metern vom Nullpunkt. Außerhalb sagt die App
  beim Antippen, dass keine Angaben vorliegen.
* `detail` muss verlustfrei gespeichert sein: Beim Antippen liest die App die Tiefe aus der Farbe. `overview` wird
  nur herausgezoomt gezeigt.
* Fehlende Kacheln meldet schon der Import. Kann ein Bild später nicht geladen werden, steht das in der Karte.
* Bundesweite Daten: [Hinweiskarte Starkregengefahren](https://www.bkg.bund.de) des BKG, Lizenz
  [dl-de/by-2-0](https://www.govdata.de/dl-de/by-2-0). Quelle und Veränderungshinweis gehören in `source`.

### Wasserförderung über lange Wegstrecke

```json
"terrain": { "roads": "wege.bin", "heights": "hoehen.bin", "source": "Höhen: Land NRW, Digitales Geländemodell (dl-de/zero-2-0)" }
```

Der Abschnitt steht neben `pages`, die Seite dazu hat `"tool": "waterRelay"`; die Karte selbst kommt aus `map`.
Wasserentnahme und Einsatzstelle werden angetippt. Die App legt die Leitung auf den kürzesten Weg über Straßen und Wege
(ohne Autobahn und Kraftfahrstraße) oder als gerade Linien, Zwischenpunkte lenken sie um.

* **Rechenweg** (`Services/HoseLine.cs`): Reibung nach Tabelle ohne Zwischenwerte, 1 bar je 10 m Höhe, mindestens 1,5 bar
  Eingangsdruck, B-Schläuche zu 20 m, als Reserve zwei Schläuche je Pumpe und eine Pumpe je angefangene drei. Grundlage ist
  die Fachinformation 5.008 der Staatlichen Feuerwehrschulen Bayern, auf die das IdF NRW in der Lernunterlage B2-180
  verweist; die Beispiele der Unterlagen sind Unit-Tests. Es bleibt eine Planungshilfe.
* Beide Dateien benutzen Nullpunkt und Achsen der Kartendatei (x nach Osten, y nach Süden) und Zahlen als
  Zickzack-Varint. Sie dürfen mit gzip gepackt sein, das spart beim Laden viel; die Endung bleibt `.bin`.
* `roads`: `WEGE1\0`, Zahl der Texte, je Text Länge und UTF-8; Zahl der Knoten, je Knoten dx dy zum vorigen (0,2 m); Zahl
  der Straßen, je Straße Texte für Art, Unterart, Name und Angaben (JSON oder leer), Zahl der Kanten, Startknoten, je Kante
  Endknoten, Anteil an der Straße (Millionstel), Länge in dm, Zahl der Zwischenpunkte, je Punkt dx dy zum vorigen.
* `heights`: `HOEHE1\0`, Rasterweite in m, x und y der ersten Rastermitte in m, Spalten, Zeilen, dann zeilenweise von
  Nordwesten die Differenz zum vorigen Wert in dm; der Wert 0 heißt „keine Angabe“.
* **Quellen**: Wege aus Overture Maps / OpenStreetMap ([ODbL](https://www.openstreetmap.org/copyright), Nennung in
  `map.source`), Höhen aus dem Geländemodell des Landes, Nennung in `source`. Beides steht in der Karte.

### Pendelverkehr

Die Seite hat `"tool": "shuttle"` und benutzt `map` und `terrain` wie die Wasserförderung. Entnahme- und Übergabestelle
werden angetippt; die App sucht möglichst einen Rundkurs, wahlweise den kürzesten Weg.

* **Strecke** (`Services/ShuttleRoute.cs`): beachtet Einbahnregeln, Abbiegeverbote, Gewichts-, Höhen- und
  Breitengrenzen. Begegnen sich Fahrzeuge, nennt sie die Abschnitte und ob dort Platz ist (6,35 m Fahrbahn, langsam
  5,90 m, RASt 06). **Fehlt die Breite in den Kartendaten, steht das da**, bis jemand den Abschnitt als geprüft abhakt.
* **Rechnung** (`Services/Shuttle.cs`): Umlaufzeit = Füllen + Entleeren + Fahrt + Rüsten; ein Fahrzeug liefert
  Tankinhalt ÷ Umlaufzeit. Prüfbeispiele des IdF NRW und der LFS Baden-Württemberg sind Unit-Tests.
* **Fahrzeuge** kommen aus `vehicles` im Abschnitt `map`: Mit `"tank": 3000` ist der Wasservorrat in Litern bekannt,
  sonst schlägt die App den Mindestinhalt nach Norm vor („bitte prüfen“). Eigene Fahrzeuge lassen sich frei eintragen.
* In den Angaben der Straßen (`roads`) wertet die App `width_rules`, `lanes`, `access_restrictions`, `road_flags`,
  `road_surface` und `prohibited_transitions` aus, wie Overture Maps sie liefert.

### Lagedarstellung

Reiter der Karte: taktische Zeichen und Zeichnungen (Linie, Fläche, Kreis, Einsatzabschnitt), nach dem Vorbild von
[LAGEskizze](https://github.com/eftas/LAGEskizze). Zeichen lassen sich setzen, ziehen, oben und unten beschriften und
kommentieren. Zusätzliche Angaben im Inhaltspaket braucht sie nicht. Zeichen sind auf der Karte immer 8 m breit, also
kleiner als ein Haus, und wachsen beim Vergrößern mit ihr. Weit herausgezoomt bleiben sie gerade noch sichtbar, die
Beschriftung erscheint erst, wenn einzelne Häuser zu erkennen sind. Unter der Karte steht eine Direktauswahl
häufiger Zeichen (Liste in `SketchQuickSigns.razor`), „Alle Zeichen“ öffnet die vollständige Auswahl.

Wer möchte, hinterlegt in `vehicles` **örtliche Fahrzeuge**: `name` (höchstens 40 Zeichen, wird die Beschriftung unter
dem Zeichen), `sign` (Name aus `wwwroot/taktische-zeichen.json`) und `info` (Standort, wird mit durchsucht). Sie
erscheinen über das Suchfeld „Örtliche Fahrzeuge suchen“, nicht in den Zeichengruppen; ohne `vehicles` fehlt das
Feld. Fahrzeuge, die in `name` oder `info` den `name` der Karte nennen, stehen zusätzlich in der Direktauswahl, außer
mit „Reserve“ im Namen. Mit `picture` (Bilddatei im Paket, am besten 4:3 und etwa 480 Pixel breit) bekommt ein
Fahrzeug ein Foto; dann besteht die Direktauswahl nur aus den Fahrzeugen mit Foto, in der Reihenfolge des Pakets. Auf der
Karte steht immer das taktische Zeichen. Nur Fotos verwenden, an denen die Feuerwehr die Rechte hat. In einer gespeicherten oder exportierten Lage sind sie gewöhnliche, beschriftete Zeichen.

* **Räumliche Einsatzabschnitte** sind Vielecke mit Strichpunktgrenze und einem Schild für Bezeichnung und
  Abschnittsleiter. Sie werden als „EA 1“, „EA 2“ … durchgezählt und liegen unter Zeichen und Zeichnungen. In der
  Austauschdatei: `{"kind":"section","points":[[Breite,Länge],…],"color":"#0057B8","label":"EA 1","leader":"…","comment":"…"}`.
* Mehrere Lagen bleiben **im Browser des Geräts** (localStorage, Schlüssel `fw-lagen`). „Neuer Einsatz“ löscht sie
  nicht; das geht je Lage auf der Seite selbst.
* Export und Import als JSON-Datei (`"format": "efd-lage"`, Aufbau: `Models/SituationSketch.cs`), um eine Lage auf ein
  anderes Gerät zu bringen. Der Import legt immer eine neue Lage an.
* Die 185 Zeichen liegen in `wwwroot/taktische-zeichen.json`, gebaut mit
  [`tools/taktische-zeichen/zeichen_bauen.py`](tools/taktische-zeichen/zeichen_bauen.py). Sie stehen unter der
  **MIT-Lizenz**; der Lizenztext in `wwwroot/taktische-zeichen-lizenz.txt` muss dabeibleiben.

## Eingaben im Einsatz

Haken, Zeiten und Zahlen bleiben **im Browser des Geräts** (localStorage, Schlüssel `fw-einsatznotizen`) und gehen
nicht an den Server. Zwei Geräte zeigen also nicht dieselben Eingaben, und das Abmelden löscht sie nicht. „Neuer
Einsatz“ auf der Startseite der Führungshilfen löscht alles nach Rückfrage. Ist die App einmal geöffnet, laufen
Blättern und Eintragen auch ohne Netz weiter; zum Starten der App ist Netz nötig. Fristen lösen bei gesperrtem
Handy keinen Alarm aus.

**Nachalarmierung** vergleicht nur zwei Zeilen der eigenen Tabelle: das eingegebene Stichwort und das nächste
derselben Reihe (gleiche Buchstaben, nächsthöhere Zahl, z. B. F3 → F4; Zusätze wie `F3_Zusatz` zählen zu F3).
Es wird nichts ergänzt.
