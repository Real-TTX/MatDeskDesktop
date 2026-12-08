# ThixDesk

Fernwartung wie TeamViewer für **Windows und macOS** aus der Reihe der Thix-Apps: einen anderen PC über ID und Kennwort sehen und steuern, den eigenen PC freigeben, **QuickDesk** für Kunden ohne Installation.

Verbunden wird immer über einen Server, der die **Desk-API v1** spricht: [Matgate](https://github.com/Real-TTX/Matgate), [MatDesk](https://github.com/Real-TTX/MatDesk) oder MatRemote.

Konzept und Plan: [Matgate/docs/thixdesk-plan.md](https://github.com/Real-TTX/Matgate/blob/main/docs/thixdesk-plan.md)

| | |
|---|---|
| Akzent | `#9333EA` |
| ThixCloud-App | `desk` |
| Bildformat v1 | `tiles` (verlustfrei, ohne Decoder) |
| Stand | Schritt 6: QuickDesk – das Programm ohne Installation, seine Pakete (Windows, macOS) und die Veröffentlichung `quickdesk-latest`; dazu der Betrachter aus Schritt 5 (Server, Anmeldung im Browser, wartende Sitzungen, Einladungen, Sitzung mit Kennwort, Nachfrage am anderen PC, Bild, Maus und Tastatur) |

![Startseite](docs/images/main-start-light.png)

## Was geht

- **Server** (Einstellungen › Server): Matgate, MatDesk oder MatRemote eintragen – ThixDesk erkennt sie über `GET /app/api/desk/info` und lehnt Server ohne `api >= 1` mit einer klaren Meldung ab. Mehrere Konten, eines ist der Standard. Angemeldet wird im Browser (PKCE, `client_id=thixdesk`), das Geräte-Token liegt im Tresor (Windows DPAPI, macOS Schlüsselbund).
- **Anderen PC steuern** (Start): Desk-ID eingeben und verbinden, oder einen der **wartenden PCs** wählen (Einladungen, Geräte). Das Kennwort steht auf dem Bildschirm des anderen PCs; danach fragt der andere PC die Person dort („Zulassen?“), bis dahin zeigt ThixDesk „Warte auf Bestätigung am anderen PC …“. Sagt die Person nein, steht dort „Abgelehnt“.
- **QuickDesk erstellen**: legt eine Einladung auf dem Server an und zeigt Code und je System (Windows, macOS Apple Silicon, macOS Intel) **Herunterladen** und **Link kopieren**. Die Datei trägt die Adresse des Servers und die Einladung in ihrem Namen – nicht umbenennen. Startet der andere sie, erscheint sein PC unter „Wartende Sitzungen“, Verbinden ohne ID.
- **Sitzung**: das Bild als **H.264** (Standard, wenn der Server es anbietet) oder als verlustfreie Kacheln, Maus, Tastatur mit Scancodes, Strg+Alt+Entf, Vollbild mit schwebender Leiste, Statusleiste (Bilder/s, Latenz, Datenrate), als Tab oder eigenes Fenster.
- **Favoriten**: „Merken“ neben dem Verbinden-Knopf behält einen Computer mit Name und Desk-ID; die Liste steht je Server auf der Startseite.
- **ThixCloud** (Einstellungen › ThixCloud, App-ID `desk`): gleicht die **Server** (ohne Anmeldung) und die **Favoriten** zwischen allen Computern eines Kontos ab – nie ein Geräte-Token oder Kennwort. Anmelden im Browser oder mit Benutzername und Passwort, oder gleich bei der Installation durch ThixLauncher. Beides lässt sich einzeln abschalten.
- **Austausch** (Knopf „Austausch“ in der Leiste der Sitzung; Standardwerte unter Einstellungen › Sitzungen): **Zwischenablage** (Text und Bilder, in beide Richtungen), **Ton** des anderen PCs und **Dateien senden** („Datei senden …“ oder auf das Bild ziehen). Jeder Schalter gilt nur für die Sitzung und nur, solange der andere PC es erlaubt – er sagt es beim Öffnen und wenn seine Person etwas umschaltet; sonst steht der Schalter aus und nennt den Grund. Dateien landen **nur im Ordner Downloads** des anderen PCs (nie überschrieben, ganz oder gar nicht), und die Person dort sieht jede Datei, jeden Zugriff auf die Zwischenablage und den Ton – QuickDesk zeigt es in der roten Leiste und im Fenster und lässt alles einzeln abschalten.
- **H.264** (Einstellungen › Sitzungen › „Bild als H.264“, Standard an): das Bild kommt als Video und braucht bei bewegtem Bild und langsamen Leitungen viel weniger Daten. Dekodiert wird mit **OpenH264 von Cisco**: ThixDesk lädt die Bibliothek beim ersten Mal selbst von Ciscos Server (Windows und macOS, etwa 0,5 MB, Version und Prüfsumme sind festgelegt) und legt sie in den Datenordner (`codecs`) – sie ist nie Teil der Installation, so verlangt es Ciscos Patentlizenz. Aus (oder ohne Netz, ohne Server-Unterstützung, ohne H.264-Encoder am anderen PC) kommen die Kacheln wie bisher; die Statusleiste zeigt das Format („H.264“ / „Kacheln“), die Einzelheiten stehen im Klick darauf. *OpenH264 Video Codec provided by Cisco Systems, Inc.* – der Lizenztext steht unter „Über ThixDesk“.
- **Noch nicht**: „Diesen PC freigeben“ (Schritt 9 des Plans).


## QuickDesk

Das Programm für den, den du unterstützt (`src/QuickDesk`): **ohne Installation, ohne Administratorrechte**, ein Fenster. Es zeigt groß, mit wem es verbunden ist (Name und Adresse des Servers), die **ID** und das **Kennwort**, **fragt vor jedem Zugriff** („Zulassen“ / „Ablehnen“), und solange jemand zusieht, stehen ein **roter Rahmen** um den Bildschirm und oben eine Leiste „*Name* sieht Ihren Bildschirm – Beenden“. Schließen beendet alles; es wird nichts installiert und nichts bleibt zurück.

![QuickDesk](docs/images/quickdesk-online-light.png)

**Eine** Datei für alle Server: der Server gibt sie nur *umbenannt* heraus – `QuickDesk_<code>.exe` (Windows) bzw. `QuickDesk_<code>.zip` mit `QuickDesk_<code>.app` (macOS). `<code>` ist base64url von `{"v":1,"u":"https://desk.example.com","i":"K7Q2"}` (Server, Einladung, optional `n` = Name des Supports); QuickDesk liest es aus seinem eigenen Dateinamen (`QuickDeskName`, auch mit „ (1)“, „-1“, „ - Kopie“). Ohne Code fragt es nach der „Adresse Ihres Supports“. Die Pakete baut `desktop.yml`; Matgate (und später MatDesk) laden sie von der Release `quickdesk-latest` – des öffentlichen Matgate-Repos (dieses Repo ist privat; `desktop.yml` legt sie dort mit dem Secret `MATGATE_RELEASES_TOKEN` ab). **Offen:** Signatur (Authenticode, Developer ID + Notarisierung) – vorher nicht an Kunden geben.

## Bauen und testen

```
git clone --recurse-submodules https://github.com/Real-TTX/ThixDesk
dotnet build ThixDesk.slnx
dotnet test ThixDesk.slnx
```

Mehr (Ende-zu-Ende-Test gegen ein echtes Matgate, Snapshots, CI): [CLAUDE.md](CLAUDE.md). Die Bilder in `docs/images` stammen aus `dotnet run --project src/ThixDesk -- --snapshot docs/images`.
