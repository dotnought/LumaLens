using System;
using System.Reflection;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LumaLens.Runtime
{
    internal sealed class GameCamera
    {
        private readonly Type? _localPlayer;
        private readonly ManualLogSource _log;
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
        private Component? _player;
        private Component? _contextOwner;
        private object? _lastTarget;
        private Transform? _targetTransform;
        private Type? _targetAdapterType;
        private Func<object?, Transform>? _targetAdapter;
        private float _retryTargetAt;
        private bool _loggedUnownedTarget;

        internal GameCamera(Type camera, ManualLogSource log)
        {
            Type = camera;
            _log = log;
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
            MinPitch = MemberAccess.Field(camera, "m_minPitch", typeof(float));
            MaxPitch = MemberAccess.Field(camera, "m_maxPitch", typeof(float));
            ManualPitch = MemberAccess.Field(camera, "m_pitch", typeof(float));
            TracedPitch = MemberAccess.Field(camera, "m_pitch_traced", typeof(float));
            _baseAngle = ReadFloat(MemberAccess.Field(camera, "m_angle", typeof(float)));
            _readMin = ReadFloat(MinPitch);
            _readMax = ReadFloat(MaxPitch);
            _readPitch = ReadFloat(ManualPitch);
            _readTraced = ReadFloat(TracedPitch);
            _writePitch = WriteFloat(ManualPitch);
            _writeTraced = WriteFloat(TracedPitch);

            log.LogInfo($"Camera API: {camera.FullName}; local target proof: {CanIdentifyPlayer}; PlayerInput field: {_playerInput != null}.");
            log.LogInfo($"Native contexts: {_context?.Declared ?? "CurrentMode unavailable"}.");
            log.LogInfo($"Native camera modes: {_mode?.Declared ?? "Mode unavailable"}.");
        }

        internal Type Type { get; }
        internal FieldInfo? Distance { get; }
        internal FieldInfo? MinPitch { get; }
        internal FieldInfo? MaxPitch { get; }
        internal FieldInfo? ManualPitch { get; }
        internal FieldInfo? TracedPitch { get; }
        internal bool CanReadPlayerInput => _playerInput != null;
        internal bool CanIdentifyPlayer => _localPlayer != null && _trackingTarget != null && _context != null && _mode != null;
        internal bool CanExpandPitch => _baseAngle != null && MinPitch != null && MaxPitch != null &&
            _readPitch != null && _writePitch != null && _readTraced != null && _writeTraced != null;

        internal object? PairedInput => Alive(_player) ? _playerInput?.Invoke(_player) : null;
        internal Component? Player => Alive(_player) ? _player : null;

        internal bool TryGetLocalTarget(object instance, bool verbose, out Transform? target)
        {
            target = null;
            if (!CanIdentifyPlayer || !(instance is Behaviour camera) || !camera.isActiveAndEnabled)
                return false;

            var renderCamera = _unityCamera?.Invoke(instance);
            if (_unityCamera != null && (renderCamera == null || !renderCamera.isActiveAndEnabled))
                return false;

            var rawTarget = _trackingTarget!(instance);
            if (!Alive(rawTarget))
                return false;

            if (!ReferenceEquals(_lastTarget, rawTarget) || !Alive(_targetTransform))
            {
                _lastTarget = rawTarget;
                _targetTransform = ToTransform(rawTarget);
                _player = null;
                _contextOwner = null;
                _retryTargetAt = 0f;
            }

            if (!Alive(_targetTransform))
            {
                LogUnowned(rawTarget!, verbose);
                return false;
            }

            target = _targetTransform;
            if (Alive(_player) && _player is Behaviour owned && owned.isActiveAndEnabled &&
                (target == owned.transform || target!.IsChildOf(owned.transform) || owned.transform.IsChildOf(target)))
                return true;

            if (Time.realtimeSinceStartup >= _retryTargetAt)
            {
                _retryTargetAt = Time.realtimeSinceStartup + 1f;
                _player = target!.GetComponentInParent(_localPlayer!);
                if (!Alive(_player))
                {
                    var children = target.GetComponentsInChildren(_localPlayer!, false);
                    if (children.Length == 1 && children[0].transform.parent == target)
                        _player = children[0];
                }
                if (Alive(_player))
                    _contextOwner = _player!.GetComponent(_contextManager!)
                        ?? _player.GetComponentInParent(_contextManager!);
            }
            else
                return false;

            var local = _player is Behaviour resolved && resolved.isActiveAndEnabled;
            if (!local)
                LogUnowned(rawTarget!, verbose);
            return local;
        }

        private void LogUnowned(object target, bool verbose)
        {
            if (!verbose || _loggedUnownedTarget)
                return;

            _loggedUnownedTarget = true;
            _log.LogInfo($"Camera target type '{target.GetType().FullName}' could not be tied to an active LocalPlayerController.");
        }

        internal void InvalidateTarget()
        {
            _lastTarget = null;
            _targetTransform = null;
            _player = null;
            _contextOwner = null;
            _retryTargetAt = 0f;
        }

        internal string ReadMode(object camera) => _mode?.Read(camera) ?? "";

        internal string ReadContext()
        {
            if (_context == null || (!_context.IsStatic && !Alive(_contextOwner)))
                return "";
            return _consoleActive?.Invoke(_contextOwner) == true ? "Console" : _context.Read(_contextOwner);
        }

        internal float BaseAngle(object camera) => _baseAngle!(camera);
        internal float Pitch(object camera) => _readPitch!(camera);
        internal float Traced(object camera) => _readTraced!(camera);
        internal void SetPitch(object camera, float value) => _writePitch!(camera, value);

        internal void LeaveExpandedPitch(object camera, float manual, float traced)
        {
            var min = _readMin!(camera);
            var max = _readMax!(camera);
            if (!CameraMath.Finite(min) || !CameraMath.Finite(max) || min > max)
                return;

            // A script that has already installed a new pitch keeps its value.
            if (_readPitch!(camera) == manual && CameraMath.Finite(manual) && (manual < min || manual > max))
                _writePitch!(camera, (float)CameraMath.Clamp(manual, min, max));
            if (_readTraced!(camera) == traced && CameraMath.Finite(traced) && (traced < min || traced > max))
                _writeTraced!(camera, (float)CameraMath.Clamp(traced, min, max));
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
