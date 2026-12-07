using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mono.Cecil;

namespace LumaLens.MonoSmoke
{
    internal static class Program
    {
        private static readonly HashSet<string> AllowedReferences = new HashSet<string>(StringComparer.Ordinal)
        {
            "mscorlib", "System", "System.Core", "BepInEx", "0Harmony", "UnityEngine.CoreModule"
        };

        private static bool _finalized;

        private static int Main(string[] args)
        {
            if (args.Length != 2 || Type.GetType("Mono.Runtime") == null)
            {
                Console.Error.WriteLine("Usage: mono LumaLens.MonoSmoke.exe <LumaLens.dll> <official BepInEx/core>");
                return 1;
            }

            try
            {
                CheckAssembly(args[0], Path.GetFullPath(args[1]));
                CheckHarmony();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void CheckAssembly(string path, string bepInExCore)
        {
            using var definition = AssemblyDefinition.ReadAssembly(path);
            var module = definition.MainModule;
            foreach (var reference in module.AssemblyReferences)
                Console.WriteLine($"Plugin references {reference.FullName}");

            var unexpected = module.AssemblyReferences.Where(reference => !AllowedReferences.Contains(reference.Name))
                .Select(reference => reference.Name).ToArray();
            Require(unexpected.Length == 0, $"Unexpected plugin assembly references: {string.Join(", ", unexpected)}.");
            var framework = definition.CustomAttributes.Single(attribute =>
                attribute.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute");
            Require((string)framework.ConstructorArguments[0].Value == ".NETFramework,Version=v4.7.2",
                "The plugin must target .NET Framework 4.7.2.");

            var harmony = typeof(Harmony).Assembly;
            var expectedHarmony = AssemblyName.GetAssemblyName(Path.Combine(bepInExCore, "0Harmony.dll"));
            var referencedHarmony = module.AssemblyReferences.Single(reference => reference.Name == "0Harmony");
            Require(harmony.Location == Path.Combine(bepInExCore, "0Harmony.dll") &&
                harmony.GetName().Version == expectedHarmony.Version && referencedHarmony.Version == expectedHarmony.Version,
                $"The plugin and Mono smoke test must use the BepInEx Harmony identity {expectedHarmony.FullName}.");

            var bepInEx = Assembly.LoadFrom(Path.Combine(bepInExCore, "BepInEx.dll"));
            Require(bepInEx.GetName().Version == new Version(5, 4, 23, 6), "Expected BepInEx 5.4.23.6.");
            Console.WriteLine($"Auditing APIs against {bepInEx.FullName} and {harmony.FullName}.");

            var runtimeModule = Assembly.LoadFrom(Path.GetFullPath(path)).ManifestModule;
            var types = 0;
            var members = 0;
            foreach (var type in module.GetTypeReferences())
            {
                if (type.Namespace == "System.Reflection.Emit")
                    Require(type.Scope.Name == "mscorlib", $"{type.FullName} must resolve from mscorlib.");

                Resolve(() => runtimeModule.ResolveType(type.MetadataToken.ToInt32()), type.FullName);
                types++;
            }

            foreach (var member in module.GetMemberReferences())
            {
                Resolve(() => runtimeModule.ResolveMember(member.MetadataToken.ToInt32()), member.FullName);
                members++;
            }

            Console.WriteLine($"Mono resolved {types} type references and {members} member references in the compiled plugin.");
        }

        private static void CheckHarmony()
        {
            var fixture = new CameraFixture();
            var original = typeof(CameraFixture).GetMethod(nameof(CameraFixture.Read), BindingFlags.Instance | BindingFlags.NonPublic)!;
            var harmony = new Harmony("io.github.dotnought.lumalens.mono-smoke");
            Require(fixture.Read() == 8f, "Unexpected baseline camera fixture distance.");
            Require(PatchProcessor.GetOriginalInstructions(original).Any(instruction => instruction.opcode == OpCodes.Ldfld),
                "Harmony could not read the original fixture IL.");

            try
            {
                harmony.Patch(original, prefix: Hook(nameof(Prefix)), transpiler: Hook(nameof(Transpiler)),
                    finalizer: Hook(nameof(Finalizer)));
                Require(fixture.Read() == 4f, "The installed Harmony transpiler did not scale the fixture distance.");
                Require(_finalized, "The installed Harmony finalizer did not receive the prefix state.");
            }
            finally
            {
                harmony.UnpatchSelf();
            }

            Require(fixture.Read() == 8f, "Harmony did not restore the unpatched method.");
            Console.WriteLine("Mono executed the BepInEx Harmony IL inspection, prefix, transpiler, finalizer, and unpatch.");
        }

        private static HarmonyMethod Hook(string name) =>
            new HarmonyMethod(typeof(Program).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

        private static void Prefix(out bool __state) => __state = true;

        private static Exception? Finalizer(Exception? __exception, bool __state)
        {
            _finalized = __state;
            return __exception;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode == OpCodes.Ldfld)
                {
                    yield return new CodeInstruction(OpCodes.Ldc_R4, 0.5f);
                    yield return new CodeInstruction(OpCodes.Mul);
                }
            }
        }

        private static void Resolve(Func<MemberInfo?> read, string name)
        {
            try
            {
                Require(read() != null, "Metadata reference resolved to null.");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Mono could not resolve {name}.", error);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private sealed class CameraFixture
        {
            private readonly float _distance = 8f;

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal float Read() => _distance;
        }
    }
}
