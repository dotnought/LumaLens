using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class CameraPatches : IDisposable
    {
        private static CameraPatches? _instance;
        private readonly Harmony _harmony;
        private readonly GameCamera _camera;
        private readonly CameraRuntime _runtime;
        private readonly ManualLogSource _log;
        private TrackingOriginPatches? _framing;
        private readonly Dictionary<MethodBase, Rewrite> _plans = new Dictionary<MethodBase, Rewrite>();
        private int _verticalArgument = -1;

        internal CameraPatches(GameCamera camera, CameraRuntime runtime, ManualLogSource log)
        {
            _camera = camera;
            _runtime = runtime;
            _log = log;
            _harmony = new Harmony(Plugin.Id);
        }

        internal void Install(bool inputAvailable)
        {
            _log.LogInfo($"Harmony runtime: {typeof(Harmony).Assembly.GetName().FullName}.");
            if (!_camera.CanIdentifyPlayer)
            {
                _log.LogWarning("Camera target, local ownership, context, or tracking mode could not be identified. Zoom and pitch are inactive.");
                return;
            }

            var candidates = new[]
            {
                Inspect("Update", Anchor.Update, Type.EmptyTypes),
                Inspect("FixedUpdate", Anchor.Other, Type.EmptyTypes),
                Inspect("DoControl", Anchor.Other, new[] { typeof(float), typeof(float), typeof(bool) }),
                Inspect("TraceCameraCollision", Anchor.None, Type.EmptyTypes),
                Inspect("TraceVisibility", Anchor.None, Type.EmptyTypes)
            };

            bool zoom = inputAvailable && candidates[0] != null;
            var authority = _camera.CanReadNativePitch && candidates[0]?.Terrain == true &&
                candidates[0]?.SkipTerrain == true && candidates[1]?.SkipTerrain == true;
            bool pitch = authority && _camera.CanExpandPitch && candidates[2]?.Min == true && candidates[2]?.Max == true;
            if (!authority)
                _log.LogWarning("Could not verify both native terrain update paths and the orbit calculation. Player pitch authority and expanded pitch are inactive.");
            if (candidates[2] is Rewrite control && (!control.Min || !control.Max))
                _log.LogWarning($"DoControl pitch reads validated: m_minPitch={control.Min}, m_maxPitch={control.Max}.");

            if (pitch && candidates[2] is Rewrite input)
            {
                _verticalArgument = FindVerticalArgument(input);
                _log.LogInfo(_verticalArgument >= 0
                    ? $"Expanded pitch will preserve the previous vertical input direction (native argument {_verticalArgument + 1})."
                    : "Could not prove the native vertical control argument. Expanded pitch will use native input direction.");
            }

            _instance = this;
            foreach (var candidate in candidates)
            {
                if (candidate == null)
                    continue;

                var plan = candidate;
                plan.Distance &= zoom;
                plan.Min &= pitch;
                plan.Max &= pitch;
                plan.Terrain &= authority;
                plan.SkipTerrain &= authority;
                plan.OrbitPitch &= authority;
                plan.OrbitYaw &= _camera.CanRestoreYaw;
                if (plan.Anchor == Anchor.None && !plan.Rewrites)
                    continue;

                _plans.Add(plan.Method, plan);
                try
                {
                    var prefix = plan.Anchor == Anchor.None ? null
                        : Hook(plan.Method.Name switch
                        {
                            "Update" => nameof(EnterUpdate),
                            "FixedUpdate" => nameof(EnterFixedUpdate),
                            _ => nameof(EnterControl)
                        });
                    var finalizer = plan.Anchor == Anchor.None ? null :
                        Hook(plan.Method.Name switch
                        {
                            "Update" => nameof(ExitUpdate),
#if LUMALENS_DEV
                            "DoControl" => nameof(ExitControl),
#endif
                            _ => nameof(Exit)
                        });
                    var transpiler = plan.Rewrites ? Hook(nameof(Transpile)) : null;

                    _harmony.Patch(plan.Method, prefix: prefix, transpiler: transpiler, finalizer: finalizer);
                    plan.Installed = true;
                    AcceptOrbit(plan);
                }
                catch (Exception error)
                {
                    _log.LogWarning($"Could not integrate camera method {plan.Method.Name}: {error.Message}");
                    _harmony.Unpatch(plan.Method, HarmonyPatchType.All, Plugin.Id);
                }
            }

            // Some builds put the rotation reads in instance helpers reached by the native view or trace methods.
            var roots = Array.FindAll(candidates, plan => plan != null && plan.Method.Name != "DoControl");
            foreach (var root in roots)
            {
                foreach (var instruction in root!.Original)
                {
                    if ((instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt) ||
                        !(instruction.operand is MethodInfo helper) || helper.DeclaringType != _camera.Type ||
                        helper.IsStatic || helper.ContainsGenericParameters || _plans.ContainsKey(helper) ||
                        Array.Exists(roots, candidate => candidate!.Method == helper) ||
                        (candidates[2]?.Method == helper) || helper.Name == "SnapToTarget" || helper.Name == "SetFollow")
                        continue;

                    PatchOrbitHelper(helper, authority);
                }
            }

            var updateHook = candidates[0]?.Installed == true;
            var distanceHooks = new List<string>();
            foreach (var plan in _plans.Values)
            {
                if (plan.Installed && plan.Distance)
                    distanceHooks.Add(plan.Method.Name);
            }

            _runtime.ZoomPatched = updateHook && distanceHooks.Count > 0;
            _runtime.TerrainPatched = authority && updateHook && candidates[1]?.Installed == true;
            _runtime.PitchPatched = _runtime.TerrainPatched && candidates[2]?.Installed == true && pitch;
            _runtime.ObstructionPatched = _runtime.TerrainPatched && candidates[0]?.Placement == true;
            _log.LogInfo($"Camera continuity orbit reads: pitch={_runtime.ContinuityPitch}, yaw={_runtime.ContinuityYaw}.");
#if LUMALENS_DEV
            ReportNativeWriters();
#endif
            _log.LogInfo($"Zoom: {(_runtime.ZoomPatched ? string.Join(", ", distanceHooks) : "inactive; native distance read or paired input unavailable")}. " +
                $"Pitch: {(_runtime.PitchPatched ? "native DoControl bounds extended" : "inactive; validated native bounds unavailable")}. " +
                $"Gameplay terrain: {(_runtime.TerrainPatched ? "manual pitch; native accumulator suspended" : "native correction")}. " +
                $"Distance obstruction hook: {(_runtime.ObstructionPatched ? "verified before native culling" : "unavailable")}.");
            if (updateHook && !_runtime.ObstructionPatched)
                _log.LogWarning("Could not verify gameplay pose placement and terrain ownership. Distance obstruction avoidance is inactive.");

            if (!updateHook)
            {
                _log.LogWarning("Adaptive framing is inactive because the native camera update hook is unavailable.");
                return;
            }

            try
            {
                _framing = new TrackingOriginPatches(_camera.Type, _runtime, _log);
                _runtime.FramingPatched = _framing.Install(candidates[0]?.Method,
                    candidates[1]?.Installed == true ? candidates[1]?.Method : null);
            }
            catch (Exception error)
            {
                _framing?.Dispose();
                _log.LogWarning($"Adaptive framing could not inspect the native camera position: {error.Message}");
            }
        }

        public void Dispose()
        {
            _framing?.Dispose();
            _harmony.UnpatchSelf();
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }

        private Rewrite? Inspect(string name, Anchor anchor, Type[] parameters)
        {
            // Trace methods have varied return types. Their argument list and exact field reads are the contract.
            var method = MemberAccess.Method(_camera.Type, name, anchor == Anchor.None ? null : typeof(void), parameters);
            if (method == null)
            {
                if (name == "Update" || name == "DoControl")
                    _log.LogWarning($"Could not find the expected {name}({string.Join(", ", Array.ConvertAll(parameters, type => type.Name))}) camera method.");
                return null;
            }

            try
            {
                var original = PatchProcessor.GetOriginalInstructions(method);
                var manualClamp = name == "DoControl" && ManualClampIndex(original) >= 0;
                var plan = new Rewrite(method, anchor, original)
                {
                    Distance = HasRead(original, _camera.Distance) && !HasWriteOrAddress(original, _camera.Distance),
                    Min = manualClamp,
                    Max = manualClamp,
                    Terrain = anchor == Anchor.Update && TerrainIndex(original, _camera) >= 0,
                    SkipTerrain = anchor == Anchor.Update ? TerrainJoin(original) >= 0 :
                        name == "FixedUpdate" && FixedTerrainSite(original),
                    Placement = anchor == Anchor.Update && PlacementIndex(original) >= 0
                };

                if (name != "DoControl")
                    InspectOrbit(plan);

                if (HasRead(original, _camera.Distance) && !plan.Distance)
                    _log.LogWarning($"{name} writes or takes the address of m_distance. Its distance reads remain vanilla.");

                return plan;
            }
            catch (Exception error)
            {
                _log.LogWarning($"Could not inspect camera method {name}: {error.Message}");
                return null;
            }
        }

        private readonly HashSet<MethodInfo> _orbitHelpers = new HashSet<MethodInfo>();

        private void PatchOrbitHelper(MethodInfo method, bool pitch)
        {
            if (!_orbitHelpers.Add(method))
                return;

            try
            {
                if (method.GetMethodBody() == null)
                    return;

                var plan = new Rewrite(method, Anchor.None, PatchProcessor.GetOriginalInstructions(method));
                InspectOrbit(plan, logMissing: false);
                plan.OrbitPitch &= pitch;
                plan.OrbitYaw &= _camera.CanRestoreYaw;
                if (!plan.Rewrites)
                    return;

                _plans.Add(method, plan);
                _harmony.Patch(method, transpiler: Hook(nameof(Transpile)));
                AcceptOrbit(plan);
            }
            catch (Exception error)
            {
                _log.LogWarning($"Camera orbit helper {method.Name} unavailable: {error.Message}");
                if (_plans.Remove(method))
                    _harmony.Unpatch(method, HarmonyPatchType.All, Plugin.Id);
            }
        }

        private void InspectOrbit(Rewrite plan, bool logMissing = true)
        {
            plan.OrbitPitch = InspectOrbitField(plan, "pitch", "m_pitch", _camera.ManualPitch, logMissing);
            plan.OrbitYaw = InspectOrbitField(plan, "yaw", "m_axisRotation", _camera.Yaw, logMissing);
        }

        private bool InspectOrbitField(Rewrite plan, string name, string fieldName, FieldInfo? field, bool logMissing)
        {
            var accepted = OrbitReadPatch.Count(plan.Original, field, out var reads, out var writes);
#if LUMALENS_DEV
            if (logMissing || reads != 0 || writes != 0)
            {
                var actual = _camera.Type.GetField(fieldName, MemberAccess.Instance)?.FieldType.Name ?? "missing";
                _log.LogInfo($"Orbit probe {plan.Method.Name} {name} ({actual}): {accepted} accepted reads of {reads}, " +
                    $"{writes} writes or address loads. Mixed methods require a render tail that cannot branch back to the mutation.");
            }

#endif
            return accepted > 0;
        }

        private void AcceptOrbit(Rewrite plan)
        {
            _runtime.ContinuityPitch |= plan.OrbitPitch;
            _runtime.ContinuityYaw |= plan.OrbitYaw;
            if (plan.OrbitYaw)
            {
                var period = OrbitReadPatch.YawPeriod(plan.Original, _camera.Yaw);
                if (period > 0f)
                    _runtime.ContinuityYawPeriod = period;
            }
        }

#if LUMALENS_DEV
        private void ReportNativeWriters()
        {
            var names = new HashSet<string> { "m_trackingTarget", "m_angle", "m_pitch", "m_pitch_traced", "m_axisRotation", "m_distance" };
            foreach (var method in _camera.Type.GetMethods(MemberAccess.Instance))
            {
                if (method.Name != "SetFollow" && method.Name != "SnapToTarget" &&
                    method.Name != "CameraZoomUpdated" && method.Name != "UpdatePerLevelCameraState" &&
                    method.Name != "OnLevelChanged" && method.Name != "ResetPitch" &&
                    method.Name != "set_OverrideTrackingTarget" && method.Name != "SetHeading")
                    continue;
                try
                {
                    var touched = new HashSet<string>();
                    foreach (var instruction in PatchProcessor.GetOriginalInstructions(method))
                        if ((instruction.opcode == OpCodes.Stfld || instruction.opcode == OpCodes.Ldflda) &&
                            instruction.operand is FieldInfo field && names.Contains(field.Name))
                            touched.Add(field.Name);
                    _log.LogInfo($"Native {method.Name} direct camera writes/address loads: " +
                        (touched.Count != 0 ? string.Join(", ", touched) : "none observed"));
                    _harmony.Patch(method, prefix: Hook(nameof(BeforeBoundary)), postfix: Hook(nameof(AfterBoundary)));
                }
                catch (Exception error)
                {
                    _log.LogInfo($"Could not inspect native {method.Name}: {error.Message}");
                }
            }
        }

        private static void BeforeBoundary(object __instance, MethodBase __originalMethod) =>
            _instance?._runtime.RecordBoundary(__instance, __originalMethod.Name, before: true);

        private static void AfterBoundary(object __instance, MethodBase __originalMethod) =>
            _instance?._runtime.RecordBoundary(__instance, __originalMethod.Name, before: false);

        private static Exception? ExitControl(object __instance, Exception? __exception, bool __state)
        {
            _instance?._runtime.RecordControlEnd(__instance);
            return Exit(__exception, __state);
        }

#endif
        private static HarmonyMethod Hook(string name) => new HarmonyMethod(GetHook(name));

        private static MethodInfo GetHook(string name) =>
            typeof(CameraPatches).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;

        private static void EnterUpdate(object __instance, out bool __state) =>
            __state = _instance?._runtime.Enter(__instance, true, "TopDownTrackingCamera.Update") == true;

        private static void EnterFixedUpdate(object __instance, out bool __state) =>
            __state = _instance?._runtime.Enter(__instance, false, "TopDownTrackingCamera.FixedUpdate") == true;

        private static void EnterControl(object __instance, ref float __0, ref float __1, out bool __state)
        {
            var patch = _instance;
            __state = patch?._runtime.Enter(__instance, false, "TopDownTrackingCamera.DoControl") == true;
            if (patch == null)
                return;
            patch._runtime.OnNativeControl(__instance, __0, __1);
#if LUMALENS_DEV
            patch._runtime.RecordControl(__instance, __0, __1);
#endif
            if (!patch._runtime.UsesExpandedControl(__instance))
                return;
            if (patch._verticalArgument == 0)
                __0 = -__0;
            else if (patch._verticalArgument == 1)
                __1 = -__1;
        }

        private static Exception? ExitUpdate(object __instance, Exception? __exception, bool __state)
        {
            _instance?._runtime.Exit(__state, __exception == null);
#if LUMALENS_DEV
            if (__exception == null)
                _instance?._runtime.InspectNativeUpdate(__instance);
#endif
            return __exception;
        }

        private static Exception? Exit(Exception? __exception, bool __state)
        {
            _instance?._runtime.Exit(__state, __exception == null);
            return __exception;
        }

        private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var patch = _instance;
            if (patch == null || !patch._plans.TryGetValue(__originalMethod, out var plan))
                return instructions;

            var original = new List<CodeInstruction>(instructions);
            var result = new List<CodeInstruction>(original.Count);
            var terrain = plan.Terrain ? TerrainIndex(original, patch._camera) : -1;
            var clamp = plan.Min || plan.Max ? patch.ManualClampIndex(original) : -1;
            var skipJoin = plan.SkipTerrain && plan.Anchor == Anchor.Update ? patch.TerrainJoin(original) : -1;
            var fixedGate = plan.SkipTerrain && plan.Anchor != Anchor.Update && patch.FixedTerrainSite(original);
            var placement = plan.Placement ? PlacementIndex(original) : -1;
            var distanceReads = 0;
            var lowerReads = 0;
            var upperReads = 0;

            for (var index = 0; index < original.Count; index++)
            {
                var instruction = original[index];
                if (index == 0 && skipJoin >= 0)
                {
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Ldarg_0)));
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(OwnsGameplayOrbit))));
                    result.Add(new CodeInstruction(OpCodes.Brtrue, original[skipJoin - 5].operand));
                }
                if (index == 1 && fixedGate)
                {
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(AllowNativeTrace))));
                    continue;
                }
                if (index == placement)
                {
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Ldarg_0)));
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(PlaceCamera))));
                    continue;
                }
                if (index == terrain)
                {
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(EffectiveTerrainPitch))));
                    continue;
                }

                if (plan.Distance && SafeRead(original, index, patch._camera.Distance))
                {
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Dup)));
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(Distance))));
                    distanceReads++;
                }
                else if (clamp >= 0 && ((plan.Min && index == clamp - 4) || (plan.Max && index == clamp - 2)))
                {
                    var lower = Equals(instruction.operand, patch._camera.MinPitch);
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Dup)));
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(lower ? nameof(LowerPitch) : nameof(UpperPitch))));
                    if (lower)
                        lowerReads++;
                    else
                        upperReads++;
                }
                else
                    result.Add(instruction);
            }

            if ((plan.Distance && distanceReads == 0) || (plan.Min && lowerReads == 0) ||
                (plan.Max && upperReads == 0) || (plan.Terrain && terrain < 0) ||
                (plan.SkipTerrain && skipJoin < 0 && !fixedGate) || (plan.Placement && placement < 0))
                throw new InvalidOperationException("A validated camera instruction was changed by another transpiler.");

            return plan.OrbitPitch || plan.OrbitYaw
                ? OrbitReadPatch.Rewrite(result, plan.OrbitPitch ? patch._camera.ManualPitch : null, GetHook(nameof(ProjectPitch)),
                    plan.OrbitYaw ? patch._camera.Yaw : null, GetHook(nameof(ProjectYaw)))
                : result;

        }

        private static CodeInstruction MoveMetadata(CodeInstruction original, CodeInstruction first)
        {
            first.labels.AddRange(original.labels);
            original.labels.Clear();
            return first;
        }

        private static bool HasRead(List<CodeInstruction> code, FieldInfo? field)
        {
            for (var index = 0; index < code.Count; index++)
            {
                if (SafeRead(code, index, field))
                    return true;
            }

            return false;
        }

        private static bool SafeRead(List<CodeInstruction> code, int index, FieldInfo? field) =>
            field != null && code[index].opcode == OpCodes.Ldfld && Equals(code[index].operand, field) &&
            code[index].blocks.Count == 0 &&
            index > 0 && code[index - 1].opcode == OpCodes.Ldarg_0;

        private static bool HasWriteOrAddress(List<CodeInstruction> code, FieldInfo? field)
        {
            foreach (var instruction in code)
            {
                if (Equals(instruction.operand, field) &&
                    (instruction.opcode == OpCodes.Stfld || instruction.opcode == OpCodes.Ldflda))
                    return true;
            }

            return false;
        }

        private int ManualClampIndex(List<CodeInstruction> code)
        {
            for (var i = 8; i < code.Count; i++)
                if (Store(code[i], _camera.ManualPitch) && SafeRead(code, i - 6, _camera.ManualPitch) &&
                    SafeRead(code, i - 4, _camera.MinPitch) && SafeRead(code, i - 2, _camera.MaxPitch) &&
                    IsCall(code[i - 1], "Unity.Mathematics.math", "clamp"))
                    return i;
            return -1;
        }

        private int TerrainJoin(List<CodeInstruction> code)
        {
            if (code.Count < 10 || !SafeRead(code, 1, _camera.HeightCorrection) ||
                (code[2].opcode != OpCodes.Brfalse && code[2].opcode != OpCodes.Brfalse_S) ||
                !(code[2].operand is Label fallback))
                return -1;

            var start = code.FindIndex(3, instruction => instruction.labels.Contains(fallback));
            if (start < 9 || start + 4 >= code.Count ||
                (code[start - 1].opcode != OpCodes.Br && code[start - 1].opcode != OpCodes.Br_S) ||
                !(code[start - 1].operand is Label join) || !code[start + 4].labels.Contains(join) ||
                code[start].opcode != OpCodes.Ldarg_0 || !SafeRead(code, start + 2, _camera.MinPitch) ||
                !Store(code[start + 3], _camera.TracedPitch) || !Store(code[start - 2], _camera.TracedPitch) ||
                !IsCall(code[start - 3], "UnityEngine.Mathf", "Min") ||
                !SafeRead(code, start - 4, _camera.MaxVisibilityShift))
                return -1;

            var tracedWrites = 0;
            var smoothWrites = 0;
            for (var i = 3; i < start - 1; i++)
            {
                var instruction = code[i];
                if (instruction.blocks.Count > 0 || instruction.opcode.FlowControl == FlowControl.Branch ||
                    instruction.opcode.FlowControl == FlowControl.Cond_Branch)
                    return -1;
                if (Store(instruction, _camera.TracedPitch))
                    tracedWrites++;
                else if (Store(instruction, _camera.SmoothedVisibilityShift))
                    smoothWrites++;
                else if (instruction.opcode == OpCodes.Stfld)
                    return -1;
            }
            return tracedWrites == 2 && smoothWrites == 1 ? start + 4 : -1;
        }

        private bool FixedTerrainSite(List<CodeInstruction> code) =>
            code.Count == 8 && SafeRead(code, 1, _camera.HeightCorrection) &&
            (code[2].opcode == OpCodes.Brfalse || code[2].opcode == OpCodes.Brfalse_S) &&
            code[2].operand is Label end && code[7].labels.Contains(end) &&
            code[3].opcode == OpCodes.Ldarg_0 && code[4].opcode == OpCodes.Ldarg_0 &&
            IsCall(code[5], _camera.Type.FullName!, "TraceCameraCollision") &&
            Store(code[6], _camera.VisibilityShift) && code[7].opcode == OpCodes.Ret;

        private static int PlacementIndex(List<CodeInstruction> code)
        {
            for (var i = 1; i + 8 < code.Count; i++)
            {
                if (!IsCall(code[i], "UnityEngine.Transform", "LookAt") ||
                    code[i].operand is not MethodInfo method || method.GetParameters().Length != 2 ||
                    method.GetParameters()[0].ParameterType != typeof(Vector3) ||
                    method.GetParameters()[1].ParameterType != typeof(Vector3) ||
                    !IsCall(code[i - 1], "UnityEngine.Vector3", "get_up"))
                    continue;
                var position = code.FindLastIndex(i - 1, Math.Min(i, 24),
                    instruction => IsCall(instruction, "UnityEngine.Transform", "set_position"));
                var culling = code.FindIndex(i + 1, 8,
                    instruction => IsCall(instruction, "CustomInstancingManager", "SetCameraCullingData"));
                if (position >= 0 && culling >= 0)
                    return i;
            }
            return -1;
        }

        private static bool IsCall(CodeInstruction instruction, string owner, string name) =>
            (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
            instruction.operand is MethodInfo method && method.DeclaringType?.FullName == owner && method.Name == name;

        private static bool Store(CodeInstruction instruction, FieldInfo? field) =>
            field != null && instruction.opcode == OpCodes.Stfld && Equals(instruction.operand, field);

        private static int TerrainIndex(List<CodeInstruction> code, GameCamera camera)
        {
            var match = -1;
            for (var index = 6; index + 2 < code.Count; index++)
            {
                var call = code[index];
                if (call.opcode != OpCodes.Call || !IsFloatMaximum(call.operand) || call.blocks.Count != 0 ||
                    !SafeRead(code, index - 5, camera.BasePitch) || code[index + 1].opcode != OpCodes.Add ||
                    !(code[index + 2].operand is MethodInfo radians) || radians.Name != "radians" ||
                    radians.DeclaringType?.FullName != "Unity.Mathematics.math")
                    continue;

                var manualFirst = SafeRead(code, index - 3, camera.ManualPitch) && SafeRead(code, index - 1, camera.TracedPitch);
                var tracedFirst = SafeRead(code, index - 3, camera.TracedPitch) && SafeRead(code, index - 1, camera.ManualPitch);
                if (!manualFirst && !tracedFirst)
                    continue;

                if (match >= 0)
                    return -1;
                match = index;
            }

            return match;
        }

        private static bool IsFloatMaximum(object operand)
        {
            if (!(operand is MethodInfo method) || !method.IsStatic || method.ReturnType != typeof(float))
                return false;
            var owner = method.DeclaringType?.FullName;
            if (!((method.Name == "Max" && (owner == "UnityEngine.Mathf" || owner == "System.Math")) ||
                (method.Name == "max" && owner == "Unity.Mathematics.math")))
                return false;
            var args = method.GetParameters();
            return args.Length == 2 && args[0].ParameterType == typeof(float) && args[1].ParameterType == typeof(float);
        }

        private int FindVerticalArgument(Rewrite control)
        {
            var code = control.Original;
            for (var index = 6; index < code.Count; index++)
            {
                var store = code[index];
                if (store.opcode != OpCodes.Stfld || !Equals(store.operand, _camera.ManualPitch) ||
                    !SafeRead(code, index - 5, _camera.ManualPitch) ||
                    code[index - 2].opcode != OpCodes.Mul ||
                    (code[index - 1].opcode != OpCodes.Sub && code[index - 1].opcode != OpCodes.Add))
                    continue;

                var argument = code[index - 4].opcode;
                if (argument == OpCodes.Ldarg_1)
                    return 0;
                if (argument == OpCodes.Ldarg_2)
                    return 1;
            }
            return -1;
        }

        private static float ProjectPitch(object camera, float original) => _instance?._runtime.ProjectPitch(camera, original) ?? original;
        private static float ProjectYaw(object camera, float original) => _instance?._runtime.ProjectYaw(camera, original) ?? original;
        private static float Distance(object camera, float original) => _instance?._runtime.Distance(camera, original) ?? original;
        private static float LowerPitch(object camera, float original) => _instance?._runtime.PitchLimit(camera, original, true) ?? original;
        private static float UpperPitch(object camera, float original) => _instance?._runtime.PitchLimit(camera, original, false) ?? original;
        private static float EffectiveTerrainPitch(float native, object camera) =>
            _instance?._runtime.EffectiveTerrainPitch(native, camera) ?? native;

        private static bool OwnsGameplayOrbit(object camera) => _instance?._runtime.OwnsGameplayOrbit(camera) == true;

        private static bool AllowNativeTrace(bool native, object camera) => native && !OwnsGameplayOrbit(camera);

        private static void PlaceCamera(Transform transform, Vector3 pivot, Vector3 up, object camera)
        {
            transform.LookAt(pivot, up);
            _instance?._runtime.ResolveObstruction(camera, transform, pivot);
        }

        private enum Anchor { None, Update, Other }

        private sealed class Rewrite
        {
            internal Rewrite(MethodInfo method, Anchor anchor, List<CodeInstruction> original)
            {
                Method = method;
                Anchor = anchor;
                Original = original;
            }

            internal MethodInfo Method { get; }
            internal Anchor Anchor { get; }
            internal bool Distance { get; set; }
            internal bool Min { get; set; }
            internal bool Max { get; set; }
            internal bool Terrain { get; set; }
            internal bool SkipTerrain { get; set; }
            internal bool Placement { get; set; }
            internal bool Installed { get; set; }
            internal List<CodeInstruction> Original { get; }
            internal bool OrbitPitch { get; set; }
            internal bool OrbitYaw { get; set; }
            internal bool Rewrites => Distance || Min || Max || Terrain || SkipTerrain || Placement || OrbitPitch || OrbitYaw;
        }
    }
}
