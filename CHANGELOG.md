# Changelog

## 1.0.6

- Let the native camera follow the fishing bobber and move independently during active building placement. Each takeover is configurable. Ordinary menus keep the selected perspective.
- Blend the rendered camera into and out of supported native activities while retaining native tracking and collision. Restore the saved perspective when local gameplay resumes.
- Build separate optimized Release and Development DLLs. Development adds camera inspection, mod-only profiling, and an F8 incident capture.
- Give packaged DLLs build-specific timestamps so BepInEx refreshes its cached version metadata after an update.

## 1.0.5

- Keep the verified local camera perspective through compatible tracking-target swaps and unrelated scene unloads. Return from ordinary interactions without a blend.
- Reserve native handoffs for scripted or incompatible views. Report the handoff cause and native orbit patch decisions.

## 1.0.4

- Keep the selected local orbit, zoom, and pivot during compatible menus and interactions while checking camera input separately.
- Retain the selected perspective through brief tracking gaps. Blend back from native camera handoffs using real time, and preserve native control of cutscenes and incompatible targets.
- Add live continuity settings and verbose diagnostics for eligibility, native camera overrides, and transitions.

## 1.0.3

- Drive adaptive framing with the render camera's forward vector after the native camera update. A level view gets the full lift and an overhead view uses the original pivot.
- Use the configured height when a collider estimate would yield negligible or negative lift. Log the rendered angle, native pitch values, torso estimate, and requested and applied elevation when verbose diagnostics are enabled.

## 1.0.2

- Added live Framing settings that raise the local player's native tracking origin at shallow angles. The elevation tapers away as the camera returns to top-down framing.
- Used terrain-corrected camera pitch and the local character's collider when available. The elevated origin feeds the game's existing camera smoothing and trace calculations.

## 1.0.1

- Targeted .NET Framework 4.7.2 so Reflection.Emit resolves from Mono's core library, and aligned the HarmonyX reference with BepInEx 5.4.23.6.
- Recognized both native camera modes and the control contexts reported by Luma Island 1.2.1.27737. Cutscenes, loading, minigames, and the UGC viewer keep native framing.
- Added camera eligibility diagnostics and a release check that resolves the plugin's references and runs the official BepInEx Harmony on Mono.

## 1.0.0

- Added smooth tap and hold zoom for paired gamepads and keyboards, with editable bindings and saved distance.
- Extended the native vertical orbit with adjustable bounds and optional terrain pitch blending where available.
- Added local camera and context checks, binding overlap diagnostics, and support for configuration changes during gameplay.
- Added a locked build, isolated automated tests, and install-ready ZIP packaging with SHA-256 verification.
