# nsgVaultSync

Hält eine **Reserve deines Bitwarden-Tresors in Vaultwarden** aktuell. Einmal im Monat erinnert die App dich (in MatOS und per Mail), du gibst
dein Master-Passwort ein, und sie bringt die Reserve auf den Stand von Bitwarden. Fällt Bitwarden aus, stellst du die Bitwarden-Apps auf deinen
Server um und arbeitest weiter.

Eine App für MatOS: sieht aus und verhält sich wie die Mat-Apps (MatUi, MatPlatform), Anmeldung über MatIdentity, Mail über MatSMTP,
Benachrichtigungen über MatOS. Konzept: [docs/KONZEPT.md](docs/KONZEPT.md).

## Ablauf eines Abgleichs

1. Bei Bitwarden mit dem persönlichen API-Schlüssel anmelden, mit dem Master-Passwort entsperren, den Tresor abrufen.
2. Eine **Sicherung** ablegen: passwortgeschützter Export (Passwort = Master-Passwort), die neuesten 12 bleiben, herunterladbar.
3. Eine **Arbeitskopie** nur im Arbeitsspeicher (`/dev/shm`) anlegen.
4. Bei der Reserve anmelden und **prüfen**: ein leerer Export wird nie übernommen; weniger als 90 % der Einträge vom letzten Mal, oder
   Änderungen in der Reserve seit dem letzten Abgleich (z. B. während eines Ausfalls) halten den Abgleich an, bis du „Trotzdem übernehmen“ sagst.
5. Die Reserve **leeren** (endgültig, nicht in den Papierkorb) und die Arbeitskopie **importieren**, danach die Zahlen vergleichen.
6. **Aufräumen** – auch bei einem Fehler: Arbeitskopie löschen, beide Tresore sperren und abmelden.

Bricht ein Abgleich nach dem Leeren ab (Fehler, Neustart), gilt die Reserve als **unvollständig**, bis einer durchläuft: Übersicht, Notfall-Seite
und die Kachel in MatOS sagen das, statt den alten Stand zu nennen. Steht dann etwas in der Reserve, fragt der nächste Abgleich, bevor er es ersetzt.

Übernommen werden der persönliche Tresor mit Ordnern, Logins, Notizen, Karten, Identitäten und Feldern; **nicht** Dateianhänge, Papierkorb,
Sends und Einträge von Organisationen.

## Sicherheit

- Das **Master-Passwort** wird nur eingegeben, nur für den Lauf im Speicher gehalten und nie gespeichert oder protokolliert. An die
  Bitwarden-CLI geht es über eine Umgebungsvariable; nur für den passwortgeschützten Export verlangt die CLI es als Argument (sichtbar nur im
  Container, für Sekunden).
- **Gespeichert** werden nur die API-Schlüssel beider Konten, verschlüsselt mit ASP.NET Data Protection. Sie öffnen keinen Tresor.
- Die App ist nur für **Administratoren**; ein lokaler Notzugang `admin` (Passwort `NSGVAULTSYNC_ADMIN_PASSWORD`).
- Anmeldung, Einstellungen und Abgleich lassen sich höchstens **zehnmal pro Minute** absenden, gezählt je Benutzer oder Adresse. Seiten öffnen zählt nicht.
- Das Protokoll und der Verlauf enthalten nur Zeiten, Zahlen und Ergebnisse, nie Inhalte eines Tresors.

## Einrichten

1. Vaultwarden aus dem MatOS-Store installieren, darin ein **Reserve-Konto** mit deiner E-Mail und **demselben Master-Passwort** anlegen,
   danach `SIGNUPS_ALLOWED` auf `false`.
2. nsgVaultSync installieren (Katalogeintrag [catalog/nsgvaultsync.yml](catalog/nsgvaultsync.yml)).
3. In nsgVaultSync unter **Einstellungen** eintragen: Bitwarden-Region und API-Schlüssel (Web-Tresor → Einstellungen → Sicherheit →
   Schlüssel), Adresse des Vaultwarden und API-Schlüssel des Reserve-Kontos. **Verbindung prüfen**, dann den ersten **Abgleich**.

## Variablen

| Variable | Bedeutung |
|---|---|
| `NSGVAULTSYNC_ADMIN_PASSWORD` | Passwort des lokalen Administrators `admin` (MatOS erzeugt es); ohne: kein lokaler Zugang außer in der Entwicklung (`admin`/`admin`) |
| `NSGVAULTSYNC_DATA_DIR` | Datenordner (im Image `/data`) |
| `NSGVAULTSYNC_WORK_DIR` | Ordner der Arbeitskopie, im Arbeitsspeicher (im Image `/dev/shm/nsgvaultsync`) |
| `NSGVAULTSYNC_BW` | Pfad der Bitwarden-CLI (im Image `/usr/local/bin/bw`, Version 2026.11.1, Prüfsumme geprüft) |
| `NODE_EXTRA_CA_CERTS` | eigene Zertifizierungsstelle für die CLI, falls ein Server ein solches Zertifikat hat |
| `MAT_API_KEY`, `MATIDENTITY_*`, `MATSMTP_*`, `MATOS_NOTIFY_*`, `MAT_PUBLIC_URL` | setzt MatOS |

## Entwicklung

.NET 10, Razor Pages, SQLite. `dotnet test NsgVaultSync.slnx` testet den Ablauf mit einem nachgebauten Tresor. Für einen Test mit der
echten CLI: zwei Vaultwarden-Container mit HTTPS (der Web-Tresor und die CLI verlangen HTTPS) und je einem Testkonto, `NSGVAULTSYNC_BW` auf
die CLI, `NODE_EXTRA_CA_CERTS` auf die Test-CA.

## Lizenz

Eigener Code unter MIT ([LICENSE](LICENSE)). Ausgenommen: MatUi und MatPlatform (Kopien aus Real-TTX/MatDesign, mit Erlaubnis ihres
Entwicklers). Die Bitwarden-CLI (GPL-3.0) wird beim Bau des Images unverändert geladen und ist nicht Teil dieses Repositorys.
