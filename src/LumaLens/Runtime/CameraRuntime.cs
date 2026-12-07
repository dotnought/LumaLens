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
        private bool _scopeUpdate;
        private bool _failed;
        private bool _inputFailed;
        private string? _loggedContext;
        private string? _loggedMode;
        private bool _loggedProjection;
        private bool _loggedUnknown;
        private bool _lastEnabled;
        private bool _seenEligible;
        private CameraTargetStatus _targetStatus;
        private string _observedContext = "";
        private string _observedMode = "";
        private float _eligibilityReportAt;
        private bool _reportedWaiting;
        private float _zoomInputReportAt;
        private bool _reportedZoomInput;
        private float _pivotElevation;
        private float? _torsoRise;
        private bool _measuredTorso;
        private bool _reportedFramingApplied;
        private float _appliedElevation;
        private float _nextFramingReport;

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
            _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
            _zoomInputReportAt = Time.realtimeSinceStartup + 3f;
        }

        internal bool ZoomPatched { get; set; }
        internal bool PitchPatched { get; set; }
        internal bool TerrainPatched { get; set; }
        internal bool FramingPatched { get; set; }
        private bool HasCameraPatch => ZoomPatched || PitchPatched || FramingPatched;

        internal bool Enter(object camera, bool advance)
        {
            if (_scope != null || _failed || Environment.CurrentManagedThreadId != _mainThread)
                return false;

            try
            {
                SetEnabledState();
                if (!_lastEnabled || !HasCameraPatch)
                    return false;

                // The first active local renderer owns the camera until it yields tracking or stops updating.
                if (!ReferenceEquals(_activeCamera, camera) && GameCamera.Alive(_activeCamera) &&
                    Time.frameCount - _lastCameraFrame <= 1)
                    return false;

                var status = _game.FindLocalTarget(camera, out var target);
                if (advance)
                    _targetStatus = status;
                if (status != CameraTargetStatus.Owned)
                {
                    if (ReferenceEquals(_activeCamera, camera))
                        Suspend(true);
                    return false;
                }

                var nativeContext = _game.ReadContext();
                var nativeMode = _game.ReadMode(camera);
                _observedContext = nativeContext;
                _observedMode = nativeMode;
                var context = ContextRules.Classify(nativeContext, _settings.GameplayContexts);
                var tracking = ContextRules.TrackingMode(nativeMode, _settings.CameraModes);
                var projection = ContextRules.ProjectionAllowed(context, tracking, ownsTarget: true);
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
                _scopeUpdate = advance;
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

                if (_scopeUpdate && FramingPatched)
                {
                    if (succeeded && _scope != null)
                        StepFraming(_scope, _scopePitch);
                    else
                        _pivotElevation = 0f;
                    _appliedElevation = 0f;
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
                _scopeUpdate = false;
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

        internal Vector3 TrackingPosition(Transform source, Vector3 position, object camera)
        {
            // Leave reads of the camera or any other world transform untouched in the same native method.
            if (!CanRaiseTrackingPosition ||
                !ReferenceEquals(_scope, camera) || source != _activeTarget || !CameraMath.Finite(position.y))
                return position;

            var nativeY = position.y;
            position.y = nativeY + Math.Min(_pivotElevation, _settings.Framing.MaximumHeight);
            _appliedElevation = position.y - nativeY;
            if (!_reportedFramingApplied)
            {
                _reportedFramingApplied = true;
                _log.LogInfo("Adaptive framing reached the local player's native tracking position.");
            }

            return position;
        }

        internal bool EnterFramingTrace(object camera)
        {
            if (!CanRaiseTrackingPosition || !Enter(camera, false))
                return false;

            // Standalone traces use more narrowly scoped framing than existing Update/FixedUpdate scopes.
            _scopeZoom = false;
            _scopePitch = false;
            return true;
        }

        private bool CanRaiseTrackingPosition =>
            _pivotElevation > 0f && _settings.Framing.Enabled && _settings.Framing.MaximumHeight > 0f;

        private void StepFraming(object camera, bool pitch)
        {
            var framing = _settings.Framing;
            var enabled = framing.Enabled && framing.MaximumHeight > 0f;
            var report = _settings.Verbose.Value && Time.realtimeSinceStartup >= _nextFramingReport;
            if (!enabled && !report)
            {
                _pivotElevation = 0f;
                return;
            }

            try
            {
                // Observe the completed native pose after smoothing, collision, and terrain corrections.
                // The following native scope uses one fixed elevation, so changing its pivot cannot feed
                // back into the angle calculation midway through that update.
                var renderer = _game.RenderingCamera(camera);
                var forward = renderer != null ? renderer.transform.forward : default;
                var renderedAngle = FramingSettings.ViewingAngle(forward.x, forward.y, forward.z);
                if (!_measuredTorso && framing.Elevation(renderedAngle, null) > 0f &&
                    _activePlayer != null && _activeTarget != null)
                {
                    _measuredTorso = true;
                    try
                    {
                        _torsoRise = CharacterFraming.MeasureTorsoRise(_activePlayer, _activeTarget);
                    }
                    catch (Exception error)
                    {
                        _log.LogWarning($"Could not estimate the character's torso height: {error.Message}");
                    }
                }

                var requested = framing.Elevation(renderedAngle, _torsoRise);
                _pivotElevation = FramingSettings.SmoothElevation(_pivotElevation, requested, Time.deltaTime);

                if (report)
                    ReportFraming(camera, pitch, renderer != null ? renderer.name : "unavailable",
                        renderedAngle, framing.HeightCap(_torsoRise), requested);
            }
            catch (Exception error)
            {
                FramingPatched = false;
                _pivotElevation = 0f;
                _log.LogWarning($"Adaptive framing was disabled after a camera measurement error: {error.Message}");
            }
        }

        private void ReportFraming(object camera, bool pitch, string rendererName, float renderedAngle, float heightCap, float requested)
        {
            _nextFramingReport = Time.realtimeSinceStartup + 1f;
            var baseAngle = float.NaN;
            var manual = float.NaN;
            var traced = float.NaN;
            if (_game.CanReadNativePitch)
            {
                baseAngle = _game.BaseAngle(camera);
                manual = _game.Pitch(camera);
                traced = _game.Traced(camera);
            }

            var correction = pitch && TerrainPatched ? _settings.Pitch.Correction : 1f;
            var reconstructed = FramingSettings.ReconstructedPitch(baseAngle, manual, traced, correction);
            var angles = FormattableString.Invariant(
                $"baseAngle={baseAngle:F2}, manualPitch={manual:F2}, tracedPitch={traced:F2}, reconstructedAngle={reconstructed:F2}, renderedAngle={renderedAngle:F2}");
            var lift = FormattableString.Invariant(
                $"torsoRise={(_torsoRise ?? float.NaN):F3}, heightCap={heightCap:F3}, requestedElevation={requested:F3}, appliedElevation={_appliedElevation:F3}, nextElevation={_pivotElevation:F3}");
            _log.LogInfo($"Adaptive framing ({rendererName}) {angles} in degrees. {lift} in world units.");
        }

        internal void SetEnabledState()
        {
            var enabled = _settings.Enabled.Value;
            if (_lastEnabled == enabled)
                return;

            _lastEnabled = enabled;
            if (!enabled)
                Suspend(false);
            else
            {
                _reportedWaiting = false;
                _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
                if (_seenEligible)
                    _zoom.ResumeFromVanilla(_settings.Zoom);
            }
        }

        internal void ReportWaitingForCamera()
        {
            if (_reportedWaiting || GameCamera.Alive(_activeCamera) || _failed || !_lastEnabled || !HasCameraPatch ||
                Time.realtimeSinceStartup < _eligibilityReportAt)
                return;

            _reportedWaiting = true;
            var reason = _targetStatus switch
            {
                CameraTargetStatus.NoUpdate => "no native camera Update callback received",
                CameraTargetStatus.InactiveController => "native tracking camera component is inactive",
                CameraTargetStatus.InactiveRenderer => "native renderer is missing or inactive",
                CameraTargetStatus.NoTrackingTarget => "native camera has no tracking target",
                CameraTargetStatus.NoTargetTransform => $"tracking target '{_game.TrackingTargetType}' has no resolved Unity transform",
                CameraTargetStatus.NoLocalOwner => $"tracking target '{_game.TrackingTargetType}' has no active LocalPlayerController in its hierarchy",
                _ when _observedContext.Length == 0 => "local control context is unavailable; waiting for ControlContextManager",
                _ => $"control context '{_observedContext}' or camera mode '{_observedMode}' excludes the current view"
            };
            _log.LogInfo($"Waiting for a local gameplay camera in '{UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}': {reason}.");
        }

        internal void SceneChanged()
        {
            Suspend(false);
            _game.InvalidateTarget();
            _lastInputFrame = -1;
            _targetStatus = CameraTargetStatus.NoUpdate;
            _reportedWaiting = false;
            _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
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

                if (!_input.HasZoomBindings && !_reportedZoomInput && Time.realtimeSinceStartup >= _zoomInputReportAt)
                {
                    _reportedZoomInput = true;
                    _log.LogInfo(_input.HasActivePlayerInput
                        ? "The camera is active, but no zoom binding resolved on the paired gamepad or eligible keyboard."
                        : "The camera is active, but the local player has no active PlayerInput for zoom.");
                }
                else if (_input.HasZoomBindings)
                {
                    _reportedZoomInput = false;
                    _zoomInputReportAt = Time.realtimeSinceStartup + 3f;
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

        private void Suspend(bool resume)
        {
            if (GameCamera.Alive(_activeCamera))
            {
                _reportedWaiting = false;
                _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
            }

            RestoreNativePitch(resume);
            _activeCamera = null;
            _activeTarget = null;
            _activePlayer = null;
            _pivotElevation = 0f;
            _appliedElevation = 0f;
            _torsoRise = null;
            _measuredTorso = false;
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

            if (!project && !_loggedUnknown && ((kind == ContextKind.Unknown && context.Length > 0) ||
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
            _scopeUpdate = false;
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
