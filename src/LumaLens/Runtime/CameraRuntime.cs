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
        private readonly ActivityCameraTransition _transition;
        private readonly CameraClearance _clearance;
        private Camera? _clearanceRenderer;
        private bool _clearanceFailed;
        private bool _reportedClearanceUnavailable;
        private float _selectedPitch = float.NaN;
        private bool _predictiveGameplay;
        private NativeActivity _nativeActivity;
        private float _activityReadyAt = float.PositiveInfinity;
        private bool _restoreActivityOrbit;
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
#if LUMALENS_DEV
        private readonly CameraDiagnostics _diagnostics;
        private (object camera, Camera? renderer, Transform? target, Component? player, CameraTargetStatus owner,
            string context, string mode, bool? fishing, bool? placing, ViewUse use, string reason, bool tracking) _diagnosticState;
        private Vector3? _lastTrackingOrigin;
        private Vector3? _previousNativeForward;
        private int _previousNativeFrame = -1;
        private bool _reportControl;
        private float _appliedElevation;
        private float _nextFramingReport;
        private ClearanceReport? _clearanceReport;
        private Vector3 _clearancePivot;
        private Vector3 _desiredPosition;
        private Vector3 _effectivePosition;
        private bool _blocked;
        private float _nextClearanceEvent;
        private float _lastLoggedClearance = float.NaN;
        private Collider? _lastLoggedBlocker;
        private string? _lastLoggedClearanceReason;
#endif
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
        private float _lastOwnedAt = float.NegativeInfinity;
        private bool ActivityEnabled => _settings.NativeFishing.Value || _settings.NativePlacement.Value;
        private bool Preserve => _settings.PreserveInteractions.Value;

        internal CameraRuntime(GameCamera game, PluginSettings settings, ManualLogSource log, ZoomMotion zoom,
            PairedButtons? input, UiGuard? ui, int mainThread
#if LUMALENS_DEV
            , CameraDiagnostics diagnostics
#endif
            )
        {
            _game = game;
            _settings = settings;
            _log = log;
            _zoom = zoom;
            _input = input;
            _ui = ui;
            _mainThread = mainThread;
            _clearance = new CameraClearance();
#if LUMALENS_DEV
            _diagnostics = diagnostics;
            _diagnostics.AttachInput(input);
#endif
            _transition = new ActivityCameraTransition(log, _clearance
#if LUMALENS_DEV
                , _diagnostics
#endif
                );
            _lastEnabled = settings.Enabled.Value;
            _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
            _zoomInputReportAt = Time.realtimeSinceStartup + 3f;
        }

        internal bool ZoomPatched { get; set; }
        internal bool PitchPatched { get; set; }
        internal bool TerrainPatched { get; set; }
        internal bool ObstructionPatched { get; set; }
        internal bool FramingPatched { get; set; }
        internal bool ContinuityPitch { get; set; }
        internal bool ContinuityYaw { get; set; }
        internal float ContinuityYawPeriod { get; set; }
        private bool HasCameraPatch => ZoomPatched || TerrainPatched || FramingPatched;

        internal bool Enter(object camera, bool advance, string path = "native camera scope")
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(advance ? CameraHook.Update :
                path == "TopDownTrackingCamera.FixedUpdate" ? CameraHook.FixedUpdate :
                path == "TopDownTrackingCamera.DoControl" ? CameraHook.Control : CameraHook.Trace);
#endif
            if (_scope != null || _failed || Environment.CurrentManagedThreadId != _mainThread)
                return false;

            try
            {
                _transition.Restore();
                SetEnabledState();
                if (!_lastEnabled || !HasCameraPatch)
                    return false;

                if (advance)
                {
                    _selectedPitch = float.NaN;
#if LUMALENS_DEV
                    _clearanceReport = null;
#endif
                }

                // The first active local renderer owns the camera until it yields tracking or stops updating.
                if (!ReferenceEquals(_activeCamera, camera) && GameCamera.Alive(_activeCamera) &&
                    Time.frameCount - _lastCameraFrame <= 1)
                    return false;

                var status = _game.FindLocalTarget(camera, out var target);
                if (advance)
                    _targetStatus = status;
                var owned = status == CameraTargetStatus.Owned;
                var sameCamera = ReferenceEquals(_activeCamera, camera);
                var inspectRenderer = Preserve || ActivityEnabled || ObstructionPatched || _nativeActivity != NativeActivity.None;
                var renderer = inspectRenderer ? _game.RenderingCamera(camera) : null;
                var rendererChanged = inspectRenderer && sameCamera && _activeRenderer != null &&
                    renderer != null && renderer != _activeRenderer;
                var proven = sameCamera && _activePlayer != null &&
                    _activeRenderer != null && renderer == _activeRenderer;
                var differentPlayer = owned && _activePlayer != null && _game.Player != _activePlayer;
                var nativeContext = _game.ReadContext(sameCamera && !owned ? _activePlayer : null);
                var nativeMode = _game.ReadMode(camera);
                var previousContext = _observedContext;
                var previousMode = _observedMode;
                _observedContext = nativeContext;
                _observedMode = nativeMode;
                var context = ContextRules.Classify(nativeContext, _settings.GameplayContexts);
                var tracking = ContextRules.TrackingMode(nativeMode, _settings.CameraModes);
                var eligible = ContextRules.ProjectionAllowed(context, tracking, owned);
                var clock = Time.realtimeSinceStartup;
                var script = context == ContextKind.Scripted || ContextRules.ScriptedMode(nativeMode);
                var flags = ActivityEnabled || _nativeActivity != NativeActivity.None
                    ? _game.ReadActivity() : default;
                var nativeFishing = _settings.NativeFishing.Value;
                var nativePlacement = _settings.NativePlacement.Value;
                var activity = ContextRules.Activity(nativeContext, flags.fishing, flags.placing, nativeFishing, nativePlacement);
                var activityOwner = sameCamera && !differentPlayer && _activePlayer != null;
                if (activityOwner)
                    _transition.TrackSubjects(_activePlayer!.transform, target, _game.CollisionMask(camera));
                if (sameCamera && (script || rendererChanged))
                    _transition.Cancel(script ? "scripted camera" : "renderer replaced");
                var returnFromActivity = false;
                if (!script && (activityOwner || owned) && activity != NativeActivity.None)
                {
                    if (activityOwner)
                        EnterNativeActivity(activity, renderer, clock, advance);
#if LUMALENS_DEV
                    if (advance && _diagnostics.Active)
                        InspectState(camera, renderer, target, status, flags, ViewUse.Native, $"activity {activity}", tracking);
#endif
                    return false;
                }
                if (activityOwner && _nativeActivity != NativeActivity.None)
                {
                    var optedOut = _nativeActivity == NativeActivity.Fishing ? !nativeFishing : !nativePlacement;
                    var resumeHold = optedOut && !script && Preserve && proven &&
                        status != CameraTargetStatus.InactiveController && status != CameraTargetStatus.InactiveRenderer;
                    var ready = !script && eligible && context == ContextKind.Gameplay && !MenuHasInput(owned, proven);
                    if (!ready)
                        _activityReadyAt = float.PositiveInfinity;
                    else if (advance && float.IsPositiveInfinity(_activityReadyAt))
                        _activityReadyAt = clock + 0.1f;
                    if (!advance || (!resumeHold && (!ready || clock < _activityReadyAt)))
                    {
                        if (advance && renderer != null && renderer == _activeRenderer)
                            _lastCameraFrame = Time.frameCount;
#if LUMALENS_DEV
                        if (advance)
                            InspectState(camera, renderer, target, status, flags, ViewUse.Native,
                                script ? "scripted camera during activity" : "waiting for stable local gameplay after activity", tracking);
#endif
                        return false;
                    }

                    _nativeActivity = NativeActivity.None;
                    _activityReadyAt = float.PositiveInfinity;
                    if (rendererChanged || (_activeRenderer == null && renderer != null))
                    {
                        _activeRenderer = renderer;
                        rendererChanged = false;
                    }
                    returnFromActivity = true;
                }
                var menuInput = Preserve && context == ContextKind.Gameplay && MenuHasInput(owned, proven);
                var viewUse = Preserve ? CameraContinuity.Decide(context, script || rendererChanged, tracking, eligible, proven,
                    status != CameraTargetStatus.InactiveController && status != CameraTargetStatus.InactiveRenderer,
                    sameCamera && differentPlayer, menuInput, clock - _lastOwnedAt <= 0.75f) :
                    eligible ? ViewUse.Gameplay : ViewUse.Native;
                var projection = viewUse != ViewUse.Native;
#if LUMALENS_DEV
                if (advance)
                {
                    var reason = script ? "scripted camera" : rendererChanged ? "renderer replaced" :
                        differentPlayer ? "different local player" : returnFromActivity ? "verified activity return" :
                        viewUse == ViewUse.Gameplay ? "local gameplay" :
                        viewUse == ViewUse.Hold ? (menuInput ? "menu or interaction owns input" : "ordinary context continuity") :
                        "ownership or eligibility unavailable";
                    InspectState(camera, renderer, target, status, flags, viewUse, reason, tracking);
                }
#endif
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
                                _clearance.Reset();
                                var restored = script && !rendererChanged && RestoreNativePitch(false);
                                ReportHandoff(path, reason, previousContext, previousMode, camera, target,
                                    _view.HasSelection, _view.HasSelection, restored);
                            }
                        }
                        else
                            Suspend(!Preserve, path, reason, previousContext, previousMode, target, allowPitchReset: !Preserve);
                    }
                    return false;
                }

                if (!sameCamera || differentPlayer || (!Preserve && !returnFromActivity && !ReferenceEquals(_activeTarget, target)))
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
                if (!Preserve && owned && renderer != null)
                    _activeRenderer = renderer;
                if (advance)
                    _lastCameraFrame = Time.frameCount;

                var watchRenderer = ActivityEnabled || returnFromActivity || _transition.Blending;
#if LUMALENS_DEV
                watchRenderer |= _diagnostics.HasSession;
#endif
                _transition.Watch(watchRenderer ? _activeRenderer : null);
                if (_activePlayer != null)
                    _transition.TrackSubjects(_activePlayer.transform, target, _game.CollisionMask(camera));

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
                    if (!returnFromActivity)
                        StepZoom(context, eligible && !menuInput);
                }

                _scope = camera;
                _scopeTarget = target;
                _scopePitch = pitch;
                _predictiveGameplay = viewUse == ViewUse.Gameplay && !returnFromActivity && !menuInput;
                _scopeZoom = ZoomPatched && !_inputFailed;
                _scopeUpdate = advance;
                if (returnFromActivity)
                {
#if LUMALENS_DEV
                    _diagnostics.Focus(clock);
                    RecordBoundary(camera, "activity return before projection");
#endif
                    _view.ResumeActivity(_zoom.Current, viewUse, _game.NativeDistance(camera));
                    _restoreActivityOrbit = _view.Reapply;
                    if (_view.Projected is CameraPerspective saved)
                        _pivotElevation = saved.Elevation;
                    _transition.Start(clock, _settings.TransitionDuration.Value, returning: true);
#if LUMALENS_DEV
                    if (_diagnostics.Active)
                        _diagnostics.Event($"Resuming local camera from activity; selection={Describe(_view.Saved)}.");
#endif
                }
                else if (Preserve && (advance || _view.Use != viewUse))
                {
#if LUMALENS_DEV
                    var returning = _view.Returning;
#endif
                    _view.Step(viewUse, ReadPerspective(camera), _zoom.Current, clock, _settings.TransitionDuration.Value,
                        _settings.RestorePitch.Value, ContinuityYawPeriod);
#if LUMALENS_DEV
                    if (_diagnostics.Active && returning != _view.Returning)
                        _diagnostics.Event(_view.Returning ? "Scripted camera return blend began." : "Scripted camera return blend ended.");
#endif
                }
                else if (!Preserve && ActivityEnabled && eligible && context == ContextKind.Gameplay)
                    _view.ObserveGameplay(ReadPerspective(camera));
                else if (!Preserve && !ActivityEnabled && (_view.HasSelection || _view.Use != ViewUse.Native))
                    _view.Clear();
                return true;
            }
            catch (Exception exception)
            {
                FailCamera(exception);
                return false;
            }
        }

        private void EnterNativeActivity(NativeActivity activity, Camera? renderer, float now, bool advance)
        {
            _activityReadyAt = float.PositiveInfinity;
            if (advance && renderer != null && renderer == _activeRenderer)
                _lastCameraFrame = Time.frameCount;

            if (_nativeActivity == NativeActivity.None)
            {
                _view.Handoff(false);
                _clearance.Reset();
                _restoreActivityOrbit = false;
                _zoom.CancelInput();
                ClearResume();
#if LUMALENS_DEV
                _diagnostics.Focus(now);
#endif
                var restored = RestoreNativePitch(false);
                if (renderer != null && renderer == _activeRenderer)
                    _transition.Start(now, _settings.TransitionDuration.Value, returning: false);
                else
                    _transition.Cancel("activity uses a different renderer");
#if LUMALENS_DEV
                if (_diagnostics.Active)
                    _diagnostics.Event($"Native takeover ({activity}); saved={Describe(_view.Saved)}; native pitch restored={restored}.");
#else
                if (restored)
                    _log.LogInfo($"Restored native pitch limits for {activity}.");
#endif
            }
            _nativeActivity = activity;
        }

        internal void Exit(bool entered, bool succeeded)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Finalize);
#endif
            if (!entered)
                return;

            try
            {
                if (_scopeUpdate && FramingPatched)
                {
                    if (succeeded && _scope != null)
                        StepFraming(_scope, _scopePitch);
                    else
                        _pivotElevation = 0f;
#if LUMALENS_DEV
                    _appliedElevation = 0f;
#endif
                }
                if (succeeded && _scopeUpdate && (Preserve || ActivityEnabled || _restoreActivityOrbit) && _scope != null &&
                    _view.Use == ViewUse.Gameplay && _game.StillTracks(_scope) &&
                    ContextRules.Classify(_game.ReadContext(), _settings.GameplayContexts) == ContextKind.Gameplay &&
                    ContextRules.TrackingMode(_game.ReadMode(_scope), _settings.CameraModes) && !MenuHasInput(true, true))
                {
                    if (_view.Reapply && _view.Projected is CameraPerspective restored)
                    {
#if LUMALENS_DEV
                        RecordBoundary(_scope, "before saved orbit write");
#endif
                        _game.ReapplyOrbit(_scope, restored, TerrainPatched && ContinuityPitch, ContinuityYaw, _view.RestoreDistance, _settings.Pitch, _scopePitch);
#if LUMALENS_DEV
                        RecordBoundary(_scope, "after saved orbit write");
#endif
                        _view.Complete(ReadPerspective(_scope));
                        _restoreActivityOrbit = false;
#if LUMALENS_DEV
                        if (_diagnostics.Active)
                            _diagnostics.Event("Reapplied the saved orbit to the verified local gameplay camera.");
#endif
                    }
                    else
                    {
                        _view.Observe(ReadPerspective(_scope));
                        _activeTarget = _scopeTarget;
                    }
                }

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
                _scopeTarget = null;
                _scopeZoom = false;
                _scopePitch = false;
                _scopeUpdate = false;
            }
        }

        private CameraPerspective? Projected(object camera) =>
            (Preserve || _restoreActivityOrbit) && ReferenceEquals(_scope, camera) ? _view.Projected : null;

        internal float Distance(object camera, float original)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Distance);
#endif
            if (!_scopeZoom || !ReferenceEquals(_scope, camera))
                return original;
            var distance = Projected(camera)?.Distance ?? float.NaN;
            return CameraMath.Finite(distance) && distance > 0f ? distance : CameraMath.ScaleDistance(original, _zoom.Current);
        }

        internal float ProjectPitch(object camera, float original)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Pitch);
#endif
            if (!OwnsGameplayOrbit(camera) || !(Projected(camera) is CameraPerspective view))
                return original;
            var pitch = _settings.Pitch;
            if (!CameraMath.Finite(view.Pitch))
                return original;
            var angle = _scopePitch ? (float)CameraMath.Clamp(view.Pitch, pitch.Low, pitch.High) : view.Pitch;
            var relative = CameraMath.RelativeAngle(angle, _game.BaseAngle(camera), original);
            return _scopePitch ? relative : _game.NativePitchLimit(camera, relative);
        }

        internal float ProjectYaw(object camera, float original)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Yaw);
#endif
            var yaw = Projected(camera)?.Yaw ?? float.NaN;
            return CameraMath.Finite(yaw) ? yaw : original;
        }

        private CameraPerspective ReadPerspective(object camera) =>
            _game.ReadPerspective(camera, FramingPatched ? _pivotElevation : 0f, TerrainPatched && ContinuityPitch,
                ContinuityYaw, ZoomPatched && !_inputFailed);

        internal float PitchLimit(object camera, float original, bool lower)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.PitchLimit);
#endif
            return _scopePitch && ReferenceEquals(_scope, camera)
                ? _settings.Pitch.Limit(_game.BaseAngle(camera), original, lower)
                : original;
        }

        internal bool OwnsGameplayOrbit(object camera) => TerrainPatched && ReferenceEquals(_scope, camera);

        internal float EffectiveTerrainPitch(float native, object camera)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Terrain);
#endif
            if (!OwnsGameplayOrbit(camera))
                return native;

            var baseAngle = _game.BaseAngle(camera);
            var manual = ProjectPitch(camera, _game.Pitch(camera));
            var effective = CameraMath.GameplayPitch(native, baseAngle, manual, true);
            if (CameraMath.Finite(manual) && CameraMath.Finite(baseAngle))
                _selectedPitch = CameraMath.ViewingAngle(baseAngle, effective);
            return effective;
        }

        internal void ResolveObstruction(object camera, Transform transform, Vector3 pivot)
        {
            if (!ObstructionPatched || !_scopeUpdate || !OwnsGameplayOrbit(camera))
                return;
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Clearance);
#endif
            try
            {
                if (_clearanceFailed || !_settings.DynamicObstructionAvoidance.Value)
                {
                    _clearance.Reset();
                    return;
                }

                // The native LookAt has already used this focus and the smoothed
                // orbit. Move only along that exact ray before native culling.
                var renderer = _activeRenderer;
                if (renderer == null)
                    return;
                if (renderer.transform != transform || _clearance.Mask == 0)
                {
                    _clearance.Reset();
                    if (!_reportedClearanceUnavailable)
                        _log.LogWarning("Gameplay camera clearance needs the tracking camera's renderer and the native Terrain layer. Skipping this camera.");
                    _reportedClearanceUnavailable = true;
                    return;
                }
                _reportedClearanceUnavailable = false;

                if (_clearanceRenderer != renderer)
                {
                    _clearance.ForgetLevel();
                    _clearanceRenderer = renderer;
                }

                var position = transform.position;
                var offset = position - pivot;
                var desired = offset.magnitude;
                if (!CameraMath.Finite(desired) || desired < 0.001f)
                {
                    _clearance.ResetPrediction(PredictionState.ScopeReset);
                    return;
                }

                var direction = offset / desired;
                var distance = _clearance.Resolve(renderer, pivot, direction, desired,
                    _activePlayer != null ? _activePlayer.transform : null, _scopeTarget,
                    Time.unscaledDeltaTime, _settings.DistanceRecoveryDuration.Value,
                    _settings.PredictiveCollisionAvoidance.Value, _settings.DistanceInwardDuration.Value,
                    _settings.PredictionRevision, PredictionCommand(camera, pivot, direction, desired)
#if LUMALENS_DEV
                    , out var report
#endif
                    );
                if (distance < desired)
                    transform.position = pivot + direction * distance;
#if LUMALENS_DEV
                if (_diagnostics.Active)
                {
                    _clearanceReport = report;
                    _clearancePivot = pivot;
                    _desiredPosition = position;
                    _effectivePosition = transform.position;
                    if (report.Blocked != _blocked || (report.Blocked &&
                        (report.Collider != _lastLoggedBlocker || report.Reason != _lastLoggedClearanceReason ||
                            Math.Abs(report.Safe - _lastLoggedClearance) > 0.8f)) ||
                        (report.Ambiguous && report.Reason != _lastLoggedClearanceReason))
                    {
                        var now = Time.realtimeSinceStartup;
                        if (now >= _nextClearanceEvent)
                        {
                            _blocked = report.Blocked;
                            _lastLoggedBlocker = report.Collider;
                            _lastLoggedClearanceReason = report.Reason;
                            _nextClearanceEvent = now + 0.6f;
                            _lastLoggedClearance = report.Safe;
                            _diagnostics.Focus(now, 1.5f);
                            var state = report.Ambiguous ? "uncertain" : _blocked ? "limited" : "released";
                            _diagnostics.Event($"Camera clearance {state}: {DescribeClearance()}");
                        }
                    }
                }
#endif
            }
            catch (Exception error)
            {
                _clearanceFailed = true;
                _log.LogWarning($"Camera distance avoidance failed and was disabled for this session: {error.Message}");
            }
        }

        private OrbitCommand PredictionCommand(object camera, Vector3 pivot, Vector3 backward, float desired)
        {
            if (!_settings.PredictiveCollisionAvoidance.Value || !_predictiveGameplay || _scopeTarget == null ||
                _transition.Blending || Projected(camera).HasValue || !CameraMath.Finite(_selectedPitch))
                return default;
            try
            {
                if (!_game.TryReadPrediction(camera, pivot, out var nativeDirection, out var selectedYaw))
                    return default;
                var angle = _game.BaseAngle(camera);
                var min = _game.NativePitchLimit(camera, float.MinValue);
                var max = _game.NativePitchLimit(camera, float.MaxValue);
                if (!_scopePitch && (min == float.MinValue || max == float.MaxValue))
                    return default;
                // Derive the exact registered manual limits for this scope and
                // convert through the same branch restriction as native reads.
                var a = CameraMath.ViewingAngle(angle, CameraMath.GuardOrbitPitch(angle, PitchLimit(camera, min, true)));
                var b = CameraMath.ViewingAngle(angle, CameraMath.GuardOrbitPitch(angle, PitchLimit(camera, max, false)));
                if (_selectedPitch < Math.Min(a, b) - 0.05f || _selectedPitch > Math.Max(a, b) + 0.05f)
                    return default;
                var framing = FramingPatched ? _settings.Framing : default;
                var elevation = framing.Enabled ? Math.Min(_pivotElevation, framing.MaximumHeight) : 0f;
                return new OrbitCommand(new OrbitVector(pivot.x, pivot.y, pivot.z),
                    new OrbitVector(backward.x, backward.y, backward.z),
                    new OrbitVector(nativeDirection.x, nativeDirection.y, nativeDirection.z),
                    desired, angle, Math.Min(a, b), Math.Max(a, b), _selectedPitch, selectedYaw,
                    _scopeTarget.position.y, elevation, framing, _torsoRise, Time.deltaTime, Time.smoothDeltaTime);
            }
            catch (Exception)
            {
                return default;
            }
        }

        internal bool UsesExpandedControl(object camera) =>
            _scopePitch && ReferenceEquals(_scope, camera) && CameraMath.UsesNegativeOrbit(_game.BaseAngle(camera));

        internal void OnNativeControl(object camera, float first, float second)
        {
            if (ReferenceEquals(camera, _activeCamera) && (Math.Abs(first) > 0.01f || Math.Abs(second) > 0.01f))
                _transition.AlignWithNativeInput();
        }

        internal Vector3 TrackingPosition(Transform source, Vector3 position, object camera)
        {
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Origin);
#endif
            // Leave reads of the camera or any other world transform untouched in the same native method.
            if (!ReferenceEquals(_scope, camera) || source != _scopeTarget || !CameraMath.Finite(position.y))
                return position;

            if (Preserve && _view.Use == ViewUse.Hold && _activePlayer != null &&
                _activeTarget != null && source != _activeTarget)
                position = _activeTarget.position;

#if LUMALENS_DEV
            if (_diagnostics.Active)
                _lastTrackingOrigin = position;
#endif
            if (!CanRaiseTrackingPosition)
                return position;
            var nativeY = position.y;
            position.y = nativeY + Math.Min(SelectedElevation, _settings.Framing.MaximumHeight);
#if LUMALENS_DEV
            _appliedElevation = position.y - nativeY;
#endif
            if (!_reportedFramingApplied)
            {
                _reportedFramingApplied = true;
                _log.LogInfo("Adaptive framing reached the local player's native tracking position.");
            }

            return position;
        }

        internal bool EnterFramingTrace(object camera)
        {
            var holding = (Preserve || _restoreActivityOrbit) && _view.Projected.HasValue && ReferenceEquals(camera, _activeCamera);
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

        private float SelectedElevation => Preserve || _restoreActivityOrbit ? _view.Projected?.Elevation ?? _pivotElevation : _pivotElevation;

        private void StepFraming(object camera, bool pitch)
        {
            var framing = _settings.Framing;
            var enabled = framing.Enabled && framing.MaximumHeight > 0f;
            if (!enabled)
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
                var framingAngle = CameraMath.Finite(_selectedPitch) ? _selectedPitch : renderedAngle;
                if (!_measuredTorso && framing.Elevation(framingAngle, null) > 0f &&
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

                var requested = framing.Elevation(framingAngle, _torsoRise);
                _pivotElevation = FramingSettings.SmoothElevation(_pivotElevation, requested, Time.deltaTime);

#if LUMALENS_DEV
                if (_settings.Verbose.Value && Time.realtimeSinceStartup >= _nextFramingReport)
                    ReportFraming(camera, pitch, renderer != null ? renderer.name : "unavailable",
                        renderedAngle, framing.HeightCap(_torsoRise), requested);
#endif
            }
            catch (Exception error)
            {
                FramingPatched = false;
                _pivotElevation = 0f;
                _log.LogWarning($"Adaptive framing was disabled after a camera measurement error: {error.Message}");
            }
        }

#if LUMALENS_DEV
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

            var combined = baseAngle + Math.Max(manual, traced);
            var angles = FormattableString.Invariant(
                $"baseAngle={baseAngle:F2}, manualPitch={manual:F2}, tracedPitch={traced:F2}, combinedNativePitch={combined:F2}, selectedDownwardAngle={_selectedPitch:F2}, renderedAngle={renderedAngle:F2}");
            var lift = FormattableString.Invariant(
                $"torsoRise={(_torsoRise ?? float.NaN):F3}, heightCap={heightCap:F3}, requestedElevation={requested:F3}, appliedElevation={_appliedElevation:F3}, nextElevation={_pivotElevation:F3}");
            _log.LogInfo($"Adaptive framing ({rendererName}) {angles} in degrees. {lift} in world units.");
        }

#endif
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
            _clearance.ForgetLevel();
            if (!CameraContinuity.SceneEndsIdentity(GameCamera.Alive(_activeCamera), _activePlayer != null))
            {
#if LUMALENS_DEV
                if (_diagnostics.Active)
                    _diagnostics.Event($"{path} '{scene}' retained the living gameplay camera and player.");
#endif
                return;
            }

            Suspend(false, path, $"camera or player departed with scene '{scene}'", allowPitchReset: !Preserve);
            _game.InvalidateTarget();
            _lastInputFrame = -1;
            _targetStatus = CameraTargetStatus.NoUpdate;
            _reportedWaiting = false;
            _eligibilityReportAt = Time.realtimeSinceStartup + 10f;
        }

        internal void Stop()
        {
            Suspend(false, nameof(Stop), "plugin stopped");
        }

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
            _clearance.ForgetLevel();
            _clearanceRenderer = null;
            _transition.Watch(null);
            _nativeActivity = NativeActivity.None;
            _activityReadyAt = float.PositiveInfinity;
            _restoreActivityOrbit = false;
            _activeCamera = null;
            _activeRenderer = null;
            _activeTarget = null;
            _activePlayer = null;
            _pivotElevation = 0f;
#if LUMALENS_DEV
            _appliedElevation = 0f;
            _lastTrackingOrigin = null;
#endif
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
                _resumeAngle = CameraMath.ViewingAngle(_lastBaseAngle, _lastManual);
            }

#if LUMALENS_DEV
            RecordBoundary(camera, "before native pitch restoration");
#endif
            var restored = _game.LeaveExpandedPitch(camera, _lastManual, _lastTraced);
#if LUMALENS_DEV
            RecordBoundary(camera, "after native pitch restoration");
#endif
            return restored;
        }

        private void ReportHandoff(string path, string reason, string previousContext, string previousMode,
            object camera, Transform? target, bool selection, bool retained, bool restored)
        {
#if LUMALENS_DEV
            if (_diagnostics.Active)
                _diagnostics.Event($"Camera handoff via {path} ({reason}); context '{previousContext}' -> '{_observedContext}', " +
                    $"mode '{previousMode}' -> '{_observedMode}', camera={Identity(camera)}, target={Identity(target)}, " +
                    $"selection={selection}, retained={retained}, nativePitchRestored={restored}.");
            else
#endif
            if (restored)
                _log.LogInfo($"Restored native pitch ({reason}).");
        }

        private void ResumePitch(object camera)
        {
            if (_settings.RestorePitch.Value && ReferenceEquals(camera, _resumeCamera) &&
                ReferenceEquals(_resumePlayer, _game.Player) && CameraMath.Finite(_resumeAngle) &&
                CameraMath.Finite(_game.BaseAngle(camera)))
            {
                var pitch = _settings.Pitch;
                var absolute = (float)CameraMath.Clamp(_resumeAngle, pitch.Low, pitch.High);
                _game.SetPitch(camera, CameraMath.RelativeAngle(absolute, _game.BaseAngle(camera), _game.Pitch(camera)));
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

        }

#if LUMALENS_DEV

        private void InspectState(object camera, Camera? renderer, Transform? target, CameraTargetStatus owner,
            (bool? fishing, bool? placing) flags, ViewUse use, string reason, bool tracking)
        {
            if (!_diagnostics.Active)
                return;
            if (!ActivityEnabled && _nativeActivity == NativeActivity.None)
            {
                try { flags = _game.ReadActivity(); }
                catch (Exception) { flags = default; }
            }
            var state = (camera, renderer, target, _game.Player, owner, _observedContext, _observedMode,
                flags.fishing, flags.placing, use, reason, tracking);
            if (_diagnosticState == state)
                return;
            if (use == ViewUse.Native && _nativeActivity != NativeActivity.None &&
                (target != _diagnosticState.target || _observedMode != _diagnosticState.mode))
                _diagnostics.Focus(Time.realtimeSinceStartup);
            _diagnosticState = state;
            _diagnostics.Event($"{use} ({reason}); context={_observedContext}, mode={_observedMode}, " +
                $"fishing={Flag(flags.fishing)}, placing={Flag(flags.placing)}, trackingMode={tracking}, " +
                $"controller={Identity(camera)}, renderer={Identity(renderer)}, target={Identity(target)}, " +
                $"owner={owner}/{Identity(_game.Player)}, activePlayOwner={Identity(_activePlayer)}.");
        }

        internal void InspectNativeUpdate(object camera)
        {
            if (!_diagnostics.Active || !ReferenceEquals(camera, _diagnosticState.camera))
                return;
            var clock = Time.realtimeSinceStartup;
            WatchHeading(clock);
            if (!_diagnostics.SampleDue(clock))
                return;
            using var profile = _diagnostics.Measure(CameraHook.Sample);
            try
            {
                var native = _game.ReadPerspective(camera, 0f, true, ContinuityYaw, ZoomPatched);
                var use = _diagnosticState.use;
                var nativePose = _diagnosticState.renderer != null
                    ? new Pose(_diagnosticState.renderer.transform.position, _diagnosticState.renderer.transform.rotation)
                    : (Pose?)null;
                var projected = ProjectedSnapshot(native, use);
                var targetPosition = _diagnosticState.target != null ? _diagnosticState.target.position : (Vector3?)null;
                var detail = _diagnostics.Detailed(clock)
                    ? $",\"smoothing\":{DiagnosticJson.S(_game.ReadSmoothing(camera))},\"nativeFields\":{DiagnosticJson.S(_game.ReadOrbitFields(camera))}"
                    : "";
                var view = nativePose is Pose pose ? $",\"cameraPosition\":{DiagnosticJson.V(pose.position)},\"cameraRotation\":{DiagnosticJson.Q(pose.rotation)}," +
                    $"\"heading\":{DiagnosticJson.N(Mathf.Atan2((pose.rotation * Vector3.forward).x, (pose.rotation * Vector3.forward).z) * Mathf.Rad2Deg)}," +
                    $"\"viewPitch\":{DiagnosticJson.N(FramingSettings.ViewingAngle((pose.rotation * Vector3.forward).x, (pose.rotation * Vector3.forward).y, (pose.rotation * Vector3.forward).z))}" : "";
                _diagnostics.Record("camera", $"\"ownership\":{DiagnosticJson.S(use.ToString())},\"context\":{DiagnosticJson.S(_diagnosticState.context)}," +
                    $"\"mode\":{DiagnosticJson.S(_diagnosticState.mode)},\"activity\":{DiagnosticJson.S(_nativeActivity.ToString())}," +
                    $"\"owner\":{DiagnosticJson.S(Identity(_diagnosticState.player))},\"target\":{DiagnosticJson.S(Identity(_diagnosticState.target))}," +
                    $"\"targetPosition\":{(targetPosition is Vector3 target ? DiagnosticJson.V(target) : "null")}," +
                    $"\"selectedPitch\":{DiagnosticJson.N(CameraMath.Finite(_selectedPitch) ? _selectedPitch : projected?.Pitch ?? native.Pitch)}," +
                    $"\"selectedYaw\":{DiagnosticJson.N(projected?.Yaw ?? native.Yaw)},\"rawBase\":{DiagnosticJson.N(_game.CanReadNativePitch ? _game.BaseAngle(camera) : float.NaN)}," +
                    $"\"rawManual\":{DiagnosticJson.N(_game.CanReadNativePitch ? _game.Pitch(camera) : float.NaN)},\"rawTraced\":{DiagnosticJson.N(_game.CanReadNativePitch ? _game.Traced(camera) : float.NaN)}," +
                    $"\"zoom\":{DiagnosticJson.N(_zoom.Current)},\"zoomTarget\":{DiagnosticJson.N(_zoom.Target)},\"adaptiveElevation\":{DiagnosticJson.N(use == ViewUse.Native ? 0 : SelectedElevation)}," +
                    $"\"terrainOverride\":{(use != ViewUse.Native && TerrainPatched ? "true" : "false")}{view}{ClearanceFields()}{detail}");
            }
            catch (Exception error)
            {
                _diagnostics.Event($"Could not sample native camera: {error.Message}", routine: true);
            }
        }

        internal void RecordBoundary(object camera, string method, bool before)
        {
            if (before && ReferenceEquals(camera, _activeCamera) &&
                (_nativeActivity != NativeActivity.None || method == "set_OverrideTrackingTarget" || method == "SetFollow"))
                _diagnostics.Focus(Time.realtimeSinceStartup);
            if (_diagnostics.Detailed(Time.realtimeSinceStartup))
                RecordBoundary(camera, $"{(before ? "before" : "after")} native {method}");
        }

        internal void RecordControl(object camera, float rotation, float pitch)
        {
            _reportControl = ReferenceEquals(camera, _activeCamera) && _diagnostics.Detailed(Time.realtimeSinceStartup) &&
                (Math.Abs(rotation) > 0.01f || Math.Abs(pitch) > 0.01f);
            if (_reportControl)
                RecordBoundary(camera, $"before native DoControl(rotation={rotation:F3}, pitch={pitch:F3})");
        }

        internal void RecordControlEnd(object camera)
        {
            if (_reportControl)
                RecordBoundary(camera, "after native DoControl");
            _reportControl = false;
        }

        internal void RecordBoundary(object camera, string boundary)
        {
            if (!ReferenceEquals(camera, _activeCamera) || !_diagnostics.Detailed(Time.realtimeSinceStartup))
                return;
            try
            {
                _diagnostics.Event($"{boundary}; {_game.ReadOrbitFields(camera)}, {_game.ReadSmoothing(camera)}.", routine: true);
            }
            catch (Exception error)
            {
                _diagnostics.Event($"Could not record camera boundary {boundary}: {error.Message}", routine: true);
            }
        }

        private void WatchHeading(float now)
        {
            if (_diagnosticState.renderer == null)
                return;
            var forward = _diagnosticState.renderer.transform.forward;
            var planar = new Vector2(forward.x, forward.z);
            var frame = Time.frameCount;
            if (frame == _previousNativeFrame || planar.sqrMagnitude < 0.01f)
                return;
            var previous = _previousNativeForward;
            var recent = frame - _previousNativeFrame <= 8;
            _previousNativeForward = forward;
            _previousNativeFrame = frame;
            if (!recent || !(_nativeActivity != NativeActivity.None || _transition.Blending) || !(previous is Vector3 last))
                return;

            var prior = new Vector2(last.x, last.z);
            var delta = Vector2.Angle(prior, planar);
            if (delta >= 65f)
                _diagnostics.RetainDiscontinuity(now, "native renderer", delta);
        }

        private static string DescribePose(Pose? pose, Vector3? target)
        {
            if (!(pose is Pose value))
                return "unavailable";
            var forward = value.rotation * Vector3.forward;
            var up = value.rotation * Vector3.up;
            var heading = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            var elevation = FramingSettings.ViewingAngle(forward.x, forward.y, forward.z);
            return $"pos={value.position:F3}, rotation={value.rotation:F4}, forward={forward:F4}, up={up:F4}, " +
                $"heading={heading:F2}, downwardPitch={elevation:F2}, elevationSigned={-elevation:F2}, " +
                $"targetOffset={(target.HasValue ? value.position - target : null)}";
        }

        private string DescribeClearance()
        {
            if (!(_clearanceReport is ClearanceReport report))
                return "clearance=inactive.";
            var collider = report.Collider != null
                ? $"{Identity(report.Collider)}/layer {report.Collider.gameObject.layer}" : "none";
            return $"clearance={report.Reason}, mask=0x{report.Mask:X}, hit={collider}, hitDistance={report.HitDistance:F3}, " +
                $"ignored={report.Ignored}, nearPlane={report.Extent:F3}, desired={report.Desired:F3}, safe={report.Safe:F3}, " +
                $"soft={report.Prediction.Aggregate:F3}, prediction={report.Prediction.State}, effective={report.Effective:F3}, recovering={report.Recovering}, pivot={_clearancePivot:F3}, " +
                $"desiredPosition={_desiredPosition:F3}, effectivePosition={_effectivePosition:F3}.";
        }

        private string ClearanceFields()
        {
            if (!(_clearanceReport is ClearanceReport report))
                return "";
            return $",\"clearance\":{{\"reason\":{DiagnosticJson.S(report.Reason)},\"mask\":{report.Mask}," +
                $"\"collider\":{_diagnostics.ColliderId(report.Collider)},\"ignoredCollider\":{_diagnostics.ColliderId(report.IgnoredCollider)}," +
                $"\"eyeOverlap\":{_diagnostics.ColliderId(report.EyeOverlap)},\"planeOverlap\":{_diagnostics.ColliderId(report.PlaneOverlap)}," +
                $"\"clearStart\":{DiagnosticJson.N(report.ClearStart)},\"colliderClass\":{DiagnosticJson.S(report.Collider != null ? "Solid" : null)}," +
                $"\"visibilityLimit\":{DiagnosticJson.N(report.VisibilityLimit)},\"visibilityUnknown\":{(report.VisibilityUnknown ? "true" : "false")}," +
                $"\"overlapUnknown\":{(report.OverlapUnknown ? "true" : "false")}," +
                $"\"poseChecks\":{report.PoseChecks},\"poseBlocker\":{_diagnostics.ColliderId(report.PoseBlocker)}," +
                $"\"ignoredClass\":{DiagnosticJson.S(report.Ignored.ToString())},\"point\":{DiagnosticJson.V(report.Point)},\"normal\":{DiagnosticJson.V(report.Normal)}," +
                $"\"contactDistance\":{DiagnosticJson.N(report.HitDistance)},\"near\":{DiagnosticJson.N(report.Near)}," +
                $"\"boxCenter\":{DiagnosticJson.V(report.Center)},\"probeStart\":{DiagnosticJson.V(report.ProbeStart)},\"probeLength\":{DiagnosticJson.N(report.ProbeLength)}," +
                $"\"halfExtents\":{DiagnosticJson.V(report.Extent)},\"rotation\":{DiagnosticJson.Q(report.Rotation)}," +
                $"\"pivot\":{DiagnosticJson.V(_clearancePivot)},\"desiredPosition\":{DiagnosticJson.V(_desiredPosition)},\"effectivePosition\":{DiagnosticJson.V(_effectivePosition)}," +
                $"\"desired\":{DiagnosticJson.N(report.Desired)},\"safe\":{DiagnosticJson.N(report.Safe)},\"effective\":{DiagnosticJson.N(report.Effective)}," +
                $"\"predictiveLimit\":{DiagnosticJson.N(report.Desired * report.Prediction.Aggregate)},\"baselineDistance\":{DiagnosticJson.N(report.Baseline)}," +
                $"\"prediction\":{PredictionFields(report)}," +
                $"\"recovering\":{(report.Recovering ? "true" : "false")}}}";
        }

        private string PredictionFields(ClearanceReport report)
        {
            var prediction = report.Prediction;
            var builder = new System.Text.StringBuilder(680);
            var mandatory = !report.Ambiguous && CameraMath.Finite(report.ClearStart) &&
                (report.Safe < report.Desired - prediction.Correction || report.ClearStart > report.Desired - prediction.Correction);
            builder.Append($"{{\"state\":\"{prediction.State}\"," +
                $"\"hard\":{DiagnosticJson.N(report.Safe / report.Desired)},\"soft\":{DiagnosticJson.N(prediction.Aggregate)}," +
                $"\"pitchLimits\":[{DiagnosticJson.N(prediction.Low)},{DiagnosticJson.N(prediction.High)}]," +
                $"\"pitch\":[{DiagnosticJson.N(prediction.RenderedPitch)},{DiagnosticJson.N(prediction.SelectedPitch)}]," +
                $"\"yaw\":[{DiagnosticJson.N(prediction.RenderedYaw)},{DiagnosticJson.N(prediction.SelectedYaw)}]," +
                $"\"commandChange\":[{DiagnosticJson.N(prediction.PitchStep)},{DiagnosticJson.N(prediction.YawStep)}]," +
                $"\"correction\":{DiagnosticJson.N(prediction.Correction)},\"mandatoryClamp\":{(mandatory ? "true" : "false")}," +
                "\"preliminary\":\"notUsed\"," +
                $"\"applied\":{DiagnosticJson.N(report.Effective / report.Desired)},\"rays\":[");
            if (prediction.Samples is { } samples)
            {
                for (var i = 1; i < samples.Length; i++)
                {
                    var ray = LyraPrediction.Channel(i);
                    var sample = samples[i];
                    if (i > 1)
                        builder.Append(',');
                    builder.Append($"{{\"id\":{i},\"angles\":[{ray.Pitch},{ray.Yaw}],\"status\":\"{sample.Status}\"," +
                        $"\"countdown\":{sample.Countdown},\"fraction\":{DiagnosticJson.N(sample.Fraction)}," +
                        $"\"candidate\":[{DiagnosticJson.N(sample.Pitch)},{DiagnosticJson.N(sample.Yaw)}]," +
                        $"\"blocker\":{_diagnostics.ColliderId(sample.Blocker)}}}");
                }
            }
            return builder.Append("]}").ToString();
        }

        private CameraPerspective? ProjectedSnapshot(CameraPerspective native, ViewUse use)
        {
            if (use == ViewUse.Native)
                return null;
            return _view.Projected ?? new CameraPerspective(native.Pitch, native.Yaw,
                ZoomPatched ? CameraMath.ScaleDistance(native.Distance, _zoom.Current) : float.NaN, SelectedElevation);
        }

        private static string Identity(object? instance) => instance is UnityEngine.Object unity && unity != null
            ? $"{unity.name}#{unity.GetInstanceID()}" : "unavailable";

        private static string Flag(bool? value) => value.HasValue ? value.Value.ToString() : "unavailable";

        private static string Describe(CameraPerspective? view) => view is CameraPerspective pose
            ? FormattableString.Invariant($"pitch={pose.Pitch:F2},yaw={pose.Yaw:F2},distance={pose.Distance:F3},lift={pose.Elevation:F3}")
            : "unavailable";
#endif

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
