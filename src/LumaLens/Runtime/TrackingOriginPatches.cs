using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class TrackingOriginPatches : IDisposable
    {
        private const string Id = Plugin.Id + ".framing";
        private static TrackingOriginPatches? _instance;
        private static readonly MethodInfo PositionGetter = MemberAccess.Getter(typeof(Transform), nameof(Transform.position))!;
        private readonly Harmony _harmony = new Harmony(Id);
        private readonly CameraRuntime _runtime;
        private readonly ManualLogSource _log;
        private readonly Type _cameraType;
        private readonly FieldInfo? _trackingTarget;
        private readonly MethodInfo? _trackingGetter;
        private readonly FieldInfo? _focus;
        private readonly Dictionary<MethodInfo, List<CodeInstruction>> _inspected =
            new Dictionary<MethodInfo, List<CodeInstruction>>();
        private readonly HashSet<MethodInfo> _readers = new HashSet<MethodInfo>();
        private readonly HashSet<MethodInfo> _traceScopes = new HashSet<MethodInfo>();

        internal TrackingOriginPatches(Type cameraType, CameraRuntime runtime, ManualLogSource log)
        {
            _cameraType = cameraType;
            _runtime = runtime;
            _log = log;
            _trackingTarget = cameraType.GetField("m_trackingTarget", MemberAccess.Instance);
            _trackingGetter = MemberAccess.Getter(cameraType, "TrackingTarget");
            _focus = cameraType.GetField("m_focusSmooth", MemberAccess.Instance);
        }

        internal bool Install(MethodInfo? update, MethodInfo? fixedUpdate)
        {
            var viewReader = AddPositionReaders(update);
            viewReader |= AddPositionReaders(fixedUpdate);
            if (!viewReader)
            {
                _log.LogWarning("Adaptive framing is inactive because no supported tracking-position read was found in the native camera update.");
                return false;
            }

            foreach (var trace in _cameraType.GetMethods(MemberAccess.Instance))
            {
                if ((trace.Name == "TraceCameraCollision" || trace.Name == "TraceVisibility") &&
                    !trace.IsGenericMethod && AddPositionReaders(trace))
                    _traceScopes.Add(trace);
            }

            _instance = this;
            var methods = new HashSet<MethodInfo>(_readers);
            methods.UnionWith(_traceScopes);
            try
            {
                foreach (var method in methods)
                {
                    var trace = _traceScopes.Contains(method);
                    _harmony.Patch(method, prefix: trace ? new HarmonyMethod(Hook(nameof(EnterTrace))) : null,
                        transpiler: _readers.Contains(method) ? new HarmonyMethod(Hook(nameof(Transpile))) : null,
                        finalizer: trace ? new HarmonyMethod(Hook(nameof(ExitTrace))) : null);
                }
                _log.LogInfo($"Adaptive framing will feed the native camera tracking position in {string.Join(", ", _readers.Select(reader => reader.Name))}.");
                return true;
            }
            catch (Exception error)
            {
                Dispose();
                _log.LogWarning($"Adaptive framing could not install its native position hooks: {error.Message}");
                return false;
            }
        }

        private bool AddPositionReaders(MethodInfo? root, int helperDepth = 2, bool passesTrackingPosition = false)
        {
            if (root == null)
                return false;

            var instructions = Inspect(root);
            var cameraOrigin = UsesTrackingOrigin(instructions);
            var found = (cameraOrigin || passesTrackingPosition) && PositionReadPatch.HasRead(instructions, PositionGetter);
            if (found)
                _readers.Add(root);
            if (helperDepth == 0)
                return found;

            // The native update may delegate its focus read to a private camera helper.
            foreach (var instruction in instructions)
            {
                if ((instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt) ||
                    !(instruction.operand is MethodInfo helper) || helper == root || helper.IsStatic ||
                    helper.DeclaringType != _cameraType || helper.IsGenericMethod || helper.IsSpecialName ||
                    helper.Name == "Update" || helper.Name == "FixedUpdate" || helper.Name == "SnapToTarget" ||
                    helper.Name == "TraceCameraCollision" || helper.Name == "TraceVisibility")
                    continue;

                var returnsPosition = helper.ReturnType == typeof(Vector3) || helper.ReturnType.FullName == "Unity.Mathematics.float3";
                found |= AddPositionReaders(helper, helperDepth - 1, (cameraOrigin || passesTrackingPosition) && returnsPosition);
            }

            return found;
        }

        private List<CodeInstruction> Inspect(MethodInfo method)
        {
            if (_inspected.TryGetValue(method, out var instructions))
                return instructions;

            instructions = method.GetMethodBody() == null
                ? new List<CodeInstruction>()
                : PatchProcessor.GetOriginalInstructions(method);
            _inspected.Add(method, instructions);
            return instructions;
        }

        private bool UsesTrackingOrigin(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if ((instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, _trackingTarget)) ||
                    ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                        Equals(instruction.operand, _trackingGetter)) ||
                    ((instruction.opcode == OpCodes.Stfld || instruction.opcode == OpCodes.Ldflda) &&
                        Equals(instruction.operand, _focus)))
                    return true;
            }

            return false;
        }

        private static MethodInfo Hook(string name) =>
            typeof(TrackingOriginPatches).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

        private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions) =>
            PositionReadPatch.Rewrite(instructions, PositionGetter, Hook(nameof(Adjust)));

        private static Vector3 Adjust(Transform source, Vector3 position, object camera) =>
            _instance?._runtime.TrackingPosition(source, position, camera) ?? position;

        private static void EnterTrace(object __instance, out bool __state) =>
            __state = _instance?._runtime.EnterFramingTrace(__instance) == true;

        private static Exception? ExitTrace(Exception? __exception, bool __state)
        {
            _instance?._runtime.Exit(__state, __exception == null);
            return __exception;
        }

        public void Dispose()
        {
            if (ReferenceEquals(_instance, this))
            {
                _harmony.UnpatchSelf();
                _instance = null;
            }
        }
    }
}
