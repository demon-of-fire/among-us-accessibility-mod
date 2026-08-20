# Among Us Accessibility Mod

An accessibility mod for **Among Us** (BepInEx plugin) that makes the game genuinely playable by blind and visually impaired players — no auto-completion, no hand-holding. Every feature preserves the experience: navigation keys, panned and pitched audio cues, spoken state read-outs, and manual confirmation, so gameplay and the alibi value of visual tasks stay intact.

## Features

- **Status read-out (H)** — your colour, role, alive/dead, room, tasks done, players alive, kill cooldown
- **Sabotage map (B)** — open/close and trigger sabotages by ear
- Spatial audio cues with panning/pitch to locate players, vents, and objects
- Spoken task state and task navigation
- NVDA / screen reader announcements built in

See `CHANGELOG.txt` for the full feature list and history.

## Requirements

- Among Us (Steam/Epic/Itch), latest version

BepInEx 6 (x64) is bundled in the release package — nothing else to install.

## Installation (folder package)

Download `AmongUsAccessibilityMod-v1.1.0.zip` from the
[releases page](https://github.com/demon-of-fire/among-us-accessibility-mod/releases/latest).

1. Find your Among Us game folder (Steam: right-click Among Us -> Manage -> Browse local files).
2. Copy **everything inside** the `AmongUsAccessibilityMod` folder into your Among Us game folder (so `winhttp.dll` lands next to `Among Us.exe`). Merge folders if asked.
3. Launch the game once, reach the main menu, close it, then launch again. The mod announces itself and reads out its controls (press **F1** any time for the full keybind list).

Full instructions are also inside the zip (`README.txt`).

### Already have BepInEx 6 installed?

Copy `Among.Us.Accessibility.Mod.dll` into `BepInEx/plugins/` and launch the game twice.

### Uninstall

Delete `BepInEx/`, `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `dotnet/`, and `changelog.txt` from your Among Us folder.

### Troubleshooting

- Mod not loading: delete the `BepInEx` folder and repeat steps 2–3 (this clears generated interop data).
- Windows SmartScreen: click "More info" -> "Run anyway" (normal for unsigned mods).

## Building from source

Requires .NET SDK and the `GameLibs` reference assemblies for the current Among Us build.

```
dotnet build -c Release
```

Or use the Cake build (`build.cake`) with `dotnet run --project build`.

## Controls

Press **H** for a status read-out and **B** for the sabotage map. Press **F1** to hear the full keybind list at any time. The mod speaks all of its outputs through Tolk / NVDA so no extra screen reader setup is needed.

## License

MIT — see the LICENSE file.