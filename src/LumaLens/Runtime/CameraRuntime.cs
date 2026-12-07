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
        private readonly CameraContinuity _continuity = new CameraContinuity();
        private object? _continuityCamera;
        private Component? _continuityPlayer;
        private Transform? _continuityTarget;
        private float _lastKnownContextAt = float.NegativeInfinity;
        private float _nextOverrideReport;
        private string? _lastContinuityReason;
        private float _nextContinuityReason;
        private Vector3? _lastFocusOffset;
        private Vector3? _focusBlendFrom;
        private float _focusBlendStarted;
        private float _focusBlendWeight;
        private bool _presentationProbeFailed;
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
        internal bool ContinuityPitch { get; set; }
        internal bool ContinuityYaw { get; set; }
        internal float ContinuityYawPeriod { get; set; }
        private bool PreserveView => _settings.PreserveInteractions.Value;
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
                var preserve = PreserveView;
                if (!preserve && _continuityCamera != null)
                    ResetContinuity();

                var knownCamera = preserve && ReferenceEquals(_continuityCamera, camera) &&
                    _continuityPlayer is Behaviour knownPlayer && knownPlayer != null && knownPlayer.isActiveAndEnabled;
                var owned = status == CameraTargetStatus.Owned;
                if (!owned && !knownCamera)
                {
                    if (ReferenceEquals(_activeCamera, camera))
                        Suspend(true);
                    return false;
                }

                var nativeContext = _game.ReadContext(knownCamera ? _continuityPlayer : null);
                var nativeMode = _game.ReadMode(camera);
                _observedContext = nativeContext;
                _observedMode = nativeMode;
                var context = ContextRules.Classify(nativeContext, _settings.GameplayContexts);
                var tracking = ContextRules.TrackingMode(nativeMode, _settings.CameraModes);
                var eligible = ContextRules.ProjectionAllowed(context, tracking, owned);
                var now = Time.realtimeSinceStartup;
                var sameOwner = knownCamera && owned && ReferenceEquals(_continuityPlayer, _game.Player);
                var briefLoss = now - _lastKnownContextAt <= 0.25f;
                var missingTarget = knownCamera && briefLoss && status == CameraTargetStatus.NoTrackingTarget &&
                    _continuityTarget != null && _continuity.HasSelection;
                if (missingTarget)
                    target = _continuityTarget;
                var namedScript = ContextRules.ScriptedMode(nativeMode);
                var presentation = preserve && owned && context == ContextKind.Gameplay &&
                    HasContinuityPresentation();
                var viewMode = preserve ? CameraContinuity.Classify(context, eligible, namedScript,
                    (sameOwner && ReferenceEquals(_continuityTarget, target)) || missingTarget,
                    briefLoss && (context == ContextKind.Unknown || context == ContextKind.Gameplay), presentation) :
                    eligible ? CameraViewMode.Gameplay : CameraViewMode.Native;
                var projection = viewMode != CameraViewMode.Native;
                LogMode(nativeContext, nativeMode, projection, context);
                if (preserve && _settings.Verbose.Value && (knownCamera || eligible) && now >= _nextContinuityReason)
                {
                    var reason = $"{nativeContext}/{nativeMode}/{status}, overlay={presentation} -> {viewMode}";
                    if (reason != _lastContinuityReason)
                    {
                        _lastContinuityReason = reason;
                        _nextContinuityReason = now + 0.25f;
                        _log.LogInfo($"Camera eligibility changed ({reason}, input eligible={eligible && !presentation}).");
                    }
                }

                if (!projection)
                {
                    if (knownCamera)
                    {
                        var scripted = namedScript || context == ContextKind.Scripted;
                        ReportContinuity(_continuity.Handoff(scripted));
                        if (ReferenceEquals(_activeCamera, camera))
                            Suspend(false, keepSelection: true, restorePitch: scripted);
                    }
                    else if (ReferenceEquals(_activeCamera, camera))
                        Suspend(true);
                    return false;
                }

                if (!ReferenceEquals(_activeCamera, camera) || !ReferenceEquals(_activeTarget, target))
                {
                    if (_activeCamera != null && !sameOwner && !missingTarget)
                        Suspend(false);
                    else if (sameOwner && !ReferenceEquals(_activeTarget, target))
                    {
                        if (_activeTarget != null && _lastFocusOffset.HasValue)
                        {
                            _focusBlendFrom = _lastFocusOffset;
                            _focusBlendStarted = now;
                            _focusBlendWeight = 0f;
                            if (_settings.Verbose.Value)
                                _log.LogInfo("Blending the focus between two targets owned by the same local player.");
                        }
                        _torsoRise = null;
                        _measuredTorso = false;
                    }

                    _activeCamera = camera;
                    _activeTarget = target;
                    _activePlayer = missingTarget ? _continuityPlayer : _game.Player;
                    _zoom.CancelInput();
                }

                if (preserve)
                {
                    if (!sameOwner && !missingTarget)
                        ResetContinuity();
                    _continuityCamera = camera;
                    if (!missingTarget)
                        _continuityPlayer = _game.Player;
                    _continuityTarget = target;
                    ClearResume();
                    if (eligible)
                        _lastKnownContextAt = now;
                    if (_focusBlendFrom.HasValue)
                    {
                        _focusBlendWeight = CameraContinuity.BlendWeight(now - _focusBlendStarted, _settings.TransitionDuration.Value);
                        if (_focusBlendWeight >= 1f)
                        {
                            _focusBlendFrom = null;
                            if (_settings.Verbose.Value)
                                _log.LogInfo("Completed the blend to the local tracking target.");
                        }
                    }
                }

                if (advance)
                    _lastCameraFrame = Time.frameCount;

                var pitch = PitchPatched && _settings.ExpandedPitch.Value;
                if (!pitch && _snapshot)
                    RestoreNativePitch(false);
                if (!preserve && pitch && _resumeCamera != null)
                    ResumePitch(camera);

                if (advance && Time.frameCount != _lastInputFrame)
                {
                    _lastInputFrame = Time.frameCount;
                    StepZoom(context, eligible && !presentation);
                }

                _scope = camera;
                _scopePitch = pitch;
                _scopeZoom = ZoomPatched && !_inputFailed;
                _scopeUpdate = advance;
                if (preserve && (advance || viewMode != _continuity.Mode))
                {
                    var native = ReadPerspective(camera, pitch);
                    ReportContinuity(_continuity.Step(viewMode, native, _zoom.Current, now,
                        _settings.TransitionDuration.Value, _settings.RestorePitch.Value, ContinuityYawPeriod));
                }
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
                if (succeeded && _scopePitch && _scope != null &&
                    (!PreserveView || (!ContextRules.ScriptedMode(_game.ReadMode(_scope)) &&
                        ContextRules.Classify(_game.ReadContext(), _settings.GameplayContexts) != ContextKind.Scripted)))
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
                if (succeeded && _scopeUpdate && PreserveView && _scope != null)
                {
                    ReportNativeOverride(_scope, _scopePitch);
                    if (_continuity.Mode == CameraViewMode.Gameplay && IsStillGameplay(_scope))
                    {
                        if (_continuity.ReapplyOrbit is CameraPerspective restored)
                        {
                            _game.ReapplyOrbit(_scope, restored, _settings.Pitch, _scopePitch, ContinuityYaw);
                            _continuity.CompleteRestore(ReadPerspective(_scope, _scopePitch));
                            if (_settings.Verbose.Value)
                                _log.LogInfo("Reapplied the saved native orbit to the local camera.");
                        }
                        else
                            _continuity.Capture(ReadPerspective(_scope, _scopePitch));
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
                _scopeZoom = false;
                _scopePitch = false;
                _scopeUpdate = false;
            }
        }

        internal float Distance(object camera, float original)
        {
            if (ReferenceEquals(_scope, camera) && ZoomPatched && !_inputFailed &&
                PreserveView && _continuity.Projection is CameraPerspective view &&
                CameraMath.Finite(view.Distance) && view.Distance > 0f)
                return view.Distance;

            return _scopeZoom && ReferenceEquals(_scope, camera) ? CameraMath.ScaleDistance(original, _zoom.Current) : original;
        }

        internal float ProjectManualPitch(object camera, float native)
        {
            if (!_settings.ExpandedPitch.Value || !(ScopedView(camera) is CameraPerspective view))
                return native;
            var offset = view.Pitch - _game.BaseAngle(camera);
            return CameraMath.Finite(offset) ? offset : native;
        }

        internal float ProjectYaw(object camera, float native) =>
            ScopedView(camera) is CameraPerspective view && CameraMath.Finite(view.Yaw) ? view.Yaw : native;

        private CameraPerspective? ScopedView(object camera) =>
            PreserveView && ReferenceEquals(_scope, camera) ? _continuity.Projection : null;

        private bool IsStillGameplay(object camera) =>
            _game.StillTracks(camera) &&
            ContextRules.Classify(_game.ReadContext(), _settings.GameplayContexts) == ContextKind.Gameplay &&
            ContextRules.TrackingMode(_game.ReadMode(camera), _settings.CameraModes) &&
            !HasContinuityPresentation();

        private bool HasContinuityPresentation()
        {
            if (Time.timeScale <= 0f)
                return true;
            if (_presentationProbeFailed)
                return false;

            try
            {
                return _ui?.UiHasInput() == true || _input?.IsPresentationMap(_game.PairedInput) == true;
            }
            catch (Exception error)
            {
                _presentationProbeFailed = true;
                _log.LogWarning($"Could not inspect optional menu input state for camera continuity: {error.Message}");
                return false;
            }
        }

        internal void ObserveNativeLook(object camera, float horizontal, float vertical)
        {
            if (!PreserveView || !ReferenceEquals(_scope, camera) ||
                !(Math.Abs(horizontal) > 0.001f || Math.Abs(vertical) > 0.001f) ||
                !_continuity.IsRestoring || !Application.isFocused ||
                !IsStillGameplay(camera))
                return;

            if (_continuity.InterruptRestore() is CameraPerspective displayed)
                _game.ReapplyOrbit(camera, displayed, _settings.Pitch, _settings.ExpandedPitch.Value, ContinuityYaw);
        }

        internal bool EnterContinuityTrace(object camera) =>
            PreserveView && _continuity.Projection.HasValue && Enter(camera, false);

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
            if (!ReferenceEquals(_scope, camera) || source != _activeTarget || !CameraMath.Finite(position.y))
                return position;

            if (PreserveView && _activePlayer != null)
            {
                var origin = _activePlayer.transform.position;
                var offset = position - origin;
                if (_focusBlendFrom is Vector3 from)
                {
                    offset = Vector3.Lerp(from, offset, _focusBlendWeight);
                    position = origin + offset;
                }
                _lastFocusOffset = offset;
            }

            if (!CanRaiseTrackingPosition)
                return position;

            var nativeY = position.y;
            position.y = nativeY + Math.Min(ProjectedElevation, _settings.Framing.MaximumHeight);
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
            ProjectedElevation > 0f && _settings.Framing.Enabled && _settings.Framing.MaximumHeight > 0f;

        private float ProjectedElevation =>
            PreserveView && _continuity.Projection is CameraPerspective view ? view.Elevation : _pivotElevation;

        private CameraPerspective ReadPerspective(object camera, bool pitch) =>
            _game.ReadPerspective(camera, FramingPatched ? _pivotElevation : 0f,
                pitch && ContinuityPitch, ContinuityYaw, ZoomPatched && !_inputFailed);

        private void ReportContinuity(CameraViewEvent events)
        {
            if (!_settings.Verbose.Value || events == CameraViewEvent.None)
                return;
            if ((events & CameraViewEvent.Held) != 0)
                _log.LogInfo("Held the selected camera perspective for a local interaction.");
            if ((events & CameraViewEvent.Handoff) != 0)
                _log.LogInfo("Returned projection to the native camera while retaining the saved perspective.");
            if ((events & CameraViewEvent.BlendStarted) != 0)
                _log.LogInfo("Started a camera continuity blend.");
            if ((events & CameraViewEvent.BlendEnded) != 0)
                _log.LogInfo("Completed the camera continuity blend.");
        }

        private void ReportNativeOverride(object camera, bool pitch)
        {
            if (!_settings.Verbose.Value || _continuity.Mode != CameraViewMode.Interaction ||
                !(_continuity.Projection is CameraPerspective view) || Time.realtimeSinceStartup < _nextOverrideReport)
                return;
            var native = ReadPerspective(camera, pitch).WithZoom(_zoom.Current);
            if (!Different(native.Pitch, view.Pitch) && !Different(native.Yaw, view.Yaw) &&
                !Different(native.Distance, view.Distance))
                return;

            _nextOverrideReport = Time.realtimeSinceStartup + 1f;
            _log.LogInfo(FormattableString.Invariant(
                $"Native interaction changed camera inputs (native/held pitch {native.Pitch:F2}/{view.Pitch:F2}, yaw {native.Yaw:F2}/{view.Yaw:F2}, distance {native.Distance:F2}/{view.Distance:F2})."));
        }

        private static bool Different(float a, float b) =>
            CameraMath.Finite(a) && CameraMath.Finite(b) && Math.Abs(a - b) > 0.01f;

        private void ResetContinuity()
        {
            _continuity.Reset();
            _continuityCamera = null;
            _continuityPlayer = null;
            _continuityTarget = null;
            _lastKnownContextAt = float.NegativeInfinity;
            _lastContinuityReason = null;
            _nextContinuityReason = 0f;
            _lastFocusOffset = null;
            _focusBlendFrom = null;
        }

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

        private void StepZoom(ContextKind context, bool cameraInputEligible)
        {
            if (!ZoomPatched || _input == null || _inputFailed)
                return;

            try
            {
                var uiOpen = _ui?.UiHasInput() ?? Time.timeScale <= 0f;
                var allowOptional = _settings.ActivityZoom.Value;
                var eligible = cameraInputEligible && ContextRules.InputAllowed(context, Application.isFocused, uiOpen, allowOptional);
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

        private void Suspend(bool resume, bool keepSelection = false, bool restorePitch = true)
        {
            if (GameCamera.Alive(_activeCamera))
            {
                _reportedWaiting = false;
                _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
            }

            if (restorePitch)
                RestoreNativePitch(resume);
            else
                _snapshot = false;
            if (!keepSelection)
                ResetContinuity();
            _lastFocusOffset = null;
            _focusBlendFrom = null;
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

            var pitchRestored = _game.LeaveExpandedPitch(camera, _lastManual, _lastTraced);
            if (pitchRestored && _settings.Verbose.Value)
                _log.LogInfo("Restored the pitch to the native range for the camera handoff.");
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

            if (!PreserveView && _settings.Verbose.Value &&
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
