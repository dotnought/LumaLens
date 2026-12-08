using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class PairedButtons
    {
        private readonly ManualLogSource _log;
        private readonly Type _playerInput;
        private readonly Type _keyboard;
        private readonly Type _gamepad;
        private readonly Type _button;
        private readonly Func<object?, object> _currentKeyboard;
        private readonly Func<object?, bool> _deviceAdded;
        private readonly Func<object?, bool> _deviceEnabled;
        private readonly Func<object?, bool> _held;
        private readonly Func<object?, bool> _pressed;
        private readonly Func<object, string, object?> _findControl;
        private readonly MemberAccess.ReadOnlyItems _players;
        private readonly MemberAccess.ReadOnlyItems _paired;
        private ConflictCheck? _conflicts;
        private readonly List<object> _devices = new List<object>(4);
        private readonly List<object> _nextDevices = new List<object>(4);
        private readonly List<object> _in = new List<object>();
        private readonly List<object> _out = new List<object>();
        private readonly List<object> _reset = new List<object>();
        private readonly HashSet<string> _reportedUnresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private object? _owner;
        private int _revision = -1;

        internal PairedButtons(ManualLogSource log)
        {
            _log = log;
            var assembly = GameTypes.Assembly("Unity.InputSystem") ?? throw new MissingMemberException("Unity.InputSystem");
            Type Resolve(string type) => assembly.GetType("UnityEngine.InputSystem." + type, true)!;
            _playerInput = Resolve("PlayerInput");
            _keyboard = Resolve("Keyboard");
            _gamepad = Resolve("Gamepad");
            _button = Resolve("Controls.ButtonControl");
            var control = Resolve("InputControl");
            var device = Resolve("InputDevice");
            var controlPath = Resolve("InputControlPath");
            var find = controlPath.GetMethods(BindingFlags.Public | BindingFlags.Static).SingleOrDefault(method =>
                method.Name == "TryFindControl" && !method.IsGenericMethod && method.ReturnType == control &&
                method.GetParameters().Select(parameter => parameter.ParameterType)
                    .SequenceEqual(new[] { control, typeof(string), typeof(int) }))
                ?? throw new MissingMethodException(controlPath.FullName, "TryFindControl");

            _findControl = MemberAccess.DevicePathFinder(find);
            _currentKeyboard = MemberAccess.Read<object>(Require(_keyboard, "current", _keyboard));
            _deviceAdded = MemberAccess.Read<bool>(Require(device, "added", typeof(bool)));
            _deviceEnabled = MemberAccess.Read<bool>(Require(device, "enabled", typeof(bool)));
            _held = MemberAccess.Read<bool>(Require(_button, "isPressed", typeof(bool)));
            _pressed = MemberAccess.Read<bool>(Require(_button, "wasPressedThisFrame", typeof(bool)));
            _players = new MemberAccess.ReadOnlyItems(Require(_playerInput, "all"));
            _paired = new MemberAccess.ReadOnlyItems(Require(_playerInput, "devices"));
            _conflicts = DiscoverConflicts(log, _playerInput, assembly);
            _log.LogInfo($"Input ready through {assembly.GetName().FullName}; gamepads are limited to the local PlayerInput's paired devices.");
        }

        internal bool ActivitySafe => _conflicts?.ActivitySafe == true;
        internal bool NativeOverlay => _conflicts?.NativeOverlay == true;
        internal bool HasActivePlayerInput => _owner != null;
        internal bool HasZoomBindings => _in.Count > 0 || _out.Count > 0;

        internal bool IsPresentationMap(object? owner) =>
            owner is Behaviour player && player != null && player.isActiveAndEnabled &&
            _playerInput.IsInstanceOfType(player) && _conflicts?.IsPresentationMap(player) == true;

        internal bool Refresh(object? owner, PluginSettings settings)
        {
            _nextDevices.Clear();
            if (owner is Behaviour player && player != null && player.isActiveAndEnabled &&
                _playerInput.IsInstanceOfType(player))
            {
                var count = _paired.Count(owner);
                var hasKeyboard = false;
                for (var index = 0; index < count; index++)
                {
                    var device = _paired.At(owner, index);
                    if (!Available(device))
                        continue;
                    if (_gamepad.IsInstanceOfType(device))
                        _nextDevices.Add(device!);
                    else if (_keyboard.IsInstanceOfType(device))
                    {
                        hasKeyboard = true;
                        _nextDevices.Add(device!);
                    }
                }

                // With a single PlayerInput, physical keyboard shortcuts also work in a gamepad scheme.
                if (!hasKeyboard && _players.Count(null) == 1 && ReferenceEquals(_players.At(null, 0), player))
                {
                    var keyboard = _currentKeyboard(null);
                    if (Available(keyboard))
                        _nextDevices.Add(keyboard);
                }
            }
            else
                owner = null;

            var changed = !ReferenceEquals(owner, _owner) || settings.BindingRevision != _revision || DevicesChanged();
            if (changed)
            {
                _owner = owner;
                _revision = settings.BindingRevision;
                _devices.Clear();
                _devices.AddRange(_nextDevices);
                Resolve(settings.ZoomIn, _in
#if LUMALENS_DEV
                    , settings.Verbose.Value
#endif
                    );
                Resolve(settings.ZoomOut, _out
#if LUMALENS_DEV
                    , settings.Verbose.Value
#endif
                    );
                Resolve(settings.ResetPaths, _reset
#if LUMALENS_DEV
                    , settings.Verbose.Value
#endif
                    );
            }

            try
            {
                _conflicts?.Inspect(owner, changed, _in, _out, _reset);
            }
            catch (Exception error)
            {
                _conflicts = null;
                _log.LogWarning($"Native input overlap detection was disabled: {error.Message}");
            }
            return changed;
        }

#if LUMALENS_DEV
        private object? _captureKeyboard;
        private object? _captureKey;
        private string? _capturePath;
        private bool _captureHeld;

        internal bool CapturePressed(string path)
        {
            var keyboard = _currentKeyboard(null);
            if (!ReferenceEquals(keyboard, _captureKeyboard) || path != _capturePath)
            {
                _captureKeyboard = keyboard;
                _capturePath = path;
                _captureKey = Available(keyboard) && BindingPaths.Keyboard(path) ? _findControl(keyboard, path) : null;
                if (!_button.IsInstanceOfType(_captureKey))
                    _captureKey = null;
                _captureHeld = false;
            }

            var held = _captureKey != null && Available(keyboard) && _held(_captureKey);
            var pressed = held && !_captureHeld;
            _captureHeld = held;
            return pressed;
        }
#endif

        internal ZoomButtons Read()
        {
            var inButton = ReadAction(_in);
            var outButton = ReadAction(_out);
            var reset = ReadAction(_reset);
            return new ZoomButtons(inButton.held, outButton.held, inButton.pressed, outButton.pressed,
                reset.held, reset.pressed);
        }

        internal void Forget()
        {
            _owner = null;
            _devices.Clear();
            _nextDevices.Clear();
            _in.Clear();
            _out.Clear();
            _reset.Clear();
            _conflicts?.Forget();
        }

        private bool Available(object? device) => device != null && _deviceAdded(device) && _deviceEnabled(device);

        private bool DevicesChanged()
        {
            if (_devices.Count != _nextDevices.Count)
                return true;
            for (var i = 0; i < _devices.Count; i++)
            {
                if (!ReferenceEquals(_devices[i], _nextDevices[i]))
                    return true;
            }

            return false;
        }

        private void Resolve(string[] paths, List<object> controls
#if LUMALENS_DEV
            , bool verbose
#endif
            )
        {
            controls.Clear();
            foreach (var path in paths)
            {
                var hasDevice = false;
                var resolved = false;
                var layout = BindingPaths.Keyboard(path) ? _keyboard : _gamepad;
                foreach (var device in _devices)
                {
                    if (!layout.IsInstanceOfType(device))
                        continue;

                    hasDevice = true;
                    var control = _findControl(device, path);
                    if (control != null && _button.IsInstanceOfType(control))
                    {
                        resolved = true;
                        if (!controls.Contains(control))
                            controls.Add(control);
                    }
                }

                if (hasDevice && !resolved && _reportedUnresolved.Add(path))
                    _log.LogWarning($"'{path}' did not resolve to a button on the active {layout.Name} device.");
#if LUMALENS_DEV
                else if (resolved && verbose)
                    _log.LogInfo($"Resolved {path}.");
#endif
            }
        }

        private (bool held, bool pressed) ReadAction(List<object> controls)
        {
            var held = false;
            var pressed = false;
            foreach (var control in controls)
            {
                held |= _held(control);
                pressed |= _pressed(control);
            }

            return (held, pressed);
        }

        private static MethodInfo Require(Type owner, string name, Type? returns = null) =>
            MemberAccess.Getter(owner, name, returns) ?? throw new MissingMemberException(owner.FullName, name);

        private static ConflictCheck? DiscoverConflicts(ManualLogSource log, Type playerInput, Assembly assembly)
        {
            try
            {
                return new ConflictCheck(log, playerInput, assembly);
            }
            catch (Exception error)
            {
                log.LogWarning($"Native input overlap check unavailable: {error.Message}");
                return null;
            }
        }

        private sealed class ConflictCheck
        {
            private static readonly HashSet<string> UiMaps = ContextRules.Names(
                "UI, UserInterface, Menu, Menus, MenuNavigation, MenuControls, Interface, UI Controls");
            private static readonly HashSet<string> InteractionMaps = ContextRules.Names(
                "Dialog, Dialogue, Inventory, Blueprint, Placement, Pause, Fishing");
            private readonly Func<object?, object> _map;
            private readonly Func<object?, string> _mapName;
            private readonly Func<object?, string> _actionName;
            private readonly Func<object?, bool> _actionEnabled;
            private readonly MemberAccess.ReadOnlyItems _actions;
            private readonly MemberAccess.ReadOnlyItems _controls;
            private readonly ManualLogSource _log;
            private readonly HashSet<string> _reported = new HashSet<string>();
            private object? _lastMap;
            private float _lastCheck;

            internal ConflictCheck(ManualLogSource log, Type playerInput, Assembly assembly)
            {
                _log = log;
                var action = assembly.GetType("UnityEngine.InputSystem.InputAction", true)!;
                var map = assembly.GetType("UnityEngine.InputSystem.InputActionMap", true)!;

                _map = MemberAccess.Read<object>(Require(playerInput, "currentActionMap", map));
                _mapName = MemberAccess.Read<string>(Require(map, "name", typeof(string)));
                _actionName = MemberAccess.Read<string>(Require(action, "name", typeof(string)));
                _actionEnabled = MemberAccess.Read<bool>(Require(action, "enabled", typeof(bool)));
                _actions = new MemberAccess.ReadOnlyItems(Require(map, "actions"));
                _controls = new MemberAccess.ReadOnlyItems(Require(action, "controls"));
            }

            internal bool ActivitySafe { get; private set; }
            internal bool NativeOverlay { get; private set; }

            internal bool IsPresentationMap(object owner)
            {
                var map = _map(owner);
                if (map == null)
                    return false;
                var name = _mapName(map);
                return UiMaps.Contains(name) || InteractionMaps.Contains(name);
            }

            internal void Forget()
            {
                _lastMap = null;
                ActivitySafe = false;
                NativeOverlay = false;
            }

            internal void Inspect(object? owner, bool changed, List<object> zoomIn, List<object> zoomOut, List<object> reset)
            {
                var map = owner == null ? null : _map(owner);
                if (map == null)
                {
                    Forget();
                    return;
                }

                var now = Time.realtimeSinceStartup;
                if (!changed && ReferenceEquals(map, _lastMap) && now - _lastCheck < 1f)
                    return;

                _lastMap = map;
                _lastCheck = now;
                ActivitySafe = true;
                NativeOverlay = UiMaps.Contains(_mapName(map));
                var count = _actions.Count(map);
                for (var index = 0; index < count; index++)
                {
                    var action = _actions.At(map, index);
                    if (action == null || !_actionEnabled(action))
                        continue;

                    var controls = _controls.Count(action);
                    for (var buttonIndex = 0; buttonIndex < controls; buttonIndex++)
                    {
                        var control = _controls.At(action, buttonIndex);
                        if (control == null || !(zoomIn.Contains(control) || zoomOut.Contains(control) || reset.Contains(control)))
                            continue;

                        ActivitySafe = false;
                        var message = $"{_mapName(map)}/{_actionName(action)} uses {control}";
                        if (_reported.Add(message))
                            _log.LogWarning($"Zoom binding overlaps a native action: {message}. Change the Luma Lens binding if this conflicts in play.");
                    }
                }
            }
        }
    }
}
