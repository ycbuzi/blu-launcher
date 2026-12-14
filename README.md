# BLU Launcher

A Windows front end for two console-game runtimes:

- **Xbox (BLU)**: runs an Xbox Series X|S game's executable through `blu.exe`.
- **PS5 (AnyPS5)**: runs a game relinked by AnyPS5 into a Windows executable.

The launcher keeps a library of games with separate settings for each. It embeds the game window, starts and stops the game, shows a live log, frame rate and memory use, manages a mods folder, and can show a Discord "Playing" card. Only one game runs at a time (shared mutex `Global\BluOneGame`).

## Screenshots

| Xbox game | PS5 game |
|---|---|
| ![Xbox game settings and live view](docs/images/xbox.png) | ![PS5 game settings](docs/images/ps5.png) |
| **Mods** | **Tools** |
| ![Mods tab: DLL and file mods](docs/images/mods.png) | ![Tools tab: checks, setup, folders, Discord](docs/images/tools.png) |
| **Runs** (during a run) | |
| ![Runs tab: run history and log viewer](docs/images/runs.png) | |

The screenshots use a demo folder and no game.

## What you supply

This repository has only the launcher's source code. It has no games, game files, keys, runtimes or game art. You supply:

- your own legally obtained game, dumped from hardware you own;
- the runtime for it: a `blu.exe` build for Xbox games, or an AnyPS5 build for PS5 games.

Don't open issues or pull requests that contain game files, keys or copyrighted assets.

## Build

You need Windows 10 or 11 with the .NET Framework 4.x, which Windows includes. No SDK is needed.

```
build-launcher.cmd
```

This writes `bin\BLU Launcher.exe`. Pass a path to write the exe somewhere else: `build-launcher.cmd "D:\somewhere\BLU Launcher.exe"`.

If Windows says "Access is denied" when starting a fresh build, a Defender attack surface reduction rule (block executables that aren't yet common or old enough) may be blocking it. Add the output folder to the ASR exclusions or build into a folder that's already excluded.

## Setup

- **blu.exe**: the first Xbox Play asks where `blu.exe` is and remembers its folder (`blu.root` in the settings). `BLU_ROOT` overrides it. A BLU checkout with `target\release\blu.exe` also works.
- **Games**: pick each game's executable in the launcher. An AnyPS5 game folder needs `app0\` and `libs\` beside the executable.
- **Settings** go to `%LOCALAPPDATA%\blu\launcher-settings.txt`. Set `BLU_HOME` to keep them somewhere else. Logs go to `logs\`, and mods to `mods\`, under the same folder.
- **Discord card**: optional. Paste your own Discord Application ID on the Tools tab.
- **First start**: with no settings file yet, a setup window asks where `blu.exe` and the games are. Tools > Setup brings it back.

## Features

- **Library**: the Xbox game, the PS5 game and any number of added AnyPS5 games. Each PS5 game keeps its own options.
- **Live view**: state, FPS, video and game memory, memory room, shaders and run time while the game runs; banners for known problems (missing DLSS files, incomplete game files, low memory).
- **Runs tab**: one line per finished run (time, exit code, average and lowest FPS, video memory peak, error and warning counts) from `logs\runs.csv`, and a log viewer with an errors-only view and a crash summary to copy into a bug report.
- **Mods tab** (Xbox): turn DLL mods and file mods on and off without deleting anything. Each DLL mod shows whether it loaded in the last run (and why not, if it failed); each file mod shows whether it replaces one of the game's files or is new. Drop .dll, .zip or folders on the tab, or on the launcher's icon, to add them; Remove sends a mod to the Recycle Bin. A DLL that is not a 64-bit Windows DLL is flagged before any run, and "Turn all mods off" plays without mods, then turns back on exactly the ones that were on.
- **Tools tab**: check this PC, sum up the last run, setup, update check, folders and the Discord card.
- **Controller**: Xbox pads (XInput) and PlayStation or other USB pads (DualSense, DualShock and generic HID, through Windows' joystick API) work at the same time. The D-pad or left stick moves between controls, A or Cross presses, B or Circle backs out, left/right changes a choice, LB/RB or L1/R1 switch tabs and Start or Options plays. It is ignored while a game runs or another program is in front.
- **Smooth Motion** (PS5 games, RTX 40/50): switches NVIDIA Smooth Motion in the driver profile of the game's own executable, never the global profile. Saving it asks Windows for administrator rights.
- **Update check**: Tools > Check for updates reads the newest GitHub release of `update.repo=owner/name` (set in the settings file). `update.auto=1` checks once a day at start. Nothing is downloaded.

`BLU Launcher.exe --play` starts the selected game with its saved settings.

## License

Dual-licensed under MIT or GPL-3.0, at your option: see `LICENSE-MIT` and `LICENSE-GPL-3.0`.
