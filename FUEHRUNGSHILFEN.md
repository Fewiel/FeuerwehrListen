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
  unzuverlässig, darum beides angeben) oder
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

**Nachalarmierung** vergleicht nur zwei Zeilen der eigenen Tabelle: das eingegebene Stichwort und das nächste
derselben Reihe (gleiche Buchstaben, nächsthöhere Zahl, z. B. F3 → F4; Zusätze wie `F3_Zusatz` zählen zu F3).
Es wird nichts ergänzt.
