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

ZIP mit `inhalt.json` und den Dateien, die darin genannt sind (`.pdf`, `.png`, `.jpg`, `.webp`; Namen ohne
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
| `timer` | `id`, `text` | Uhr mit Start und Ende, z. B. Menschenrettung |
| `deadline` | `id`, `text`, `minutes`, `items` (Hinweise) | Frist mit Restzeit, z. B. eine Meldefrist |
| `number` | `id`, `text`, `max` | Auswahl einer Zahl, z. B. Kräfteansatz in Gruppen |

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

Jedes Werkzeug gibt es einmal: Alle Seiten, die darauf verweisen, zeigen dieselben Eingaben.

Die **Lageübersicht** gibt nur wieder, was eingetragen ist, mit Uhrzeit; alles andere steht als „offen“ da.
Sie folgt den Bausteinen der Seite: Checklisten, Uhr, Frist, Zahl und verlinkte Werkzeuge. Gedruckt oder als
PDF gesichert wird sie über den Druckdialog des Geräts. Jede Seite mit Eingaben lässt sich auch einzeln drucken.

## Eingaben im Einsatz

Haken, Zeiten und Zahlen bleiben **im Browser des Geräts** (localStorage, Schlüssel `fw-einsatznotizen`) und gehen
nicht an den Server. Zwei Geräte zeigen also nicht dieselben Eingaben, und das Abmelden löscht sie nicht. „Neuer
Einsatz“ auf der Startseite der Führungshilfen löscht alles nach Rückfrage. Ist die App einmal geöffnet, laufen
Blättern und Eintragen auch ohne Netz weiter; zum Starten der App ist Netz nötig. Fristen lösen bei gesperrtem
Handy keinen Alarm aus.

**Nachalarmierung** vergleicht nur zwei Zeilen der eigenen Tabelle: das eingegebene Stichwort und das nächste
derselben Reihe (gleiche Buchstaben, nächsthöhere Zahl, z. B. F3 → F4; Zusätze wie `F3_Zusatz` zählen zu F3).
Es wird nichts ergänzt.
