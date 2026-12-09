using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using LumaLens.Core;

namespace LumaLens
{
    internal sealed class PluginSettings : IDisposable
    {
        private readonly ConfigFile _file;
        private readonly ManualLogSource _log;
        internal readonly ConfigEntry<bool> Enabled;
        internal readonly ConfigEntry<bool> RememberZoom;
        internal readonly ConfigEntry<bool> ExpandedPitch;
        internal readonly ConfigEntry<bool> RestorePitch;
        internal readonly ConfigEntry<bool> PreserveInteractions;
        internal readonly ConfigEntry<float> TransitionDuration;
        internal readonly ConfigEntry<bool> NativeFishing;
        internal readonly ConfigEntry<bool> NativePlacement;
        internal readonly ConfigEntry<bool> ActivityZoom;
#if LUMALENS_DEV
        internal readonly ConfigEntry<bool> Verbose;
        internal readonly ConfigEntry<bool> ProfileCamera;
        internal readonly ConfigEntry<bool> CaptureCameraHistory;
        internal readonly ConfigEntry<string> CameraCaptureKey;
        internal readonly ConfigEntry<bool> CaptureVisuals;
        internal readonly ConfigEntry<float> CaptureVisualMiB;
        internal readonly ConfigEntry<float> CaptureVisualWidth;
#endif
        internal readonly ConfigEntry<bool> Reset;
        private readonly ConfigEntry<float> _minimum;
        private readonly ConfigEntry<float> _maximum;
        private readonly ConfigEntry<float> _preferred;
        private readonly ConfigEntry<float> _speed;
        private readonly ConfigEntry<float> _tap;
        private readonly ConfigEntry<float> _delay;
        private readonly ConfigEntry<float> _smoothing;
        private readonly ConfigEntry<float> _lowest;
        private readonly ConfigEntry<float> _highest;
        internal readonly ConfigEntry<bool> DynamicObstructionAvoidance;
        internal readonly ConfigEntry<ObstructionMode> CameraCollisionMode;
        internal readonly ConfigEntry<float> DistanceRecoveryDuration;
        internal readonly ConfigEntry<float> DistanceInwardDuration;
        internal readonly ConfigEntry<float> MinimumOcclusionTime;
        internal readonly ConfigEntry<float> CollisionSmoothingTime;
        private readonly ConfigEntry<bool> _adaptivePivot;
        private readonly ConfigEntry<float> _maximumPivotHeight;
        private readonly ConfigEntry<float> _fullElevationAngle;
        private readonly ConfigEntry<float> _nativePivotAngle;
        private readonly ConfigEntry<string> _zoomIn;
        private readonly ConfigEntry<string> _zoomOut;
        private readonly ConfigEntry<string> _resetPaths;
        private readonly ConfigEntry<string> _gameplayContexts;
        private readonly ConfigEntry<string> _cameraModes;

        internal PluginSettings(ConfigFile file, ManualLogSource log)
        {
            _file = file;
            _log = log;

            Enabled = file.Bind("General", "Enabled", true, "Enable Luma Lens during ordinary local gameplay.");
            RememberZoom = file.Bind("General", "RememberZoom", true, "Remember the selected distance multiplier when leaving the game.");
#if LUMALENS_DEV
            Verbose = file.Bind("General", "VerboseDiagnostics", false, "Log camera state and changes in eligibility.");
            ProfileCamera = file.Bind("Development", "ProfileCamera", true, "Report hook counts and time spent inside Luma Lens every five seconds.");
            CaptureCameraHistory = file.Bind("Development", "CaptureCameraHistory", true, "Continuously record local camera diagnostics for this session. Nothing is uploaded.");
            CameraCaptureKey = file.Bind("Development", "CameraCaptureKey", "<Keyboard>/f8", "Input System keyboard button path for bookmarking this diagnostic session.");
            CaptureVisuals = file.Bind("Development", "CaptureVisuals", true, "Record downscaled gameplay frames locally when asynchronous GPU readback is available.");
            CaptureVisualMiB = Number("Development", "CaptureVisualMiB", 0f, 0f, 4096f, "Per-session visual disk budget in MiB, read at launch. Zero means unlimited, subject to free disk space. Use CaptureVisuals to turn images off.");
            CaptureVisualWidth = Number("Development", "CaptureVisualWidth", 854f, 320f, 1280f, "Maximum recorded frame width in pixels.");
#endif
            Reset = file.Bind("General", "ResetZoomNow", false, "Set to true to return to the preferred distance. This setting clears itself.");

            _minimum = Number("Zoom", "Minimum", 0.35f, 0.1f, 3f, "Closest distance, as a multiplier of the current level's vanilla distance.");
            _maximum = Number("Zoom", "Maximum", 1.5f, 0.1f, 3f, "Farthest distance, as a multiplier of the current level's vanilla distance.");
            _preferred = Number("Zoom", "Preferred", 1f, 0.1f, 3f, "Starting distance without a saved preference. Reset also returns to this multiplier.");
            _speed = Number("Zoom", "HoldSpeed", 0.75f, 0.05f, 4f, "Distance multiplier units per second while a zoom button is held.");
            _tap = Number("Zoom", "TapAdjustment", 0.06f, 0.005f, 0.5f, "Distance multiplier units per button press.");
            _delay = Number("Zoom", "HoldDelaySeconds", 0.16f, 0f, 0.75f, "Time before a press begins continuous adjustment.");
            _smoothing = Number("Zoom", "SmoothingSeconds", 0.11f, 0f, 1f, "Smoothing time constant in seconds. Zero applies instant changes.");

            ExpandedPitch = file.Bind("Camera", "ExpandedPitch", true, "Expand the native right-stick and mouse vertical camera range.");
            _lowest = Number("Camera", "LowestAngle", 5f, 0f, 85f, "Shallowest requested angle in degrees below horizontal.");
            _highest = Number("Camera", "HighestAngle", 82f, 0f, 85f, "Steepest requested angle in degrees below horizontal.");
            DynamicObstructionAvoidance = file.Bind("Camera", "DynamicObstructionAvoidance", true,
                "Bring the gameplay camera closer along the selected angle when solid scenery blocks its path.");
            CameraCollisionMode = file.Bind("Camera", "CameraCollisionMode", ObstructionMode.CinemachineStyle,
                "CinemachineStyle separates visual obstruction from physical contact. Legacy uses the v1.0.11 solver.");
            DistanceInwardDuration = Number("Camera", "DistanceInwardDuration", 0.12f, 0f, 1f,
                "Cinemachine time in seconds to apply 99% of an inward visual obstruction correction. Zero applies it immediately.");
            MinimumOcclusionTime = Number("Camera", "MinimumOcclusionTime", 0f, 0f, 2f,
                "Seconds an obstruction must remain in view before Cinemachine begins visual correction.");
            CollisionSmoothingTime = Number("Camera", "CollisionSmoothingTime", 0f, 0f, 2f,
                "Seconds Cinemachine can hold the nearest corrected distance before recovering.");
            DistanceRecoveryDuration = Number("Camera", "DistanceRecoveryDuration", 0.25f, 0f, 2f,
                "Seconds for outward recovery. Cinemachine removes 99% of the remaining correction in this time. Zero restores distance immediately.");
            RestorePitch = file.Bind("Camera", "RestoreAfterScriptedCamera", true,
                "Restore the selected manual angle when the same local player and camera return from a scripted view.");

            PreserveInteractions = file.Bind("Camera", "PreserveCameraDuringInteractions", true,
                "Keep the selected camera perspective during compatible local menus and interactions.");
            NativeFishing = file.Bind("Camera", "NativeCameraDuringFishing", true,
                "Let the game follow the bobber and handle fishing camera controls during active fishing.");
            NativePlacement = file.Bind("Camera", "NativeCameraDuringPlacement", true,
                "Let the game move the camera independently during active object placement.");
            TransitionDuration = Number("Camera", "CameraTransitionDuration", CameraContinuity.DefaultDuration,
                0f, CameraContinuity.MaximumDuration, "Seconds to blend into and out of native activity cameras and return from scripted views. Zero switches immediately.");

            _adaptivePivot = file.Bind("Framing", "AdaptivePivotElevation", true,
                "Raise the tracking pivot toward the local character's torso at shallow viewing angles.");
            _maximumPivotHeight = Number("Framing", "MaximumPivotHeight", FramingSettings.DefaultHeight, 0f,
                FramingSettings.HeightLimit, "Maximum elevation in world units. The character's collider can lower this cap. Zero restores native framing.");
            _fullElevationAngle = Number("Framing", "FullElevationAngle", FramingSettings.DefaultFullAngle, 0f, 90f,
                "Viewing angle in degrees below horizontal at and below which the full elevation is used.");
            _nativePivotAngle = Number("Framing", "NativePivotAngle", FramingSettings.DefaultNativeAngle, 0f, 90f,
                "Viewing angle in degrees below horizontal at and above which the native pivot is used. Set above FullElevationAngle.");

            _zoomIn = file.Bind("Input", "ZoomIn", "<Keyboard>/equals, <Keyboard>/numpadPlus, <Gamepad>/rightStickPress",
                "Comma-separated Unity Input System button paths for zoom in.");
            _zoomOut = file.Bind("Input", "ZoomOut", "<Keyboard>/minus, <Keyboard>/numpadMinus, <Gamepad>/leftStickPress",
                "Comma-separated Unity Input System button paths for zoom out.");
            _resetPaths = file.Bind("Input", "ResetZoom", "", "Optional comma-separated paths that reset zoom to the preferred distance.");
            ActivityZoom = file.Bind("Input", "ZoomDuringFishingAndPlacement", false,
                "Permit zoom input in recognized fishing and placement contexts when the current action map has no binding overlap.");

            _gameplayContexts = file.Bind("Compatibility", "AdditionalGameplayContexts", "",
                "Comma-separated native context names to recognize as ordinary gameplay. Inspect the startup log before changing.");
            _cameraModes = file.Bind("Compatibility", "AdditionalTrackingModes", "",
                "Comma-separated native camera mode names to recognize as ordinary local tracking. Inspect the startup log before changing.");

            Refresh();
            ResetRequested = Reset.Value;
            if (ResetRequested)
                Reset.Value = false;
            _file.SettingChanged += OnSettingChanged;
            _file.ConfigReloaded += OnReloaded;
        }

        internal ZoomSettings Zoom { get; private set; }
        internal PitchSettings Pitch { get; private set; }
        internal FramingSettings Framing { get; private set; }
        internal string[] ZoomIn { get; private set; } = Array.Empty<string>();
        internal string[] ZoomOut { get; private set; } = Array.Empty<string>();
        internal string[] ResetPaths { get; private set; } = Array.Empty<string>();
        internal HashSet<string> GameplayContexts { get; private set; } = ContextRules.Names("");
        internal HashSet<string> CameraModes { get; private set; } = ContextRules.Names("");
        internal int BindingRevision { get; private set; }
        internal bool ResetRequested { get; set; }

        public void Dispose()
        {
            _file.SettingChanged -= OnSettingChanged;
            _file.ConfigReloaded -= OnReloaded;
        }

        private ConfigEntry<float> Number(string section, string name, float value, float min, float max, string description) =>
            _file.Bind(section, name, value, new ConfigDescription(description, new AcceptableValueRange<float>(min, max)));

        private void Refresh()
        {
            RefreshNumbers();
            RefreshBindings();
            RefreshModes();
        }

        private void RefreshNumbers()
        {
            Zoom = new ZoomSettings(_minimum.Value, _maximum.Value, _preferred.Value, _speed.Value,
                _tap.Value, _delay.Value, _smoothing.Value);
            Pitch = new PitchSettings(_lowest.Value, _highest.Value);
            Framing = new FramingSettings(_adaptivePivot.Value, _maximumPivotHeight.Value,
                _fullElevationAngle.Value, _nativePivotAngle.Value);
        }

        private void RefreshBindings()
        {
            ZoomIn = Bindings(_zoomIn);
            ZoomOut = Bindings(_zoomOut);
            ResetPaths = Bindings(_resetPaths);
            BindingRevision++;
        }

        private void RefreshModes()
        {
            GameplayContexts = ContextRules.Names(_gameplayContexts.Value);
            CameraModes = ContextRules.Names(_cameraModes.Value);
        }

        private string[] Bindings(ConfigEntry<string> entry) => BindingPaths.Parse(entry.Value,
            invalid => _log.LogWarning($"Ignoring invalid {entry.Definition.Key} button path '{invalid}'."));

        private void OnSettingChanged(object sender, SettingChangedEventArgs args)
        {
            var entry = args.ChangedSetting;
            if (entry == Reset && Reset.Value)
            {
                ResetRequested = true;
                Reset.Value = false;
            }
            else if (entry == _zoomIn || entry == _zoomOut || entry == _resetPaths)
                RefreshBindings();
            else if (entry == _gameplayContexts || entry == _cameraModes)
                RefreshModes();
            else
                RefreshNumbers();
        }

        private void OnReloaded(object sender, EventArgs args) => Refresh();
    }
}
