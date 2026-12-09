# Changelog

Each release uses a version heading and its own changes, compatibility, and known-issues sections. See the [maintainer guide](docs/maintaining.md) for the release format.

## 1.1.0

### What's New

- Stabilize the gameplay-validated CinemachineStyle collision mode. The Deoccluder dampens visual obstruction and the Decollider resolves physical camera contact. Legacy remains available in F1.
- The Development build reports visual damping, physical correction and unresolved endpoint intersections separately.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Existing settings carry over. Both build flavors include the Cinemachine license.

### Known Issues

CinemachineStyle can leave unresolved intersections, including off-axis geometry where the Decollider's center ray misses. Development diagnostics report the endpoint result without changing the camera position.

## 1.1.0-rc2

### What's New

- Remove the extra movement sweeps and automatic Legacy fallback that caused abrupt inward jumps in RC1. CinemachineStyle now places the camera using its own deocclusion and decollision result.
- Report unresolved endpoint intersections and uncertain endpoint queries in Development diagnostics without overriding the camera position. Legacy remains available in F1.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Existing settings carry over. Both build flavors include the Cinemachine license.

### Known Issues

This candidate is pending gameplay validation. CinemachineStyle can leave unresolved intersections, including off-axis geometry for which the Decollider has no center-ray resolution distance. v1.0.11 remains stable.

## 1.1.0-rc1

### What's New

- Replace the predictive feelers with the Cinemachine 3 Pull Camera Forward deoccluder and endpoint-based decollider. Visual obstruction and physical collision have separate timing and recovery.
- With a clear focus and safe camera path, intermediate geometry beside the line of sight no longer restricts the camera just because it intersects a broad-phase query.
- Add the **CameraCollisionMode** selector. **Legacy** uses the validated v1.0.11 collision solver. The Development build records the visual, physical and fallback decisions separately.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Existing inward and recovery settings carry over. Both build flavors include the Cinemachine license.

### Known Issues

This is a release candidate pending live gameplay validation. Visual damping can briefly leave the focus behind scenery. Contact at the camera requires immediate clearance, and an obstructed or uncertain path can require a cut to a verified endpoint. v1.0.11 remains the stable release.

## 1.0.14

### What's New

- Limit predictive feelers to reachable camera poses along the current orbit command. Validate candidates with the original clearance solver and current lens projection before applying a weighted soft limit.
- Blend predictive retraction and release in world-distance units, independently of native hard recovery. Hard clearance still applies immediately. Disabling prediction restores v1.0.11 collision behavior.
- Development telemetry records candidate eligibility, angles, clearance confirmation, and the soft and hard responses.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. v1.0.11 remains stable. Existing F1 settings carry over.

### Known Issues

Verified with deterministic replay and modeled geometry. Live Unity collision behavior still needs confirmation. Translation-only approaches and suddenly appearing obstructions may still require immediate hard correction.

## 1.0.13

### What's New

- Use six spatial point-ray feelers around the current camera orbit, with the angles, scheduling, and linear blend law of the inspected Lyra revision. The v1.0.11 solver continues to enforce hard clearance.
- Anchor the soft rays inside a verified local-player capsule or character controller. When the body, anchor, or hard interval cannot be verified, use baseline clearance for that frame.
- Development telemetry distinguishes hard clearance, the soft aggregate, the final applied fraction, and each ray's status. The original F1 keys, ranges, and defaults carry over.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Keep v1.0.11 as the validated stable release. Turning off **PredictiveCollisionAvoidance** restores that version's collision behavior.

### Known Issues

The downward feeler can hit real floor geometry at a shallow angle and long zoom, even while stationary. Sudden hard contacts still clamp immediately. The implementation has deterministic and modeled verification, with live Unity behavior still pending.

## 1.0.12

### What's New

- Add motion-based camera feelers and damped inward movement before likely obstructions. The v1.0.11 collision solver still enforces actual contact immediately, and outward recovery uses the existing setting.
- Add **PredictiveCollisionAvoidance** and **DistanceInwardDuration** in F1. Development diagnostics show the predicted limit alongside the hard limit and unmodified response.
- Label new release assets **Consumer** and **Development**, with the recommended Consumer ZIP listed first.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. v1.0.11 is the gameplay-confirmed baseline. Existing URLs, binaries, and settings are preserved.

### Known Issues

Prediction depends on advance warning from camera motion. Sudden obstructions still require immediate correction. The predictive polish awaits live gameplay validation.

## 1.0.11

### What's New

- Replace the gameplay clearance solver's focus-overlap gate. A ray independently bounds subject visibility. The solver finds a clear camera pose along that interval, then sweeps the eye and projection-sized near plane for solid obstructions.
- Keep the existing native activity handoff path and native fadeable-scenery rules. Development records the first clear pose, visibility bound, overlap identities, and inconclusive query status.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Existing camera and diagnostic settings carry over.

### Known Issues

User gameplay confirmed the v1.0.11 dynamic collision and native activity handoffs. Navigation mesh metadata alone does not identify geometry that is safe to ignore. In a fully occupied or ambiguous interval the solver uses the available visibility bound, which can leave clipping in tight geometry. Close obstructions can cause immediate inward retraction.

## 1.0.10

### What's New

- Fix the gameplay clearance path at ground-level pivots. Verify outward departure from initial contacts using collider surfaces, then apply the existing projection-aware sweep. Keep the v1.0.8 native activity handoff path.
- Remove the fixed telemetry quota. Visual recording defaults to unlimited when **CaptureVisualMiB** is zero, subject to the existing free-space safeguards. **CaptureVisuals** still controls whether images are recorded.
- Report overlap colliders and refresh metadata when their geometry changes. Prioritize indexed incidents and surrounding timeline data in share exports, recover unfinished shutdown exports on the next Development launch, and bundle the corrected offline inspector.

### Compatibility

For Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and BepInEx 5.4.23.6. Existing configured visual budgets carry over.

### Known Issues

Ground-level clearance and GPU capture still await gameplay validation. Navigation metadata alone does not establish a collider's visual role. Unverified colliders remain solid. v1.0.5 remains the latest stable release.

## 1.0.9

### What's New

- Replace the gameplay clearance sphere with a thin, oriented near-plane sweep and a separate eye ray. Width, height, depth, and lens shift follow the current projection. Obstacle response still changes only temporary distance and retains the selected zoom.
- Check whether initial overlaps can be escaped along a verified separating direction. Link marked see-through renderers to tightly contained collision proxies. Keep the v1.0.8 native handoff sweep and classification.
- The Development build records sessions automatically with structured telemetry, collider geometry or bounds, and asynchronous gameplay images when supported. F8 adds an optional bookmark. A local timeline viewer and compact text-first share export accompany the recording.

### Compatibility

Built against the inspected AzureValley module from Windows Steam Luma Island 1.2.1.27737 (Unity 2022.3.62f2) and verified against BepInEx 5.4.23.6. v1.0.8 gameplay and fishing handoffs were confirmed in-game. v1.0.9 retains the native handoff pipeline.

### Known Issues

The supplied assemblies do not establish whether the reported named colliders are invisible movement or navigation proxies. Unverified colliders remain solid and the Development recorder collects their geometry and renderer evidence. Combined colliders without a verified renderer association may still trigger retraction. Tight initial overlaps can still require short distances. The new clearance and GPU capture await in-game validation. v1.0.5 remains the latest stable release.

## 1.0.8

### What's New

- Keep the selected pitch during ordinary gameplay and interaction holds on the corrected native orbit. Suspend the game's top-down pitch accumulator and its terrain trace during those scopes.
- Shorten the camera distance along the current view when solid geometry is in the way. Account for the actual near-plane dimensions, including ultrawide aspect ratios, and recover smoothly toward the selected zoom when the path clears.
- Apply distance clearance after native tracking and orientation smoothing and before native frustum culling. Keep the player's selected zoom and torso framing independent of temporary clearance.
- Return terrain, native input, and tracking to the game during fishing, placement, and scripted cameras. Restore the saved gameplay orbit and use the live level distance when resuming an activity.
- Extend Development captures with the obstruction mask, collision classification, hit distance, and desired and effective camera positions and distances.

### Configuration

**Camera** adds `DynamicObstructionAvoidance` (on by default) and `DistanceRecoveryDuration` (0.25 seconds by default). The legacy `TerrainPitchStrength` entry has no effect and is hidden from F1. Disabling distance avoidance keeps gameplay pitch player-controlled.

### Compatibility

The supplied game files match the Windows Steam Luma Island 1.2.1.27737 session (Unity 2022.3.62f2). Both build flavors target BepInEx 5.4.23.6 and retain existing camera and zoom preferences.

### Known Issues

Fishing, building placement, tight-space camera clearance, and control feel are pending live gameplay validation. Clearance uses the game's verified `Default` and `Terrain` wall layers. Actor and player colliders are ignored, and explicitly marked matching see-through meshes can fade through the native renderer. Combined colliders and scenery without a verified fade marker are treated as solid. If the pivot is embedded in complex geometry and a clear path cannot be established, the camera retracts as close as possible. v1.0.5 remains the gameplay-confirmed stable release.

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

Gameplay testing confirmed that native terrain correction can repeatedly force a selected 5° third-person view toward 72° in ordinary play. The traced value can also drift far below the native manual bounds while the trace advances without look input. v1.0.8 addresses these issues experimentally. v1.0.5 remains the gameplay-confirmed stable release.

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
