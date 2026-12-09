using System;
using System.IO;
using BepInEx;
using LumaLens.Core;
using LumaLens.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LumaLens
{
    [BepInPlugin(Id, Name, LoaderVersion)]
    [BepInDependency("com.bepis.bepinex.configurationmanager", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "io.github.dotnought.lumalens";
        public const string Name = "Luma Lens";
        public const string Version = "1.1.0-rc1";
        public const string LoaderVersion = "1.1.0";
#if LUMALENS_DEV
        internal const string BuildType = "Development";
#else
        internal const string BuildType = "Release";
#endif

        private PluginSettings? _settings;
        private ZoomMotion? _zoom;
        private ZoomPreference? _preference;
        private PreferenceFile? _file;
        private CameraRuntime? _runtime;
        private CameraPatches? _patches;
#if LUMALENS_DEV
        private CameraDiagnostics? _diagnostics;
#endif
        private double _retryAt;
        private float _probeAt;
        private float _probeUntil;
        private bool _integrationAttempted;
        private int _mainThread;

        private void Awake()
        {
            _mainThread = Environment.CurrentManagedThreadId;
            _settings = new PluginSettings(Config, Logger);
#if LUMALENS_DEV
            _diagnostics = new CameraDiagnostics(_settings, Logger, Config);
#endif
            _file = new PreferenceFile(Path.Combine(Paths.ConfigPath, Id + ".zoom"), Logger);
            var saved = _settings.RememberZoom.Value ? _file.Read() : null;
            var initial = _settings.Zoom.SessionStart(_settings.RememberZoom.Value, saved);
            _zoom = new ZoomMotion(initial);
            _preference = new ZoomPreference(saved, initial);
            Logger.LogInfo($"{Name} {Version} ({BuildType}); {Application.productName} {Application.version}; Unity {Application.unityVersion}.");
        }

        private void OnEnable()
        {
            SceneManager.activeSceneChanged += ActiveSceneChanged;
            SceneManager.sceneUnloaded += SceneUnloaded;
            OpenProbeWindow();
#if LUMALENS_DEV
            if (_diagnostics?.HasSession == true)
                StartCoroutine(CaptureDisplayedFrames());
#endif
        }

        private void Update()
        {
            if (_settings == null || _zoom == null || _preference == null)
                return;

            if (!_integrationAttempted && Time.realtimeSinceStartup >= _probeAt)
                TryIntegrate();

            if (_settings.ResetRequested)
            {
                _settings.ResetRequested = false;
                _zoom.Reset(_settings.Zoom);
            }

            GuardRuntime(enabledCheck: true);
#if LUMALENS_DEV
            _diagnostics?.Tick();
#endif
            SavePreference(false);
        }

        private void OnApplicationQuit()
        {
            SavePreference(true);
#if LUMALENS_DEV
            _diagnostics?.Close();
#endif
        }

#if LUMALENS_DEV
        private System.Collections.IEnumerator CaptureDisplayedFrames()
        {
            var end = new WaitForEndOfFrame();
            while (_diagnostics?.HasSession == true)
            {
                yield return end;
                _diagnostics?.CaptureDisplayedFrame();
            }
        }
#endif

        private void OnDisable()
        {
            SceneManager.activeSceneChanged -= ActiveSceneChanged;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            SavePreference(true);
            GuardRuntime(enabledCheck: false);
            _patches?.Dispose();
            _patches = null;
            _runtime = null;
            _integrationAttempted = false;
        }

        private void OnDestroy()
        {
#if LUMALENS_DEV
            _diagnostics?.Close();
#endif
            _settings?.Dispose();
        }

        private void ActiveSceneChanged(Scene previous, Scene next) => NotifyScene(nameof(ActiveSceneChanged), next.name);
        private void SceneUnloaded(Scene scene) => NotifyScene(nameof(SceneUnloaded), scene.name);

        private void NotifyScene(string path, string scene)
        {
            SavePreference(true);
            try
            {
                _runtime?.SceneChanged(path, scene);
            }
            catch (Exception error)
            {
                _runtime?.DisableAfterError(error);
            }
            if (!_integrationAttempted)
                OpenProbeWindow();
        }

        private void GuardRuntime(bool enabledCheck)
        {
            try
            {
                if (enabledCheck)
                {
                    _runtime?.SetEnabledState();
                    _runtime?.ReportWaitingForCamera();
                }
                else
                    _runtime?.Stop();
            }
            catch (Exception error)
            {
                _runtime?.DisableAfterError(error);
            }
        }

        private void OpenProbeWindow()
        {
            _probeAt = Time.realtimeSinceStartup;
            _probeUntil = _probeAt + 20f;
        }

        private void TryIntegrate()
        {
            try
            {
                GameTypes.Load("AzureValley");
                GameTypes.Load("Unity.InputSystem");
                var gameAssembly = GameTypes.Assembly("AzureValley");
                var inputAssembly = GameTypes.Assembly("Unity.InputSystem");
                if ((gameAssembly == null || inputAssembly == null) && Time.realtimeSinceStartup < _probeUntil)
                {
                    _probeAt = Time.realtimeSinceStartup + 1f;
                    return;
                }

                _integrationAttempted = true;
                var cameraType = GameTypes.GameType("TopDownTrackingCamera");
                if (cameraType == null || !typeof(Behaviour).IsAssignableFrom(cameraType))
                {
                    Logger.LogWarning("TopDownTrackingCamera was unavailable or is not a Unity Behaviour. Camera enhancements are inactive.");
                    return;
                }

                Logger.LogInfo($"Camera assembly: {cameraType.Assembly.GetName().FullName}; module {cameraType.Module.ModuleVersionId}.");
                var game = new GameCamera(cameraType, Logger);

                PairedButtons? input = null;
                try
                {
                    if (game.CanReadPlayerInput)
                        input = new PairedButtons(Logger);
                    else
                        Logger.LogWarning("LocalPlayerController.m_input was unavailable. Zoom input is inactive.");
                }
                catch (Exception error)
                {
                    Logger.LogWarning($"Unity Input System integration is inactive: {error.Message}");
                }

                UiGuard? ui = null;
                try
                {
                    ui = new UiGuard();
                }
                catch (Exception error)
                {
                    Logger.LogWarning($"Optional UI focus integration is unavailable: {error.Message}");
                }

                _runtime = new CameraRuntime(game, _settings!, Logger, _zoom!, input, ui, _mainThread
#if LUMALENS_DEV
                    , _diagnostics!
#endif
                    );
                _patches = new CameraPatches(game, _runtime, Logger);
                _patches.Install(input != null);
            }
            catch (Exception error)
            {
                _integrationAttempted = true;
                Logger.LogError($"Camera integration is inactive: {error}");
                _patches?.Dispose();
                _patches = null;
                _runtime = null;
            }
        }

        private void SavePreference(bool flush)
        {
            if (_preference == null || _zoom == null || _settings == null || _file == null)
                return;

            var now = (double)Time.realtimeSinceStartup;
            _preference.Observe(_zoom.Target, now);
            if (_preference.ShouldSave(now, _settings.RememberZoom.Value, _zoom.HasActiveButtons, flush) &&
                (flush || now >= _retryAt))
            {
                if (_file.Write(_zoom.Target))
                    _preference.Saved();
                else
                    _retryAt = now + 10;
            }
        }
    }
}
