using System;
using BepInEx.Bootstrap;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class UiGuard
    {
        private const string ConfigurationManager = "com.bepis.bepinex.configurationmanager";
        private readonly Func<object?, object>? _eventSystem;
        private readonly Func<object?, GameObject>? _selectedObject;
        private readonly Type? _legacyInput = GameTypes.Exact("UnityEngine.UI", "UnityEngine.UI.InputField");
        private readonly Type? _tmpInput = GameTypes.Exact("Unity.TextMeshPro", "TMPro.TMP_InputField");
        private readonly Func<object?, bool>? _legacyFocused;
        private readonly Func<object?, bool>? _tmpFocused;
        private GameObject? _lastSelection;
        private Component? _legacyField;
        private Component? _tmpField;
        private BaseUnityPluginCache _manager;

        internal UiGuard()
        {
            var eventSystem = GameTypes.Exact("UnityEngine.UI", "UnityEngine.EventSystems.EventSystem");
            var current = MemberAccess.Getter(eventSystem, "current", eventSystem);
            var selection = MemberAccess.Getter(eventSystem, "currentSelectedGameObject", typeof(GameObject));
            if (current?.IsStatic == true && selection != null && !selection.IsStatic)
            {
                _eventSystem = MemberAccess.Read<object>(current);
                _selectedObject = MemberAccess.Read<GameObject>(selection);
            }

            _legacyFocused = Focus(_legacyInput);
            _tmpFocused = Focus(_tmpInput);
        }

        internal bool UiHasInput()
        {
            if (Time.timeScale <= 0f || ConfigManagerOpen())
                return true;

            var eventSystem = _eventSystem?.Invoke(null);
            var selected = GameCamera.Alive(eventSystem) ? _selectedObject?.Invoke(eventSystem) : null;
            if (selected != _lastSelection)
            {
                _lastSelection = selected;
                _legacyField = selected != null && _legacyInput != null ? selected.GetComponentInParent(_legacyInput) : null;
                _tmpField = selected != null && _tmpInput != null ? selected.GetComponentInParent(_tmpInput) : null;
            }

            return (_legacyField != null && _legacyFocused?.Invoke(_legacyField) == true) ||
                (_tmpField != null && _tmpFocused?.Invoke(_tmpField) == true);
        }

        private bool ConfigManagerOpen()
        {
            if (!_manager.Found && Chainloader.PluginInfos.TryGetValue(ConfigurationManager, out var plugin) &&
                plugin.Instance != null)
            {
                var getter = MemberAccess.Getter(plugin.Instance.GetType(), "DisplayingWindow", typeof(bool));
                _manager = new BaseUnityPluginCache(plugin.Instance, getter == null ? null : MemberAccess.Read<bool>(getter));
            }

            return _manager.Instance != null && _manager.Visible?.Invoke(_manager.Instance) == true;
        }

        private static Func<object?, bool>? Focus(Type? inputType)
        {
            var getter = MemberAccess.Getter(inputType, "isFocused", typeof(bool));
            return getter == null ? null : MemberAccess.Read<bool>(getter);
        }

        private readonly struct BaseUnityPluginCache
        {
            internal BaseUnityPluginCache(Behaviour instance, Func<object?, bool>? visible)
            {
                Instance = instance;
                Visible = visible;
            }

            internal Behaviour? Instance { get; }
            internal Func<object?, bool>? Visible { get; }
            internal bool Found => Instance != null;
        }
    }
}
