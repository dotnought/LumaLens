Luma Lens v1.0.6
See Luma Island your way.

UPGRADE AN EXISTING INSTALLATION
Close the game. Replace BepInEx/plugins/LumaLens/LumaLens.dll with the DLL at the
same path inside the v1.0.6 ZIP. Launch the game and load a save.
Your existing BepInEx installation and Luma Lens settings carry over.

INSTALL ON WINDOWS (STEAM)
1. In Steam, right-click Luma Island and choose Manage > Browse local files.
2. Download BepInEx 5.4.23.6 for Windows x64 from
   https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6
   Extract BepInEx_win_x64_5.4.23.6.zip into that folder, beside the game EXE.
   If BepInEx 5 is already installed and working, keep your existing setup.
3. Launch the game once and exit to let BepInEx create its folders.
4. Extract LumaLens-v1.0.6.zip into the same game folder. Merge the BepInEx
   folders. The DLL should be at BepInEx/plugins/LumaLens/LumaLens.dll.
5. Launch the game and load a save. Tap or hold a zoom button to adjust.

CONTROLS
Zoom in: Right stick click (R3), Equals/Plus, or Numpad Plus.
Zoom out: Left stick click (L3), Minus, or Numpad Minus.
Orbit horizontally and vertically: Use the game's existing controls.
On a GameSir G7 Pro, set L5 to L3 and R5 to R3 in GameSir Nexus.

CONFIGURATION
Edit BepInEx/config/io.github.dotnought.lumalens.cfg with the game closed.
If BepInEx ConfigurationManager is installed, press F1 for live settings.
The Camera section lets you toggle interaction continuity and native cameras
for active fishing and building placement. Both native activity cameras are
enabled by default. The transition takes 0.3 seconds in each direction.
The Framing section controls pivot elevation at shallow angles. Switch it off
or set MaximumPivotHeight to zero to restore the v1.0.1 framing.
Zoom starts at the vanilla distance and remembers your last zoom by default.
The vanilla zoom slider still adjusts the underlying distance.
ResetZoom is unbound. Use ResetZoomNow or assign a button in the config.

TROUBLESHOOTING
Check BepInEx/LogOutput.log for Luma Lens and "Local gameplay camera attached".
Stop or remove other camera mods if they conflict. If there is no response, try
both keyboard and controller after entering normal gameplay. Include the startup
messages plus the logged camera mode and context when reporting a problem.
Both builds were checked on Mono against the official BepInEx 5.4.23.6
runtime. v1.0.5 camera continuity and framing were confirmed in gameplay.
v1.0.6 activity camera transitions still need in-game confirmation.

UNINSTALL
Exit the game and delete BepInEx/plugins/LumaLens. To erase preferences too,
delete BepInEx/config/io.github.dotnought.lumalens.cfg and
BepInEx/config/io.github.dotnought.lumalens.zoom.

Full documentation and issue tracker
https://github.com/dotnought/LumaLens

MIT license. See LICENSE.
