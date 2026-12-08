using System.Collections.Generic;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class SettingsTests
    {
        [Theory]
        [InlineData(-48f, -37f, 40f)]
        [InlineData(-25f, -60f, 17f)]
        [InlineData(45f, -37f, 40f)]
        public void PitchLimitsAreAbsoluteDegreesTranslatedIntoLevelOffsets(float angle, float min, float max)
        {
            var settings = new PitchSettings(5, 82);
            Assert.Equal(min, settings.Limit(angle, -10, true));
            Assert.Equal(max, settings.Limit(angle, 30, false));
        }

        [Theory]
        [InlineData(59.16f, 30.84f, -59.16f)]
        [InlineData(55.26f, 34.74f, -55.26f)]
        [InlineData(73.98f, 16.02f, -73.98f)]
        public void NativeOffsetKeepsTheObservedPhysicalPitchWithoutReversingHeading(
            float oldCombined, float physicalPitch, float correctedCombined)
        {
            const float basePitch = -48f;
            var manual = CameraMath.RelativeAngle(physicalPitch, basePitch, float.NaN);
            Assert.Equal(correctedCombined, basePitch + manual, 3);
            Assert.Equal(physicalPitch, CameraMath.ViewingAngle(basePitch, manual), 3);

            // Native Update uses the sine for horizontal offset before applying yaw.
            // Looking back at the focus reverses the offset. The native (-8) and
            // corrected angles must therefore agree in heading for any fixed yaw.
            static double ForwardZ(float combined) => -System.Math.Sin(combined * System.Math.PI / 180d);
            Assert.True(ForwardZ(oldCombined) < 0d);
            Assert.True(ForwardZ(basePitch + manual) * ForwardZ(-8f) > 0d);
        }

        [Fact]
        public void TerrainCanRaiseTheViewWithoutCrossingTheNativePole()
        {
            Assert.Equal(30f, CameraMath.GuardOrbitPitch(-48f, 30f));
            Assert.Equal(47f, CameraMath.GuardOrbitPitch(-48f, 50f));
            Assert.Equal(-44f, CameraMath.GuardOrbitPitch(45f, -60f));
            Assert.Equal(85f, CameraMath.ViewingAngle(-48f, 43f));
        }

        [Fact]
        public void PitchLimitsGuardInversionAndNonfiniteValues()
        {
            var settings = new PitchSettings(85, -30);
            Assert.Equal(0, settings.Low);
            Assert.Equal(85, settings.High);
            Assert.Equal(-10, settings.Limit(float.PositiveInfinity, -10, true));
            Assert.Equal(30, settings.Limit(float.NaN, 30, false));
        }

        [Theory]
        [InlineData(30f)]
        [InlineData(-153.62f)]
        public void CapturedTracedPitchHasNoGameplayAuthority(float traced)
        {
            const float baseAngle = -48f;
            const float manual = -37f;
            var native = System.Math.Max(manual, traced);
            Assert.Equal(5f, CameraMath.ViewingAngle(baseAngle, CameraMath.GameplayPitch(native, baseAngle, manual, true)));
            Assert.Equal(native, CameraMath.GameplayPitch(native, baseAngle, manual, false));
        }

        [Fact]
        public void ClearanceRetractsImmediatelyAndRecoversWithoutChangingDesiredZoom()
        {
            const float desired = 8f;
            var againstWall = CameraMath.RecoverDistance(desired, 0.25f, 7f, 0.016f, 0.25f);
            Assert.Equal(0.25f, againstWall);
            var clearing = CameraMath.RecoverDistance(desired, desired, againstWall, 0.016f, 0.25f);
            Assert.InRange(clearing, 0.3f, desired - 0.1f);
            Assert.Equal(desired, CameraMath.RecoverDistance(desired, desired, clearing, 1f, 0.25f));
            Assert.Equal(2f, CameraMath.RecoverDistance(2f, desired, clearing + 3f, 0.016f, 0.25f));
        }

        [Fact]
        public void BindingsValidateSyntaxAndPreserveOrderAcrossDevices()
        {
            var invalid = new List<string>();
            var bindings = BindingPaths.Parse("<Keyboard>/equals, <Keyboard>/numpadPlus, <Gamepad>/dpad/up, " +
                "<keyboard>/EQUALS, <Mouse>/leftButton, <Gamepad>/*, <Gamepad>/dpad//up, ", invalid.Add);
            Assert.Equal(new[] { "<Keyboard>/equals", "<Keyboard>/numpadPlus", "<Gamepad>/dpad/up" }, bindings);
            Assert.Equal(new[] { "<Mouse>/leftButton", "<Gamepad>/*", "<Gamepad>/dpad//up" }, invalid);
            Assert.Empty(BindingPaths.Parse("", invalid.Add));
        }

        [Theory]
        [InlineData("Gameplay", true, true)]
        [InlineData("Inventory", true, false)]
        [InlineData("PauseMenu", true, false)]
        [InlineData("QuestLog", true, false)]
        [InlineData("Console", true, false)]
        [InlineData("Fishing", true, false)]
        [InlineData("BuildingPlacement", true, false)]
        [InlineData("Cutscene", false, false)]
        [InlineData("LoadingScreen", false, false)]
        [InlineData("Minigame", false, false)]
        [InlineData("Credits", false, false)]
        [InlineData("NewUnknownMode", false, false)]
        public void ContextCanFreezeInputOrReturnProjectionToTheGame(string mode, bool projection, bool input)
        {
            var kind = ContextRules.Single(mode, ContextRules.Names(""));
            Assert.Equal(projection, ContextRules.ProjectionAllowed(kind, true, true));
            Assert.Equal(input, ContextRules.InputAllowed(kind, true, false, false));
        }

        [Fact]
        public void GameplayStillRequiresOwnershipTrackingFocusAndNoUi()
        {
            Assert.False(ContextRules.ProjectionAllowed(ContextKind.Gameplay, false, true));
            Assert.False(ContextRules.ProjectionAllowed(ContextKind.Gameplay, true, false));
            Assert.False(ContextRules.InputAllowed(ContextKind.Gameplay, false, false, false));
            Assert.False(ContextRules.InputAllowed(ContextKind.Gameplay, true, true, false));
            Assert.True(ContextRules.InputAllowed(ContextKind.OptionalActivity, true, false, true));
            Assert.Equal(ContextKind.Unknown, ContextRules.Combine(ContextKind.Gameplay, ContextKind.Unknown));
            Assert.Equal(ContextKind.Scripted, ContextRules.Combine(ContextKind.Overlay, ContextKind.Scripted));
        }

        [Fact]
        public void CompatibilityNamesRecognizeNewModesWithoutOverridingScriptedModes()
        {
            var extras = ContextRules.Names(" NewGameplay, Cutscene ");
            Assert.Equal(ContextKind.Gameplay, ContextRules.Single("newgameplay", extras));
            Assert.Equal(ContextKind.Scripted, ContextRules.Single("Cutscene", extras));
            Assert.True(ContextRules.TrackingMode("FollowPlayer", extras));
            Assert.False(ContextRules.TrackingMode("Cutscene", extras));
        }

        [Theory]
        [InlineData("Player", true, true, true)]
        [InlineData("Placement", true, false, true)]
        [InlineData("UI", true, false, false)]
        [InlineData("Minigame", false, false, false)]
        [InlineData("Spray", true, false, false)]
        [InlineData("Throw", true, false, false)]
        [InlineData("Fishing", true, false, true)]
        [InlineData("Cutscene", false, false, false)]
        [InlineData("LoadingScreen", false, false, false)]
        [InlineData("Inventory", true, false, false)]
        [InlineData("Blueprint", true, false, true)]
        [InlineData("Pause", true, false, false)]
        [InlineData("QuestLog", true, false, false)]
        [InlineData("Gesture", true, false, false)]
        [InlineData("Credits", false, false, false)]
        [InlineData("Minimap", true, false, false)]
        [InlineData("PirateMinigame", false, false, false)]
        [InlineData("UGCView", false, false, false)]
        public void ReportedGameContextsAreHandledInBothNativeCameraModes(string contextName, bool projection,
            bool zoomInput, bool activityInput)
        {
            var noOverrides = ContextRules.Names("");
            var context = ContextRules.Classify(contextName, noOverrides);
            // Built-in classifications take precedence over the compatibility options.
            Assert.Equal(context, ContextRules.Classify(contextName, ContextRules.Names(contextName)));
            foreach (var name in new[] { "Fixed", "Accelerated" })
            {
                var tracking = ContextRules.TrackingMode(name, noOverrides);
                Assert.True(tracking);
                Assert.Equal(projection, ContextRules.ProjectionAllowed(context, tracking, ownsTarget: true));
                Assert.False(ContextRules.ProjectionAllowed(context, tracking, ownsTarget: false));
                Assert.Equal(zoomInput, ContextRules.InputAllowed(context, focused: true, uiOpen: false, allowOptional: false));
                Assert.Equal(activityInput, ContextRules.InputAllowed(context, focused: true, uiOpen: false, allowOptional: true));
            }
        }

        [Fact]
        public void CombinedNativeContextsDoNotAllowScriptedOrUnknownViews()
        {
            var noOverrides = ContextRules.Names("");
            Assert.Equal(ContextKind.Scripted, ContextRules.Classify("Player, UI, Cutscene", noOverrides));
            Assert.Equal(ContextKind.Unknown, ContextRules.Classify("Player, UI, FutureFlag", noOverrides));
            Assert.Equal(ContextKind.Overlay, ContextRules.Classify("Placement, UI", noOverrides));
            Assert.Equal(ContextKind.OptionalActivity, ContextRules.Classify("Player, Fishing", noOverrides));
        }

        [Theory]
        [InlineData("NaN")]
        [InlineData("Infinity")]
        [InlineData("-Infinity")]
        [InlineData("-1")]
        [InlineData("0")]
        [InlineData("0,55")]
        [InlineData("damaged")]
        public void ModPreferenceRejectsInvalidNumericFiles(string text) => Assert.Null(ZoomPreference.Parse(text));

        [Fact]
        public void PreferencesRoundTripAndOnlyRestoreWhenEnabled()
        {
            var settings = new ZoomSettings(0.35f, 1.5f, 0.95f, 0.75f, 0.06f, 0.16f, 0.11f);
            var saved = ZoomPreference.Parse(ZoomPreference.Serialize(0.58f));
            Assert.Equal(0.58f, saved);
            Assert.Equal(0.58f, settings.SessionStart(true, saved));
            Assert.Equal(0.95f, settings.SessionStart(false, saved));
            Assert.Equal(1.5f, settings.SessionStart(true, 2f));
            Assert.Equal(0.95f, settings.SessionStart(true, float.NaN));
        }

        [Fact]
        public void PersistenceDebouncesAndFlushesOnlyChangedTargets()
        {
            var preference = new ZoomPreference(1f, 1f);
            preference.Observe(0.9f, 1);
            preference.Observe(0.8f, 2);
            Assert.False(preference.ShouldSave(3.4, true, false, false));
            Assert.False(preference.ShouldSave(4, true, true, false));
            Assert.False(preference.ShouldSave(4, false, false, true));
            Assert.True(preference.ShouldSave(3.5, true, false, false));
            Assert.True(preference.ShouldSave(2, true, false, true));
            preference.Saved();
            Assert.False(preference.ShouldSave(8, true, false, true));
        }
    }
}
