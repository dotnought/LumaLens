using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using LumaLens.Core;

namespace LumaLens.Runtime
{
    internal sealed class OrbitContinuityPatches : IDisposable
    {
        private const string Id = Plugin.Id + ".continuity";
        private static OrbitContinuityPatches? _instance;
        private readonly Harmony _harmony = new Harmony(Id);
        private readonly GameCamera _camera;
        private readonly CameraRuntime _runtime;
        private readonly ManualLogSource _log;
        private readonly Dictionary<MethodBase, (FieldInfo? pitch, FieldInfo? yaw)> _reads =
            new Dictionary<MethodBase, (FieldInfo? pitch, FieldInfo? yaw)>();

        internal OrbitContinuityPatches(GameCamera camera, CameraRuntime runtime, ManualLogSource log)
        {
            _camera = camera;
            _runtime = runtime;
            _log = log;
        }

        internal void Install(MethodInfo update, MethodInfo? fixedUpdate, MethodInfo? control)
        {
            _instance = this;
            foreach (var root in new[] { update, fixedUpdate })
            {
                if (root != null && Patch(root, false, out var pitch, out var yaw, out var period))
                {
                    _runtime.ContinuityPitch |= pitch;
                    _runtime.ContinuityYaw |= yaw;
                    if (period > 0f)
                        _runtime.ContinuityYawPeriod = period;
                }
            }

            foreach (var trace in _camera.Type.GetMethods(MemberAccess.Instance))
            {
                if (!trace.IsGenericMethod && (trace.Name == "TraceCameraCollision" || trace.Name == "TraceVisibility"))
                    Patch(trace, true, out _, out _, out _);
            }

            if (control != null)
            {
                try
                {
                    _harmony.Patch(control, prefix: Hook(nameof(ObserveLook)));
                }
                catch (Exception error)
                {
                    _log.LogWarning($"Camera continuity could not observe native look input: {error.Message}");
                }
            }

            _log.LogInfo($"Camera continuity orbit reads: pitch={_runtime.ContinuityPitch}, yaw={_runtime.ContinuityYaw}.");
        }

        private bool Patch(MethodInfo method, bool trace, out bool pitch, out bool yaw, out float yawPeriod)
        {
            pitch = false;
            yaw = false;
            yawPeriod = 0f;
            try
            {
                var code = PatchProcessor.GetOriginalInstructions(method);
                pitch = (trace ? _runtime.ContinuityPitch : _runtime.PitchPatched) &&
                    OrbitReadPatch.CanRewrite(code, _camera.ManualPitch);
                yaw = (trace ? _runtime.ContinuityYaw : _camera.CanRestoreYaw) &&
                    OrbitReadPatch.CanRewrite(code, _camera.Yaw);
                if (yaw)
                    yawPeriod = OrbitReadPatch.YawPeriod(code, _camera.Yaw);
                if (!trace && !pitch && !yaw)
                    return false;

                _reads[method] = (pitch ? _camera.ManualPitch : null, yaw ? _camera.Yaw : null);
                _harmony.Patch(method, prefix: trace ? Hook(nameof(EnterTrace)) : null,
                    finalizer: trace ? Hook(nameof(ExitTrace)) : null, transpiler: pitch || yaw ? Hook(nameof(Transpile)) : null);
                return true;
            }
            catch (Exception error)
            {
                _log.LogWarning($"Camera continuity could not patch {method.Name}: {error.Message}");
                if (_reads.Remove(method))
                    _harmony.Unpatch(method, HarmonyPatchType.All, Id);
                return false;
            }
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(Find(name))
        {
            priority = Priority.Last,
            after = new[] { Plugin.Id, Plugin.Id + ".framing" }
        };

        private static MethodInfo Find(string name) =>
            typeof(OrbitContinuityPatches).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

        private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod) =>
            _instance != null && _instance._reads.TryGetValue(__originalMethod, out var reads)
                ? OrbitReadPatch.Rewrite(instructions, reads.pitch, Find(nameof(ReadPitch)), reads.yaw, Find(nameof(ReadYaw)))
                : instructions;

        private static float ReadPitch(object camera, float native) =>
            _instance?._runtime.ProjectManualPitch(camera, native) ?? native;

        private static float ReadYaw(object camera, float native) =>
            _instance?._runtime.ProjectYaw(camera, native) ?? native;

        private static void ObserveLook(object __instance, float __0, float __1) =>
            _instance?._runtime.ObserveNativeLook(__instance, __0, __1);

        private static void EnterTrace(object __instance, out bool __state) =>
            __state = _instance?._runtime.EnterContinuityTrace(__instance) == true;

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
