# ThixDesk – Logo

Ein Bildschirm mit einem Mauszeiger darauf: einen anderen PC sehen und steuern. Auf einer purpurnen Kachel. Akzentfarbe
**#9333EA** (weißer Text 5,4 : 1), Verlauf der Kachel **#C792FF → #9333EA**, dunkles Purpur **#4C1D95** (Wolke). Alle
Detailstufen zeigen denselben Bildschirm auf einem 256er-Raster.

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 48 px): Bildschirm und Zeiger auf der Verlaufskachel | App-Icon (Windows .ico ab 48 px, macOS .icns), Fenster, Über-Seite |
| `logo-small.svg` | reduziert (16–32 px): dickerer, größerer Bildschirm, Kachel randlos, einfarbig | Favicon, kleine .ico-Größen, Taskleiste |
| `logo-tray.svg` | einfarbig, ohne Kachel: Bildschirm und Zeiger | macOS-Menüleiste (Template-Bild, das System färbt es) |
| `logo-cloud.svg` | voll, randlose Kachel mit Wolke | Kachel für Startbildschirme und die ThixCloud (auch „maskable“): `png/thixdesk-cloud-*.png` |
| `logo-full.svg` | Icon + Wortmarke „Thix**Desk**“ | README, Kopfzeilen, Über-Seiten |

`png/` enthält alle gerenderten Größen. Neu erzeugen (nach jeder Änderung an einer SVG):

```
cd tools && npm install && node render-icons.js
```

Das Skript rendert mit Playwrights Headless-Shell (unter Windows nicht mit Edge: jeder Edge-Start mit frischem Profil zählt als
Fehlversuch an der Windows-Anmeldung) und schreibt zusätzlich `src/ThixDesk/Assets/*` (thixdesk.ico, Tray-Icons, Logos).
Die macOS-Varianten `png/thixdesk-mac-*.png` halten Apples Rand um die Kachel ein; `scripts/package-macos.sh` baut daraus das `.icns`.
