using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LumaLens.Core;
using LumaLens.Runtime;
using Mono.Cecil;

namespace LumaLens.MonoSmoke
{
    internal static class Program
    {
        private static readonly HashSet<string> AllowedReferences = new HashSet<string>(StringComparer.Ordinal)
        {
            "mscorlib", "System", "System.Core", "BepInEx", "0Harmony", "UnityEngine.CoreModule", "UnityEngine.PhysicsModule"
        };

        private static readonly HashSet<string> DevelopmentReferences = new HashSet<string>(StringComparer.Ordinal)
        {
            "System.IO.Compression", "System.IO.Compression.FileSystem", "UnityEngine.ScreenCaptureModule", "UnityEngine.ImageConversionModule"
        };

        private static bool _finalized;

        private static int Main(string[] args)
        {
            if (args.Length != 3 || Type.GetType("Mono.Runtime") == null)
            {
                Console.Error.WriteLine("Usage: mono LumaLens.MonoSmoke.exe <LumaLens.dll> <official BepInEx/core> <Release|Development>");
                return 1;
            }

            try
            {
                CheckAssembly(args[0], Path.GetFullPath(args[1]), args[2]);
                CheckHarmony();
                CheckTrackingOrigin();
                CheckCameraContinuity();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void CheckAssembly(string path, string bepInExCore, string flavor)
        {
            using var definition = AssemblyDefinition.ReadAssembly(path);
            var module = definition.MainModule;
            foreach (var reference in module.AssemblyReferences)
                Console.WriteLine($"Plugin references {reference.FullName}");

            var development = flavor == "Development";
            var unexpected = module.AssemblyReferences.Where(reference => !AllowedReferences.Contains(reference.Name) &&
                !(development && DevelopmentReferences.Contains(reference.Name)))
                .Select(reference => reference.Name).ToArray();
            Require(unexpected.Length == 0, $"Unexpected plugin assembly references: {string.Join(", ", unexpected)}.");
            var framework = definition.CustomAttributes.Single(attribute =>
                attribute.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute");
            Require((string)framework.ConstructorArguments[0].Value == ".NETFramework,Version=v4.7.2",
                "The plugin must target .NET Framework 4.7.2.");

            var plugin = module.GetType("LumaLens.Plugin");
            var metadata = plugin.CustomAttributes.Single(attribute => attribute.AttributeType.FullName == "BepInEx.BepInPlugin");
            var displayVersion = (string)plugin.Fields.Single(field => field.Name == "Version").Constant;
            var loaderVersion = displayVersion.Split('-')[0];
            var informationalVersion = definition.CustomAttributes.Single(attribute =>
                attribute.AttributeType.FullName == "System.Reflection.AssemblyInformationalVersionAttribute");
            Require((string)metadata.ConstructorArguments[0].Value == "io.github.dotnought.lumalens" &&
                (string)metadata.ConstructorArguments[2].Value == loaderVersion &&
                loaderVersion == definition.Name.Version.ToString(3) &&
                (string)informationalVersion.ConstructorArguments[0].Value is string assemblyDisplay &&
                assemblyDisplay.Split('+')[0] == displayVersion,
                "The BepInEx plugin GUID and plugin/assembly versions must match the installation contract.");
            Require(development || flavor == "Release", $"Unknown build flavor {flavor}.");
            Require((string)plugin.Fields.Single(field => field.Name == "BuildType").Constant == flavor &&
                (module.GetType("LumaLens.Runtime.CameraDiagnostics") != null) == development &&
                module.GetType("LumaLens.PluginSettings").Fields.Any(field => field.Name == "CameraCaptureKey") == development &&
                module.GetType("LumaLens.Runtime.CameraPatches").Methods.Any(method => method.Name == "ReportNativeWriters") == development,
                $"Unexpected diagnostic content in the {flavor} build.");
            Require((module.GetType("LumaLens.Runtime.DiagnosticSession") != null) == development &&
                (module.GetType("LumaLens.Runtime.SessionVisuals") != null) == development &&
                module.Resources.Any(resource => resource.Name == "LumaLens.SessionViewer.html") == development,
                $"{flavor} has the wrong session recorder or viewer contents.");
            var settings = module.GetType("LumaLens.PluginSettings");
            foreach (var key in new[] { "Verbose", "ProfileCamera", "CaptureCameraHistory", "CameraCaptureKey", "CaptureVisuals", "CaptureVisualMiB", "CaptureVisualWidth" })
                Require(settings.Fields.Any(field => field.Name == key) == development, $"Unexpected {key} setting in {flavor}.");
            var debugging = definition.CustomAttributes.SingleOrDefault(attribute =>
                attribute.AttributeType.FullName == "System.Diagnostics.DebuggableAttribute");
            Require(debugging == null || ((int)debugging.ConstructorArguments[0].Value & 256) == 0,
                $"{flavor} must be optimized.");
            Console.WriteLine($"Verified {flavor} build metadata and development feature isolation.");

            var harmony = typeof(Harmony).Assembly;
            var expectedHarmony = AssemblyName.GetAssemblyName(Path.Combine(bepInExCore, "0Harmony.dll"));
            var referencedHarmony = module.AssemblyReferences.Single(reference => reference.Name == "0Harmony");
            Require(harmony.Location == Path.Combine(bepInExCore, "0Harmony.dll") &&
                harmony.GetName().Version == expectedHarmony.Version && referencedHarmony.Version == expectedHarmony.Version,
                $"The plugin and Mono smoke test must use the BepInEx Harmony identity {expectedHarmony.FullName}.");

            var bepInEx = Assembly.LoadFrom(Path.Combine(bepInExCore, "BepInEx.dll"));
            Require(bepInEx.GetName().Version == new Version(5, 4, 23, 6), "Expected BepInEx 5.4.23.6.");
            var loaderAttribute = bepInEx.GetType("BepInEx.BepInPlugin", throwOnError: true);
            var registration = Activator.CreateInstance(loaderAttribute,
                metadata.ConstructorArguments.Select(argument => argument.Value).ToArray());
            Require(Equals(loaderAttribute.GetProperty("Version")?.GetValue(registration), new Version(loaderVersion)),
                "BepInEx failed to parse the plugin version.");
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

        private static void CheckTrackingOrigin()
        {
            var camera = new FramingFixture();
            var step = typeof(FramingFixture).GetMethod(nameof(FramingFixture.Step), BindingFlags.Instance | BindingFlags.NonPublic)!;
            var harmony = new Harmony("io.github.dotnought.lumalens.framing-smoke");
            var getter = typeof(FixtureTarget).GetProperty(nameof(FixtureTarget.Position))!.GetGetMethod()!;
            Require(PositionReadPatch.HasRead(PatchProcessor.GetOriginalInstructions(step), getter),
                "The fixture must read both targets through the native-like getter.");

            try
            {
                harmony.Patch(step, transpiler: Hook(nameof(FramingTranspiler)));
                camera.Height = 1f;
                camera.Step();
                Require(camera.Focus == 2.5f && camera.CollisionOrigin == 2.5f,
                    "The adjusted origin must reach native smoothing before the collision trace.");
                Require(camera.OtherOrigin == 8f && camera.Player.Position == 2f,
                    "The other position read and the original player's position must remain native.");
                camera.Step();
                Require(camera.Focus == 2.75f && camera.CollisionOrigin == 2.75f,
                    "Repeated reads must converge on the single elevated origin.");
                camera.Height = 0f;
                camera.Step();
                Require(camera.Focus == 2.375f && camera.CollisionOrigin == 2.375f,
                    "Zero elevation must give the native smoother the original target again.");
            }
            finally
            {
                harmony.UnpatchSelf();
            }

            camera.Height = 1f;
            camera.Step();
            Require(camera.Focus == 2.1875f, "Removing the framing patch must restore native position reads.");
            Console.WriteLine("Mono exercised the production position-read rewrite with shared focus and collision inputs.");
        }

        private static void CheckCameraContinuity()
        {
            var fixture = new ContinuityFixture();
            var render = typeof(ContinuityFixture).GetMethod(nameof(ContinuityFixture.Render),
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var harmony = new Harmony("io.github.dotnought.lumalens.continuity-smoke");
            try
            {
                harmony.Patch(render, transpiler: Hook(nameof(ContinuityTranspiler)));
                fixture.Step("Player", 0f);
                fixture.Pitch = 70f;
                fixture.Yaw = 90f;
                fixture.Distance = 12f;
                fixture.Step("Inventory", 1f, owned: false);
                Require(fixture.ViewPitch == 20f && fixture.ViewYaw == 45f && fixture.ViewDistance == 4f,
                    "An ordinary overlay must project the saved orbit and distance.");
                Require(fixture.Pitch == 70f && fixture.Yaw == 90f && fixture.Distance == 12f,
                    "The projected override must leave native interaction fields intact.");
                fixture.Step("Fishing", 5f, owned: false);
                Require(fixture.ViewPitch == 20f && fixture.ViewDistance == 4f,
                    "Changing compatible interactions must keep the same view.");
                fixture.Step("Dialogue", 6f, owned: false);
                Require(fixture.ViewYaw == 45f, "Local dialogue must keep the selected yaw.");
                fixture.Step("Player", 7f);
                Require(fixture.ViewPitch == 20f && fixture.ViewYaw == 45f && fixture.ViewDistance == 4f &&
                    fixture.Pitch == 20f && fixture.Distance == 8f,
                    "Returning from a compatible interaction must keep the held view without a blend.");
                fixture.Pitch = 70f;
                fixture.Yaw = 90f;
                fixture.Distance = 12f;
                fixture.Step("Cutscene", 8f);
                Require(fixture.ViewPitch == 70f && fixture.ViewYaw == 90f && fixture.ViewDistance == 12f,
                    "A cutscene must render its native camera state.");
                fixture.Step("Player", 9f);
                Require(fixture.ViewPitch == 70f && fixture.ViewDistance == 12f,
                    "A scripted return must start at the native endpoint.");
                fixture.Step("Player", 9.15f);
                Require(Math.Abs(fixture.ViewPitch - 45f) < 0.01f && Math.Abs(fixture.ViewDistance - 9f) < 0.01f,
                    "The gameplay camera must blend the stored orbit and the selected zoom.");
                fixture.Step("Player", 9.4f);
                Require(fixture.Pitch == 20f && fixture.Yaw == 45f && fixture.ViewDistance == 6f,
                    "Restoration must commit only the selected orbit and keep the live native base distance.");
            }
            finally
            {
                harmony.UnpatchSelf();
            }

            Console.WriteLine("Mono exercised production continuity and orbit-read hooks across inventory, fishing, dialogue, and a scripted return.");
        }

        private static IEnumerable<CodeInstruction> ContinuityTranspiler(IEnumerable<CodeInstruction> instructions) =>
            OrbitReadPatch.Rewrite(instructions,
                typeof(ContinuityFixture).GetField(nameof(ContinuityFixture.Pitch), BindingFlags.Instance | BindingFlags.NonPublic),
                typeof(Program).GetMethod(nameof(ReadFixturePitch), BindingFlags.Static | BindingFlags.NonPublic)!,
                typeof(ContinuityFixture).GetField(nameof(ContinuityFixture.Yaw), BindingFlags.Instance | BindingFlags.NonPublic),
                typeof(Program).GetMethod(nameof(ReadFixtureYaw), BindingFlags.Static | BindingFlags.NonPublic)!);

        private static float ReadFixturePitch(ContinuityFixture fixture, float native) =>
            fixture.Continuity.Projected?.Pitch ?? native;

        private static float ReadFixtureYaw(ContinuityFixture fixture, float native) =>
            fixture.Continuity.Projected?.Yaw ?? native;

        private static IEnumerable<CodeInstruction> FramingTranspiler(IEnumerable<CodeInstruction> instructions) =>
            PositionReadPatch.Rewrite(instructions,
                typeof(FixtureTarget).GetProperty(nameof(FixtureTarget.Position))!.GetGetMethod()!,
                typeof(Program).GetMethod(nameof(AdjustFixturePosition), BindingFlags.Static | BindingFlags.NonPublic)!);

        private static float AdjustFixturePosition(FixtureTarget target, float position, FramingFixture camera) =>
            ReferenceEquals(target, camera.Player) ? position + camera.Height : position;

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

        private sealed class FixtureTarget
        {
            private readonly float _position;

            internal FixtureTarget(float position) => _position = position;

            public float Position
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                get => _position;
            }
        }

        private sealed class ContinuityFixture
        {
            internal readonly CameraContinuity Continuity = new CameraContinuity();
            internal float Pitch = 20f;
            internal float Yaw = 45f;
            internal float Distance = 8f;
            internal float ViewPitch;
            internal float ViewYaw;
            internal float ViewDistance;

            internal void Step(string name, float now, bool owned = true)
            {
                var context = ContextRules.Classify(name, ContextRules.Names(""));
                var mode = CameraContinuity.Decide(context, false, true, ContextRules.ProjectionAllowed(context, true, owned),
                    true, true, false, false, false);
                if (mode == ViewUse.Native)
                    Continuity.Handoff(context == ContextKind.Scripted);
                else
                    Continuity.Step(mode, Read(), 0.5f, now, 0.3f, true, 360f);
                Render();
                if (Continuity.Reapply && Continuity.Projected is CameraPerspective restored)
                {
                    Pitch = restored.Pitch;
                    Yaw = restored.Yaw;
                    if (Continuity.RestoreDistance > 0f)
                        Distance = Continuity.RestoreDistance;
                    Continuity.Complete(Read());
                }
                else
                    Continuity.Observe(Read());
            }

            private CameraPerspective Read() => new CameraPerspective(Pitch, Yaw, Distance, 0f);

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Render()
            {
                Yaw = Yaw + 0f; // Match mixed native methods that write yaw before consuming it.
                ViewPitch = Pitch;
                ViewYaw = Yaw;
                ViewDistance = Continuity.Projected?.Distance ??
                    (Continuity.Use == ViewUse.Native ? Distance : Distance * 0.5f);
            }
        }

        private sealed class FramingFixture
        {
            private readonly FixtureTarget _other = new FixtureTarget(8f);
            internal FixtureTarget Player { get; } = new FixtureTarget(2f);
            internal float Height { get; set; }
            internal float Focus { get; private set; } = 2f;
            internal float CollisionOrigin { get; private set; }
            internal float OtherOrigin { get; private set; }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Step()
            {
                Focus = (Focus + Player.Position) * 0.5f;
                CollisionOrigin = Focus;
                OtherOrigin = _other.Position;
            }
        }
    }
}
