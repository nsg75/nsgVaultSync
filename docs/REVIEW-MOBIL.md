# Review: nsgVaultSync am Handy

Stand 29.12.2026, geprüft wurde Version 0.1.0 (`f175125`). Schwerpunkt: Darstellung und Bedienung am Handy, dazu Fehler, die dabei im Code
aufgefallen sind.

**Nachtrag 30.12.2026:** Die beiden hohen Punkte (V1 und V2) sind in 0.1.1 behoben. Alles andere ist offen. Die Beschreibungen unten zeigen den Stand
davor.

## Ergebnis

Das Layout trägt am Handy: Mit normalen Texten scrollt bei 390 und 320 px keine Seite seitlich, Tabellen werden zu Karten, Felder und Knöpfe sind groß genug.
Die Schwächen liegen im Ablauf: **Die App meldet nach einem abgebrochenen Abgleich weiter eine volle Reserve, und das Anfragelimit trifft die normale
Bedienung.** Beides fällt genau dann auf, wenn man die App braucht.

| Schwere | Anzahl | Bedeutung |
|---|---|---|
| hoch | 2 | im Ernstfall irreführend oder Bedienung gesperrt |
| mittel | 12 | geht, aber mit Umweg, verlorenen Eingaben oder falscher Anzeige |
| niedrig | 10 | Schönheitsfehler, seltene Fälle |

## So wurde geprüft

- Alle Seiten in Chrome mit iPhone-Emulation: 390 × 844, 320 × 568 und Querformat, hell und dunkel, mit echten Touch-Ereignissen. Gearbeitet wurde nur mit
  Kopien der Testdaten.
- Die Abgleiche liefen mit einer **nachgebauten Bitwarden-CLI** und erfundenen Einträgen. Dauer und Fehlertexte der echten CLI können abweichen.
- Jeder Befund wurde danach ein zweites Mal unabhängig nachgestellt mit dem Ziel, ihn zu widerlegen. Übertriebene sind herabgestuft.
- **✔** heißt: Die Lösung wurde in einer Kopie oder direkt auf der Seite ausprobiert und wirkt. Ohne ✔ ist sie nur am Code überlegt.
- **Nicht geprüft:** ein echtes iPhone, echtes Bitwarden und Vaultwarden, Anmeldung über MatIdentity, Mailversand.

Pfade gelten ab `src/NsgVaultSync.Web/`. Aufwand: klein = wenige Zeilen, mittel = eigener Arbeitsschritt.

## Vorschlag für die Reihenfolge

1. **Verlässliche Anzeige und keine Sperre**: V1, V2, V3, V4, V14
2. **Einstellungen ohne verlorene Eingaben**: V5, V6
3. **Abgleich am Handy**: V7, V9, V10, V11, V12, V13
4. **Notfall-Seite**: V8, danach die niedrigen Punkte

---

## Hoch

### V1 · Nach einem abgebrochenen Abgleich meldet die App weiter eine volle Reserve – behoben in 0.1.1
`Pages/Emergency.cshtml.cs:17` · `Pages/Index.cshtml:37` · `Program.cs:132` · `Platform/SyncPlatform.cs:62` · mittel · ✔ (ohne MatOS-Kachel)

Bricht ein Abgleich nach „Reserve leeren“ ab (Fehler beim Import, Neustart, Update), ist die Reserve leer. Die Notfall-Seite nennt trotzdem Stand und Anzahl des
letzten guten Laufs, die Kacheln der Übersicht ebenso. Nach einem Neustart steht nur „Durch einen Neustart der App abgebrochen.“ Der neue Versuch hält dann mit
falscher Begründung an: In der Reserve sei etwas geändert worden, das zuerst nach Bitwarden übertragen werden müsse (`Sync/SyncChecks.cs:52`). Wer der
Notfall-Seite glaubt, wechselt auf einen leeren Tresor.

**Lösung:** Feld `ReserveTouched` am Lauf, gespeichert unmittelbar **vor** dem Leeren. Die Reserve gilt als unvollständig, solange es nach dem letzten guten
Lauf einen nicht gelungenen Lauf mit diesem Feld gibt (nicht nur den allerletzten Lauf ansehen). Dann:
- Notfall-Seite und Übersicht rot: „Die Reserve ist unvollständig, erst neu abgleichen“, Kachel ohne alte Zahl, MatOS-Kachel genauso
- die Abbruchmeldung nennt die Lücke (`Program.cs:130`, `MarkBrokenAsync`)
- `SyncChecks` lässt den Vergleich mit dem letzten Stand aus

**Umgesetzt mit einer Abweichung:** Nach einem Abbruch fragt `SyncChecks` nach, sobald in der Reserve etwas steht, das nicht genau dem letzten guten Stand
entspricht. Ohne diese Frage wären Einträge verloren gegangen, die jemand nach dem Abbruch dort angelegt hat. Eine leere Reserve wird ohne Frage gefüllt.
Kommt weniger als 90 % an, gilt der Abgleich als fehlgeschlagen.

### V2 · Das Anfragelimit sperrt bei normaler Bedienung – behoben in 0.1.1
`Program.cs:111` · klein · ✔

Anmeldung, Abgleich und Einstellungen teilen sich 10 Anfragen pro Minute, und schon das Öffnen einer Seite zählt. Ein Abgleich braucht vom Link der Erinnerung
bis zum Ergebnis 7 davon, zwei Tippfehler füllen den Rest. Dann erscheint „Etwas ist schiefgegangen. Bitte versuche es noch einmal.“, und ein sofortiger neuer
Versuch scheitert wieder. Im Test traf es auch das Neuladen am Ende eines Laufs: Statt des Ergebnisses stand die Fehlerseite da.

**Lösung:** `AddPolicy("guard", …)`: GET ohne Limit, POST je Benutzer oder Adresse. `UseRateLimiter` hinter `UseAuthentication`. Eigener Text für 429: „Zu viele
Versuche. In einer Minute geht es weiter.“

---

## Mittel

**V3 · „Trotzdem übernehmen“ bei alten Läufen umgeht alle Prüfungen** · `Pages/Sync.cshtml:12` · mittel · ✔
Jeder angehaltene Lauf im Verlauf bietet den Knopf weiter an, auch nach späteren guten Läufen. Er bestätigt nicht die damalige Frage, sondern schaltet jede Prüfung
ab. Im Test wurden so 50 Einträge, die nur in der Reserve standen, ohne Rückfrage gelöscht.
Lösung: Statt `force` die Id des Laufs mitschicken. Die Bestätigung gilt nur, wenn die Fragen dieses Laufs genau den jetzigen entsprechen. Den Knopf nur beim
neuesten Lauf zeigen.

**V4 · „Verbindung prüfen“ kann einen laufenden Abgleich abbrechen** · `Pages/Settings.cshtml.cs:54` · klein · ✔
Die Prüfung nutzt dieselben CLI-Profile und meldet sie am Ende ab. Läuft gerade der Import, bleibt die Reserve leer.
Lösung: Zuerst den `SyncCoordinator` fragen und ablehnen, besser eine gemeinsame Sperre für beides.

**V5 · „Verbindung prüfen“ und „Test-Erinnerung senden“ verwerfen Eingaben** · `Pages/Settings.cshtml:106` · klein · ✔ (Verbindung prüfen)
Beide prüfen die gespeicherten Werte und laden die Seite neu. Frisch eingefügte Schlüssel sind weg, und „Beide Anmeldungen gehen“ gilt für die alten. Der Hinweis
steht nur im Tooltip, den es am Handy nicht gibt.
Lösung: Erst speichern, dann prüfen; Knopf „Speichern und prüfen“.

**V6 · Nach einem Fehler sind neue API-Schlüssel still verloren** · `Pages/Settings.cshtml.cs:40` · klein · ✔ (Prüfung im Browser)
Ist eine Adresse falsch, kommt die Seite mit leeren Schlüsselfeldern zurück. Wer nur die Adresse berichtigt, liest „Gespeichert.“ und behält die alten Schlüssel.
Lösung: Adresse schon vor dem Absenden prüfen (`mat-form`, `novalidate`, `type="url"`). Bei Fehlern vom Server am Schlüsselfeld „Bitte noch einmal eingeben“
zeigen.

**V7 · Laufseite bleibt nach Ende der Sitzung auf „Läuft“ stehen** · `wwwroot/js/sync.js:37`, `Program.cs:178` · klein · ✔
Die Abfrage folgt jede Sekunde der Umleitung zur Anmeldung, zeigt weiter den alten Schritt und verbraucht das Limit aus V2.
Lösung: `/sync/status` mit 401 beantworten, in `sync.js` 401 wie 404 behandeln.

**V8 · Notfall: „abmelden“ steht vor der Probe, ob die Reserve aufgeht** · `Pages/Emergency.cshtml:26` · klein · ✔ (Seite)
Abmelden löscht vermutlich den lokalen Tresor in der Bitwarden-App. Lässt sich die Reserve dann nicht öffnen, ist am Handy nichts mehr da. Die Adresse ist nur
Text, „Kopieren“ gibt keine Rückmeldung.
Lösung: Neuer Schritt 1 „Reserve öffnen und anmelden“ als Knopf, „Adresse kopieren“ mit Text und `MatUi.toast`. Prüfen, ob ein weiteres Konto in der
Bitwarden-App besser ist als Abmelden.

**V9 · Das Ergebnis steht unter zehn Schritten** · `Pages/Sync.cshtml:80` · klein · ✔
Der Autofokus rollt zum Passwortfeld, an der Meldung vorbei. Bei „Angehalten“ ist „Trotzdem übernehmen“ zu sehen, der Grund aber nur teilweise, im Querformat gar
nicht.
Lösung: Meldung vor die Schritte, Schritte nach dem Ende in `<details>`, Autofokus nur ohne Lauf.

**V10 · „Angehalten“: Der Weg zur Entscheidung geht verloren** · `Pages/Index.cshtml:25` · klein · ✔ (Link)
Die Übersicht führt auf `/Sync` ohne den Lauf, also läuft alles noch einmal. Nach einem Tippfehler beim Bestätigen fehlt „Trotzdem übernehmen“ ebenfalls.
Lösung: Link auf `/Sync?run=<Id>` mit „Grund ansehen und entscheiden“. Der gescheiterte Lauf merkt sich die bestätigte Id aus V3.

**V11 · Passwortfelder ohne Auge** · `Pages/Sync.cshtml:80`, `Pages/Account/Login.cshtml:44` · klein · ✔
Ein langes Master-Passwort wird blind getippt, der Fehler fällt erst nach dem Start auf.
Lösung: `data-password-toggle` von MatUi, kein eigenes Skript nötig.

**V12 · Lange Fehlertexte sprengen die Seite** · `wwwroot/css/app.css:22`, `Vault/BwCliClient.cs:366` · klein · ✔ (CSS)
Ist ein Server nicht erreichbar, steht der englische Text samt Adresse in der Meldung. Übersicht und Ergebnis lassen sich dann seitlich schieben.
Lösung: `overflow-wrap: anywhere` für `.mat-alert__body`, `.mat-timeline li`, `.mat-table__primary`. Kurze deutsche Meldung mit dem Servernamen, Rohtext nur ins Log.

**V13 · Abgelehnte Formulare enden auf einer leeren Seite** · `Pages/Error.cshtml:1` · klein · ✔
Zum Beispiel bei zwei offenen Anmeldeseiten. Die Fehlerseite wird als POST erneut ausgeführt und scheitert selbst an der Token-Prüfung.
Lösung: `@attribute [IgnoreAntiforgeryToken]` und eigener Text für 400. Betrifft auch nsgLog.

**V14 · Die monatliche Erinnerung kann verstummen** · `Services/Notifier.cs:69`, `Services/Reminder.cs:65`, `:89` · mittel · ✔ (Versand)
Antwortet MatOS nicht, endet der Dienst bis zum nächsten Neustart. Lehnt MatOS ab, gilt die Erinnerung trotzdem als verschickt. Nach einer Einrichtung mitten im
Monat können zwei Erinnerungen innerhalb von 30 Minuten kommen, und die Kachel „Nächste Erinnerung“ kann ein Datum nennen, an dem keine kommt.
Lösung: Zeitüberschreitung abfangen, Datum nur nach erfolgreichem Versand setzen. Geht die erste Erinnerung spät raus, die zweite gleich mit abhaken. `NextDue` den
letzten Abgleich mitgeben.

---

## Niedrig

| Nr. | Befund | Stelle | Lösung |
|---|---|---|---|
| V15 | Verlauf am Handy: „33 33“ ohne Bezeichnung (steht aber im Text darunter) | `Pages/History.cshtml:42` | `mat-table__keep-label`, kurzes `data-label="Reserve"`, leere Werte ausblenden ✔ |
| V16 | Angehaltene und gescheiterte Läufe verdrängen gute Sicherungen | `Sync/SyncFlow.cs:60` | Archiv eines solchen Laufs wieder löschen, erst nach Erfolg aufräumen (nur das Aufräumen zu verschieben reicht nicht) |
| V17 | Datum und Reihenfolge der Sicherungen richten sich nach der Dateizeit | `Services/ArchiveStore.cs:28` | Datum aus dem Dateinamen lesen ✔ |
| V18 | Übersicht: Text in schmaler Spalte neben dem Knopf, zwei Kachelnamen abgeschnitten | `Pages/Index.cshtml:12`, `:36` | Kopf unter 600 px umbrechen ✔, „In der Reserve“, „Erinnerung“ |
| V19 | Einstellungen: Fehler nennt das Feld nicht, Hinweis im Platzhalter abgeschnitten, „Eigene Adresse“ immer sichtbar | `Pages/Settings.cshtml:25` | `mat-form` mit Zusammenfassung, `mat-hint`, `data-show-if="Region"` ✔ |
| V20 | „Es läuft schon ein Abgleich.“ ohne Weg dorthin | `Pages/Sync.cshtml.cs:53` | auf den laufenden Abgleich umleiten |
| V21 | Schrittliste wird jede Sekunde neu gebaut, kein Hinweis ohne Netz, Symbol im Status zu groß | `wwwroot/js/sync.js:12` | nur bei Änderung zeichnen, Hinweis nach drei Fehlversuchen, CSS für die Pille ✔ |
| V22 | Anmeldung scheitert bei großem Anfangsbuchstaben im Benutzernamen | `Pages/Account/Login.cshtml:40` | `autocapitalize="none"`, Vergleich ohne Groß/Klein |
| V23 | Kein Symbol und kein Name für den Home-Bildschirm | `Pages/Shared/_Head.cshtml:12` | Manifest und `apple-touch-icon` wie in nsgLog, ohne Service Worker |
| V24 | Blaue Statusleiste passt nicht zur Kopfleiste; im Querformat kein Abstand zur Kamera-Aussparung (beides nur im Code gesehen) | `Pages/Shared/_Head.cshtml:5`, `wwwroot/css/app.css` | wie L55 und L44 in nsgLog |

## Was gut ist

- Der Weg vom Link der Erinnerung stimmt: Anmeldung, zurück auf den Abgleich, Passwortfeld mit Fokus, Knopf auch bei offener Tastatur sichtbar.
- Der Abgleich läuft auf dem Server weiter, wenn das Handy schläft oder kein Netz hat. Die Seite holt danach von selbst auf.
- Die Prüfungen vor dem Überschreiben greifen und nennen konkrete Zahlen.
- Falsches Master-Passwort und falscher API-Schlüssel werden verständlich gemeldet. Der englische Rohtext auf der Übersicht der Testdaten stammt aus einem alten
  Lauf, der heutige Code übersetzt ihn.
- Die unverschlüsselte Arbeitskopie eines abgewürgten Laufs wird beim nächsten Start gelöscht.
- Alle 34 vorhandenen Tests sind grün.

## Beim Beheben gefunden (30.12.2026)

- **V25 · offen:** Die monatliche Erinnerung sieht nur den letzten guten Lauf. Bricht kurz danach ein weiterer Abgleich ab, meldet sie die unvollständige
  Reserve nicht (`Services/Reminder.cs:80`). Übersicht, Notfall-Seite und Kachel zeigen sie. Lösung: eine eigene Benachrichtigung, sobald ein Lauf nach dem
  Leeren abbricht.
- **Behoben in 0.1.1:** Mit MatIdentity wirkten `?local=1`, `?signedOut=1` und `?ssoError=1` nicht. Die lokale Anmeldung öffnete sich nicht, und eine
  fehlgeschlagene Anmeldung lief im Kreis.

## Offen: nur am iPhone zu klären

- Verhalten des Autofokus in Safari (V9)
- was Abmelden in der Bitwarden-App wirklich löscht, und ob ein zweites Konto der bessere Weg ist (V8)
- Download einer Sicherung, Passwortmanager und VoiceOver
