using System;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class CameraRuntime
    {
        private readonly GameCamera _game;
        private readonly PluginSettings _settings;
        private readonly ManualLogSource _log;
        private readonly PairedButtons? _input;
        private readonly UiGuard? _ui;
        private readonly ZoomMotion _zoom;
        private readonly int _mainThread;
        private object? _activeCamera;
        private Transform? _activeTarget;
        private Component? _activePlayer;
        private int _lastCameraFrame = int.MinValue / 2;
        private int _lastInputFrame = -1;
        private bool _snapshot;
        private float _lastManual;
        private float _lastBaseAngle;
        private float _lastTraced;
        private object? _resumeCamera;
        private Component? _resumePlayer;
        private float _resumeAngle;
        private object? _scope;
        private bool _scopeZoom;
        private bool _scopePitch;
        private bool _failed;
        private bool _inputFailed;
        private string? _loggedContext;
        private string? _loggedMode;
        private bool _loggedProjection;
        private bool _loggedUnknown;
        private bool _lastEnabled;
        private bool _seenEligible;

        internal CameraRuntime(GameCamera game, PluginSettings settings, ManualLogSource log, ZoomMotion zoom,
            PairedButtons? input, UiGuard? ui, int mainThread)
        {
            _game = game;
            _settings = settings;
            _log = log;
            _zoom = zoom;
            _input = input;
            _ui = ui;
            _mainThread = mainThread;
            _lastEnabled = settings.Enabled.Value;
        }

        internal bool ZoomPatched { get; set; }
        internal bool PitchPatched { get; set; }

        internal bool Enter(object camera, bool advance)
        {
            if (_scope != null || _failed || Environment.CurrentManagedThreadId != _mainThread)
                return false;

            try
            {
                SetEnabledState();
                if (!_lastEnabled || (!ZoomPatched && !PitchPatched))
                    return false;

                // The first active local renderer owns the camera until it yields tracking or stops updating.
                if (!ReferenceEquals(_activeCamera, camera) && GameCamera.Alive(_activeCamera) &&
                    Time.frameCount - _lastCameraFrame <= 1)
                    return false;

                var local = _game.TryGetLocalTarget(camera, _settings.Verbose.Value, out var target);
                if (!local)
                {
                    if (ReferenceEquals(_activeCamera, camera))
                        Suspend(true);
                    return false;
                }

                var nativeContext = _game.ReadContext();
                var nativeMode = _game.ReadMode(camera);
                var context = Classify(nativeContext);
                var tracking = ContextRules.TrackingMode(nativeMode, _settings.CameraModes);
                var projection = ContextRules.ProjectionAllowed(context, tracking, local);
                LogMode(nativeContext, nativeMode, projection, context);
                if (!projection)
                {
                    if (ReferenceEquals(_activeCamera, camera))
                        Suspend(true);
                    return false;
                }

                if (!ReferenceEquals(_activeCamera, camera) || !ReferenceEquals(_activeTarget, target))
                {
                    if (_activeCamera != null)
                        Suspend(false);
                    _activeCamera = camera;
                    _activeTarget = target;
                    _activePlayer = _game.Player;
                    _zoom.CancelInput();
                }

                if (advance)
                    _lastCameraFrame = Time.frameCount;

                var pitch = PitchPatched && _settings.ExpandedPitch.Value;
                if (!pitch && _snapshot)
                    RestoreNativePitch(false);
                if (pitch && _resumeCamera != null)
                    ResumePitch(camera);

                if (advance && Time.frameCount != _lastInputFrame)
                {
                    _lastInputFrame = Time.frameCount;
                    StepZoom(context);
                }

                _scope = camera;
                _scopePitch = pitch;
                _scopeZoom = ZoomPatched && !_inputFailed;
                return true;
            }
            catch (Exception exception)
            {
                FailCamera(exception);
                return false;
            }
        }

        internal void Exit(bool entered, bool succeeded)
        {
            if (!entered)
                return;

            try
            {
                if (succeeded && _scopePitch && _scope != null)
                {
                    _lastManual = _game.Pitch(_scope);
                    _lastBaseAngle = _game.BaseAngle(_scope);
                    _lastTraced = _game.Traced(_scope);
                    _snapshot = true;
                }
            }
            catch (Exception exception)
            {
                FailCamera(exception);
            }
            finally
            {
                _scope = null;
                _scopeZoom = false;
                _scopePitch = false;
            }
        }

        internal float Distance(object camera, float original) =>
            _scopeZoom && ReferenceEquals(_scope, camera) ? CameraMath.ScaleDistance(original, _zoom.Current) : original;

        internal float PitchLimit(object camera, float original, bool lower) =>
            _scopePitch && ReferenceEquals(_scope, camera)
                ? _settings.Pitch.Limit(_game.BaseAngle(camera), original, lower)
                : original;

        internal float Terrain(float manual, float traced, object camera) =>
            _scopePitch && ReferenceEquals(_scope, camera) && _settings.Pitch.Correction < 1f &&
                CameraMath.Finite(manual) && CameraMath.Finite(traced)
                ? _settings.Pitch.WithTerrain(manual, traced)
                : Mathf.Max(manual, traced);

        internal void SetEnabledState()
        {
            var enabled = _settings.Enabled.Value;
            if (_lastEnabled == enabled)
                return;

            _lastEnabled = enabled;
            if (!enabled)
                Suspend(false);
            else if (_seenEligible)
                _zoom.ResumeFromVanilla(_settings.Zoom);
        }

        internal void SceneChanged()
        {
            Suspend(false);
            _game.InvalidateTarget();
            _lastInputFrame = -1;
        }

        internal void Stop() => Suspend(false);

        private void StepZoom(ContextKind context)
        {
            if (!ZoomPatched || _input == null || _inputFailed)
                return;

            try
            {
                var uiOpen = _ui?.UiHasInput() ?? Time.timeScale <= 0f;
                var allowOptional = _settings.ActivityZoom.Value;
                var eligible = ContextRules.InputAllowed(context, Application.isFocused, uiOpen, allowOptional);
                if (eligible && _input.Refresh(_game.PairedInput, _settings))
                    _zoom.CancelInput();
                if (!eligible || _input.NativeOverlay || (context == ContextKind.OptionalActivity && !_input.ActivitySafe))
                {
                    _zoom.CancelInput();
                    _zoom.Step(_settings.Zoom, default, Time.unscaledDeltaTime);
                    // A held key on return must be released even if the camera kept updating behind a menu.
                    _zoom.CancelInput();
                    return;
                }

                _zoom.Step(_settings.Zoom, _input.Read(), Time.unscaledDeltaTime);
            }
            catch (Exception exception)
            {
                _inputFailed = true;
                _zoom.CancelInput();
                _input.Forget();
                _log.LogError($"Zoom input was disabled after a compatibility error: {exception}");
            }
        }

        private ContextKind Classify(string name)
        {
            if (name.IndexOf(',') < 0)
                return ContextRules.Single(name, _settings.GameplayContexts);

            var result = ContextKind.Gameplay;
            foreach (var part in name.Split(','))
                result = ContextRules.Combine(result, ContextRules.Single(part.Trim(), _settings.GameplayContexts));
            return result;
        }

        private void Suspend(bool resume)
        {
            RestoreNativePitch(resume);
            _activeCamera = null;
            _activeTarget = null;
            _activePlayer = null;
            _input?.Forget();
            _zoom.CancelInput();
            if (!resume)
                ClearResume();
        }

        private void RestoreNativePitch(bool resume)
        {
            if (!_snapshot || !GameCamera.Alive(_activeCamera))
            {
                _snapshot = false;
                return;
            }

            var camera = _activeCamera!;
            _snapshot = false;
            if (resume && _settings.RestorePitch.Value && _activePlayer != null &&
                CameraMath.Finite(_lastManual) && CameraMath.Finite(_lastBaseAngle))
            {
                _resumeCamera = camera;
                _resumePlayer = _activePlayer;
                _resumeAngle = _lastBaseAngle + _lastManual;
            }

            _game.LeaveExpandedPitch(camera, _lastManual, _lastTraced);
        }

        private void ResumePitch(object camera)
        {
            if (_settings.RestorePitch.Value && ReferenceEquals(camera, _resumeCamera) &&
                ReferenceEquals(_resumePlayer, _game.Player) && CameraMath.Finite(_resumeAngle) &&
                CameraMath.Finite(_game.BaseAngle(camera)))
            {
                var pitch = _settings.Pitch;
                var absolute = (float)CameraMath.Clamp(_resumeAngle, pitch.Low, pitch.High);
                _game.SetPitch(camera, absolute - _game.BaseAngle(camera));
            }

            ClearResume();
        }

        private void ClearResume()
        {
            _resumeCamera = null;
            _resumePlayer = null;
        }

        private void LogMode(string context, string mode, bool project, ContextKind kind)
        {
            if (project && !_seenEligible)
            {
                _seenEligible = true;
                _log.LogInfo($"Local gameplay camera attached (context '{context}', mode '{mode}').");
            }

            if (!project && !_loggedUnknown && (kind == ContextKind.Unknown ||
                (kind == ContextKind.Gameplay && !ContextRules.TrackingMode(mode, _settings.CameraModes))))
            {
                _loggedUnknown = true;
                _log.LogWarning($"Waiting for an eligible camera: context '{context}', mode '{mode}'. " +
                    "If this is ordinary local gameplay, check the documented compatibility settings.");
            }

            if (_settings.Verbose.Value &&
                (_loggedContext != context || _loggedMode != mode || _loggedProjection != project))
            {
                _loggedContext = context;
                _loggedMode = mode;
                _loggedProjection = project;
                _log.LogInfo($"Local camera context '{context}', mode '{mode}', enhancements active: {project}.");
            }
        }

        internal void DisableAfterError(Exception error) => FailCamera(error);

        private void FailCamera(Exception error)
        {
            _failed = true;
            _scope = null;
            _scopeZoom = false;
            _scopePitch = false;
            _zoom.CancelInput();
            _input?.Forget();
            try
            {
                RestoreNativePitch(false);
            }
            catch (Exception restoreError)
            {
                _log.LogWarning($"Could not restore the previous camera pitch: {restoreError.Message}");
            }

            _log.LogError($"Camera enhancements were disabled after a compatibility error: {error}");
        }
    }
}
