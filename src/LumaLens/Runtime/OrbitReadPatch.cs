using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace LumaLens.Runtime
{
    internal static class OrbitReadPatch
    {
        internal static int Count(IReadOnlyList<CodeInstruction> code, FieldInfo? field, out int reads, out int writes)
        {
            reads = 0;
            writes = 0;
            if (field == null)
                return 0;

            var mutation = LastMutation(code, field, out writes);
            var accepted = 0;
            for (var index = 0; index < code.Count; index++)
            {
                if (code[index].opcode != OpCodes.Ldfld || !Equals(code[index].operand, field))
                    continue;
                reads++;
                if (IsReader(code, index, mutation))
                    accepted++;
            }

            return accepted;
        }

        internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,
            FieldInfo? pitch, MethodInfo pitchHook, FieldInfo? yaw, MethodInfo yawHook)
        {
            var code = new List<CodeInstruction>(instructions);
            var output = new List<CodeInstruction>(code.Count);
            var pitchWrite = LastMutation(code, pitch, out _);
            var yawWrite = LastMutation(code, yaw, out _);
            for (var index = 0; index < code.Count; index++)
            {
                var instruction = code[index];
                var hook = pitch != null && Equals(instruction.operand, pitch) && IsReader(code, index, pitchWrite)
                    ? pitchHook
                    : yaw != null && Equals(instruction.operand, yaw) && IsReader(code, index, yawWrite) ? yawHook : null;
                if (hook != null)
                {
                    var receiver = new CodeInstruction(OpCodes.Dup);
                    receiver.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    output.Add(receiver);
                    output.Add(instruction);
                    output.Add(new CodeInstruction(OpCodes.Call, hook));
                }
                else
                    output.Add(instruction);
            }

            return output;
        }

        private static int LastMutation(IReadOnlyList<CodeInstruction> code, FieldInfo? field, out int writes)
        {
            var last = -1;
            writes = 0;
            if (field == null)
                return last;

            for (var index = 0; index < code.Count; index++)
            {
                var instruction = code[index];
                if (!Equals(instruction.operand, field))
                    continue;
                if (instruction.opcode == OpCodes.Stfld || instruction.opcode == OpCodes.Ldflda)
                {
                    last = index;
                    writes++;
                }
            }

            return last;
        }

        private static bool IsReader(IReadOnlyList<CodeInstruction> code, int index, int lastMutation)
        {
            if (index <= lastMutation || index == 0 || code[index].opcode != OpCodes.Ldfld ||
                code[index - 1].opcode != OpCodes.Ldarg_0 || code[index].blocks.Count != 0)
                return false;
            if (lastMutation < 0)
                return true;

            // Reads in the render tail may branch within the tail, but must not feed native writes.
            if (code[lastMutation].opcode == OpCodes.Ldflda)
                return false;
            var mutationRegion = new HashSet<Label>();
            for (var i = 0; i <= lastMutation; i++)
                mutationRegion.UnionWith(code[i].labels);
            for (var i = lastMutation + 1; i < code.Count; i++)
            {
                var instruction = code[i];
                if (instruction.blocks.Count != 0 ||
                    (instruction.operand is Label label && mutationRegion.Contains(label)))
                    return false;
                if (instruction.operand is Label[] cases && Array.Exists(cases, mutationRegion.Contains))
                    return false;
            }
            return true;
        }

        internal static float YawPeriod(IReadOnlyList<CodeInstruction> code, FieldInfo? yaw)
        {
            if (yaw == null)
                return 0f;

            for (var index = 0; index < code.Count - 1; index++)
            {
                if (code[index].opcode != OpCodes.Ldfld || !Equals(code[index].operand, yaw))
                    continue;
                var next = code[index + 1];
                if (next.opcode == OpCodes.Call && next.operand is MethodInfo call)
                {
                    if (call.Name == "radians" && call.DeclaringType?.FullName == "Unity.Mathematics.math")
                        return 360f;
                    if (call.Name == "RotateY" && call.DeclaringType?.FullName == "Unity.Mathematics.quaternion")
                        return (float)(2d * Math.PI);
                }
                if (next.operand is MethodInfo up && up.Name == "get_up" &&
                    up.DeclaringType?.FullName == "UnityEngine.Vector3" && index + 2 < code.Count &&
                    code[index + 2].operand is MethodInfo angleAxis && angleAxis.Name == "AngleAxis" &&
                    angleAxis.DeclaringType?.FullName == "UnityEngine.Quaternion")
                    return 360f;
                if (next.opcode == OpCodes.Ldc_R4 && next.operand is float value &&
                    Math.Abs(value - (float)(Math.PI / 180d)) < 0.000001f &&
                    index + 2 < code.Count && code[index + 2].opcode == OpCodes.Mul)
                    return 360f;
                if (next.opcode == OpCodes.Ldc_R4 && index + 2 < code.Count &&
                    code[index + 2].operand is MethodInfo euler && euler.Name.StartsWith("Euler", StringComparison.Ordinal) &&
                    euler.GetParameters().Length == 3)
                {
                    if (euler.DeclaringType?.FullName == "UnityEngine.Quaternion")
                        return 360f;
                    if (euler.DeclaringType?.FullName == "Unity.Mathematics.quaternion")
                        return (float)(2d * Math.PI);
                }
            }

            return 0f;
        }
    }
}
