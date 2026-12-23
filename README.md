<img src="assets/logo.png" width="96" alt="FeatherCap-Logo">

# FeatherCap

Federleichter Viewer für Capture Cards unter Windows: Bild und Ton mit möglichst wenig Last und Verzögerung, ohne Aufnahme.

## Installieren

1. Falls die Karte einen eigenen Treiber braucht, diesen installieren (bei der HD60 S kommt er mit der Elgato-Software).
2. `FeatherCap-Setup-<version>.exe` aus den [Releases](../../releases/latest) herunterladen und starten.

FeatherCap wird nur für das eigene Benutzerkonto installiert und braucht keine Adminrechte. Benötigt wird die [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0); fehlt sie, weist das Setup darauf hin. Das Setup ist nicht signiert, Windows SmartScreen kann deshalb beim ersten Start warnen.

## Unterstützte Karten

| Karte | Stand |
|---|---|
| Elgato HD60 S | getestet |
| Karten, die sich wie eine Webcam melden, z. B. HD60 S+, HD60 X, Cam Link 4K | sollten laufen, **ungetestet** |
| 4K60 Pro, 4K X, AVerMedia Live Gamer | vermutlich mit Einschränkungen, **ungetestet**; kein HDR |
| Karten, die nur komprimiertes H.264 liefern, z. B. HD PVR | nicht unterstützt |

Bekannte Karten erkennt FeatherCap selbst. Alle anderen Geräte wählst du per Rechtsklick → Bildquelle. Eine Webcam wird nie von selbst eingeschaltet.

Läuft eine Karte nicht? Rechtsklick → „Diagnosebericht speichern“ erzeugt eine Textdatei mit Geräten und Formaten, ohne Seriennummern.

## Bedienung

| Eingabe | Funktion |
|---|---|
| F11, F, Alt+Enter, Doppelklick | Vollbild (Esc beendet) |
| Mausrad, Pfeil hoch/runter | Lautstärke |
| M | Stumm |
| T | Immer im Vordergrund |
| I | Messwerte im Bild |
| Rechtsklick | Menü mit allen Funktionen, Bild- und Tonquelle, Bildformat, Fenstergröße, Neu verbinden, Beenden |

## Technik

- Bild und Ton kommen über DirectShow vom Treiber der Karte (YUY2, UYVY, NV12, YV12, I420, RGB32 oder MJPEG).
- Direct3D 11 rechnet jedes Bild auf der GPU um und zeigt es sofort an.
- Der Ton läuft über einen kurzen Puffer an WASAPI und folgt dem Windows-Standardgerät.
- Keine Fremdbibliotheken.

## Selbst bauen

Benötigt nur das .NET 10 SDK:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Das Setup liegt danach in `out`. `assets/make_logo.py` erzeugt Logo und Icon neu (benötigt Python mit Pillow).

Diagnose: `FeatherCap.exe --report <datei>` listet Geräte und Formate, `--bench <sekunden> <datei> [format]` läuft stumm und protokolliert Messwerte.

## Lizenz

[MIT](LICENSE)

---

Privates Projekt, nicht mit Elgato oder Corsair verbunden. Elgato ist eine Marke der jeweiligen Inhaber.
