# Playing with Luma Lens

## Requirements

- Steam for Windows with Luma Island's 64-bit Unity Mono runtime.
- [BepInEx 5.4.23.6 for Windows x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6). Keep your existing BepInEx 5 setup if it already works.
- [BepInEx ConfigurationManager for BepInEx 5](https://github.com/BepInEx/BepInEx.ConfigurationManager/releases) is optional and adds an in-game F1 settings menu.

## Installation

1. In the Steam Library, right-click **Luma Island** and select **Manage → Browse local files**.
2. If you need BepInEx, download `BepInEx_win_x64_5.4.23.6.zip` from the link above and extract it beside the game EXE. Start and close the game once to initialize BepInEx.
3. Download the Consumer ZIP (the standard ZIP on older releases) from [GitHub Releases](https://github.com/dotnought/LumaLens/releases), then extract it into the game folder. Merge the BepInEx folders. The DLL should be at `BepInEx/plugins/LumaLens/LumaLens.dll`.
4. Launch the game, load a save, and tap or hold a zoom button. The camera uses the game's distance on first use and remembers your chosen zoom by default.

## Updating

Close the game and replace `BepInEx/plugins/LumaLens/LumaLens.dll` with the DLL at the same path inside the new ZIP. The plugin reads your existing compatible configuration and saved zoom. If you roll back, use the older release's DLL and check its release notes for feature differences.

## Controls

| Action | Keyboard | Controller |
| --- | --- | --- |
| Zoom in | Equals/Plus or Numpad Plus | Right stick click (R3) |
| Zoom out | Minus or Numpad Minus | Left stick click (L3) |
| Orbit | Existing mouse controls | Right stick axes |
| Reset zoom | Unbound | Unbound |

Use the **Equals** key on its own to zoom in. On a GameSir G7 Pro, you can map **L5 → L3** and **R5 → R3** in GameSir Nexus. The mod uses the locally paired controller.

## Configuration

Install ConfigurationManager and press **F1** to adjust the settings in-game. You can also edit `BepInEx/config/io.github.dotnought.lumalens.cfg` with the game closed. Set the zoom range and speed, choose vertical angle limits, and rebind `Input · ZoomIn`, `ZoomOut`, or `ResetZoom` using comma-separated Unity Input System paths such as `<Keyboard>/backspace` and `<Gamepad>/dpad/up`. Clear a binding to unassign it.

The [configuration reference](configuration.md) covers adaptive framing, camera continuity, native activity preferences, and troubleshooting. Some options were added in later versions.

## Uninstall

Close the game and delete its `BepInEx/plugins/LumaLens` folder. To remove saved preferences, also delete `BepInEx/config/io.github.dotnought.lumalens.cfg` and `BepInEx/config/io.github.dotnought.lumalens.zoom`.
