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
        private OrbitContinuityPatches? _continuity;
        private readonly Dictionary<MethodBase, Rewrite> _plans = new Dictionary<MethodBase, Rewrite>();
        private static readonly MethodInfo NativeMax = typeof(Mathf).GetMethod(nameof(Mathf.Max),
            new[] { typeof(float), typeof(float) })!;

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
            bool pitch = _camera.CanExpandPitch && candidates[0] != null &&
                candidates[2]?.Min == true && candidates[2]?.Max == true;
            if (candidates[2] is Rewrite control && (!control.Min || !control.Max))
                _log.LogWarning($"DoControl pitch reads validated: m_minPitch={control.Min}, m_maxPitch={control.Max}.");

            _instance = this;
            foreach (var candidate in candidates)
            {
                if (candidate == null)
                    continue;

                var plan = candidate;
                plan.Distance &= zoom;
                plan.Min &= pitch;
                plan.Max &= pitch;
                plan.Terrain &= pitch;
                if (plan.Anchor == Anchor.None && !plan.Rewrites)
                    continue;

                _plans.Add(plan.Method, plan);
                try
                {
                    var prefix = plan.Anchor == Anchor.None ? null
                        : Hook(plan.Anchor == Anchor.Update ? nameof(EnterUpdate) : nameof(EnterOther));
                    var finalizer = plan.Anchor == Anchor.None ? null : Hook(nameof(Exit));
                    var transpiler = plan.Rewrites ? Hook(nameof(Transpile)) : null;

                    _harmony.Patch(plan.Method, prefix: prefix, transpiler: transpiler, finalizer: finalizer);
                    plan.Installed = true;
                }
                catch (Exception error)
                {
                    _log.LogWarning($"Could not integrate camera method {plan.Method.Name}: {error.Message}");
                    _harmony.Unpatch(plan.Method, HarmonyPatchType.All, Plugin.Id);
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
            _runtime.PitchPatched = updateHook && candidates[2]?.Installed == true && pitch;
            _runtime.TerrainPatched = _runtime.PitchPatched && candidates[0]?.Terrain == true;
            _log.LogInfo($"Zoom: {(_runtime.ZoomPatched ? string.Join(", ", distanceHooks) : "inactive; native distance read or paired input unavailable")}. " +
                $"Pitch: {(_runtime.PitchPatched ? "native DoControl bounds extended" : "inactive; validated native bounds unavailable")}. " +
                $"Terrain pitch strength: {(_runtime.TerrainPatched ? "available" : "native correction only")}.");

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

            _continuity = new OrbitContinuityPatches(_camera, _runtime, _log);
            _continuity.Install(candidates[0]!.Method, candidates[1]?.Installed == true ? candidates[1]?.Method : null,
                candidates[2]?.Installed == true ? candidates[2]?.Method : null);
        }

        public void Dispose()
        {
            _continuity?.Dispose();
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
                var plan = new Rewrite(method, anchor)
                {
                    Distance = HasRead(original, _camera.Distance) && !HasWriteOrAddress(original, _camera.Distance),
                    Min = HasRead(original, _camera.MinPitch) && !HasWriteOrAddress(original, _camera.MinPitch),
                    Max = HasRead(original, _camera.MaxPitch) && !HasWriteOrAddress(original, _camera.MaxPitch),
                    Terrain = anchor == Anchor.Update && TerrainIndex(original, _camera) >= 0
                };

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

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(GetHook(name));

        private static MethodInfo GetHook(string name) =>
            typeof(CameraPatches).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;

        private static void EnterUpdate(object __instance, out bool __state) =>
            __state = _instance?._runtime.Enter(__instance, true) == true;

        private static void EnterOther(object __instance, out bool __state) =>
            __state = _instance?._runtime.Enter(__instance, false) == true;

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
            var terrainReversed = terrain >= 0 && Equals(original[terrain - 3].operand, patch._camera.TracedPitch);
            var distanceReads = 0;
            var lowerReads = 0;
            var upperReads = 0;

            for (var index = 0; index < original.Count; index++)
            {
                var instruction = original[index];
                if (index == terrain)
                {
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Ldarg_0)));
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(terrainReversed ? nameof(TerrainReversed) : nameof(Terrain))));
                    continue;
                }

                if (plan.Distance && SafeRead(original, index, patch._camera.Distance))
                {
                    result.Add(MoveMetadata(instruction, new CodeInstruction(OpCodes.Dup)));
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Call, GetHook(nameof(Distance))));
                    distanceReads++;
                }
                else if ((plan.Min && SafeRead(original, index, patch._camera.MinPitch)) ||
                    (plan.Max && SafeRead(original, index, patch._camera.MaxPitch)))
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
                (plan.Max && upperReads == 0) || (plan.Terrain && terrain < 0))
                throw new InvalidOperationException("A validated camera instruction was changed by another transpiler.");

            return result;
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

        private static int TerrainIndex(List<CodeInstruction> code, GameCamera camera)
        {
            var match = -1;
            for (var index = 4; index < code.Count; index++)
            {
                var call = code[index];
                if (call.opcode != OpCodes.Call || !Equals(call.operand, NativeMax) || call.blocks.Count != 0 ||
                    code[index - 4].opcode != OpCodes.Ldarg_0 || code[index - 2].opcode != OpCodes.Ldarg_0)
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

        private static float Distance(object camera, float original) => _instance?._runtime.Distance(camera, original) ?? original;
        private static float LowerPitch(object camera, float original) => _instance?._runtime.PitchLimit(camera, original, true) ?? original;
        private static float UpperPitch(object camera, float original) => _instance?._runtime.PitchLimit(camera, original, false) ?? original;
        private static float Terrain(float manual, float traced, object camera) =>
            _instance?._runtime.Terrain(manual, traced, camera) ?? Mathf.Max(manual, traced);
        private static float TerrainReversed(float traced, float manual, object camera) => Terrain(manual, traced, camera);

        private enum Anchor { None, Update, Other }

        private sealed class Rewrite
        {
            internal Rewrite(MethodInfo method, Anchor anchor)
            {
                Method = method;
                Anchor = anchor;
            }

            internal MethodInfo Method { get; }
            internal Anchor Anchor { get; }
            internal bool Distance { get; set; }
            internal bool Min { get; set; }
            internal bool Max { get; set; }
            internal bool Terrain { get; set; }
            internal bool Installed { get; set; }
            internal bool Rewrites => Distance || Min || Max || Terrain;
        }
    }
}
