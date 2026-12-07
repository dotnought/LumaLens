using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace LumaLens.Runtime
{
    internal static class OrbitReadPatch
    {
        internal static bool CanRewrite(IReadOnlyList<CodeInstruction> code, FieldInfo? field)
        {
            if (field == null)
                return false;

            var found = false;
            for (var index = 0; index < code.Count; index++)
            {
                var instruction = code[index];
                if (!Equals(instruction.operand, field))
                    continue;
                if (instruction.opcode == OpCodes.Stfld || instruction.opcode == OpCodes.Ldflda)
                    return false;
                found |= IsRead(code, index);
            }

            return found;
        }

        internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,
            FieldInfo? pitch, MethodInfo pitchHook, FieldInfo? yaw, MethodInfo yawHook)
        {
            var original = new List<CodeInstruction>(instructions);
            var result = new List<CodeInstruction>(original.Count);
            if (!CanRewrite(original, pitch))
                pitch = null;
            if (!CanRewrite(original, yaw))
                yaw = null;

            for (var index = 0; index < original.Count; index++)
            {
                var instruction = original[index];
                var hook = Equals(instruction.operand, pitch) ? pitchHook :
                    Equals(instruction.operand, yaw) ? yawHook : null;
                if (hook == null || !IsRead(original, index))
                {
                    result.Add(instruction);
                    continue;
                }

                var receiver = new CodeInstruction(OpCodes.Dup);
                receiver.labels.AddRange(instruction.labels);
                instruction.labels.Clear();
                result.Add(receiver);
                result.Add(instruction);
                result.Add(new CodeInstruction(OpCodes.Call, hook));
            }

            return result;
        }

        internal static float YawPeriod(IReadOnlyList<CodeInstruction> code, FieldInfo? yaw)
        {
            if (yaw == null)
                return 0f;

            // Only wrap a channel when the native projection explicitly shows its angular units.
            for (var index = 0; index < code.Count - 1; index++)
            {
                if (!Equals(code[index].operand, yaw) || !IsRead(code, index))
                    continue;

                var next = code[index + 1];
                if (next.opcode == OpCodes.Call && next.operand is MethodInfo call)
                {
                    if (call.Name == "radians" && call.DeclaringType?.FullName == "Unity.Mathematics.math")
                        return 360f;
                    if (call.Name == "RotateY" && call.DeclaringType?.FullName == "Unity.Mathematics.quaternion")
                        return (float)(2d * Math.PI);
                }

                if (next.opcode == OpCodes.Ldc_R4 && next.operand is float multiplier &&
                    Math.Abs(multiplier - (float)(Math.PI / 180d)) < 0.000001f &&
                    index + 2 < code.Count && code[index + 2].opcode == OpCodes.Mul)
                    return 360f;

                if (next.opcode == OpCodes.Ldc_R4 && index + 2 < code.Count &&
                    code[index + 2].opcode == OpCodes.Call && code[index + 2].operand is MethodInfo euler &&
                    euler.Name.StartsWith("Euler", StringComparison.Ordinal) && euler.GetParameters().Length == 3)
                {
                    if (euler.DeclaringType?.FullName == "UnityEngine.Quaternion")
                        return 360f;
                    if (euler.DeclaringType?.FullName == "Unity.Mathematics.quaternion")
                        return (float)(2d * Math.PI);
                }
            }

            return 0f;
        }

        private static bool IsRead(IReadOnlyList<CodeInstruction> code, int index) =>
            code[index].opcode == OpCodes.Ldfld && code[index].blocks.Count == 0 &&
            index > 0 && code[index - 1].opcode == OpCodes.Ldarg_0;
    }
}
