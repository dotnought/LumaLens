# Changelog

Each release uses a version heading and its own changes, compatibility, and known-issues sections. See the [maintainer guide](docs/maintaining.md) for the release format.

## 1.0.7

### What's New

- Correct the expanded camera pitch using the native orbit coordinates. Physical view angles stay on the same side of the overhead pole as the level's native camera, and the selected view is restored on that orbit without a yaw offset.
- Preserve the previous vertical control direction during expanded gameplay. The native camera keeps its own input, sensitivity, and inversion during fishing and placement.
- Recognize the verified native terrain-correction calculation. Terrain and visibility traces remain active, and the existing terrain strength setting can adjust their effect on rendered pitch.
- Sweep and slide around obstructions during activity blends using the native terrain collision mask. Deliberate camera input gives the native orientation priority during a blend.
- Record brief frame-by-frame handoff and native camera diagnostics in the Development build. Large heading changes can trigger an incident capture when rolling history is enabled.

### Compatibility

The inspected AzureValley module matches the incident session for Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. The existing camera configuration and adaptive framing settings carry over.

### Known Issues

The native mathematics were inspected directly. In-game validation of fishing, building placement, vertical controls, and terrain on the new build is pending. Native visibility correction can still make the rendered view steeper than the selected manual pitch. If a handoff cannot find a clear blend path, it returns to the game’s camera pose after a short recovery window. v1.0.5 remains the latest stable release.

## 1.0.6

### What's New

- Let the native camera follow the fishing bobber and move independently during active building placement. Each takeover is configurable. Ordinary menus keep the selected perspective.
- Blend the rendered camera into and out of supported native activities while retaining native tracking and collision. Restore the saved perspective when local gameplay resumes.
- Build separate optimized Release and Development DLLs. Development adds camera inspection, mod-only profiling, and an F8 incident capture.
- Give packaged DLLs build-specific timestamps so BepInEx refreshes its cached version metadata after an update.

### Configuration

From F1, independently toggle `NativeCameraDuringFishing` and `NativeCameraDuringPlacement` under **Camera**. `CameraTransitionDuration` applies to both directions.

### Compatibility

Build and Mono checks used the BepInEx 5.4.23.6 runtime and Unity 2022.3.62 reference assemblies. The gameplay-confirmed baseline was tested on Luma Island 1.2.1.27737 (Unity 2022.3.62f2).

### Known Issues

Gameplay testing found a heading reversal during fishing handoffs. The old expanded pitch could put the camera across the overhead pole, and an obstructed blend was cancelled immediately. Use v1.0.5 for the gameplay-confirmed stable baseline. The experimental coordinate correction is in v1.0.7.

## 1.0.5

### What's New

- Keep the verified local camera perspective through compatible tracking-target swaps and unrelated scene unloads. Return from ordinary interactions without a blend.
- Reserve native handoffs for scripted or incompatible views. Report the handoff cause and native orbit patch decisions.

### Configuration

Use **Framing** to set the adaptive lift and its angle thresholds. **Camera** contains `PreserveCameraDuringInteractions` and `CameraTransitionDuration`.

### Compatibility

Gameplay-confirmed on the Windows Steam Unity Mono build of Luma Island 1.2.1.27737 (Unity 2022.3.62f2) with BepInEx 5.4.23.6. This is the first stable release.

### Known Issues

Fishing and building placement use the selected Luma Lens perspective during compatible interactions. This can interfere with the native bobber and independent placement camera behavior. Use a single camera mod at a time.

## 1.0.4

### What's New

- Keep the selected local orbit, zoom, and pivot during compatible menus and interactions while checking camera input separately.
- Retain the selected perspective through brief tracking gaps. Blend back from native camera handoffs using real time, and preserve native control of cutscenes and incompatible targets.
- Add live continuity settings and verbose diagnostics for eligibility, native camera overrides, and transitions.

### Features

Includes smooth zoom, expanded pitch, adaptive torso-centered framing, and an experimental hold for ordinary interactions. Keyboard and paired controllers are supported.

### Configuration

Use **Framing** for lift and angle thresholds. The **Camera** section adds `PreserveCameraDuringInteractions` and `CameraTransitionDuration`.

### Compatibility

The Windows Steam game test used Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6.

### Known Issues

The interaction continuity change failed in-game testing. Ordinary interactions can still reset the camera, particularly when a target changes or ownership is temporarily unavailable. v1.0.5 is the confirmed fix.

## 1.0.3

### What's New

- Drive adaptive framing with the render camera's forward vector after the native camera update. A level view gets the full lift and an overhead view uses the original pivot.
- Use the configured height when a collider estimate would yield negligible or negative lift. Log the rendered angle, native pitch values, torso estimate, and requested and applied elevation when verbose diagnostics are enabled.

### Features

Includes smooth zoom, expanded pitch, adaptive framing from the actual rendered angle, and keyboard and paired controller support.

### Configuration

Adjust the torso lift under **Framing** with `AdaptivePivotElevation`, `MaximumPivotHeight`, `FullElevationAngle`, and `NativePivotAngle`.

### Compatibility

Zoom, expanded pitch, and the corrected adaptive framing were confirmed in-game on Luma Island 1.2.1.27737 (Unity 2022.3.62f2) with BepInEx 5.4.23.6.

### Known Issues

Opening menus and entering some activities can cause abrupt camera changes. The persistent interaction camera arrived in v1.0.5.

## 1.0.2

### What's New

- Added live Framing settings that raise the local player's native tracking origin at shallow angles. The elevation tapers away as the camera returns to top-down framing.
- Used terrain-corrected camera pitch and the local character's collider when available. The elevated origin feeds the game's existing camera smoothing and trace calculations.

### Features

Includes smooth zoom, expanded pitch, optional adaptive pivot elevation, and keyboard and paired controller support.

### Configuration

The **Framing** section introduces `AdaptivePivotElevation`, `MaximumPivotHeight`, `FullElevationAngle`, and `NativePivotAngle`.

### Compatibility

Tested in-game on Luma Island 1.2.1.27737 (Unity 2022.3.62f2) with BepInEx 5.4.23.6. Zoom and expanded pitch remained functional.

### Known Issues

The native angle reconstruction can raise the pivot in steep views instead of shallow views. Turn off `AdaptivePivotElevation` to use native framing, or use v1.0.3 or later for the corrected geometry. Interaction continuity is not included.

## 1.0.1

### What's New

- Targeted .NET Framework 4.7.2 so Reflection.Emit resolves from Mono's core library, and aligned the HarmonyX reference with BepInEx 5.4.23.6.
- Recognized both native camera modes and the control contexts reported by Luma Island 1.2.1.27737. Cutscenes, loading, minigames, and the UGC viewer keep native framing.
- Added camera eligibility diagnostics and a release check that resolves the plugin's references and runs the official BepInEx Harmony on Mono.

### Features

Includes smooth zoom, expanded vertical orbit, configurable controls, and saved zoom.

### Compatibility

Zoom and expanded pitch were confirmed in-game on Luma Island 1.2.1.27737 (Unity 2022.3.62f2) with BepInEx 5.4.23.6 and ConfigurationManager 19.1.

### Known Issues

At shallow angles the native ground-level pivot can center the character’s feet and expose more foreground terrain. Adaptive framing and persistent interaction views are absent in this version.

## 1.0.0

### What's New

- Added smooth tap and hold zoom for paired gamepads and keyboards, with editable bindings and saved distance.
- Extended the native vertical orbit with adjustable bounds and optional terrain pitch blending where available.
- Added local camera and context checks, binding overlap diagnostics, and support for configuration changes during gameplay.
- Added a locked build, isolated automated tests, and install-ready ZIP packaging with SHA-256 verification.

### Features

This initial build includes tap/hold zoom, expanded vertical orbit, configurable keyboard and controller bindings, and zoom persistence in its source. The runtime failure below prevents camera activation on the tested build.

### Compatibility

The first game test used Luma Island 1.2.1.27737 (Unity 2022.3.62f2), BepInEx 5.4.23.6, and ConfigurationManager 19.1. BepInEx loaded the plugin and exposed its settings.

### Known Issues

On the tested Unity Mono runtime, the camera integration fails while loading `System.Reflection.Emit.ILGeneration`. Zoom and expanded pitch do not activate. The original camera-mode list also omitted this game build’s `Fixed` and `Accelerated` modes. This archive is for reference. v1.0.1 fixed both issues.
