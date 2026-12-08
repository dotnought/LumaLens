using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace LumaLens.Runtime
{
    internal static class PositionReadPatch
    {
        internal static bool HasRead(IReadOnlyList<CodeInstruction> instructions, MethodInfo positionGetter)
        {
            for (var index = 0; index < instructions.Count; index++)
            {
                if (IsRead(instructions, index, positionGetter))
                    return true;
            }

            return false;
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,
            MethodInfo positionGetter, MethodInfo adjust)
        {
            var original = new List<CodeInstruction>(instructions);
            var result = new List<CodeInstruction>(original.Count);
            for (var index = 0; index < original.Count; index++)
            {
                var instruction = original[index];
                if (!IsRead(original, index, positionGetter))
                {
                    result.Add(instruction);
                    continue;
                }

                // Keep the getter receiver so the hook can distinguish the local target from other transforms.
                var copyReceiver = new CodeInstruction(OpCodes.Dup);
                copyReceiver.labels.AddRange(instruction.labels);
                instruction.labels.Clear();
                result.Add(copyReceiver);
                result.Add(instruction);
                result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                result.Add(new CodeInstruction(OpCodes.Call, adjust));
            }

            if (result.Count == original.Count)
                throw new InvalidOperationException("Another patch changed the validated tracking-position read.");

            return result;
        }

        private static bool IsRead(IReadOnlyList<CodeInstruction> instructions, int index, MethodInfo getter)
        {
            var instruction = instructions[index];
            return (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                Equals(instruction.operand, getter) && instruction.blocks.Count == 0 &&
                (index == 0 || instructions[index - 1].opcode.OpCodeType != OpCodeType.Prefix);
        }
    }
}
