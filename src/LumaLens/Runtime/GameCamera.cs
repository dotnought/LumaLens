using System;
using System.Reflection;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LumaLens.Runtime
{
    internal enum CameraTargetStatus
    {
        NoUpdate,
        InactiveController,
        InactiveRenderer,
        NoTrackingTarget,
        NoTargetTransform,
        NoLocalOwner,
        Owned
    }

    internal sealed class GameCamera
    {
        private readonly Type? _localPlayer;
        private readonly Type? _contextManager;
        private readonly Func<object?, bool>? _consoleActive;
        private readonly Func<object?, object>? _trackingTarget;
        private readonly Func<object?, object>? _playerInput;
        private readonly Func<object?, Camera>? _unityCamera;
        private readonly NamedState? _context;
        private readonly NamedState? _mode;
        private readonly Func<object?, float>? _readMin;
        private readonly Func<object?, float>? _readMax;
        private readonly Func<object?, float>? _readPitch;
        private readonly Func<object?, float>? _readTraced;
        private readonly Action<object, float>? _writePitch;
        private readonly Action<object, float>? _writeTraced;
        private readonly Func<object?, float>? _baseAngle;
        private readonly Func<object?, LayerMask>? _collisionMask;
        private readonly Func<object?, float>? _readDistance;
        private readonly Func<object?, float>? _readYaw;
        private readonly Action<object, float>? _writeYaw;
        private readonly Action<object, float>? _writeDistance;
        private readonly Func<object?, Vector3>? _predictiveDirection;
        private readonly Func<object?, Vector3>? _predictiveFocus;
#if LUMALENS_DEV
        private readonly FieldInfo? _focusSmooth;
        private readonly FieldInfo? _position;
        private readonly FieldInfo? _directionSmooth;
        private readonly FieldInfo? _animatedOffset;
        private readonly FieldInfo? _forceFocus;
        private readonly FieldInfo? _visibilityShift;
#endif
        private readonly Func<object?, bool?>? _isFishing;
        private readonly Func<object?, bool?>? _isPlacing;
        private Component? _player;
        private Component? _contextOwner;
        private Component? _contextPlayer;
        private object? _lastTarget;
        private Transform? _targetTransform;
        private Type? _targetAdapterType;
        private Func<object?, Transform>? _targetAdapter;
        private float _retryTargetAt;
        private float _retryContextAt;
        private Component? _rendererOwner;
        private Camera? _attachedRenderer;
        private float _retryRendererAt;

        internal GameCamera(Type camera, ManualLogSource log)
        {
            Type = camera;
            _predictiveDirection = ReadOrbitVector(camera, "directionSmooth");
            _predictiveFocus = ReadOrbitVector(camera, "m_focusSmooth");
#if LUMALENS_DEV
            _focusSmooth = camera.GetField("m_focusSmooth", MemberAccess.Instance);
            _position = camera.GetField("m_position", MemberAccess.Instance);
            _directionSmooth = camera.GetField("directionSmooth", MemberAccess.Instance);
            _animatedOffset = camera.GetField("m_animatedOffset", MemberAccess.Instance);
            _forceFocus = camera.GetField("m_forceRecalculateFocus", MemberAccess.Instance);
            _visibilityShift = camera.GetField("m_visibilityShiftSmooth", MemberAccess.Instance);
#endif
            _localPlayer = GameTypes.GameType("LocalPlayerController");
            _contextManager = GameTypes.GameType("ControlContextManager");
            if (_localPlayer?.IsSubclassOf(typeof(Component)) != true)
                _localPlayer = null;
            if (_contextManager?.IsSubclassOf(typeof(Component)) != true)
                _contextManager = null;

            var tracker = MemberAccess.Getter(camera, "TrackingTarget")
                ?? MemberAccess.Method(camera, "get_TrackingTarget", null);
            var trackerField = camera.GetField("m_trackingTarget", MemberAccess.Instance);
            if (tracker != null && !tracker.IsStatic && !tracker.ReturnType.IsValueType && tracker.ReturnType != typeof(void))
                _trackingTarget = MemberAccess.Read<object>(tracker);
            else if (trackerField != null && !trackerField.FieldType.IsValueType)
                _trackingTarget = MemberAccess.Read<object>(trackerField);

            _context = NamedState.Discover(_contextManager, "CurrentMode");
            _isFishing = ReadContextFlag(_contextManager, "IsFishing");
            _isPlacing = ReadContextFlag(_contextManager, "IsPlacing");
            var console = MemberAccess.Getter(_contextManager, "IsConsoleActive", typeof(bool))
                ?? MemberAccess.Method(_contextManager, "IsConsoleActive", typeof(bool));
            if (console != null && (_context == null || !(_context.IsStatic && !console.IsStatic)))
                _consoleActive = MemberAccess.Read<bool>(console);
            _mode = NamedState.Discover(camera, "Mode");

            var inputType = GameTypes.Exact("Unity.InputSystem", "UnityEngine.InputSystem.PlayerInput");
            if (inputType != null && MemberAccess.Field(_localPlayer, "m_input", inputType) is FieldInfo input)
                _playerInput = MemberAccess.Read<object>(input);
            if (MemberAccess.Field(camera, "m_camera", typeof(Camera)) is FieldInfo unityCamera)
                _unityCamera = MemberAccess.Read<Camera>(unityCamera);

            Distance = MemberAccess.Field(camera, "m_distance", typeof(float));
            HeightCorrection = MemberAccess.Field(camera, "heightCorrection", typeof(bool));
            VisibilityShift = MemberAccess.Field(camera, "m_visibilityShift", typeof(float));
            SmoothedVisibilityShift = MemberAccess.Field(camera, "m_visibilityShiftSmooth", typeof(float));
            MaxVisibilityShift = MemberAccess.Field(camera, "m_maxVisibilityShift", typeof(float));
            if (MemberAccess.Field(camera, "heightCorrectionLayerMask", typeof(LayerMask)) is FieldInfo mask)
                _collisionMask = MemberAccess.Read<LayerMask>(mask);
            MinPitch = MemberAccess.Field(camera, "m_minPitch", typeof(float));
            MaxPitch = MemberAccess.Field(camera, "m_maxPitch", typeof(float));
            ManualPitch = MemberAccess.Field(camera, "m_pitch", typeof(float));
            TracedPitch = MemberAccess.Field(camera, "m_pitch_traced", typeof(float));
            Yaw = MemberAccess.Field(camera, "m_axisRotation", typeof(float));
            BasePitch = MemberAccess.Field(camera, "m_angle", typeof(float));
            _baseAngle = ReadFloat(BasePitch);
            _readMin = ReadFloat(MinPitch);
            _readMax = ReadFloat(MaxPitch);
            _readPitch = ReadFloat(ManualPitch);
            _readTraced = ReadFloat(TracedPitch);
            _writePitch = WriteFloat(ManualPitch);
            _writeTraced = WriteFloat(TracedPitch);
            _readDistance = ReadFloat(Distance);
            _readYaw = ReadFloat(Yaw);
            _writeYaw = WriteFloat(Yaw);
            _writeDistance = WriteFloat(Distance);

            log.LogInfo($"Camera API: {camera.FullName}; local target proof: {CanIdentifyPlayer}; PlayerInput field: {_playerInput != null}.");
            log.LogInfo($"Native contexts: {_context?.Declared ?? "CurrentMode unavailable"}; " +
                $"context source: {(_context?.IsStatic == true ? "static" : "local ControlContextManager")}.");
            log.LogInfo($"Native camera modes: {_mode?.Declared ?? "Mode unavailable"}.");
            log.LogInfo($"Native activity flags: IsFishing={_isFishing != null}, IsPlacing={_isPlacing != null}.");
            if (!CanIdentifyPlayer)
                log.LogWarning($"Required camera members found: LocalPlayerController={_localPlayer != null}, " +
                    $"tracking target={_trackingTarget != null}, CurrentMode={_context != null}, Mode={_mode != null}.");
            if (Distance == null || !CanExpandPitch)
                log.LogWarning($"Camera fields found: distance={Distance != null}, base angle={_baseAngle != null}, " +
                    $"pitch limits={MinPitch != null && MaxPitch != null}, " +
                    $"writable manual/traced pitch={_writePitch != null && _writeTraced != null}.");
        }

        internal Type Type { get; }
        internal FieldInfo? Distance { get; }
        internal FieldInfo? HeightCorrection { get; }
        internal FieldInfo? VisibilityShift { get; }
        internal FieldInfo? SmoothedVisibilityShift { get; }
        internal FieldInfo? MaxVisibilityShift { get; }
        internal FieldInfo? MinPitch { get; }
        internal FieldInfo? MaxPitch { get; }
        internal FieldInfo? BasePitch { get; }
        internal FieldInfo? ManualPitch { get; }
        internal FieldInfo? TracedPitch { get; }
        internal FieldInfo? Yaw { get; }
        internal bool CanRestoreYaw => _writeYaw != null;
        internal bool CanReadPlayerInput => _playerInput != null;
        internal bool CanIdentifyPlayer => _localPlayer != null && _trackingTarget != null && _context != null && _mode != null;
        internal bool CanReadNativePitch => _baseAngle != null && _readPitch != null && _readTraced != null;
        internal bool CanExpandPitch => _baseAngle != null && MinPitch != null && MaxPitch != null &&
            _readPitch != null && _writePitch != null && _readTraced != null && _writeTraced != null;

        internal object? PairedInput => Alive(_player) ? _playerInput?.Invoke(_player) : null;
        internal object? ReadPairedInput(Component? knownPlayer) =>
            knownPlayer != null ? _playerInput?.Invoke(knownPlayer) : PairedInput;
        internal Component? Player => Alive(_player) ? _player : null;
        internal string? TrackingTargetType => _lastTarget?.GetType().FullName;
        internal string LastTargetIdentity => _lastTarget is Object target && target != null
            ? $"{target.name}#{target.GetInstanceID()} (last resolved)" : "unavailable";

        internal bool InteractionActive() => _isFishing?.Invoke(_contextOwner) == true ||
            _isPlacing?.Invoke(_contextOwner) == true;

        internal (bool? fishing, bool? placing) ReadActivity() =>
            (_isFishing?.Invoke(_contextOwner), _isPlacing?.Invoke(_contextOwner));

        private static Func<object?, bool?>? ReadContextFlag(Type? type, string name)
        {
            var getter = MemberAccess.Getter(type, name, typeof(bool)) ?? MemberAccess.Method(type, name, typeof(bool));
            if (getter == null)
                return null;
            var read = MemberAccess.Read<bool>(getter);
            return owner => getter.IsStatic || Alive(owner) ? read(owner) : (bool?)null;
        }

        internal CameraTargetStatus FindLocalTarget(object instance, out Transform? target)
        {
            target = null;
            if (!(instance is Behaviour camera) || !camera.isActiveAndEnabled)
                return CameraTargetStatus.InactiveController;

            var renderCamera = _unityCamera?.Invoke(instance);
            if (_unityCamera != null && (renderCamera == null || !renderCamera.isActiveAndEnabled))
                return CameraTargetStatus.InactiveRenderer;

            var rawTarget = _trackingTarget!(instance);
            if (!Alive(rawTarget))
                return CameraTargetStatus.NoTrackingTarget;

            if (!ReferenceEquals(_lastTarget, rawTarget) || !Alive(_targetTransform))
            {
                _lastTarget = rawTarget;
                _targetTransform = ToTransform(rawTarget);
                _player = null;
                _contextOwner = null;
                _retryTargetAt = 0f;
                _retryContextAt = 0f;
            }

            if (!Alive(_targetTransform))
                return CameraTargetStatus.NoTargetTransform;

            target = _targetTransform;
            if (Alive(_player) && _player is Behaviour owned && owned.isActiveAndEnabled &&
                (target == owned.transform || target!.IsChildOf(owned.transform) || owned.transform.IsChildOf(target)))
                return CameraTargetStatus.Owned;

            if (Time.realtimeSinceStartup >= _retryTargetAt)
            {
                _retryTargetAt = Time.realtimeSinceStartup + 1f;
                var previous = _player;
                _player = target!.GetComponentInParent(_localPlayer!);
                if (!Alive(_player))
                {
                    var children = target.GetComponentsInChildren(_localPlayer!, false);
                    if (children.Length == 1 && children[0].transform.parent == target)
                        _player = children[0];
                }
                if (!ReferenceEquals(previous, _player))
                {
                    _contextOwner = null;
                    _retryContextAt = 0f;
                }

                if (_player is Behaviour resolved && resolved.isActiveAndEnabled)
                    return CameraTargetStatus.Owned;
            }

            return CameraTargetStatus.NoLocalOwner;
        }

        internal void InvalidateTarget()
        {
            _lastTarget = null;
            _targetTransform = null;
            _player = null;
            _contextOwner = null;
            _contextPlayer = null;
            _retryTargetAt = 0f;
            _retryContextAt = 0f;
            _rendererOwner = null;
            _attachedRenderer = null;
            _retryRendererAt = 0f;
        }

        internal Camera? RenderingCamera(object instance)
        {
            if (_unityCamera != null)
            {
                var renderer = _unityCamera(instance);
                return renderer != null && renderer.isActiveAndEnabled ? renderer : null;
            }

            if (!(instance is Component controller) || controller == null)
                return null;

            if (!ReferenceEquals(_rendererOwner, controller))
            {
                _rendererOwner = controller;
                _attachedRenderer = null;
                _retryRendererAt = 0f;
            }

            if (_attachedRenderer != null && _attachedRenderer.isActiveAndEnabled &&
                _attachedRenderer.transform.IsChildOf(controller.transform))
                return _attachedRenderer;

            var now = Time.realtimeSinceStartup;
            if (now < _retryRendererAt)
                return null;

            // With no explicit camera field, require an unambiguous renderer on this controller's hierarchy.
            _retryRendererAt = now + 1f;
            _attachedRenderer = null;
            Camera? candidate = null;
            foreach (var child in controller.GetComponentsInChildren<Camera>(false))
            {
                if (!child.isActiveAndEnabled || child.cameraType != CameraType.Game)
                    continue;
                if (candidate != null)
                    return null;
                candidate = child;
            }

            _attachedRenderer = candidate;
            return candidate;
        }

        internal string ReadMode(object camera) => _mode?.Read(camera) ?? "";

        internal bool StillTracks(object camera)
        {
            var target = _trackingTarget?.Invoke(camera);
            return Alive(target) && (ReferenceEquals(target, _lastTarget) ||
                (_targetTransform != null && ToTransform(target) == _targetTransform));
        }

        internal string ReadContext(Component? previousLocalPlayer = null)
        {
            if (_context == null)
                return "";
            if (!_context.IsStatic)
            {
                var player = previousLocalPlayer != null ? previousLocalPlayer : Player;
                if (player == null)
                    return "";
                if (!ReferenceEquals(_contextPlayer, player))
                {
                    _contextPlayer = player;
                    _contextOwner = null;
                    _retryContextAt = 0f;
                }

                // The player can become the tracking target before its context component is created.
                if (!Alive(_contextOwner) && Time.realtimeSinceStartup >= _retryContextAt)
                {
                    _retryContextAt = Time.realtimeSinceStartup + 1f;
                    _contextOwner = player.GetComponent(_contextManager!) ?? player.GetComponentInParent(_contextManager!);
                }
                if (!Alive(_contextOwner))
                    return "";
            }
            return _consoleActive?.Invoke(_contextOwner) == true ? "Console" : _context.Read(_contextOwner);
        }

        internal int CollisionMask(object camera)
        {
            var mask = _collisionMask?.Invoke(camera).value ?? 0;
            return mask != 0 ? mask : Physics.DefaultRaycastLayers;
        }

        internal float NativeDistance(object camera) => _readDistance?.Invoke(camera) ?? float.NaN;

        internal float BaseAngle(object camera) => _baseAngle!(camera);
        internal float Pitch(object camera) => _readPitch!(camera);
        internal float Traced(object camera) => _readTraced!(camera);
        internal void SetPitch(object camera, float value) => _writePitch!(camera, value);

#if LUMALENS_DEV
        internal string ReadOrbitFields(object camera)
        {
            var angle = _baseAngle?.Invoke(camera) ?? float.NaN;
            var manual = _readPitch?.Invoke(camera) ?? float.NaN;
            var traced = _readTraced?.Invoke(camera) ?? float.NaN;
            return FormattableString.Invariant(
                $"base={angle:F3}, manual={manual:F3}, traced={traced:F3}, limits={_readMin?.Invoke(camera):F3}/{_readMax?.Invoke(camera):F3}, manualViewingAngle={CameraMath.ViewingAngle(angle, manual):F3}, rawYaw={_readYaw?.Invoke(camera):F3}, rawDistance={_readDistance?.Invoke(camera):F3}");
        }

        internal string ReadSmoothing(object camera)
        {
            var target = _trackingTarget?.Invoke(camera) as Transform;
            var targetIdentity = target != null ? $"{target.name}#{target.GetInstanceID()} at {target.position:F3}" : "unavailable";
            return $"target={targetIdentity}, trackingPosition={_position?.GetValue(camera)}, focusSmooth={_focusSmooth?.GetValue(camera)}, " +
                $"directionSmooth={_directionSmooth?.GetValue(camera)}, animatedOffset={_animatedOffset?.GetValue(camera)}, " +
                $"forceFocus={_forceFocus?.GetValue(camera)}, visibilityShiftSmooth={_visibilityShift?.GetValue(camera)}";
        }
#endif

        internal CameraPerspective ReadPerspective(object camera, float elevation, bool pitch, bool yaw, bool zoom) =>
            new CameraPerspective(pitch && CanReadNativePitch ? CameraMath.ViewingAngle(BaseAngle(camera), Pitch(camera)) : float.NaN,
                yaw ? _readYaw?.Invoke(camera) ?? float.NaN : float.NaN,
                zoom ? _readDistance?.Invoke(camera) ?? float.NaN : float.NaN, elevation);

        internal bool TryReadPrediction(object camera, Vector3 pivot, out Vector3 direction, out float yaw)
        {
            direction = default;
            yaw = _readYaw?.Invoke(camera) ?? float.NaN;
            if (_predictiveDirection == null || _predictiveFocus == null || !CameraMath.Finite(yaw))
                return false;

            // Predict only the verified native focus/orbit path. Animation and
            // camera shake can offset the pivot independently of both.
            if (!((_predictiveFocus(camera) - pivot).sqrMagnitude < 0.0001f))
                return false;
            direction = _predictiveDirection(camera);
            return true;
        }

        private static Func<object?, Vector3>? ReadOrbitVector(Type camera, string name)
        {
            var field = camera.GetField(name, MemberAccess.Instance);
            if (field?.FieldType.FullName != "Unity.Mathematics.float3")
                return null;
            try { return MemberAccess.Read<Vector3>(field); }
            catch (Exception) { return null; } // Compatibility fallback is hard-only.
        }

        internal void ReapplyOrbit(object camera, CameraPerspective view, bool pitch, bool yaw, float nativeDistance, PitchSettings settings, bool expanded)
        {
            if (pitch && _baseAngle != null && _writePitch != null &&
                CameraMath.Finite(view.Pitch) && CameraMath.Finite(BaseAngle(camera)))
            {
                var angle = expanded ? (float)CameraMath.Clamp(view.Pitch, settings.Low, settings.High) : view.Pitch;
                var relative = CameraMath.RelativeAngle(angle, BaseAngle(camera), Pitch(camera));
                _writePitch(camera, expanded ? relative : NativePitchLimit(camera, relative));
            }
            if (yaw && CameraMath.Finite(view.Yaw))
                _writeYaw?.Invoke(camera, view.Yaw);
            if (CameraMath.Finite(nativeDistance) && nativeDistance > 0f)
                _writeDistance?.Invoke(camera, nativeDistance);
        }

        internal float NativePitchLimit(object camera, float relative)
        {
            var min = _readMin?.Invoke(camera) ?? float.NaN;
            var max = _readMax?.Invoke(camera) ?? float.NaN;
            return CameraMath.Finite(min) && CameraMath.Finite(max) && min <= max
                ? (float)CameraMath.Clamp(relative, min, max) : relative;
        }

        internal bool LeaveExpandedPitch(object camera, float manual, float traced)
        {
            var min = _readMin!(camera);
            var max = _readMax!(camera);
            if (!CameraMath.Finite(min) || !CameraMath.Finite(max) || min > max)
                return false;

            // Keep values written by a native script. For values inherited from
            // local gameplay, prefer the native limits on the same orbit branch.
            var angle = BaseAngle(camera);
            var nativeManual = (float)CameraMath.Clamp(CameraMath.GuardOrbitPitch(angle, manual), min, max);
            var nativeTraced = (float)CameraMath.Clamp(CameraMath.GuardOrbitPitch(angle, traced), min, max);
            var restored = false;
            if (CameraMath.Finite(manual) && _readPitch!(camera) == manual && nativeManual != manual)
            {
                _writePitch!(camera, nativeManual);
                restored = true;
            }
            if (CameraMath.Finite(traced) && _readTraced!(camera) == traced && nativeTraced != traced)
            {
                _writeTraced!(camera, nativeTraced);
                restored = true;
            }

            return restored;
        }

        internal static bool Alive(object? value) => value is Object unity ? unity != null : value != null;

        private Transform? ToTransform(object? target)
        {
            if (target is Component component)
                return component.transform;
            if (target is GameObject gameObject)
                return gameObject.transform;
            if (target == null)
                return null;

            var type = target.GetType();
            if (_targetAdapterType != type)
            {
                _targetAdapterType = type;
                var getter = MemberAccess.Getter(type, "transform", typeof(Transform));
                _targetAdapter = getter != null && !getter.IsStatic ? MemberAccess.Read<Transform>(getter) : null;
            }

            return _targetAdapter?.Invoke(target);
        }

        private static Func<object?, float>? ReadFloat(FieldInfo? field) =>
            field == null ? null : MemberAccess.Read<float>(field);

        private static Action<object, float>? WriteFloat(FieldInfo? field) =>
            field == null || field.IsInitOnly ? null : MemberAccess.Write<float>(field);
    }
}
