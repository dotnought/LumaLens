using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class CameraContinuityTests
    {
        // The live report showed base -48 + manual 119.70 before the unwanted native clamp to 53.
        private static readonly CameraPerspective Selected = new CameraPerspective(-48f + 119.7f, 350f, 8f, 0.969f);
        private static readonly CameraPerspective NativeReset = new CameraPerspective(-48f + 53f, 10f, 12f, 0f);

        [Theory]
        [InlineData("Inventory")]
        [InlineData("Pause")]
        [InlineData("Blueprint")]
        [InlineData("Dialogue")]
        [InlineData("Fishing")]
        [InlineData("Player")]
        public void KnownLocalRigHoldsThroughoutIncompatibleTargetReplacementAndReturnsWithoutABlend(string name)
        {
            var state = Start();
            var context = ContextRules.Classify(name, ContextRules.Names(""));
            var replacement = CameraContinuity.Decide(context, false, true, false, true, true, false, false, false);
            Assert.Equal(ViewUse.Hold, replacement);

            Step(state, replacement, 1f);
            Step(state, replacement, 5f);
            Assert.Equal(Selected.Pitch, state.Projected!.Value.Pitch);
            Assert.Equal(350f, state.Projected!.Value.Yaw);
            Assert.Equal(4f, state.Projected!.Value.Distance);
            Assert.Equal(0.969f, state.Projected!.Value.Elevation);

            Step(state, ViewUse.Gameplay, 6f);
            Assert.False(state.Returning);
            Assert.True(state.Reapply);
            Assert.Equal(Selected.Pitch, state.Projected!.Value.Pitch);
            Assert.Equal(4f, state.Projected!.Value.Distance);
            Assert.Equal(8f, state.RestoreDistance);
            state.Complete(Selected);
            Assert.Null(state.Projected);
        }

        [Fact]
        public void DifferentRigOrProvenDifferentPlayerCannotInheritTheHold()
        {
            Assert.Equal(ViewUse.Native, CameraContinuity.Decide(ContextKind.OptionalActivity, false, true, false,
                false, true, false, true, true));
            Assert.Equal(ViewUse.Native, CameraContinuity.Decide(ContextKind.Overlay, false, true, true,
                true, true, true, true, true));
            Assert.Equal(ViewUse.Native, CameraContinuity.Decide(ContextKind.Overlay, true, false, false,
                true, true, false, true, true));
            Assert.Equal(ViewUse.Native, CameraContinuity.Decide(ContextKind.Unknown, false, true, false,
                true, true, false, false, false));
        }

        [Fact]
        public void AdditiveUnloadCannotClearALiveGameplayRig()
        {
            var state = Start();
            Step(state, ViewUse.Hold, 1f);
            if (CameraContinuity.SceneEndsIdentity(cameraAlive: true, playerAlive: true))
                state.Clear();
            Assert.True(state.HasSelection);
            Assert.Equal(0.969f, state.Projected!.Value.Elevation);

            Assert.True(CameraContinuity.SceneEndsIdentity(false, true));
            Assert.True(CameraContinuity.SceneEndsIdentity(true, false));
            state.Clear();
            Assert.False(state.HasSelection);
        }

        [Fact]
        public void ScriptedCameraOwnsTheViewAndReturnBlendsFromItsNativeInputs()
        {
            var state = Start();
            Assert.Equal(ViewUse.Native, CameraContinuity.Decide(ContextKind.Scripted, false, true, false,
                true, true, false, true, true));
            state.Handoff(scripted: true);
            Assert.Null(state.Projected);
            Assert.True(state.HasSelection);
            Step(state, ViewUse.Gameplay, 3f);
            Assert.Equal(NativeReset.Pitch, state.Projected!.Value.Pitch);
            Assert.Equal(12f, state.Projected!.Value.Distance);
            Step(state, ViewUse.Gameplay, 3.15f);
            Assert.Equal(9f, state.Projected!.Value.Distance, 3);
            Step(state, ViewUse.Gameplay, 3.4f);
            Assert.True(state.Reapply);
            Assert.Equal(Selected.Pitch, state.Projected!.Value.Pitch);
            Assert.True(float.IsNaN(state.RestoreDistance));
        }

        [Theory]
        [InlineData("Blueprint", false, false, true, true, NativeActivity.None)]
        [InlineData("Blueprint", null, null, true, true, NativeActivity.None)]
        [InlineData("Blueprint", false, true, true, true, NativeActivity.Placement)]
        [InlineData("UI", true, false, true, true, NativeActivity.Fishing)]
        [InlineData("Fishing", true, false, false, true, NativeActivity.None)]
        [InlineData("Placement", false, true, true, false, NativeActivity.None)]
        [InlineData("Placement", false, false, true, true, NativeActivity.None)]
        [InlineData("Fishing", null, false, true, true, NativeActivity.Fishing)]
        public void NativeTakeoverUsesActualActivityAndIndependentSettings(string context, bool? fishing, bool? placing,
            bool nativeFishing, bool nativePlacement, object expected) =>
            Assert.Equal(expected, ContextRules.Activity(context, fishing, placing, nativeFishing, nativePlacement));

        [Fact]
        public void NativeActivitySuspendsProjectionAndRestoresTheEntireSelection()
        {
            var state = Start();
            state.Handoff(false);
            Assert.Equal(ViewUse.Native, state.Use);
            Assert.Null(state.Projected);
            state.ResumeActivity(0.5f);
            Assert.True(state.Reapply);
            Assert.Equal(Selected.Pitch, state.Projected!.Value.Pitch);
            Assert.Equal(Selected.Yaw, state.Projected.Value.Yaw);
            Assert.Equal(Selected.Elevation, state.Projected.Value.Elevation);
            Assert.Equal(4f, state.Projected.Value.Distance);
            Assert.Equal(Selected.Distance, state.RestoreDistance);
        }

        private static CameraContinuity Start()
        {
            var state = new CameraContinuity();
            state.Step(ViewUse.Gameplay, Selected, 0.5f, 0f, 0.3f, true, 360f);
            state.Observe(Selected);
            return state;
        }

        private static void Step(CameraContinuity state, ViewUse use, float now) =>
            state.Step(use, NativeReset, 0.5f, now, 0.3f, true, 360f);
    }
}
