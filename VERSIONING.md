# Versionsnummer

Die App-Version steht an **einer** Stelle: `Directory.Build.props` (`<Version>`), gilt für Server
und Client. Angezeigt wird sie im Mitgliederbereich unter *Mein Profil* (unter „Abmelden“) und
geliefert über `/client-api/app-context` (`version`).

## Schema: MAJOR.MINOR.PATCH

| Teil | Erhöhen bei | Beispiel |
|---|---|---|
| **MAJOR** | großer Umbau oder Änderung, die beim Ausrollen Handarbeit/Umstellung braucht | neues Design/WASM (2.0), Login-Pflicht + Mitgliederbereich (3.0) |
| **MINOR** | neue Funktion, neue Seite, neue Migration ohne Handarbeit | Abwesenheiten, Gerätekonten |
| **PATCH** | Fehlerbehebung, Text/Design-Korrektur ohne neue Funktion | Unterschriften-Fix |

Beim Erhöhen von MAJOR/MINOR wird der rechte Teil auf 0 gesetzt.

## Regel

* **Jeder Merge nach `master` erhöht die Version** – im selben Merge/Commit, passend zur größten
  Änderung darin (Feature → MINOR, nur Fixes → PATCH).
* Commit-Präfixe helfen bei der Wahl: `feat:` → MINOR, `fix:`/`design:` → PATCH,
  großer Umbau mit Hinweisen zum Ausrollen → MAJOR.
* Kein Tag/Branch-Zwang; die Nummer muss nur vor dem Push nach `master` stimmen, damit man am
  Gerät sieht, ob das Auto-Update (`auto-update.sh`, alle 5 Minuten) schon durch ist.

## Verlauf

* **1.x** – erste Version (Server-Blazor), ab Oktober 2025
* **2.x** – Design „Tagwache“, WebAssembly-Client, Kalender, Wachen-Erweiterungen (Juli 2026)
* **3.0.0** – Login-Pflicht mit IP-Whitelist, SSO-Provider, Mitgliederbereich mit Dienstausweis,
  Führungskreis, Gerätekonten, Login-Bremse, Einsätze zusammenlegen, Benutzer-Mitglied-
  Verknüpfung, Abwesenheiten im Voraus (November 2026)
* **3.1.0** – Eintragen in Anwesenheits-, Einsatz- und Wachenlisten mit dem Dienstausweis-QR
* **3.2.0** – Führungskreis: Protokollführung (im Kalender wählbar), Punkte ablehnen, Tagesordnung
  versenden, Aufgaben an alle Mitglieder mit Notizen/Status im Mitgliedsbereich, Aufgabe → Tagespunkt,
  Protokollversand an die Anwesenden
* **3.2.1** – Abwesenheiten landen nur auf der Liste der eigenen Einheit
* **3.2.2** – Mitgliederbereich: Tab-Leiste fest unten (nicht hinter Android-Navigation), kein Scrollen ohne Inhalt, nächste 4 Termine
* **3.2.3** – Mitgliederbereich: kein seitliches/leeres Scrollen, keine graue Fläche unter dem Inhalt
* **3.3.0** – Protokoll: Abschnitte „Informationen“ (vorab) und „Aus den Bereichen“ (danach), Admin kann Protokolle endgültig löschen
* **3.3.1** – Mängelliste mobil: Karten statt Tabelle, Filterleiste, Detail als Vollbild
* **3.3.2** – Mängelliste zeigt standardmäßig nur offene und in Arbeit befindliche Mängel
* **3.4.0** – Mängel mit Fotos (Nextcloud, <Basis Mängel>/JJJJ/<MangelID>), eigener Basisordner in den Einstellungen
* **3.4.1** – Fix: Fotos beim Melden eines Mangels landen im richtigen Ordner
* **3.5.0** – Führungskreis: Themenbereiche und Bereiche über Sitzungen hinweg, Infos aus dem kleinen in den großen Kreis weitergeben
* **3.6.0** – Push-Benachrichtigungen (Mangel bearbeitet, neue Aufgabe, 1 h vor Dienstabend), „Meine gemeldeten Mängel“ im Mitgliederbereich
* **3.7.0** – Mängel: Notizen ohne Statusänderung (mit Push an die meldende Person)
* **3.8.0** – Mitgliederverwaltung: Lichtbild im Dialog „Zugang“ setzen (Admin/Benutzer)
* **3.8.1** – Bereich „Mängel“ für alle Mitglieder freigegeben (Migration 43), Standard für neue Mitglieder
* **3.9.0** – Kalender für alle Mitglieder freigegeben (Migration 44); einfache Mitglieder können nur noch ansehen (Ausnahme: Führungskreis-Sitzungen)
* **3.10.0** – Statistiken auch für Benutzer (nicht nur Admins)
* **3.10.1** – Statistik: Standardfilter „Gesamt“ (Anwesenheit war bei „Einsatzlisten“ immer 0), Entschuldigte zählen nicht als Anwesenheit
* **3.11.0** – Statistik: Teilnahme je Mitglied und Stichwort (sortierbare Matrix)
* **3.12.0** – Statistik: alle Mitglieder sichtbar, Mitglied anklickbar mit Einsätzen, Stichworten und Dienstabend-Teilnahme
* **3.12.1** – Kalender: mit Benutzer/Admin verknüpfte Mitglieder sehen Termine aller Einheiten
* **3.12.2** – Logo und PWA-Icon liegen im Datenordner und überleben Updates; manifest.json wird dynamisch erzeugt
* **3.12.3** – Buttons: einheitliche Farben für Hover/aktiv/gedrückt (kein weißer Text auf hellem Grund mehr)
* **3.12.4** – App-Icon: ohne eigenes PWA-Icon wird das hochgeladene Logo verwendet; Vorschau des aktuellen Icons in den Einstellungen
* **3.13.0** – Führungskreis: Suche über Protokolle, Punkte/Infos, Themen, Bereiche und Aufgaben (inkl. archiviert/erledigt)
* **3.13.1** – Dashboard: Dienste mit geöffneter Anwesenheitsliste nicht mehr zusätzlich als Termin
* **3.14.0** – Sicherheits-Härtung: Self-Calls nur noch an die feste interne Adresse, Standardpasswort
  wird beim Start ersetzt (neues Passwort im Container-Log), PBKDF2 für alle Passwörter, QR-Codes/PINs/
  API-Keys nur gehasht, Rollenänderung/Passwortwechsel beenden Sitzungen sofort (bestehende Anmeldungen
  bleiben beim Update erhalten), **Login immer Pflicht – IP-Whitelist, Netz-Schranke und Proxy-Auswertung
  entfernt, Kiosk nur über Gerätekonten**, Upload nur echter Bilder, abgeschlossene Listen nach 48 h nur mit
  Vollzugang, `/api` per Cookie nur für Admins, PKCE im SSO, Tag-Helfer ohne Pfad-Parameter,
  Auto-Update mit Fast-Forward-Prüfung und DB-Sicherung
* **3.15.0** – Einsatzführungsdienst: im Mitgliederbereich sehen, wer gerade Dienst hat und wer danach
  übernimmt (Dienstplan aus einer Excel-Datei auf OneDrive, eigener Bereich je Mitglied/Benutzer/Gerät)
* **3.16.0** – Führungshilfen: eigene Unterlagen für die Einsatzleitung im Mitgliederbereich (Alarmstichworte,
  Nachalarmierung, Telefonnummern, Merkregeln, Merkblätter), als Paket in den Einstellungen einzuspielen
* **3.17.0** – Führungshilfen: Checklisten mit Unterpunkten („erledigt“ / „nicht erforderlich“), Uhr für die
  Menschenrettung, Meldefrist mit Restzeit auf jeder Seite, Kräfteansatz; Eingaben bleiben auf dem Gerät
* **3.18.0** – Führungshilfen: Einsatzwerkzeuge (Patientenübersicht mit Sichtung, Gebäudekontrolle, Einsatzplanung)
  und Lageübersicht über alle Eingaben, druckbar bzw. als PDF
* **3.19.0** – Führungshilfen: eigene Karte ohne Kartendienst mit Orten, möglichen Bereitstellungs- und
  Betreuungsräumen, Windvorhersage des DWD und grober Abschätzung der Gefahrstoffausbreitung, druckbar
* **3.19.1** – Führungshilfen: Kräfteansatz in Gruppen direkt in der Uhr der Menschenrettung
* **3.19.2** – Führungshilfen: Keule erst mit eingetragenem Schutzabstand, Lageübersicht zeigt jede
  Checkliste samt Textfeld, Telefonnummern mit „(0)“ wählen richtig, Auswahlfelder der Karte passen
  aufs Handy; alte Sitzungen bleiben beim Umstellen der Passwort-Hashes angemeldet
* **3.20.0** – Führungshilfen: Versorgungsrechner nach eigenen Richtwerten und Suchfeld über viele Einträge
  (z. B. Kurzwahlen der Rufgruppen je Kreis), lange Seitentitel brechen auf dem Handy um
* **3.21.0** – Führungshilfen: Karten des Graslandfeuerindex vom Deutschen Wetterdienst
* **3.22.0** – Führungshilfen: Lagedarstellung nach dem Vorbild von LAGEskizze: taktische Zeichen und Zeichnungen auf
  der Karte, mehrere Lagen, Export/Import und Druck
* **3.22.1** – Führungshilfen: Lagedarstellung als Reiter der Karte statt als eigene Seite
* **3.22.2** – Führungshilfen: Umkreis auf der Karte um jede beliebige Stelle, nicht nur um hinterlegte Orte
* **3.22.3** – Führungshilfen: Druck der Lagedarstellung zeigt nur die Karte
* **3.23.0** – Führungshilfen: Pegelstände aus dem Hochwasserportal NRW
* **3.24.0** – Führungshilfen: aktueller und nächster EFD oben im Hauptmenü, bei jedem Öffnen frisch aus dem Dienstplan
* **3.25.0** – Führungshilfen: örtliche Fahrzeuge in der Lagedarstellung mit eigenem Suchfeld
* **3.26.0** – Führungshilfen: räumliche Einsatzabschnitte in der Lagedarstellung
* **3.27.0** – Führungshilfen: Starkregenkarte mit Regler für die Regenmenge
* **3.27.1** – Führungshilfen: Starkregenkarte nennt Stellen außerhalb des berechneten Gebiets
* **3.28.0** – Führungshilfen: Planer für die Wasserförderung über lange Wegstrecke (Schläuche, Pumpen, Höhenprofil)
* **3.29.0** – Führungshilfen: Planer für den Pendelverkehr (Strecke, Umlaufzeit, Wassermenge)
* **3.30.0** – Führungshilfen: kritische Infrastruktur in allen Karten, kürzere Texte in den Einsatzwerkzeugen
* **3.31.0** – Aktueller Einsatzführungsdienst auf „Mein Bereich“ und „Offene Listen“
* **3.31.1** – Führungshilfen: Wasserförderung und Pendelverkehr ohne die Taste „Kritische Infrastruktur“
* **3.32.0** – Führungshilfen: Karten ohne Bedienelemente auf der Karte, Orte einzeln und alle zusammen ausblendbar
* **3.32.1** – Führungshilfen: „Kritische Infrastruktur“ merkt sich ihre eigene Auswahl der Ortsarten
* **3.32.2** – Führungshilfen: Einsatzstelle lässt sich auch auf kritische Infrastruktur setzen, Ausdruck zum
  Pendelverkehr nennt das vorbelegte Tempo richtig, nicht speicherbare Lage bleibt beim Reiterwechsel erhalten,
  Import prüft Wege- und Höhendatei, alte Pegelwerte sind gekennzeichnet
* **3.32.3** – Führungshilfen: „Alle ausblenden“ steht unter der Karte neben „Kritische Infrastruktur“
* **3.32.4** – Führungshilfen: Tasten unter der Karte brechen auf schmalen Handys um, statt über den Rand zu ragen
* **3.33.0** – Führungskreis: Projekte (Status, Verantwortlich, Frist) für den großen und kleinen Kreis,
  im Protokoll anhängbar, mit Verlauf über die Sitzungen und zugeordneten Aufgaben (Migration 47).
  Die Führungshilfen (3.16.0 bis 3.32.4) sind wieder entfernt; der Einsatzführungsdienst bleibt, sein
  Kasten auf „Mein Bereich“ und „Offene Listen“ ebenso
* **3.33.1** – Führungskreis: Projekt- und Themenseite zeigen Punkte und Aufgaben nur noch dem Kreis, dem sie
  gehören; ein Projekt steht auch nach dem Vertagen höchstens einmal im Protokoll; abgeschlossene Protokolle
  behalten den Projektstand vom Abschluss (Migration 48); abgelehnte und abgeschlossene Projekte sowie
  Aufgaben mit unsichtbarem Projekt verhalten sich richtig
