# Development diagnostics

Install the Development ZIP by replacing the same DLL. Both builds share player settings and saved zoom. The startup log identifies the build flavor and version.

From v1.0.9, Development creates a unique local folder under **BepInEx/LumaLens-Sessions/** at launch. Use **F8** or your configured **CameraCaptureKey** to bookmark a moment. Camera transitions, projection changes, and obstruction events automatically increase recording detail.

- Open **inspect.html** in a browser and select the session folder. The viewer reads timeline segments on demand and shows the selected telemetry, nearby gameplay frames, and top and side projections of camera and collider geometry. The pink outlines are world bounds. Primitive dimensions and sampled contacts are reported separately.
- For sessions recorded by the original v1.0.9 Development ZIP, [download the corrected inspector](../src/LumaLens/Development/SessionViewer.html) using GitHub’s **Download raw file** button. Open the saved HTML and select the session folder or the extracted share ZIP folder.
- **share.zip** is generated at normal shutdown. If the game exits while the export is still pending, the next recorded Development session retries it. The size-limited ZIP gives indexed incidents and nearby timeline segments priority. Actual gameplay images remain local. To export an individual image for sharing, use **Save this frame**.
- The recorder writes incrementally. If the game stops unexpectedly, select the unfinished folder in the viewer. A missing summary indicates that the session may be incomplete.
- **Development · CaptureCameraHistory** enables sessions at launch. **CaptureVisuals** enables images, and **CaptureVisualWidth** controls their resolution. **CaptureVisualMiB** sets their disk budget at launch. In v1.0.10, zero is the default and allows recording until the free-space safeguard pauses images. Existing configured limits carry over. Capture uses asynchronous GPU readback on supported hardware. On other systems the session records text evidence.
- **Development · ProfileCamera** records time spent in Luma Lens hooks. **General · VerboseDiagnostics** also reports diagnostic events in **BepInEx/LogOutput.log**.
- In v1.1.0-rc1, the `clearance.cinemachine` record includes the focus obstruction, the damped visual distance, physical overlap and recovery, and final endpoint and movement verdicts. `cameraCut` flags an emergency relocation with a verified endpoint and an uncertified path.

Earlier Development builds write F8 incident logs to **BepInEx/LumaLens-Captures/**.
