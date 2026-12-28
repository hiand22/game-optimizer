**Language:** **English** · [Deutsch](README.de.md) · [Українська](README.uk.md) · [Русский](README.ru.md)

# Game Optimizer

A Windows app that gets your PC ready for games and VR (Meta Quest Link, Air Link, Virtual Desktop, SteamVR): it finds what slows games down, speeds up the system, shows temperatures and load, and overclocks and cools the graphics card. Everything the app changes can be undone with one button.

App languages: English, German, Ukrainian, Russian. A Linux version is included.

**[⬇ Download for Windows](https://github.com/hiand22/game-optimizer/releases/latest/download/GameOptimizer-Setup.exe)** · [All files of the latest version](https://github.com/hiand22/game-optimizer/releases/latest)

| Home | VR |
|---|---|
| ![Home: a summary of the PC and live tiles](docs/screenshots/app-home.png) | ![VR: the headset, SteamVR presets and OpenXR](docs/screenshots/app-vr.png) |
| **After-game report** | **Linux** |
| ![After-game report: temperatures, load and what held the game back](docs/screenshots/app-game-report.png) | ![The Linux app window on Ubuntu](docs/screenshots/linux-home.png) |

## Installing on Windows

Requires Windows 10 or 11 (64-bit). Nothing else to install.

Minimum processor: **Intel Core i5 of the 3rd generation** (4 cores), or an AMD processor of the same speed. Windows 11 officially supports only Intel 8th generation and newer.

1. Download **GameOptimizer-Setup.exe** from the link above.
2. Run it and click «Install». Windows will ask for administrator rights — the app goes into Program Files, where other programs can't plant their files.
   If you see «Windows protected your PC», click «More info» → «Run anyway»: the app doesn't have a paid Microsoft certificate yet.
3. The app appears in the Start menu and, if you leave the checkbox on, on the desktop. It asks for administrator rights on every start — without them it can't change the power plan, services and graphics card settings.

After that the app updates itself: when a new version is out, a «Version … is out» card appears at the top left. «Update now» opens a separate window: what's new, the steps with check marks, and the restart.

**Uninstall:** Settings → Apps → Installed apps → «Игровой оптимизатор» (Game Optimizer) → Uninstall. The window shows what will be removed and what stays. Before removal the app restores the settings it changed; the PawnIO driver and DLSS 5 mods in games are removed separately.

## Installing on Linux

An app with a window (Python + GTK 4) — the same sections as on Windows; without a desktop it opens a menu in the terminal. The language follows the system: English, German, Ukrainian or Russian.

```bash
curl -LO https://github.com/hiand22/game-optimizer/releases/latest/download/game-optimizer-linux.sh
bash game-optimizer-linux.sh
```

Run it without `sudo` — Linux asks for your password when a change needs it. In the window, «Settings» → «Install» adds an icon to the app menu (into your home folder, no password). If GTK 4 is missing, the script offers to install it (on Ubuntu: `python3-gi`, `gir1.2-gtk-4.0`, `gir1.2-adw-1`).

**Steam Deck (SteamOS):** the same file. Switch to Desktop Mode, download it in the browser and run it in Konsole. The app recognises LCD and OLED models and adds a Steam Deck section and a charge limit. Changes need an admin password — the `deck` user has none by default; set one with `passwd`. If SteamOS lacks GTK 4, the terminal menu has all the same features.

To check the file is genuine: `sha256sum game-optimizer-linux.sh` must match the «SHA256 Linux-скрипта» line in the [release notes](https://github.com/hiand22/game-optimizer/releases/latest).

What it does: gaming and quiet modes (power profile or laptop mode, CPU governor, CPU Boost, NVIDIA or AMD GPU power limit, `vm.max_map_count` like SteamOS, split lock mitigation), battery charge limit, PC information (`--info`), a sensors window like HWiNFO («All sensors»: temperatures, fans, clocks, load, disks with SMART health, network and Wi-Fi, battery health, and the hardware: board, CPU, GPU, memory, disks, displays, audio; SMART needs smartmontools, which the app offers to install with your administrator password), gaming tips (Proton, GameMode, MangoHud) and «Restore». Only the power profile and the charge limit survive a reboot; everything else goes back by itself.

## What the Windows app does

| Section | What's there |
|---|---|
| **Home** | «Your PC» in one card with a 3D model of the tower or laptop (model, CPU, GPU, memory, storage, Windows, uptime, PC class, battery on laptops), a mode switch (Silent / Balanced / Turbo) and all sections as tiles with their status. «PC check» opens a window that shows what slows games and VR down, whether antivirus is on and whether a crypto miner is running; one click on a tip takes you to the section that fixes it. |
| **Sensors** | Like GPU-Z and HWiNFO: GPU, CPU with every core, memory, disk and network in real time. Each sensor shows now, minimum, maximum, average and a graph for 1 or 10 minutes. The same is available in a separate window that can stay on top and write the readings to a file. While a game with a profile is running, you also see its FPS. Also uptime, processes, services, traffic, how full each drive is, and a process table like Task Manager. The temperature of Intel and AMD Ryzen processors comes from the PawnIO driver, which the installer sets up if you turn on «CPU temperature». It hasn't been tried on a real Ryzen yet. |
| **Boost** | «Maximum performance» power plan, Windows Game Mode, turning off Xbox Game Bar recording, clearing the shader cache (NVIDIA, AMD, Intel, DirectX, Steam) and temporary files. Each setting shows its current state. |
| **Game profiles** | Getting ready to play: close chosen apps and free up memory, «Ready to play?» (a quick check: battery, memory, disk space, downloads, GPU temperature), «Keyboard and mouse for games» (no Sticky Keys pop-up, no mouse acceleration). Games from Steam, Epic and found by shortcuts (GOG, Ubisoft and others): a profile for each and graphics tips for your hardware. After each game with a profile — a report: play time, average FPS and 1% low, temperatures, load and what held it back. |
| **Memory** | Remove unneeded startup items: telemetry, launchers. The apps stay installed; only Copilot is uninstalled, if you choose it. |
| **NVIDIA** | Only with an NVIDIA card: driver settings one by one (power, latency, textures, V-Sync, DLSS 4.5, DLAA) with hints and ready-made profiles, plus your card's technologies (DLSS 4.5, DLSS 5 on RTX 50, frame generation, Smooth Motion, Reflex, RTX HDR). With «Beta features» turned on in Settings you also get DLSS 5 mods: the app installs OptiScaler into a game and removes it again, and warns you about games with anti-cheat, where a mod can get you banned. |
| **AMD** | Only with an AMD Radeon card: what to turn on in AMD Software for games and VR, and your card's technologies (FSR 4.1, Fluid Motion Frames 2, HYPR-RX, Anti-Lag 2, Smart Access Memory). |
| **Overclock and cooling** | «Silent», «Balanced», «Turbo» and «Manual» modes: GPU power and fan curve, auto or slider overclocking, CPU boost and frequency cap. Voltage is never touched. A reboot resets the overclock in the driver; the app turns it back on when it starts, unless there was a crash after it. |
| **Laptop** | Only on laptops: «Silent / Balanced / Turbo» mode (ASUS via firmware, like G-Helper; Lenovo Legion like Fn+Q; others via the Windows power mode), battery charge limit (ASUS), battery health (design and current capacity, wear and charge cycles where the battery reports them), screen refresh rate, «Auto» on AC and battery, games on the powerful GPU. |
| **VR** | Your PC and headset (Quest, Index, Vive, Pico and more) in one 3D picture that shows how they are connected: by cable or over Wi-Fi. Headset specs and what SteamVR and Meta Horizon Link know about it. Ready-made SteamVR presets for your headset and GPU, an OpenXR switch, VR app and network checks. |
| **Settings** | Updates, appearance («Windows 11» or «Linux» style, window transparency, any button color), icon near the clock and start with Windows, after-game report, «App check», «Restore» (everything or item by item), language, «What's new» (news and every update), «Report a problem» (opens a GitHub form with the version and hardware filled in), «About» (license and privacy). |

## Your own headset, PC tower, laptop and graphics card models

The app can show models from files you put in yourself. Until there are files, the built-in models are shown.

1. Open the `models` folder next to the app. For an installed copy it is `C:\Program Files\GameOptimizer\models` (administrator rights needed). The «Open folder» button is in Settings → «Your own models».
2. Put a model file with the right name: `quest2.fbx`, `quest3.fbx`, `questpro.fbx`, `pico4.fbx`, `index.fbx`, `vive.fbx`, `reverb.fbx`, `beyond.fbx` for headsets; `tower.fbx` for the PC tower; `laptop.fbx` for the laptop; `gpu.fbx` for the graphics card.
3. A texture is optional: a folder with pictures next to the model, with the model name in its name (for example `Quest2 Textures`), and the base color file with `base_color`, `diffuse` or `albedo` in its name.
4. Restart the app. Settings → «Your own models» shows whether each file was found, and each model can be turned off.

Requirements: FBX format (Blender export works), a file up to 25 MB, up to 15 000 faces. If a model does not fit, the app shows the built-in one.

Only put in models you have the right to use.

## Security

- Updates install only if the file is signed with the developer's key and the version inside matches the release. Only the developer has the key: even if someone uploads a fake under this repository's name, the app won't install it.
- Before every change the app remembers how it was and restores it with «Restore». It ignores foreign entries planted into its rollback file.
- System tools (powercfg and others) and driver libraries are run only from the Windows folder, never «whatever comes first».
- NVIDIA settings and overclocking go through NVIDIA's official interfaces (NVAPI, NVML). ASUS and Lenovo laptops use the same firmware commands as the vendors' own apps.
- Reports to the developer contain no user name or computer name, and the app shows what's inside before sending.

## For developers

Build with the C# compiler that ships with Windows — nothing to install:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
```

- CPU temperature is read by the `IntelMSR.bin` (Intel) and `AMDFamily17.bin` (AMD Ryzen) modules, version 0.2.12, from [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12). Put them in `src\pawnio` together with `COPYING` named `COPYING-PawnIO-Modules.txt`. The app also builds without them, just without this temperature.
- Self-test: `GameOptimizer.exe --selftest result.txt`; the Linux script on a fake system: `bash linux/test-linux.sh`.
- New version: bump `src/version.txt`, describe changes in `src/whatsnew.txt` (translations in `src/whatsnew.uk.txt`, `src/whatsnew.en.txt` and `src/whatsnew.de.txt`) and run `src\publish.ps1`. It builds the app, signs it, checks the signature, pushes the code and creates the GitHub release.

## Feedback

Found a bug or have an idea? [Open an issue](https://github.com/hiand22/game-optimizer/issues/new/choose) — there are forms for bugs and ideas. In the app, «Settings» → «Report a problem» fills in the version and hardware for you.

## License

[GPL-3.0](LICENSE) © 2026 hiand22. You may use, study, change and share the app; a modified version may only be published as open source under the same license.

The Windows app includes two third-party parts: [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel, MIT license) counts FPS, and the IntelMSR and AMDFamily17 modules from [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) (LGPL-2.1) read the temperature of Intel and AMD Ryzen CPUs. The app puts their licenses next to them.

Privacy: the app collects no data about you and connects only to GitHub — see [PRIVACY.md](PRIVACY.md).
