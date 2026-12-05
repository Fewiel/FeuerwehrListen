# Login-Pflicht, Gerätekonten und Benutzerrechte

## Login-Pflicht – immer, aus jedem Netz

Ohne Anmeldung ist nichts erreichbar – auch nicht im Feuerwehrhaus. Es gibt **keine**
IP-Whitelist, keine „vertrauenswürdigen Netze“ und keine Proxy-Auswertung mehr (entfernt in
3.14.0, Migration 46 löscht die alten Einstellungen). Angemeldet ist:

* ein **Benutzer** oder **Mitglied** (Cookie `fw_auth`, 30 Tage, gleitend), oder
* ein **Gerätekonto** (Cookie `fw_device`, 2 Jahre) – so bleiben Kiosk-Geräte dauerhaft angemeldet.

Ohne Anmeldung:

* Seitenaufrufe werden nach `/login?returnUrl=…` umgeleitet,
* `/client-api/*` antwortet mit `401 {"error":"login_required"}`,
* das Menü zeigt nur noch den Login.

Ausdrücklich öffentlich (`NetworkAccessService.IsLoginGateExemptPath`): `/login`, die
Anmelde-Endpunkte (`/client-api/auth/login|qr|complete|logout|logout-redirect|me`),
`/client-api/app-context` (ohne Module und Einheiten-Namen), die **Dienstausweis-Prüfung**
(`/ausweis/{id}`, `/client-api/card-check/*` – nur Lichtbild + gültig/ungültig), Freigabe-Links
(`/approve/…`, `/nur-freigabe`), der SSO-Provider (`/sso/*`, leitet selbst zum Login), die externe
API (`/api/*`, eigener API-Key) sowie Blazor-Framework und statische Dateien (enthalten keine Daten).

Jede andere Seiten-Route leitet zum Login um – unabhängig vom `Accept`-Header.

**Server-Modus (alte Geräte, SignalR):** Im laufenden Circuit gibt es keinen HttpContext. Das
Geräte-Cookie und die Client-IP werden deshalb beim ersten Seitenaufruf mit Data Protection
versiegelt als Komponenten-Parameter mitgegeben (`CircuitClientContext`) und im Circuit wieder
entsiegelt – der Browser kann die Werte nicht fälschen. Die Self-Calls gehen immer an die feste
interne Adresse und reichen sie als `X-Fw-Device`/`X-Fw-Client-Ip` weiter (nur zusammen mit dem
prozess-geheimen `X-Fw-Internal` gültig).

**Client-Adresse:** Gewertet wird die direkte Verbindungsadresse – nur für die Login-Bremse und
„zuletzt gesehen“ bei Geräten, nie für Zugriffsentscheidungen.

## Login-Bremse (Brute-Force-Schutz)

Für alle Anmeldewege (Benutzer/Mitglieder/Geräte-Login, QR-Login inkl. Admin-PIN, API-Key,
SSO-Client-Secret), `LoginThrottle`:

* Jeder Fehlversuch wird künstlich verzögert – 300 ms je Fehlversuch auf das Konto plus
  50 ms je Fehlversuch der IP, höchstens 4 s. Zehn Fehlversuche kosten so ~20 s statt
  Millisekunden.
* 10 Fehlversuche auf ein Konto → Konto 15 Minuten gesperrt (auch für den Richtigen, HTTP 429
  mit `until`). 50 Fehlversuche von einer IP → IP 15 Minuten gesperrt. Erfolg setzt den
  Konto-Zähler zurück; Admin kann über `POST /client-api/admin/users/{id}/unlock` bzw.
  „entsperren“ beim Mitglied aufheben.
* Unbekannte Konten prüfen gegen einen Dummy-Hash, damit die Antwortzeit nicht verrät, ob es
  den Namen gibt.
* Mitglieder haben zusätzlich die dauerhafte DB-Sperre (5 Fehlversuche → 15 Minuten).
* Prüf-Links (`/client-api/card-check/*`) sind separat auf 30 Aufrufe/Minute je IP begrenzt.

Zähler liegen im Speicher (Neustart löscht sie) – als Bremse ausreichend.

## Gerätekonten (ELW, KdoW, Tablets mit wechselnder IP)

*Verwaltung → Benutzer → Rolle „Gerät“*

Für Kiosk-Geräte, die ohne persönlichen Login auf die Oberfläche sollen (ELW/KdoW, Tablets im
Gerätehaus). Das ist der **einzige** Weg zur Kiosk-Ansicht. Ablauf:

1. Gerätekonto anlegen (`elw1`, `tablet-gh` …), Bereiche wählen (Anwesenheit, Einsatz, Wachen,
   Mängel, Kalender), optional „Passwort-Vergabe erlaubt“ (nur Gerätehaus-Tablet). Langes
   generiertes Passwort, nur der Admin kennt es.
2. Auf dem Gerät einmal über die normale Login-Seite mit dem Gerätekonto anmelden. Der Server
   setzt ein eigenes Cookie `fw_device` (2 Jahre, HttpOnly) – **kein** Benutzer-Cookie.
3. Das Gerät zeigt ab dann die Kiosk-Ansicht mit den freigegebenen Bereichen, ohne
   Login-Umleitung. Es ist aber **kein Benutzer**: keine verwaltenden Aktionen (Listen schließen …), keine Verwaltung,
   kein Mitgliederbereich, kein Führungskreis, keine externe API.
4. Mitglieder/Admins melden sich auf dem Gerät zusätzlich normal an; nach dem Abmelden fällt
   das Gerät in den Kiosk-Zustand zurück (nicht auf den Login).

Kontrolle: Die Benutzerliste zeigt je Gerätekonto „n Geräte angemeldet“, zuletzt gesehen und
letzte IP. „Alle Geräte abmelden“, Passwortwechsel, Rollenwechsel oder Löschen sperren jede
Sitzung sofort (Token-Hash in `DeviceSession`, `RevokedAt`; 60 s Cache wird geleert).

Hinweise: Safari „Verlauf und Websitedaten löschen“ oder ein Zurücksetzen des Geräts entfernt
das Cookie → einfach neu anmelden. Liegt die App als Web-App auf dem Home-Bildschirm, dort
anmelden (iOS trennt die Daten von Safari). Alte iPads (Server-Modus): das Geräte-Cookie wird
wie die Client-IP versiegelt in den Circuit gereicht (`X-Fw-Device`, nur mit `X-Fw-Internal`).

## Benutzerrechte

*Verwaltung → Benutzer*

* **Vollzugang** – ganzes Tool inkl. abgeschlossene Listen und Archiv.
  Alle Bestandsnutzer haben per Migration 32 Vollzugang (`User.ModuleAccess = "*"`).
  Admins haben immer Vollzugang.
* **Nur ausgewählte Bereiche** – für neu angelegte Benutzer frei wählbar:

| Bereich | Schlüssel |
|---|---|
| Anwesenheitslisten | `attendance` |
| Einsatzlisten | `operations` |
| Brandsicherheitswachen (Liste + Detail) | `firesafety` |
| Brandsicherheitswachen nur über Direktlink | `firesafety-link` |
| Kalender | `calendar` |
| Mängel | `defects` |

Nicht freigegebene Bereiche sind im Menü ausgeblendet, auf der Übersicht nicht sichtbar,
als Seite gesperrt (Server leitet direkte Aufrufe zur Übersicht um, der Client zeigt
„Kein Zugriff“) und auf API-Ebene mit `403 module_blocked` gesperrt. „Listen & Daten“
(abgeschlossene Listen, Archiv) gibt es nur mit Vollzugang.

Rechte werden nicht im Cookie gespeichert, sondern je Request nachgeschlagen (60 s Cache,
beim Speichern sofort invalidiert) – Änderungen wirken ohne Neu-Login. Gelöschte Benutzer
verlieren ihre Sitzung sofort.

## Direktlink für Brandsicherheitswachen

Jede Wache hat eine zufällige `PublicId` (GUID, Altdaten per Migration 32 befüllt).
Auf der Wachen-Detailseite kopiert „Direktlink kopieren“ die Adresse `/wache/{PublicId}`.
Über den Link kann man sich eintragen; Abschließen, Bearbeiten und Austragen gehen nur über
die normale Wachen-Seite. Endpunkte: `GET /client-api/firesafetywatch-link/{publicId}`,
`POST /client-api/firesafetywatch-link/{publicId}/register`.

## Mitglieder-Konten (Mitgliederbereich)

Mitglieder melden sich mit Mitgliedsnummer + Passwort an (Rolle `Member`). Sie erhalten nur ihre
freigegebenen Bereiche und niemals:

* die externe API ohne Key (`/api/*`), Export-Token (`/token`),
* verwaltende Aktionen: Listen/Wachen schließen, Entschuldigungen, Einträge löschen, Adresse
  ändern, Serien, Anwesenheitslisten aus Terminen anlegen (`NetworkAccessService.IsMemberForbiddenPath`),
* „Listen & Daten“, Verwaltung, SSO-Login in Fremdsysteme.

## Sicherheits-Härtung (3.14.0)

* **Login immer Pflicht:** IP-Whitelist, Netz-Schranke, vertrauenswürdige Netze und
  Proxy-Auswertung sind entfernt. Kiosk nur noch über Gerätekonten. Die Passwort-Vergabe läuft
  nur auf einem Gerätekonto mit „Passwort-Vergabe erlaubt“ (plus Admin-Anmeldung).
* **Abgeschlossene Listen:** bleiben 48 Stunden nach dem Abschluss wie offene Listen erreichbar
  (Bericht am Kiosk nachtragen). Danach und archiviert nur Verwaltungskonten mit Vollzugang.
  Nachtragen in abgeschlossene Listen nur Admin/Benutzer.
* **Sitzungen:** Passwortwechsel, Rollen- oder Listen-Zugriffsänderung und Ändern der
  Benutzer-Mitglied-Verknüpfung beenden bestehende Anmeldungen sofort (Sicherheitsstempel im
  Cookie). Bestehende Anmeldungen bleiben beim Update erhalten: Cookies ohne Stempel werden
  beim nächsten Aufruf still erneuert. Gerätekonten sind nicht betroffen.
* **Passwörter:** Benutzer/Geräte wie Mitglieder mit PBKDF2, mindestens 10 Zeichen; Altbestand wird
  beim nächsten Login umgestellt. QR-Anmeldecodes, Admin-PINs und API-Keys werden nur gehasht
  gespeichert (beim Bearbeiten: leer = unverändert). Ein Konto mit dem Standardpasswort `admin`
  bekommt beim Start ein Zufallspasswort, das einmal im Container-Log steht (`docker logs feuerwehr-listen`).
* **Login-Bremse:** QR-Login, API-Key und SSO-Secret zählen nur je IP (vorher: ein gemeinsamer
  Zähler, zehn Fehlversuche sperrten den Weg für alle).
* **Externe API:** ohne Key nur noch für angemeldete Admins; `/token` nur für Admins.
* **Verwaltung:** Führungskreis-Stufe und Bereiche eines Mitglieds setzen nur Admins.
  Einstellungen geben Passwörter nur als Platzhalter zurück, den privaten Push-Schlüssel gar nicht.

## Sicherheitsprüfung (QA, 07.11.2026)

`qa.py`/`qa2.py` (siehe Testumgebung) prüfen 88 Fälle: anonym von außen (Seiten → Login,
alle `/client-api` → 401, Header-Spoofing wirkungslos, Prüflinks offen ohne Personendaten),
Mitglieder-Grenzen, Führungskreis-Sichtbarkeit (groß sieht klein nicht), Passwort-Vergabe nur
auf freigegebenem Gerätekonto und nur in derselben Sitzung, Server-Modus (Kiosk über Gerätekonto,
sonst Login). Stand 3.14.0: `tools/qa-login-gate.py` prüft zusätzlich, dass auch `localhost`
die Login-Pflicht hat. Admin-Passwort für die Skripte über `FWL_ADMIN_PW`. Hinweis: `/swagger` ist nur im Development-Modus erreichbar.
