# Luma Lens

*See Luma Island your way.*

Move the camera closer for exploration, back out to see more of the farm, and use the native vertical orbit to move between an overhead view and a lower angle. Tap to make a small zoom adjustment or hold to zoom continuously. The selected distance stays in place when you release the button and is remembered by default.

Shallow views raise the camera's tracking pivot toward the character's torso for a more natural close-up. The pivot eases back toward the game's original framing as you tilt overhead.

## Install on Windows

**Updating Luma Lens?** When you're done playing, close Luma Island and replace `BepInEx/plugins/LumaLens/LumaLens.dll` with the DLL at the same path inside the v1.0.6 ZIP. Launch the game and load a save. Your existing BepInEx installation and Luma Lens settings are used automatically.

1. In Steam, right-click **Luma Island** and choose **Manage → Browse local files**.
2. Install **BepInEx 5 for Windows x64 (Unity Mono)**. From the linked release, extract **BepInEx_win_x64_5.4.23.6.zip** next to the game EXE. If you already use a working BepInEx 5 installation, keep it. Launch and exit the game once to generate BepInEx folders. [BepInEx v5.4.23.6](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6)
3. Download **LumaLens-v1.0.6.zip** from a successful workflow run and extract it into the same game folder. Merge the **BepInEx** folders so the DLL ends up at **BepInEx/plugins/LumaLens/LumaLens.dll**. [Build artifacts](https://github.com/dotnought/LumaLens/actions/workflows/build.yml)
4. Launch Luma Island, load a save, and try either zoom button. The camera begins at the distance selected by your existing game settings on first use.

The package contains the plugin DLL, a quick-start guide, and the MIT license. BepInEx and ConfigurationManager are installed separately.

## Controls

| Action | Keyboard | Controller |
| --- | --- | --- |
| Zoom in | Equals/Plus or Numpad Plus | Right stick click (R3) |
| Zoom out | Minus or Numpad Minus | Left stick click (L3) |
| Horizontal and vertical orbit | Existing game controls | Right stick axes |
| Reset zoom | Unbound | Unbound |

Use the **Equals** key by itself for zoom in. On a GameSir G7 Pro, use GameSir Nexus to assign **L5 → L3** and **R5 → R3** on the controller profile you use for Luma Island. These assignments send ordinary gamepad inputs. Xbox-compatible controllers and other devices exposed to Unity as paired gamepads can use the same bindings.

## Configuration

Open **BepInEx/config/io.github.dotnought.lumalens.cfg** in a text editor with the game closed. For live adjustments, install the BepInEx 5 version of ConfigurationManager into the game folder according to its instructions and open its menu with **F1** in-game. Button paths are editable strings in either interface. [BepInEx ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager/releases)

| Setting | Default | Behavior |
| --- | --- | --- |
| **General · Enabled** | On | Toggle the enhancements during play. |
| **General · RememberZoom** | On | Store the selected zoom in the mod's own preference file. Turning it off skips reading and writing the preference. |
| **General · ResetZoomNow** | Off | Set to true to return to the preferred distance. The setting clears itself. |
| **Zoom · Minimum / Maximum** | 0.35× / 1.50× | Relative to the distance the game calculates for the current level, including its zoom slider. Hard limits are 0.10× and 3.00×. |
| **Zoom · Preferred** | 1.00× | Initial distance when no saved preference is used. Reset returns to this value. |
| **Zoom · TapAdjustment / HoldSpeed** | 0.06× / 0.75× per second | Set the tap increment and continuous adjustment speed. |
| **Zoom · HoldDelaySeconds / SmoothingSeconds** | 0.16 s / 0.11 s | Set the time before continuous motion and how quickly the view follows the selected distance. |
| **Camera · ExpandedPitch** | On | Extend the vertical range of the existing orbit controls. The game still applies its sensitivity and inversion settings. |
| **Camera · LowestAngle / HighestAngle** | 5° / 82° | Set manual orbit bounds in degrees below horizontal. Native collision and terrain can still affect the final angle. |
| **Camera · TerrainPitchStrength** | 1.00 | Retain native automatic upward pitch correction. Lower values reduce its effect where the supported camera calculation is available and may expose clipping. Keep the default if terrain is obscuring the view. |
| **Camera · RestoreAfterScriptedCamera** | On | Restore the selected manual angle when the same local player and camera return to gameplay. Manual pitch preferences are limited to the running game. |
| **Camera · PreserveCameraDuringInteractions** | On | Hold the selected view through compatible local menus and activities while honoring camera input restrictions. Turn this off for v1.0.3 context handling. |
| **Camera · NativeCameraDuringFishing** | On | Give the native camera control during active fishing so it can follow the bobber and handle fishing controls. |
| **Camera · NativeCameraDuringPlacement** | On | Give the native camera control during active placement so it can move independently of the player. |
| **Camera · CameraTransitionDuration** | 0.30 s | Real-time blend duration in both directions for native activity cameras and on return from scripted views. Accepts 0–2 seconds. |
| **Framing · AdaptivePivotElevation** | On | Elevate the native tracking pivot at shallow angles. Switch off to restore the v1.0.1 framing. |
| **Framing · MaximumPivotHeight** | 0.90 world units | Upper limit for the lift. The character's collision body can lower this value to match its torso height. Zero restores native framing. |
| **Framing · FullElevationAngle** | 15° | Apply the full lift at this angle below horizontal and at shallower angles. |
| **Framing · NativePivotAngle** | 45° | Use the native pivot at this angle below horizontal and at steeper angles. Set this higher than **FullElevationAngle**. |
| **Input · ZoomDuringFishingAndPlacement** | Off | Allow zoom in compatible activities when the activity’s native camera option is off and its input map is verified safe. |

Framing reads the render camera's forward vector after the native camera update, so the viewing angle includes the game's smoothing and terrain correction. That measurement sets the lift for the next tracking pass. The elevation is independent of zoom distance so the camera can keep the same aim point as you zoom. The configured height supplies the full lift when the character collider is unavailable or gives a negligible or negative torso rise.

**Rebind a button** by setting a comma-separated list in **Input · ZoomIn**, **ZoomOut**, or **ResetZoom**. For example, `<Keyboard>/backspace, <Gamepad>/dpad/up` assigns both controls to the same action. Use Unity Input System paths to individual keyboard or gamepad buttons. Clear the setting to unbind the action. Opposing zoom commands cancel each other.

The game's **Camera Zoom** slider still sets the native starting distance for each area's camera. Luma Lens applies one relative preference to that distance, so changing the slider or entering an interior recalculates the baseline. The mod does not edit the game's settings or save files.

Camera continuity holds the selected view through inventory, dialogue, pause, and blueprint menus. The game takes control when its local control flags report active fishing or placement. Each activity can be switched back to v1.0.5 behavior independently. The activity transition blends the verified renderer toward the live destination while the game continues to calculate tracking and collision. It uses the native pose if the blend path is obstructed or the renderer cannot be verified. On return to stable local gameplay, Luma Lens reapplies the saved zoom, framing, and verified orbit channels. Scripted views continue to use the native camera.

## Compatibility and troubleshooting

Luma Lens targets the Windows Steam Unity Mono build. Zoom, expanded pitch, and v1.0.3 adaptive framing were confirmed in-game on Luma Island 1.2.1.27737 with Unity 2022.3.62f2 and BepInEx 5.4.23.6. The v1.0.5 continuity baseline was confirmed through normal gameplay. The v1.0.6 activity cameras and transitions still need in-game validation.

- **No controls after loading a save.** In **BepInEx/LogOutput.log**, look for the Luma Lens camera assembly, Harmony runtime, Zoom and Pitch status, and **Local gameplay camera attached**. If attachment is delayed, **Waiting for a local gameplay camera** identifies the last check that blocked it. The advanced **AdditionalGameplayContexts** and **AdditionalTrackingModes** fields accept comma-separated names for confirmed ordinary gameplay.
- **A stick click performs another action.** Check the log for native input overlap warnings and rebind the zoom action if needed. The mod does not reassign the game's controls. If you recently switched the active input scheme, use a regular gamepad control to confirm that the game recognizes the controller and then release and press the zoom button again.
- **Menus, cutscenes, and minigames.** Zoom input is suspended in menus, during text entry and when paused or unfocused. The mod can retain the local view during those menus, and genuine scripted views use native framing. After a menu or device change, release any held zoom buttons before pressing again.
- **Camera stays high near walls or slopes.** Native collision, tracking, and terrain remain active. Test on clear ground first. **TerrainPitchStrength** adjusts upward terrain correction only when the startup report lists that integration as available.
- **Running another camera mod.** Test with one camera mod enabled at a time. Luma Lens has no dependency on Camera Control. Its startup log reports which native methods were patched and whether the installed game still exposes the expected camera members.

The mod operates on the local tracking camera. It leaves rendering effects, camera shake, HUD, multiplayer state, and game saves to Luma Island. Low angles can expose more scenery and geometry. Multiplayer, ultrawide display behavior, transitions, and controller reconnects remain part of the in-game verification.

## Development build

Install **LumaLens-v1.0.6-dev.zip** by replacing the same DLL. The startup log reports the build and version. Both builds share the same camera settings and zoom preferences.

- **F8** captures the recent camera history and two seconds after the trigger. Find the resulting log in **BepInEx/LumaLens-Captures/**. Change **Development · CameraCaptureKey** using a Unity Input System keyboard path or disable the rolling history with **CaptureCameraHistory**.
- Enable **Development · ProfileCamera** for five-second summaries of hook calls, average and peak Luma Lens execution time, and slow hooks in **BepInEx/LogOutput.log**. Profiling excludes time spent in the native camera methods.
- Enable **General · VerboseDiagnostics** for live context, ownership, framing, and transition reports in **LogOutput.log**. The capture also includes sampled orbit, camera pose, tracking origin, and interventions.


## Uninstall

Exit the game and remove **BepInEx/plugins/LumaLens**. To also erase the mod's settings and saved distance, delete **BepInEx/config/io.github.dotnought.lumalens.cfg** and **BepInEx/config/io.github.dotnought.lumalens.zoom**. The original camera will be used on the next launch.

## Build, test, and package

Use the .NET 8 SDK pinned in `global.json` and Python 3. Build and tests need internet access to restore the locked development dependencies once.

```sh
dotnet restore LumaLens.sln --locked-mode
dotnet build LumaLens.sln -c Release --no-restore
dotnet test LumaLens.sln -c Release --no-build --no-restore
dotnet build LumaLens.sln -c Development --no-restore
bash scripts/check-runtime.sh
python3 scripts/package.py --configuration Release
python3 scripts/package.py --configuration Development
```

Both installation ZIPs and their SHA-256 checksums appear in `dist/`. GitHub Actions also runs `bash scripts/check-runtime.sh` on Linux with Mono. That check downloads the pinned BepInEx Windows archive, validates each build's version, development feature isolation, and assembly references, resolves its type and member references, and exercises a Harmony patch on a camera fixture. Unity API resolution uses public Unity reference assemblies. A version tag must match the project version. Each successful run uploads the installation ZIP and checksum as separate downloads.

The plugin recognizes the active local camera and its native context before applying narrowly scoped Harmony patches. Zoom scales eligible reads of the native level-adjusted distance. Pitch translates the requested viewing angles into offsets from the level's base camera angle, and native camera controls continue to drive the orbit. Framing adjusts eligible reads of the local character's world position before the game calculates the camera focus and trace geometry. Its Mono fixture exercises the same position-read rewrite through focus smoothing and a shared collision origin. Unity Input System buttons are read directly on the local player's paired controller and eligible keyboard. See [third-party notices](THIRD-PARTY-NOTICES.md) for the development references.

## License and credits

Luma Lens is [MIT licensed](LICENSE). The independently implemented integration uses the documented camera findings for `AzureValley.dll`. Credit to Feel Free Games for Luma Island, the BepInEx and HarmonyX contributors, and devopsdinosaur for the historical Camera Control reference.
