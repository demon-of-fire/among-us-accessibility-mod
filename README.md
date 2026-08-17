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
- BepInEx 6 (x64)

## Installation

1. Install [BepInEx 6](https://docs.bepinex.dev/) into your Among Us folder (extract into the game directory, run the game once, then close it).
2. Copy `AmongUsAccessibilityMod.dll` (built from `Release`) into `BepInEx/plugins/`.
3. Launch the game. The mod announces itself and reads out its controls.

## Building from source

Requires .NET SDK and the `GameLibs` reference assemblies for the current Among Us build.

```
dotnet build -c Release
```

Or use the Cake build (`build.cake`) with `dotnet run --project build`.

## Controls

Press **H** for a status read-out and **B** for the sabotage map. The mod speaks all of its outputs through Tolk / NVDA so no extra screen reader setup is needed.

## License

MIT — see the LICENSE file.