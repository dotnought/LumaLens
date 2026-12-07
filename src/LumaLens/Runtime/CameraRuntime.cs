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
        private readonly CameraContinuity _view = new CameraContinuity();
        private object? _activeCamera;
        private Camera? _activeRenderer;
        private Transform? _activeTarget;
        private Transform? _scopeTarget;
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
        private float _lastOwnedAt = float.NegativeInfinity;
        private string _ownership = "not observed";
        private bool Preserve => _settings.PreserveInteractions.Value;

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
        internal bool ContinuityPitch { get; set; }
        internal bool ContinuityYaw { get; set; }
        internal float ContinuityYawPeriod { get; set; }
        private bool HasCameraPatch => ZoomPatched || PitchPatched || FramingPatched;

        internal bool Enter(object camera, bool advance, string path = "native camera scope")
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
                var owned = status == CameraTargetStatus.Owned;
                var sameCamera = ReferenceEquals(_activeCamera, camera);
                var renderer = Preserve ? _game.RenderingCamera(camera) : null;
                var rendererChanged = Preserve && sameCamera && _activeRenderer != null &&
                    renderer != null && renderer != _activeRenderer;
                var proven = Preserve && sameCamera && _activePlayer != null &&
                    _activeRenderer != null && renderer == _activeRenderer;
                var differentPlayer = owned && _activePlayer != null && _game.Player != _activePlayer;
                var nativeContext = _game.ReadContext(proven && !owned ? _activePlayer : null);
                var nativeMode = _game.ReadMode(camera);
                var previousContext = _observedContext;
                var previousMode = _observedMode;
                _observedContext = nativeContext;
                _observedMode = nativeMode;
                _ownership = status.ToString();
                var context = ContextRules.Classify(nativeContext, _settings.GameplayContexts);
                var tracking = ContextRules.TrackingMode(nativeMode, _settings.CameraModes);
                var eligible = ContextRules.ProjectionAllowed(context, tracking, owned);
                var clock = Time.realtimeSinceStartup;
                var script = context == ContextKind.Scripted || ContextRules.ScriptedMode(nativeMode);
                var menuInput = Preserve && context == ContextKind.Gameplay && MenuHasInput(owned, proven);
                var viewUse = Preserve ? CameraContinuity.Decide(context, script || rendererChanged, tracking, eligible, proven,
                    status != CameraTargetStatus.InactiveController && status != CameraTargetStatus.InactiveRenderer,
                    sameCamera && differentPlayer, menuInput, clock - _lastOwnedAt <= 0.75f) :
                    eligible ? ViewUse.Gameplay : ViewUse.Native;
                var projection = viewUse != ViewUse.Native;
                LogMode(nativeContext, nativeMode, projection, context);
                if (!projection)
                {
                    if (sameCamera)
                    {
                        var reason = script ? "scripted context or mode" : rendererChanged ? "render camera replaced" :
                            differentPlayer ? "different local player" : $"projection ineligible ({status}, tracking={tracking})";
                        if (Preserve && !differentPlayer)
                        {
                            var leaving = _view.Use != ViewUse.Native;
                            _view.Handoff(script || rendererChanged);
                            if (leaving)
                            {
                                _zoom.CancelInput();
                                ReportHandoff(path, reason, previousContext, previousMode, camera, target,
                                    _view.HasSelection, _view.HasSelection, false);
                            }
                        }
                        else
                            Suspend(!Preserve, path, reason, previousContext, previousMode, target, allowPitchReset: !Preserve);
                    }
                    return false;
                }

                if (!sameCamera || differentPlayer || (!Preserve && !ReferenceEquals(_activeTarget, target)))
                {
                    if (_activeCamera != null)
                        Suspend(false, path, "replaced gameplay camera or player", previousContext, previousMode, target,
                            allowPitchReset: !Preserve);
                    _activeCamera = camera;
                    _activeRenderer = renderer;
                    _activeTarget = target;
                    _activePlayer = _game.Player;
                    _zoom.CancelInput();
                }

                if (Preserve && eligible)
                {
                    _lastOwnedAt = clock;
                    if (_activeRenderer == null)
                        _activeRenderer = renderer;
                }
                if (advance)
                    _lastCameraFrame = Time.frameCount;

                var pitch = PitchPatched && _settings.ExpandedPitch.Value;
                if (!pitch && _snapshot)
                {
                    var restored = RestoreNativePitch(false);
                    ReportHandoff(path, "expanded pitch disabled", previousContext, previousMode, camera, target,
                        _view.HasSelection, _view.HasSelection, restored);
                }
                if (!Preserve && pitch && _resumeCamera != null)
                    ResumePitch(camera);

                if (advance && Time.frameCount != _lastInputFrame)
                {
                    _lastInputFrame = Time.frameCount;
                    StepZoom(context, eligible && !menuInput);
                }

                _scope = camera;
                _scopeTarget = target;
                _scopePitch = pitch;
                _scopeZoom = ZoomPatched && !_inputFailed;
                _scopeUpdate = advance;
                if (Preserve && (advance || _view.Use != viewUse))
                {
                    var previousUse = _view.Use;
                    var returning = _view.Returning;
                    _view.Step(viewUse, ReadPerspective(camera), _zoom.Current, clock, _settings.TransitionDuration.Value,
                        _settings.RestorePitch.Value, ContinuityYawPeriod);
                    if (_settings.Verbose.Value && previousUse != viewUse && viewUse == ViewUse.Hold && _view.HasSelection)
                        _log.LogInfo($"Holding local camera perspective ({status}, context '{nativeContext}', mode '{nativeMode}').");
                    if (_settings.Verbose.Value && returning != _view.Returning)
                        _log.LogInfo(_view.Returning ? "Camera continuity blend began." : "Camera continuity blend ended.");
                }
                else if (!Preserve && (_view.HasSelection || _view.Use != ViewUse.Native))
                    _view.Clear();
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
                if (succeeded && _scopeUpdate && Preserve && _scope != null &&
                    _view.Use == ViewUse.Gameplay && _game.StillTracks(_scope) &&
                    ContextRules.Classify(_game.ReadContext(), _settings.GameplayContexts) == ContextKind.Gameplay &&
                    ContextRules.TrackingMode(_game.ReadMode(_scope), _settings.CameraModes) && !MenuHasInput(true, true))
                {
                    if (_view.Reapply && _view.Projected is CameraPerspective restored)
                    {
                        _game.ReapplyOrbit(_scope, restored, _scopePitch && ContinuityPitch, ContinuityYaw, _view.RestoreDistance);
                        _view.Complete(ReadPerspective(_scope));
                        if (_settings.Verbose.Value)
                            _log.LogInfo("Reapplied the saved orbit to the verified local gameplay camera.");
                    }
                    else
                    {
                        _view.Observe(ReadPerspective(_scope));
                        _activeTarget = _scopeTarget;
                    }
                }
            }
            catch (Exception exception)
            {
                FailCamera(exception);
            }
            finally
            {
                _scope = null;
                _scopeTarget = null;
                _scopeZoom = false;
                _scopePitch = false;
                _scopeUpdate = false;
            }
        }

        private CameraPerspective? Projected(object camera) =>
            Preserve && ReferenceEquals(_scope, camera) ? _view.Projected : null;

        internal float Distance(object camera, float original)
        {
            if (!_scopeZoom || !ReferenceEquals(_scope, camera))
                return original;
            var distance = Projected(camera)?.Distance ?? float.NaN;
            return CameraMath.Finite(distance) && distance > 0f ? distance : CameraMath.ScaleDistance(original, _zoom.Current);
        }

        internal float ProjectPitch(object camera, float original)
        {
            if (!_scopePitch || !(Projected(camera) is CameraPerspective view))
                return original;
            var relative = view.Pitch - _game.BaseAngle(camera);
            return CameraMath.Finite(relative) ? relative : original;
        }

        internal float ProjectYaw(object camera, float original)
        {
            var yaw = Projected(camera)?.Yaw ?? float.NaN;
            return CameraMath.Finite(yaw) ? yaw : original;
        }

        private CameraPerspective ReadPerspective(object camera) =>
            _game.ReadPerspective(camera, FramingPatched ? _pivotElevation : 0f, _scopePitch && ContinuityPitch,
                ContinuityYaw, ZoomPatched && !_inputFailed);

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
            if (!ReferenceEquals(_scope, camera) || source != _scopeTarget || !CameraMath.Finite(position.y))
                return position;

            if (Preserve && _view.Use == ViewUse.Hold && _activePlayer != null &&
                _activeTarget != null && source != _activeTarget)
                position = _activeTarget.position;

            if (!CanRaiseTrackingPosition)
                return position;
            var nativeY = position.y;
            position.y = nativeY + Math.Min(SelectedElevation, _settings.Framing.MaximumHeight);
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
            var holding = Preserve && _view.Projected.HasValue && ReferenceEquals(camera, _activeCamera);
            if ((!CanRaiseTrackingPosition && !holding) || !Enter(camera, false, "native camera trace"))
                return false;

            // Standalone traces use more narrowly scoped framing than existing Update/FixedUpdate scopes.
            if (!holding)
            {
                _scopeZoom = false;
                _scopePitch = false;
            }
            return true;
        }

        private bool CanRaiseTrackingPosition =>
            SelectedElevation > 0f && _settings.Framing.Enabled && _settings.Framing.MaximumHeight > 0f;

        private float SelectedElevation => Preserve ? _view.Projected?.Elevation ?? _pivotElevation : _pivotElevation;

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
                Suspend(false, nameof(SetEnabledState), "plugin disabled");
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

        internal void SceneChanged(string path, string scene)
        {
            if (!CameraContinuity.SceneEndsIdentity(GameCamera.Alive(_activeCamera), _activePlayer != null))
            {
                if (_settings.Verbose.Value)
                    _log.LogInfo($"{path} '{scene}' retained the living gameplay camera and player.");
                return;
            }

            Suspend(false, path, $"camera or player departed with scene '{scene}'", allowPitchReset: !Preserve);
            _game.InvalidateTarget();
            _lastInputFrame = -1;
            _targetStatus = CameraTargetStatus.NoUpdate;
            _reportedWaiting = false;
            _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
        }

        internal void Stop() => Suspend(false, nameof(Stop), "plugin stopped");

        private bool MenuHasInput(bool owned, bool proven)
        {
            try
            {
                return (_ui?.UiHasInput() ?? Time.timeScale <= 0f) ||
                    _game.InteractionActive() ||
                    ((owned || proven) && _input?.IsPresentationMap(_game.ReadPairedInput(proven ? _activePlayer : null)) == true);
            }
            catch (Exception)
            {
                return Time.timeScale <= 0f;
            }
        }

        private void StepZoom(ContextKind context, bool canUseInput)
        {
            if (!ZoomPatched || _input == null || _inputFailed)
                return;

            try
            {
                var uiOpen = _ui?.UiHasInput() ?? Time.timeScale <= 0f;
                var allowOptional = _settings.ActivityZoom.Value;
                var eligible = canUseInput && ContextRules.InputAllowed(context, Application.isFocused, uiOpen, allowOptional);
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

        private void Suspend(bool resume, string path, string reason, string? previousContext = null,
            string? previousMode = null, Transform? target = null, bool allowPitchReset = true)
        {
            var camera = _activeCamera;
            var selection = _view.HasSelection || _snapshot;
            if (GameCamera.Alive(_activeCamera))
            {
                _reportedWaiting = false;
                _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
            }

            var restored = allowPitchReset && RestoreNativePitch(resume);
            _snapshot = false;
            if (camera != null)
                ReportHandoff(path, reason, previousContext ?? _observedContext, previousMode ?? _observedMode,
                    camera, target ?? _activeTarget, selection, resume && _resumeCamera != null, restored);
            _view.Clear();
            _activeCamera = null;
            _activeRenderer = null;
            _activeTarget = null;
            _activePlayer = null;
            _pivotElevation = 0f;
            _appliedElevation = 0f;
            _torsoRise = null;
            _measuredTorso = false;
            _lastOwnedAt = float.NegativeInfinity;
            _input?.Forget();
            _zoom.CancelInput();
            if (!resume)
                ClearResume();
        }

        private bool RestoreNativePitch(bool resume)
        {
            if (!_snapshot || !GameCamera.Alive(_activeCamera))
            {
                _snapshot = false;
                return false;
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

            return _game.LeaveExpandedPitch(camera, _lastManual, _lastTraced);
        }

        private void ReportHandoff(string path, string reason, string previousContext, string previousMode,
            object camera, Transform? target, bool selection, bool retained, bool restored)
        {
            if (!_settings.Verbose.Value && !restored)
                return;
            var cameraName = camera is UnityEngine.Object unity && unity != null
                ? $"{unity.name}#{unity.GetInstanceID()}" : "destroyed/unavailable";
            var targetName = target != null ? $"{target.name}#{target.GetInstanceID()}" : _game.LastTargetIdentity;
            _log.LogInfo($"Camera handoff via {path} ({reason}); context '{previousContext}' -> '{_observedContext}', " +
                $"mode '{previousMode}' -> '{_observedMode}', camera={cameraName}, target={targetName}, " +
                $"ownership={_ownership}, selection={selection}, retained={retained}, nativePitchRestored={restored}.");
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
                Suspend(false, nameof(FailCamera), "camera compatibility error");
            }
            catch (Exception restoreError)
            {
                _log.LogWarning($"Could not restore the previous camera pitch: {restoreError.Message}");
            }

            _log.LogError($"Camera enhancements were disabled after a compatibility error: {error}");
        }
    }
}
