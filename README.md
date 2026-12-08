<p align="center">
  <img src="assets/branding/luma-lens-header.webp" alt="Luma Lens. See Luma Island your way. The town bridge and clocktower at sunset." width="100%">
</p>

<p align="center">
  <strong><a href="https://github.com/dotnought/LumaLens/releases/latest">Download the latest stable release</a></strong>
  &nbsp;·&nbsp; <a href="https://github.com/dotnought/LumaLens/releases">All versions</a>
  &nbsp;·&nbsp; <a href="docs/playing.md">Installation guide</a>
</p>

Luma Lens opens up the existing camera controls in **Luma Island**. Bring the camera down to the character’s level on a forest path, then pull back for a view of the harbor. The game’s familiar orbit controls stay in your hands.

## Camera features

- **Smooth zoom.** Tap for a small adjustment or hold for a steady move. Your chosen distance carries across sessions by default.
- **A wider vertical orbit.** Move between low, third-person views and higher angles that take in more of the town and terrain.
- **Adaptive framing.** At shallow angles, the camera raises its focus toward your character’s torso. Higher angles ease back toward the original framing.
- **A steady perspective through ordinary interactions.** Inventory, dialogue, and other compatible menus keep the view you chose.
- **Adjustable keyboard and controller controls.** Rebind zoom, set its range and speed, and adjust the camera angles and framing from F1.

Active fishing and building placement can hand the camera back to the game. The player’s orbit returns after the activity. [Release notes](https://github.com/dotnought/LumaLens/releases)

## Around the island

<table>
  <tr>
    <td width="50%"><a href="assets/screenshots/forest-path.webp"><img src="assets/screenshots/forest-path.webp" alt="The player looks down a sunlit wooded path."></a><br><strong>Through the woods</strong> · A low view along a sunlit trail.</td>
    <td width="50%"><a href="assets/screenshots/harbor-overlook.webp"><img src="assets/screenshots/harbor-overlook.webp" alt="A wide view across docks, stone terraces, and the town."></a><br><strong>Above the harbor</strong> · Rooftops, terraces, and docks in one view.</td>
  </tr>
  <tr>
    <td><a href="assets/screenshots/night-path-portrait.webp"><img src="assets/screenshots/night-path-portrait.webp" alt="The character faces the camera on a forest path at night."></a><br><strong>A trail after dark</strong> · A character-height view on the forest path.</td>
    <td><a href="assets/screenshots/lantern-lit-village.webp"><img src="assets/screenshots/lantern-lit-village.webp" alt="Glowing village lanterns and a winding stone path at night."></a><br><strong>Lantern light</strong> · The village seen from the hillside at night.</td>
  </tr>
  <tr>
    <td><a href="assets/screenshots/town-and-gardens.webp"><img src="assets/screenshots/town-and-gardens.webp" alt="An elevated view of the town gardens and winding lanes."></a><br><strong>Town and gardens</strong> · A high view of the paths and garden walls.</td>
    <td><a href="assets/screenshots/town-square-bench.webp"><img src="assets/screenshots/town-square-bench.webp" alt="The player sits on a bench in the town square."></a><br><strong>A seat in the square</strong> · An afternoon among the stone paths and trees.</td>
  </tr>
  <tr>
    <td><a href="assets/screenshots/fishing-at-the-harbor.webp"><img src="assets/screenshots/fishing-at-the-harbor.webp" alt="The character casts a line from a stone dock into the harbor."></a><br><strong>Fishing at the dock</strong> · A line cast into the harbor.</td>
    <td><a href="assets/screenshots/ocean-pier.webp"><img src="assets/screenshots/ocean-pier.webp" alt="A stone pier overlooks a clear blue ocean."></a><br><strong>Out to sea</strong> · The far end of the pier and an open horizon.</td>
  </tr>
</table>

## Download and install

Choose the **Consumer ZIP** from the latest stable release for ordinary play. Older stable releases use the standard ZIP filename. **Pre-releases** give early access to changes still being validated in-game. Development ZIPs add profiling and incident capture. The full release archive includes older versions for rollback, their original assets, and SHA-256 checksums. [Latest stable release](https://github.com/dotnought/LumaLens/releases/latest) · [Release archive](https://github.com/dotnought/LumaLens/releases)

1. In Steam, right-click **Luma Island** and choose **Manage → Browse local files**.
2. Extract **BepInEx 5.4.23.6 for Windows x64** beside the game EXE if you need BepInEx. Start and close the game once. [BepInEx download](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6)
3. Extract the Luma Lens ZIP into the game folder. The DLL should be at `BepInEx/plugins/LumaLens/LumaLens.dll`. Launch the game and load a save.

Already installed? Close the game and replace the DLL at that path. Your compatible settings and saved zoom carry over. [Full installation and update guide](docs/playing.md)

## Controls and configuration

| Action | Keyboard | Controller |
| --- | --- | --- |
| Zoom in | Equals/Plus or Numpad Plus | Right stick click (R3) |
| Zoom out | Minus or Numpad Minus | Left stick click (L3) |
| Orbit | Existing mouse controls | Right stick axes |

Press **F1** with ConfigurationManager installed, or edit `BepInEx/config/io.github.dotnought.lumalens.cfg` with the game closed. The configuration reference covers rebinding, zoom speed and range, orbit limits, framing, menu continuity, and activity camera settings. [ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager/releases) · [Configuration reference](docs/configuration.md)

## Compatibility

The stable camera was confirmed in-game on **Luma Island 1.2.1.27737** for Windows Steam with **Unity 2022.3.62f2** and **BepInEx 5.4.23.6**. Low angles can expose scenery outside the game’s usual view. Use the release notes for version-specific limitations and the configuration reference if the camera does not attach. [Release notes](https://github.com/dotnought/LumaLens/releases) · [Troubleshooting](docs/configuration.md#compatibility-and-troubleshooting)

## Development

The Development ZIP uses the same DLL path and player settings. From F1, enable verbose logging or profiling. In current Development builds, sessions are recorded into `BepInEx/LumaLens-Sessions/` and **F8** adds a bookmark. Tagging a version builds and verifies both packages and publishes a pre-release. [Diagnostic guide](docs/diagnostics.md) · [Maintainer guide](docs/maintaining.md)

---

[MIT license](LICENSE) · [Changelog](CHANGELOG.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Luma Island is developed by Feel Free Games. The screenshots were captured in-game with Luma Lens.
