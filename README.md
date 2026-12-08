# ThixDesk

Fernwartung wie TeamViewer für **Windows und macOS** aus der Reihe der Thix-Apps: einen anderen PC über ID und Kennwort sehen und steuern, den eigenen PC freigeben, **QuickDesk** für Kunden ohne Installation.

Verbunden wird immer über einen Server, der die **Desk-API v1** spricht: [Matgate](https://github.com/Real-TTX/Matgate), [MatDesk](https://github.com/Real-TTX/MatDesk) oder MatRemote.

Konzept und Plan: [Matgate/docs/thixdesk-plan.md](https://github.com/Real-TTX/Matgate/blob/main/docs/thixdesk-plan.md)

| | |
|---|---|
| Akzent | `#9333EA` |
| ThixCloud-App | `desk` |
| Bildformat v1 | `tiles` (verlustfrei, ohne Decoder) |
| Stand | Schritt 5: Gerüst und Betrachter – Server, Anmeldung im Browser, wartende Sitzungen, Einladungen, Sitzung mit Kennwort, Nachfrage am anderen PC, Bild, Maus und Tastatur |

![Startseite](docs/images/main-start-light.png)

## Was geht

- **Server** (Einstellungen › Server): Matgate, MatDesk oder MatRemote eintragen – ThixDesk erkennt sie über `GET /app/api/desk/info` und lehnt Server ohne `api >= 1` mit einer klaren Meldung ab. Mehrere Konten, eines ist der Standard. Angemeldet wird im Browser (PKCE, `client_id=thixdesk`), das Geräte-Token liegt im Tresor (Windows DPAPI, macOS Schlüsselbund).
- **Anderen PC steuern** (Start): Desk-ID eingeben und verbinden, oder einen der **wartenden PCs** wählen (Einladungen, Geräte). Das Kennwort steht auf dem Bildschirm des anderen PCs; danach fragt der andere PC die Person dort („Zulassen?“), bis dahin zeigt ThixDesk „Warte auf Bestätigung am anderen PC …“. Sagt die Person nein, steht dort „Abgelehnt“.
- **QuickDesk erstellen**: legt eine Einladung auf dem Server an und zeigt Code und Links für Windows und macOS.
- **Sitzung**: das Bild als Kacheln, Maus, Tastatur mit Scancodes, Strg+Alt+Entf, Vollbild mit schwebender Leiste, Statusleiste (Bilder/s, Latenz, Datenrate), als Tab oder eigenes Fenster.
- **Favoriten**: „Merken“ neben dem Verbinden-Knopf behält einen Computer mit Name und Desk-ID; die Liste steht je Server auf der Startseite.
- **ThixCloud** (Einstellungen › ThixCloud, App-ID `desk`): gleicht die **Server** (ohne Anmeldung) und die **Favoriten** zwischen allen Computern eines Kontos ab – nie ein Geräte-Token oder Kennwort. Anmelden im Browser oder mit Benutzername und Passwort, oder gleich bei der Installation durch ThixLauncher. Beides lässt sich einzeln abschalten.
- **Noch nicht**: „Diesen PC freigeben“ und QuickDesk selbst (Schritte 6 und 9 des Plans), H.264, Zwischenablage, Ton.

## Bauen und testen

```
git clone --recurse-submodules https://github.com/Real-TTX/ThixDesk
dotnet build ThixDesk.slnx
dotnet test ThixDesk.slnx
```

Mehr (Ende-zu-Ende-Test gegen ein echtes Matgate, Snapshots, CI): [CLAUDE.md](CLAUDE.md). Die Bilder in `docs/images` stammen aus `dotnet run --project src/ThixDesk -- --snapshot docs/images`.
