# Einsatzführungsdienst

Zeigt, wer gerade Einsatzführungsdienst (EFD) hat, wer danach übernimmt und wer in den nächsten
sieben Tagen eingetragen ist: der aktuelle Dienst auf den Startseiten „Mein Bereich“
und „Offene Listen“, der ganze Plan auf `/einsatzfuehrungsdienst`.
**Standardmäßig ausgeschaltet**, bis ein Dienstplan hinterlegt ist.

## Einrichten

1. Dienstplan auf OneDrive freigeben („Jeder mit dem Link kann anzeigen“).
2. *Verwaltung → Einstellungen → Einsatzführungsdienst*: Link eintragen, „Dienstplan testen“, speichern.
3. Bereich „Einsatzführungsdienst“ bei den Mitgliedern, Benutzern oder Gerätekonten freigeben, die ihn
   sehen sollen. Admins und Benutzer mit Vollzugang sehen ihn immer.

Der Link steht nur in der Datenbank und ist nur für Admins sichtbar.

## Aufbau der Excel-Datei

* Blatt **Ressourcen**: Spalte A Name, Spalte B Kürzel.
* Je Monat ein Blatt **„Dezember 26“** oder „Dezember 2026“. Blätter ohne Jahreszahl werden ignoriert.
  * Kopfzeile (eine der ersten sechs Zeilen): ab Spalte B die Tage 1, 2, 3 …
  * darunter je Zeitbereich eine Zeile (höchstens sechs Zeilen), in Spalte A z. B. `06:00 Uhr - 18:00 Uhr`
    oder `18:00 Uhr - 6:00 Uhr am Folgetag`, in den Tagesspalten das Kürzel.

Leere Zellen erscheinen als „Niemand eingetragen“, unbekannte Kürzel unverändert.

## Verhalten

* Der Server lädt den Plan höchstens alle 10 Minuten neu und hält ihn nur im Speicher.
* Im Hauptmenü der **Führungshilfen** stehen oben der aktuelle und der nächste EFD, wenn das Mitglied auch den Bereich
  „Einsatzführungsdienst“ hat. Dort wird bei jedem Öffnen direkt bei OneDrive nachgefragt.
* Ist OneDrive nicht erreichbar, bleibt der letzte Stand sichtbar, mit Hinweis und Zeitpunkt.
* Der anonyme Abruf (`DutyRosterService.DownloadAsync`) nutzt denselben Weg wie die OneDrive-Webseite.
  Microsoft dokumentiert ihn nicht, er kann sich also ändern.
