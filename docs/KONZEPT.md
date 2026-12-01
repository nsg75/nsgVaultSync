# nsgVaultSync – Konzept

Stand: 01.12.2026, abgestimmt und in 0.1.0 gebaut.

nsgVaultSync hält eine **Reserve deines Bitwarden-Tresors in Vaultwarden** auf deinem Server aktuell. Einmal im Monat erinnert es dich,
du gibst dein Master-Passwort ein, den Rest macht die App: Export bei Bitwarden, Prüfung, Import in die Reserve. Fällt Bitwarden aus,
stellst du die Bitwarden-Apps auf deinen Server um und arbeitest weiter.

Die App sieht aus und verhält sich wie nsgLog und die anderen Apps in MatOS: MatUi, Anmeldung über MatIdentity, Mails über MatSMTP,
Kachel und Benachrichtigung in MatOS.

## 1. Geklärt

| Frage | Entscheidung |
|---|---|
| Name, Repo | nsgVaultSync, `github.com/nsg75/nsgVaultSync` (öffentlich wie nsgLog – es enthält keine Geheimnisse) |
| Master-Passwort der Reserve | dasselbe wie bei Bitwarden – pro Abgleich nur eine Eingabe |
| Umfang | nur der persönliche Tresor (keine Dateianhänge, keine Organisation) |
| Erinnerung | Benachrichtigung in MatOS und Mail über MatSMTP |

## 2. Dein Ablauf im Monat

1. Am 1. des Monats kommen eine Benachrichtigung in MatOS und eine Mail: „Tresor-Abgleich fällig“, mit Link. Ist nach 7 Tagen noch nicht
   abgeglichen, kommt eine zweite.
2. Du öffnest nsgVaultSync (Anmeldung über MatIdentity, meist bist du schon angemeldet).
3. Du gibst dein Master-Passwort ein und klickst **Abgleichen**.
4. Nach etwa einer Minute steht da z. B. „412 Einträge, 18 Ordner übernommen – Reserve aktuell“.

In MatOS zeigt eine Kachel „Letzter Abgleich vor X Tagen“; nach mehr als 35 Tagen wird sie gelb.

## 3. Was bei einem Abgleich passiert

Die App benutzt die offizielle **Bitwarden-Kommandozeile** (`bw`) im Container – sie spricht mit Bitwarden und mit Vaultwarden gleich.

1. **Bitwarden öffnen:** Anmeldung mit deinem persönlichen API-Schlüssel (laut Bitwarden-Hilfe ohne E-Mail-Code für neue Geräte),
   entsperren mit dem eingegebenen Master-Passwort, Tresor abrufen. Verlangt Bitwarden doch einen Zwei-Faktor-Code, fragt die App ihn mit ab
   – das klären wir beim ersten echten Lauf. (0.1.0: Die App meldet das als Fehler; die Abfrage kommt, falls es nötig wird.)
2. **Zwei Exporte:**
   - **Archiv:** passwortgeschützt (`encrypted_json`, Passwort = dein Master-Passwort) unter `YYYY-MM.json`. Die letzten 12 bleiben,
     du kannst jede herunterladen (z. B. auf den USB-Stick) und in jedes Bitwarden- oder Vaultwarden-Konto importieren.
   - **Arbeitskopie:** unverschlüsselt, nur im Arbeitsspeicher des Containers (tmpfs), nur für den Import.
3. **Prüfen, bevor etwas überschrieben wird** – die Reserve ist gerade dann wertvoll, wenn bei Bitwarden etwas schiefgeht:
   - Ein leerer Export wird nie übernommen.
   - Hat Bitwarden deutlich weniger Einträge als beim letzten Abgleich (unter 90 %), hält die App an und fragt nach.
   - Wurde in der Reserve seit dem letzten Abgleich etwas geändert (z. B. während eines Ausfalls), hält sie ebenfalls an: Der Abgleich
     geht nur in eine Richtung und würde diese Änderungen sonst überschreiben.
4. **Reserve auffrischen:** Anmeldung am Reserve-Konto mit dessen API-Schlüssel, entsperren mit demselben Master-Passwort, alle Einträge
   und Ordner endgültig löschen, die Arbeitskopie importieren, danach die Anzahl vergleichen.
5. **Aufräumen – auch bei einem Fehler:** Arbeitskopie löschen, beide Tresore sperren und abmelden. In den Verlauf kommen nur Zeit,
   Anzahl und Ergebnis, nie Inhalte.

**Kommt mit:** Logins, sichere Notizen, Karten, Identitäten, Ordner, Favoriten, benutzerdefinierte Felder, TOTP-Schlüssel; Passkeys, soweit
der JSON-Export sie enthält (prüfen wir beim ersten Lauf). **Kommt nicht mit:** Dateianhänge, Papierkorb, Sends.

## 4. Sicherheit

- **Das Master-Passwort** wird nur eingegeben, nur für die Dauer des Laufs im Speicher gehalten und nie gespeichert oder protokolliert. An
  die Kommandozeile geht es über eine Umgebungsvariable. Ausnahme: Für den Archiv-Export verlangt `bw` das Passwort als Argument – das ist
  nur innerhalb des Containers und nur für Sekunden sichtbar.
- **Gespeichert** werden nur die beiden API-Schlüssel (verschlüsselt im Datenordner der App). Sie öffnen keinen Tresor; wer sie hätte,
  könnte aber den verschlüsselten Tresor abrufen und offline das Master-Passwort raten – ein starkes Master-Passwort ist Voraussetzung.
- **Unverschlüsseltes** gibt es nur im Arbeitsspeicher und nur während des Laufs.
- **Zugang** nur über MatIdentity und nur für Administratoren; ein lokaler Notzugang wie bei nsgLog.
- **Der Haken:** Dein Master-Passwort geht einmal im Monat über deinen Server (per HTTPS, nur im Speicher). Wäre der Server genau dann
  kompromittiert, könnte es abgefangen werden. Da die Reserve ohnehin auf dem Server liegt und mit demselben Passwort geöffnet wird, ändert
  das am Risiko wenig.
- **Vaultwarden** (Eintrag aus dem MatOS-App-Store): Anmeldung über MatIdentity (SSO), Mails über MatSMTP, Admin-Seite aus. Nach dem
  Anlegen des Reserve-Kontos stellst du `SIGNUPS_ALLOWED` auf `false`.

## 5. Notfall: auf die Reserve umschalten

1. In der Bitwarden-App oder Browser-Erweiterung abmelden, bei der Anmeldung **„Selbst gehostet“** wählen und die Adresse deines Vaultwarden
   eintragen (z. B. `https://vaultwarden.graets.ch`).
2. Mit E-Mail und Master-Passwort anmelden (oder „Single Sign-On“ über MatIdentity) – weiterarbeiten wie gewohnt.
3. Geht Bitwarden wieder: zurück umstellen. Was du in der Zwischenzeit in der Reserve geändert hast, muss zurück zu Bitwarden (von Hand
   oder per Export der Reserve und Import bei Bitwarden). nsgVaultSync hält den nächsten Abgleich an, bis das erledigt ist (Abschnitt 3).

Die Anleitung steht auch in der App, damit du sie im Ernstfall findest.

## 6. Oberfläche (MatUi, wie nsgLog)

- **Übersicht:** letzter Abgleich, Einträge bei Bitwarden und in der Reserve, nächste Erinnerung, Knopf **Abgleichen**.
- **Abgleichen:** Master-Passwort (und falls nötig Zwei-Faktor-Code), der Fortschritt Schritt für Schritt, das Ergebnis.
- **Verlauf:** jeder Lauf mit Zeit, Zahlen und Ergebnis.
- **Sicherungen:** die Archiv-Exporte zum Herunterladen.
- **Einstellungen:** Bitwarden-Region (bitwarden.com oder bitwarden.eu) und API-Schlüssel; Adresse des Vaultwarden und API-Schlüssel des
  Reserve-Kontos; Tag der Erinnerung; Anzahl der Archive. Darin auch **Verbindung prüfen** (meldet an und ab, ohne Master-Passwort).
- **Notfall:** die Anleitung aus Abschnitt 5.

## 7. Technik

- .NET 10, Razor Pages, SQLite, MatUi 0.12 und MatPlatform 2.4 (kopiert wie in nsgLog), Anmeldung über MatIdentity, Mail über MatSMTP,
  Benachrichtigung über MatOS (`notify`).
- Die Bitwarden-CLI als offizielle Linux-Datei im Image, mit fester Version und geprüfter Prüfsumme; zwei getrennte CLI-Profile
  (Bitwarden, Reserve). Der Container läuft nicht als root und hat ein tmpfs für die Arbeitskopie.
- Image `ghcr.io/nsg75/nsgvaultsync` über GitHub Actions, Katalogeintrag in MatOS wie bei nsgLog. Lizenz MIT für eigenen Code.
- **Tests:** der Ablauf mit einer nachgebauten CLI (Prüfungen, Abbruch, Aufräumen bei Fehlern, keine Passwörter in Logs). **Lokal** gegen
  einen eigenen Vaultwarden in Docker mit zwei Testkonten – beim Entwickeln wird dein echter Tresor nie berührt. Downloads (Vaultwarden-Image,
  CLI) frage ich vorher an.

## 8. Einmalig von dir

1. Repo `github.com/nsg75/nsgVaultSync` anlegen.
2. Vaultwarden im MatOS-App-Store installieren (mit MatIdentity und MatSMTP verbinden).
3. In Vaultwarden das Reserve-Konto anlegen (deine E-Mail, dasselbe Master-Passwort), danach in MatOS `SIGNUPS_ALLOWED` auf `false`.
4. API-Schlüssel anzeigen lassen – in Bitwarden und im Reserve-Konto jeweils unter Einstellungen → Sicherheit → Schlüssel – und in
   nsgVaultSync eintragen (das tippst du selbst).
5. Ersten Abgleich starten und das Ergebnis mit mir prüfen.

## 9. Später (nicht in diesem Schritt)

- Rückweg Reserve → Bitwarden per Knopf nach einem Ausfall.
- Dateianhänge, Organisationen.
- Eine Kopie außerhalb des Servers automatisch (z. B. Storage Box), statt die Archive von Hand herunterzuladen.
