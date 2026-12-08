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
- **Diesen PC freigeben** (Start, links): ThixDesk zeigt die **ID** dieses PCs und ein **Kennwort** (neu würfeln, kopieren), du wählst den Server. Es ist derselbe Host wie in QuickDesk (`DeskHost` aus Mat.Agent): wer ID und Kennwort kennt, **muss trotzdem bei dir anfragen** – vor jedem Zugriff steht eine Frage („Zulassen“ / „Ablehnen“, Standard ist Ablehnen) über allen Fenstern, und solange jemand zusieht, stehen ein **roter Rahmen** und eine Leiste „*Name* sieht Ihren Bildschirm – Beenden“ auf jedem Bildschirm (Beenden beendet die Sitzung, nicht ThixDesk). Es läuft nur, solange ThixDesk läuft und der Schalter an ist; nichts wird installiert, kein Port geöffnet. Nimmt der Server nur Hosts mit Einladung an (MatDesk-Standard), macht ThixDesk eine für diesen PC (und nutzt sie weiter, solange sie gilt; läuft sie ab, holt es sich selbst eine neue). **Zwischenablage, Dateien und Ton** für den, der zusieht, schaltest du auf der Seite oder in der roten Leiste einzeln ab (alles an zu Beginn, die Wahl bleibt); jede Nutzung steht in der Leiste und in der Liste der Seite. War der Server beim Start nicht erreichbar, bleibt der Schalter an („Wartet auf den Server“) und ThixDesk versucht es weiter. Wer fragte und wie du geantwortet hast, steht im Protokoll (nie das Kennwort); das Tray-Symbol zeigt „Dieser PC ist freigegeben“, rot „Jemand sieht deinen Bildschirm“.
- **Unbeaufsichtigter Zugriff** (darunter): der Schalter richtet diesen PC so ein, dass **dein Konto** (oder die Mitglieder einer Gruppe, die du wählst) ihn steuern kann, ohne dass jemand davor sitzt – dazu kommen die **Administratoren des Servers**, die dort jede Verbindung benutzen dürfen (andere Benutzer, auch mit dem Recht „Server verwalten“ oder einem Eintrag auf „alle Verbindungen“, erreichen ihn nicht) – auch bei gesperrtem Bildschirm und nach einem Neustart. Dazu legt der Server (Matgate ab 0.70; dein Konto braucht dort das Recht „Verbindungen anlegen“, für eine Gruppe „Verbindungen verwalten“) dieses Gerät für dich an (feste Desk-ID) und ThixDesk installiert den **Matgate-Agent als Dienst** (Windows-Dienst, macOS LaunchDaemon): nur der Bildschirm, keine Ordner, keine Terminals, kein Tunnel, nichts hört außer auf 127.0.0.1. **Das braucht Administratorrechte** – Windows fragt (Benutzerkontensteuerung), macOS fragt nach dem Kennwort – und ThixDesk sagt vorher, was es tut. Der Agent kommt vom öffentlichen Release `agent-latest` von Real-TTX/Matgate, geprüft gegen Prüfsumme und Größe seines Manifests (mindestens 0.18.0; `THIXDESK_AGENT_FEED` nennt eine andere Quelle); das Token des Geräts geht in eine Datei, die nur dieser Benutzer lesen kann (nie auf die Kommandozeile), und der Agent löscht sie nach dem Lesen. Das Symbol des Agents im Infobereich zeigt, wenn jemand zusieht. **Ausschalten** entfernt den Agent (mit dem installierten Programm, nicht einer Kopie) und das Gerät beim Server; ein von Hand installierter Agent bleibt unberührt. Der Agent nimmt über die Verbindung **keine Programme vom Server** an (kein Update-Plugin): eine neuere Fassung installiert ThixDesk. Beim Deinstallieren von ThixDesk (Windows) werden Agent und Gerät mit entfernt; ist ein Agent da, von dem ThixDesk nichts mehr weiß (Einstellungen verloren), bietet die Seite „Agent entfernen“ an. Das Konto, über das es läuft, lässt sich erst abmelden oder entfernen, wenn der Schalter aus ist.
- Richtlinien für Administratoren (Registry `HKLM\SOFTWARE\Policies\ThixDesk`, macOS Konfigurationsprofil): `DisableSharing` (kein Freigeben), `DisableUnattended` (kein unbeaufsichtigter Zugriff).
- **Noch nicht**: der Verlauf (die Liste der letzten Sitzungen).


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
