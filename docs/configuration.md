# Configuration reference

See the [installation guide](playing.md) for setup, controls, and access to F1 settings. Available settings depend on the installed version.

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
| **Camera · DynamicObstructionAvoidance** | On | From v1.0.8, shorten gameplay distance along the current view near solid geometry. The selected zoom is kept for when the path clears. |
| **Camera · CameraCollisionMode** | CinemachineStyle | Separates visual obstruction from physical camera contact. Select **Legacy** to use v1.0.11 collision and recovery. Available from v1.1.0-rc1. |
| **Camera · DistanceInwardDuration** | 0.12 s | Time to apply approximately 99% of an inward visual correction in CinemachineStyle. Zero applies it immediately. Physical clearance always takes priority. |
| **Camera · DistanceRecoveryDuration** | 0.25 s | Outward recovery. In CinemachineStyle, this is the time to remove approximately 99% of the remaining correction. Legacy uses its original recovery curve. Zero restores distance immediately. |
| **Camera · MinimumOcclusionTime** | 0 s | How long an obstruction must remain in view before the visual stage responds. |
| **Camera · CollisionSmoothingTime** | 0 s | How long each Cinemachine stage can hold its closest correction distance before recovering. |
| **Camera · TerrainPitchStrength** | Legacy | From v1.0.8, this entry is hidden from F1 and has no effect. Native activities use the game’s terrain correction. |
| **Camera · RestoreAfterScriptedCamera** | On | Restore the selected manual angle when the same local player and camera return to gameplay. Manual pitch preferences are limited to the running game. |
| **Camera · PreserveCameraDuringInteractions** | On | Hold the selected view through compatible local menus and activities while honoring camera input restrictions. From v1.0.4 onward. |
| **Camera · NativeCameraDuringFishing** | On | Give the native camera control during active fishing. Available from v1.0.6. |
| **Camera · NativeCameraDuringPlacement** | On | Give the native camera control during active placement. Available from v1.0.6. |
| **Camera · CameraTransitionDuration** | 0.30 s | Real-time blend duration in both directions for native activity cameras and on return from scripted views. Accepts 0–2 seconds. |
| **Framing · AdaptivePivotElevation** | On | Elevate the native tracking pivot at shallow angles. Switch off to restore the v1.0.1 framing. |
| **Framing · MaximumPivotHeight** | 0.90 world units | Upper limit for the lift. The character's collision body can lower this value to match its torso height. Zero restores native framing. |
| **Framing · FullElevationAngle** | 15° | Apply the full lift at this angle below horizontal and at shallower angles. |
| **Framing · NativePivotAngle** | 45° | Use the native pivot at this angle below horizontal and at steeper angles. Set this higher than **FullElevationAngle**. |
| **Input · ZoomDuringFishingAndPlacement** | Off | Allow zoom in compatible activities when the activity’s native camera option is off and its input map is verified safe. |

The experimental predictor and its **PredictiveCollisionAvoidance** toggle were removed in v1.1.0-rc1. The existing inward and recovery settings are retained.

From v1.0.8, framing uses the selected physical gameplay pitch when the native orbit hook is verified. It uses the rendered viewing angle as a fallback. The elevation is independent of zoom distance so the camera can keep the same aim point as you zoom. The configured height supplies the full lift when the character collider is unavailable or gives a negligible or negative torso rise.

**Rebind a button** by setting a comma-separated list in **Input · ZoomIn**, **ZoomOut**, or **ResetZoom**. For example, `<Keyboard>/backspace, <Gamepad>/dpad/up` assigns both controls to the same action. Use Unity Input System paths to individual keyboard or gamepad buttons. Clear the setting to unbind the action. Opposing zoom commands cancel each other.

The game's **Camera Zoom** slider still sets the native starting distance for each area's camera. Luma Lens applies one relative preference to that distance, so changing the slider or entering an interior recalculates the baseline. The mod does not edit the game's settings or save files.

Camera continuity holds the selected view through inventory, dialogue, pause, and blueprint menus. From v1.0.6, the game takes control when its local control flags report active fishing or placement. Both options can be toggled independently. The v1.0.6 activity handoffs are pending gameplay validation. The activity transition blends the verified renderer toward the live destination while the game continues to calculate tracking and collision. It uses the native pose if the blend path is obstructed or the renderer cannot be verified. On return to stable local gameplay, Luma Lens reapplies the saved zoom, framing, and verified orbit channels. Scripted views continue to use the native camera.

## Compatibility and troubleshooting

Luma Lens targets the Windows Steam Unity Mono build. Zoom, expanded pitch, and v1.0.3 adaptive framing were confirmed in-game on Luma Island 1.2.1.27737 with Unity 2022.3.62f2 and BepInEx 5.4.23.6. The v1.0.5 continuity baseline was confirmed through normal gameplay. See the [release notes](https://github.com/dotnought/LumaLens/releases) for version-specific compatibility.

- **No controls after loading a save.** In **BepInEx/LogOutput.log**, look for the Luma Lens camera assembly, Harmony runtime, Zoom and Pitch status, and **Local gameplay camera attached**. If attachment is delayed, **Waiting for a local gameplay camera** identifies the last check that blocked it. The advanced **AdditionalGameplayContexts** and **AdditionalTrackingModes** fields accept comma-separated names for confirmed ordinary gameplay.
- **A stick click performs another action.** Check the log for native input overlap warnings and rebind the zoom action if needed. The mod does not reassign the game's controls. If you recently switched the active input scheme, use a regular gamepad control to confirm that the game recognizes the controller and then release and press the zoom button again.
- **Menus, cutscenes, and minigames.** Zoom input is suspended in menus, during text entry and when paused or unfocused. The mod can retain the local view during those menus, and genuine scripted views use native framing. After a menu or device change, release any held zoom buttons before pressing again.
- **Camera stays high near walls or slopes.** In native activities, the game can raise its camera for terrain. During gameplay, check whether **DynamicObstructionAvoidance** is on and whether the startup log verifies the distance obstruction hook.
- **Running another camera mod.** Test with one camera mod enabled at a time. Luma Lens has no dependency on Camera Control. Its startup log reports which native methods were patched and whether the installed game still exposes the expected camera members.

The mod operates on the local tracking camera. It leaves rendering effects, camera shake, HUD, multiplayer state, and game saves to Luma Island. Low angles can expose more scenery and geometry. Multiplayer, ultrawide display behavior, transitions, and controller reconnects remain part of the in-game verification.
