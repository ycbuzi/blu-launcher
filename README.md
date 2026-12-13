# BLU Launcher

A Windows front end for two console-game runtimes:

- **Xbox (BLU)**: runs an Xbox Series X|S game's executable through `blu.exe`.
- **PS5 (AnyPS5)**: runs a game relinked by AnyPS5 into a Windows executable.

The launcher keeps a library of games with separate settings for each. It embeds the game window, starts and stops the game, shows a live log, frame rate and memory use, manages a mods folder, and can show a Discord "Playing" card. Only one game runs at a time (shared mutex `Global\BluOneGame`).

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

This writes `bin\BLU Launcher.exe`.

## Setup

- **blu.exe**: set `BLU_ROOT` to the folder that holds `blu.exe` (or a BLU checkout with `target\release\blu.exe`). Without it, the launcher looks in its own folder and in parent folders that contain a `.blu-root` file.
- **Games**: pick each game's executable in the launcher. An AnyPS5 game folder needs `app0\` and `libs\` beside the executable.
- **Settings** go to `%LOCALAPPDATA%\blu\launcher-settings.txt`. Set `BLU_HOME` to keep them somewhere else. Logs go to `logs\`, and mods to `mods\`, under the same folder.
- **Discord card**: optional. Paste your own Discord Application ID on the Tools tab.

`BLU Launcher.exe --play` starts the selected game with its saved settings.

## License

Dual-licensed under MIT or GPL-3.0, at your option: see `LICENSE-MIT` and `LICENSE-GPL-3.0`.
