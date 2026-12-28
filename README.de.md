**Sprache:** [English](README.md) · **Deutsch** · [Українська](README.uk.md) · [Русский](README.ru.md)

# Game Optimizer

Eine Windows-App, die deinen PC auf Spiele und VR vorbereitet (Meta Quest Link, Air Link, Virtual Desktop, SteamVR): Sie findet, was Spiele bremst, beschleunigt das System, zeigt Temperaturen und Auslastung und übertaktet und kühlt die Grafikkarte. Alles, was die App ändert, lässt sich mit einer Schaltfläche rückgängig machen.

Sprachen der App: Deutsch, Englisch, Ukrainisch, Russisch. Es gibt auch eine Version für Linux.

**[⬇ Für Windows herunterladen](https://github.com/hiand22/game-optimizer/releases/latest/download/GameOptimizer-Setup.exe)** · [Alle Dateien der neuesten Version](https://github.com/hiand22/game-optimizer/releases/latest)

| Start | VR |
|---|---|
| ![Start: Überblick über den PC und Live-Kacheln](docs/screenshots/app-home.png) | ![VR: Headset, SteamVR-Voreinstellungen und OpenXR](docs/screenshots/app-vr.png) |
| **Bericht nach dem Spiel** | **Linux** |
| ![Bericht nach dem Spiel: Temperaturen, Auslastung und was gebremst hat](docs/screenshots/app-game-report.png) | ![Das Fenster der Linux-App unter Ubuntu](docs/screenshots/linux-home.png) |

## Installation unter Windows

Du brauchst Windows 10 oder 11 (64 Bit). Sonst musst du nichts installieren.

Mindestens nötig: **Intel Core i5 der 3. Generation** (4 Kerne) oder ein gleich schneller Prozessor von AMD. Windows 11 unterstützt offiziell nur Intel ab der 8. Generation.

1. Lade **GameOptimizer-Setup.exe** über den Link oben herunter.
2. Starte die Datei und klicke auf „Installieren“. Windows fragt nach Administratorrechten: Die App kommt nach Program Files, wo andere Programme ihr keine Dateien unterschieben können.
   Erscheint „Der Computer wurde durch Windows geschützt“, klicke auf „Weitere Informationen“ → „Trotzdem ausführen“: Die App hat noch kein kostenpflichtiges Microsoft-Zertifikat.
3. Die App erscheint im Startmenü und, wenn du das Häkchen stehen lässt, auf dem Desktop. Bei jedem Start fragt sie nach Administratorrechten — ohne sie kann sie Energiesparplan, Dienste und Grafikkarten-Einstellungen nicht ändern.

Danach aktualisiert sich die App selbst: Gibt es eine neue Version, erscheint oben links die Karte „Version … ist da“. „Jetzt aktualisieren“ öffnet ein eigenes Fenster: was neu ist, die Schritte mit Häkchen und der Neustart.

**Deinstallieren:** „Einstellungen“ → „Apps“ → „Installierte Apps“ → „Игровой оптимизатор“ (Game Optimizer) → „Deinstallieren“. Das Fenster zeigt, was entfernt wird und was bleibt. Vorher stellt die App die Einstellungen wieder her, die sie geändert hat; der Treiber PawnIO und DLSS-5-Mods in Spielen werden separat entfernt.

## Installation unter Linux

Eine App mit Fenster (Python + GTK 4) — dieselben Bereiche wie unter Windows; ohne grafische Oberfläche öffnet sich ein Menü im Terminal. Die Sprache richtet sich nach dem System: Deutsch, Englisch, Ukrainisch oder Russisch.

```bash
curl -LO https://github.com/hiand22/game-optimizer/releases/latest/download/game-optimizer-linux.sh
bash game-optimizer-linux.sh
```

Starte das Skript ohne `sudo` — Linux fragt selbst nach dem Passwort, wenn eine Änderung es braucht. Im Fenster legt „Einstellungen“ → „Installieren“ ein Symbol im App-Menü an (in deinem Benutzerordner, ohne Passwort). Fehlt GTK 4, bietet das Skript an, es zu installieren (unter Ubuntu: `python3-gi`, `gir1.2-gtk-4.0`, `gir1.2-adw-1`).

**Steam Deck (SteamOS):** dieselbe Datei. Wechsle in den Desktop-Modus, lade sie im Browser herunter und starte sie in Konsole. Die App erkennt LCD und OLED und zeigt dann den Bereich „Steam Deck“ und ein Ladelimit. Für Änderungen brauchst du ein Administratorpasswort — der Benutzer `deck` hat ab Werk keins, lege es mit `passwd` fest. Fehlt GTK 4 in SteamOS, bietet das Menü im Terminal dieselben Funktionen.

So prüfst du, ob die Datei echt ist: `sha256sum game-optimizer-linux.sh` muss mit der Zeile „SHA256 Linux-скрипта“ in der [Beschreibung des Releases](https://github.com/hiand22/game-optimizer/releases/latest) übereinstimmen.

Das kann die App: Spielmodus und leiser Modus (Energieprofil oder Laptop-Modus, CPU-Governor, CPU-Boost, Leistungslimit der NVIDIA- oder AMD-Grafikkarte, `vm.max_map_count` wie in SteamOS, Split Lock Mitigation), Ladelimit des Akkus, Infos zum PC (`--info`), das Fenster „Alle Sensoren“ wie HWiNFO (Temperaturen, Lüfter, Takt, Auslastung, Laufwerke mit SMART-Zustand, Netzwerk und WLAN, Akkuzustand und die Hardware: Mainboard, Prozessor, Grafikkarte, Speicher, Laufwerke, Monitore, Audio; für SMART braucht es smartmontools, die App bietet an, es zu installieren), Tipps für Spiele (Proton, GameMode, MangoHud) und „Wiederherstellen“. Nach einem Neustart bleiben nur Energieprofil und Ladelimit, alles andere geht von selbst zurück.

## Was die Windows-App kann

| Bereich | Was es dort gibt |
|---|---|
| **Start** | „Dein PC“ auf einer Karte mit einem 3D-Modell des PC-Gehäuses oder Laptops (Modell, Prozessor, Grafikkarte, Speicher, Laufwerke, Windows, Laufzeit, PC-Klasse, bei Laptops der Akku), ein Umschalter für den Modus (Leise / Ausgewogen / Turbo) und alle Bereiche als Kacheln mit ihrem Zustand. „PC-Check“ zeigt in einem eigenen Fenster, was Spiele und VR bremst, ob der Virenschutz an ist und ob ein Miner läuft; vom Tipp kommst du mit einem Klick in den Bereich, in dem du es behebst. |
| **Sensoren** | Wie GPU-Z und HWiNFO: Grafikkarte, Prozessor mit jedem Kern, Speicher, Laufwerke und Netzwerk in Echtzeit. Jeder Sensor zeigt den aktuellen Wert, Minimum, Maximum, Durchschnitt und ein Diagramm über 1 oder 10 Minuten. Dasselbe gibt es in einem separaten Fenster: Es kann im Vordergrund bleiben und die Werte in eine Datei schreiben. Läuft ein Spiel mit Profil, siehst du auch seine FPS. Dazu Laufzeit, Prozesse, Dienste, Datenverkehr, Füllstand jedes Laufwerks und eine Prozesstabelle wie im Task-Manager. Die Temperatur von Intel- und AMD-Ryzen-Prozessoren liefert der Treiber PawnIO: Das Setup installiert ihn, wenn du „CPU-Temperatur“ einschaltest. Auf einem echten Ryzen wurde das noch nicht geprüft. |
| **Boost** | Energiesparplan „maximale Leistung“, Windows-Spielmodus, Aufnahme der Xbox Game Bar ausschalten, Shader-Cache (NVIDIA, AMD, Intel, DirectX, Steam) und temporäre Dateien löschen. Bei jeder Einstellung steht, wie sie gerade gesetzt ist. |
| **Spielprofile** | Vorbereitung auf das Spiel: ausgewählte Programme schließen und Speicher freigeben, „Bereit zum Spielen?“ (kurzer Check: Akku, Speicher, freier Platz, Downloads, Temperatur der Grafikkarte), „Tastatur und Maus für Spiele“ (kein Fenster „Einrastfunktion“, keine Mausbeschleunigung). Spiele aus Steam, von Epic und über Verknüpfungen (GOG, Ubisoft und andere): ein Profil für jedes Spiel und Grafiktipps für deine Hardware. Nach jedem Spiel mit Profil gibt es einen Bericht: Spielzeit, durchschnittliche FPS und 1% Low, Temperaturen, Auslastung und was gebremst hat. |
| **Speicher** | Unnötiges aus dem Autostart nehmen: Telemetrie, Launcher. Die Programme selbst bleiben; deinstalliert wird nur Copilot — wenn du es auswählst. |
| **NVIDIA** | Nur mit einer NVIDIA-Grafikkarte: Treibereinstellungen einzeln (Energie, Latenz, Texturen, V-Sync, DLSS 4.5, DLAA) mit Hinweisen und fertigen Profilen, dazu die Technologien deiner Grafikkarte (DLSS 4.5, DLSS 5 auf RTX 50, Frame Generation, Smooth Motion, Reflex, RTX HDR). Mit den „Beta-Funktionen“ in den „Einstellungen“ kommen DLSS-5-Mods dazu: Die App installiert OptiScaler in ein Spiel und entfernt ihn wieder; bei Spielen mit Anti-Cheat warnt sie, weil dort für einen Mod ein Bann droht. |
| **AMD** | Nur mit einer AMD-Radeon-Grafikkarte: was du in AMD Software für Spiele und VR einschalten solltest, und die Technologien deiner Grafikkarte (FSR 4.1, Fluid Motion Frames 2, HYPR-RX, Anti-Lag 2, Smart Access Memory). |
| **Übertakten und Kühlung** | Die Modi „Leise“, „Ausgewogen“, „Turbo“ und „Manuell“: Leistung und Lüfterkurve der Grafikkarte, Übertakten automatisch oder mit Schiebereglern, CPU-Boost und Taktlimit des Prozessors. Die Spannung bleibt unverändert. Ein Neustart setzt die Übertaktung im Treiber zurück; die App schaltet sie beim Start wieder ein, wenn es danach keinen Absturz gab. |
| **Laptop** | Nur auf Laptops: der Modus „Leise / Ausgewogen / Turbo“ (ASUS über die Firmware wie in G-Helper, Lenovo Legion wie Fn+Q, andere über den Windows-Energiemodus), Ladelimit des Akkus (ASUS), Akkuzustand (Kapazität ab Werk und jetzt, Verschleiß und Ladezyklen — wenn der Akku sie meldet), Bildwiederholrate, „Auto“ am Netz und im Akkubetrieb, Spiele auf der starken Grafikkarte. |
| **VR** | Dein PC und dein Headset (Quest, Index, Vive, Pico und andere) in einem 3D-Bild: Du siehst, wie sie verbunden sind — per Kabel oder über WLAN. Technische Daten des Headsets und was SteamVR und Meta Horizon Link darüber wissen. Fertige SteamVR-Einstellungen für Headset und Grafikkarte, ein OpenXR-Umschalter, Prüfung der VR-Programme und des Netzwerks. |
| **Einstellungen** | Updates, Aussehen (Stil „Windows 11“ oder „Linux“, Fenstertransparenz, jede Farbe für Schaltflächen), Symbol neben der Uhr und Start mit Windows, Bericht nach dem Spiel, „App-Check“, „Wiederherstellen“ (alles oder einzelne Punkte), Sprache, „Was ist neu“ (Neuigkeiten und alle Updates), „Problem melden“ (öffnet ein Formular auf GitHub, in dem Version und Hardware schon stehen), „Über die App“ (Lizenz und Datenschutz). |

## Eigene Modelle für Headset, PC-Gehäuse, Laptop und Grafikkarte

Die App kann Modelle aus Dateien zeigen, die du selbst ablegst. Solange es keine Dateien gibt, zeigt sie die eingebauten Modelle.

1. Öffne den Ordner `models` neben der App. Bei der installierten App ist das `C:\Program Files\GameOptimizer\models` (du brauchst Administratorrechte). Die Schaltfläche „Ordner öffnen“ findest du in „Einstellungen“ → „Eigene Modelle“.
2. Lege die Modelldatei mit dem passenden Namen ab: `quest2.fbx`, `quest3.fbx`, `questpro.fbx`, `pico4.fbx`, `index.fbx`, `vive.fbx`, `reverb.fbx`, `beyond.fbx` für Headsets; `tower.fbx` für das PC-Gehäuse; `laptop.fbx` für den Laptop; `gpu.fbx` für die Grafikkarte.
3. Eine Textur muss nicht sein: Dafür legst du neben das Modell einen Ordner mit Bildern, der den Modellnamen im Namen trägt (zum Beispiel `Quest2 Textures`); die Datei mit der Grundfarbe braucht `base_color`, `diffuse` oder `albedo` im Namen.
4. Starte die App neu. In „Einstellungen“ → „Eigene Modelle“ siehst du, ob die Datei gefunden wurde, und kannst jedes Modell ausschalten.

Anforderungen: FBX-Format (Export aus Blender funktioniert), Datei bis 25 MB, bis 15 000 Flächen. Passt ein Modell nicht, zeigt die App das eingebaute.

Lege nur Modelle ab, die du benutzen darfst.

## Sicherheit

- Updates werden nur installiert, wenn die Datei mit dem Schlüssel des Entwicklers signiert ist und die Versionsnummer darin zum Release passt. Den Schlüssel hat nur der Entwickler: Selbst wenn jemand im Namen dieses Repositorys eine Fälschung hochlädt, installiert die App sie nicht.
- Vor jeder Änderung merkt sich die App, wie es war, und stellt das mit „Wiederherstellen“ wieder her. Fremde Einträge, die jemand in ihre Sicherungsdatei schmuggelt, wendet sie nicht an.
- Systemprogramme (powercfg und andere) und Treiberbibliotheken startet die App nur aus dem Windows-Ordner und nicht „das Erstbeste“.
- NVIDIA-Einstellungen und Übertaktung laufen über die offiziellen Schnittstellen von NVIDIA (NVAPI, NVML). Laptops von ASUS und Lenovo steuert die App mit denselben Firmware-Befehlen wie die Programme der Hersteller.
- Berichte an den Entwickler enthalten weder Benutzernamen noch Computernamen, und vor dem Senden zeigt die App, was darin steht.

## Für Entwickler

Gebaut wird mit dem C#-Compiler, der in Windows schon enthalten ist — installieren musst du nichts:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
```

- Die CPU-Temperatur lesen die Module `IntelMSR.bin` (Intel) und `AMDFamily17.bin` (AMD Ryzen) in Version 0.2.12 aus [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12). Lege sie nach `src\pawnio`, zusammen mit `COPYING` unter dem Namen `COPYING-PawnIO-Modules.txt`. Ohne die Module lässt sich die App auch bauen, dann aber ohne diese Temperatur.
- Selbsttest: `GameOptimizer.exe --selftest result.txt`; das Linux-Skript auf einem nachgebildeten System: `bash linux/test-linux.sh`.
- Neue Version: Erhöhe die Nummer in `src/version.txt`, beschreibe die Änderungen in `src/whatsnew.txt` (Übersetzungen in `src/whatsnew.uk.txt`, `src/whatsnew.en.txt` und `src/whatsnew.de.txt`) und starte `src\publish.ps1`. Das Skript baut die App, signiert sie, prüft die Signatur, lädt den Code hoch und erstellt das Release auf GitHub.

## Feedback

Fehler gefunden oder eine Idee? [Erstelle ein Issue](https://github.com/hiand22/game-optimizer/issues/new/choose) — dort gibt es Formulare für Fehler und Ideen. In der App trägt „Einstellungen“ → „Problem melden“ Version und Hardware von selbst ein.

## Lizenz

[GPL-3.0](LICENSE) © 2026 hiand22. Du darfst die App nutzen, untersuchen, ändern und weitergeben; eine geänderte Version darfst du nur ebenfalls mit offenem Quellcode und unter derselben Lizenz veröffentlichen.

In der Windows-App stecken zwei fremde Teile: [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel, MIT-Lizenz) zählt die FPS, und die Module IntelMSR und AMDFamily17 aus [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) (LGPL-2.1) lesen die Temperatur von Intel- und AMD-Ryzen-Prozessoren. Ihre Lizenzen legt die App daneben ab.

Datenschutz: Die App sammelt keine Daten über dich und verbindet sich nur mit GitHub — mehr dazu in [PRIVACY.md](PRIVACY.md#deutsch).
