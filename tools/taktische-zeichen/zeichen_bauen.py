#!/usr/bin/env python3
"""Baut FeuerwehrListen/wwwroot/taktische-zeichen.json aus dem Projekt LAGEskizze (MIT-Lizenz).

    git clone https://github.com/eftas/LAGEskizze.git
    python3 zeichen_bauen.py LAGEskizze ../../FeuerwehrListen/wwwroot

Braucht Node.js: "npx svgo" entfernt Kommentare und Editor-Angaben aus den SVG-Dateien. Die Zeichen liegen
im Original in einem Quadrat mit Platz fuer Text darueber und darunter; der leere Rand faellt hier weg.
"""
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

# Schreibfehler und leere Titel des Originals.
TITLES = {
    "THW_B1": "Bergungsgr. 1", "Einsatzabschnittsleiter": "Abschnittsleiter", "FW_LZ_ABC": "ABC-Zug",
    "THW_TZ-Bel_Beleuchtung": "Techn. Zug Beleuchtung", "Gefahr_Kampfmittel": "Gefahr, Kampfmittel",
    "Materialerhaltung": "Versorgungsst. Materialerhaltung", "FW_Fzg_blanko": "Feuerwehr-Fahrzeug", "FW_blanko": "Feuerwehr",
}
GROUPS = {5: "Gefahren / Maßnahmen", 2: "Führung", 1: "Feuerwehr", 3: "Rettungsdienst", 4: "THW"}
VIEW = "0 22 141.732 96"

source, target = sys.argv[1:3]
folder = os.path.join(source, "src/public/images/symbols")
text = open(os.path.join(folder, "symbols.js"), encoding="utf-8-sig").read()
listed = json.loads(re.sub(r",(\s*[\]}])", r"\1", text[text.index("{"):text.rindex("}") + 1]))["symbols"]

with tempfile.TemporaryDirectory() as tidy:
    subprocess.run(["npx", "--yes", "svgo@4", "-q", "-f", folder, "-o", tidy], check=True)

    def svg(name):
        content = open(os.path.join(tidy, name + ".svg"), encoding="utf-8").read()
        # Nur eingebettete Bilder, nichts Nachgeladenes.
        assert "<script" not in content and not re.search(r'href="(?!#|data:image/)', content), name
        head, rest = content.split(">", 1) if content.startswith("<svg") else (None, None)
        assert head, name
        head = re.sub(r'\s(width|height|viewBox|x|y|enable-background|style)="[^"]*"', "", head)
        return f'{head} width="141.732" height="96" viewBox="{VIEW}">{rest}'

    groups = [{"title": title, "signs": [{"name": s["name"], "title": TITLES.get(s["name"], s["title"]), "svg": svg(s["name"])}
                                         for s in listed if s["category"] == key]} for key, title in GROUPS.items()]

with open(os.path.join(target, "taktische-zeichen.json"), "w", encoding="utf-8") as out:
    json.dump(groups, out, ensure_ascii=False, separators=(",", ":"))
    out.write("\n")
with open(os.path.join(target, "taktische-zeichen-lizenz.txt"), "w", encoding="utf-8") as out:
    out.write("Taktische Zeichen aus dem Projekt LAGEskizze, https://github.com/eftas/LAGEskizze\n"
              "Zeichnungen ueberwiegend von Sebastian Ramrath, nach der Empfehlung fuer Taktische Zeichen im\n"
              "Bevoelkerungsschutz (SKK, 2010). Geaendert: verkleinert, leerer Rand entfernt, einzelne Titel berichtigt.\n\n")
    out.write(open(os.path.join(source, "LICENSE"), encoding="utf-8").read())
print(sum(len(g["signs"]) for g in groups), "Zeichen")
