# Development diagnostics

Install the Development ZIP by replacing the same DLL. Both builds share player settings and saved zoom. The startup log identifies the build flavor and version.

- **F8** captures the recent camera history and two seconds after the trigger. Find the resulting log in **BepInEx/LumaLens-Captures/**. Change **Development · CameraCaptureKey** using a Unity Input System keyboard path or disable the rolling history with **CaptureCameraHistory**.
- Enable **Development · ProfileCamera** for five-second summaries of hook calls, average and peak Luma Lens execution time, and slow hooks in **BepInEx/LogOutput.log**. Profiling excludes time spent in the native camera methods.
- Enable **General · VerboseDiagnostics** for live context, ownership, framing, and transition reports in **LogOutput.log**. The capture also includes sampled orbit, camera pose, tracking origin, and interventions.

From v1.0.7, the log samples individual frames briefly around camera handoffs. When rolling history is enabled, an abrupt heading change during an activity can also trigger an automatic capture in the same directory.
