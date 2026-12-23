<img src="assets/logo.png" width="96" alt="FeatherCap-Logo">

# FeatherCap

Federleichter Viewer für die Elgato HD60 S unter Windows: Bild und Ton mit möglichst wenig Last und Verzögerung, ohne Aufnahme.

## Installieren

1. Den Treiber der Elgato HD60 S installieren (kommt mit der Elgato-Software).
2. `FeatherCap-Setup-<version>.exe` aus den [Releases](../../releases/latest) herunterladen und starten.

FeatherCap wird nur für das eigene Benutzerkonto installiert und braucht keine Adminrechte. Benötigt wird die [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0); fehlt sie, weist das Setup darauf hin. Das Setup ist nicht signiert, Windows SmartScreen kann deshalb beim ersten Start warnen.

## Bedienung

| Eingabe | Funktion |
|---|---|
| F11, F, Alt+Enter, Doppelklick | Vollbild (Esc beendet) |
| Mausrad, Pfeil hoch/runter | Lautstärke |
| M | Stumm |
| T | Immer im Vordergrund |
| I | Messwerte im Bild |
| Rechtsklick | Menü mit allen Funktionen, Fenstergröße, Neu verbinden, Beenden |

## Technik

- Bild und Ton kommen über DirectShow vom Elgato-Treiber (YUY2 1080p, 48 kHz Stereo).
- Direct3D 11 rechnet jedes Bild auf der GPU um und zeigt es sofort an.
- Der Ton läuft über einen kurzen Puffer an WASAPI und folgt dem Windows-Standardgerät.
- Keine Fremdbibliotheken.

## Selbst bauen

Benötigt nur das .NET 10 SDK:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Das Setup liegt danach in `out`. `assets/make_logo.py` erzeugt Logo und Icon neu (benötigt Python mit Pillow).

Diagnose: `FeatherCap.exe --probe <datei>` listet Geräte und Formate, `--bench <sekunden> <datei>` läuft stumm und protokolliert Messwerte.

---

Privates Projekt, nicht mit Elgato oder Corsair verbunden. Elgato ist eine Marke der jeweiligen Inhaber.
